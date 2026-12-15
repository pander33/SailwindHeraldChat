# Sailwind Herald Chat

Read and send messages on a scroll in Sailwind. Hold it in your hand or set it on your desk. The words appear on the parchment itself, and a red wax seal on a nearby scroll signals unread messages.

**Already installed?** Hold a purchased scroll and **right-click** it. Press **Enter**, type a message, then press **Enter** again to send it.

## Install

1. Close Sailwind. You need **BepInEx 5** and, for multiplayer, **SailwindCoop**. You can try Herald on your own without SailwindCoop.
2. Get the client ZIP (`SailwindHeraldChat-<version>.zip`) from your host or check [Releases](https://github.com/pander33/SailwindHeraldChat/releases) for a build. Skip **Source code** and **ServerPlugin**.
3. In Steam, right-click **Sailwind** and choose **Manage > Browse local files**. Copy the ZIP's `BepInEx` folder into the game folder, next to `Sailwind.exe`. Merge it with the existing folder. If you're updating, replace the old DLL rather than keeping two copies.
4. Check that the file is here, then launch the game:

   `Sailwind/BepInEx/plugins/SailwindHeraldChat/SailwindHeraldChat.dll`

**Hosting from the game?** The host and everyone who wants to chat use the same client ZIP. No extra server files are needed.

**Running a dedicated server?** Players still need the client. The optional server plugin adds saved history, crew chat and server rules. See the server setup below.

## Send your first message

1. Buy a scroll, pick it up and **right-click** to open Herald. At a desk, hold a purchased **Ink Set** and click the scroll to start writing.
2. Choose who should see your message. Press **Tab** to change channels, or press **F5** on desktop and click a tab on the scroll.
3. Press **Enter** if you're not already typing. Check the destination above the writing area, type your message and press **Enter** to send.

| Channel | Who can read it? |
| --- | --- |
| **World** | Everyone using Herald in your session. Server announcements appear here too. |
| **Region** | Sailors in your archipelago or within 25 km of you. |
| **Crew** | Your crew, when the server enables the channel. Server admins can still review saved messages. |

Some servers require an **Ink Set** nearby to write. On those servers, a **World** message goes to **Region** unless you also have a working **Totem** nearby.

**Playing solo?** The scroll works as a temporary notebook. Your notes disappear when you leave the session.

## Controls

| To do this | Use |
| --- | --- |
| Show the cursor and click a tab | **F5** while reading on desktop. Press **F5** again, or **Esc** while reading, to look around. In VR, use the keyboard shortcuts instead. |
| Change channels | **Tab** while reading or writing. **Shift+Tab** while reading switches between Crew and World when Crew is available. |
| Read older or newer messages | **Page Up / Page Down** or the mouse wheel over the scroll. |
| Start writing / send | **Enter** |
| Add a line to your draft / paste | **Shift+Enter** / **Ctrl+V** |
| Stop writing without sending | **Esc**. Each tab keeps its own draft. |
| Close the scroll | With the cursor off, press **Esc** while reading or right-click the scroll. Walking more than 3.2 m away closes a desk scroll. |

## Writing in another language

The controls and labels are in English. For Cyrillic, switch to your usual keyboard layout. For Chinese, Japanese or Korean, use your system's input method (IME). If a list of characters is open, confirm your choice first, then press **Enter** to send.

If you see squares instead of letters, check that your system has fonts for that language and restart Sailwind. Herald uses installed fonts such as Microsoft YaHei, Yu Gothic, Malgun Gothic and Noto Sans CJK. You can also paste text with **Ctrl+V**.

## Troubleshooting

- **Right-click does nothing.** Check that the scroll has been purchased and that you're holding it. Look for `[HeraldChat] Initialized` in `BepInEx/LogOutput.log`. If it's missing, check the DLL path above.
- **Nobody sees my messages.** Check that you're in the same co-op session and channel, and that both players have Herald installed. Try **World** with the required items nearby.
- **Crew is unavailable.** Check your crew membership and ask the host whether the dedicated server plugin and crew chat are enabled.
- **The cursor moves instead of the camera.** Press **F5** (or your configured cursor key) to leave cursor mode.
- **The cursor key opens another menu or does nothing.** Check `PointerToggleKey` in the settings below. If you have an older or custom binding, set it to **F5** or another key that Sailwind and your other mods do not use.

<details>
<summary>Change the cursor key, sounds, hints or solo notes</summary>

After the first launch, close the game and open `BepInEx/config/com.pander33.sailwind.heraldchat.cfg`. Under `[Herald]`, change `PointerToggleKey = F5` to another key, or set it to `None` to disable the cursor shortcut. To turn off any of these options, change `true` to `false`:

- `EnableSoundAlerts`: incoming message sounds.
- `EnableToastHints`: brief control hints and new message notifications.
- `AllowSoloScrollNotes`: temporary notes when playing alone.

Save the file and restart the game. Herald ignores the old `UseParchmentOverlay` setting. Messages always appear on the scroll itself.

</details>

<details>
<summary>Dedicated server setup and admin commands</summary>

Stop WorldServer and extract `SailwindHeraldChat-ServerPlugin-<version>.zip` into the server folder. The file should be at `server_plugins/SailwindHeraldChat.ServerPlugin.dll`, not in BepInEx. Restart WorldServer and enter `chat status` in its console.

The server log shows the plugin's data folder after `[HeraldChat] Initialized dataDir=`. It contains `herald_chat.config.json`, `herald_chat.status.json` and, when history is saved, `chat_history.jsonl`. Chat history can include Crew messages. Restrict access to this folder and its backups.

Default settings:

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

- `chatPolicy`: use `relaxed` for scroll-only chat or `strict_items` to require ink for writing and a working totem for World range. Keep `strictVerifyServerItems` enabled to check item claims against the server's world data. Set the prefab lists to restrict accepted items to specific game IDs.
- `crewMode`: `auto` follows the world's crew setup. Use `single_crew` to disable the tab or `multi_crew` to enable it for crew members.
- `chatHistorySize`: keep up to 200 messages. Setting this to 0 clears stored history and stops saving new messages.
- `chatMaxLength` and `chatRateLimitPer10s`: by default, up to 240 characters per message and five messages per player every ten seconds.

| Console command | Result |
| --- | --- |
| `say <text>` | Broadcast a Harbormaster announcement. |
| `chat status` | Check the current policy, crew mode and history count. |
| `chat history [n]` | Show the last 1 to 50 messages (default: 10). |
| `chat reload` | Apply configuration changes without restarting. |
| `chat clear` | Delete stored chat history and refresh connected clients. |

You can use `herald` instead of `chat` in these commands.

</details>

<details>
<summary>Building from source</summary>

For Windows development, use the .NET 10 SDK, .NET Framework 4.6 reference assemblies (restored via NuGet), a local Sailwind installation with BepInEx, and a compatible `SailwindCoop.Server.dll`. From the repository root in PowerShell, run:

```powershell
.\Tools\verify-all.ps1
```

For a nonstandard layout, pass `-SailwindDir "C:\Games\Sailwind"` and `-SailwindCoopServerDll "C:\Server\SailwindCoop.Server.dll"` with your own paths. The script builds both ZIPs in `dist/`, runs offline client and server smoke checks and checks the Git diff. It does not install the mod or test the live game.

</details>

[MIT license](LICENSE)
