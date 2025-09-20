using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

class Program
{
    // JSON server koji komunicira sa MetMuseum API
    // Primer zahteva: http://localhost:8080/search?q=sunflowers

    // Jedinstveni HttpClient za sve zahteve
    private static readonly HttpClient httpClient = new HttpClient();

    // Keširanje prethodnih odgovora radi smanjenja broja poziva MET API-ju
    private static readonly ConcurrentDictionary<string, string> kes = new ConcurrentDictionary<string, string>();

    // Lock za sinhronizaciju kada se istovremeno upisuje ili čita iz keša
    private static readonly object kesLock = new object();

    // Semafor za kontrolu pristupa kritičnim sekcijama (jedan thread u isto vreme)
    private static readonly SemaphoreSlim semaphoreSlim = new SemaphoreSlim(1, 1);

    // Broj rezultata po pretrazi koji se vraća korisniku
    private const int BROJ_REZULTATA = 10;

    static void Main()
    {
        // Start TCP servera
        TcpListener server = new TcpListener(IPAddress.Any, 8080);
        server.Start();
        Console.WriteLine("Server aktivan na portu 8080");

        // Poseban thread za periodično čišćenje keša - primer sistemskog programiranja
        Thread tKes = new Thread(() =>
        {
            while (true)
            {
                Thread.Sleep(60000); // čekanje 60 sekundi između čišćenja
                OslobodiKes();      // prazni keš radi održavanja
            }
        });
        tKes.IsBackground = true; // background thread da ne blokira izlaz iz programa
        tKes.Start();

        // Glavna petlja koja prihvata nove TCP konekcije
        while (true)
        {
            TcpClient klijent = server.AcceptTcpClient(); // blokira dok se klijent ne poveže

            // Mogući načini obrade svakog novog klijenta:

            // 1) Kreiranje posebne niti (klasičan pristup, veća kontrola, ali skuplje po resurse)
            //Thread t = new Thread(() => ObradiKlijentaAsync(klijent).Wait());
            //t.Start();

            // 2) Korišćenje Task.Run (moderniji pristup, efikasnije korišćenje resursa)
            //Task.Run(() => ObradiKlijentaAsync(klijent));

            // 3) Uz pomoć semafora ili muteksa (primer stroge kontrole pristupa, dozvoljava samo jednog u kritičnoj sekciji)
            //Task.Run(async () =>
            //{
            //    await semaphoreSlim.WaitAsync();
            //    try
            //    {
            //        await ObradiKlijentaAsync(klijent);
            //    }
            //    finally
            //    {
            //        semaphoreSlim.Release();
            //    }
            //});

            // U ovom rešenju se koristi Task.Run (asinhrona obrada svakog zahteva)
            Task.Run(() => ObradiKlijentaAsync(klijent));
        }
    }

    // Asinhrona obrada jednog klijenta
    private static async Task ObradiKlijentaAsync(TcpClient klijent)
    {
        using (klijent)
        using (NetworkStream stream = klijent.GetStream())
        using (StreamReader reader = new StreamReader(stream))
        {
            try
            {
                string zahtev = await reader.ReadLineAsync();
                if (string.IsNullOrWhiteSpace(zahtev)) return;

                Console.WriteLine("Prijem zahteva: " + zahtev);
                string[] tokeni = zahtev.Split(' ');

                if (tokeni.Length < 2 || tokeni[0] != "GET")
                {
                    await PosaljiOdgovorAsync(stream, JsonGreska("Nevalidan HTTP zahtev"), "400 Bad Request");
                    return;
                }

                string putanja = tokeni[1];

                if (putanja == "/favicon.ico")
                {
                    await PosaljiOdgovorAsync(stream, JsonInfo("Nema favicon-a"), "200 OK");
                    return;
                }

                string odgovor;

                // Provera keša pre slanja zahteva MET API-ju
                if (kes.TryGetValue(putanja, out odgovor))
                {
                    Console.WriteLine("Cache HIT: " + putanja); // već imamo odgovor u kešu
                }
                else
                {
                    Console.WriteLine("Cache MISS: " + putanja); // nije u kešu, ide poziv ka MET
                    if (putanja.StartsWith("/search"))
                        odgovor = await PreuzmiRezultatePretrage(putanja);
                    else
                        odgovor = await PreuzmiMetPodatke(putanja);

                    // Upis u keš - thread safe
                    lock (kesLock)
                    {
                        kes[putanja] = odgovor;
                    }
                }

                if (odgovor.Contains("Delo nije pronađeno"))
                    await PosaljiOdgovorAsync(stream, odgovor, "404 Not Found");
                else
                    await PosaljiOdgovorAsync(stream, odgovor, "200 OK");
            }
            catch (Exception ex)
            {
                Console.WriteLine("Greška pri obradi klijenta: " + ex.Message);
                await PosaljiOdgovorAsync(stream, JsonGreska("Interna greška servera"), "500 Internal Server Error");
            }
        }
    }

