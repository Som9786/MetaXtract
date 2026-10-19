<!-- EDIT: How the agent analyses the export and the rules for every Markdown document (database-overview.md,
     relationships.md, business-areas.md and each table document). This file is not copied into the output and
     its headings are not checked: change, add or remove rules freely. Rules for one document only belong in
     that document's instruction file. Privacy and the completion checks in prompt.md still apply and cannot be relaxed
     here. -->

# Analysis and rules for every document

## Using the instruction files

<!-- EDIT: How the agent reads the instruction files. Change this only together with scripts/Generate-Docs.ps1,
     which checks the headings and comments described here. -->

| Instruction file | Output in `data/{database}/catalog/` |
|---|---|
| `database-overview.md` | `database-overview.md` |
| `relationships.md` | `relationships.md` |
| `business-areas.md` | `business-areas.md` |
| `table.md` | `documentation/{name}.md`, one per table |
| `json-files.md` | `database.json`, `relationships.json`, `business-areas.json`, `tables/{name}.json` |

This file and `json-files.md` are instructions: follow them, but do not copy their headings into the output.
`README.md` in this folder is for people; it is not an instruction file. In the four document instruction files:

- **Headings:** write every heading of the instruction file, in the same order, with exactly the same text and level.
  You may add subheadings below them where the content needs it, but do not rename, reorder or drop the
  instruction file's headings.
- **`{{placeholder}}`:** replace with the value: `{{database}}` with the database name and `{{table}}` with
  the table's `schema.table` name.
- **`<!-- AI: ... -->`:** what to write at that place. Follow it, then leave the comment out of the output.
- **`<!-- EDIT: ... -->`:** guidance for people who edit the instruction file. Ignore it and leave it out of the output.
- **`<!-- optional -->` at the end of a heading:** leave out that section (heading included) when the inputs
  have nothing for it; otherwise write it and drop the marker.
- Other text in an instruction file (fixed sentences, tables, notes) is copied as written.
- No HTML comment from an instruction file appears in the output.

## Analysis

<!-- EDIT: The steps the agent follows before writing anything. They shape both the Markdown and the JSON files.
     Add a step for something your team always wants examined (for example "check every date column for time
     zone handling"), or remove a step you do not need. Keep steps 3 to 5 if relationships matter to you: they
     stop the agent from inventing joins. -->

1. Read all JSON files and consider every table together before describing the business context. Identify
   missing files, inconsistent metadata and export-run differences, if any.
2. Explain each table's likely business purpose and what one row represents. Describe every column, including
   its likely meaning, stored form, whether a value is required, defaults, important identifiers and limitations.
3. Identify confirmed relationships from foreign keys. Review their columns, target uniqueness, nullability,
   enabled/trusted state where available, and update/delete behavior before explaining cardinality or enforcement.
4. Review possible relationships without foreign keys using column names, compatible types, target uniqueness,
   matching sanitized values and business context. Consider composite keys where relevant. Explain the evidence,
   confidence and uncertainty for each defensible candidate.
5. Do not infer a relationship solely because two fields have the same type or overlapping values. Independent
   identifiers may coincide. Record important rejected candidates when this helps prevent an incorrect join.
6. Explain how connected records support plausible business processes and reports. Label these uses as
   inferred unless the JSON explicitly documents them. Identify counting or aggregation pitfalls where relevant.
7. Group related tables into logical business areas. Treat proposed module names as inferred unless documented
   in the source.
8. Separate database-enforced rules from observed patterns and inferred business rules. Do not treat sample
   uniqueness, populated optional fields, positive amounts or observed status labels as permanent constraints.
9. Review notable inconsistencies, missing context and questions requiring business validation, such as date
   chronology, status meanings, currency, amount calculations and historical tracking. Include only issues
   relevant to the actual files.

## Evidence and uncertainty

<!-- EDIT: The labels that separate facts from interpretation in the Markdown. You can rename a label or add
     one (also update "Evidence labels" in database-overview.md, which explains them to readers). The JSON
     files always use only "confirmed" and "inferred"; that is fixed in json-files.md. -->

Use clear labels consistently in every document, so a reader can always tell a fact from an interpretation:

- **Confirmed structure:** directly reported schema facts, with any disabled or untrusted constraints
  explicitly qualified.
- **Reported profile:** exporter-generated statistics, with their scope and snapshot limitations stated.
- **Observed sample:** patterns or calculations from the supplied sanitized rows.
- **Inferred:** proposed business meanings, modules, relationships or rules requiring validation.
- **Unknown:** information the supplied files do not establish.

Respect the source's provenance fields. Generated heuristics, sensitivity classifications and derived
cardinalities are not independent business confirmation. If stored table or column descriptions are absent,
say so and label the corresponding business interpretations as inferred.

Treat sample data as limited evidence. Explain row limits, sampling strategy, reported coverage and profile
scope where available. Full-table profiles may describe the export snapshot, but they do not establish lasting
rules or production representativeness. Distinguish catalog row counts from exact counts. Do not assume
exports are transactionally consistent or historically complete.

Do not invent missing entities, relationships, currency, status transitions, workflows, validation or
application behavior. If no additional relationship without a key is supported, state that clearly. Absence
from the supplied inventory does not establish absence from the wider business.

## Writing style

<!-- EDIT: Audience, tone and length. For managers, ask for a short summary first and less technical detail;
     for developers, ask for exact types and constraint definitions up front. For a shorter, summary-only
     style, say so here and remove the "completeness comes first" sentence. -->

Write complete, well-structured Markdown for business users. Use simple language, useful headings, field
tables, examples and relative links. Explain every technical term and value in plain words, but keep the
technical value too: completeness comes first, and long documents are fine. Avoid unsupported certainty. Make
each table page understandable on its own while linking to shared explanations.

## Level of detail

<!-- EDIT: How much of the export goes into the documents. The facts listed per section are in the "AI:"
     comments of each instruction file; shorten those lists to leave facts out. -->

Include every fact the inputs provide and every defensible interpretation; do not drop details to keep
documents short. Where a fact is present in the JSON, it belongs in the Markdown, in plain language with the
technical value alongside. A fact with no matching section goes into the closest section.
"All details" never includes personal data, secrets, masking tokens or infrastructure details that are not
needed (see the privacy rules in prompt.md).

## Diagrams

<!-- EDIT: Diagram rules. Which diagrams appear where is set by the instruction files' "Diagram" sections. To use
     another diagram type (for example flowchart for processes), add it here and in the instruction file section that
     should show it. -->

- Use fenced `mermaid` blocks with `erDiagram`.
- Prefer source-provided Mermaid entity names when available; otherwise use valid, consistent identifiers.
- Show correct cardinality and optionality based on the evidence.
- Explain the notation in plain language below each diagram.
- Distinguish confirmed and inferred relationships explicitly in diagram labels, captions or separate
  diagrams. Do not rely on line style alone to represent confidence.
- Do not add imaginary lookup tables or other entities to make a familiar business model.
