using System.Runtime.CompilerServices;
using TransactionIntegration.Core.Ingestion;
using TransactionIntegration.Core.Model;
using TransactionIntegration.Core.Normalization;

namespace TransactionIntegration.Infrastructure.Sources;

/// <summary>Source A adapter: streams the semicolon-delimited extract line by line, parses each line and normalizes it.</summary>
public sealed class CoreBankingCsvSource(string filePath, CoreBankingLineParser parser, IRecordNormalizer<CoreBankingRecord> normalizer) : ITransactionSource
{
    public string SourceSystem => SourceSystems.CoreBanking;

    public async IAsyncEnumerable<RecordResult> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(filePath);
        var header = await reader.ReadLineAsync(cancellationToken);
        if (header?.Trim() != CoreBankingLineParser.ExpectedHeader)
        {
            throw new InvalidDataException($"Unexpected header in {Path.GetFileName(filePath)}; expected '{CoreBankingLineParser.ExpectedHeader}'.");
        }

        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            if (!string.IsNullOrWhiteSpace(line))
            {
                yield return normalizer.Normalize(parser.Parse(line));
            }
        }
    }
}
