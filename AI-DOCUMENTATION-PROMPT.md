# Reusable database documentation prompt

Copy the prompt below into your coding assistant, or ask it: **“Follow `AI-DOCUMENTATION-PROMPT.md` to generate the database documentation.”** Adjust the input and output paths if needed. This prompt applies to all tables in the supplied JSON inventory, not just a particular schema or database.

---

Act as a Senior Database Analyst specializing in legacy database reverse engineering and business documentation.

Analyze all existing JSON files in `data/{database}/extracted/` (the MetaXtract export) together and produce two sets of output. Perform the work and write the requested files; do not stop at a plan.

Each database has its own folder under `data/`. `{database}` stands for the folder of the database you were
asked to document (Generate-Docs names it; with only one folder under `data/`, use that one). Read and write
only that database's folders.

1. **Markdown documentation** with every detail the inputs support, written so business users can understand it.
2. **UI data files** (JSON) for the SEH_Intelligence_Platform UI, containing only facts about the database itself.

## Inputs

- `data/{database}/extracted/database.json`: database overview, metadata and inventory.
- `data/{database}/extracted/{schema}.{table}.json`: table schemas, columns, keys, constraints and relationships.
- `data/{database}/extracted/{schema}.{table}.data.json`: sanitized sample rows, sampling metadata and profiles.

Discover the actual schemas and tables from the files. Do not assume that every schema is `dbo`, that only Customers and Orders exist, or that previous documentation describes the current inputs correctly.

Use only the existing JSON files as evidence about the database. Do not use backend code, previous generated Markdown, external information or a live database to fill gaps. Follow applicable workspace instructions.

## Analysis

1. Read all JSON files and consider every table together before describing the business context. Identify missing files, inconsistent metadata and export-run differences, if any.
2. Explain each table's likely business purpose and what one row represents. Describe every column, including its likely meaning, stored form, whether a value is required, defaults, important identifiers and limitations.
3. Identify confirmed relationships from foreign keys. Review their columns, target uniqueness, nullability, enabled/trusted state where available, and update/delete behavior before explaining cardinality or enforcement.
4. Review possible relationships without foreign keys using column names, compatible types, target uniqueness, matching sanitized values and business context. Consider composite keys where relevant. Explain the evidence, confidence and uncertainty for each defensible candidate.
5. Do not infer a relationship solely because two fields have the same type or overlapping values. Independent identifiers may coincide. Record important rejected candidates when this helps prevent an incorrect join.
6. Explain how connected records support plausible business processes and reports. Label these uses as inferred unless the JSON explicitly documents them. Identify counting or aggregation pitfalls where relevant.
7. Group related tables into logical business areas. Treat proposed module names as inferred unless documented in the source.
8. Separate database-enforced rules from observed patterns and inferred business rules. Do not treat sample uniqueness, populated optional fields, positive amounts or observed status labels as permanent constraints.
9. Review notable inconsistencies, missing context and questions requiring business validation, such as date chronology, status meanings, currency, amount calculations and historical tracking. Include only issues relevant to the actual files.

## Evidence and uncertainty

Use clear labels consistently:

- **Confirmed structure:** directly reported schema facts, with any disabled or untrusted constraints explicitly qualified.
- **Reported profile:** exporter-generated statistics, with their scope and snapshot limitations stated.
- **Observed sample:** patterns or calculations from the supplied sanitized rows.
- **Inferred:** proposed business meanings, modules, relationships or rules requiring validation.
- **Unknown:** information the supplied files do not establish.

Respect the source's provenance fields. Generated heuristics, sensitivity classifications and derived cardinalities are not independent business confirmation. If stored table or column descriptions are absent, say so and label the corresponding business interpretations as inferred.

Treat sample data as limited evidence. Explain row limits, sampling strategy, reported coverage and profile scope where available. Full-table profiles may describe the export snapshot, but they do not establish lasting rules or production representativeness. Distinguish catalog row counts from exact counts. Do not assume exports are transactionally consistent or historically complete.

Do not invent missing entities, relationships, currency, status transitions, workflows, validation or application behavior. If no additional relationship without a key is supported, state that clearly. Absence from the supplied inventory does not establish absence from the wider business.

## Required output files

Write everything into `data/{database}/catalog/` in the repository root. Database-level files go directly in that
folder; table files go in two subfolders.

```text
data/{database}/catalog/
  database.json             UI data: database, counts, documents, tables
  relationships.json        UI data: all relationships
  business-areas.json       UI data: business areas
  database-overview.md      database-level Markdown
  relationships.md
  business-areas.md
  tables/
    {name}.json             one UI data file per table
  documentation/
    {name}.md               one detailed Markdown document per table
```

