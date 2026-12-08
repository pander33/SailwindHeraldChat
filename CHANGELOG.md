# Changelog

All notable changes to **SailwindHeraldChat** will be documented in this file.

## [1.0.0] - 2026-12-08

### Added
- Standalone BepInEx client mod (`SailwindHeraldChat.dll`, net46) decoupled via `CoopModBridge` with zero compile-time reference to `SailwindCoop.dll`.
- Diegetic 3D parchment Herald scroll overlay attached onto vanilla `ShipItemScroll` instances (held or placed nearby), with pulsing unread wax seal indicator, mouse-wheel pagination, UTF-16/Cyrillic/Latin word wrapping, and optional ink-set / totem item policies.
- Co-op input isolation via soft Harmony interop with `SailwindCoop` (`MenuTypingText`, `SuppressGameplayInput`) and `GameInput` / `InventoryHotkeys` guards.
- Multi-topology support: Dedicated Server with `HeraldChatServerPlugin`, Legacy P2P Host & Guest (`HeraldChatEngine`), Peer-Mesh fallback (EmbeddedBubble / stock Dedicated Server), and Solo local notes.
- Dedicated Server plugin (`SailwindHeraldChat.ServerPlugin.dll`, net10.0) implementing `ISailwindServerPlugin` API v2 + `IServerModEndpoint`, per-world `herald_chat.config.json`, `herald_chat.status.json`, atomic `chat_history.jsonl` persistence with `.bak` recovery, automatic crew-change history scrub, and `say` / `chat` / `herald` admin commands.
- Offline verification suites (`HeraldClientSmoke` + `HeraldServerSmoke`) and POSIX zip packaging (`Tools/pack.ps1`).
