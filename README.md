<p align="center">
  <img src="https://raw.githubusercontent.com/pander33/SailwindHeraldChat/main/icon.png" alt="Sailwind Herald Chat" width="112" />
</p>

<h1 align="center">📜 Sailwind Herald Chat</h1>

<p align="center">
  <strong>Immersion-first parchment chat for Sailwind — read and send messages right on an in-game scroll.</strong>
</p>

<p align="center">
  <a href="https://github.com/pander33/SailwindHeraldChat/releases/latest"><img src="https://img.shields.io/github/v/release/pander33/SailwindHeraldChat?label=version&color=blue" alt="Version" /></a>
  <a href="https://store.steampowered.com/app/1764530/"><img src="https://img.shields.io/badge/game-Sailwind-1b2838?logo=steam&logoColor=white" alt="Sailwind" /></a>
  <a href="https://github.com/BepInEx/BepInEx/releases"><img src="https://img.shields.io/badge/BepInEx-5.x-orange" alt="BepInEx 5.x" /></a>
  <a href="https://github.com/pander33/SailwindCoop"><img src="https://img.shields.io/badge/SailwindCoop-optional-2ea44f" alt="SailwindCoop Optional" /></a>
  <a href="https://github.com/pander33/SailwindHeraldChat/blob/main/LICENSE"><img src="https://img.shields.io/badge/license-MIT-green" alt="MIT License" /></a>
</p>

---

**Sailwind Herald Chat** replaces immersion-breaking chat windows with something that belongs on a wooden deck: a separate **Herald Scroll** item. Hold a Herald Scroll in your hand or leave it on your cabin desk — messages appear directly on the parchment itself, and a **red wax seal** appears on a nearby scroll whenever you have unread messages.

Use it to stay in touch across the seas with **SailwindCoop**, or try it **solo** as a quick in-game voyage notebook.

---

> **Compatibility notice (0.1.4):** Solo works without Co-op. Multiplayer Herald chat requires the new SailwindCoop 0.20.0 WorldServer generation with World Content schema 3 and starter belt grants. The public 0.14.x Classic releases do not support this item. Stay on HeraldChat 0.1.2 for the old manual-based chat until your server is upgraded.

## Standalone Herald Scroll setup

The Herald Scroll is a new physical item with its own save identity (24640), not another page on a Sailing Manual. It uses the game's own scroll mesh and pickup/drop behavior; no game assets are redistributed.

- **Solo:** a Herald Scroll is issued into the first free belt slot once per save. Make room if your belt is full. The item and issuance marker are stored together in the native save; solo notes remain session-local.
- **Dedicated and Embedded:** the owner must use a compatible SailwindCoop build supporting World Content schema 3 starter belt grants. Install the supplied [world-content.herald-scroll.json](world-content.herald-scroll.json) as **`world-content.v1.json`** in the stopped world's directory. Every client must set `EnableScrollWorldContent=true` in the Herald section of the BepInEx config before starting the game. The WorldServer assigns one scroll to each authenticated player, directly into a free belt slot before bootstrap, without payment or a client spawn request. If your belt is full, free a slot and reconnect; nothing is displaced. Dropping, giving away or losing your first scroll does not grant another.
- **Multiplayer worlds without a matching catalog:** leave the setting off to join and play normally. Herald chat is unavailable until the world supports the standalone item. Vanilla manuals never become chat surfaces. The chat wire schema is unchanged.
- The content declaration is process-wide. Ordinary Embedded New/From Solo without a provisioned catalog is unsupported when content mode is enabled. Start an existing/provisioned world with the exact catalog and pin, or turn the setting off and restart. Missing catalog admission is deliberately refused; no silent world mutation or automatic import takes place.
- **Existing worlds:** back up first. A world without a World Content pin may add this catalog if the saved prefab slot is unused. Never overwrite or merge an existing pinned catalog without an explicitly supported migration; the WorldServer validates its exact bytes. Keep the catalog with the world and backups. Removing the mod/catalog from a save containing this item is not supported. The importer refuses a marked Solo starter item rather than silently dropping it, until a catalog-aware import is implemented. Older server executables cannot replay the new starter-belt WAL operation; back up the world before activating it, and do not downgrade a world that has issued starter items.
- The server's existing Herald chat plugin remains optional for Dedicated history/policies; it does not mint the scroll. Embedded issuance uses the same WorldServer, while chat retains the existing Embedded peer-routed fallback through Mod API. No new Classic P2P gameplay path is added.

