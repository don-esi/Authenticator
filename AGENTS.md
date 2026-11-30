# Authenticator — agent instructions

Strategic guidance for Agent. Roadmap / slices: `docs/phases/`. Always-apply hard rules: `.cursor/rules/` and user rules (e.g. no hot-path ensure).

Post-hoc architecture notes from building this app. Most were missed on the first pass and paid for in rework or profiler time. Treat them as design constraints for new work — not a bug museum, and not a substitute for reading phase docs.

---

## Lifecycle vs hot path

Expensive or idempotent setup (schema ensure, migrate, `EnsureCreated`, warm caches, “just in case” probes) runs at a **boundary**: startup, connection/role change, or an explicit versioned checkpoint.

Hot paths (per-item import, suppress lookup, sync loop, UI click) **assume the world is ready**. They do not re-ensure.

Same class of failure: **N+1 I/O inside bulk loops**. Preload indexes; batch writes. Per-item round-trips are a design failure, not a later optimization.

## Critical path is minimal

Unlock and first interactive paint depend only on what is required to be usable. Optional work (provider reconnect, tray/hotkey, discovery, non-blocking sync) is deferred — after unlock, after `ContentRendered`, or on explicit user action.

## Secrets stay sealed

The default data plane for lists and idle UI is sealed or cleared. Plaintext appears only behind an explicit operation (copy, reveal, Diff, password search). Prefer decrypt off the UI dispatcher when doing bulk reveal.

## Integrations are evidence-bound

Provider/protocol behavior is coded from specs, captures, or real responses you have. Do not invent wire fields, error maps, or “probably OTP” branches without evidence.

## Vault topology

**Shared SQL is the system of record.** Providers are mirrors.

Sync / Diff / consolidate means: make every linked vault match the survivor (update / create / delete same-provider dupes, including folder/path where the provider supports it). Suppress-lists and link rows are mechanics and fallbacks — not the product goal.

Import and soft-merge preserve provider origin timestamps (`touchModifiedAt: false`). Only real user edits and Diff Apply bump `ModifiedAt`.

## Shell / desktop

WPF **code-behind only** (no MVVM). Local-first; no Google account requirement.

Companion window lifecycle is owned by the app (`ShutdownMode=OnExplicitShutdown`): close/minimize can hide or collapse to dock; process exit is explicit (tray Exit / Settings Exit / `RequestExit`). Dock auto-hide must not fight unlock UI, owned popups, or external window managers that displace the flyout.

---

## What this file is not

Do not grow this into a changelog of fixed bugs (dock suppress edge cases, rebuild file locks, Syncfusion control picks, etc.). Those belong in code, tests, and phase notes. Keep this file short and strategic.
