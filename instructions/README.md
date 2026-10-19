# Documentation instruction files

`prompt.md` holds only the fixed rules: inputs, output files, privacy and the completion checks. The files
here describe the work itself, and are meant to be changed to fit your needs:

| File | What it sets | Change freely? |
|---|---|---|
| `common.md` | Analysis steps, evidence labels, writing style, level of detail, diagram rules (all documents) | Yes |
| `database-overview.md` | Layout and content of `database-overview.md` | Yes |
| `relationships.md` | Layout and content of `relationships.md` | Yes |
| `business-areas.md` | Layout and content of `business-areas.md` | Yes |
| `table.md` | Layout and content of `documentation/{name}.md`, one per table | Yes, but keep a column list |
| `json-files.md` | The JSON files the MetaXtract/SEH UI reads | Only the business text; the format is fixed by the UI |

Every file starts with an `<!-- EDIT: ... -->` comment explaining what it controls, and every section has its
own `<!-- EDIT: ... -->` comment saying how to adapt that section. Change the files, then run Generate-Docs again.

## Syntax of the document instruction files

- **Headings** (`#`, `##`, `###`, ...) appear in the output in the same order and with the same text.
  Generate-Docs checks this: a heading missing from a document is reported as a problem.
  (Headings in `common.md` and `json-files.md` are not copied or checked.)
- **`{{placeholder}}`** is replaced with the value: `{{database}}` with the database name, `{{table}}` with
  the table name such as `dbo.Customers`. A heading with a placeholder is not checked.
- **`<!-- AI: ... -->`** tells the agent what to write there: which facts, in what form (table, list,
  diagram). Make it as specific as you like.
- **`<!-- EDIT: ... -->`** is guidance for people editing the instruction file; the agent ignores it.
- **`<!-- optional -->`** at the end of a heading: the agent may leave out that section when the inputs
  have nothing for it (it is then not checked either).
- Anything else (fixed text, tables, notes) is copied as written.

No instruction comment ends up in the generated documents; Generate-Docs reports one that does. Do not put one
comment inside another: the first `-->` ends a comment.

## Examples

Add a section to every table document, in `table.md`:

```markdown
## Data quality <!-- optional -->

<!-- EDIT: Data quality findings per table. -->
<!-- AI: Columns with many nulls, unexpected values or inconsistent formats in the profile, with their scope. -->
```

Use your own business areas, in the "Overview" section of `business-areas.md`:

```markdown
<!-- AI: ... Use these areas: Sales, Inventory, Finance; put a table in Other only if none fits. -->
```

Make the documents shorter: in `common.md`, replace the writing style and level of detail rules with, for
example, "Write a concise summary for managers; at most two pages per document", and delete the sections you
do not need from the instruction files.

## What the instruction files cannot change

The rules in `prompt.md` still apply whatever an instruction file says: the output file names, using only the export
as evidence, privacy (no personal data, secrets or masking tokens), and every column of a table documented
with its name in backticks (for example `` `CustomerId` ``), so keep a column list in `table.md`.

This README is not an instruction file.
