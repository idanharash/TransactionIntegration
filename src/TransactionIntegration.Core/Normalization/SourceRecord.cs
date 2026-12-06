namespace TransactionIntegration.Core.Normalization;

/// <summary>
/// What a source adapter read from one record: a typed input, or the reason the record's format could not be read.
/// The original content is kept either way, for rejected and duplicate records.
/// </summary>
public sealed class SourceRecord<TInput> where TInput : class
{
    private SourceRecord(TInput? input, string? unreadableTransactionRef, string? formatError, string rawContent)
    {
        Input = input;
        UnreadableTransactionRef = unreadableTransactionRef;
        FormatError = formatError;
        RawContent = rawContent;
    }

    public TInput? Input { get; }

    /// <summary>The transaction reference found in an unreadable record, if any.</summary>
    public string? UnreadableTransactionRef { get; }

    public string? FormatError { get; }

    public string RawContent { get; }

    public static SourceRecord<TInput> Read(TInput input, string rawContent) => new(input, null, null, rawContent);

    public static SourceRecord<TInput> Unreadable(string? transactionRef, string formatError, string rawContent) =>
        new(null, transactionRef, formatError, rawContent);
}
