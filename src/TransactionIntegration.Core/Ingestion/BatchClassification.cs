using TransactionIntegration.Core.Model;

namespace TransactionIntegration.Core.Ingestion;

/// <summary>
/// The business decisions for one batch: which records are candidates for insertion, which are duplicates,
/// which quality issues are recorded, and the batch counts. The store supplies what only the database knows
/// (which candidates were inserted, which stored rows match) and persists the result in one transaction.
/// </summary>
public sealed class BatchClassification
{
    private readonly List<RecordResult> _candidates = [];
    private readonly List<RecordIssue> _issues = [];
    private int _inserted, _duplicates, _rejected, _corrected, _potentialDuplicates;

    /// <summary>Rejected records keep their issues; within the batch only the first occurrence of a reference is a candidate.</summary>
    public BatchClassification(IReadOnlyList<RecordResult> batch)
    {
        var seen = new HashSet<(string, string)>();
        foreach (var record in batch)
        {
            if (record.Transaction is not { } transaction)
            {
                _issues.AddRange(record.Issues.Select(issue => new RecordIssue(record.SourceSystem, record.TransactionRef, issue, record.RawContent)));
                _rejected++;
            }
            else if (!seen.Add((transaction.SourceSystem, transaction.TransactionRef)))
            {
                AddDuplicate(record);
            }
            else
            {
                _candidates.Add(record);
            }
        }
    }

    /// <summary>The valid, first-occurrence records to insert.</summary>
    public IReadOnlyList<RecordResult> Candidates => _candidates;

    /// <summary>All quality issues of the batch, in the order they were decided.</summary>
    public IReadOnlyList<RecordIssue> Issues => _issues;

    /// <summary>
    /// Applies the insert result: an inserted candidate keeps its corrections; a candidate that was not inserted
    /// already existed and is a duplicate.
    /// </summary>
    public void ApplyInserted(IReadOnlySet<(string SourceSystem, string TransactionRef)> inserted)
    {
        foreach (var record in _candidates)
        {
            if (!inserted.Contains((record.SourceSystem, record.TransactionRef!)))
            {
                AddDuplicate(record);
                continue;
            }

            _inserted++;
            if (record.Issues.Count > 0)
            {
                _issues.AddRange(record.Issues.Select(issue => new RecordIssue(record.SourceSystem, record.TransactionRef, issue, null)));
                _corrected++;
            }
        }
    }

    /// <summary>One potential-duplicate issue per inserted transaction, listing all its matches; both rows are kept.</summary>
    public void AddPotentialDuplicates(IEnumerable<PotentialDuplicateMatch> matches)
    {
        foreach (var group in matches.GroupBy(m => (m.SourceSystem, m.TransactionRef)))
        {
            var matched = string.Join(", ", group.Select(m => $"{m.MatchedSourceSystem} {m.MatchedTransactionRef}"));
            _issues.Add(new RecordIssue(group.Key.SourceSystem, group.Key.TransactionRef,
                new QualityIssue(IssueTypes.PotentialDuplicate, IssueOutcome.PotentialDuplicate,
                    $"Same customer, business date, amount, currency and direction as {matched}; both kept until reconciliation.",
                    OriginalValue: matched),
                null));
            _potentialDuplicates++;
        }
    }

    public BatchResult Result => new(_inserted, _duplicates, _rejected, _corrected, _potentialDuplicates);

    private void AddDuplicate(RecordResult record)
    {
        _issues.Add(new RecordIssue(record.SourceSystem, record.TransactionRef,
            new QualityIssue(IssueTypes.Duplicate, IssueOutcome.Duplicate, "Transaction reference already loaded from this source; not inserted again."),
            record.RawContent));
        _duplicates++;
    }
}
