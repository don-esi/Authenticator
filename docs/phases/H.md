# Phase H — Hardening

**Status:** In progress (H1, H2 done)  
**Depends on:** Phase G (Shared Vault)  
**Next phase:** — (or polish / naming; no I yet)

## Goal

Close the highest-impact trust gaps from the post-G security review: same-user malware against the unlocked vault bridge, debug unlock bypasses, weak Host/Join LAN trust, and default session lifetime. Stay **WPF code-behind; no MVVM.** Do not invent new product features except as needed for security UX (prompts, warnings, Settings toggles).

Threat model priority: **same-user malware > LAN attacker with SQL write > LAN without SQL creds > remote unauthenticated.**

## Slices (one chat / PR each)

Order: **H1 → H2 → H3**, then **H4 → H5 → H6** (LAN), then **H7 → H8** (hygiene). Optional **H9** can run in parallel after H1 if autofill reliability is blocking users.

| ID | Outcome | Status |
|----|---------|--------|
| **H1** | Authenticate the vault↔NativeHost bridge so local processes cannot pull plaintext credentials without proof | Done |
| **H2** | Gate or remove production SkipUnlock / `TryUnlockForDebug`; debug-only or strongly protected | Done |
| **H3** | Sensible **default auto-lock** when unlock methods exist; bridge stops on lock | Not started |
| **H4** | Join/discovery hardening: full VDEK fingerprint confirm; warn on prefix-only / spoofable ads | Not started |
| **H5** | SQL connection hardening: reduce/eliminate blanket `TrustServerCertificate=True`; document LAN TLS options | Not started |
| **H6** | Host firewall rules scoped (Private profile / tighter) — not all profiles by default | Not started |
| **H7** | Unlock hygiene: stronger PIN minimum (or passphrase nudge); recovery-key clipboard auto-clear | Not started |
| **H8** | Offline backup honesty + optional file sealing: README/docs match field-vs-container encryption; improve if cheap | Not started |
| **H9** | *(Optional / parallel)* Browser autofill reliability — fill/match/reconnect; **not** store listing | Not started |

## Context (findings → slices)

| Severity | Finding | Slice |
|----------|---------|-------|
| Critical | Unauthenticated TCP `127.0.0.1:38456` `getCredentials` while unlocked | **H1** |
| High | SkipUnlock / `TryUnlockForDebug` + plaintext `debug-preferences.json` | **H2** |
| High | Auto-lock default `0` (off) | **H3** |
| High | Unsigned UDP discovery; Join trusts 8-char fingerprint prefix | **H4** |
| High | Host opens 1433/1434/38455; `TrustServerCertificate=True` | **H5**, **H6** |
| Medium | PIN min 4; recovery clipboard never clears; offline SQLite not container-encrypted | **H7**, **H8** |
| Medium | Provider DPAPI bins, Yubi heuristic OTP, domain equivalence | Document / defer unless in-scope; equivalence abuse mitigated by **H1** |

Full review narrative lived in the Security Review chat; do not re-litigate VDEK/AES-GCM field seal or Chromium `allowed_origins` — those are sound.

## Key files (starting points)

- Bridge: `Services/VaultNativePipeServer.cs`, `Authenticator.NativeHost/Program.cs`, `Authenticator.Browser` background
- Unlock/debug: `Services/DebugPreferences.cs`, `Authenticator.Crypto/LockCredentialStore.cs`, `Views/Shell/MainWindow.xaml.cs`, `Views/Settings/SettingsView` debug UI
- Auto-lock: `AppSettings` / idle lock paths in `Views/Shell/MainWindow`
- Discovery/Join: `Services/SqlDiscoveryService.cs`, `Data/ConnectionConfig.cs`, Settings discovery UX, `VaultCrypto` fingerprint
- SQL/TLS: connection string builders (`TrustServerCertificate`), `packaging/Authenticator.iss` firewall/`TCPENABLED`
- Offline: `OfflineVaultDbContext`, README / BUILD wording
- Tests: `Authenticator.Tests` (crypto effectiveness + performance budgets)

## Slice notes

### H1 — Bridge auth
- Prefer: per-unlock session token in a user-ACL-only file **or** named pipe with tight DACL; NativeHost must present token on each request.
- Extension must not embed a long-lived secret in source; token comes from NativeHost↔app handshake after unlock.
- On lock: stop listener, invalidate token.
- Optional later: per-fill user gesture — out of scope unless H1 alone is insufficient.
- **Done:** TCP loopback kept. `VaultNativePipeServer.Start()` writes a fresh random token to `%LocalAppData%\Authenticator\bridge-session.token` (protected DACL, current user only); `Stop()` (lock / app exit) clears it, deletes the file, stops the listener. Every request (ping, tabChanged, getCredentials) without a matching `bridgeToken` gets `{ok:false, reason:"unauthorized"}` before any vault read (constant-time compare). Reveal re-checks the session so a mid-request lock returns `locked`. NativeHost reads the file per request and attaches the token in `ForwardToVault`; no token file → `unavailable`. Helper: `Services/BridgeSessionToken.cs` (tests in `Authenticator.Tests`).

### H2 — SkipUnlock
- **Done:** `#if DEBUG` at call sites + `TryUnlockForDebug` no-op in Release; Settings toggle panel collapsed outside DEBUG.
- Developer mode + vault purge remain available in Release (separate from skip-unlock).

