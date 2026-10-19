<!-- EDIT: Instruction file for data/{database}/catalog/documentation/{name}.md, one document per table.
     - Headings are written exactly as here, in this order; Generate-Docs reports a missing one.
     - Change a section: rewrite its "AI:" comment. Add one: a new heading with an "AI:" comment. Remove one:
       delete the heading and its comments. Write "optional" in a comment at the end of a heading if it may be left out.
     - "AI:" comments tell the agent what to write; "EDIT:" comments (like this one) are for you and ignored.
     - Rules for all documents (analysis, evidence, style, detail, diagrams) are in common.md.
     - Keep a section that lists every column with its name in backticks: Generate-Docs checks that each
       column of the table appears in this document. -->

# {{table}}

<!-- EDIT: The line under the title: where the table belongs and links to its sources. -->
<!-- AI: One line under the title: business area (linked to ../business-areas.md) and links to ../../extracted/{schema}.{table}.json and ../database-overview.md. -->

## Purpose

<!-- EDIT: What the table is for. Set the length here (for example "two sentences"). -->
<!-- AI: Business purpose of the table and what one record represents. Label inferences. -->

## Key facts

<!-- EDIT: Table-level facts. Remove items from the list to leave them out (for example object id or
     partitioning for business readers). -->
<!-- AI: Table of the table-level facts: schema, type, object id, creation and modification dates, row count and its source, primary key and other identifiers, temporal and partitioning settings, descriptions and extended properties, and the available sample and profile coverage. -->

## Field guide

<!-- EDIT: The column list; keep it (Generate-Docs checks every column appears in backticks). Change the
     columns of the table here, for example add "example value" or "used in reports", or move the technical
     details below the table to a separate section. -->
<!-- AI: Table with one row per column, in ordinal order: column name in backticks, data type and full type (length, precision, scale), nullable, primary/foreign/unique flags, default, plain-language meaning. Every column must be listed. Below the table, where present: identity seed and increment, computed definitions and persistence, collation, row-GUID and sparse flags, generated-always type, descriptions, data classification and sensitivity category. Keep confirmed storage rules (from the export) separate from inferred meanings. -->

## Relationships

<!-- EDIT: Links to other tables. Ask for only confirmed relationships here if inferred ones are not wanted. -->
<!-- AI: Outgoing and incoming relationships, confirmed and qualified inferred candidates, each with columns, cardinality, optionality, enabled/trusted state, update/delete rules and a link to the related table's document. Say so if the table has none. -->

## Constraints and defaults

<!-- EDIT: Rules the database enforces. Usually kept as is. -->
<!-- AI: Confirmed check, unique and default constraints with their definitions and practical meaning. -->

## Indexes, triggers and dependencies <!-- optional -->

<!-- EDIT: Technical objects. Delete this section for purely business documentation, or ask for the full
     trigger code here for developers. -->
<!-- AI: Indexes (type, columns, included columns, filters, uniqueness), triggers (events, timing, enabled state and a plain-language summary of their logic), dependencies and programmable objects (views, procedures, functions), in practical terms. Do not present a constraint dependency as a relationship with another table. -->

## Business rules

<!-- EDIT: Rules inferred from the data. Name rules your team wants checked here (for example "end date after
     start date"). -->
<!-- AI: Inferred business rules with their evidence and uncertainties. Separate database-enforced rules from observed patterns. -->

## Sample data and profile <!-- optional -->

<!-- EDIT: Sample rows and statistics. Set how many example rows to show here (for example "at most three"),
     or delete the section to keep sample values out of the documents. Privacy rules in prompt.md always apply. -->
<!-- AI: Sanitized examples from the sample rows, then profile observations: row limits, sampling strategy, coverage, null counts, distinct counts, min/max, lengths and top values, always stating their scope. Never invent records; if there are no samples, say so. -->

## Common uses

<!-- EDIT: How the table is used. Name processes or reports to cover here. -->
<!-- AI: Typical business use cases for this table, labeled as inferred. -->

## Diagram

<!-- EDIT: A diagram around this table. Set how far it reaches here (for example "direct neighbours only").
     Diagram rules are in common.md. -->
<!-- AI: Mermaid erDiagram of this table and its relevant neighbours, with a plain-language explanation. For an isolated table, show only its entity without inventing connections. -->

## Assumptions and questions

<!-- EDIT: Open questions about this table. Limit their number here. -->
<!-- AI: Assumptions made and questions that need business validation. -->
