namespace TransactionIntegration.Infrastructure.Persistence;

public sealed record QueryResult(string Title, IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<string>> Rows);

/// <summary>Runs the statements of analytics.sql in order. Each statement's title is its first "-- " comment line.</summary>
public sealed class AnalyticsRunner(SqliteDatabase database)
{
    public async Task<IReadOnlyList<QueryResult>> RunAsync(string analyticsSql, CancellationToken cancellationToken)
    {
        var results = new List<QueryResult>();
        await using var connection = await database.OpenAsync(cancellationToken);
        foreach (var statement in analyticsSql.Split(';'))
        {
            var lines = statement.Split('\n').Select(line => line.TrimEnd('\r')).ToList();
            var sql = string.Join('\n', lines.Where(line => !line.TrimStart().StartsWith("--", StringComparison.Ordinal))).Trim();
            if (sql.Length == 0)
            {
                continue;
            }

            var title = lines.LastOrDefault(line => line.StartsWith("-- ", StringComparison.Ordinal))?[3..].Trim() ?? "Query";
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var columns = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToList();
            var rows = new List<IReadOnlyList<string>>();
            while (await reader.ReadAsync(cancellationToken))
            {
                rows.Add(Enumerable.Range(0, reader.FieldCount)
                    .Select(i => reader.IsDBNull(i) ? "" : Convert.ToString(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture) ?? "")
                    .ToList());
            }

            results.Add(new QueryResult(title, columns, rows));
        }

        return results;
    }
}
