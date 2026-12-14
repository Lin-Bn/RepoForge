# RepoForge

RepoForge 是一个 Windows 桌面工具（.NET 10 / WPF），把「多个工程批量编译 + Git 同步 + 版本号写入 + 构建后脚本」编排成一条可重复执行的流水线。

`net10.0-windows` · WPF · MSTest ｜ 版本 1.0.0（Directory.Build.props）
现状：构建 0 警告、749 个测试通过（2026-12-14，develop 分支）

> 定位：个人 / 小团队自用的 Windows 桌面工具；发布流程、产物校验与已知限制见 `Docs/release.md`、`Docs/known-issues.md`。

## 它解决什么问题

一个产品常常拆在多个仓库 / 工程里（典型顺序：第三方库 → 基础库 → 服务端 → 主程序），每个仓库有自己的解决方案、依赖顺序、构建后脚本和版本号模板。手工按顺序做的代价是：

- 依赖顺序靠人记，漏一步就编译不过；
- 每个工程要单独 `git pull`，再单独 `msbuild`；
- 版本号要改模板、保存、提交、打 tag、push，四步都容易漏；
- 整个流程没有记录，事后无法回溯。

RepoForge 把这些操作做成**节点**，由画布或固定编排串起来，一次点击跑完并留下运行历史。

## 快速开始

前置：Windows、.NET 10 SDK；编译需要 MSBuild（Visual Studio，或 Developer Command Prompt 里的 `msbuild`）；Git 操作需要 PATH 上有 `git`。

```powershell
dotnet build RepoForge.slnx
dotnet test  RepoForge.slnx
```

运行：`RepoForge\bin\Debug\net10.0-windows\RepoForge.exe`。

首次使用：主界面工具栏「Projects」打开项目管理 → 添加 `.sln` / `.csproj`，或直接添加一个 Git 仓库目录（`FilePath` 指向目录的条目会被当作 Git-only：只做 Git 操作，不参与编译，见 RepoForge\Models\ProjectItem.cs:39）。

## 发布

版本号唯一来源是仓库根的 `Directory.Build.props`（`Version`、`AssemblyVersion`、`FileVersion`），`RepoForge/RepoForge.csproj` 不再重复定义。发布前先跑构建与全量测试（本地包含 golden），再用脚本校验 tag 与程序集元数据：

```powershell
dotnet build RepoForge.slnx -c Release -warnaserror
dotnet test  RepoForge.slnx -c Release
pwsh scripts/verify-version.ps1 -Tag v1.0.0 -AssemblyPath RepoForge\bin\Release\net10.0-windows\RepoForge.dll
```

完整的发布前检查、打包、可选签名、SHA256、上传与回滚步骤见 [`Docs/release.md`](Docs/release.md)；版本摘要见 [`CHANGELOG.md`](CHANGELOG.md)；许可证见 [`LICENSE`](LICENSE)（专有软件，保留所有权利，未获开源授权，不得再分发）。

默认发布物是自包含目录 ZIP；如果只需要一个文件，可运行 `pwsh scripts/publish-single.ps1 -Version 1.0.0` 生成单文件 EXE（约 72–76 MB，首次启动稍慢，外部文档/插件仍需放在同目录）。

## 主要能力

