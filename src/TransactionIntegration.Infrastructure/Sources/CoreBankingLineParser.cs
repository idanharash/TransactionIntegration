using TransactionIntegration.Core.Normalization;

namespace TransactionIntegration.Infrastructure.Sources;

/// <summary>
/// The Source A file format: a semicolon-delimited line
/// TXN_NO;CUST_NO;CUST_NAME;BRANCH;TXN_DATE;AMOUNT;CCY;TXN_CODE;DESCR, mapped by column position to <see cref="CoreBankingRecord"/>.
/// </summary>
public sealed class CoreBankingLineParser
{
    public const string ExpectedHeader = "TXN_NO;CUST_NO;CUST_NAME;BRANCH;TXN_DATE;AMOUNT;CCY;TXN_CODE;DESCR";
    private const char Delimiter = ';';
    private const int FieldCount = 9;

    public SourceRecord<CoreBankingRecord> Parse(string line)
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
