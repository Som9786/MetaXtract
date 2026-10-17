# MetaXtract – deployment

**Database Metadata & Snapshot Generator** · *Extract. Understand. Document.*

This folder is a ready-to-run build. You do not need the source code, the .NET SDK or Node.js.

## 1. Configure (once)

Open `appsettings.json` in a text editor:

1. **Database:** set `Server=` in `Database:ConnectionStrings:SqlServer` to the SQL Server this machine
   should read from. `localhost` only works if SQL Server runs on this machine itself.
2. **Access key** (needed to generate files). It works like a password for the Generate button.
   `appsettings.json` stores only a fingerprint of it (a SHA-256 hash), never the key itself.

   **Easiest:** start MetaXtract (step 2 below), open **Setup help** on the page and select
   **Create a key**. Save the key it shows, paste the `"ApiKeys"` line it gives you into
   `appsettings.json` in place of `"ApiKeys": []`, then restart MetaXtract.

   **Or by hand:** pick any long random key and get its fingerprint in PowerShell:

   ```powershell
   $key = 'paste-your-key-here'
   -join ([Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes($key)) | ForEach-Object { $_.ToString('x2') })
   ```

   ```json
   "ApiKeys": [ { "Name": "deploy", "KeySha256": "<the 64-character hash>", "Roles": [ "MetaXtract.Generator", "MetaXtract.DataReader" ] } ]
   ```

   `MetaXtract.Generator` allows generating; `MetaXtract.DataReader` also allows viewing the sample-data
   files. You type the key itself (not the fingerprint) into the MetaXtract page.
3. **Masking key** (recommended, keeps mask tokens the same between runs). Set it as a user
   environment variable instead of writing it in the file, then sign out and back in, or open a new
   window:

   ```powershell
   [Environment]::SetEnvironmentVariable('Sanitization__MaskingKey', 'another-long-random-secret', 'User')
   ```

The Windows account that runs MetaXtract needs read access to the database (`db_datareader` and
`VIEW DEFINITION`), and this machine must be able to reach the SQL Server over the network.

## 2. Start and stop

| Batch (double-click) | PowerShell |
|---|---|
| `Start.bat` | `.\Start.ps1` (if scripts are blocked: `powershell -ExecutionPolicy Bypass -File .\Start.ps1`) |
| `Stop.bat` | `.\Stop.ps1` |

MetaXtract opens at http://localhost:5277. To use another port, set the environment variable
`METAXTRACT_PORT` or run `.\Start.ps1 -Port 5300`.

Generated files go to `docs\db` in this folder. The server log is `metaxtract.log`.

## Troubleshooting

| Symptom | Fix |
|---|---|
| "Backend is not reachable" or start times out | Read `metaxtract.log`. |
| Generate fails with "API key missing or invalid" | Check `KeySha256` is the hash of exactly the key you typed. |
| "No API keys are configured" warning | `Security:ApiKeys` is empty in `appsettings.json`. |
| Generate returns "Database extraction failed" | Check `Server=`, network access and your database permissions. Existing files are kept. |
| First generation takes 10–15 seconds | SQL Server has TCP/IP disabled or is slow to reach; later runs are faster. |
