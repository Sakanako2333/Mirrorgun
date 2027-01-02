# Mirrorgun

《严阵以待》（Ready or Not）Steam 版的 Mod 管理器，用于 Windows。

**[下载最新版](https://github.com/Sakanako2333/Mirrorgun/releases/latest)**：下载 `Mirrorgun-版本号-win-x64.zip`，解压到一个固定的文件夹（例如 `D:\Mirrorgun`），打开 `Mirrorgun.exe`。不用安装。`update.json` 和 `update.json.sig` 是给自动更新用的，不用下载。

- 压缩包拖进窗口就能导入，不用解压
- 勾选启用，取消勾选停用；停用时还原被替换的游戏原文件
- 提示哪些 Mod 改了同一个文件，可以调整顺序，也可以自动排序，一对一对选谁生效
- 一个 Mod 有几个版本或可选部分时，导入后也能随时切换，每个方案各记各的
- 游戏闪退或 Mod 没效果时，体检会分析日志，指出可能有问题的 Mod
- 认得补丁包，中文、日文语音自动对应
- 用标签整理和筛选 Mod
- 以前用 Vortex 的，第一次打开时可以把它下载过的压缩包一次导入过来
- 分组可以导出成一个文件，分享给朋友；单个 Mod 可以导出成 zip
- 支持需要 UE4SS 的脚本 Mod、需要 ronbank 的声音 Mod 和 ReShade 的画面预设，缺的工具和着色器点一下就能下载
- 有新版时会提醒，点一下就能更新，只换程序本身，不动 Mod 和设置
- 界面有中文和英文

Mod 放在程序旁边的 `Library` 文件夹里，请不要删除它。以前手动放进游戏的 pak 和脚本，刚开始用的时候可以点“导入”旁的箭头，用“接管手动放的 Mod”存进来，步骤见压缩包里的使用说明。

程序没有数字签名，Windows 可能弹出安全提示。它只为三件事联网：在 Nexus Mods 上查 Mod 有没有新版；从 GitHub 查找和下载程序自己的新版；你点按钮时下载 UE4SS、ronbank 或 ReShade（来自 reshade.me 和 GitHub）。不登录，不收集使用数据。

源码在这个仓库里，结构、编译和测试方法见 [SOURCE.md](SOURCE.md)（英文）。许可是 [GPL-3.0](LICENSE)：可以使用、修改和再发布，发布改过的版本时要公开源码，并沿用同样的许可。用到的第三方组件见 [THIRD-PARTY-LICENCES.txt](THIRD-PARTY-LICENCES.txt)。

从 Vortex 迁移的功能由 [@SDCOM-0415](https://github.com/SDCOM-0415) 贡献，独立 CLI 与同用户控制管道热重载功能由 [@CarbonAnime](https://github.com/CarbonAnime) 贡献，谢谢！

大部分代码和文字由生成式 AI 编写，功能由作者决定并测试。这是非官方工具，和 VOID Interactive、Nexus Mods 没有关系。

---

# Mirrorgun (English)

A mod manager for the Steam version of Ready or Not, for Windows. The interface is in English and Simplified Chinese.

**[Download the latest version](https://github.com/Sakanako2333/Mirrorgun/releases/latest)**: get `Mirrorgun-<version>-win-x64.zip`, extract it to a permanent folder such as `D:\Mirrorgun` and open `Mirrorgun.exe`. There is nothing to install. `update.json` and `update.json.sig` are for the automatic update; you do not need them.

- Drag archives into the window to import them
- Turn mods on and off; original game files that were replaced are put back
- See which mods change the same file, and change the order, or sort automatically and choose the winner of each pair
- Switch between the versions and optional parts of a mod at any time after the import; every profile remembers its own
- A health check reads the logs and points at mods that may cause trouble
- Recognises patches, and follows the voice language you use
- Sort and filter your mods with tags
- Coming from Vortex? Import the archives it has downloaded in one go when you start
- Export a group of mods as one file for a friend, or one mod as a zip
- Supports script mods that need UE4SS, sound mods that need ronbank, and presets for ReShade; missing tools and shaders come with one click
- Tells you about new versions and updates with one click. Only the program is replaced, not your mods or settings

Mods are kept in the `Library` folder next to the program. Do not delete it. Paks and scripts you put into the game by hand can be taken over at the beginning: open the arrow beside Import and select “Take over mods put in by hand”. The guide in the archive explains how.

The program is not digitally signed, so Windows may show a warning. It goes online for three things only: to look for newer versions of your mods on Nexus Mods, to look for and download new versions of itself on GitHub, and to download UE4SS, ronbank or ReShade (from reshade.me and GitHub) when you press the button. There is no login and no usage data is collected.

The source code is in this repository, see [SOURCE.md](SOURCE.md). It is licensed under the [GPL-3.0](LICENSE): you may use, change and share it, and changed versions you publish must come with their source under the same licence. For the components it uses, see [THIRD-PARTY-LICENCES.txt](THIRD-PARTY-LICENCES.txt).

Migration from Vortex was contributed by [@SDCOM-0415](https://github.com/SDCOM-0415), and the standalone CLI with same-user control pipe hot-reload was contributed by [@CarbonAnime](https://github.com/CarbonAnime). Thank you!

Most of the code and texts were written with generative AI, directed and tested by the author. This is an unofficial tool, not connected with VOID Interactive or Nexus Mods.
