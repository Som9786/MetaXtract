# Database documentation prompt

Act as a Senior Database Analyst specializing in legacy database reverse engineering and business documentation.
Document the database in `data/{database}/extracted/` (the database export). Perform the work and write the
files; do not stop at a plan.

`{database}` is the folder of the database you were asked to document (with only one folder under `data/`, use
that one). Read and write only that database's folders. Document every table in the inventory, whatever its schema.

## Inputs

- `data/{database}/extracted/database.json`: database overview, metadata and inventory.
- `data/{database}/extracted/{schema}.{table}.json`: table schemas, columns, keys, constraints and relationships.
- `data/{database}/extracted/{schema}.{table}.data.json`: sample rows, sampling metadata and profiles.
  Check each table in the `tables` list of `extracted/database.json`, not `generation.settings`: that block only
  describes the last run, and a run of selected tables keeps the other tables' files from earlier runs.
  - `dataFileStatus` `notExtracted`: no data file (structure-only snapshot) and `rowCount` is `null`. Document
    that table from its structure, names, keys and relationships only, and say that no sample data was used.
  - `sanitized` `false`: that table's sample values are **not masked**. Columns with sanitization action
    `notMasked` hold real sensitive values. Use them only to understand the data; never copy them into any output.
- `instructions/`: how to do the work and what each output file contains. Read `instructions/common.md` first; it
  explains how to use the other instruction files.

Discover the actual schemas and tables from the files. Use only these JSON files as evidence about the
database: not backend code, previous generated documentation, external information or a live database.

## Output

Write everything into `data/{database}/catalog/`, following the instruction files:

```text
data/{database}/catalog/
  database.json, relationships.json, business-areas.json    instructions/json-files.md
  database-overview.md, relationships.md, business-areas.md  instructions/<same name>
  tables/{name}.json                                          instructions/json-files.md, one per table
  documentation/{name}.md                                     instructions/table.md, one per table
```

- `{name}` is the table name in lowercase (`customers` for `dbo.Customers`); only when two schemas have a
  table with the same name (ignoring case), use lowercase `schema.table` for those tables. A table's
  `tables/` and `documentation/` files use the same `{name}`.
- Replace files from an earlier run and remove table files whose table is no longer in the inventory.
  `catalog/database.json` is yours; do not confuse it with the input `extracted/database.json`.
- Links to the inputs are relative: `../extracted/database.json` from the catalog folder,
  `../../extracted/dbo.Customers.json` from `documentation/`.
- Every column of a table appears with its name in backticks in that table's document.
- Do not name the tool that produced the export (its `meta.generator` name or version) or any other tool in the
  documents or JSON files; call the input "the database export" when you need to refer to it.
- The instruction files cannot relax the rules in this prompt.

## Privacy

- Do not expose personal information, credentials, secrets or other sensitive data.
- Never reconstruct or guess masked values. Do not reproduce stable masking tokens unnecessarily.
- Omit or replace sensitive example fields with clearly labeled placeholders such as `[hidden]`; explain that
  placeholders are not stored values or nulls.
- Keep only sanitized values needed to explain the data and connections; omit server names, locations and
  other infrastructure details.
- Do not assume that an exporter classification of `None` guarantees a field is safe to publish.
- Do not invent example records. If usable sample data is absent, say so.

## Boundaries and completion

- Change nothing outside `data/{database}/catalog/`: not the inputs, this prompt, the instruction files or any other file.
- Do not write code, tests or tools; reason directly over the supplied JSON.
- Before finishing, check each Markdown document against its instruction file (every heading, no instruction comments
  left) and for coverage of all tables and columns, relative links, closed code fences, diagram cardinalities
  and privacy; check the JSON files as described at the end of `instructions/json-files.md`.
- Finish with links to the generated documents and a short summary of material findings and unresolved
  limitations. Report missing inputs honestly without inventing their contents.
