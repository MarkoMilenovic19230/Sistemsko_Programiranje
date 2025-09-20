using System;

namespace NYTimesRxSentiment.Models
{
    // Osnovni entitet članka
    public class Article
    {
        public string Title { get; set; } = string.Empty;     // Naslov članka
        public string Abstract { get; set; } = string.Empty;  // Kratak opis/sažetak
        public string Url { get; set; } = string.Empty;       // URL članka
        public DateTime Published { get; set; }              // Datum objave
    }

    // Proširenje članka sa sentiment analizom
    public class AnalyzedArticle : Article
    {
        public double SentimentScore { get; set; }  // Score 0..1
        public bool IsPositive { get; set; }        // Da li je sentiment pozitivan
    }
}
