# Phase handoffs & roadmap

Product: local-first **WPF** app for **TOTP 2FA codes** and a **shared SQL Express password vault**, with provider sync/reconcile and (WIP) browser autofill. Stack: `Authenticator.Wpf` code-behind (**no MVVM**). Google Authenticator *export* import is supported; there is no Google sign-in / cloud identity.

**Roadmap status:** Phases **A → C, E → G are complete.** There is no Phase H yet. Work from here is **maintenance / polish** (pick a focused chat, not a new lettered phase unless scope warrants one).

Consumer install: [README.md](../../README.md) · Build/dev: [BUILD.md](../../BUILD.md) · Releases: [CHANGELOG.md](../../CHANGELOG.md)

---

## Order (historical)

```
A (Codes UX) → B (Interop) → C (Security) → E (Desktop) → F (Ship) → G (Shared Vault)
```

Phase **D (Passwords)** was removed historically — vault work is **Phase G**, not a revival of D.

---

## Phase summary

| Phase | Name | Status | What it delivered |
|-------|------|--------|-------------------|
| **[A](A.md)** | Codes UX polish | Done | Favorites, theme, codes chrome; condensed default |
| **[B](B.md)** | Migration / interop | Done | Google Authenticator export import; JSON import/export harden; Aegis deferred |
| **[C](C.md)** | Security hardening | Done | Secrets encrypted at rest when unlock configured; Windows Hello; idle mask/lock |
| **D** | *(removed)* | — | Superseded by G |
| **[E](E.md)** | Desktop convenience | Done | Tray, global hotkey, **dock-to-edge** red half-circle handle + flyout |
| **[F](F.md)** | Ship | Done | Inno Setup, SQL Express bootstrap, versioning, first-run unlock/import |
| **[G](G.md)** | Shared Vault | Done (initial) | Shared SQL SoR, providers, Diff/consolidate, autofill stack, Host/Join |

Detail, slices, and exit criteria live in each phase file. Prefer **one chat (or PR) per slice** when doing new lettered work; for polish, one focused theme per chat.

---

## How to start a work chat

1. Open a **new** Agent chat on this repo.
2. For unfinished lettered work: paste the **Starter prompt** from that phase file.
3. For post-G polish: state the theme explicitly (e.g. “browser autofill reliability only”) and stay inside that scope.
4. Do not open the next lettered phase until the current phase **Exit criteria** are met.
5. When finishing, update that phase file’s **Status** / follow-ups (or this README’s next-steps list).

---

## Shipped capabilities (do not re-litigate unless broken)

### Codes (A–B)
- TOTP list: folders, search, sort, condensed / large / squares
- Add account (QR capture / manual); backup codes tab
- Favorites pin first; theme light/dark/system
- JSON import/export; Google Authenticator migration *export* import (duplicates skipped by service+username+secret)

### Security & desktop (C, E)
- Lock: PIN, YubiKey OTP wedge, Windows Hello
- Secrets encrypted at rest when unlock methods are configured
- Idle mask / lock consistent with settings
- Dock-to-desktop handle (edge + offset persisted); tray; global hotkey (respects lock)

### Ship (F)
- `AuthenticatorSetup-*.exe` (self-contained win-x64); Host / Join / Local-only role page
- Express install when missing on Host; `connection.json` under LocalAppData
- First-run unlock; version in Settings; sideload update = newer Setup

### Shared vault (G)
- Multi-machine SQL Express SoR; shared VDEK; recovery enroll; offline encrypted backup
- UDP discovery while Host app is advertising (port **38455**, `AuthenticatorSql/1`) — not required after Join has `connection.json`
- Vault CRUD, folders, generator, typed fields / card popouts, favorites
- Providers: Connect / Import / Sync (LastPass live + OTP; KeePass `.kdbx` write-back; others via JSON façade)
- Diff (per-field Apply, history undo); Consolidate duplicates (Suggested / Board / Select; Update-all alignment)
- Origin provider trail; desktop auto-fill/login + Relevant filter
- Browser extension + NativeHost shipped with Setup (**autofill still WIP**)

---

## Explicit non-goals / won’t do (for now)

From Phase G triage — do not spend chats on these unless product priorities change:

| Item | Why |
|------|-----|
| Interactive MFA Connect for Bitwarden / Dashlane / etc. | No test accounts; keep JSON façade |
| Always-on discovery helper when Host app is closed | Clients use saved `connection.json` → SQL Express directly |
| Unify 2FA Folders with VaultFolders | Different domains |
| Browser store listings / signed Firefox XPI / silent CRX | Store / signing pain; Load unpacked works |

---

## Potential next steps (maintenance)

No required order. Prefer small chats. Highest-pain first based on current product feedback:

### P0 — worth doing when it bites
1. **Browser autofill reliability** — extension + native pipe + matching; README already marks WIP. Harden fill on common login forms, reconnect after lock, clearer failure UX.
2. **Diff UX polish** — still awkward; try-selection (open site → test selected password before Apply) was parked as usable-but-rough.
3. **Day-to-day friction** — empty states, copy, consolidate busy UX, dock/menu edge cases as they show up in real use.

### P1 — valuable, not urgent
4. **Provider sync edge cases** — trash/recycle already skipped; more LastPass/KeePass write-back failures surfaced cleanly; import repair for older typed rows.
5. **Join / Host docs in-app** — first Join discovery failures (Host app closed, firewall) explained in Settings copy.
6. **Offline backup / reconnect** — queue reconcile stress-test when Shared drops mid-session.

### P2 — later / optional new phase
7. **Browser distribution** — store listing, signed XPI, reliable enterprise force-install (was deferred).
8. **Extra code importers** — Aegis etc. (Phase B deferred) if someone needs them.
9. **Product naming** — GitHub is `Authenticator`; marketing name still open if “Authenticator” feels too generic.
10. **New lettered phase** — only if a coherent epic appears (e.g. “H — Autofill GA” or multi-user SQL auth). Don’t invent H for random polish.

### Suggested chat starters

```
Browser autofill reliability only — D:\Source\Authenticator.
Read docs/phases/README.md and G.md G10/G11 notes. Improve fill/match robustness; no store listing work.
```

```
Diff UX polish only — D:\Source\Authenticator.
Read docs/phases/G.md Diff/reconcile section. Improve awkward flows; optional try-selection if it stays small.
```

---

## Phase file index

| File | Use when |
|------|----------|
| [A.md](A.md) | Codes UX history / exit criteria |
| [B.md](B.md) | Import interop history |
| [C.md](C.md) | Encryption / Hello / idle lock |
| [E.md](E.md) | Dock, tray, hotkey |
| [F.md](F.md) | Installer / first-run / versioning |
| [G.md](G.md) | Vault, providers, Diff/consolidate, autofill — **richest follow-up detail** |

G.md remains the source of truth for reconcile identity rules, provider commit invariants, and slice-level follow-ups.
