using TransactionIntegration.Core.Model;

namespace TransactionIntegration.Core.Normalization;

/// <summary>Turns one raw record of a source format into a normalized transaction or a rejection.</summary>
public interface IRecordNormalizer<in TRecord>
{
    RecordResult Normalize(TRecord record);
}
