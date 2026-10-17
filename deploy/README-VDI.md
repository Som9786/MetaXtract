# MetaXtract – running on a VDI

**Database Metadata & Snapshot Generator** · *Extract. Understand. Document.*

This folder is a ready-to-run build. You do not need the source code, the .NET SDK or Node.js.

## 1. Configure (once)

Open `appsettings.Production.json` in a text editor:

1. **Database:** set `Server=` in `Database:ConnectionStrings:SqlServer` to the SQL Server this VDI
   should read from. `localhost` only works if SQL Server runs on the VDI itself.
2. **API key** (needed to generate files). Pick any long random key, then put its SHA-256 hash in
   `Security:ApiKeys`. Get the hash in PowerShell:

   ```powershell
   $key = 'paste-your-key-here'
   -join ([Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes($key)) | ForEach-Object { $_.ToString('x2') })
   ```

   ```json
   "ApiKeys": [ { "Name": "vdi", "KeySha256": "<the 64-character hash>", "Roles": [ "MetaXtract.Generator", "MetaXtract.DataReader" ] } ]
   ```

   You type the key itself (not the hash) into the MetaXtract page.
3. **Masking key** (recommended, keeps mask tokens the same between runs). Set it as a user
   environment variable instead of writing it in the file, then sign out and back in, or open a new
   window:

   ```powershell
   [Environment]::SetEnvironmentVariable('Sanitization__MaskingKey', 'another-long-random-secret', 'User')
   ```

The Windows account you use on the VDI needs read access to the database (`db_datareader` and
`VIEW DEFINITION`), and the VDI must be able to reach the SQL Server over the network.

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
| "No API keys are configured" warning | `Security:ApiKeys` is empty in `appsettings.Production.json`. |
| Generate returns "Database extraction failed" | Check `Server=`, network access and your database permissions. Existing files are kept. |
| First generation takes 10–15 seconds | SQL Server has TCP/IP disabled or is slow to reach; later runs are faster. |
