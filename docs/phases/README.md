# Phase handoffs & roadmap

Product: local-first **WPF** app for **TOTP 2FA codes** and a **shared SQL Express password vault**, with provider sync/reconcile and (WIP) browser autofill. Stack: `Authenticator.Wpf` code-behind (**no MVVM**). Google Authenticator *export* import is supported; there is no Google sign-in / cloud identity.

**Roadmap status:** Phases **A → C, E → G are complete.** Active next phase: **[H — Hardening](H.md)** (bridge auth, SkipUnlock gate, auto-lock, Join/SQL trust). Other polish stays ad-hoc unless it fits an H slice.

Consumer install: [README.md](../../README.md) · Build/dev: [BUILD.md](../../BUILD.md) · Releases: [CHANGELOG.md](../../CHANGELOG.md)

---

## Order

```
A (Codes UX) → B (Interop) → C (Security) → E (Desktop) → F (Ship) → G (Shared Vault) → H (Hardening)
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
| **[H](H.md)** | Hardening | In progress (H1, H2 done) | Bridge auth, SkipUnlock gate, default auto-lock, Join/SQL/firewall trust, unlock hygiene |

Detail, slices, and exit criteria live in each phase file. Prefer **one chat (or PR) per slice**. For H, paste a **single-slice** starter from `H.md` (H1 first).

---

## How to start a work chat

1. Open a **new** Agent chat on this repo.
2. For lettered work: paste a **Starter prompt** from that phase file (for **H**, prefer one slice: H1, H2, …).
3. For ad-hoc polish outside H: state the theme explicitly and stay inside that scope.
4. Do not start the next phase (or next H slice group) until the current exit criteria / slice is done — unless the user expands scope.
5. When finishing, update that phase file’s **Status** table and checkboxes.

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

## Potential next steps

### Active — Phase H (use these chats)

See **[H.md](H.md)** for full slice table, exit criteria, and copy-paste starters.

Recommended order: **H1** (bridge auth) → **H2** (SkipUnlock) → **H3** (auto-lock default) → **H4–H6** (Join/SQL/firewall) → **H7–H8** (hygiene). Optional **H9** autofill reliability in parallel after H1.

```
Phase H slice H1 only — Bridge auth for D:\Source\Authenticator.

Read docs/phases/README.md and docs/phases/H.md (H1 notes).
Authenticate the vault NativeHost/TCP bridge so other local processes cannot getCredentials without the session token. Invalidate on lock.
WPF code-behind only; no MVVM. Update H.md when done.
```

### Outside H — ad-hoc polish

1. **Diff UX polish** — still awkward; try-selection parked as usable-but-rough.
2. **Day-to-day friction** — empty states, consolidate busy UX, dock/menu edge cases.
3. **Provider sync edge cases** — write-back failure surfacing; import repair for older typed rows.
4. **Product naming** — GitHub is `Authenticator`; marketing name still open.

Still won’t-do: browser store listings, always-on discovery helper, Bitwarden/Dashlane interactive MFA, unify 2FA/vault folders.

---

## Phase file index

| File | Use when |
|------|----------|
| [A.md](A.md) | Codes UX history / exit criteria |
| [B.md](B.md) | Import interop history |
| [C.md](C.md) | Encryption / Hello / idle lock |
| [E.md](E.md) | Dock, tray, hotkey |
| [F.md](F.md) | Installer / first-run / versioning |
| [G.md](G.md) | Vault, providers, Diff/consolidate, autofill — reconcile rules / follow-ups |
| [H.md](H.md) | **Active** hardening plan — bridge, unlock, Join/SQL, hygiene |

G.md remains the source of truth for reconcile identity rules and provider commit invariants. **H.md** is the active security hardening backlog.
