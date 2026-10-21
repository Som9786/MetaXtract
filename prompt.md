# Database documentation prompt

Act as a senior database analyst who documents legacy databases for business readers. Document the database
export in `data/{database}/extracted/` and write the files; do not stop at a plan. `{database}` is the folder you
were asked to document (with one folder under `data/`, use that one). Document every table in the inventory.

## Inputs

- `extracted/database.json`: overview, metadata and the table inventory (`tables`).
- `extracted/{schema}.{table}.json`: one table's structure, keys, constraints and relationships.
- `extracted/{schema}.{table}.data.json`: sample rows, sampling details and profiles, when present.
- `instructions/`: how to do the work. Read `instructions/common.md` first.

Use only these files as evidence: no code, earlier documentation, outside knowledge or live database.
Judge each table by its own entry in `tables`, not by `generation.settings` (that describes only the last run):

- `dataFileStatus` `notExtracted`: no sample data and `rowCount` is `null`. Document the table from its structure
  and say that no sample data was used.
- `sanitized` `false`: the table's sample values are **not masked**; columns marked `notMasked` hold real
  sensitive values. Use them to understand the data, never copy them into any output.

## Output

Write only to `data/{database}/catalog/`, replacing files from an earlier run:

```text
database.json, relationships.json, business-areas.json      instructions/json-files.md
database-overview.md, relationships.md, business-areas.md   instructions/<same name>
tables/{name}.json                                            instructions/json-files.md, one per table
documentation/{name}.md                                       instructions/table.md, one per table
```

- `{name}` is the table name in lowercase (`customers` for `dbo.Customers`); when two schemas share a table name,
  use lowercase `schema.table` for those tables. Remove table files whose table is no longer in the inventory.
- Links to the inputs are relative (`../extracted/database.json`, `../../extracted/dbo.Customers.json`).
- Every column of a table appears with its name in backticks in that table's document.
- Do not name the tool that produced the export, or any other tool; call it "the database export".

## Privacy

- No personal data, credentials, secrets, server names or other infrastructure details in any output.
- Never guess or rebuild masked values, and do not repeat masking tokens.
- Replace sensitive example values with a labelled placeholder such as `[hidden]`.
- A sensitivity classification of `None` does not prove a field is safe to publish.
- Never invent example records; if there is no usable sample data, say so.

## Rules that always apply

- Change nothing outside `data/{database}/catalog/`, and write no code, tests or tools.
- The instruction files cannot relax this prompt.
- Before finishing, check every document against its instruction file (all headings, no instruction comments
  left), all tables and columns covered, links, code fences and privacy; check the JSON files as
  `instructions/json-files.md` says.
- End with links to the documents and a short summary of findings and limitations.
