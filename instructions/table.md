<!-- EDIT: Layout of documentation/{name}.md, one per table. Keep a section listing every column (Generate-Docs checks it). See README.md. -->

# {{table}}

<!-- AI: One line: business area (link to ../business-areas.md), links to ../../extracted/{schema}.{table}.json and ../database-overview.md. -->

## Purpose

<!-- AI: What the table is for and what one record represents. Label inferences. -->

## Key facts

<!-- AI: Table of table-level facts:
- schema, type, object id, created and modified dates
- row count and its source
- primary key and other identifiers
- temporal and partitioning settings
- stored descriptions and extended properties
- sample and profile coverage -->

## Field guide

<!-- AI: Table with one row per column, in ordinal order (every column, name in backticks):
- data type with length, precision and scale
- nullable; primary, foreign and unique key flags; default
- plain-language meaning
Below the table, where present: identity, computed columns, collation, row-GUID, sparse, generated-always,
descriptions and sensitivity. Keep confirmed storage rules apart from inferred meanings. -->

## Relationships

<!-- AI: Outgoing and incoming relationships, confirmed and inferred:
- columns, cardinality and optionality
- enabled/trusted state, delete and update rules
- link to the related table's document
Say so if there are none. -->

## Constraints and defaults

<!-- AI: Check, unique and default constraints with their definitions and what they mean in practice. -->

## Indexes, triggers and dependencies <!-- optional -->

<!-- AI: In practical terms:
- indexes: type, columns, included columns, filter, uniqueness
- triggers: events, timing, enabled state, what their code does
- views, procedures and functions that use the table
A constraint dependency is not a relationship with another table. -->

## Business rules

<!-- AI: Inferred business rules with evidence and uncertainty, kept apart from rules the database enforces. -->

## Sample data and profile <!-- optional -->

<!-- AI: Example rows (see Sample rows in common.md), then profile observations with their scope: sampling
strategy, coverage, null and distinct counts, min/max, lengths, top values. Never invent records. -->

## Common uses

<!-- AI: Typical business uses of the table, labelled as inferred. -->

## Diagram

<!-- AI: Mermaid erDiagram of the table and its neighbours (see Diagrams in common.md), with a plain-language
explanation. An isolated table shows only itself. -->

## Assumptions and questions

<!-- AI: Assumptions made and questions for the business. -->
