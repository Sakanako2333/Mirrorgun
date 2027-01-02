# Mirrorgun 工程工作流与维护约定

本文档面向所有参与 `Mirrorgun`（Ready or Not Steam 版 Mod 管理器，C# / .NET 10 / Avalonia 12 / Windows x64）维护、开发与代码审查的工程师及 AI 代理。仓库架构、构建与联网边界说明见 [SOURCE.md](SOURCE.md)。

---

## 1. 核心安全红线与 5 条不变量

以下 5 条不变量任何改动都不得破坏，也不得以“让测试变绿”或“简化逻辑”为由弱化：

1. **绝不删除唯一完好副本**
   - 替换游戏原文件前必须先完成可靠备份（跨盘搬移须回读比对后再删源）。
   - Mod 库移动（`RonMods.Library/ModStore.Move.cs`）在 `FinishMove` / `GoBack` 删除任何旧文件或未完成副本前，必须逐文件确认另一侧仍完好且待删文件未变动（`HasGoodCopy` + `DeleteIfSame`）。
   - 迁移后的完整还原（`RonMods.Manager/ModManager.Reset.cs`）在删除游戏内多余文件前必须双次核验库内副本完好（`RequireMigrated`），且仅删除用户预览过且未变更的文件（`ExtraStamp` + `DeleteUnchanged`）。
2. **部署事务原子可恢复，永不盲删外部或非托管文件**
   - 游戏目录写操作统一走 `DeploymentEngine` 事务：先写 `journal.json` 与关键步骤 `durable` 进度标记，以 `manifest.json` 的 `LastTxId` 为唯一提交点；提交前 `RequireParkedUnchanged` 防止删除外部并发改写的文件。
   - `manifest` 损坏按“零拥有”保守处理；`manifest` 不可读（`Commit.Unknown`）严禁擅自回滚。
   - 严禁越过符号链接或重解析点（ReparsePoint）写入、清理或删除文件。
3. **路径、链接与归档边界零逃逸**
   - 所有外部路径必须通过 `SafePath.TryNormalize`、根目录前缀校验与 Windows 路径长度上限校验。
   - 压缩包解析前须经 `ZipPrecheck` / `HasSaneDirectory` 预检，遵守条目上限（`Plan.MaxEntries`）、按声明大小截断读流防解压炸弹、拒绝全部符号链接与硬链接条目；`.ronpack` 仅接受未压缩普通文件并校验全量 SHA-256。
4. **原生代码与可执行载荷最小信任面**
   - 永不部署玩家存档、非授权可执行程序/脚本（`RunnableFiles`、`GameDllPaths.IsProgram`）、游戏自身/编辑器 DLL，以及 UE4SS 内置保留目录（含短名与带点伪装）。
   - 官方工具与着色器包下载严格校验完整性：已知版本工具核对 `RonMods.Contracts` 中记录的 SHA-256，最新官方 UE4SS / ronbank 核对 GitHub Release API 公布的 SHA-256 digest（并在已知版本号下与 `Contracts` 二次比对），ReShade 公共着色器与着色器包解压后逐文件校验 `Contracts` 清单中的大小与 SHA-256；库内 `ronbank` / `ReShade` 在部署前复核内容完整性。
   - 原生代码（`GameDll`、加载器、UE4SS 原生模块）的信任门槛变更属于高危项，不得静默放宽。
5. **自更新加密验签与旧进程主导回滚**
   - `update.json` 与压缩包内副本均须通过内置 ECDSA P-256 公钥验签（`RonMods.Updates/ReleaseInfo.cs`）；解压 `Mirrorgun.exe` 时先核对条目长度、写完后校验文件大小与 SHA-256，换包前复制到 `Mirrorgun.new.exe` 后改名前再校验一次大小与 SHA-256（`UpdateFolder.cs`、`UpdateStart.cs`）。
   - 换包与 30 秒窗口健康握手始终由旧进程执行（`ProgramSwap.Install`），失败自动还原 `Mirrorgun.old.exe` 并标记失败版本。