The native belt and pause transitions have been verified in Solo on Sailwind 1.0.6. Full Dedicated and Embedded live acceptance, including rejoin and restart, is still pending.

## ✨ Features

- 📜 **No Floating Chat Boxes** — Messages render directly on the scroll's own page. Right-click to physically roll up the parchment, then right-click again to reopen it. Tab still opens or closes the native belt without hiding the chat page. Vanilla manuals are untouched in every mode.
- 🔴 **Unread Wax Seal & Alerts** — A pulsing red wax seal marks unread messages on nearby scrolls, paired with optional parchment rustle sounds.
- 🌍 **World, Region & Crew Channels** — Broadcast across the whole sea, hail nearby sailors in your archipelago, or message your crew privately.
- 🪶 **Hand or Desk Writing** — Right-click a scroll in your hand, or hold a purchased **Ink Set** and click a scroll resting on your desk.
- 🌐 **Write in Your Language** — Full support for English, Cyrillic, Chinese, Japanese, and Korean (including system IME and copy-paste).
- 📓 **Works Solo Too** — Sailing alone? Your Herald Scroll works as a temporary scratchpad for the current session.
- 🤝 **Friend-Friendly Multiplayer** — Works with WorldServer on Dedicated and Embedded worlds using the matching content catalog. Ordinary multiplayer worlds still permit connections, but chat requires matching server support for the standalone item.

---

## ⚡ Quick Start

Already installed? Jump straight in:

1. Take the new **Herald Scroll** from your belt and hold it.
2. The chat opens when you pick it up; **right-click** to toggle it.
3. Press <kbd>Enter</kbd>, type your message, and press <kbd>Enter</kbd> again to send.

---

## 📦 Installation

