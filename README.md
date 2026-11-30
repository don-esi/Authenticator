# Authenticator

Local-first **WPF** authenticator for Windows: TOTP codes and a shared **SQL Express** password vault that syncs and reconciles across LastPass, KeePass, and other providers (Diff/consolidate, write-back), plus browser autofill.

**Current release:** [1.2.0](https://github.com/don-esi/Authenticator/releases) (Phases A–C, E–G complete).

## Requirements

- Windows 10 version 2004+ (build 19041) or Windows 11
- **SQL Server Express** (Setup installs `SQLEXPRESS` when missing on Host installs)
- Optional: Windows Hello, YubiKey (OTP wedge)
- Optional: Chrome / Edge / Firefox for vault autofill (extension + native host shipped with Setup)

## Install (recommended)

1. Download `AuthenticatorSetup-1.2.0.exe` from the [latest release](https://github.com/don-esi/Authenticator/releases), **or** build it:

```powershell
.\packaging\build-setup.ps1
```

Requires [Inno Setup 6.4+](https://jrsoftware.org/isinfo.php) and the .NET 11 SDK. Output: `packaging\dist\AuthenticatorSetup-1.2.0.exe`.

2. Run Setup **as administrator**.
3. Choose **Host** (this machine owns SQL Express) or **Join** (connect to an existing shared instance via discovery / `connection.json`).
4. If Express is missing on Host, Setup downloads and silently installs `SQLEXPRESS`.
5. Launch Authenticator → first-run unlock (PIN and/or Windows Hello) → optional JSON / Google Authenticator **export** import.
6. Browser autofill: Settings → Browser autofill, or Load unpacked from `{install}\Browser` if Chromium force-install did not apply.

Default connection after Host install:

`%LocalAppData%\Authenticator\connection.json` → `Server=.\SQLEXPRESS`, `Database=Authenticator`

### Updating

Run the newer `AuthenticatorSetup-*.exe` as administrator. Setup uninstalls the previous AppId install, then installs the new build. LocalAppData credentials, preferences, and the SQL database are preserved.

## Features

- **Codes:** TOTP folders, search, sort, condensed / large / squares; QR or manual add; backup codes
- **Lock:** PIN, YubiKey OTP, Windows Hello; secrets encrypted at rest when unlock is configured
- **Desktop:** edge dock handle, tray, global hotkey
- **Shared vault:** multi-machine SQL Express SoR, offline encrypted backup, VDEK recovery enroll
- **Provider sync:** Connect / Import / Sync with LastPass (live + OTP), KeePass `.kdbx` write-back, and other managers via JSON façade — Shared vault is the hub
- **Reconcile:** Diff (per-field Apply + history undo), Consolidate duplicates so linked vaults match, favorites across types
- **Autofill:** desktop auto-fill/login + Chrome/Edge/Firefox extension via native messaging
- **Codes interop:** JSON import/export; Google Authenticator migration *export* import

## Data layout

| Location | Contents |
|----------|----------|
| SQL Server `Authenticator` DB | Codes, vault items, folders, links, reconcile history, settings |
| `%LocalAppData%\Authenticator\lock-credentials.bin` | Unlock methods (DPAPI) |
| `%LocalAppData%\Authenticator\codes-ui-preferences.json` | Theme, tray, hotkey, dock prefs |
| `%LocalAppData%\Authenticator\connection.json` | SQL Server / database / discovery |
| `%LocalAppData%\Authenticator\provider-connections.bin` | Saved password-manager Connect sessions (DPAPI) |
| `%LocalAppData%\Authenticator\logs\` | Rolling Serilog files |
| `{install}\Browser`, `{install}\NativeHost` | Extension + native messaging host |

## Develop

```powershell
dotnet run --project Authenticator.Wpf\Authenticator.Wpf.csproj
```

Point SQL at your instance with `%LocalAppData%\Authenticator\connection.json`:

```json
{
  "Server": ".\\SQLEXPRESS",
  "Database": "Authenticator"
}
```

Open `Authenticator.slnx` in Visual Studio if you prefer.

## Phases / changelog

- Roadmap: [docs/phases/README.md](docs/phases/README.md) (A→G done; maintenance / polish)
- Release history: [CHANGELOG.md](CHANGELOG.md)
