<!-- EDIT: Instruction file for data/{database}/catalog/relationships.md: how the tables connect.
     - Headings are written exactly as here, in this order; Generate-Docs reports a missing one.
     - Change a section: rewrite its "AI:" comment. Add one: a new heading with an "AI:" comment. Remove one:
       delete the heading and its comments. Write "optional" in a comment at the end of a heading if it may be left out.
     - "AI:" comments tell the agent what to write; "EDIT:" comments (like this one) are for you and ignored.
     - Rules for all documents (analysis, evidence, style, detail, diagrams) are in common.md. How relationships
       are found and inferred is set by the analysis steps there. -->

# {{database}} relationships

<!-- EDIT: The introduction under the title. -->
<!-- AI: One or two sentences on how many confirmed and inferred relationships there are, with a link back to database-overview.md. -->

## How to read this document

<!-- EDIT: A reading guide for non-technical readers. Delete it if your readers know databases. -->
<!-- AI: Explain cardinality, optionality and the confirmed/inferred labels in plain words. -->

## Confirmed relationships

<!-- EDIT: Relationships defined in the database. Change the table columns here (for example drop
     update/delete rules for business readers). -->
<!-- AI: Table of every relationship defined in the database (foreign keys): name, from table and columns, to table and columns, cardinality and optionality, enabled/trusted state, update/delete rules, and whether it is a self-reference. Link each table to documentation/{name}.md. -->

## Inferred relationships <!-- optional -->

<!-- EDIT: Relationships the agent proposes without a foreign key. Delete this section if you only want what
     the database enforces; also remove step 4 of the analysis in common.md then. -->
<!-- AI: Each defensible inferred relationship (no foreign key) with exact source and target fields, cardinality and optionality, the evidence, the confidence and what is uncertain. -->

## Rejected or unsupported candidates <!-- optional -->

<!-- EDIT: Joins that look right but are not. Useful for report writers; delete it otherwise. -->
<!-- AI: Relevant candidates that look plausible but are rejected or not supported by the export, and why; include those that would otherwise lead to an incorrect join. -->

## Examples of connected records <!-- optional -->

<!-- EDIT: Real sample rows that show a link. Set how many examples you want here (for example "two per
     relationship"). Privacy rules in prompt.md always apply. -->
<!-- AI: Sanitized examples from the sample rows showing how records connect. Only real sample values; follow the privacy rules. -->

## Using these relationships in joins and reports

<!-- EDIT: Practical guidance. Ask for SQL join examples here if your readers write queries. -->
<!-- AI: Business-language guidance on joining the tables and on pitfalls such as optional links, duplicated rows and self-references. -->

## Diagrams

<!-- EDIT: Relationship diagrams. Ask for one diagram per business area here for large databases. Diagram
     rules are in common.md. -->
<!-- AI: Mermaid erDiagram(s) of the relationships. Distinguish confirmed and inferred relationships in labels or separate diagrams; explain the notation. -->

## Questions to validate

<!-- EDIT: Open questions about relationships. Limit or group them here. -->
<!-- AI: Numbered list of questions about the relationships. -->
