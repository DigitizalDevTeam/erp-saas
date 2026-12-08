# ERPPOS

Windows POS for shops and restaurants: Retail POS, Restaurant POS and the kitchen / bar production screen. One MariaDB database on a
server PC in the shop, all PCs live over the LAN, POS tills keep selling offline.
English and Portuguese.

Plan: `POS-LAN-PLAN.md` (POS-only scope, LAN, offline, cloud sync to erp-saas). The full-ERP plan in `wpf-desktop-plan/` and the branch `archive/full-erp` are history.

## Solution layout

```
src/Platform/   SharedKernel, Contracts, Data (EF Core + MariaDB), Migrations, Hub (server service), Client
src/Modules/    one folder per business module: Domain / Contracts / Application / Infrastructure / Api
src/Apps/       ErpPos.Desktop (WPF, WPF-UI, MVVM)
tests/          unit tests per area
```

## Run in development

Needs the .NET 10 SDK and a local MySQL 8 / MariaDB (Laragon's MySQL works: root, no password).

```powershell
dotnet tool restore
dotnet build ErpPos.slnx
dotnet run --project src/Platform/ErpPos.Platform.Hub   # server on :5080, creates database erppos_pos
dotnet run --project src/Apps/ErpPos.Desktop             # desktop app
dotnet test ErpPos.slnx
```

First run: choose **Make this PC the server** → set up company + admin (name + PIN) → save the
recovery key → log in with the PIN. To start over in development: drop database `erppos_pos` and
delete `%LocalAppData%\ErpPos\desktop.json`.

## Database changes

```powershell
dotnet ef migrations add <Name> --project src/Platform/ErpPos.Platform.Migrations --startup-project src/Platform/ErpPos.Platform.Migrations --output-dir Schema
```

The Hub applies migrations on start. New modules: add their `IModuleModel` to
`DesignTimeFactory.AllModules` and register the module in the Hub.

## Conventions

- Product name only in `Directory.Build.props`; package versions only in `Directory.Packages.props`.
- EF Core is pinned to 9.x (the MariaDB provider, Pomelo, supports EF 9).
- UI text only from `Localization/Strings*.resx` via `{loc:Loc Key}`; sizes/colours from `Theme/DesignTokens.xaml`.
- Warnings are errors; analyzers on.
