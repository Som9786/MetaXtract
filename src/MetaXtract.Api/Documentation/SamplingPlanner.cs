using MetaXtract.Api.Configuration;
using MetaXtract.Api.Database;
using MetaXtract.Api.Sanitization;

namespace MetaXtract.Api.Documentation;

/// <summary>
/// Chooses how to sample a table: most recent rows when a suitable date/version column exists,
/// otherwise a deterministic, representative ordering by key.
/// </summary>
public static class SamplingPlanner
{
    public static (SamplingPlan Plan, string Description) Create(
        TableInfo table, IReadOnlyDictionary<string, ColumnSensitivity> sensitivity, SamplingOptions options)
    {
        var maxRows = Math.Max(1, options.MaxRowsPerTable);
        var key = BestKey(table);
        var keyOrder = (bool desc) => key.Select(c => new OrderColumn(c, desc)).ToList();

        var dateColumn = table.Columns
            .Where(c => c.Category is TypeCategory.Date or TypeCategory.DateTime)
            .Where(c => sensitivity.GetValueOrDefault(c.Name)?.IsSensitive != true)
            .Select(c => (Column: c, Score: ScoreDateColumn(c)))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Column.Ordinal)
            .Select(x => x.Column)
            .FirstOrDefault();

        if (dateColumn is not null)
        {
            var order = new List<OrderColumn> { new(dateColumn.Name, true) };
            order.AddRange(key.Where(k => k != dateColumn.Name).Select(k => new OrderColumn(k, true)));
            return (new SamplingPlan { Strategy = SamplingStrategy.RecentByDateColumn, OrderBy = order, DateColumn = dateColumn.Name, MaxRows = maxRows },
                $"Most recent rows by '{dateColumn.Name}' (descending){TieBreak(key)}.");
        }

        var rowVersion = table.Columns.FirstOrDefault(c => c.Category == TypeCategory.RowVersion);
        if (rowVersion is not null)
            return (new SamplingPlan { Strategy = SamplingStrategy.RecentByRowVersion, OrderBy = [new(rowVersion.Name, true)], MaxRows = maxRows },
                $"Most recently modified rows by rowversion column '{rowVersion.Name}' (descending).");

        if (key.Count == 1 && table.FindColumn(key[0]) is { IsIdentity: true })
            return (new SamplingPlan { Strategy = SamplingStrategy.RecentByIdentityKey, OrderBy = keyOrder(true), MaxRows = maxRows },
                $"Most recently inserted rows by identity key '{key[0]}' (descending).");

        if (key.Count > 0)
        {
            if (table.RowCount > maxRows && table.RowCount <= options.EvenlySpacedMaxRows)
            {
                var step = (long)Math.Ceiling(table.RowCount / (double)maxRows);
                return (new SamplingPlan { Strategy = SamplingStrategy.EvenlySpacedByKey, OrderBy = keyOrder(false), Step = step, MaxRows = maxRows },
                    $"Every {step}th row ordered by key ({string.Join(", ", key)}) to spread the sample across the whole table.");
            }
            return (new SamplingPlan { Strategy = SamplingStrategy.OrderedByKey, OrderBy = keyOrder(false), MaxRows = maxRows },
                $"First rows ordered by key ({string.Join(", ", key)}).");
        }

        var orderable = table.Columns
            .Where(c => !c.IsLargeObject && c.Category is not (TypeCategory.Binary or TypeCategory.Other or TypeCategory.Spatial))
            .Take(16)
            .Select(c => new OrderColumn(c.Name, false))
            .ToList();
        if (orderable.Count > 0)
            return (new SamplingPlan { Strategy = SamplingStrategy.OrderedByAllColumns, OrderBy = orderable, MaxRows = maxRows },
                "Table has no key; rows ordered by all comparable columns for a deterministic sample.");

        return (new SamplingPlan { Strategy = SamplingStrategy.Unordered, MaxRows = maxRows },
            "Table has no key or comparable columns; sample order is not deterministic.");
    }

    /// <summary>Primary key, else the narrowest unique constraint / unique index without a filter.</summary>
    public static List<string> BestKey(TableInfo table)
    {
        if (table.PrimaryKey is { Columns.Count: > 0 } pk)
            return pk.Columns;
        var unique = table.UniqueConstraints.Select(u => u.Columns)
            .Concat(table.Indexes.Where(i => i.IsUnique && i.FilterDefinition is null && !i.IsDisabled)
                .Select(i => i.KeyColumns.Select(k => k.Name).ToList()))
            .Where(cols => cols.Count > 0 && cols.All(c => table.FindColumn(c) is { IsNullable: false }))
            .OrderBy(cols => cols.Count)
            .FirstOrDefault();
        return unique ?? [];
    }

    private static string TieBreak(List<string> key) =>
        key.Count > 0 ? $", tie-broken by key ({string.Join(", ", key)})" : "";

    private static int ScoreDateColumn(ColumnInfo c)
    {
        var words = SensitiveColumnClassifier.Words(c.Name);
        var compact = string.Concat(words);
        if (compact.Contains("birth") || compact.Contains("expir") || compact.Contains("validto") || compact.Contains("enddate")
            || words.Contains("due") || words.Contains("dob"))
            return 0;

        var score = 40;
        if (c.GeneratedAlwaysType == "AS_ROW_START") score = 100;
        else if (words.Any(w => w is "modified" or "updated" or "changed" or "edited" or "modify" or "update" or "lastmodified"))
            score = 95;
        else if (words.Any(w => w is "created" or "inserted" or "added" or "entered" or "registered" or "create" or "insert"))
            score = 90;
        else if (words.Any(w => w is "order" or "transaction" or "posted" or "event" or "logged" or "timestamp" or "invoice"
                     or "payment" or "booking" or "sale" or "activity" or "processed" or "submitted"))
            score = 80;
        else if (words.Any(w => w is "date" or "time" or "at" or "on" or "dt"))
            score = 60;

        if (c.IsNullable) score -= 5;
        if (c.DefaultDefinition is not null) score += 2; // e.g. DEFAULT SYSUTCDATETIME() suggests an audit column
        return score;
    }
}
