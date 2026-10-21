# MetaXtract – deployment

**Database Metadata & Snapshot Generator** · *Extract. Understand. Document.*

This folder is a ready-to-run build. You do not need the source code, the .NET SDK or Node.js.

## 1. Configure (once)

Open `appsettings.json` in a text editor:

1. **Database:** set `Server=` in `Database:ConnectionStrings:SqlServer` to the SQL Server this machine
   should read from. `localhost` only works if SQL Server runs on this machine itself.
2. **Sign-in password:** under `"Security"`, set `"Password"`. The user name is `"UserName"`
   (`admin` by default). While the password is empty, nobody can sign in. It is stored as plain text,
   so keep this folder private.

   ```json
   "Security": { "UserName": "admin", "Password": "choose-a-strong-password", "SessionHours": 8 }
   ```
3. **Masking key** (recommended, keeps mask tokens the same between runs). Set it as a user
   environment variable instead of writing it in the file, then sign out and back in, or open a new
   window:

   ```powershell
   [Environment]::SetEnvironmentVariable('Sanitization__MaskingKey', 'another-long-random-secret', 'User')
   ```

The Windows account that runs MetaXtract needs read access to the database (`db_datareader` and
`VIEW DEFINITION`), and this machine must be able to reach the SQL Server over the network.

## 2. Start and stop

All scripts are in the `scripts` folder.

| Batch (double-click) | PowerShell |
|---|---|
| `scripts\Start.bat` | `.\scripts\Start.ps1` (if scripts are blocked: `powershell -ExecutionPolicy Bypass -File .\scripts\Start.ps1`) |
| `scripts\Stop.bat` | `.\scripts\Stop.ps1` |

MetaXtract opens at http://localhost:5277. To use another port, set the environment variable
`METAXTRACT_PORT` or run `.\scripts\Start.ps1 -Port 5300`.

`Stop.bat` / `Stop.ps1` only stop MetaXtract started from this folder (`MetaXtract.Api.exe` here and its
console window). Other copies are not affected, and if another program uses the port it is named in a
warning but not stopped.

Generated files go to `data\{database}\extracted` in this folder, where `{database}` is the database name from the
connection string; each database keeps its own folder. The server log is `metaxtract.log`.

## 3. Sign in

Sign in with user `admin` and the password you set in `appsettings.json` (step 1). Five wrong
passwords in a row lock sign-in for 5 minutes. To change the password, edit it in `appsettings.json`;
everyone signed in is signed out automatically.

When you copy a new build over this folder, keep your `appsettings.json` (it holds the password and the
database settings), the `data` folder and, if you changed them, the files in `instructions`. If the old build wrote to `docs\db` or to `data\extracted` and
`data\catalog`, move those files to `data\{database}\extracted` and `data\{database}\catalog`, or simply generate again.

## 4. AI documentation (optional)

