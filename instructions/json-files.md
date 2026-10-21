<!-- EDIT: The JSON files the SEH_Intelligence_Platform UI reads. The format is fixed (the UI and Generate-Docs rely on it); change only how the business text is written. See README.md. -->

# JSON files

These files hold **only database facts and their business meaning**, for the UI's overview, Documentation,
Relationships, Table Details and table list pages.

## Rules

- Valid JSON (UTF-8, no comments, no trailing commas), 2-space indentation, camelCase names.
- Exactly the properties below. `null` for a value the export does not establish, `[]` for an empty list; never
  omit a property or invent a value.
- Every interpretation has `evidence`: `"confirmed"` (schema fact: types, keys, constraints) or `"inferred"`
  (purposes, meanings, areas, relationships without a foreign key) unless the export stores it as a description.
- Business text (`summary`, `purpose`, `meaning`, `rules`, `text`) is one or two plain sentences, no Markdown.
- Leave out: sample rows and values, profile statistics, masking tokens, run metadata (ids, times, settings,
  warnings), `aiGuidance`, provenance blocks, input paths, server names, Markdown and Mermaid. Do not copy the
  input JSON. The only paths are `documents` entries and each table's `detailsPath`.
- Keep the content consistent with the Markdown documents.

## Files

### `data/{database}/catalog/database.json`

```json
{
  "database": {
    "name": "string",
    "provider": "SqlServer | PostgreSql",
    "productVersion": "string | null",
    "collation": "string | null",
    "summary": { "text": "string", "evidence": "confirmed | inferred" }
  },
  "counts": {
    "schemas": 0, "tables": 0, "columns": 0, "rows": 0, "relationships": 0,
    "indexes": 0, "views": 0, "procedures": 0, "functions": 0, "triggers": 0
  },
  "documents": [
    { "id": "database-overview", "title": "Database overview", "path": "database-overview.md", "table": null },
    { "id": "relationships", "title": "Relationships", "path": "relationships.md", "table": null },
    { "id": "business-areas", "title": "Business areas", "path": "business-areas.md", "table": null },
    { "id": "schema.table", "title": "Table display name", "path": "documentation/{name}.md", "table": "schema.table" }
  ],
  "tables": [
    {
      "id": "schema.table",
      "schema": "string",
      "name": "string",
      "businessArea": "string | null",
      "purpose": { "text": "string", "evidence": "confirmed | inferred" },
      "rowCount": 0,
      "rowCountExact": true,
      "columnCount": 0,
      "primaryKey": ["column"],
      "detailsPath": "tables/{name}.json",
      "relatedTables": ["schema.table"]
    }
  ]
}
```

### `data/{database}/catalog/relationships.json`

```json
{
  "relationships": [
    {
      "name": "string | null",
      "from": { "table": "schema.table", "columns": ["column"] },
      "to": { "table": "schema.table", "columns": ["column"] },
      "cardinality": "one-to-one | one-to-many | many-to-one | many-to-many",
      "fromRequired": true,
      "onDelete": "string | null",
      "onUpdate": "string | null",
      "enforced": true,
      "evidence": "confirmed | inferred",
      "meaning": "string"
    }
  ]
}
```

### `data/{database}/catalog/business-areas.json`

```json
{
  "businessAreas": [
    {
      "name": "string",
      "purpose": "string",
      "evidence": "inferred",
      "tables": ["schema.table"]
    }
  ]
}
```

### `data/{database}/catalog/tables/{name}.json`

```json
{
  "id": "schema.table",
  "schema": "string",
  "name": "string",
  "businessArea": "string | null",
  "purpose": { "text": "string", "evidence": "confirmed | inferred" },
  "recordMeaning": { "text": "string", "evidence": "confirmed | inferred" },
  "rowCount": 0,
  "rowCountExact": true,
  "primaryKey": ["column"],
  "columns": [
    {
      "ordinal": 1,
      "name": "string",
      "dataType": "full type, for example nvarchar(100)",
      "nullable": false,
      "primaryKey": false,
      "foreignKey": { "table": "schema.table", "column": "string" },
      "unique": false,
      "identity": false,
      "computed": "definition | null",
      "default": "definition | null",
      "sensitivity": "category | null",
      "meaning": { "text": "string", "evidence": "confirmed | inferred" }
    }
  ],
  "relationships": [
    {
      "direction": "outgoing | incoming",
      "relatedTable": "schema.table",
      "columns": ["column"],
      "relatedColumns": ["column"],
      "cardinality": "one-to-one | one-to-many | many-to-one | many-to-many",
      "evidence": "confirmed | inferred",
      "meaning": "string"
    }
  ],
  "indexes": [
    { "name": "string", "columns": ["column"], "includedColumns": ["column"], "unique": false, "clustered": false, "filter": "string | null" }
  ],
  "constraints": [
    { "name": "string", "type": "primaryKey | foreignKey | unique | check | default", "columns": ["column"], "definition": "string | null", "enforced": true }
  ],
  "triggers": [
    { "name": "string", "events": ["INSERT | UPDATE | DELETE"], "timing": "AFTER | INSTEAD OF", "enabled": true, "summary": "string" }
  ],
  "businessRules": [
    { "text": "string", "evidence": "confirmed | inferred" }
  ]
}
```


## Consistency

- `documents`: the three overview documents first, then one entry per table in the order of `tables`. `path` and
  `detailsPath` are relative to `data/{database}/catalog/`.
- Each table is in exactly one area of `business-areas.json`, and its `businessArea` in `database.json` and in
  `tables/{name}.json` names that area. Use "Other" only when no grouping is defensible, and explain it in
  `business-areas.md`.
- `foreignKey` is `null` for a column that references nothing. A composite key lists every column in order.
- `rowCount` is the export's `table.rowCount`; when it is `null` (structure-only), `rowCountExact` and
  `counts.rows` are `null` too.
- `relationships.json` lists every foreign key of the export once as `"confirmed"`, plus defensible `"inferred"`
  ones. Each also appears, from both sides, in the two tables' `tables/{name}.json`; `relatedTables` lists
  confirmed and inferred neighbours together.
- A snapshot of selected tables: keep foreign keys to or from tables outside it in `relationships.json` and in the
  snapshot table's own file, but give outside tables no entry, file or document. Infer relationships only between
  tables in the snapshot.

## Before finishing

Check: valid JSON with exactly these properties; one `tables/{name}.json` and one `documentation/{name}.md` per
table, named by the naming rule; every `detailsPath` and `documents` path exists; every table in `tables`,
`documents` and one business area; every column present; relationships consistent in both directions; evidence
only `confirmed` or `inferred`; none of the content listed under Leave out.
