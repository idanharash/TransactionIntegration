using System.Runtime.CompilerServices;
using TransactionIntegration.Core.Ingestion;
using TransactionIntegration.Core.Model;
using TransactionIntegration.Core.Normalization;

namespace TransactionIntegration.Infrastructure.Sources;

/// <summary>Source A: streams the semicolon-delimited extract line by line.</summary>
public sealed class CoreBankingCsvSource(string filePath, IRecordNormalizer<string> normalizer) : ITransactionSource
{
    public string SourceSystem => SourceSystems.CoreBanking;

    public async IAsyncEnumerable<RecordResult> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(filePath);
        var header = await reader.ReadLineAsync(cancellationToken);
        if (header?.Trim() != CoreBankingNormalizer.ExpectedHeader)
        {
            throw new InvalidDataException($"Unexpected header in {Path.GetFileName(filePath)}; expected '{CoreBankingNormalizer.ExpectedHeader}'.");
        }

        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            if (!string.IsNullOrWhiteSpace(line))
            {
                yield return normalizer.Normalize(line);
            }
        }
    }
}