- **9 种节点类型**：MSBuild、Git（pull / fetch）、Git Commit、Git Tag、Git Push、Script、Version Save / Version Read / Version Bump。元数据、参数面板、校验、建节点全部由节点类型自己声明，宿主里没有节点专属代码（RepoForge\Pipeline\INodeType.cs:9）。
- **画布编辑器**：工具箱拖拽建节点、连线成阶段、按拓扑分层执行；检测到环时拒绝运行，而不是静默乱序；支持「Run Selected」只跑选中节点及其下游（RepoForge\ViewModels\Pipeline\PipelineCanvasViewModel.cs）。
- **空白启动**：生产环境打开编辑器是空画布（不再注入示例节点），中央空态引导从工具箱/右键菜单添加第一个节点。
- **属性面板**：参数与动态选项全部由节点类型声明；慢速选项（如 Git 分支枚举）在后台加载，选中节点不再阻塞 UI（RepoForge\ViewModels\Pipeline\ParameterItemViewModel.cs）。
- **模板可执行**：模板里的执行设置（Sequential / Parallel / ParallelBounded、并发数、失败是否继续）随模板保存；主窗口工具栏「▶ 模板」可直接载入 `.pipeline.json` 运行，不必先开编辑器（RepoForge\ViewModels\MainViewModel.cs:RunTemplateFileAsync）。
- **程序化编排**：主界面的 Build / Git Pull / Git Fetch 把勾选的工程按依赖排序、再分波执行；波次之间串行，波内可选 Sequential / Parallel / ParallelBounded，并可在主界面配置；程序化 pull/fetch 可设置超时（默认 0 = 不超时）（RepoForge\ViewModels\MainViewModel.cs）。
- **工作区**：每个工作区有独立的工程列表、应用设置、模板目录与运行历史，工具栏下拉即可切换（运行中禁止切换，含版本页操作）；首次启动会把旧版程序目录下的配置自动迁移到默认工作区，📁 打开目录、⟳ 重新扫描列表（RepoForge\Services\WorkspaceService.cs）。
- **旧数据迁移**：载入 `projects.json` 时自动把重名工程改成唯一名字并重映射依赖；写盘前备份 `projects.json.bak`；`AppSettings.AutoMigrateDuplicateProjectNames=false` 可关闭（RepoForge\Services\DuplicateNameMigrator.cs）。
- **运行历史**：每次运行记录操作类型、开始时间、耗时、状态与涉及工程，最多保留 200 条；按工作区隔离，写入在后台防抖合并（不阻塞界面），切换工作区/退出前会强制落盘（RepoForge\Services\RunHistoryService.cs）。
- **版本管理**：批量读取 / 设置版本号，渲染版本模板文件，然后提交、打 tag、push（RepoForge\ViewModels\VersionManagerViewModel.cs:190）。画布上的 `Version Read → Version Bump → Version Save` 通过 `PipelineContext` 串成一条链，Save 节点填 `VersionInputKey` 即可消费上游结果（RepoForge\Models\Pipeline\NodeConfigs.cs:207-213）。
- **插件**：4 个内置插件由 `PluginHost` 统一加载一次，主窗口与编辑器共用同一份类型目录；`plugins\` 下的外部 DLL 也只加载一次。外部插件可通过 `INodeType.ConfigType` 声明自己的配置类型，模板里的 `$type` 会被动态注册表解析，**新增配置类型不需要改宿主代码**。依赖 DLL 放在插件目录或子目录都可以由 `PluginLoadContext` 解析。
- **单实例保护**：同一 Windows 登录会话只允许一个 RepoForge；第二实例通过命名管道激活/前置第一实例后退出，避免两个窗口同时写同一工作区（RepoForge\Services\SingleInstanceGuard.cs、SingleInstanceActivation*.cs）。
- **构建规划独立**：`BuildPlanner` 负责勾选分类、依赖排序与波次，`MainViewModel` 只保留确认、建节点、执行与收尾（RepoForge\Services\BuildPlanner.cs）。
- **统一运行生命周期**：`RunCoordinator` 持有 CTS、状态条、计时器与运行标志，Build/Template/Git 三条路径共用（RepoForge\Services\RunCoordinator.cs）。
- **内联工程详情**：主窗口「详情」在右侧打开完整编辑器，支持依赖、脚本、模板、配置与保存/取消/脏保护；工程管理器保留为高级入口。
- **命令面板与快捷键**：Ctrl+K 搜索并执行主窗口命令；F1 打开快捷键帮助。
- **任务栏进度**：运行中显示不确定进度，结束后短暂显示成功/失败/取消状态再清除（RepoForge\Services\TaskbarProgressService.cs）。
- **运行结果**：任务栏成功/失败/取消三态；可选系统托盘通知（默认关闭，仅窗口非活动/最小化时）。
- **主题**：浅色 / 深色 / 高对比度运行时切换，按工作区持久化；关键控件有自动化名称与统一焦点视觉。
- **运行历史管理**：搜索、状态筛选、清空、JSON/CSV 导出。
- **完整工程编辑**：右侧 Inspector 支持依赖增删、脚本增删/路径/参数、模板编辑、保存/取消/脏保护。
- **Golden 视觉回归**：主窗口 Light/Dark、Inspector、运行历史、命令面板 5 张基线，像素差 ≤0.5%。

## 数据文件在哪

| 文件 | 位置 | 内容 |
| --- | --- | --- |
| `app.json` | `%LocalAppData%\RepoForge\` | 上次使用的工作区 id |
| `workspace.json` | `%LocalAppData%\RepoForge\workspaces\<id>\` | 工作区显示名、创建时间（`<id>` 是稳定目录名，重命名不动目录） |
| `projects.json` | 每个工作区目录一份 | 工程列表：名称、路径、勾选、配置、依赖、脚本 |
| `settings.json` | 同上 | 全局配置名、Build / Git 阶段的执行模式与并发数 |
| `*.pipeline.json` | 工作区 `templates\`（对话框默认位置，可另存到任意路径） | 画布模板：节点、连线、视口、执行设置 |
| `.repoforge-template.json` | 目标仓库根目录 | 版本模板文件路径与输出文件路径 |
| `run-history.json` | 每个工作区目录一份 | 运行历史（最近 200 条） |

路径来源：RepoForge\Services\WorkspaceService.cs（`%LocalAppData%\RepoForge` 布局）、RepoForge\Services\ProjectConfigService.cs:38-39、RepoForge\Services\TemplateProfileService.cs:10。

模板与设置里的枚举（节点 `Kind`、执行模式）以**字符串**保存（如 `"Kind": "VersionSave"`）；旧版本写下的数字仍能读入，保存时自动升级。

首次启动时，程序目录下的旧 `projects.json` / `settings.json` 以及 `%LocalAppData%\RepoForge\run-history.json` 会被**复制**到默认工作区（`workspaces\Default\`），旧文件保留不动；此后程序只读写工作区目录。

`projects.json` 损坏不会阻止启动：读取失败时会被改名为 `projects.json.corrupt-<时间戳>` 留档，程序以空项目列表启动并在输出面板提示（RepoForge\Services\ProjectConfigService.cs:48-67）。写入走「临时文件 + 改名」，失败只提示不抛异常。

测试或便携使用时，可用环境变量把数据根整体移走（不会碰真实配置）：`REPOFORGE_DATA_ROOT`（工作区根目录）、`REPOFORGE_LEGACY_ROOT`（首次迁移的旧配置目录）。窗口级测试就是靠它跑在临时目录里的。

## 仓库结构

```text
Directory.Build.props      版本/公司/产品/版权/语言元数据的唯一来源（发布治理）
scripts/                   发布校验脚本（verify-version.ps1）
RepoForge/                 主程序（WPF，net10.0-windows）
  Models/                  数据模型：工程、脚本、版本信息、Summary 树、画布与节点配置
  Pipeline/                执行引擎与契约：PipelineExecutor、阶段、节点、节点类型目录、旧模板升级
  Plugins/                 4 个内置插件（Build / Git / Script / Version）+ 插件发现与注册
  Services/                无 UI 依赖的服务：MSBuild、Git、脚本、版本、配置与历史读写
  ViewModels/              MVVM 视图模型（主窗口、项目管理、版本管理、画布、属性面板）
  Views/                   XAML 窗口与控件
