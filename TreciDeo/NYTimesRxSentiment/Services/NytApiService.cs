using Newtonsoft.Json.Linq;
using NYTimesRxSentiment.Models;
using Serilog;
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Reactive.Linq;

namespace NYTimesRxSentiment.Services
{
    // Servis za dohvat članaka sa NY Times Most Popular API-ja
    public sealed class NytApiService : IDisposable
    {
        private readonly HttpClient _http;
        private readonly string _type; // tip: viewed, shared, emailed

        public NytApiService(string apiKey, string type)
        {
            _http = new HttpClient { BaseAddress = new Uri("https://api.nytimes.com/") };
            _http.DefaultRequestHeaders.Add("User-Agent", "NYTimesRxSentiment/1.0");
            ApiKey = apiKey;
            _type = type;
        }

        public string ApiKey { get; }

        // Dohvat članaka kao IObservable toka podataka (Rx)
        public IObservable<Article> FetchArticles(int period)
        {
            string path = $"svc/mostpopular/v2/{_type}/{period}.json?api-key={ApiKey}";

            return Observable.FromAsync(async () =>
            {
                Log.Information("Slanje zahteva NYT: {Path}", path);
                var resp = await _http.GetAsync(path);
                var content = await resp.Content.ReadAsStringAsync();
                resp.EnsureSuccessStatusCode(); // baci exception ako nije OK
                return content;
            })
            .SelectMany(raw =>
            {
                var json = JObject.Parse(raw);
                var results = (JArray?)json["results"] ?? new JArray();
                var list = new List<Article>(results.Count);
                foreach (var r in results)
                {
                    // Parsiranje datuma i kreiranje objekta Article
                    DateTime.TryParse(r.Value<string>("published_date"), out var dt);
                    list.Add(new Article
                    {
                        Title = r.Value<string>("title") ?? string.Empty,
                        Abstract = r.Value<string>("abstract") ?? string.Empty,
                        Url = r.Value<string>("url") ?? string.Empty,
                        Published = dt == default ? DateTime.MinValue : dt
                    });
                }
                // Pretvaranje liste u Rx Observable
                return list.ToObservable();
            })
            .Retry(2) // retry u slučaju greške
            .Catch<Article, Exception>(ex =>
            {
                Log.Error(ex, "Greška pri dohvaćanju NYT članaka");
                return Observable.Empty<Article>(); // vrati prazan tok
            });
        }

        // Oslobađanje HttpClient resursa
        public void Dispose() => _http.Dispose();
    }
}