After generating a snapshot, an AI coding agent installed on this machine (Claude Code, Codex CLI and others)
can turn `data\{database}\extracted` into business documentation and the data for the page's catalog views, in
`data\{database}\catalog`. The agent follows `prompt.md` and the instruction files in `instructions\`.

Before you start:

- The agent must be installed and signed in, and this machine needs internet access to its provider.
- **The export is sent to that provider:** the database structure and the sanitized sample rows (masked
  values stay masked). Make sure that is allowed for this database.
- A run takes a few minutes and uses the agent's plan or credits.

### Generate with Generate-Docs (recommended)

Double-click `scripts\Generate-Docs.bat`. It lists the supported agents that are installed; pick one with the
arrow keys and Enter. It runs the agent, then checks the result (files, JSON format, every table and column
covered, headings from the instruction files, links, no masked values or server names) and fails if anything outside
`data\{database}\catalog` was changed. Each run writes a `generate-docs-<date>.log` in this folder.

| Command | What it does |
|---|---|
| `scripts\Generate-Docs.bat` | Menu of installed agents, then generate and check |
| `scripts\Generate-Docs.bat -List` | Only show which agents are installed |
| `scripts\Generate-Docs.bat -Agent claude` | Use this agent without the menu |
| `scripts\Generate-Docs.bat -Database MyDb` | Use the snapshot in `data\MyDb` (needed when several databases have one) |
| `scripts\Generate-Docs.bat -CheckOnly` | Only check the existing `data\{database}\catalog` |
| `scripts\Generate-Docs.bat -Agent codex -AllowUntested` | Use an agent that is untested with this script (see below) |
| `scripts\Generate-Docs.bat -Yes` | Do not ask for confirmation (a warning is still printed) |

**Agent rights:** Claude Code (tested) may only read `prompt.md`, `instructions\`, `data\{database}\extracted`
and `data\{database}\catalog`, and only write `data\{database}\catalog`; `appsettings.json` and other databases'
folders are denied. All other agents are untested and run with broader rights (Codex `workspace-write` can read
and write this whole folder, **including `appsettings.json`** with the password); they need `-AllowUntested`.

### Generate without Generate-Docs

Open your AI tool in this folder (the one with `prompt.md`, `instructions\` and `data\`) and give it this
instruction, with `MyDb` replaced by the folder name under `data\`:

```text
Follow prompt.md in the current folder exactly and completely.
In the prompt, {database} is MyDb: the input folder is data/MyDb/extracted/ and the output folder is data/MyDb/catalog/.
Read the prompt, the instruction files in instructions/ and the files in data/MyDb/extracted/ only; do not use any other knowledge or files.
Write the output only to data/MyDb/catalog/ (create it if needed; replace files from an earlier run).
Do not create, change or delete any file outside data/MyDb/catalog/, and never change data/MyDb/extracted/.
```

Do not paste the text of `prompt.md` into a chat instead: it needs the `instructions\` and `data\` folders. Then
check the result with `scripts\Generate-Docs.bat -CheckOnly -Database MyDb`. The agent runs with your tool's
own permissions, not the restricted ones above.

### Change what is generated

`prompt.md` holds only the fixed rules; what the documentation contains comes from the files in `instructions\`:

| File | Controls | Change freely? |
|---|---|---|
| `common.md` | **Settings** (audience, detail, sample rows, diagrams, business areas, language), analysis steps, evidence labels, diagrams | Yes |
| `database-overview.md` | The database overview document | Yes |
| `relationships.md` | The relationships document | Yes |
| `business-areas.md` | The business areas document | Yes |
| `table.md` | The document for each table | Yes, but keep the column list |
| `json-files.md` | The data the page shows (JSON) | Only the business text; the format is fixed |

Most changes are one line under **Settings** in `common.md` (for example `Detail: summary` or
`Sample rows: none`). In a document instruction file, each heading becomes a heading of the document and the
`<!-- AI: ... -->` comment below it says what to write there: edit the comment to change a section, add a heading
with a comment to add one, or delete both to remove one. Then run Generate-Docs again. `instructions\README.md`
explains the syntax with examples.

Keep your edited instruction files when you copy a new build over this folder.

### View the result

The **AI documentation** card on the page follows Generate-Docs while it runs and says **Done** only when
every file has been written and the checks passed:

| Card says | Meaning |
|---|---|
| Generating… | Generate-Docs is running; the file count updates by itself |
| Done | All files are there and passed the checks |
| Check failed | The checks found problems; see the `generate-docs-<date>.log`, then run again |
| Stopped / Incomplete | Generate-Docs ended early or files are missing; run it again |
| Not checked | All files are there but were not checked (for example after running the prompt by hand); run `scripts\Generate-Docs.bat -CheckOnly` |
| Out of date | A newer snapshot exists; run Generate-Docs again |

On the page, previewing or downloading the AI documentation requires the **View sample data** permission
(`DataReader` role). The AI documentation zip contains one top-level `catalog\` folder.

## Troubleshooting

| Symptom | Fix |
|---|---|
| "MetaXtract is not running" or start times out | Read `metaxtract.log`. |
| "Wrong user name or password" | Check Caps Lock and `Security:UserName` / `Security:Password` in `appsettings.json`. |
| "Too many wrong passwords" | Wait 5 minutes. |
| "Set a password first" on the sign-in page | `Security:Password` is empty in `appsettings.json`. Set it and restart. |
| Generate returns "Database extraction failed" | Check `Server=`, network access and your database permissions. Existing files are kept. |
| First generation takes 10–15 seconds | SQL Server has TCP/IP disabled or is slow to reach; later runs are faster. |