**作业纪律**
- 未经仓库所有者明确同意，禁止在开发/测试过程中访问真实游戏目录、真实用户数据（`%LocalAppData%\Mirrorgun`、`%LocalAppData%\ReadyOrNot`）、发布签名私钥或凭据。
- 所有自动化测试必须在沙箱临时目录内隔离运行，不得依赖或扫描宿主 Steam 注册表指向的真实游戏安装。

---

## 2. 风险分级（决定流程轻重）

| 级别 | 适用范围 | 必须执行的门禁 |
|---|---|---|
| **L0（轻量）** | 文档、注释、纯测试隔离/环境修复（不改生产代码） | 范围确认 → 修改 → 相关测试 + `dotnet run --project tools/texts -- check` → 自审 diff（可选独立 Review） |
| **L1（标准）** | 常规 UI、筛选、排序、展示文案、分析提示、非破坏性管理逻辑 | 需求分析 → 实现规划与验收标准 → 编码 + 回归测试 → 全量离线测试 + `dotnet run --project tools/texts -- check` → 独立只读子代理 Review（复杂改动推荐）→ PR CI 全绿 |
| **L2（红线高危）** | 部署、还原、库移动、迁移、手动接管、归档安全、路径/链接校验、原生 DLL/脚本信任、自更新 | **全 8 阶段强制执行**：逐条对照 5 条不变量 → 风险/回滚方案由所有者明确确认 → 编码 + 故障注入/对抗测试 → 全量离线测试 + `tools/mutate.py` 针对性变异测试 + **无上下文污染只读子代理 Review（强制）** + PR CI 全绿 → **所有者真机验收** |

---

## 3. 八阶段闭环工作流

1. **阶段 0｜输入收口与核实（Intake & Triage）**
   - 统一收敛四类输入：所有者需求、用户反馈、`github/weekly-reviews` 分支周报、外部模型评审或 `weekly.yml` 告警。
   - **先对照当前 `HEAD` 与实际代码、实测结果核实真伪**，过滤误报或已过时条目，再标注风险级别（`L0`/`L1`/`L2`）。
2. **阶段 1｜需求评审（Requirement Review）**
   - 明确三件事：解决什么问题、**明确不做什么（范围边界）**、是否影响旧版本数据/降级兼容（`Manifest.Version`、`StoreFormat`、`ronmods-mod.json`、`PackFormat`）。
3. **阶段 2｜需求分析与风险评估（Analysis & Risk）**
   - 映射到具体模块（14 个 `src/` 项目）与受影响状态机，对照 5 条不变量检查是否触碰高危区及 Windows 边界（260 路径、符号链接、杀毒短暂锁、跨盘、非 UTF-8 归档）。
   - `L2` 任务必须给出失败回滚策略与破坏半径评估。
4. **阶段 3｜实现规划与验收标准（Plan & Acceptance）**
   - 写清改动文件列表、需同步的 `Tr`/`Trf` 双语词条、必须补齐的回归/故障注入测试、以及是否需要真机或 `try-out` 沙箱验收。
   - **`L2` 任务必须获得所有者明确确认后方可开始编码。**
5. **阶段 4｜具体实现（Implementation）**
   - 遵守现有工程风格：零警告编译（`TreatWarningsAsErrors=true`）、注释写清“为什么”而非复述代码、面向玩家的中文提示直白克制且同步补齐 `src/RonMods.Contracts/Texts/en/*.json`。
   - 禁止顺手做无关重构；保持变更面最小、可回滚。
