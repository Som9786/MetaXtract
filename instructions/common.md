<!-- EDIT: Rules for every Markdown document, and the settings most people change. See README.md in this folder. -->

# Analysis and rules for every document

## Settings

Change these lines to adjust all documents at once.

- **Audience:** business users. Explain technical terms in plain words and keep the technical value next to them.
- **Detail:** complete. Include every fact the export provides; long documents are fine.
- **Sample rows:** show at most 3 example rows per table or relationship.
- **Diagrams:** the overview shows all tables; each table page shows the table and its direct neighbours.
- **Business areas:** infer them from names, schemas and relationships.
- **Language:** English.

## Using the instruction files

`database-overview.md`, `relationships.md`, `business-areas.md` and `table.md` (one output per table) describe the
Markdown documents; `json-files.md` describes the JSON files. This file and `json-files.md` are not copied.
In the four document files:

- Write every heading, in the same order, with the same text and level. You may add subheadings.
- Replace `{{database}}` with the database name and `{{table}}` with the table's `schema.table`.
- `<!-- AI: ... -->` says what to write there. `<!-- EDIT: ... -->` is for people; ignore it.
- `<!-- optional -->` after a heading: leave the section out when the export has nothing for it.
- Copy any other text as written. No instruction comment may appear in the output.

## Analysis

1. Read all files and consider every table together before describing the business. Note missing files and
   inconsistent metadata.
2. For each table: its business purpose and what one row is. For each column: meaning, stored form, required or
   not, default and limits.
3. Confirmed relationships come from foreign keys. Check columns, target uniqueness, nullability,
   enabled/trusted state and delete/update rules before stating cardinality.
4. Possible relationships without a foreign key: use names, compatible types, target uniqueness, matching sample
   values and business sense, including composite keys. Give the evidence and confidence.
5. Never infer a relationship only from equal types or overlapping values. Record important rejected candidates.
6. Explain which business processes and reports the connected tables support (inferred), and counting pitfalls.
7. Group tables into business areas (inferred unless the export names them).
8. Keep database-enforced rules apart from observed patterns and inferred rules: sample uniqueness or filled
   optional fields are not constraints.
9. List inconsistencies and questions for the business that the files actually raise.

## Evidence labels

Label statements so readers can tell facts from interpretation:

- **Confirmed structure:** schema facts from the export (say when a constraint is disabled or untrusted).
- **Reported profile:** statistics from the export, with their scope.
- **Observed sample:** patterns in the sample rows.
- **Inferred:** proposed meanings, areas, relationships or rules that need validation.
- **Unknown:** what the files do not establish.

Classifications, heuristics and derived cardinalities in the export are not business confirmation. When the
export has no stored description, say so and label the meaning as inferred. Samples are limited: state row
limits, sampling strategy and coverage; catalog row counts are estimates. Do not invent entities,
relationships, currencies, workflows or application behaviour.

## Diagrams

- Use fenced `mermaid` blocks with `erDiagram`, using the export's Mermaid entity names where given.
- Show cardinality and optionality from the evidence, and explain the notation below each diagram.
- Mark inferred relationships in labels or captions, not by line style alone.
- Do not add tables that are not in the export.
