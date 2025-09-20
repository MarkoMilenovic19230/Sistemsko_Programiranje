using System.Threading.Tasks;

namespace NYTimesRxSentiment.Services
{
    // Interfejs za servis koji vrši sentiment analizu teksta
    public interface ISentimentService
    {
        // Analizirati tekst i vratiti tuple: (score od 0..1, da li je pozitivan)
        Task<(double Score, bool IsPositive)> AnalyzeAsync(string text);
    }
}
