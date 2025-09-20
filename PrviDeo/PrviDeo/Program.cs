using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace MetMuseumMultithreadServer
{
    // Projekat vraća isključivo JSON odgovore
    // build: dotnet build
    // pokretanje: dotnet bin\Debug
    // primer upita: https://collectionapi.metmuseum.org/public/collection/v1/search?q=sunflowers
    // pretraga se obavlja na osnovu query string parametra "q"

    class Program
    {
        // ulazna tačka aplikacije
        static void Main(string[] args)
        {
            WebServer.Pokreni();
        }
    }

    public static class WebServer
    {
        // TCP slušač
        private static TcpListener slusalac;

        // kes memorija za rezultate - više niti može da pristupa bezbedno
        private static readonly ConcurrentDictionary<string, string> KesMemorija = new ConcurrentDictionary<string, string>();

        // sinhronizacija ispisa logova da se ne mešaju
        private static readonly object logZakljucaj = new object();

        // mutex (alternativa lock-u) za kritične sekcije
        private static readonly Mutex muteks = new Mutex();

        // semafor kojim se dozvoljava max 5 aktivnih klijenata
        private static readonly SemaphoreSlim semafor = new SemaphoreSlim(5);

        // port servera
        private const int Port = 8080;

        // tajmer za periodično pražnjenje keša
        private static Timer kesTimer;

        // pokretanje servera
        public static void Pokreni()
        {
            slusalac = new TcpListener(IPAddress.Any, Port);
            slusalac.Start();
            Loguj($"Server je startovan na portu {Port}");

            // pokretanje tajmera za pražnjenje keša na svakih 60 sekundi
            kesTimer = new Timer(_ =>
            {
                lock (KesMemorija)
                {
                    KesMemorija.Clear();
                    Loguj("Automatsko čišćenje keša.");
                }
            }, null, TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(60));

            while (true)
            {
                // blokirajući poziv, čeka klijenta
                var klijent = slusalac.AcceptTcpClient();

                // moguće načini za nove niti:
                // 1) ThreadPool.QueueUserWorkItem(ObradiKlijenta, klijent);
                // 2) Task.Run(() => ObradiKlijenta(klijent));
                // 3) klasična nit:
                Thread nit = new Thread(() => ObradiKlijenta(klijent));
                nit.Start();
            }
        }

        // metoda koja rukuje jednim klijentom
        private static void ObradiKlijenta(object obj)
        {
            semafor.Wait(); // ograničava broj istovremenih konekcija
            try
            {
                TcpClient klijent = obj as TcpClient;
                Stream tok = null;
                StreamReader citac = null;
                StreamWriter pisac = null;

                try
                {
                    tok = klijent.GetStream();
                    citac = new StreamReader(tok);
                    pisac = new StreamWriter(tok) { AutoFlush = true };

                    var zahtevLinija = citac.ReadLine();
                    if (string.IsNullOrEmpty(zahtevLinija)) return;

                    Loguj($"Primljen zahtev: {zahtevLinija}");
                    var tokeni = zahtevLinija.Split(' ');

                    // samo GET metode su podržane
                    if (tokeni.Length < 2 || tokeni[0] != "GET")
                    {
                        PosaljiOdgovor(pisac, "400 Bad Request", JsonGreska("Neispravan zahtev."));
                        return;
                    }

                    var putanja = tokeni[1];
                    if (putanja == "/favicon.ico") // ignorišemo ikonicu
                        return;

                    if (!putanja.StartsWith("/search") || !putanja.Contains("q="))
                    {
                        PosaljiOdgovor(pisac, "400 Bad Request", JsonGreska("Parametar 'q' je obavezan."));
                        return;
                    }

                    // provera u kešu
                    lock (KesMemorija)
                    {
                        if (KesMemorija.TryGetValue(putanja, out var kesiranOdgovor))
                        {
                            PosaljiOdgovor(pisac, "200 OK", kesiranOdgovor);
                            Loguj($"Kes pogodak: {putanja}");
                            return;
                        }
                    }

                    // ako nije u kešu, šalje se zahtev ka Met API-ju
                    var podaci = PreuzmiMetPodatke(putanja);

                    using (var doc = JsonDocument.Parse(podaci))
                    {
                        if (doc.RootElement.TryGetProperty("objectIDs", out JsonElement objekti) &&
                            objekti.ValueKind == JsonValueKind.Null)
                        {
                            PosaljiOdgovor(pisac, "404 Not Found", JsonGreska("Nema rezultata."));
                            return;
                        }
                        else if (doc.RootElement.TryGetProperty("error", out JsonElement greskaElement))
                        {
                            var poruka = greskaElement.GetString();
                            PosaljiOdgovor(pisac, "400 Bad Request", JsonGreska($"Greška API-ja: {poruka}"));
                            Loguj($"API greška: {poruka}");
                            return;
                        }
                    }

                    // čuvanje u keš
                    lock (KesMemorija)
                    {
                        KesMemorija[putanja] = podaci;
                    }

                    // slanje odgovora
                    PosaljiOdgovor(pisac, "200 OK", podaci);
                }
                catch (Exception ex)
                {
                    Loguj($"Greška kod obrade: {ex.Message}");
                    if (pisac != null)
                        PosaljiOdgovor(pisac, "500 Internal Server Error", JsonGreska("Serverska greška."));
                }
                finally
                {
                    pisac?.Dispose();
                    citac?.Dispose();
                    tok?.Dispose();
                    klijent?.Close();
                }
            }
            finally
            {
                semafor.Release();
            }
        }

        // pomoćna metoda za JSON greške
        private static string JsonGreska(string poruka)
        {
            return JsonSerializer.Serialize(new { error = poruka });
        }

        // pravi HTTP GET ka Met API-ju
        private static string PreuzmiMetPodatke(string putanja)
        {
            try
            {
                var queryDeo = WebUtility.UrlDecode(
                    putanja.TrimStart('/').Replace("search?", "")
                );

                var url = $"https://collectionapi.metmuseum.org/public/collection/v1/search?{queryDeo}";

                using (var klijent = new WebClient())
                {
                    return klijent.DownloadString(url);
                }
            }
            catch (Exception ex)
            {
                Loguj($"Problem pri preuzimanju: {ex.Message}");
                return JsonGreska($"Greška u komunikaciji sa API-jem: {ex.Message}");
            }
        }

        // formiranje HTTP odgovora
        private static void PosaljiOdgovor(StreamWriter pisac, string status, string sadrzaj)
        {
            pisac.WriteLine($"HTTP/1.1 {status}");
            pisac.WriteLine("Content-Type: application/json; charset=UTF-8");
            pisac.WriteLine($"Content-Length: {Encoding.UTF8.GetByteCount(sadrzaj)}");
            pisac.WriteLine();
            pisac.WriteLine(sadrzaj);
        }

        // logovanje sa zaključavanjem
        private static void Loguj(string poruka)
        {
            lock (logZakljucaj)
            {
                Console.WriteLine($"[{DateTime.Now}] {poruka}");
            }
        }
    }
}
