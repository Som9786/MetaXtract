<!-- EDIT: The JSON files the agent writes; the SEH_Intelligence_Platform UI reads them directly. Unlike the document
     instruction files, their format is fixed: the UI expects exactly these properties and Generate-Docs checks them.
     Change a property name or add/remove a file only together with the UI and scripts/Generate-Docs.ps1.
     What you can safely change: how the business text (summary, purpose, meaning, rules) is written.
     Headings here are not checked and not copied anywhere. -->

# JSON files

The SEH_Intelligence_Platform UI reads these files directly. They hold **only database facts and their
business meaning**, so the UI can show them without further processing.

The UI shows an overview, a Documentation page that renders the Markdown files, a Relationships page,
Table Details, and a table list grouped by business area (or all tables) with counts. The files below
provide exactly that.

## What to leave out

<!-- EDIT: Privacy and size rules for the JSON files. You can add more to leave out; do not remove items, Generate-Docs checks several of them. -->

Leave out of the JSON files: sample rows and example values, profile statistics, masking tokens,
generator/run metadata (run ids, generation times, settings, warnings), `aiGuidance`, provenance blocks,
paths to the input JSON, server or host names and any other infrastructure details, and Markdown or
Mermaid text. Do not copy the input JSON wholesale. The only paths allowed are the `documents` entries
(generated Markdown) and each table's `detailsPath` (its `tables/{name}.json` file).

## Rules

<!-- EDIT: You can change how the business text is written (length, tone). Keep the JSON rules and the evidence values: the UI and Generate-Docs rely on them. -->

- Valid JSON (UTF-8, no comments, no trailing commas), 2-space indentation, camelCase property names.
- Use exactly the properties below. Use `null` for a value the inputs do not establish and `[]` for an
  empty list; never omit a property and never invent values.
- Every interpretation carries an `evidence` value: `"confirmed"` (directly reported schema fact) or
  `"inferred"` (business meaning or relationship proposed from the evidence). Facts such as data types,
  keys and constraints are always `"confirmed"`; purposes, meanings, business areas and relationships
  without a foreign key are `"inferred"` unless the source stores them as descriptions.
- Business text (`summary`, `purpose`, `meaning`, `rules`) is short plain language: one or two sentences,
  no Markdown.
- Keep the content consistent with the Markdown documents.

## Files

### `data/{database}/catalog/database.json`

<!-- EDIT: The overview data the UI shows on its start page and table list. Adding a count or a table property needs a matching change in the UI to be shown. -->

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

<!-- EDIT: Feeds the Relationships page. Every relationship here must also appear in both tables' tables/{name}.json files (Generate-Docs checks this). -->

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

<!-- EDIT: Feeds the grouping of the table list. The areas must match business-areas.md and each table's businessArea. -->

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

<!-- EDIT: Feeds the Table Details page. Keep every column of the table in "columns" (Generate-Docs checks this). -->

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

<!-- EDIT: Rules that keep the files consistent with each other. Generate-Docs checks them; do not loosen them. -->

`documents` lists every generated Markdown file, overview documents first and then one entry per table in
the same order as `tables`; `path` and `detailsPath` are relative to `data/{database}/catalog/`. Every table belongs to exactly one
business area in `business-areas.json`, and its `businessArea` in `database.json` and in its
`tables/{name}.json` file names that same area; use an area such as "Other" only when no grouping is
defensible, and explain it in `business-areas.md`. `foreignKey` is `null` for columns that do not reference
another table. `rowCount` is the export's `table.rowCount`; in a schema-only snapshot it is `null`, and then
`rowCountExact` and `counts.rows` are `null` too. For a relationship from a composite key, list every column in order. `relatedTables` in
`database.json` lists confirmed and inferred neighbours together; `relationships.json` says which is which,
and every relationship there also appears, from each side, in the two tables' `tables/{name}.json` files.

`relationships.json` lists every foreign key of the export exactly once with `"evidence": "confirmed"`, plus
any defensible inferred relationships with `"evidence": "inferred"`. A snapshot can cover only selected tables:
keep a foreign key to or from a table outside the snapshot (it is a fact of the database), but that table gets
no entry in `tables`, no `tables/{name}.json` file and no document; the relationship then appears only in
`relationships.json` and in the snapshot table's own `tables/{name}.json` file. Infer relationships only between
tables in the snapshot.

## Before finishing

<!-- EDIT: The agent's own final check of the JSON files; it mirrors what Generate-Docs verifies. -->

- Check the JSON files: valid JSON, exactly the documented properties, one `tables/{name}.json` file and one `documentation/{name}.md` document per table, file names following the naming rule, every `detailsPath` existing, every table in `tables`, `documents` and exactly one business area of `business-areas.json` (matching each `businessArea` value), every column of each table present, `relatedTables`, `relationships.json` and the per-table `relationships` consistent in both directions, every `documents` path existing, evidence values only `confirmed` or `inferred`, and none of the excluded content (sample values, run metadata, server names, input paths).
