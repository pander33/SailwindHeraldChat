# SailwindHeraldChat

Diegetic 3D **Herald Scroll Chat** (`ShipItemScroll`) for **Sailwind** and **SailwindCoop**.
Replace traditional floating HUD chat boxes with a real parchment surface rendered directly onto any owned scroll in your hand or on a ship desk, complete with wax-seal unread alerts, dynamic Latin/Cyrillic typography, server-enforced immersion policies, and full support across all SailwindCoop multiplayer topologies.

---

## Features

- **Diegetic 3D Scroll Interface:** Projects a paged parchment display directly onto vanilla `ShipItemScroll` geometry (self-calibrating across orientations and night lighting).
- **Unread Wax Seal Badges:** Pulses a red wax seal atop owned scrolls nearby when new dispatches arrive while you aren't reading.
- **Zero Hard Dependency on SailwindCoop:** Uses the zero-dependency `CoopModBridge` v2 SDK (official input capture, UI block queries, spatial/player lookups, and toast delivery with **zero** Harmony hooks on `SailwindCoop`), while gracefully falling back to v1 soft-reflection interop on older `SailwindCoop` installs.
- **Full Topology Coverage:**
  1. **Dedicated WorldServer + `HeraldChatServerPlugin`** — Authoritative history persistence (`chat_history.jsonl`), crew-privacy filtering, 25 km regional/archipelago scoping, server rate limits, item policy checks, and `say` / `chat` / `herald` console commands.
  2. **Legacy P2P (`Host` & `Guest`)** — The P2P host runs an in-memory authoritative `HeraldChatEngine` and filters regional messages cleanly.
  3. **Peer-Mesh Fallback (`EmbeddedBubble` or stock Dedicated Server without plugin)** — Compatible clients automatically relay deduplicated dispatches via `MsgPeerRelay` and filter regional dispatches locally.
  4. **Solo Mode (Optional)** — Optionally jot temporary session notes on a scroll when playing solo (`AllowSoloScrollNotes`).

---

## Controls

| Action | Trigger |
| --- | --- |
| Toggle Herald mode on held scroll | **Right-Click** (`AltActivate`) while holding a purchased `ShipItemScroll` |
| Open Herald + compose immediately | **Click with an `Ink Set`** (`ShipItemInkSet`) onto a purchased scroll (held or on desk) |
| Close open desk Herald scroll | **Right-Click** the desk scroll (or walk > 3.2 m away) |
| Start typing a dispatch | **Enter** while reading a Herald scroll |
| Switch channel (`All` / `Region` ↔ `Crew`) | **Tab** (while reading or composing) |
| Filter view (`All` ↔ `Crew` only) | **Shift+Tab** (while reading, when crew channel is enabled) |
| Submit dispatch | **Enter** |
| Cancel composition cleanly | **Esc** |
| Paste from clipboard | **Ctrl+V** |
| Turn pages | **Mouse Wheel** |

---

## Installation

### Client (`BepInEx`)
1. Copy `SailwindHeraldChat.dll` into `<Sailwind>\BepInEx\plugins\SailwindHeraldChat\SailwindHeraldChat.dll` (or extract the Thunderstore release archive).
2. Optional BepInEx config file (`BepInEx\config\com.pander33.sailwind.heraldchat.cfg`):
   - `EnableSoundAlerts` (`true`): Play parchment rustle audio cues on incoming dispatches and nearby writing.
   - `EnableToastHints` (`true`): Show brief toast notifications when dispatches arrive.
   - `AllowSoloScrollNotes` (`true`): Allow Herald local session notes when offline/solo.

### Dedicated Server Plugin (Optional, Recommended for Dedicated Hosting)
1. Copy `SailwindHeraldChat.ServerPlugin.dll` into your WorldServer's `server_plugins\` folder.
2. Configuration is automatically created at `<worldDir>\plugin_data\com.pander33.sailwind.heraldchat\herald_chat.config.json`:

```json
{
  "chatEnabled": true,
  "chatPolicy": "relaxed",
  "chatShowSenderRegion": true,
  "chatHistorySize": 60,
  "chatMaxLength": 240,
  "chatRateLimitPer10s": 5,
  "crewMode": "auto",
  "strictVerifyServerItems": true,
  "inkPrefabIndices": [],
  "totemPrefabIndices": []
}
```

- `chatPolicy`: `"relaxed"` (write anywhere, global reach) or `"strict_items"` (requires a nearby `Ink Set` to compose; without a `Totem` (`ShipItemTotem`), dispatches carry within the same archipelago or 25 km at open sea; carrying a `Totem` extends reach globally).
- `strictVerifyServerItems` (default `true`): When `chatPolicy` is `"strict_items"`, the ServerPlugin (API v3) authoritatively verifies claimed `InkItemId` / `TotemItemId` against `ISailwindServerWorldView` (existence, non-tombstone, distinct items, holder ownership / proximity, and healthy `Health > -1` for totems). Configure `inkPrefabIndices` and `totemPrefabIndices` to additionally lock verification to exact Sailwind prefab indices.
- `crewMode`: `"auto"` (uses `ISailwindServerWorldView.IsSingleCrewMode` and crew snapshots to enable Crew channel only on multi-crew servers, with real-time `ISailwindServerCrewObserver` history scrubbing on join/leave/kick), `"single_crew"`, or `"multi_crew"`.

#### Dedicated Server Console / Admin Commands
- `say <text>` — Broadcast an official **Harbormaster** announcement (`ChatChannel.System`) to all connected players.
- `chat status` / `herald status` — Display active policy, crew mode, history count, and latest message ID.
- `chat history [n]` / `herald history [n]` — Print the latest `n` dispatches (`1..50`).
- `chat clear` / `herald clear` — Clear history on disk and push refreshed state to connected players.
- `chat reload` / `herald reload` — Reload `herald_chat.config.json` live and refresh connected clients.

---

## Building & Running Tests

Requirements:
- `.NET SDK` (`net46` reference assemblies via NuGet + `.NET 10` runtime/SDK)
- Local `Sailwind` installation (auto-detected if placed in `<Sailwind>\SailwindHeraldChat`, otherwise override `-p:SailwindDir=<path>` and `-p:SailwindCoopServerDll=<path>`).

```powershell
# Run full client build, server plugin build, offline smoke suites, Cecil audit, and zip packaging checks:
powershell -ExecutionPolicy Bypass -File Tools\verify-all.ps1
```

## License

MIT — see [LICENSE](LICENSE).
