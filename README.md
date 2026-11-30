# Authenticator

Local-first **WPF** authenticator for Windows: TOTP codes and a shared **SQL Express** password vault that syncs and reconciles across LastPass, KeePass, and other providers (Diff/consolidate, write-back). Browser autofill is available but still **work in progress**.

**Current release:** [1.2.0](https://github.com/don-esi/Authenticator/releases)

## Requirements

- Windows 10 version 2004+ (build 19041) or Windows 11
- **SQL Server Express** (Setup installs `SQLEXPRESS` when missing on **Host** installs; **Join** clients use the shared host)
- Optional: Windows Hello, YubiKey (OTP wedge)
- Optional: Chrome / Edge / Firefox for vault autofill (extension + native host ship with Setup; autofill is WIP)

## Install

Most people only need the Setup from Releases — you do **not** need Inno Setup or the .NET SDK.

1. Download `AuthenticatorSetup-1.2.0.exe` from the [latest release](https://github.com/don-esi/Authenticator/releases).
2. Run Setup. It requests elevation via UAC when needed (no need to “Run as administrator” yourself).
3. Choose a role:
   - **Host** — this PC owns the shared SQL Express vault (Setup installs Express if missing)
   - **Join** — client PC; skips Express and connects via LAN discovery or Settings
   - **Local-only** — private Express on this PC only
4. Launch Authenticator → first-run unlock (PIN and/or Windows Hello) → optional backup import.
5. Browser autofill (WIP — not 100% reliable yet): Settings → Browser autofill, or Load unpacked from `{install}\Browser` if force-install did not apply.

Default connection after Host install:

`%LocalAppData%\Authenticator\connection.json` → `Server=.\SQLEXPRESS`, `Database=Authenticator`

### Updating

Run the newer `AuthenticatorSetup-*.exe` (accept UAC if prompted). Setup replaces the previous install; LocalAppData credentials, preferences, and the SQL database are preserved.

## Features

- **Codes:** TOTP folders, search, sort, condensed / large / squares; QR or manual add; backup codes
- **Lock:** PIN, YubiKey OTP, Windows Hello; secrets encrypted at rest when unlock is configured
- **Desktop:** edge dock handle, tray, global hotkey
- **Shared vault:** multi-machine SQL Express SoR, offline encrypted backup, VDEK recovery enroll
- **Provider sync:** Connect / Import / Sync with LastPass (live + OTP), KeePass `.kdbx` write-back, and other managers via JSON façade — Shared vault is the hub
- **Reconcile:** Diff (per-field Apply + history undo), Consolidate duplicates so linked vaults match
- **Autofill:** desktop auto-fill/login; browser extension via native messaging (**WIP** — works on many sites, not rock-solid yet)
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

## More

- **Build / develop:** [BUILD.md](BUILD.md)
- **Release history:** [CHANGELOG.md](CHANGELOG.md)
- **Roadmap (complete):** [docs/phases/README.md](docs/phases/README.md)
