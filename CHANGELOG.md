# Changelog

All notable changes to **SailwindHeraldChat** will be documented in this file.

## [0.1.4] - 2026-12-26

### Added
- Opt-in nearby page mirroring (`EnableNearbyPageMirroring`, default `false`) and viewing (`EnableNearbyPageViewing`, default `true`) over a dedicated authenticated optional Mod API schema, letting nearby sailors see an opted-in player's open visible Herald page, channel, and visible draft.
- Public observer chat rendering and shared presentation state for free/unheld Herald scrolls.
- Embedded fallback parchment texture (`HeraldFallback.png`) so Herald pages stay rendered instead of turning blank across reader exits.

### Fixed
- Kept released Herald scrolls physically closed through authoritative co-op item projections.
- Correlated interactive scroll readers with their own receipt when syncing open/closed presentation state.
- Kept Herald pages rendered or physically rolled across reader exits.

### Compatibility
- Same standalone Herald Scroll catalog (`world-content.herald-scroll.json`) and SailwindCoop 0.20.0 WorldServer schema 3 requirement as 0.1.3. Classic 0.14.x is not supported; use HeraldChat 0.1.2 for the old manual-based chat.

## [0.1.3] - 2026-12-24

### Added
- Standalone Herald Scroll item with its own save identity, replacing the former manual-based chat. Vanilla manuals stay unchanged.
- One-time automatic belt issuance per Solo save or authenticated player in a compatible WorldServer world, with full-belt handling and a matching opt-in World Content catalog.

### Changed
- Right-click rolls or unrolls the scroll instead of flipping to a blank page.
- Middle mouse button toggles the cursor; the mouse wheel cycles channels or scrolls message history when composing or pointing at history.
- Tab opens the native belt without changing the displayed chat page. Chat input yields to the inventory and other UI.
- Compact, actionable notices replace long catalog warnings.

### Fixed
- Corrected native LOD bounds for newly granted scrolls so they remain visible on the belt.
- Preserved held scroll roll state through authoritative item projections and retained the physical chat texture while the native belt is open, including when the game retains a stale title-menu flag.

### Compatibility
- Multiplayer requires a compatible SailwindCoop 0.20.0 WorldServer build with schema 3 starter belt support and the exact supplied catalog. Classic 0.14.x is not supported by this standalone item; use HeraldChat 0.1.2 for old manual-based chat.
- Back up worlds before enabling the content catalog. Existing pinned catalogs must not be overwritten. Saves containing the new item cannot be downgraded safely.
- Solo belt and pause transitions were tested on Sailwind 1.0.6; full Dedicated/Embedded live acceptance remains pending.

## [0.1.2] - 2026-12-22

### Changed
- Migrated `SailwindHeraldChat.ServerPlugin` from legacy `ISailwindServerPlugin` v3 to `SailwindCoop.Server.Contracts` (`ServerPluginBase`, `IServerModEndpointV4`, API 1) with an explicit `SailwindHeraldChat.ServerPlugin.plugin.json` permission manifest (`WorldRead`, `ModNetwork`, `CustomCommands`, `FileStorage`).
- Updated `Tools/pack.ps1` to bundle `SailwindHeraldChat.ServerPlugin.plugin.json` inside `SailwindHeraldChat-ServerPlugin-0.1.2.zip`.

### Fixed
- Removed the legacy `ver >= 2` gate in `ModBridge/CoopModBridge.cs` so official input capture (`SetInputCapture` / `GetExternalUiBlocks`), peer compatibility, and UI helpers bind directly on SailwindCoop Mod API ABI 1 without falling back to Harmony/reflection interop.

## [0.1.1] - 2026-12-18

### Fixed
- Kept the native Herald chat page active for non-leader co-op players (both held and desk scrolls) by re-asserting the bound page texture, visibility, open mesh, and arrows in `Update`/`LateUpdate` whenever external item sync updates overwrite the scroll surface, while preserving the latest vanilla page texture and safely restoring material overrides on close.
- Prevented a 1-frame vanilla arrow flash on open and ensured scroll arrow bounce animation works reliably during incoming item sync ticks.

### Changed
- Removed top-of-screen toast notifications for incoming dispatches and scroll pickup hints (keeping the 3D unread wax seal on nearby scrolls and optional parchment rustle sound alerts).

## [0.1.0] - 2026-12-15

### Added
- Standalone BepInEx client mod (`SailwindHeraldChat.dll`, net46) decoupled via `CoopModBridge` with zero compile-time reference to `SailwindCoop.dll`.
- Native diegetic 3D parchment chat rendered directly on vanilla `ShipItemScroll` pages (held in hand or placed on a desk), restoring the original page and material properties when closed, with aged PBR-matte parchment texture, compass rose watermark, ornate broadsheet frame, pulsing unread wax seal indicator, mouse-wheel / Page Up / Page Down pagination, custom sepia scrollbar, consecutive message grouping, deterministic maritime ink author colors, Harbormaster announcement banners, per-channel unread counts and drafts, and optional ink-set / totem item policies.
- Desktop cursor mode (`F5`) for clicking channel tabs, the composer input field, the wax-seal `Enter` button, and the `New dispatches` jump pill while keeping full keyboard controls (including `Tab` and `Shift+Tab` crew/world toggle).
- Multi-language typing support including Cyrillic and CJK input methods (IME) with installed system font fallback and `Ctrl+V` paste.
- Co-op input isolation via `CoopModBridge` v2 input capture (`SetInputCapture` / `GetExternalUiBlocks`, zero Harmony hooks on `SailwindCoop`) with automatic v1 soft-reflection fallback on older `SailwindCoop` versions, plus `GameInput` / `InventoryHotkeys` / `StartMenu` guards.
- Multi-topology support: Dedicated Server with `HeraldChatServerPlugin`, Legacy P2P Host & Guest (`HeraldChatEngine`), Peer-Mesh fallback (EmbeddedBubble / stock Dedicated Server), and Solo local notes.
- Dedicated Server plugin (`SailwindHeraldChat.ServerPlugin.dll`, net10.0) implementing `ISailwindServerPlugin` API v3 + `IServerModEndpoint` + `ISailwindServerCrewObserver`: per-world `herald_chat.config.json`, `herald_chat.status.json`, atomic `chat_history.jsonl` persistence with `.bak` recovery, instant crew-change history scrub, exact `IsSingleCrewMode` auto-detection, authoritative `strict_items` verification against `ISailwindServerWorldView`, and `say` / `chat` / `herald` admin commands.
- Offline verification suites (`HeraldClientSmoke` + `HeraldServerSmoke`) and POSIX zip packaging (`Tools/pack.ps1`).
