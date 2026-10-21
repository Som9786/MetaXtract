using System.Text.RegularExpressions;
using MetaXtract.Api.Database;
using MetaXtract.Api.Sanitization;

namespace MetaXtract.Api.Documentation;

/// <summary>Maps the catalog snapshot to the database / table JSON documents.</summary>
/// <remarks>
/// Free text taken from the database (descriptions, extended properties, default / computed / check / index
/// filter expressions, trigger bodies) can hold literals such as e-mail addresses or secrets, so every such
/// string goes through the optional <c>scrub</c> function (<see cref="ValueSanitizer.Scrub"/> in the generator).
/// </remarks>
public static partial class DocumentBuilder
{
    [GeneratedRegex("[^A-Za-z0-9_]")]
    private static partial Regex NonWordRegex();

    public static string MermaidEntity(string schema, string table) => NonWordRegex().Replace($"{schema}_{table}", "_");

    public static string DescriptionSource(string provider) =>
        provider == "SqlServer" ? "extendedProperty:MS_Description" : "comment";

    public static RelationshipDerived DeriveRelationship(ForeignKeyInfo fk, TableInfo? child)
    {
        var optional = child is not null && fk.Columns.Any(c => child.FindColumn(c)?.IsNullable == true);
        var unique = child is not null && UniqueColumnSets(child).Any(set => set.SetEquals(fk.Columns));
        var parentMarker = optional ? "|o" : "||";
        var childMarker = unique ? "o|" : "o{";
        return new RelationshipDerived
        {
            Cardinality = unique ? "one-to-one" : "many-to-one",
            ParentOptionality = optional ? "optional" : "required",
            Mermaid = $"{MermaidEntity(fk.ReferencedSchema, fk.ReferencedTable)} {parentMarker}--{childMarker} {MermaidEntity(fk.Schema, fk.Table)} : \"{fk.Name.Replace("\"", "'")}\"",
        };
    }

    private static IEnumerable<HashSet<string>> UniqueColumnSets(TableInfo table)
    {
        var comparer = StringComparer.OrdinalIgnoreCase;
        if (table.PrimaryKey is { } pk) yield return new HashSet<string>(pk.Columns, comparer);
        foreach (var uc in table.UniqueConstraints) yield return new HashSet<string>(uc.Columns, comparer);
        foreach (var ix in table.Indexes.Where(i => i.IsUnique && i.FilterDefinition is null))
            yield return new HashSet<string>(ix.KeyColumns.Select(k => k.Name), comparer);
    }

    /// <summary>Applies <paramref name="scrub"/> to a nullable string; null when <paramref name="text"/> is null.</summary>
    internal static string? Scrub(this Func<string, string>? scrub, string? text) =>
        text is null || scrub is null ? text : scrub(text);

    /// <summary>A copy of <paramref name="properties"/> with every value scrubbed (the same instance when nothing to do).</summary>
    internal static Dictionary<string, string?> Scrub(this Func<string, string>? scrub, Dictionary<string, string?> properties) =>
        scrub is null || properties.Count == 0
            ? properties
            : properties.ToDictionary(kv => kv.Key, kv => scrub.Scrub(kv.Value), properties.Comparer);

    public static TableDocument BuildTable(
        DocumentMeta meta,
        CatalogSnapshot snapshot,
        TableInfo table,
        IReadOnlyDictionary<string, TableInfo> tablesByName,
        IReadOnlyList<ForeignKeyInfo> incoming,
        IReadOnlyDictionary<string, ColumnSensitivity> sensitivity,
        Func<string, string>? scrub = null,
        bool sanitized = true)
    {
        var descSource = DescriptionSource(snapshot.Database.Provider);
        var pkCols = new HashSet<string>(table.PrimaryKey?.Columns ?? [], StringComparer.OrdinalIgnoreCase);
        var singleUnique = UniqueColumnSets(table).Where(s => s.Count == 1).SelectMany(s => s).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var indexed = table.Indexes.SelectMany(i => i.KeyColumns.Take(1).Select(k => k.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var columns = table.Columns.Select(c =>
        {
            var refs = table.ForeignKeys
                .SelectMany(fk => fk.Columns.Select((col, i) => (fk, col, i)))
                .Where(x => string.Equals(x.col, c.Name, StringComparison.OrdinalIgnoreCase))
                .Select(x => new ColumnReference(x.fk.ReferencedSchema, x.fk.ReferencedTable,
                    x.i < x.fk.ReferencedColumns.Count ? x.fk.ReferencedColumns[x.i] : "", x.fk.Name))
                .ToList();
            var keys = new List<string>();
            if (pkCols.Contains(c.Name)) keys.Add("PK");
            if (refs.Count > 0) keys.Add("FK");
            if (singleUnique.Contains(c.Name) && !pkCols.Contains(c.Name)) keys.Add("UK");
            var s = sensitivity[c.Name];

            return new ColumnEntry
            {
                Ordinal = c.Ordinal,
                Name = c.Name,
                DataType = c.DataType,
                FullDataType = c.FullDataType,
                BaseType = c.BaseType,
                TypeCategory = c.Category.ToString(),
                MaxLength = c.MaxLength,
                Precision = c.Precision,
                Scale = c.Scale,
                IsNullable = c.IsNullable,
                IsPrimaryKey = pkCols.Contains(c.Name),
                IsForeignKey = refs.Count > 0,
                References = refs,
                IsUnique = singleUnique.Contains(c.Name),
                IsIndexed = indexed.Contains(c.Name),
                IsIdentity = c.IsIdentity,
                Identity = c.IsIdentity ? new IdentityEntry(c.IdentitySeed, c.IdentityIncrement) : null,
                IsComputed = c.IsComputed,
                ComputedDefinition = scrub.Scrub(c.ComputedDefinition),
                IsPersisted = c.IsPersisted,
                Default = c.DefaultDefinition is null ? null : new DefaultEntry(c.DefaultConstraintName, scrub.Scrub(c.DefaultDefinition)),
                Collation = c.Collation,
                IsRowGuid = c.IsRowGuid,
                IsSparse = c.IsSparse,
                GeneratedAlwaysType = c.GeneratedAlwaysType,
                Description = scrub.Scrub(c.Description),
                DescriptionSource = c.Description is null ? null : descSource,
                ExtendedProperties = scrub.Scrub(c.ExtendedProperties),
                DataClassification = c.DataClassification,
                Sensitivity = ToEntry(s, sanitized),
                MermaidType = NonWordRegex().Replace(c.BaseType, "_"),
                MermaidKeys = keys,
            };
        }).ToList();

        var foreignKeys = table.ForeignKeys.Select(fk => new ForeignKeyEntry
        {
            Name = fk.Name,
            Columns = fk.Columns,
            References = End(fk.ReferencedSchema, fk.ReferencedTable, fk.ReferencedColumns),
            OnDelete = fk.OnDelete,
            OnUpdate = fk.OnUpdate,
            IsEnabled = !fk.IsDisabled,
            IsTrusted = !fk.IsNotTrusted,
            Description = scrub.Scrub(fk.Description),
            Derived = DeriveRelationship(fk, table),
        }).ToList();

        var referencedBy = incoming.Select(fk => new ReferencedByEntry
        {
            Name = fk.Name,
            From = End(fk.Schema, fk.Table, fk.Columns),
            ReferencedColumns = fk.ReferencedColumns,
            OnDelete = fk.OnDelete,
            OnUpdate = fk.OnUpdate,
            IsEnabled = !fk.IsDisabled,
            Derived = DeriveRelationship(fk, tablesByName.GetValueOrDefault($"{fk.Schema}.{fk.Table}")),
        }).ToList();

        var outgoingTargets = table.ForeignKeys.Select(f => $"{f.ReferencedSchema}.{f.ReferencedTable}").Where(n => n != table.FullName).ToList();
        var incomingSources = incoming.Select(f => $"{f.Schema}.{f.Table}").Where(n => n != table.FullName).ToList();

        return new TableDocument
        {
            Meta = meta,
            Table = new TableSection
            {
                Schema = table.Schema,
                Name = table.Name,
                FullName = table.FullName,
                ObjectId = table.ObjectId,
                CreateDate = table.CreateDate,
                ModifyDate = table.ModifyDate,
                RowCount = table.ReportedRowCount,
                RowCountSource = table.RowCountSource,
                TemporalType = table.TemporalType,
                IsPartitioned = table.IsPartitioned,
                Description = scrub.Scrub(table.Description),
                DescriptionSource = table.Description is null ? null : descSource,
                ExtendedProperties = scrub.Scrub(table.ExtendedProperties),
            },
            Columns = columns,
            PrimaryKey = table.PrimaryKey is { } pk ? Key(pk, scrub) : null,
            UniqueConstraints = table.UniqueConstraints.Select(k => Key(k, scrub)).ToList(),
            ForeignKeys = foreignKeys,
            ReferencedBy = referencedBy,
            Indexes = table.Indexes.Select(i => new IndexEntry
            {
                Name = i.Name,
                Type = i.Type,
                IsUnique = i.IsUnique,
                IsPrimaryKey = i.IsPrimaryKey,
                IsUniqueConstraint = i.IsUniqueConstraint,
                IsDisabled = i.IsDisabled,
                KeyColumns = i.KeyColumns.Select(k => new IndexKeyEntry(k.Name, k.IsDescending ? "DESC" : "ASC")).ToList(),
                IncludedColumns = i.IncludedColumns,
                FilterDefinition = scrub.Scrub(i.FilterDefinition),
                Definition = scrub.Scrub(i.Definition),
                Description = scrub.Scrub(i.Description),
            }).ToList(),
            CheckConstraints = table.CheckConstraints.Select(c => new CheckConstraintEntry
            {
                Name = c.Name,
                Definition = scrub.Scrub(c.Definition)!,
                Column = c.Column,
                IsEnabled = !c.IsDisabled,
                IsTrusted = !c.IsNotTrusted,
                Description = scrub.Scrub(c.Description),
            }).ToList(),
            DefaultConstraints = table.Columns.Where(c => c.DefaultDefinition is not null)
                .Select(c => new DefaultConstraintEntry(c.DefaultConstraintName, c.Name, scrub.Scrub(c.DefaultDefinition))).ToList(),
            Triggers = table.Triggers.Select(t => new TriggerEntry
            {
                Name = t.Name,
                Timing = t.Timing,
                Events = t.Events,
                Level = t.Level,
                IsEnabled = !t.IsDisabled,
                Definition = scrub.Scrub(t.Definition),
                Description = scrub.Scrub(t.Description),
            }).ToList(),
            Dependencies = new DependenciesEntry
            {
                UsedBy = table.DependentObjects
                    .OrderBy(d => d.Type).ThenBy(d => d.Schema).ThenBy(d => d.Name)
                    .Select(d => new DependentEntry(d.Schema, d.Name, $"{d.Schema}.{d.Name}", d.Type, d.ReferencedColumns))
                    .ToList(),
                Note = snapshot.Database.Provider == "SqlServer"
                    ? "From sys.sql_expression_dependencies; dynamic SQL references are not detected."
                    : "From pg_depend; only views and SQL-standard routine bodies are tracked by PostgreSQL.",
            },
            Derived = new TableDerived
            {
                MermaidEntity = MermaidEntity(table.Schema, table.Name),
                MermaidRelationships = foreignKeys.Select(f => f.Derived.Mermaid)
                    .Concat(referencedBy.Select(r => r.Derived.Mermaid)).Distinct().ToList(),
                NeighbourTables = outgoingTargets.Concat(incomingSources).Distinct().Order().ToList(),
                SensitiveColumnCount = sensitivity.Values.Count(s => s.IsSensitive),
                HasPrimaryKey = table.PrimaryKey is not null,
                IsRootTable = outgoingTargets.Count == 0 && incomingSources.Count > 0,
                IsLeafTable = outgoingTargets.Count > 0 && incomingSources.Count == 0,
            },
        };
    }

    public static RelationshipEntry BuildRelationship(ForeignKeyInfo fk, TableInfo? child, Func<string, string>? scrub = null) => new()
    {
        Name = fk.Name,
        From = End(fk.Schema, fk.Table, fk.Columns),
        To = End(fk.ReferencedSchema, fk.ReferencedTable, fk.ReferencedColumns),
        OnDelete = fk.OnDelete,
        OnUpdate = fk.OnUpdate,
        IsEnabled = !fk.IsDisabled,
        IsTrusted = !fk.IsNotTrusted,
        IsSelfReference = fk.Schema == fk.ReferencedSchema && fk.Table == fk.ReferencedTable,
        Description = scrub.Scrub(fk.Description),
        Derived = DeriveRelationship(fk, child),
    };

    /// <summary>The column's classification; <paramref name="sanitized"/> false turns "mask" into "notMasked", as in the data file.</summary>
    public static SensitivityEntry ToEntry(ColumnSensitivity s, bool sanitized = true) => new()
    {
        Category = s.Category.ToString(),
        SampleHandling = !sanitized && s.Action == ColumnAction.Mask ? "notMasked" : s.Action.ToString().ToLowerInvariant(),
        Source = s.Source,
        Reason = s.Reason,
    };

    private static RelationshipEnd End(string schema, string table, List<string> columns) =>
        new(schema, table, $"{schema}.{table}", columns);

    private static KeyEntry Key(KeyConstraintInfo k, Func<string, string>? scrub) => new()
    {
        Name = k.Name,
        Columns = k.Columns,
        IsClustered = k.IsClustered,
        Description = scrub.Scrub(k.Description),
    };
}
