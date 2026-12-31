> [!IMPORTANT]
> **This is an unofficial, independently maintained fork.** Its version numbers, packages and release notes are maintained here.
>
> **Original author and repository** [Mr-sans-and-InitLoader-s-team/Escape-From-Duckov-Coop-Mod-Preview](https://github.com/Mr-sans-and-InitLoader-s-team/Escape-From-Duckov-Coop-Mod-Preview)

# EscapeFromDuckovCoopMod Unofficial-v1.0.0 (base on v1.5.4-pre)

[Download the player package](https://github.com/Ren-Pen/Escape-From-Duckov-Coop-Mod-Preview-Fork/releases/download/Unofficial-v1.0.0/EscapeFromDuckovCoopMod-Unofficial-v1.0.0-Player.zip) · [Release notes and source](https://github.com/Ren-Pen/Escape-From-Duckov-Coop-Mod-Preview-Fork/releases/tag/Unofficial-v1.0.0) · [简体中文](README.md)

## What changed from the original

This fork started from [v1.5.4-pre at 49da11d](https://github.com/Mr-sans-and-InitLoader-s-team/Escape-From-Duckov-Coop-Mod-Preview/commit/49da11d02506194a3d112efda2baadaa49091999). **Unofficial-v1.0.0** is the fork's first release. The multiplayer handshake still uses the upstream version number.

| Area | Changes in this fork |
| --- | --- |
| Squad pings | Middle-click in the world or on the map. World pings can identify enemies, dropped items and interactive objects. Teammates can respond, and pings can appear in chat. |
| Squad status and rescue | A squad list shows health, distance and downed status. Overhead player health bars are green. Your personal HUD keeps its original color. Downed players see rescue progress and their countdown pauses during a rescue. |
| Chat and HUD | Improved keyboard focus for chat and menus. Chat history stays above the input box. The HUD settings page includes squad display, pings, chat timestamps and background opacity. |
| Steam multiplayer | Added lobby search and friend filters. Improved refresh and reconnect behavior, adjusted compression for two-player AI snapshots and shared-base loadouts, and added F10 diagnostics for send queues and hit round trips. |
| Shared storage and base | Filtered storage updates changed entries. Deposit All refreshes the backpack and sends overflow to the host's pickup locker. Client fixes cover shop restocking, quest selection, sleep time and travel vote cancellation. |
| Other mods | Compatibility changes address duplicate kill notices, missing map markers, duplicate player icons and host-side upgrade timers. Loot pings can use the item level mod's rules when installed. Optional mods are distributed separately. |

## Installation

1. Enable [HarmonyLib](https://steamcommunity.com/sharedfiles/filedetails/?id=3589088839) and [LiteNetLib](https://steamcommunity.com/sharedfiles/filedetails/?id=3591339491) on every machine. Disable the original Workshop co-op mod if installed. Keep both dependencies enabled.
2. Download `EscapeFromDuckovCoopMod-Unofficial-v1.0.0-Player.zip` from **Assets** on the [release page](https://github.com/Ren-Pen/Escape-From-Duckov-Coop-Mod-Preview-Fork/releases/tag/Unofficial-v1.0.0). This is the only ZIP players need.
3. Close the game and back up your saves and configuration. Right-click the game in Steam, select **Manage → Browse local files**, and open `Duckov_Data\Mods`. Create the `Mods` folder if needed.
4. Move the old co-op mod outside `Mods`. Extract the entire `联机Mod1` folder from the player ZIP into `Mods`. Check for `Duckov_Data\Mods\联机Mod1\info.ini`. You can copy your old `Config` folder back when upgrading.
5. Enable one copy of the co-op mod and look for **Unofficial-v1.0.0** in the top-right corner. Use the same player package on every machine. Shared mode checks enabled mods and DLLs, so matching `1.5.4-pre` labels alone are insufficient.
6. For independent co-op, everyone should first load their own save with the tutorial completed and the bunker visited. Then host or join a room. Shared co-op is available from the main menu.

## Default ping controls

| Input | Action |
| --- | --- |
| Middle-click / double middle-click | Mark a target or location / signal danger |
| Tap / hold middle mouse over a teammate's ping | Acknowledge / decline |
| Z | Acknowledge the latest visible teammate ping |
| Del | Remove your latest visible ping |

Each player can customize the ping and reply keys, sounds and duration in the HUD section of the co-op settings.

## Building and troubleshooting

Install the game and a .NET SDK with .NET Standard 2.1 support. From the repository root, run these PowerShell commands with your game directory.

```powershell
$env:DUCKOV_GAME_DIRECTORY = 'C:\Steam\steamapps\common\Escape from Duckov'
dotnet build EscapeFromDuckovCoopMod.sln -c Release "-p:DUCKOV_MODS_DIRECTORY=$PWD\build\Mods"
```

The project references assemblies in `Duckov_Data\Managed` and `Shared`. The command copies the mod DLLs, translations and rescue sounds to `build\Mods\联机Mod1`. To assemble a player package, add `packaging/info.ini` and both license files to that folder, then copy `EscapeFromDuckovCoopMod/Assets/*.png` to its `Assets` subfolder.

When reporting an issue, include the game and fork versions, host or client role, and steps to reproduce it. Find the current and previous sessions in `latest.log` and `previous.log` under `%USERPROFILE%\AppData\LocalLow\TeamSoda\Duckov\CoopLogs`.

## Credits and license

Thanks to the original team, **Neko17** for core development, **Prototype-alpha** for features and optimization, and everyone who tested co-op. The project uses [Harmony](https://github.com/pardeike/Harmony) and [LiteNetLib](https://github.com/RevenantX/LiteNetLib).

This fork retains [LICENSE.txt](LICENSE.txt) and [LICENSE_RESTRICTIONS.txt](LICENSE_RESTRICTIONS.txt) from the original project. Please read both before using or distributing the software.
