# Changelog

All notable changes to **SailwindHeraldChat** will be documented in this file.

## [1.0.0] - 2026-12-08

### Added
- Standalone BepInEx client mod (`SailwindHeraldChat.dll`, net46) decoupled via `CoopModBridge` with zero compile-time reference to `SailwindCoop.dll`.
- Diegetic 3D parchment Herald scroll overlay attached onto vanilla `ShipItemScroll` instances (held or placed nearby), with pulsing unread wax seal indicator, mouse-wheel pagination, UTF-16/Cyrillic/Latin word wrapping, and optional ink-set / totem item policies.
- Co-op input isolation via official `CoopModBridge` v2 input capture (`SetInputCapture` / `GetExternalUiBlocks`, 0 Harmony hooks on `SailwindCoop`) with automatic v1 soft-reflection fallback on older `SailwindCoop` versions, plus `GameInput` / `InventoryHotkeys` / `StartMenu` guards.
- Multi-topology support: Dedicated Server with `HeraldChatServerPlugin`, Legacy P2P Host & Guest (`HeraldChatEngine`), Peer-Mesh fallback (EmbeddedBubble / stock Dedicated Server), and Solo local notes.
- Dedicated Server plugin (`SailwindHeraldChat.ServerPlugin.dll`, net10.0) implementing `ISailwindServerPlugin` API v3 + `IServerModEndpoint` + `ISailwindServerCrewObserver`: per-world `herald_chat.config.json`, `herald_chat.status.json`, atomic `chat_history.jsonl` persistence with `.bak` recovery, instant crew-change history scrub, exact `IsSingleCrewMode` auto-detection, authoritative `strict_items` verification against `ISailwindServerWorldView`, and `say` / `chat` / `herald` admin commands.
- Offline verification suites (`HeraldClientSmoke` + `HeraldServerSmoke`) and POSIX zip packaging (`Tools/pack.ps1`).