    // Pretraga po parametru q
    private static async Task<string> PreuzmiRezultatePretrage(string putanja)
    {
        try
        {
            string dekodiranZahtev = WebUtility.UrlDecode(putanja);
            int qIndex = dekodiranZahtev.IndexOf("?q=");

            if (qIndex == -1)
                return JsonGreska("Parametar 'q' nedostaje");

            string upit = dekodiranZahtev.Substring(qIndex + 3);
            string apiUrl = "https://collectionapi.metmuseum.org/public/collection/v1/search?q=" + WebUtility.UrlEncode(upit);
            string json = await httpClient.GetStringAsync(apiUrl);

            using (JsonDocument doc = JsonDocument.Parse(json))
            {
                var root = doc.RootElement;

                if (root.TryGetProperty("objectIDs", out JsonElement idArray) && idArray.ValueKind == JsonValueKind.Array)
                {
                    if (idArray.GetArrayLength() == 0)
                        return JsonGreska("Delo nije pronađeno");

                    var rezultati = new
                    {
                        query = upit,
                        results = new System.Collections.Generic.List<object>()
                    };

                    int brojac = 0;
                    foreach (var id in idArray.EnumerateArray())
                    {
                        if (brojac++ == BROJ_REZULTATA) break;
                        string objekatUrl = $"https://collectionapi.metmuseum.org/public/collection/v1/objects/{id}";
                        string objekatJson = await httpClient.GetStringAsync(objekatUrl);

                        using (JsonDocument objDoc = JsonDocument.Parse(objekatJson))
                        {
                            var obj = objDoc.RootElement;
                            rezultati.results.Add(new
                            {
                                id = id.GetInt32(),
                                title = obj.TryGetProperty("title", out var t) ? t.GetString() : "Nepoznato delo",
                                artist = obj.TryGetProperty("artistDisplayName", out var a) ? a.GetString() : "Nepoznat umetnik",
                                date = obj.TryGetProperty("objectDate", out var d) ? d.GetString() : "Nepoznat period",
                                image = obj.TryGetProperty("primaryImageSmall", out var img) ? img.GetString() : null
                            });
                        }
                    }

                    return JsonSerializer.Serialize(rezultati, new JsonSerializerOptions { WriteIndented = true });
                }
                else
                {
                    // vraća neočekivani JSON direktno
                    return json;
                }
            }
        }
        catch (Exception ex)
        {
            return JsonGreska("Greška pri pretrazi: " + ex.Message);
        }
    }

    // Direktno preuzimanje podataka sa MET API-ja
    private static async Task<string> PreuzmiMetPodatke(string putanja)
    {
        try
        {
            string apiUrl = "https://collectionapi.metmuseum.org/public/collection/v1" + putanja;
            string json = await httpClient.GetStringAsync(apiUrl);
            return json;
        }
        catch (Exception ex)
        {
            return JsonGreska("Greška pri preuzimanju podataka sa MET: " + ex.Message);
        }
    }

    // Periodično praznjenje keša radi demonstracije sistemskog programiranja
    private static void OslobodiKes()
    {
        lock (kesLock)
        {
            kes.Clear();
            Console.WriteLine("Keš očišćen (periodično).");
        }
    }

    // Formatiranje JSON greske
    private static string JsonGreska(string poruka)
    {
        return JsonSerializer.Serialize(new { greska = poruka });
    }

    // Formatiranje informativne poruke
    private static string JsonInfo(string poruka)
    {
        return JsonSerializer.Serialize(new { info = poruka });
    }

    // Slanje HTTP odgovora ka klijentu
    private static async Task PosaljiOdgovorAsync(NetworkStream stream, string sadrzaj, string status = "200 OK")
    {
        string odgovor =
            $"HTTP/1.1 {status}\r\n" +
            $"Content-Type: application/json; charset=UTF-8\r\n" +
            $"Content-Length: {Encoding.UTF8.GetByteCount(sadrzaj)}\r\n" +
            "Connection: close\r\n" +
            "\r\n" +
            sadrzaj;

        byte[] buffer = Encoding.UTF8.GetBytes(odgovor);
        await stream.WriteAsync(buffer, 0, buffer.Length);
    }
}