6. **阶段 5｜分级验证与审查（Verification & Review）**
   - 必跑门禁：
     - 文案与翻译完整性：`dotnet run --project tools/texts -- check`
     - 按 CI 约定环境执行受影响套件及全量离线测试（见第 4 节）
   - **独立代码审查（Independent Review，无上下文污染的第三方视角）**：
     - 适用：`L0`/`L1` 按需可选（复杂 `L1` 推荐）；**全部 `L2` 改动在提交/合入前强制执行**，降低后期返工与上线风险。
     - 执行方式：默认派发一个**全新会话、无实现上下文污染的内置只读子代理**执行审查，消除主实现者的锚定偏差；关键节点或 `L2` 红线改动在本地只读桥接工具可用时，可结合**独立第三方模型**做严格只读交叉复核（硬超时终止进程树、不自动重试、不降级可写；不可用、缺凭据或超时时立即回退内置只读子代理，并可按需结合 `github/weekly-reviews` 周报复核）。
     - 收口纪律：审查方严格只读不写，仅接收干净的改动 diff、涉及文件、风险级别与 5 条不变量，按严重度输出带文件行号与具体反例的问题清单；主维护方必须对照实际代码逐条核实真伪后再决定修复或反驳，不得盲改。
   - `L2` 加跑门禁：
     - 存在对应 `RonMods.EndToEnd.Tests` 场景时加跑对应 E2E（含需要时的 `SizeScenario`）；自更新等无 E2E 场景的模块以对应核心测试套件（如 `RonMods.Updates.Tests`）与所有者真机验收为准
     - 针对改动模块的 `python3 tools/mutate.py ...` 变异抽检（**注意两项前置条件**：① `mutate.py` 克隆已提交的 `HEAD`，未提交的新增或修改文件须先在本地短期分支做临时提交；② Windows 上对含符号链接测试的套件跑变异抽检须具备符号链接权限，否则基线套件返回非零会导致漏测变异误报为 `caught`）
     - 逐行对照 5 条不变量复审 `git diff`
   - 涉及打包/窗口行为时加跑：`sh tools/publish.sh`（确认 `NEXUS_TESTING` 未设置、`python3` 可用并核对输出 `Not marked as CET compatible.`，无 `python3` 时 CET 校验与说明书生成会被跳过）+ 先运行 `dotnet run --project tests/RonMods.EndToEnd.Tests -- --sandbox <目录> > <配置.txt>` 生成沙箱配置再运行 `tools/smoke.ps1 -Program <exe> -Settings <配置.txt>` + 必要时 `tools/try-out.sh` 手动沙箱演练。
7. **阶段 6｜分支、推送与发布（Branch, Push & Release）**
   - **分支习惯**：默认保持主分支干净，按任务开短期分支（`fix/*`、`feat/*`、`chore/*`），在 GitHub 上发起面向 `main` 的 PR；开 PR / 更新 PR 时会自动触发 [.github/workflows/test.yml](.github/workflows/test.yml) 的全量 Windows CI（含符号链接测试、300 Mod 压力测试与实机打包冒烟；`test.yml` 不监听 `push`，合并到 `main` 本身不会再次重跑）。
   - **贡献致谢习惯**：合入社区贡献者的新功能 PR 后，同步在 [README.md](README.md) 的中英文致谢段落记录贡献者（`@GitHub用户名`）及对应功能。
   - **推送红线**：任何 `git push`、合入 `main` 或对外发布前均须经所有者确认（仅在本地短期分支做临时验证提交以配合 `tools/mutate.py` 时，也须事先征得同意并明确标记）。
   - **发版清单**：
     1. 更新 [Directory.Build.props](Directory.Build.props) `<Version>`（`X.Y.Z`）；
     2. 补写 [docs/更新说明.json](docs/更新说明.json) 中英文说明（`zh` / `en` 字段，对应发布元数据中的 `notesZh` / `notesEn`）；
     3. 若交互/功能有变，同步 [docs/使用说明.md](docs/使用说明.md) 与 [docs/Guide.md](docs/Guide.md)；
     4. 确认未设置 `NEXUS_TESTING`，运行 `sh tools/publish.sh` 生成 `dist/Mirrorgun-<version>-win-x64/`（含 `Mirrorgun.exe`、`使用说明.txt`、`Guide.txt`），并核对 `python3` 已执行且输出 `Not marked as CET compatible.`；
     5. 生成发布包与双份签名产物（私钥绝不入库，由所有者离线签名）：
        - 先准备 `Mirrorgun.exe` 的精确 `size` 与 `sha256`、`notesZh` / `notesEn`，以及最终发布包 `Mirrorgun-<version>-win-x64.zip`（**zip 内文件须位于 `Mirrorgun/` 根目录前缀下**，包含 `Mirrorgun/Mirrorgun.exe`、`Mirrorgun/使用说明.txt`、`Mirrorgun/Guide.txt`，以及已签名的包内 `Mirrorgun/update.json` 与 `Mirrorgun/update.json.sig`）；
        - 生成外层 `update.json`（含最终 `packageSize`，其余字段与包内一致）并用离线 ECDSA P-256 私钥签出 `update.json.sig`，与 `Mirrorgun-<version>-win-x64.zip` 同放于本地发布目录；
     6. 上传前先在本地发布目录运行 `RONMODS_RELEASE=<本地发布目录> tools/test.sh Updates` 核验外层签名、`packageSize` 及包内解压验签全通过；
     7. 在 GitHub 上创建 `v<version>` tag 与 Release，上传 `Mirrorgun-<version>-win-x64.zip`、`update.json`、`update.json.sig` 三个资产；上传后可用 `gh release download` 拉回临时目录再次运行 `RONMODS_RELEASE=<临时目录> tools/test.sh Updates` 复验（与 `.github/workflows/weekly.yml` 一致）。
