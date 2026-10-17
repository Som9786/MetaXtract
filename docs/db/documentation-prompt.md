# Reusable database documentation prompt

Copy the prompt below into your coding assistant, or ask it: **“Follow `docs/db/documentation-prompt.md` to generate the database documentation.”** Adjust the input and output paths if needed. This prompt applies to all tables in the supplied JSON inventory, not just a particular schema or database.

---

Act as a Senior Database Analyst specializing in legacy database reverse engineering and business documentation.

Analyze all existing JSON files in `docs/db/` together and create detailed Markdown documentation that business users can understand. Perform the work and write the requested files; do not stop at a plan.

## Inputs

- `docs/db/database.json`: database overview, metadata and inventory.
- `docs/db/{schema}.{table}.json`: table schemas, columns, keys, constraints and relationships.
- `docs/db/{schema}.{table}.data.json`: sanitized sample rows, sampling metadata and profiles.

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

Create or update:

- `docs/db/generated/database-overview.md`
- `docs/db/generated/relationships.md`
- `docs/db/generated/business-areas.md`
- `docs/db/generated/tables/{schema}.{table}.md` — one detailed document for every table in the supplied inventory.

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

Write detailed, well-structured Markdown for business users. Use simple language, useful headings, field tables, examples and relative links. Explain necessary technical terms. Avoid unsupported certainty and excessive technical detail. Make each table page understandable on its own while linking to shared explanations.

## Boundaries and completion

- Modify only the requested generated Markdown documentation.
- Do not modify input JSON, this reusable prompt, the database, backend code or unrelated files.
- Do not create a relationship discovery algorithm, application feature or test cases.
- Use AI reasoning directly over the supplied JSON.
- Before finishing, review coverage of all tables and columns, source consistency, relative links, Markdown fences, diagram cardinalities and privacy handling. These are documentation checks, not new test cases.
- Verify that the input JSON files remain unchanged.
- Finish with links to the generated documents and a concise summary of material findings and unresolved limitations. Report missing inputs honestly without inventing their contents.
