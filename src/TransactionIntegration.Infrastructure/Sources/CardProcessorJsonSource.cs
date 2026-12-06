using System.Runtime.CompilerServices;
using System.Text.Json;
using TransactionIntegration.Core.Ingestion;
using TransactionIntegration.Core.Model;
using TransactionIntegration.Core.Normalization;

namespace TransactionIntegration.Infrastructure.Sources;

/// <summary>
/// Source B: a saved card processor API response (a JSON array), streamed element by element.
/// In production an HTTP adapter implementing <see cref="ITransactionSource"/> would read the API response stream the same way.
/// </summary>
public sealed class CardProcessorJsonSource(string filePath, IRecordNormalizer<JsonElement> normalizer) : ITransactionSource
{
    public string SourceSystem => SourceSystems.CardProcessor;

    public async IAsyncEnumerable<RecordResult> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(filePath);
        await foreach (var element in JsonSerializer.DeserializeAsyncEnumerable<JsonElement>(stream, cancellationToken: cancellationToken))
        {
            yield return normalizer.Normalize(element);
        }
    }
}