RepoForge.Tests/           MSTest 测试（75 个文件，749 个用例；含真实窗口、真实进程、真实 git、旧数据迁移、主界面重设计、DPI、golden 视觉回归与发布元数据的用例）
CI/                        目标仓库的 CI 目录样例（projects.json / version.h.j2），不是本程序的配置
Docs/                      架构、缺陷与发布文档
CHANGELOG.md               版本变更记录
LICENSE                    专有软件许可（All rights reserved）
readme.md                  本文件
plan/                      历史设计笔记（背景资料，不代表当前实现）
```

## 文档

- **架构与实践**：`Docs/architecture.md` —— 分层、核心契约、执行语义、两条执行路径的差异、节点类型一览、插件机制、持久化格式、**新增一种节点类型的改动清单**、测试策略。
- **架构评审**：`Docs/architecture-review.md` —— 独立评审结论、结构度量、God class/资源层的拆分建议、本轮已落地项与后续路线（含“不建议做”清单）。
- **主界面重设计**：`Docs/ui-redesign.md` —— v1 的新布局、交互规则、代码落点、测试与下一阶段清单。
- **已知缺陷**：`Docs/known-issues.md` —— 按 P0 / P1 / P2 分级，含证据位置与建议修法。
- **发布**：`Docs/release.md` —— 版本来源、发布前检查、打包、签名、SHA256、上传、回滚与发布限制；变更记录见 `CHANGELOG.md`，许可证见 `LICENSE`。

## 已知限制

完整清单见 `Docs/known-issues.md`。最容易踩到的几点：

1. 主界面的「构建后脚本」统一在**全部**构建波次之后执行（"编译完再跑脚本"），且任一构建阶段失败时脚本阶段会被跳过；它不是"每个工程编译完立刻跑"。
2. 画布编辑器已支持并行执行设置、外部插件、Summary 面板与运行中取消（Stop），与主窗口能力基本对齐。
3. 版本文件必须包含三种可识别标记之一（`return "x.y.z"`、`{{ 'x.y.z' }}`、`{{ version }}`），否则写盘会明确失败而不是静默成功。
4. 项目管理对话框里的模板编辑只在内容**确有改动**时写盘，也不会凭空创建空模板；但它以「打开对话框时读到的内容」为基准，编辑期间被外部工具改动同一文件时不会合并。
5. 单实例保护按 Windows 登录会话生效：第二实例会尝试激活/前置第一实例；若第一实例正在启动或旧版本没有激活管道，则回退为“已在运行”提示。不同登录会话（如 RDP）仍可各运行一个。
