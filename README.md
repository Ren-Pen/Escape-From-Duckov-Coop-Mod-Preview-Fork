> [!IMPORTANT]
> **这是第三方维护的非官方修改版（Unofficial）。** 本分支的版本号、安装包和更新说明均由本分支独立发布。
>
> **原作者及原版仓库** [Mr-sans-and-InitLoader-s-team/Escape-From-Duckov-Coop-Mod-Preview](https://github.com/Mr-sans-and-InitLoader-s-team/Escape-From-Duckov-Coop-Mod-Preview)

# EscapeFromDuckovCoopMod Unofficial-v1.0.0 (base on v1.5.4-pre)

[下载玩家包](https://github.com/Ren-Pen/Escape-From-Duckov-Coop-Mod-Preview-Fork/releases/download/Unofficial-v1.0.0/EscapeFromDuckovCoopMod-Unofficial-v1.0.0-Player.zip) · [发布说明与源码](https://github.com/Ren-Pen/Escape-From-Duckov-Coop-Mod-Preview-Fork/releases/tag/Unofficial-v1.0.0) · [English](README_EN.md)

## 和原版有什么区别

本分支从原版 [v1.5.4-pre（49da11d）](https://github.com/Mr-sans-and-InitLoader-s-team/Escape-From-Duckov-Coop-Mod-Preview/commit/49da11d02506194a3d112efda2baadaa49091999) 分出。**Unofficial-v1.0.0** 是本分支的首个发布版本，联机协议仍使用原版版本号。

| 功能 | 本分支的改动 |
| --- | --- |
| 小队标记 | 在场景和地图上按中键标记。场景标记可以识别敌人、掉落物和可交互对象，显示名称和距离。队友可以回应，标记也可以同步显示在聊天里。 |
| 队友状态与救援 | 新增队友列表，显示血量、距离和倒地状态。玩家头顶血条改为绿色，个人面板保留原色。被救者能看到救援进度，施救期间暂停倒地倒计时。 |
| 聊天与 HUD | 调整回车输入和菜单焦点，聊天记录固定在输入框上方。联机设置新增 HUD 页，可调整队友列表、标记、时间戳和聊天背景透明度。 |
| Steam 联机 | 房间列表增加搜索和好友筛选，改进刷新与重连。调整双人局 AI 快照和共享基地装备数据的压缩策略，按 F10 可记录发送队列和命中往返耗时。 |
| 共享仓库与基地 | 分类筛选时按变化更新仓库。修复「全部存入」后背包显示滞后，满仓时将剩余物品转入主机自提柜。改进客机商店补货、任务查看、睡觉调时和取消传送投票。 |
| 其他模组兼容 | 针对击杀提示重复、地图漏标或重复显示玩家、主机建筑升级等待等问题做了兼容处理。装有物品等级模组时，掉落物标记可沿用其等级规则。第三方模组需另行安装。 |

## 安装与联机

1. 主机和客机均需启用 [HarmonyLib](https://steamcommunity.com/sharedfiles/filedetails/?id=3589088839) 和 [LiteNetLib](https://steamcommunity.com/sharedfiles/filedetails/?id=3591339491)。如果已订阅创意工坊的原版联机模组，请停用原版本体，保留这两项前置。
2. 从 [本次发布](https://github.com/Ren-Pen/Escape-From-Duckov-Coop-Mod-Preview-Fork/releases/tag/Unofficial-v1.0.0) 的 **Assets** 下载 `EscapeFromDuckovCoopMod-Unofficial-v1.0.0-Player.zip`。普通玩家只需下载这一个压缩包。
3. 退出游戏，备份存档和旧版配置。在 Steam 库中右键《逃离鸭科夫》，选择「管理 → 浏览本地文件」，打开 `Duckov_Data\Mods`。若没有 `Mods` 文件夹，请新建一个。
4. 将旧版联机模组移到 `Mods` 目录以外。把压缩包里的整个 `联机Mod1` 文件夹解压到 `Mods` 下，确认路径为 `Duckov_Data\Mods\联机Mod1\info.ini`。升级时可将旧版的 `Config` 文件夹复制回来。
5. 启动游戏，在模组管理中只启用一份联机模组，确认右上角显示 **Unofficial-v1.0.0**。全员使用同一份玩家包。共享模式还会核对已启用的模组和 DLL，单看 `1.5.4-pre` 无法判断两端是否一致。
6. 独立合作模式下，所有人先载入各自已完成教程并进入过地堡的存档，再创建或加入房间。共享合作模式可从主菜单进入。

## 标记常用操作

| 默认操作 | 效果 |
| --- | --- |
| 单击 / 双击中键 | 标记目标或位置 / 标记危险 |
| 对准队友的标记，点按 / 长按中键 | 回复收到 / 拒绝 |
| Z | 回复最近一条可见的队友标记 |
| Del | 撤销自己最近一条可见标记 |

主机和客机都可以在「联机设置 → HUD」中调整自己的标记键、快捷回复键、提示音和显示时长。

## 编译与排查

安装游戏和支持 .NET Standard 2.1 的 .NET SDK 后，在仓库根目录打开 PowerShell，将下方路径换成游戏根目录。

```powershell
$env:DUCKOV_GAME_DIRECTORY = 'C:\Steam\steamapps\common\Escape from Duckov'
dotnet build EscapeFromDuckovCoopMod.sln -c Release "-p:DUCKOV_MODS_DIRECTORY=$PWD\build\Mods"
```

项目从 `Duckov_Data\Managed` 和仓库的 `Shared` 目录引用程序集。上面的命令将联机模组 DLL、语言文件和救援音效复制到 `build\Mods\联机Mod1`。手动组装玩家包时，将 `packaging/info.ini` 和两份许可证放到该目录，将 `EscapeFromDuckovCoopMod/Assets/*.png` 放到该目录下的 `Assets` 文件夹。

排查问题时请注明游戏与分支版本、主客机身份和复现步骤。日志位于 `%USERPROFILE%\AppData\LocalLow\TeamSoda\Duckov\CoopLogs`。本次运行记录在 `latest.log`，上次运行记录在 `previous.log`。

## 致谢与许可

感谢原作者团队、核心开发者 **Neko17**、负责功能开发与优化的 **Prototype-alpha** 和所有参与联机测试的玩家。项目使用 [Harmony](https://github.com/pardeike/Harmony) 与 [LiteNetLib](https://github.com/RevenantX/LiteNetLib)。

本分支保留原项目的 [LICENSE.txt](LICENSE.txt) 和 [LICENSE_RESTRICTIONS.txt](LICENSE_RESTRICTIONS.txt)。使用或分发前请阅读这两份文件。
