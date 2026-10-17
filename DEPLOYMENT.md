# MetaXtract – deployment

**Database Metadata & Snapshot Generator** · *Extract. Understand. Document.*

This folder is a ready-to-run build. You do not need the source code, the .NET SDK or Node.js.

## 1. Configure (once)

Open `appsettings.json` in a text editor:

1. **Database:** set `Server=` in `Database:ConnectionStrings:SqlServer` to the SQL Server this machine
   should read from. `localhost` only works if SQL Server runs on this machine itself.
2. **Masking key** (recommended, keeps mask tokens the same between runs). Set it as a user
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

## 3. Sign in

- **First time:** the page asks you to create an account (user name and a password of at least 8
  characters). This first account can do everything, including adding other users.
- **More people:** select your name at the top right → **Manage users**. For each user choose what they
  may do: generate snapshots, view sample data (the `*.data.json` files) and manage users. Everyone who
  can sign in can see the metadata files.
- **Forgotten password:** someone who manages users selects **Set password** next to that user.
- **Five wrong passwords** in a row lock that user name for 5 minutes.

Accounts are stored in `users.json` in this folder. Passwords are kept only as salted hashes, never as
text. **Back up `users.json`**, and keep it (and `appsettings.json`) when you copy a new build over this
folder. If every account is lost, stop MetaXtract, delete `users.json` and start again: the page asks
for a new first account.

## Troubleshooting

| Symptom | Fix |
|---|---|
| "MetaXtract is not running" or start times out | Read `metaxtract.log`. |
| "Wrong user name or password" | Check the user name and Caps Lock. Ask someone who manages users to set a new password. |
| "Too many wrong passwords" | Wait 5 minutes, or have someone who manages users set a new password. |
| "Your account cannot generate" | Someone who manages users must allow it (remove and re-add the user with the right permissions). |
| Generate returns "Database extraction failed" | Check `Server=`, network access and your database permissions. Existing files are kept. |
| First generation takes 10–15 seconds | SQL Server has TCP/IP disabled or is slow to reach; later runs are faster. |
