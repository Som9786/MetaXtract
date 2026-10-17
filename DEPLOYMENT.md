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

| Batch (double-click) | PowerShell |
|---|---|
| `Start.bat` | `.\Start.ps1` (if scripts are blocked: `powershell -ExecutionPolicy Bypass -File .\Start.ps1`) |
| `Stop.bat` | `.\Stop.ps1` |

MetaXtract opens at http://localhost:5277. To use another port, set the environment variable
`METAXTRACT_PORT` or run `.\Start.ps1 -Port 5300`.

Generated files go to `data\extracted` in this folder. The server log is `metaxtract.log`.

## 3. Sign in

Sign in with user `admin` and the password you set in `appsettings.json` (step 1). Five wrong
passwords in a row lock sign-in for 5 minutes. To change the password, edit it in `appsettings.json`;
everyone signed in is signed out automatically.

When you copy a new build over this folder, keep your `appsettings.json` (it holds the password and the
database settings) and the `data` folder. If the old build wrote to `docs\db`, move those files to
`data\extracted` or simply generate again.

## Troubleshooting

| Symptom | Fix |
|---|---|
| "MetaXtract is not running" or start times out | Read `metaxtract.log`. |
| "Wrong user name or password" | Check Caps Lock and `Security:UserName` / `Security:Password` in `appsettings.json`. |
| "Too many wrong passwords" | Wait 5 minutes. |
| "Set a password first" on the sign-in page | `Security:Password` is empty in `appsettings.json`. Set it and restart. |
| Generate returns "Database extraction failed" | Check `Server=`, network access and your database permissions. Existing files are kept. |
| First generation takes 10–15 seconds | SQL Server has TCP/IP disabled or is slow to reach; later runs are faster. |
