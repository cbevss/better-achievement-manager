# SAM Remake — Design (approved 2026-12-06)

## Intent
Remake gibbed's Steam Achievement Manager 7.0.41 with a modern, easier-to-navigate UI,
keeping the exact same capabilities.

## Goals
- List owned Steam games (same game list source + ownership check as the original).
- Per game: view achievements (icon, name, description, unlocked, unlock time, protected flag),
  lock/unlock individually, unlock all / lock all / invert, edit int/float stats,
  reset all stats (optionally with achievements), commit ("Save") to Steam.
- Search games, search achievements, "locked only"/"unlocked only" filters, progress bar,
  visible unsaved-changes state.

## Non-goals / anti-goals
- No new capabilities beyond the original (no automation/timers, no account features).
- Must not break the Steam per-process app-id rule.

## Constraints
- Steam binds one app id per process (SteamAppId env var before client init).
- steamclient64.dll interop as in SAM.API (64-bit only).

## Approaches considered
1. **WPF on .NET 8, one window + per-game helper process (chosen).** Native interop is easy,
   good theming, single portable exe.
2. Two windows like the original, restyled — rejected: user wants easier navigation.
3. Electron/WinUI 3 — rejected: native bridging / packaging overhead.

## Design
- `SAM.API` ported from the original (64-bit interop, zlib-licensed, attribution kept).
- One exe `SAMRemake.exe`:
  - no args → UI process (binds app id 0 for ownership checks + game list).
  - `--worker <appid>` → hidden helper; initializes Steam for that app, loads schema
    (`appcache/stats/UserGameStatsSchema_<id>.bin`, KeyValue parser from original),
    speaks line-delimited JSON over stdin/stdout (load, set achievement, set stat, store, reset).
- UI: left pane game list (search, type filter, logos), right pane tabs Achievements / Stats,
  toolbar (Unlock all, Lock all, Invert, Reset, Refresh, Save), dark theme.
- Builder's calls: game list cached in %LocalAppData%; icons cached on disk.
