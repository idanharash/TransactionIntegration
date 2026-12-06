using TransactionIntegration.Core.Model;

namespace TransactionIntegration.Core.Normalization;

/// <summary>Turns one typed source record into a normalized transaction or a rejection.</summary>
public interface IRecordNormalizer<TInput> where TInput : class
{
    RecordResult Normalize(SourceRecord<TInput> record);
}
