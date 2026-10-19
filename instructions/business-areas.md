<!-- EDIT: Instruction file for data/{database}/catalog/business-areas.md: the tables grouped into business areas.
     - Headings are written exactly as here, in this order; Generate-Docs reports a missing one.
     - Change a section: rewrite its "AI:" comment. Add one: a new heading with an "AI:" comment. Remove one:
       delete the heading and its comments. Write "optional" in a comment at the end of a heading if it may be left out.
     - "AI:" comments tell the agent what to write; "EDIT:" comments (like this one) are for you and ignored.
     - Rules for all documents (analysis, evidence, style, detail, diagrams) are in common.md.
     - The areas must match business-areas.json (every table in exactly one area); see json-files.md. -->

# {{database}} business areas

<!-- EDIT: The introduction under the title. -->
<!-- AI: One or two sentences on how the tables were grouped, with a link back to database-overview.md. Business areas are inferred unless the export states them. -->

## Overview

<!-- EDIT: Summary table of the areas. To make the agent use your own area names, list them here, for example
     "Use these areas: Sales, Inventory, Finance; put a table in Other only if none fits". -->
<!-- AI: Table of the business areas: name, purpose in one line, tables (linked to documentation/{name}.md). Every table appears in exactly one area. -->

## Business areas

<!-- EDIT: One subsection per area. Change what each subsection contains here (for example add "owner team"
     or drop "use cases"). -->
<!-- AI: One ### subsection per business area, each with: business purpose, its tables, supporting evidence, uncertainties, how its tables connect, and plausible use cases and processes labeled as inferred. -->

## Connections between areas

<!-- EDIT: How the areas depend on each other. Diagram rules are in common.md. -->
<!-- AI: How the areas connect through relationships, with a Mermaid diagram and a plain-language explanation. -->

## Reporting opportunities and limitations

<!-- EDIT: Reporting ideas. Name the reports or KPIs you care about here so the agent checks if the data
     supports them. Delete this section if reporting is out of scope. -->
<!-- AI: Reports the data could support and what limits them. -->

## Questions to validate

<!-- EDIT: Open questions about the grouping. Limit or group them here. -->
<!-- AI: Numbered list of questions about the grouping and the processes. -->
