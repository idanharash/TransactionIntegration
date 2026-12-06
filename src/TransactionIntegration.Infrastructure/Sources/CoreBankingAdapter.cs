using System.Runtime.CompilerServices;
using Microsoft.Extensions.Options;
using TransactionIntegration.Core.Ingestion;
using TransactionIntegration.Core.Model;
using TransactionIntegration.Core.Normalization;

namespace TransactionIntegration.Infrastructure.Sources;

/// <summary>
/// Adapter for Source A, the core banking extract: a semicolon-delimited file
/// TXN_NO;CUST_NO;CUST_NAME;BRANCH;TXN_DATE;AMOUNT;CCY;TXN_CODE;DESCR.
/// It owns everything specific to that format (file access, header, delimiter, column positions) and hands each
/// record to the Core normalizer as a typed <see cref="CoreBankingRecord"/>.
/// </summary>
public sealed class CoreBankingAdapter(IOptions<CoreBankingOptions> options, IRecordNormalizer<CoreBankingRecord> normalizer) : ITransactionSource
{
    internal const string ExpectedHeader = "TXN_NO;CUST_NO;CUST_NAME;BRANCH;TXN_DATE;AMOUNT;CCY;TXN_CODE;DESCR";
    private const char Delimiter = ';';
    private const int FieldCount = 9;

    public string SourceSystem => SourceSystems.CoreBanking;

    /// <summary>
    /// Streams the file line by line. A missing file or an unexpected header stops the run (a delivery problem, not a record problem);
    /// the file is checked only when this source is read.
    /// </summary>
    public async IAsyncEnumerable<RecordResult> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var filePath = FilePaths.RequireExisting(options.Value.FilePath);
        using var reader = new StreamReader(filePath);
        var header = await reader.ReadLineAsync(cancellationToken);
        if (header?.Trim() != ExpectedHeader)
        {
            throw new InvalidDataException($"Unexpected header in {Path.GetFileName(filePath)}; expected '{ExpectedHeader}'.");
        }

        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            if (!string.IsNullOrWhiteSpace(line))
            {
                yield return Read(line);
            }
        }
    }

    /// <summary>Maps one line to the Core input model and normalizes it.</summary>
    internal RecordResult Read(string line) => normalizer.Normalize(Parse(line));

    private SourceRecord<CoreBankingRecord> Parse(string line)
    {
        var fields = line.Split(Delimiter);
        if (fields.Length != FieldCount)
        {
            return SourceRecord<CoreBankingRecord>.Unreadable(fields[0], $"Expected {FieldCount} fields, found {fields.Length}.", line);
        }

        // fields[3] is the branch, which is not part of the target model.
        var record = new CoreBankingRecord(
            TransactionRef: fields[0],
            CustomerRef: fields[1],
            CustomerName: fields[2],
            Date: fields[4],
            Amount: fields[5],
            Currency: fields[6],
            TransactionCode: fields[7],
            Description: fields[8]);
        return SourceRecord<CoreBankingRecord>.Read(record, line);
    }
}
