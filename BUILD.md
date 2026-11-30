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

```powershell
dotnet test Authenticator.Tests\Authenticator.Tests.csproj -c Release
```

Filter by trait:

```powershell
dotnet test Authenticator.Tests\Authenticator.Tests.csproj --filter Category=Effectiveness -v n
dotnet test Authenticator.Tests\Authenticator.Tests.csproj --filter Category=Performance -v n
```

`Authenticator.Tests` covers crypto effectiveness (RFC 6238 TOTP, AES-GCM field seal, PIN/recovery wrap, unlock store) plus latency budgets and domain/password helpers. Pure WPF helpers (`VaultDomain`, `PasswordGeneratorService`) are linked into the test project so the suite does not pull Syncfusion/SQL.

## Solution layout

| Path | Role |
|------|------|
| `Authenticator.Wpf` | Main WPF app (code-behind; no MVVM) |
| `Authenticator.Wpf/Views/` | UI tree: `Shell`, `Codes`, `Vault` (+ `Reconcile`), `Providers`, `Settings` |
| `Authenticator.Wpf/GlobalUsings.cs` | Shared WPF / project usings |
| `Authenticator.Crypto` | TOTP / vault crypto helpers |
| `Authenticator.Tests` | Unit + performance-budget suite |
| `Authenticator.NativeHost` | Browser native messaging host |
| `Authenticator.Browser` | Chrome / Edge / Firefox extension (unpacked) |
| `packaging/` | Inno script + `build-setup.ps1` |
| `docs/phases/` | Phase handoffs (A–G done; **H** active) |
