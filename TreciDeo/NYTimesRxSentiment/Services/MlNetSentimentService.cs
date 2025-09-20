using Microsoft.ML;
using Microsoft.ML.Data;
using NYTimesRxSentiment.Services;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace NYTimesRxSentiment.Services
{
    // Implementacija ISentimentService koristeći ML.NET
    public sealed class MlNetSentimentService : ISentimentService
    {
        private readonly MLContext _ml = new(seed: 42); // ML.NET kontekst
        private readonly PredictionEngine<InputRow, OutputRow> _engine; // engine za predikciju

        public MlNetSentimentService()
        {
            // Minimalni trening u letu sa test podacima
            var data = new List<InputRow>
            {
                new() { Text = "great excellent amazing inspiring" , Label = true },
                new() { Text = "good informative helpful well written", Label = true },
                new() { Text = "bad boring terrible disappointing", Label = false },
                new() { Text = "awful misleading fake news", Label = false },
                new() { Text = "loved the article", Label = true },
                new() { Text = "hated the piece", Label = false },
            };

            // Kreiranje DataView i pipeline-a
            var train = _ml.Data.LoadFromEnumerable(data);
            var pipeline = _ml.Transforms.Text.FeaturizeText("Features", nameof(InputRow.Text))
                .Append(_ml.BinaryClassification.Trainers.SdcaLogisticRegression());

            // Fit modela i kreiranje PredictionEngine
            var model = pipeline.Fit(train);
            _engine = _ml.Model.CreatePredictionEngine<InputRow, OutputRow>(model);
        }

        // Analiza teksta i vraćanje liste sa score i predikcijom pozitivnog/negativnog
        public Task<(double Score, bool IsPositive)> AnalyzeAsync(string text)
        {
            text ??= string.Empty;
            var pred = _engine.Predict(new InputRow { Text = text });
            // Pretvaranje float Probability -> double
            return Task.FromResult(((double)pred.Probability, pred.PredictedLabel));
        }

        // Klasa za ulazne podatke ML.NET modela
        private sealed class InputRow
        {
            public string Text { get; set; } = string.Empty;
            public bool Label { get; set; }
        }

        // Klasa za izlazne podatke ML.NET modela
        private sealed class OutputRow
        {
            [ColumnName("PredictedLabel")] public bool PredictedLabel { get; set; }
            public float Probability { get; set; }
            public float Score { get; set; }
        }
    }
}
