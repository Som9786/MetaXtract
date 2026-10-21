# MetaXtract

**Database Metadata & Snapshot Generator** · *Extract. Understand. Document.*

MetaXtract is a small ASP.NET Core 9 Web API with a React UI. It reads a database **read-only** and
writes sanitized, AI-ready JSON files to `data/{database}/extracted/`. An AI model can later use these files to write
Markdown documentation and Mermaid ER diagrams without reconnecting to the database.

```
MetaXtract.sln
README.md                    This file (development)
DEPLOYMENT.md                Setup steps for the target machine; Publish copies it into the package as README.md
prompt.md                    Prompt for an AI assistant to turn data/{database}/extracted/ into data/{database}/catalog/
instructions/                What the AI agent writes and how; editable (see instructions/README.md)
src/MetaXtract.Api/          Web API (also serves the UI from wwwroot/)
src/metaxtract-ui/           MetaXtract UI (React + Vite)
tests/MetaXtract.Api.Tests/  xUnit tests for the backend (extraction, sanitization, security, storage, API)
.github/workflows/ci.yml     CI: builds and tests the backend, lints, tests and builds the UI
data/{database}/            One folder per database (the name from the connection string; git-ignored):
  extracted/                  MetaXtract export (generated JSON)
  catalog/                    AI documentation: Markdown and JSON files (written by the AI agent)
scripts/                     All scripts:
  Start / Stop (.bat, .ps1)    launch / stop MetaXtract from source (development)
  Publish (.bat, .ps1)         build a ready-to-run package for another machine (e.g. a VDI)
  Generate-Docs (.bat, .ps1)   run an installed AI agent on the prompt to write data/{database}/catalog/, then check it
  Deploy-Start / Deploy-Stop   package-only scripts; Publish copies them to the package's scripts\
                               without the prefix (Deploy-Start.bat -> scripts\Start.bat)
```

## MetaXtract UI

Double-click **`scripts\Start.bat`**. It builds the UI the first time (requires Node.js and npm), builds and
starts the backend as one process on http://localhost:5277, waits until it responds, and opens the
browser. Server output goes to `backend.log` in the repository root. **`scripts\Stop.bat`** stops it.

- `scripts\Start.bat rebuild` rebuilds the UI after changes in `src/metaxtract-ui`.
- PowerShell alternative: `.\scripts\Start.ps1` (options `-Rebuild`, `-NoBrowser`, `-Port`) and `.\scripts\Stop.ps1`.
  Either pair can stop an instance started by the other. The Stop scripts only stop MetaXtract processes
  from this repository folder; another program on the port is reported, not killed. If scripts are blocked by the execution
  policy, run `powershell -ExecutionPolicy Bypass -File .\scripts\Start.ps1` or use the `.bat` files, which
  are not affected by the policy.
- The page shows backend status, summary metrics (tables, files, last run), the database connection
  (read-only; **All settings** opens the full effective configuration, never passwords or keys), the
  output folder, a Generate/Regenerate button with the last run's counts, errors and warnings, and the
  generated files with search, preview, download and **Download all** (zip). Light and dark themes;
  the choice is remembered in the browser.
