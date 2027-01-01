# 逃离鸭科夫联机 Mod 修改版

这版改自 [Mr-sans-and-InitLoader-s-team/Escape-From-Duckov-Coop-Mod-Preview](https://github.com/Mr-sans-and-InitLoader-s-team/Escape-From-Duckov-Coop-Mod-Preview) 的联机 Mod `v1.5.4-pre`。

我和朋友跨地区联机时，有时明明打中了，过了一秒多敌人才掉血。起初我只想查查延迟出在哪儿，后来边玩边改，顺手加了中键标记和队友列表。

**[GitHub 下载](https://github.com/Ren-Pen/Escape-From-Duckov-Coop-Mod-Preview-Fork/releases/latest) · [Gitee 下载（国内）](https://gitee.com/xiaozhengyu/Escape-From-Duckov-Coop-Mod-Preview-Fork/releases)** · [English](README_EN.md)

## 和原版联机 Mod 的区别

- **联机**　调整了 Steam 联机时 AI 和装备数据的发送方式。房间列表可以搜房间名、房主和好友，断线重连也做了些调整。
- **标记**　看到队友要的东西，鼠标中键点一下，他就能看到物品名和距离。敌人、箱子、售货机也能标，打开地图可以直接标位置。
- **队友**　左边能看到队友的血量、距离和倒地状态。倒地后有人来扶你，倒计时会暂停，你也能看到还要多久才能起来。
- **仓库**　看某一类物品时，队友往仓库放东西，列表不用再整页刷新。客机点「全部存入」后背包会跟着更新，仓库放不下的东西会送到主机的自提柜。
- **基地**　修了客机商店倒计时归零却不补货、看任务时选中项被刷新掉等问题。客机也能睡觉调时间、取消传送投票了。

另外修了几个和其他 Mod 一起用时才会碰到的问题，比如击杀提示多跳一次、客机地图不显示小怪、主机建筑升级还得等。

队友列表、聊天时间戳、标记音效和快捷键都在「联机设置 → HUD」里，各自按习惯调就行。

## 安装

1. 在创意工坊订阅并启用 [HarmonyLib](https://steamcommunity.com/sharedfiles/filedetails/?id=3589088839) 和 [LiteNetLib](https://steamcommunity.com/sharedfiles/filedetails/?id=3591339491)。如果装过原版联机 Mod，请停用它，保留这两个前置。
2. 从 [GitHub](https://github.com/Ren-Pen/Escape-From-Duckov-Coop-Mod-Preview-Fork/releases/latest) 或 [Gitee](https://gitee.com/xiaozhengyu/Escape-From-Duckov-Coop-Mod-Preview-Fork/releases) 下载文件名以 `EscapeFromDuckovCoopMod-` 开头的 ZIP。退出游戏，在 Steam 库里右键《逃离鸭科夫》，点「管理 → 浏览本地文件」。
3. 把压缩包里的 `DuckovCoopUnofficial` 文件夹整个放进 `Duckov_Data\Mods`。没有 `Mods` 就新建一个。装好后应能找到 `Duckov_Data\Mods\DuckovCoopUnofficial\info.ini`。如果装过旧版，先按下方说明处理旧目录。
4. 进游戏启用修改版，和队友核对右上角的联机 Mod 版本号。**主机和客机都装同一版**，共享模式还会检查双方启用的模组和 DLL。

Windows 本地安装版默认在主菜单检查更新。发现新版后，按 `=`，点「下载更新」。下载完成后，断开联机，回到主菜单点「安装并重启」。更新会保留原来的 `Config`。

在「联机设置 → 更新」里可以分别开关自动检查和自动下载。**自动下载默认关闭**。下载源默认为 Gitee，也可以切换到 GitHub。

**从旧版手动升级**时，先备份存档，退出游戏，将旧的 `联机Mod1` 移到 `Mods` 外面。装好新版后把原来的 `Config` 复制到 `DuckovCoopUnofficial` 下。`Mods` 里只留一份联机 Mod。

玩独立合作，大家先各自完成教程、读档进地堡，再建房或加入。共享合作可以直接从主菜单进。

## 标记怎么用

- **中键**标记，**双击中键**提示危险。
- 对准队友的标记，**点一下中键**表示收到，**长按**表示拒绝。按 **Z** 可以直接回应最近一条可见的队友标记。
- 对准自己的标记再点一次就能取消，按 **Del** 可以直接撤销自己最近一条可见标记。

<details>
<summary>联机卡顿时怎么看日志？</summary>

遇到命中延迟时按一次 F10，可以把发送队列和命中往返耗时记到日志里。

Windows 下打开 `%USERPROFILE%\AppData\LocalLow\TeamSoda\Duckov\CoopLogs`。`latest.log` 是这次的记录，`previous.log` 是上一次的。

</details>

<details>
<summary>自己编译</summary>

装好游戏和支持 .NET Standard 2.1 的 .NET SDK，在仓库根目录打开 PowerShell，把第一行换成自己的游戏路径。

```powershell
$env:DUCKOV_GAME_DIRECTORY = 'C:\Steam\steamapps\common\Escape from Duckov'
dotnet build EscapeFromDuckovCoopMod.sln -c Release -m:1 "-p:DUCKOV_MODS_DIRECTORY=$PWD\build\Mods"
```

编译结果在 `build\Mods\DuckovCoopUnofficial`。把 `packaging/info.ini` 和两份许可证放进去，再把 `EscapeFromDuckovCoopMod/Assets/*.png` 复制到里面的 `Assets` 目录。

</details>

感谢联机 Mod 的原作者团队、**Neko17**、**Prototype-alpha** 和一起联机测试的朋友。项目使用了 [Harmony](https://github.com/pardeike/Harmony) 和 [LiteNetLib](https://github.com/RevenantX/LiteNetLib)。

[许可证](LICENSE.txt) · [原项目附加条款](LICENSE_RESTRICTIONS.txt)
