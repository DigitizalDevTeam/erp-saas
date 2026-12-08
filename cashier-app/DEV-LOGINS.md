# Development logins and test data

These are **test accounts on the development database** (`erppos_dev` in Laragon MySQL on this PC). They don't exist in a real installation: there, the admin chooses their own PIN during setup.

## User PINs

| User (login tile) | Role | PIN |
|---|---|---|
| Ana Admin | Administrator | **2580** |
| Joao Silva | Cashier | **3917** |

- Five wrong PINs lock a user for 1, then 5, then 15 minutes. An admin can unlock them in **Users**.
- If the admin PIN is forgotten, use **"Forgot PIN?"** on the admin tile with the recovery key shown at setup. The development recovery key was not saved; if you need one, set the PIN again in **Users** while logged in as another admin.
- **Restore** (Backups → Restore…) asks for the logged-in admin's own PIN.

## Sample data

- Company **Demo Lda**, branch **B01 Maputo Centro**.
- Employee **Maria Langa** (EMP00001), department **Cozinha**, job title **Chefe de cozinha**.
- Required document type **Contrato de trabalho**, which Maria doesn't have yet, so she shows as missing a document.

## Running it on this PC

| Part | How |
|---|---|
| Database | Laragon MySQL 8.4 on `127.0.0.1:3306`, user `root`, no password, database `erppos_dev` |
| Server (Hub) | `dotnet run --project src/Platform/ErpPos.Platform.Hub`. It listens on **https://…:5080** (HTTPS only, own certificate; `curl -k https://127.0.0.1:5080/api/v1/health`) and applies database updates on start; it backs up first if the database already exists. |
| App | `src/Apps/ErpPos.Desktop/bin/Debug/net10.0-windows/ErpPos.Desktop.exe`. This PC is paired as the server PC. |
| Backups | `C:\ProgramData\ErpPos\hub\backups`. An automatic backup runs daily at 02:00 (or as soon as the server starts after a missed day). |
| Server data | `C:\ProgramData\ErpPos\hub` (files, keys, backup settings) |
| App settings | `%LocalAppData%\ErpPos\desktop.json` (server address, pairing). The crash log is in `%LocalAppData%\ErpPos\logs`. |

## Language

The app starts in **English**. The **EN / PT** button in the title bar switches it live. The choice is saved for this PC and for the logged-in user, so their next login keeps it. Printed documents use the company's document language (Settings → Company), which is separate from the app language.

## Building the installer

`powershell -ExecutionPolicy Bypass -File installer\build.ps1 -Version 0.1.0` produces `installer\ERPPOS-Setup-0.1.0.msi` (about 170 MB). The first run downloads MariaDB into `installer\cache`; the build output, the cache and the MSI are not in git.

Test it on a **clean PC or VM**, not on this development PC:

1. Install the MSI and open ERPPOS from the desktop.
2. Choose **Make this PC the server**, then **Next**. Windows asks once for administrator rights. The server is ready in about a minute.
3. Do the setup (company, admin PIN) and log in.
4. On a second PC, install the same MSI, choose **Connect to a server**, and pair it with a code from **Server & PCs**. The security codes on both screens must match.
5. Check the services (`services.msc`: "ERPPOS Server", "ERPPOS Database") and **Backups → Back up now**.

The setup log is in `C:\ProgramData\ErpPos\logs\server-setup.log`.