> **Requirements:** [BepInEx 5](https://github.com/BepInEx/BepInEx/releases) (required) and [SailwindCoop](https://github.com/pander33/SailwindCoop) (optional — needed only for multiplayer).

1. **Close Sailwind.**
2. Install through a Thunderstore mod manager from the [Thunderstore page](https://thunderstore.io/c/sailwind/p/pander33/SailwindHeraldChat/), **or** download the client ZIP (`SailwindHeraldChat-<version>.zip`) from [Releases](https://github.com/pander33/SailwindHeraldChat/releases) (or get it from your host).
   - *Skip **Source code** and **ServerPlugin** — those are not for players.*
3. For a manual install, in Steam right-click **Sailwind** → **Manage** → **Browse local files**.
4. Open the ZIP and copy its `BepInEx` folder into your Sailwind folder (next to `Sailwind.exe`), merging folders when asked.
   - *Updating? Replace the old DLL rather than keeping two copies.*
5. Make sure this file exists, then launch the game:
   ```text
   Sailwind/BepInEx/plugins/SailwindHeraldChat/SailwindHeraldChat.dll
   ```

- ⛵ **Hosting a co-op game from Sailwind?** The owner and every client install the same client ZIP. The owner must also provision the exact world catalog as described above; no separate Herald server plugin is required for Embedded.
- 🖥️ **Playing on a dedicated server?** Players install the client ZIP and enable content mode before starting. The server must have the matching world catalog; admins can optionally add the Herald server plugin for saved history, crew chat, and item rules.

---

## ✉️ How to Chat

1. **Open a scroll:** Pick up the Herald Scroll issued to your belt. **Right-click** to toggle chat. If the scroll is on a desk, hold a purchased **Ink Set** and click the scroll to start writing right away.
2. **Pick a channel:** Roll the mouse wheel to cycle channels, or press the middle mouse button to show your cursor and click a tab.
3. **Write and send:** Press <kbd>Enter</kbd> if you aren't already typing, check the destination shown above the writing area, type your message, and press <kbd>Enter</kbd> to send.

### 📡 Chat Channels

| Channel | Who Can Read It |
| --- | --- |
| 🌍 **World** | Everyone using Herald in your session. Server announcements appear here too. |
| 🧭 **Region** | Sailors in your archipelago or within **25 km** of you. |
| ⚓ **Crew** | Your crew only, when enabled by the server. *(Server admins can still review saved messages.)* |

> 💡 **Roleplay / Strict Item Servers:** Some dedicated servers require an **Ink Set** nearby to write. On those servers, a **World** message is sent to **Region** instead unless you also have a working **Totem** nearby.

> 📓 **Playing Solo?** Your scroll acts as a temporary notebook. Notes are cleared when you leave the session.

---

## 🎮 Controls

| Action | Key / Input |
| --- | --- |
| Open or close the native belt | <kbd>Tab</kbd> (the visible chat page stays open; new messages redraw when the belt closes) |
| 📖 Open / close a held scroll | **Right-click** the scroll |
| 🪶 Write on a desk scroll | Hold a purchased **Ink Set** and **click** the scroll |
| 🖱️ Show cursor & click tabs *(desktop)* | Middle mouse button while reading (press it again or <kbd>Esc</kbd> to return to looking around) |
| 🔀 Switch channels | Mouse wheel while reading without the cursor, or click a tab with the cursor |
| 📜 Scroll older / newer messages | <kbd>Page Up</kbd> / <kbd>Page Down</kbd>, or mouse wheel over history with cursor / while composing |
| ✏️ Start typing / send message | <kbd>Enter</kbd> |
| ↩️ New line / paste text | <kbd>Shift</kbd>+<kbd>Enter</kbd> / <kbd>Ctrl</kbd>+<kbd>V</kbd> |
| ❌ Stop typing without sending | <kbd>Esc</kbd> *(each channel keeps its own draft)* |
| 🚪 Close the scroll | **Right-click** to roll the scroll (including cursor mode), or press <kbd>Esc</kbd> to close reading *(walking more than 3.2 m away automatically closes a desk scroll)* |

---

## 🌐 Writing in Other Languages

Scroll buttons and labels are in English, while messages support multiple scripts:

- **Cyrillic:** Switch to your normal keyboard layout and type as usual.
- **Chinese, Japanese & Korean (CJK):** Use your system's input method (IME). When a candidate list is open, confirm your character selection first, then press <kbd>Enter</kbd> to send.
- **Missing characters (squares)?** Make sure your system has fonts installed for that language (Herald uses installed fonts such as *Microsoft YaHei*, *Yu Gothic*, *Malgun Gothic*, and *Noto Sans CJK*) and restart Sailwind. You can also paste text anytime with <kbd>Ctrl</kbd>+<kbd>V</kbd>.

---

## 🛠️ Troubleshooting

- **Right-click on a scroll does nothing**
  Make sure you are holding the **Herald Scroll** issued to your belt. Check `BepInEx/LogOutput.log` for `[HeraldChat] Initialized` — if it's missing, double-check the DLL path in [Installation](#-installation).
- **Nobody sees my messages**
  Verify that you're in the same co-op session and channel, and that both players have Herald installed. If playing on a strict-item server, make sure you have the required items (**Ink Set** / **Totem**) nearby.
- **The Crew tab is unavailable**
  Make sure you belong to a crew and check with the host whether the dedicated server plugin and crew chat are enabled.
- **My mouse moves a cursor instead of turning the camera**
  Press the middle mouse button again to exit cursor mode.

---

## ⚙️ Advanced & Server Setup

<details>
<summary><strong>🔧 Client Settings (sounds, solo notes)</strong></summary>

After launching Sailwind once with the mod installed, close the game and open:

```text
BepInEx/config/com.pander33.sailwind.heraldchat.cfg
```

Under `[Herald]`, you can toggle these options between `true` and `false`:

- `EnableSoundAlerts` — play parchment rustle sounds for incoming messages.
- `AllowSoloScrollNotes` — allow using the Herald Scroll as temporary notes in solo play.
- `EnableScrollWorldContent` — opt in to the matching WorldServer starter-item catalog before starting the game; off permits joining unsupported worlds without Herald chat.
- `EnableNearbyPageMirroring` — opt in (`false` by default) to let nearby sailors see your open visible Herald page, including its selected channel and visible draft.
- `EnableNearbyPageViewing` — view the visible Herald pages of nearby sailors who opted in to sharing (`true` by default; does not publish your own page).

Save the file and restart Sailwind. *(Legacy `UseParchmentOverlay` and `EnableToastHints` settings are ignored — messages always appear directly on the scroll without top-of-screen toast notifications.)*

</details>

<details>
<summary><strong>🖥️ Dedicated Server Setup & Admin Commands</strong></summary>

1. Stop `WorldServer` and extract `SailwindHeraldChat-ServerPlugin-<version>.zip` into the server folder so the DLL sits at:
   ```text
   server_plugins/SailwindHeraldChat.ServerPlugin.dll
   ```
   *(Do not place this file inside `BepInEx`.)*
2. Start `WorldServer` and run `chat status` in the server console.

The server log prints the plugin's data folder after `[HeraldChat] Initialized dataDir=`. That folder stores `herald_chat.config.json`, `herald_chat.status.json`, and (when history is enabled) `chat_history.jsonl`. Since history can contain **Crew** messages, restrict access to this folder and its backups.

**Default `herald_chat.config.json`:**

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

- `chatPolicy`: `relaxed` for scroll-only chat, or `strict_items` to require an ink set to write and a working totem for World range. Keep `strictVerifyServerItems` enabled to verify item claims against server world data; set the prefab index arrays to restrict accepted items to specific game IDs.
- `crewMode`: `auto` follows the world's crew configuration; `single_crew` disables the Crew tab; `multi_crew` enables it for crew members.
- `chatHistorySize`: stores up to `200` messages. Setting it to `0` clears stored history and stops saving new messages.
- `chatMaxLength` & `chatRateLimitPer10s`: defaults to `240` characters per message and `5` messages per player every `10` seconds.

**Console commands** *(you can also use `herald` in place of `chat`)*:

| Console Command | Result |
| --- | --- |
| `say <text>` | Broadcast a Harbormaster announcement to World chat. |
| `chat status` | Show current policy, crew mode, and stored history count. |
| `chat history [n]` | Print the last 1–50 messages (default: 10). |
| `chat reload` | Reload configuration changes without restarting. |
| `chat clear` | Delete stored chat history and refresh connected clients. |

</details>

<details>
<summary><strong>🛠️ Building from Source</strong></summary>

On Windows, you need the **.NET 10 SDK**, **.NET Framework 4.6** reference assemblies (restored via NuGet), a local Sailwind installation with BepInEx, and a compatible `SailwindCoop.Server.dll`. From the repository root in PowerShell, run:

```powershell
.\Tools\verify-all.ps1
```

For custom paths, pass `-SailwindDir "C:\Games\Sailwind"` and `-SailwindCoopServerDll "C:\Server\SailwindCoop.Server.dll"`. The script builds the Thunderstore package, the manual client ZIP and the server plugin ZIP into `dist/`, runs offline client and server smoke checks, and checks the Git diff. It does not install the mod or launch the game.

</details>

---

<p align="center">
  Released under the <a href="https://github.com/pander33/SailwindHeraldChat/blob/main/LICENSE">MIT License</a>.
</p>
