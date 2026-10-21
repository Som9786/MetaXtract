# How to change the AI documentation

`prompt.md` (one folder up) holds the fixed rules: inputs, output files, privacy and the final checks. The files
here describe the work and are meant to be changed. Edit them, then run Generate-Docs again.

| File | What it sets |
|---|---|
| `common.md` | **Settings** (audience, detail, sample rows, diagrams, business areas, language), analysis steps, evidence labels, diagram rules |
| `database-overview.md`, `relationships.md`, `business-areas.md` | The sections of those three documents |
| `table.md` | The sections of each table's document (keep a section that lists every column) |
| `json-files.md` | The JSON files the UI reads. The format is fixed; change only how the text is written |

## Quick changes

Most changes are one line under **Settings** in `common.md`:

```markdown
- **Detail:** summary. At most two pages per document; leave out technical details readers do not need.
- **Sample rows:** none. Do not show sample values in the documents.
- **Business areas:** use Sales, Inventory, Finance; put a table in Other only if none fits.
```

## Syntax of the document files

- A **heading** (`#`, `##`, ...) appears in every output document with the same text, in the same order;
  Generate-Docs reports a missing one. Headings with `{{database}}` or `{{table}}` are filled in and not checked.
- `<!-- AI: ... -->` under a heading says what the agent writes there. A list inside it is easy to extend:
  add or delete a line.
- `<!-- optional -->` at the end of a heading: the agent may leave the section out when the export has nothing for it.
- `<!-- EDIT: ... -->` is a note for people; the agent ignores it.
- Any other text is copied as written. Do not put one comment inside another: the first `-->` ends it.

To add a section, add a heading with an `AI:` comment; to remove one, delete the heading and its comment:

```markdown
## Data quality <!-- optional -->

<!-- AI: Columns with many nulls, unexpected values or mixed formats in the profile, with their scope. -->
```

## What cannot be changed here

`prompt.md` always applies: the output file names, using only the export as evidence, the privacy rules, and
every column of a table named in backticks in its document.
