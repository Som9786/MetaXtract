# MetaXtract

**Database Metadata & Snapshot Generator** · *Extract. Understand. Document.*

MetaXtract is a small ASP.NET Core 9 Web API with a React UI. It reads a database **read-only** and
writes sanitized, AI-ready JSON files to `docs/db/`. An AI model can later use these files to write
Markdown documentation and Mermaid ER diagrams without reconnecting to the database.

```
MetaXtract.sln
README.md                    This file (development)
DEPLOYMENT.md                Setup steps for the target machine; Publish copies it into the package as README.md
AI-DOCUMENTATION-PROMPT.md   Prompt for an AI assistant to write business documentation from docs/db/*.json
src/MetaXtract.Api/          Web API (also serves the UI from wwwroot/)
src/metaxtract-ui/           MetaXtract UI (React + Vite)
tests/MetaXtract.Api.Tests/  xUnit tests (sanitizer, classifier, read-only guard, catalog queries)
docs/db/                     Generated output
scripts/                     All scripts:
  Start / Stop (.bat, .ps1)    launch / stop MetaXtract from source (development)
  Publish (.bat, .ps1)         build a ready-to-run package for another machine (e.g. a VDI)
  Deploy-Start / Deploy-Stop   package-only scripts; Publish copies them without the prefix
                               (Deploy-Start.bat -> Start.bat)
```

## MetaXtract UI

Double-click **`scripts\Start.bat`**. It builds the UI the first time (requires Node.js and npm), builds and
starts the backend as one process on http://localhost:5277, waits until it responds, and opens the
browser. Server output goes to `backend.log` in the repository root. **`scripts\Stop.bat`** stops it.

- `scripts\Start.bat rebuild` rebuilds the UI after changes in `src/metaxtract-ui`.
- PowerShell alternative: `.\scripts\Start.ps1` (options `-Rebuild`, `-NoBrowser`, `-Port`) and `.\scripts\Stop.ps1`.
  Either pair can stop an instance started by the other. If scripts are blocked by the execution
  policy, run `powershell -ExecutionPolicy Bypass -File .\scripts\Start.ps1` or use the `.bat` files, which
  are not affected by the policy.
- The page shows backend status, summary metrics (tables, files, last run), the database connection
  (read-only; **All settings** opens the full effective configuration, never passwords or keys), the
  output folder, a Generate/Regenerate button with the last run's counts, errors and warnings, and the
  generated files with search, preview, download and **Download all** (zip). Light and dark themes;
  the choice is remembered in the browser.