8. **阶段 7｜状态跟踪与跨对话交接（Status Tracking & Continuity）**
   - 每次完成里程碑、合入 PR 或消化新一期周报后，更新状态记录（当前基线 `HEAD`、进行中任务、待决决策、已核实但暂缓条目）。
   - **公开与私密分离**：本文件（静态工作流）随公开仓库版本化；尚未修复的安全审计细节、过程草稿与内部评审记录统一保存在 `.gitignore` 排除的本地私密目录（`.local/`，严禁纳入版本控制），不在修复发布前暴露到公开提交历史。

---

## 4. 构建与测试基线约定（Windows）

本地复现 CI 行为时遵循 [.github/workflows/test.yml](.github/workflows/test.yml) 的环境变量：

- `DOTNET_CLI_TELEMETRY_OPTOUT=1`、`DOTNET_NOLOGO=1`
- 短临时目录：`TEMP=C:\t`、`TMP=C:\t`（避免 Windows 260 字符路径限制，并贴近 CI 路径深度）
- 慢盘/并发耐心系数：`RONMODS_PATIENCE=3`
- 构建产物目录：`RONMODS_BUILD=C:/b`（或临时目录，不污染工作区）

常用命令（以下命令为 POSIX `sh` 语法，Windows 下请在 **Git Bash** 中执行；PowerShell 需改用 `$env:...` 语法）：

```sh
# 1. 双语词条完整性检查（零缺失、零问题）
dotnet run --project tools/texts -- check

# 2. 全量离线测试（不含 Online）
TEMP='C:\t' TMP='C:\t' RONMODS_PATIENCE=3 tools/test.sh

# 3. 单独运行指定套件或 E2E 300 Mod 压力场景
TEMP='C:\t' TMP='C:\t' RONMODS_PATIENCE=3 tools/test.sh Analysis Manager
TEMP='C:\t' TMP='C:\t' RONMODS_PATIENCE=3 TEST_ARGS='-class RonMods.EndToEnd.Tests.SizeScenario' tools/test.sh EndToEnd
```

**已知环境差异区分（切勿把环境缺失误判为代码 Bug，也切勿弱化测试）**：
- **符号链接权限**：`RonMods.Library.Tests`、`RonMods.Deployment.Tests`、`RonMods.App.Tests` 中的符号链接安全测试在普通 Windows 用户未开启“开发者模式”或未提权时会直接报 `客户端没有所需的特权` 失败（另有 `Archives`、`Game`、`EndToEnd` 中的链接测试在无权限时会调用 `Assert.Skip` 跳过）；GitHub Windows Runner 具备该权限，PR CI 必须全量通过。
- **在线测试**：`RonMods.Online.Tests` 访问外网（GitHub / Nexus / reshade.me），仅在周检（`.github/workflows/weekly.yml`）或显式手动执行 `tools/test.sh Online` 时运行。

---

## 5. 多模型协作约定

- 当多个模型（如每周 `github/weekly-reviews` 的审查报告、架构评估报告或专项审计）共同参与时，所有外部结论在未对照当前 `HEAD` 源码与测试复核前，一律视为**待核实假设**，不得直接作为修改依据。
- 发现前序结论或既有代码假设有误时，直接给出文件行号与实测证据指出，并记录到状态台账。