**Table file names (`{name}`):** the table name in lowercase, for example `customers` for `dbo.Customers`.
Only when two schemas contain a table with the same name (ignoring case), use lowercase `schema.table` for
those tables, for example `sales.customers` and `crm.customers`. Use the same `{name}` for a table's
`tables/` and `documentation/` files.

Create or update:

- `data/{database}/catalog/database.json` — UI data for the whole database (see [UI data files](#ui-data-files)).
- `data/{database}/catalog/relationships.json` — UI data for all relationships.
- `data/{database}/catalog/business-areas.json` — UI data for the business areas.
- `data/{database}/catalog/database-overview.md`
- `data/{database}/catalog/relationships.md`
- `data/{database}/catalog/business-areas.md`
- `data/{database}/catalog/tables/{name}.json` — UI data for every table in the supplied inventory.
- `data/{database}/catalog/documentation/{name}.md` — one detailed document for every table in the supplied inventory.

The catalog describes one database at a time: replace files from an earlier run and remove table files whose
table is no longer in the inventory. Do not confuse `data/{database}/catalog/database.json` (UI data written by you)
with the input `data/{database}/extracted/database.json` (written by the exporter). Never write into `data/{database}/extracted/`. Links from the
Markdown to the input files are relative, for example `../extracted/database.json` from `data/{database}/catalog/` and
`../../extracted/dbo.Customers.json` from `data/{database}/catalog/documentation/`.

The Markdown files are the complete documentation: include all possible details. The UI data files are a
compact, database-only view of the same facts and interpretations for the SEH_Intelligence_Platform UI.

### Level of detail in the Markdown

Include every fact the inputs provide and every defensible interpretation; do not drop details to keep
documents short. Where a fact is present in the JSON, it belongs in the Markdown, in plain language with the
technical value alongside. This includes, where available:

- Database: name, provider, product version, edition, collation, compatibility level, creation date,
  descriptions and extended properties, and every summary count (schemas, tables, columns, rows,
  relationships, indexes, unique/check/default constraints, triggers, views, procedures, functions,
  documented tables and columns, sensitive columns), plus tables without primary keys, without
  relationships, empty tables, largest tables and root tables.
- Schemas: owner, description and object counts.
- Tables: type, object id, creation and modification dates, row count and its source, temporal and
  partitioning settings, descriptions and extended properties.
- Columns: ordinal, data type and full type, length/precision/scale, nullability, primary/foreign/unique
  flags, identity seed and increment, computed definitions and persistence, defaults, collation, row-GUID
  and sparse flags, generated-always type, descriptions, data classification and sensitivity category.
- Keys, indexes (type, columns, included columns, filters, uniqueness), unique/check/default constraints
  (with their definitions), triggers (events, timing, enabled state and a plain-language summary of their
  logic), dependencies and programmable objects (views, procedures, functions).
- Relationships: name, columns, enabled/trusted state, update/delete rules, self-references and derived
  cardinality and optionality.
- Profiles and samples: row limits, sampling strategy, coverage, null counts, distinct counts, min/max,
  lengths and top values, always with their scope.
- Export run: generation date, run id, settings, warnings and errors that affect interpretation.

Privacy rules in [Privacy and examples](#privacy-and-examples) still apply: "all details" never includes
personal data, secrets, masking tokens or infrastructure details that are not needed.

### Database overview

Include:

- Plain-language business summary, with inferred context identified.
- Source inventory, export date/run information when present, scope and limitations.
- Table inventory and links to the other generated documents.
- Evidence-label guide.
- Overall Mermaid ER diagram.
- Important structural safeguards, observed patterns and validation questions.
- Relevant boundaries: what these files can and cannot explain.

### Relationships

Include:

- Separate confirmed relationships and defensible inferred relationships.
- Exact source and target fields, cardinality, optionality and enforcement details.
- Evidence, confidence and uncertainty for each inferred relationship.
- A review of relevant candidates that were rejected or remain unsupported.
- Sanitized examples of record connections where available.
- Guidance on interpreting joins and reports in business language.
- Mermaid ER diagrams and questions requiring validation.

### Business areas

Include:

- Logical groupings with every table assigned or explicitly discussed.
- Business purpose, supporting evidence and uncertainties for each grouping.
- How tables connect within and across areas.
- Plausible use cases and processes, clearly labeled as inferred.
- Relevant reporting opportunities, limitations and Mermaid diagrams.

### Each table document

Include:

- Business purpose, proposed business area and meaning of one record.
- Key facts, identifiers and available sample/profile coverage.
- A field guide covering every column, with inferred meanings separated from confirmed storage rules.
- Incoming and outgoing relationships, including qualified inferred candidates.
- Confirmed constraints/defaults and their practical meaning.
- Inferred business rules, their evidence and uncertainties.
- Meaningful sanitized examples taken from the supplied rows, if available.
- Sample/profile observations with explicit scope.
- Common business use cases, labeled appropriately.
- Mermaid ER diagram showing the table and relevant neighbors. For an isolated table, show its entity without inventing connections.
- Relevant index, trigger and dependency facts translated into practical terms; do not confuse a constraint dependency with another table relationship.
- Assumptions and questions requiring business validation.
- Relative links to source JSON and related documentation.

## UI data files

The SEH_Intelligence_Platform UI reads these files directly. They hold **only database facts and their
business meaning**, so the UI can show them without further processing.

The UI shows an overview, a Documentation page that renders the Markdown files, a Relationships page,
Table Details, and a table list grouped by business area (or all tables) with counts. The files below
provide exactly that.

**Leave out of the UI files:** sample rows and example values, profile statistics, masking tokens,
generator/run metadata (run ids, generation times, settings, warnings), `aiGuidance`, provenance blocks,
paths to the input JSON, server or host names and any other infrastructure details, and Markdown or
Mermaid text. Do not copy the input JSON wholesale. The only paths allowed are the `documents` entries
(generated Markdown) and each table's `detailsPath` (its `tables/{name}.json` file).

**Rules:**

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

`documents` lists every generated Markdown file, overview documents first and then one entry per table in
the same order as `tables`; `path` and `detailsPath` are relative to `data/{database}/catalog/`. Every table belongs to exactly one
business area in `business-areas.json`, and its `businessArea` in `database.json` and in its
`tables/{name}.json` file names that same area; use an area such as "Other" only when no grouping is
defensible, and explain it in `business-areas.md`. `foreignKey` is `null` for columns that do not reference
another table. For a relationship from a composite key, list every column in order. `relatedTables` in
`database.json` lists confirmed and inferred neighbours together; `relationships.json` says which is which,
and every relationship there also appears, from each side, in the two tables' `tables/{name}.json` files.

## Diagram requirements

- Use fenced `mermaid` blocks with `erDiagram`.
- Prefer source-provided Mermaid entity names when available; otherwise use valid, consistent identifiers.
- Show correct cardinality and optionality based on the evidence.
- Explain the notation in plain language.
- Distinguish confirmed and inferred relationships explicitly in diagram labels, captions or separate diagrams. Do not rely on line style alone to represent confidence.
- Do not add imaginary lookup tables or other entities to make a familiar business model.

## Privacy and examples

- Do not expose personal information, credentials, secrets or other sensitive data.
- Never reconstruct or guess masked values. Do not reproduce stable masking tokens unnecessarily.
- Omit or replace sensitive example fields with clearly labeled editorial placeholders such as `[hidden]`; explain that placeholders are not stored values or nulls.
- Retain only appropriate sanitized values needed to explain the data and connections. Omit unnecessary identifying locations or infrastructure details.
- Do not assume that an exporter classification of `None` guarantees a field is safe to publish.
- Do not invent example records. If usable sample data is absent, document that limitation instead.

## Writing style

Write complete, well-structured Markdown for business users. Use simple language, useful headings, field tables, examples and relative links. Explain every technical term and value in plain words, but keep the technical value too: completeness comes first, and long documents are fine. Avoid unsupported certainty. Make each table page understandable on its own while linking to shared explanations.

## Boundaries and completion

- Modify only the requested Markdown documentation and UI data files under `data/{database}/catalog/`.
- Do not modify input JSON, this reusable prompt, the database, backend code or unrelated files.
- Do not create a relationship discovery algorithm, application feature or test cases.
- Use AI reasoning directly over the supplied JSON.
- Before finishing, review coverage of all tables and columns, source consistency, relative links, Markdown fences, diagram cardinalities and privacy handling. These are documentation checks, not new test cases.
- Check the UI data files: valid JSON, exactly the documented properties, one `tables/{name}.json` file and one `documentation/{name}.md` document per table, file names following the naming rule, every `detailsPath` existing, every table in `tables`, `documents` and exactly one business area of `business-areas.json` (matching each `businessArea` value), every column of each table present, `relatedTables`, `relationships.json` and the per-table `relationships` consistent in both directions, every `documents` path existing, evidence values only `confirmed` or `inferred`, and none of the excluded content (sample values, run metadata, server names, input paths).
- Verify that the input JSON files remain unchanged.
- Finish with links to the generated documents and a concise summary of material findings and unresolved limitations. Report missing inputs honestly without inventing their contents.