### H3 — Auto-lock default
- When any unlock method is configured, default idle auto-lock to a finite timeout (suggest **5–15 minutes**; pick one and document).
- Existing installs: migrate carefully (don’t surprise power users who set 0 — either keep 0 if explicitly saved, or one-time nudge). Prefer: change **default for new** profiles; leave explicit `0` alone.
- Lock must tear down bridge (ties to H1).

### H4 — Discovery / Join
- After connect, verify **full** `VaultCrypto.VdekFingerprint` (or recovery enroll path) — not prefix-only trust.
- UI: show fingerprint; require confirm on first Join to a discovered host.
- Document that UDP ads are untrusted beacons only.

### H5 / H6 — SQL + firewall
- H5: encrypted connections; avoid trusting any cert by default where feasible; Settings escape hatch for lab LAN.
- H6: Inno firewall rules → Private profile (or documented advanced); Host-only.

### H7 / H8 — Hygiene
- H7: PIN length ≥ 6 or 8 (product choice); clipboard clear ~30s for recovery key.
- H8: Fix “encrypted backup” wording if container encryption slips; SQLCipher/DPAPI wrap only if cost is acceptable in-slice.

### H9 — Autofill WIP
- Reliability only (forms, lock/reconnect, match). No Chrome Web Store / AMO work (still won’t-do).

## Exit criteria

- [x] Local process without the session token cannot obtain passwords via the bridge while unlocked (H1)
- [x] Release builds cannot SkipUnlock / debug-auto-unwrap via AppData JSON alone (H2)
- [ ] New installs with unlock configured get a non-zero auto-lock default; bridge dies on lock (H3)
- [ ] Join path confirms real VDEK fingerprint (or recovery enroll), not advertiser prefix alone (H4)
- [ ] SQL trust / Host firewall posture improved and documented (H5–H6)
- [ ] PIN/recovery clipboard hygiene shipped (H7); offline backup docs accurate (H8)
- [ ] Still WPF code-behind only; no MVVM
- [ ] README / phases index reflect hardening status; bump version when shipping H

## Out of scope (unless user expands)

- Browser store listings / signed XPI
- Always-on discovery when Host app closed
- Interactive MFA for Bitwarden/Dashlane/etc.
- Unifying 2FA folders with vault folders
- Full SQLCipher rewrite as a mega-project (H8 is honesty-first)

## Follow-ups

- **H1 (done):** Bridge token is same-user only by design (a process running as the user can still read the file — that is the OS boundary; per-fill gesture remains the optional next step). An open port still implies "unlocked" since the listener only runs while unlocked.
- **H2 (done):** Skip unlock gated with `#if DEBUG` (`Views/Shell/MainWindow`, `Views/Settings/SettingsView`, `TryUnlockForDebug`).
- **Tests:** `Authenticator.Tests` covers crypto effectiveness / performance budgets (ad-hoc; not an H slice).

## Starter prompts (paste into a **new** chat)

### Whole phase (only if you want one chat to drive H1→H3 first)

```
Phase H only — Hardening for D:\Source\Authenticator.

Read docs/phases/README.md and docs/phases/H.md.
Implement H1 → H2 → H3 in order. Stay WPF code-behind; no MVVM.
Do not start H4+ unless I expand scope.

When done with each slice: update H.md Status table. When H1–H3 exit criteria are met, check those boxes.
```

### Single-slice (preferred)

```
Phase H slice H1 only — Bridge auth for D:\Source\Authenticator.

Read docs/phases/README.md and docs/phases/H.md (H1 notes).
Authenticate the vault NativeHost/TCP bridge so other local processes cannot getCredentials without the session token. Invalidate on lock.
WPF code-behind only; no MVVM. Update H.md when done.
```

```
Phase H slice H2 only — SkipUnlock gating for D:\Source\Authenticator.

Read docs/phases/H.md H2. Remove or hard-gate SkipUnlock / TryUnlockForDebug in release builds.
Update H.md when done.
```

```
Phase H slice H3 only — Default auto-lock for D:\Source\Authenticator.

Read docs/phases/H.md H3. Sensible default auto-lock for new unlock configs; preserve explicit user 0; bridge stops on lock.
Update H.md when done.
```

```
Phase H slice H4 only — Join/discovery fingerprint for D:\Source\Authenticator.

Read docs/phases/H.md H4. Full VDEK fingerprint confirm on Join; treat UDP ads as untrusted.
Update H.md when done.
```

```
Phase H slices H5+H6 — SQL TLS + Host firewall for D:\Source\Authenticator.

Read docs/phases/H.md H5/H6. Harden TrustServerCertificate posture and scope Inno firewall rules.
Update H.md when done.
```

```
Phase H slices H7+H8 — Unlock hygiene + offline backup docs for D:\Source\Authenticator.

Read docs/phases/H.md H7/H8. PIN/clipboard hygiene; accurate offline encryption wording (seal file only if cheap).
Update H.md when done.
```

```
Phase H slice H9 only — Browser autofill reliability for D:\Source\Authenticator.

Read docs/phases/H.md H9 and G.md G10/G11 notes. Improve fill/match/reconnect only — no store listing.
Update H.md when done.
```
