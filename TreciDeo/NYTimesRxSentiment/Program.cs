using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive.Concurrency;
using System.Reactive.Linq;
using System.Threading.Tasks;
using NYTimesRxSentiment.Models;
using NYTimesRxSentiment.Services;

class Program
{
    static async Task Main()
    {
        Console.WriteLine("START ANALIZE ČLANAKA");

        // PARAMETRI
        string apiKey = "YsZ0B7n1NONwvu2EO3vWKYI9wj1e8jtG"; // NYT API key
        int maxBrojClanaka = 50;       // maksimalno koliko članaka obraditi
        int brojParalelnih = 4;        // broj paralelnih Task-ova u Rx pipeline

        // Inicijalizacija servisa
        var nytServis = new NytApiService(apiKey, "viewed");
        ISentimentService sentimentServis = new MlNetSentimentService(); // koristimo ML.NET

        // Dohvat članaka sa API-ja, fallback na test podatke ako ne radi
        List<Article> clanci;
        try
        {
            clanci = new List<Article>(await nytServis.FetchArticles(7)
                                .Take(maxBrojClanaka)
                                .ToList());
            if (!clanci.Any())
                throw new Exception("Lista prazna, koristim test podatke.");
        }
        catch
        {
            Console.WriteLine("[UPOZORENJE] API ne radi ili lista prazna, koristim test podatke.");
            clanci = new List<Article>
            {
                new Article { Title="Test vest 1", Abstract="Nešto se desilo danas", Url="http://test.com/1", Published=DateTime.Today },
                new Article { Title="Pad tržišta", Abstract="Cene akcija su pale", Url="http://test.com/2", Published=DateTime.Today.AddDays(-1) },
                new Article { Title="Nova izložba", Abstract="Moderna umetnost u NY", Url="http://test.com/3", Published=DateTime.Today }
            };
        }

        Console.WriteLine($"Ukupno članaka za obradu: {clanci.Count}");
        Console.WriteLine("Koristim ML.NET za sentiment analizu\n");

        // === Rx pipeline za obradu članaka ===
        int index = 1;
        var pipeline = clanci.ToObservable()
            .Do(c => Console.WriteLine($"[LOG {DateTime.Now:HH:mm:ss}] Primljen članak #{index++}: {c.Title}"))
            .ObserveOn(TaskPoolScheduler.Default) // obrada paralelno na thread pool-u
            .Select(c => Observable.FromAsync(async () =>
            {
                try
                {
                    var (score, pozitivno) = await sentimentServis.AnalyzeAsync($"{c.Title} {c.Abstract}");
                    return new AnalyzedArticle
                    {
                        Title = c.Title,
                        Abstract = c.Abstract,
                        Url = c.Url,
                        Published = c.Published,
                        SentimentScore = score,
                        IsPositive = pozitivno
                    };
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[GRESKA] Analiza članka {c.Title} nije uspela: {ex.Message}");
                    return new AnalyzedArticle
                    {
                        Title = c.Title,
                        Abstract = c.Abstract,
                        Url = c.Url,
                        Published = c.Published,
                        SentimentScore = 0,
                        IsPositive = false
                    };
                }
            }))
            .Merge(brojParalelnih) // kontroliše broj paralelnih Task-ova
            .Do(a => Console.WriteLine($"[LOG] Analiziran: {a.Title} | score={a.SentimentScore:F2} pozitivan={a.IsPositive}"));

        // Pretplata na pipeline i skladištenje rezultata
        var analiziraniClanci = new List<AnalyzedArticle>();
        using (pipeline.Subscribe(a => analiziraniClanci.Add(a),
                                  ex => Console.WriteLine($"[GRESKA] {ex.Message}"),
                                  () => Console.WriteLine("\nPipeline završio obradu članaka.\n")))
        {
            await Task.Delay(3000); // malo čekamo da Rx završi
        }

        // === Rezime ===
        var brojPozitivnih = analiziraniClanci.Count(a => a.IsPositive);
        var brojNegativnih = analiziraniClanci.Count - brojPozitivnih;
        var prosecniScore = analiziraniClanci.Count > 0 ? analiziraniClanci.Average(a => a.SentimentScore) : 0;

        Console.WriteLine("UKUPNI REZIME");
        Console.WriteLine($"Ukupno članaka: {analiziraniClanci.Count}");
        Console.WriteLine($"Pozitivni: {brojPozitivnih}");
        Console.WriteLine($"Negativni: {brojNegativnih}");
        Console.WriteLine($"Prosečan score: {prosecniScore:F2}\n");

        // === Grupisanje po datumima ===
        Console.WriteLine("AGREGACIJA PO DATUMIMA");
        var poDatumima = analiziraniClanci
            .GroupBy(a => a.Published.Date)
            .Select(g => new {
                Datum = g.Key,
                Ukupno = g.Count(),
                Pozitivni = g.Count(x => x.IsPositive),
                Negativni = g.Count(x => !x.IsPositive)
            })
            .OrderBy(g => g.Datum);

        foreach (var g in poDatumima)
            Console.WriteLine($"{g.Datum:yyyy-MM-dd} -> Ukupno: {g.Ukupno}, Pozitivni: {g.Pozitivni}, Negativni: {g.Negativni}");

        Console.WriteLine("\n KRAJ");
        Console.ReadLine();
    }
}
