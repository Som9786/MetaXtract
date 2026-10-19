<!-- EDIT: Instruction file for data/{database}/catalog/database-overview.md, the entry page of the documentation.
     - Headings are written exactly as here, in this order; Generate-Docs reports a missing one.
     - Change a section: rewrite its "AI:" comment. Add one: a new heading with an "AI:" comment. Remove one:
       delete the heading and its comments. Write "optional" in a comment at the end of a heading if it may be left out.
     - "AI:" comments tell the agent what to write; "EDIT:" comments (like this one) are for you and ignored.
     - Rules for all documents (analysis, evidence, style, detail, diagrams) are in common.md. -->

# {{database}} database overview

<!-- EDIT: The line under the title. Add more fixed facts here (for example the owner team as fixed text). -->
<!-- AI: One line under the title: provider, product version and export date, with a relative link to ../extracted/database.json. -->

## Summary

<!-- EDIT: The first thing readers see. Set its length here (for example "at most five sentences") or ask for
     bullet points instead of prose. -->
<!-- AI: Plain-language business summary of what this database supports. Label inferred context as inferred. -->

## Source and scope

<!-- EDIT: Where the information comes from. Shorten to the export date only if run details do not matter
     to your readers. -->
<!-- AI: Source inventory and the export run: generation date, run id, settings, and warnings and errors that affect interpretation. Then what the export covers, the sampling scope and the limitations. -->

## Database facts

<!-- EDIT: Technical facts and counts. Remove items from the list to leave them out (for example collation or
     compatibility level for business readers), or ask for them as a two-column table. -->
<!-- AI: Table of every database-level fact the export has: name, provider, product version, edition, collation, compatibility level, creation date, descriptions and extended properties. Then every summary count: schemas, tables, columns, rows, relationships, indexes, unique/check/default constraints, triggers, views, procedures, functions, documented tables and columns, sensitive columns. Plain-language explanation next to each technical value. -->

## Schemas

<!-- EDIT: Delete this section for databases that use only one schema, or mark it optional. -->
<!-- AI: Each schema with its owner, description and object counts. -->

## Table inventory

<!-- EDIT: The list of all tables. Change the columns of the table here (for example add "owner" or remove
     "row count"); the extra lists below it can be removed one by one. -->
<!-- AI: Table with every table: name (linked to documentation/{name}.md), business area, one-line purpose, row count. Then lists of tables without primary keys, tables without relationships, empty tables, the largest tables and root tables. -->

## Related documents

<!-- EDIT: Links to the other documents. Add fixed links here (for example to a wiki page) as plain text. -->
<!-- AI: Links to relationships.md and business-areas.md, each with one sentence on what it contains. -->

## Evidence labels

<!-- EDIT: Explains the labels defined in common.md to readers. If you rename a label there, nothing to change
     here: the agent explains whatever labels common.md defines. -->
<!-- AI: Explain the evidence labels used in all documents (as defined in common.md) in plain words. -->

## Entity relationship diagram

<!-- EDIT: One diagram of the whole database. For very large databases, ask for one diagram per business area
     instead, or mark this section optional. Diagram rules are in common.md. -->
<!-- AI: Overall Mermaid erDiagram of all tables, followed by a plain-language explanation of the notation. -->

## Safeguards and observed patterns

<!-- EDIT: What protects data quality. Name specific things to look for here (for example soft deletes or
     audit columns). -->
<!-- AI: Important structural safeguards (keys, constraints, triggers) and patterns observed in the structure and samples. -->

## What these files can and cannot explain

<!-- EDIT: Limits of the documentation. Usually kept as is. -->
<!-- AI: Boundaries of the export: what can be concluded from it and what needs business confirmation. -->

## Questions to validate

<!-- EDIT: Open questions for the business. Limit the number (for example "at most ten, most important
     first") or ask to group them by owner. -->
<!-- AI: Numbered list of questions for business or database owners. -->
