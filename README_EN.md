# Escape From Duckov Co-op Mod (Fork)

I forked version `v1.5.4-pre` of the co-op mod by [Mr-sans-and-InitLoader-s-team/Escape-From-Duckov-Coop-Mod-Preview](https://github.com/Mr-sans-and-InitLoader-s-team/Escape-From-Duckov-Coop-Mod-Preview).

My friends and I play across regions. Sometimes we'd land a shot and wait over a second for the enemy's health to drop. I started digging into the delay and ended up adding squad pings and a teammate list along the way.

**[Download on GitHub](https://github.com/Ren-Pen/Escape-From-Duckov-Coop-Mod-Preview-Fork/releases/latest) · [Download on Gitee](https://gitee.com/xiaozhengyu/Escape-From-Duckov-Coop-Mod-Preview-Fork/releases)** · [简体中文](README.md)

## What changed from the original co-op mod?

- **Multiplayer.** Adjusted how the mod sends AI and loadout updates over Steam, tweaked reconnects and added lobby search by room, host or friend.
- **Pings.** Middle-click an item on the ground to show your friends its name and distance. You can also ping enemies, containers, vending machines and spots on the map.
- **Teammates.** The squad list shows health, distance and who's down. When someone starts reviving you, your timer pauses and you can see their progress.
- **Shared storage.** A teammate depositing items no longer forces a full refresh of the category you're browsing. Deposit All updates your backpack and sends overflow to the host's pickup locker.
- **Base.** Fixed shops getting stuck at zero on clients and quest lists losing your selection. Clients can also sleep to change the time and cancel a travel vote.

I also fixed a few issues that showed up with other mods enabled, including duplicate kill notices, missing enemy markers on clients and building upgrade timers that still ran on the host.

Each person can adjust the squad list, chat timestamps, ping sounds and key bindings under **Co-op settings → HUD**.

## Installation

1. Subscribe to [HarmonyLib](https://steamcommunity.com/sharedfiles/filedetails/?id=3589088839) and [LiteNetLib](https://steamcommunity.com/sharedfiles/filedetails/?id=3591339491) on Steam and enable both. If you have the original co-op mod, disable it and keep the two dependencies enabled.
2. On [GitHub](https://github.com/Ren-Pen/Escape-From-Duckov-Coop-Mod-Preview-Fork/releases/latest) or [Gitee](https://gitee.com/xiaozhengyu/Escape-From-Duckov-Coop-Mod-Preview-Fork/releases), download the ZIP whose name starts with `EscapeFromDuckovCoopMod-`. Close the game, right-click it in your Steam library and choose **Manage → Browse local files**.
3. If you have an older copy, follow the upgrade instructions below first. Extract the entire `DuckovCoopUnofficial` folder into `Duckov_Data\Mods`. Create `Mods` if needed. You should now have `Duckov_Data\Mods\DuckovCoopUnofficial\info.ini`.
4. Enable the mod and compare the co-op mod version in the top-right corner with your teammates. **Everyone needs the same build.** Shared mode also checks the mods and DLLs each person has enabled.

Local Windows installations check for updates at the main menu. When a new version is available, press `=` and select **Download update**. Once the download finishes, disconnect and select **Install and restart** at the main menu. Your `Config` folder stays in place.

Under **Co-op settings → Updates**, you can toggle automatic checks and downloads separately and switch from Gitee to GitHub. **Automatic downloads are off by default.**

**Upgrading manually from an older version?** Back up your saves, close the game and move the old `联机Mod1` folder outside `Mods`. After installing, copy the old `Config` folder into `DuckovCoopUnofficial`. Keep only one copy of the co-op mod in `Mods`.

For independent co-op, finish the tutorial and enter the bunker on your own save before hosting or joining a room. For shared co-op, start from the main menu.

## Ping controls

- **Middle-click** to mark a target. **Double middle-click** to signal danger.
- Tap the middle button over a teammate's ping to acknowledge it, or hold to decline. **Z** acknowledges the latest visible teammate ping.
- Middle-click your own ping again to cancel it. **Del** removes your latest visible ping.

<details>
<summary>Logging a delayed hit</summary>

Press F10 when you notice a delay to log the send queue and hit round-trip timings.

Open `%USERPROFILE%\AppData\LocalLow\TeamSoda\Duckov\CoopLogs` on Windows. The current session is in `latest.log` and the last one is in `previous.log`.

</details>

<details>
<summary>Building from source</summary>

Install the game and a .NET SDK that supports .NET Standard 2.1. Open PowerShell in the repository root and change the game path below to match your installation.

```powershell
$env:DUCKOV_GAME_DIRECTORY = 'C:\Steam\steamapps\common\Escape from Duckov'
dotnet build EscapeFromDuckovCoopMod.sln -c Release -m:1 "-p:DUCKOV_MODS_DIRECTORY=$PWD\build\Mods"
```

Copy `packaging/info.ini` and both license files into `build\Mods\DuckovCoopUnofficial`. Add the PNG files from `EscapeFromDuckovCoopMod/Assets` to the `Assets` folder there.

</details>

Thanks to **Neko17**, **Prototype-alpha** and the friends who helped test this mod. Built with [Harmony](https://github.com/pardeike/Harmony) and [LiteNetLib](https://github.com/RevenantX/LiteNetLib).

[License](LICENSE.txt) · [Additional terms](LICENSE_RESTRICTIONS.txt)
