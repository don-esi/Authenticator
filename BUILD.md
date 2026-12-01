# Build & develop

For people who want to run from source or produce `AuthenticatorSetup-*.exe`.  
**End users:** download Setup from [Releases](https://github.com/don-esi/Authenticator/releases) — see [README.md](README.md). You do not need this file.

## Prerequisites

- Windows 10/11
- [.NET 11 SDK](https://dotnet.microsoft.com/download)
- SQL Server Express (or point `connection.json` at an existing instance)
- To build the installer: [Inno Setup 6.4+](https://jrsoftware.org/isinfo.php) (6.4+ / 7 for `DownloadTemporaryFile`)

## Run from source

```powershell
dotnet run --project Authenticator.Wpf\Authenticator.Wpf.csproj
```

Or open `Authenticator.slnx` in Visual Studio.

Point SQL at your instance with `%LocalAppData%\Authenticator\connection.json`:

```json
{
  "Server": ".\\SQLEXPRESS",
  "Database": "Authenticator"
}
```

If the file is missing, the app defaults to `.\SQLEXPRESS`.

## Build the installer

From repo root:

```powershell
.\packaging\build-setup.ps1
```

Output: `packaging\dist\AuthenticatorSetup-<version>.exe` (version comes from `Authenticator.Wpf.csproj`).

Debug Setup (DEBUG constants on — Skip unlock available; filename postfix `-debug`):

```powershell
.\packaging\build-setup.ps1 -Configuration Debug
```

Output: `packaging\dist\AuthenticatorSetup-<version>-debug.exe`.

Details (CRX pack, native host, Express bootstrap, upgrade behavior): [packaging/README.md](packaging/README.md).

## Tests

Uses **xunit.v3** with Microsoft.Testing.Platform (`global.json` → `test.runner`).

```powershell
dotnet test --project Authenticator.Tests\Authenticator.Tests.csproj -c Release
```

Filter by trait:

```powershell
dotnet test --project Authenticator.Tests\Authenticator.Tests.csproj -c Release -- --filter-trait "Category=Effectiveness"
dotnet test --project Authenticator.Tests\Authenticator.Tests.csproj -c Release -- --filter-trait "Category=Performance"
```

`Authenticator.Tests` covers crypto effectiveness (RFC 6238 TOTP, AES-GCM field seal, PIN/recovery wrap, unlock store) plus latency budgets and domain/password helpers. Pure WPF helpers (`VaultDomain`, `PasswordGeneratorService`) are linked into the test project so the suite does not pull Syncfusion/SQL.

### UI day tour + profiling (local / manual)

`Authenticator.UiTests` drives a **Debug** `Authenticator.Wpf` instance with FlaUI (Codes → Backup → Settings → Vault → Providers → optional Diff → Consolidate). Steps open chrome and **cancel/close** — no Save / Apply / delete. Diff is skipped when no live+synced provider is available.

Prerequisites: desktop session, working `connection.json` + SQL, unlock methods configured, **Debug** build (SkipUnlock is DEBUG-only). The suite writes `SkipUnlock: true` / `DockPinned: true` into LocalAppData prefs for the run and restores them afterward. It also drops `%LocalAppData%\Authenticator\ui-test-hooks.on` (and/or `AUTHN_UI_TEST_HOOKS=1`) so Debug Vault exposes tiny automation targets, forces an undocked window (no dock pulse), fills Add-account / Add-vault forms with invented values then Cancel, and **reconnects all saved providers** with stored credentials then import-syncs (debug vaults; OK to stress). Diff menu probing is skipped.

```powershell
dotnet build Authenticator.Wpf\Authenticator.Wpf.csproj -c Debug
dotnet test --project Authenticator.UiTests\Authenticator.UiTests.csproj -c Debug -- --filter-trait "Category=Ui"
```

CPU sample the live WPF process while the same tour runs (`artifacts/ui-profile/` — already gitignored via `artifacts/`):

```powershell
dotnet tool install -g dotnet-trace   # once
.\scripts\ui-profile.ps1
.\scripts\ui-profile.ps1 -ConvertSpeedscope
```

Open the `.nettrace` in Visual Studio Performance Profiler / PerfView, or the Speedscope JSON at [speedscope.app](https://www.speedscope.app/). Attach-only: set `AUTHN_UI_ATTACH_PID` to a running Debug PID (used by the profile script).
## Solution layout

| Path | Role |
|------|------|
| `Authenticator.Wpf` | Main WPF app (code-behind; no MVVM) |
| `Authenticator.Wpf/Views/` | UI tree: `Shell`, `Codes`, `Vault` (+ `Reconcile`), `Providers`, `Settings` |
| `Authenticator.Wpf/GlobalUsings.cs` | Shared WPF / project usings |
| `Authenticator.Crypto` | TOTP / vault crypto helpers |
| `Authenticator.Tests` | Unit + performance-budget suite |
| `Authenticator.UiTests` | FlaUI day-tour UI suite (local; `Category=Ui`) |
| `scripts/ui-profile.ps1` | Launch Debug app + `dotnet-trace` CPU sample during UiTests |
| `Authenticator.NativeHost` | Browser native messaging host |
| `Authenticator.Browser` | Chrome / Edge / Firefox extension (unpacked) |
| `packaging/` | Inno script + `build-setup.ps1` |
| `docs/phases/` | Phase handoffs (A–G done; **H** active) |