- **Sign-in:** the first visit asks you to create an account (it can do everything). Add colleagues
  under your name → **Manage users** and choose what each may do: generate, view sample data, manage
  users. See [Sign-in](#sign-in).
- UI development: run the backend, then `npm run dev` in `src/metaxtract-ui`
  (http://localhost:5178, `/api` is proxied to port 5277).

## Deploy to another Windows machine (VDI, server, ...)

The target machine does not need the source code, the .NET SDK or Node.js. The steps for the target
machine itself are in [DEPLOYMENT.md](DEPLOYMENT.md), which also ships in the package as `README.md`.

### 1. Build the package (on your development machine)

Double-click **`scripts\Publish.bat`**, or run `.\scripts\Publish.ps1`. It:

1. builds the UI into `src/MetaXtract.Api/wwwroot`;
2. publishes the backend in **Release** as a single self-contained `MetaXtract.Api.exe` for `win-x64`
   (the .NET runtime and all DLLs are inside it);
3. adds the package `Start`/`Stop` scripts (the `scripts\Deploy-*` files, renamed without the
   prefix), `DEPLOYMENT.md` (as `README.md`) and an empty `docs\db` folder;
4. zips everything.

Output: `publish\MetaXtract\` (about 106 MB) and `publish\MetaXtract.zip` (about 45 MB):

```text
MetaXtract.Api.exe            the app
appsettings.json              settings for this machine (the only file to edit)
Start.bat / Start.ps1         start and open the browser
Stop.bat  / Stop.ps1          stop
README.md                     setup steps
wwwroot\                      UI files
docs\db\                      generated files
```

| Option | Effect |
|---|---|
| `-FrameworkDependent` | Much smaller package; the target needs the ASP.NET Core 9 runtime installed |
| `-IncludeDocs` | Copies the current `docs\db` files into the package |
| `-NoZip` | Skips the zip |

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
| `Start.bat` | `.\Start.ps1` (if blocked: `powershell -ExecutionPolicy Bypass -File .\Start.ps1`) |
| `Stop.bat` | `.\Stop.ps1` |

MetaXtract opens at http://localhost:5277. Set `METAXTRACT_PORT` (or `.\Start.ps1 -Port 5300`) to use
another port. Generated files are written to `docs\db` inside the package folder, and the server log
is `metaxtract.log`.

How the package differs from the development setup:

- It runs in the **Production** environment, so user-secrets are not used. Settings come from
  `appsettings.json` or environment variables, accounts from `users.json` next to it.
- Swagger (`/swagger`) is not available.
- `Stop.bat` / `Stop.ps1` stop whatever listens on the port, so other copies are not affected.

To update the target machine, run `scripts\Publish.bat` again and copy the new files over the old folder, **except
`appsettings.json`**: keep your edited copy (back it up first), `users.json` (the accounts) and the
`docs\db` folder.

## Run

```powershell
cd src/MetaXtract.Api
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

MetaXtract uses its own accounts with a sign-in page. There are no API keys.

- **First account:** while no account exists, the page asks for one. It gets every permission. This is
  only possible once; afterwards new users are added from the page.
- **Permissions** (chosen per user under **Manage users**):

  | Permission | Role | Allows |
  |---|---|---|
  | Generate snapshots | `MetaXtract.Generator` | `POST /api/database/generate` |
  | View sample data | `MetaXtract.DataReader` | `*.data.json` (preview, download, zip, `/tables/{schema}/{table}/data`) |
  | Manage users | `MetaXtract.Admin` | Add and remove users, set their passwords |

  Every signed-in user can read the metadata (status details, files, configuration, schema JSON, Markdown).
- **Storage:** `Security:UsersFile` (default `users.json` next to `appsettings.json`; in development
  `src/MetaXtract.Api/users.json`, git-ignored). Passwords are hashed with ASP.NET Core Identity's
  password hasher (PBKDF2 with a random salt); the file never contains a password.
- **Session:** an HTTP-only, `SameSite=Strict` cookie that ends after `Security:SessionHours` (default 8)
  without activity. Changing or resetting a password, or removing the user, ends that user's other sessions.
- **Protection:** five wrong passwords lock that user name for 5 minutes. State-changing requests whose
  `Origin` is another site are refused.
- **Lost every account:** stop MetaXtract, delete `users.json` and start it again.

## Endpoints

| Method | Route | Auth | Returns |
|---|---|---|---|
| POST | `/api/database/generate` | Generate permission | Run summary. `409` if a run is already in progress, `503` if the catalog could not be read (existing files are kept). |
| GET | `/api/database/status` | none ¹ | Configured target, output directory, whether a run is in progress, last run summary (no database connection) |
| GET | `/api/database/files` | signed in | Files in the output directory |
| GET | `/api/database/files/content?path=` | signed in; `*.data.json` needs View sample data | One generated file (JSON or Markdown, subfolders allowed) |
| GET | `/api/database/files/archive` | signed in | All generated files as a zip; sample-data files only with View sample data (count left out in `X-MetaXtract-Skipped`) |
| GET | `/api/database/configuration` | signed in | Effective settings: connection (server, database, authentication, encryption; never passwords), extraction, sampling, sanitization, security, output folder |
| GET | `/api/database/overview` | signed in | `database.json` |
| GET | `/api/database/tables?schema=` | signed in | Table index from `database.json` |
| GET | `/api/database/tables/{schema}/{table}` | signed in | `{schema}.{table}.json` |
| GET | `/api/database/tables/{schema}/{table}/data` | View sample data | `{schema}.{table}.data.json` |

¹ Open so start scripts can check that MetaXtract is running; without a session it only returns `{ "status": "online" }`.

Sign-in endpoints: `GET /api/auth/session`, `POST /api/auth/setup` (first account only), `POST /api/auth/login`,
`POST /api/auth/logout`, `POST /api/auth/password` (own password). User management (Manage users):
`GET/POST /api/users`, `DELETE /api/users/{userName}`, `POST /api/users/{userName}/password`.

The GET endpoints only read the generated files and never connect to the database. File names are
looked up in `database.json`, never built from the URL.

## Configuration (`appsettings.json`)

| Section | Key | Default | Notes |
|---|---|---|---|
| `Database` | `Provider` | `SqlServer` | `SqlServer` or `PostgreSql` |
| | `ConnectionStrings:{Provider}` | localhost / `SEH_Intelligence_Demo`, Windows auth | Do not put passwords here |
| | `Username`, `Password` | – | Merged into the connection string at runtime. Use user-secrets or env vars (`Database__Password`). |
| | `IncludeSchemas` / `ExcludeSchemas` | all | |
| | `ExactRowCounts` | `false` | `COUNT_BIG(*)` instead of catalog counts |
| `Documentation` | `OutputDirectory` | `docs/db` | Relative to the folder MetaXtract runs from; `appsettings.Development.json` sets `../../docs/db` (the repository's `docs/db`) |
| | `IncludeModuleDefinitions` | `true` | Trigger source code in table JSON |
| | `RemoveStaleFiles` | `true` | Deletes files of dropped tables, only after a fully successful run |
| `Sampling` | `MaxRowsPerTable` | `100` | |
| | `MaxStringLength` | `500` | Longer values are truncated |
| | `FullProfileMaxRows` | `1000000` | Above this, statistics come from the sample only |
| `Sanitization` | `MaskingKey` | random per process | **Secret.** HMAC key for mask tokens. Set it so tokens stay the same between runs. |
| | `ExcludeColumns` / `MaskColumns` / `AllowColumns` | `[]` | Patterns such as `dbo.Users.Notes`, `*.Comment*`, or a bare column name |
| | `ScrubFreeText` | `true` | Redacts emails, phone numbers, cards, national IDs, IPs, tokens and `password=` values found inside text |
| `Security` | `UsersFile` | `users.json` | Accounts file, created by the app. Relative to the folder MetaXtract runs from. Back it up. |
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