- **Sign-in:** one account, user `admin` with the password from `Security:Password`. See [Sign-in](#sign-in).
- UI development: run the backend, then `npm run dev` in `src/metaxtract-ui`
  (http://localhost:5178, `/api` is proxied to port 5277).

## Deploy to another Windows machine (VDI, server, ...)

The target machine does not need the source code, the .NET SDK or Node.js. The steps for the target
machine itself are in [DEPLOYMENT.md](DEPLOYMENT.md), which also ships in the package as `README.md`.

### 1. Build the package (on your development machine)

Double-click **`scripts\Publish.bat`**, or run `.\scripts\Publish.ps1`. It:

1. runs the backend tests (`dotnet test`; skip with `-SkipTests`), then builds the UI into `src/MetaXtract.Api/wwwroot`;
2. publishes the backend in **Release** as a single self-contained `MetaXtract.Api.exe` for `win-x64`
   (the .NET runtime and all DLLs are inside it);
3. adds a `scripts` folder with the package `Start`/`Stop` scripts (the `scripts\Deploy-*` files, renamed
   without the prefix) and `Generate-Docs`, plus `prompt.md`, `instructions\`, `DEPLOYMENT.md` (as `README.md`) and an empty
   `data` folder;
4. zips everything.

Output: `publish\MetaXtract\` (about 106 MB) and `publish\MetaXtract.zip` (about 45 MB):

```text
MetaXtract.Api.exe            the app
appsettings.json              settings for this machine (the only file to edit)
README.md                     setup steps
prompt.md                     the prompt Generate-Docs gives to the agent
instructions\                 what the AI agent writes and how (editable)
scripts\
  Start.bat / Start.ps1       start and open the browser
  Stop.bat  / Stop.ps1        stop
  Generate-Docs.bat / .ps1    AI documentation: run an installed AI agent, then check the result
wwwroot\                      UI files
data\{database}\              generated files (extracted\) and AI documentation (catalog\), per database
```

| Option | Effect |
|---|---|
| `-FrameworkDependent` | Much smaller package; the target needs the ASP.NET Core 9 runtime installed |
| `-IncludeData` | Copies the current `data\{database}\extracted` and `data\{database}\catalog` files into the package. **These contain client sample data** (sanitized sample rows); Publish prints a warning. |
| `-NoZip` | Skips the zip |
| `-SkipTests` | Skips `dotnet test` before packaging |

Each run replaces `publish\MetaXtract\`. Edit settings on the target machine, not in that folder.

### 2. Copy and configure (on the target machine)

1. Copy `MetaXtract.zip` to the target machine and extract it, for example to `C:\Tools\MetaXtract`.
2. Edit `appsettings.json` in that folder:
   - **`Server=`** in `Database:ConnectionStrings:SqlServer`: the SQL Server the machine should read from.
     `localhost` only works if SQL Server runs on that machine.
3. Optional but recommended: set the masking key as a user environment variable so mask tokens stay
   stable between runs (use the same value as on your development machine for identical tokens):
   ```powershell
   [Environment]::SetEnvironmentVariable('Sanitization__MaskingKey', '<secret>', 'User')
   ```
4. Make sure the Windows account that runs MetaXtract can read the database (`db_datareader` and `VIEW DEFINITION`)
   and that the machine can reach the SQL Server over the network.

### 3. Run (on the target machine)

| Batch (double-click) | PowerShell |
|---|---|
| `scripts\Start.bat` | `.\scripts\Start.ps1` (if blocked: `powershell -ExecutionPolicy Bypass -File .\scripts\Start.ps1`) |
| `scripts\Stop.bat` | `.\scripts\Stop.ps1` |

MetaXtract opens at http://localhost:5277. Set `METAXTRACT_PORT` (or `.\scripts\Start.ps1 -Port 5300`) to use
another port. Generated files are written to `data\{database}\extracted` inside the package folder, and the server log
is `metaxtract.log`.

How the package differs from the development setup:

- It runs in the **Production** environment, so user-secrets are not used. Settings come from
  `appsettings.json` (including the sign-in password) or environment variables.
- Swagger (`/swagger`) is not available.
- `Stop.bat` / `Stop.ps1` only stop `MetaXtract.Api.exe` from that package folder (and its console
  window), so other copies are not affected; another program on the port is reported, not killed.

To update the target machine, run `scripts\Publish.bat` again and copy the new files over the old folder, **except
`appsettings.json`**: keep your edited copy (back it up first; it holds the
password) and the `data` folder. Updating from a build that used `docs\db` or `data\extracted` and `data\catalog`
(one database only): move those files to `data\{database}\extracted` and `data\{database}\catalog`, or simply
generate again.

## AI documentation

`scripts\Generate-Docs.bat` (the same path in the package) runs an AI coding agent installed on the
machine on [prompt.md](prompt.md): it reads `data/{database}/extracted/` and writes
`data/{database}/catalog/`. It shows only the supported agents that are installed (arrow keys and Enter; the last choice
is remembered), or takes `-Agent <command>`. `-List` shows what is installed, `-CheckOnly` only validates
`data/{database}/catalog/`. With snapshots of several databases, choose one with `-Database <name>` (the folder
name under `data/`); the **AI documentation** card on the page shows the full command for the configured database.

| Agent | Command | How it is run | Status |
|---|---|---|---|
| Claude Code | `claude` | `claude -p` (instruction on stdin), permission mode `dontAsk`; may only read `prompt.md`, `instructions/**`, `data/{database}/extracted/**` and `data/{database}/catalog/**`, and only write `data/{database}/catalog/**`; `appsettings*.json`, `.git`, `.claude`, `src`, `tests` and other databases' folders are denied; no shell or web. Glob and Grep are allowed without a path rule (Claude Code applies the Read rules to them on a best-effort basis). | Tested |
| Codex CLI | `codex` | `codex exec -` (instruction on stdin), sandbox `workspace-write`: no network, but it can read and write the **whole folder, including `appsettings.json`** (passwords and keys) | Untested: starts correctly, but no successful run yet |
| Gemini CLI, Qwen Code | `gemini`, `qwen` | `-p` with `--approval-mode auto_edit` | Untested |
| GitHub Copilot CLI | `copilot` | `-p` with `--allow-all-tools` | Untested |
| Cursor | `cursor-agent` | `-p` with `--force` | Untested |
| OpenCode | `opencode` | `opencode run` | Untested |

Untested agents run with broader rights than Claude Code (for example `--allow-all-tools` or `--force`), so
Generate-Docs refuses them unless you add **`-AllowUntested`**. Other known agents (Amp, Goose, Kiro, ...) are
listed as "installed, not supported" when found. `-Yes` skips the confirmation, but a warning that sample rows
are sent to the AI provider is still printed.

After the agent finishes, the script checks the prompt's completion rules: exactly the expected files, valid
JSON with the documented properties, every table and column of the export covered, business areas and
relationships consistent, links resolving, evidence values valid, and no masking tokens, server name or run
metadata in the output. It also fails if the export changed or if any file outside `data/{database}/catalog/` was
added, changed or deleted (including `.claude` and `.git` hooks, info and config). Each run writes `generate-docs-<date>.log` (git-ignored as `*.log`) and
`data/{database}/generate-docs-status.json` for the page: `running` (with the script's process id) when the agent
starts, then `passed` or `failed` with the number of problems, or `stopped` on Ctrl+C or an error; `-CheckOnly` writes
its result too. It sits next to the catalog, not in it, so it is not part of the agent's output.

The export and the prompt are sent to the chosen agent's provider; the agent must be installed and signed in.

**Prompt and instruction files.** The agent reads [prompt.md](prompt.md) (fixed rules only: inputs, output files,
privacy, completion) and the files in [instructions/](instructions/), which describe the work and each output file:

| File | Sets |
|---|---|
| `instructions/common.md` | Settings (audience, detail, sample rows, diagrams, business areas, language), how to use the instruction files, analysis steps, evidence labels, diagrams |
| `instructions/database-overview.md`, `relationships.md`, `business-areas.md` | The three database-level Markdown documents |
| `instructions/table.md` | `documentation/{name}.md`, one per table |
| `instructions/json-files.md` | The JSON files the UI reads (`database.json`, `relationships.json`, `business-areas.json`, `tables/{name}.json`); the format must match the UI and the checks in Generate-Docs |

Generate-Docs requires these files, gives the agent read access to `instructions/**`, and additionally checks
that every heading of a document instruction file (except `<!-- optional -->` ones and ones with a `{{placeholder}}`)
appears in its documents and that no `AI`, `EDIT` or `optional` instruction comment is left in them. Publish
copies `instructions/` into the package. The instruction Generate-Docs gives the agent is in `Get-Instruction`
in `scripts/Generate-Docs.ps1`; DEPLOYMENT.md shows the same text for running the prompt by hand.

How to generate the documentation, run the prompt without Generate-Docs, and change the instruction files:
[DEPLOYMENT.md, section 4](DEPLOYMENT.md#4-ai-documentation-optional) and [instructions/README.md](instructions/README.md).

The page's **AI documentation** card shows the same steps, the agents found on the machine, and the state of `data/{database}/catalog`,
and the prompt (**View prompt**). `GET /api/ai-docs` reports the files the prompt asks for the snapshot's tables
(`expectedFiles`), how many of them were written after the snapshot (`presentFiles`, `complete`) and the last run from
the status file (`run`; a `running` run whose process is gone, or older than 6 hours, is reported as `stopped`). The page
shows **Done** only when the catalog is complete and a run passed after the last file was written; while Generate-Docs
runs it shows **Generating…** with the file count and polls every 1.5 seconds. It never runs an agent itself. Previewing or
downloading the AI catalog files requires the **View sample data** permission (`DataReader` role), because the
documentation is written from sample rows. The catalog zip contains one top-level `catalog/` folder
(`catalog/database.json`, `catalog/tables/...`, `catalog/documentation/...`).

## Run

```powershell
cd src/MetaXtract.Api
dotnet user-secrets set "Security:Password"        "<your sign-in password>"
dotnet user-secrets set "Sanitization:MaskingKey" "<a long random key>"
dotnet run --launch-profile http
```

Swagger UI (Development only): http://localhost:5277/swagger (sign in on the page first; Swagger uses
the same session).

From PowerShell, sign in once and reuse the session cookie:

```powershell
$s = New-Object Microsoft.PowerShell.Commands.WebRequestSession
$login = @{ userName = 'admin'; password = '<your password>' } | ConvertTo-Json
Invoke-RestMethod http://localhost:5277/api/auth/login -Method Post -Body $login -ContentType 'application/json' -WebSession $s
Invoke-RestMethod http://localhost:5277/api/database/generate -Method Post -WebSession $s
Invoke-RestMethod http://localhost:5277/api/database/tables -WebSession $s
```

## Sign-in

MetaXtract has one account for its sign-in page, set in `appsettings.json`. There are no API keys.

```json
"Security": {
  "UserName": "admin",
  "Password": "<set on this machine>",
  "SessionHours": 8
}
```

- **Password:** empty in the repository, so nobody can sign in until it is set. Set it on each machine:
  in the package's `appsettings.json`, or for development with `dotnet user-secrets set "Security:Password" "..."`
  (or the environment variable `Security__Password`). It is plain text, so keep the file private and
  never commit a real password.
- **Permissions:** the account can generate, view sample data and read all metadata.
- **Session:** an HTTP-only, `SameSite=Strict` cookie that ends after `SessionHours` without activity.
  Changing `UserName` or `Password` (the file is re-read automatically) signs everyone out.
- **Protection:** five wrong passwords lock sign-in for 5 minutes. State-changing requests whose `Origin`
  is another site are refused.

## Endpoints

| Method | Route | Auth | Returns |
|---|---|---|---|
| POST | `/api/database/generate` | Generate permission | Run summary. Optional body `{ "tables": ["dbo.Orders", "Customers"] }` writes only those tables (schema optional when unique) and keeps the other tables' files; no body or an empty list = all tables. `400` for unknown or ambiguous names (nothing written), `409` if a run is already in progress, `503` if the catalog could not be read (existing files are kept). |
| GET | `/api/database/tables/available` | Generate permission | Tables that can be generated, read live from the database catalog: schema, name, row and column counts, `documented` (has files), plus `count` and `totalRows` |
| GET | `/api/database/status` | none ¹ | Configured target, output directory, whether a run is in progress, last run summary (no database connection) |
| GET | `/api/database/files` | signed in | Files in the output directory |
| GET | `/api/database/files/content?path=` | signed in; `*.data.json` needs View sample data | One generated file (JSON or Markdown, subfolders allowed) |
| GET | `/api/database/files/archive` | signed in | All generated files as a zip; sample-data files only with View sample data (count left out in `X-MetaXtract-Skipped`) |
| DELETE | `/api/database/files?confirm={database}` | Generate permission | Deletes all snapshot files (hidden and temp files and the folder itself stay). `confirm` must be the database folder name; `400` otherwise, `409` while a snapshot runs. Returns `{ deleted, failed }`. The page's **Delete all** asks you to type the name. |
| DELETE | `/api/ai-docs/files?confirm={database}` | Generate permission | Deletes all AI catalog files (Markdown and JSON), the same way; `409` while Generate-Docs runs |
| GET | `/api/database/configuration` | signed in | Effective settings: connection (server, database, authentication, encryption; never passwords), extraction, sampling, sanitization, security, output folder |
| GET | `/api/ai-docs` | signed in | AI documentation status: catalog files and time, out of date compared with the snapshot, installed AI agents, Generate-Docs path. Never runs an agent. |
| GET | `/api/ai-docs/prompt` | signed in | `prompt.md` (Markdown) |
| GET | `/api/database/overview` | signed in | `database.json` |
| GET | `/api/database/tables?schema=` | signed in | Table index from `database.json` |
| GET | `/api/database/tables/{schema}/{table}` | signed in | `{schema}.{table}.json` |
| GET | `/api/database/tables/{schema}/{table}/data` | View sample data | `{schema}.{table}.data.json` |

¹ Open so start scripts can check that MetaXtract is running; without a session it only returns `{ "status": "online" }`.

Sign-in endpoints: `GET /api/auth/session`, `POST /api/auth/login` (`{ userName, password }`), `POST /api/auth/logout`.

The GET endpoints only read the generated files and never connect to the database. File names are
looked up in `database.json`, never built from the URL.

## Configuration (`appsettings.json`)

| Section | Key | Default | Notes |
|---|---|---|---|
| `Database` | `Provider` | `SqlServer` | `SqlServer` or `PostgreSql` |
| | `ConnectionStrings:{Provider}` | localhost / `SEH_Validation_Retail`, Windows auth | Do not put passwords here |
| | `Username`, `Password` | – | Merged into the connection string at runtime. Use user-secrets or env vars (`Database__Password`). |
| | `IncludeSchemas` / `ExcludeSchemas` | all | |
| | `ExactRowCounts` | `false` | `COUNT_BIG(*)` instead of catalog counts |
| `Documentation` | `OutputDirectory` | `data/{database}/extracted` | Relative to the folder MetaXtract runs from; `{database}` becomes the database name from the connection string, so each database keeps its own files. `appsettings.Development.json` sets `../../data/{database}/extracted` (the repository's `data` folder) |
| | `CatalogDirectory` | `data/{database}/catalog` | AI documentation written by Generate-Docs, shown read-only on the page; development uses `../../data/{database}/catalog` |
| | `IncludeModuleDefinitions` | `true` | Trigger source code in table JSON |
| | `RemoveStaleFiles` | `true` | Deletes files of dropped tables, only after a fully successful run |
| | `SchemaOnly` | `false` | Structure files only: no sample rows, statistics or row counts (no table data is read). The run deletes the data files of the tables it writes. The page can override it for one run. |
| `Sampling` | `MaxRowsPerTable` | `100` | |
| | `MaxStringLength` | `500` | Longer values are truncated |
| | `FullProfileMaxRows` | `1000000` | Above this, statistics come from the sample only |
| `Sanitization` | `Enabled` | `true` | `false` writes sample values unmasked and skips free-text scrubbing. Sensitive columns are still flagged (action `notMasked`); credential columns and `ExcludeColumns` are still never read. Schema-only runs always sanitize (descriptions and code text are still written). Each table's `sanitized` flag in `database.json` says how its data file was written. The page can override it for one run. |
| | `MaskingKey` | random per process | **Secret.** HMAC key for mask tokens. Set it so tokens stay the same between runs. |
| | `ExcludeColumns` / `MaskColumns` / `AllowColumns` | `[]` | Patterns such as `dbo.Users.Notes`, `*.Comment*`, or a bare column name |
| | `ScrubFreeText` | `true` | Redacts emails, phone numbers, cards, national IDs, IPs, tokens and `password=` values found inside text |
| `Security` | `UserName` | `admin` | The sign-in user name (not case-sensitive) |
| | `Password` | empty | **Secret, plain text.** Empty = nobody can sign in. Set it on each machine; in development use user-secrets. |
| | `SessionHours` | `8` | Sign-in ends after this many hours without activity |

**Connection note:** if TCP/IP is disabled on the local SQL Server instance, each cold start waits about
10 s for the TCP attempt to time out. Either enable TCP/IP in SQL Server Configuration Manager or use
`Server=lpc:localhost` (shared memory).

## Read-only guarantees

1. Every statement is a fixed `SELECT` against catalog views or a sample/aggregate query on a quoted
   table name. Values are passed as parameters.
2. `ReadOnlySqlGuard` rejects anything that is not one `SELECT`/`WITH` statement, or that contains
   DML/DDL/EXEC keywords.
3. Each unit of work runs in a transaction that is **always rolled back**.
4. SQL Server: `ApplicationIntent=ReadOnly`. PostgreSQL: `default_transaction_read_only=on`
   (enforced by the server).
5. **Recommended:** connect with a login that has read access only:
   ```sql
   -- SQL Server (Windows login or service account)
   CREATE USER [DOMAIN\svc-metaxtract] FOR LOGIN [DOMAIN\svc-metaxtract];
   ALTER ROLE db_datareader ADD MEMBER [DOMAIN\svc-metaxtract];
   GRANT VIEW DEFINITION TO [DOMAIN\svc-metaxtract];   -- trigger/check/computed definitions
   ```

## Sanitization

Each column is classified in this order: configuration patterns, then SQL Server data classification
(`sys.sensitivity_classifications`), then column-name heuristics.

| Category | Handling |
|---|---|
| Credentials (password, hash/salt, token, API key, secret, PIN, ...) | **Excluded**: never read from the database. Cannot be overridden by `AllowColumns`. |
| PII (names, email, phone, address, date of birth, government IDs, financial accounts, IP/device, location) | **Masked** as `[MASKED:<Category>:<hmac>]`. Equal values give equal tokens; nulls stay null. |
| Binary | Summarized as `[BINARY:n bytes]` (only the length is read). |
| Everything else | Included. Strings are scrubbed for embedded PII and secrets, then truncated. |

For masked columns, the profile reports only null and distinct counts (no min/max or lengths). The
heuristics err on the side of masking. Use `AllowColumns` for false positives and `MaskColumns` /
`ExcludeColumns` for anything they miss.

## Sampling

| Strategy | When |
|---|---|
| `RecentByDateColumn` | A date column exists (modified, then created, then business dates; birth/expiry/due dates are skipped), ordered descending with the key as tie-break |
| `RecentByRowVersion` | Has a rowversion column |
| `RecentByIdentityKey` | Single-column identity key, descending |
| `EvenlySpacedByKey` | Other keyed tables larger than the limit: every n-th row by key |
| `OrderedByKey` / `OrderedByAllColumns` | Deterministic fallbacks |
| `Unordered` | No comparable columns (flagged `deterministic: false`) |

## Output format

All files share a `meta` header (`schemaVersion`, `documentType`, `generationRunId`, `source`,
`provenance`, `relatedFiles`). Provenance is labelled throughout:

- **confirmed**: plain fields read from the catalog. `description` holds only stored descriptions
  (`MS_Description` / PostgreSQL comments), with `descriptionSource`.
- **derived**: `derived`/`summary`/`sampling`/`profile`/`sensitivity` blocks. These are deterministic
  generator output (statistics, relationship cardinality, ready-made Mermaid lines such as
  `dbo_Customers ||--o{ dbo_Orders : "FK_Orders_Customers"`).
- **aiInferred**: `aiAnnotations` placeholders, always empty here.

`database.json` also includes an `aiGuidance` block that explains these conventions to the model
that reads the files.

| File | Main sections |
|---|---|
| `database.json` | `database`, `summary`, `schemas`, `tables` (file names, data file status), `relationships`, `programmableObjects`, `generation` (settings, warnings, errors), `aiGuidance`, `aiAnnotations` |
| `{schema}.{table}.json` | `table`, `columns`, `primaryKey`, `uniqueConstraints`, `foreignKeys`, `referencedBy`, `indexes`, `checkConstraints`, `defaultConstraints`, `triggers`, `dependencies.usedBy`, `derived`, `aiAnnotations` |
| `{schema}.{table}.data.json` | `table`, `sampling`, `sanitization` (per-column action, truncation and redaction counts), `profile` (full-table and sample statistics, top values), `rows` |

## Failure behaviour

- Catalog read fails: nothing is written, the endpoint returns `503`, and existing files remain valid
  and are still served.
- Sampling one table fails: its previous data file is kept (`dataFileStatus: "retainedPrevious"`) and
  the error is recorded in `database.json` under `generation.errors`.
- Every file is written to a temp file and then renamed, so a reader never sees a half-written file.

## Provider support

- **SQL Server 2016+ / Azure SQL**: tested against `SEH_Intelligence_Demo` on SQL Server 2022.
- **PostgreSQL 12+**: implemented on `pg_catalog`. Its catalog queries are unit-tested against the
  read-only guard but have not yet been run against a live server.

To add a provider, subclass `RelationalDatabaseProvider` (connection, quoting, sample/aggregate SQL,
catalog read) and register it in `DatabaseProviderFactory`.
