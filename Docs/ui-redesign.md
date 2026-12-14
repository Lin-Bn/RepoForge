# 主界面 UI 重设计 v1

> 目标：让 80% 的操作路径（选范围 → 运行 → 看结果 / 定位失败）更短、更可读；不改数据模型与执行内核。
> UI 已进入稳定阶段：交互骨架、Release 向导、中文化、公共控件层、统一消息框和 DPI 回归都已落地。

## 1. 之前的问题（用户视角）

| 问题 | 现状 |
| --- | --- |
| 工具栏像“设置面板” | 21 个控件挤在一行：工作区、5 个图标按钮、Git 同步、三种执行设置、Run/Cancel、日志、编辑器、历史、关于；设置与动作混在一起 |
| 主操作不突出 | Run 与 Stop、Clear、Save Log 同级；每次 Run 还弹确认表格 |
| 范围不明确 | 勾选驱动一切，但没有“已选 N/M”的常驻提示 |
| 结果分散 | Summary 固定占 200px，Output/Version 在下方 Tab；错误没有独立入口 |
| 编辑器像“另一个程序” | 模态窗口，打开时主窗口不可用；无脏标记，关闭即丢 |
| 工作区操作不可发现 | ＋✎🗑📁⟳ 五个纯图标，删除不可逆却只有一个图标 |

## 2. v1 的新结构

```
┌──────────────────────────────────────────────────────────────────────────┐
│ 工作区 [Default ▾] ⋯                                  ▶ 运行 ▾  ⏹ 停止  同步 ▾  ⚙ 设置 ⋯ │
├──────────────────────────────────────────────────────────────────────────┤
│ （设置抽屉：构建/Git 模式、并发、超时、全局配置、运行前确认）                │
├──────────────────────────────────────────────────────────────────────────┤
├────────────────┬─────────────────────────────────────────────────────────┤
│ 工程 1/3 已选   │ 选中工程：CodingUtility                                 │
│ 选择 ▾  批量 ▾ │ D:\Code\CodingUtility\CodingUtility.sln                  │
│ [搜索工程…]     │ 配置 [Debug|x64]  脚本 2 个  依赖 2 个        [打开详情]   │
│ ☑ CodingUtility│ 构建 ☑增量 ☐重新构建  脚本 ☑test1 ☐test2               │
│ ☐ JetColormap  ├─────────────────────────────────────────────────────────┤
│ ☐ glew         │ [⚠ 问题] [🌳 汇总] [🔨 构建输出] [🏷 发布 / 版本]        │
│                │                                                         │
└────────────────┴─────────────────────────────────────────────────────────┘
│ 就绪 · 1/3 已选                          （运行中：正在构建 · 00:12  [取消运行]）│
```

### 关键交互

1. **主操作只有一个**：绿色「▶ 运行」= 构建所选 + 收尾脚本；旁边 `▾` 放运行模板/Git 操作；「停止」只在运行时有意义。
2. **设置进抽屉**：构建/Git 模式、并发、超时、全局配置、运行前确认都在「⚙ 设置」里，默认收起；工具栏只剩高频动作。
3. **范围常驻**：`1/3 已选` 固定在左栏标题；筛选框就在列表面板里（带占位提示），只改可见行、不改变批量作用范围。
4. **运行反馈在底部固定状态栏**：`正在构建 · 00:12` + 取消，完成后同一位置显示结果（8 秒自动消失）；状态栏高度固定，运行/提示出现时**不会挤压主内容**。
5. **问题独立入口**：所有 `[ERR]` / `: warning` 行同时进入「问题」页，可一键清空；失败不用先去翻长日志。
6. **汇总进 Tab**：不再固定占 200px，输出/汇总/版本共享底部空间，高度可拖。
7. **选中工程详情内嵌**：名称、路径、配置、构建/重新构建开关、脚本勾选、打开详情；左侧行只保留勾选、状态点、名称/徽标，恢复单行紧凑。
8. **紧凑 / 明细两种密度**：紧凑行直接显示「增量 / 重建 / 跳过 · 脚本 N」摘要；标题栏「明细」一键展开**所有**工程行的构建方式、配置与脚本勾选，再点一次收起。选择状态与执行计划都能一眼扫完，不需要逐个点进详情。
9. **明细行占满工程行**：左栏 340px，构建方式/配置/脚本跨过名称列，ComboBox 不再被裁切；构建方式为「构建 / 重新构建 / 跳过」三态 RadioButton，脚本 CheckBox（含工程管理器内）不拉伸点击区。
10. **工程管理器脚本页**：「+ 添加 / − 移除」改为两列等宽自适应（不再写死 64px），窗口 MinWidth 760，右侧脚本编辑区不挤压。
8. **编辑器非模态**：主窗口仍可看日志/运行；`Ctrl+S` 保存；关闭时若有未保存改动会确认（无头测试环境自动跳过模态）。
9. **默认不弹运行确认**：设置里的人可以打开「运行前确认」；减少高频打断，又不剥夺控制权。

## 3. 视觉与引导（v2）

### Quiet Workspace 风格

- 浅中性底 `#F6F7F9` + 白色卡片；边框 `#E5E7EB`，卡片圆角 10。
- 单一蓝色强调 `#2563EB`（主操作）；绿色只表示成功状态，不再做主按钮。
- 字体统一 Segoe UI Variable Text / Segoe UI，正文 13，说明 12，标题 16~18；不再使用 9px。
- 主/次按钮统一样式：蓝底白字 / 白底细边框；危险操作仍用红色图标。
- 主题 token 在 `Themes/Tokens.xaml`，按钮/卡片/页签样式在 `Themes/Controls.xaml`。

### “下一步”卡片（Next Best Action）

主内容区常驻一张状态卡，只给 1 个主操作 + 1 个次操作：

| 状态 | 标题 | 主操作 | 次操作 |
| --- | --- | --- | --- |
| 没有工程 | 开始使用 RepoForge | 添加工程 | 查看示例模板 |
| 有工程、未运行 | 准备就绪 | 运行 | 检查构建方式（展开明细） |
| 运行中 | 正在运行 | 取消运行 | 查看输出 |
| 成功 | 运行完成 | 再运行一次 | 查看输出 |
| 失败/取消 | 运行未通过 / 运行已取消 | 查看问题（自动展开面板） | 重试 |

### 渐进披露

- **日志/问题默认折叠**，底部只保留一个 26px 的「日志 / 问题」开关；失败或取消时自动展开。
- 设置抽屉默认收起；高级执行模式、并发、超时不在首屏。
- 空工程时用引导卡代替空表格；首次运行前只暴露“检查构建方式”这一条进阶入口。

### 全局主题统一（所有窗口）

- `Themes/AppTheme.xaml` 提供 `AppWindowStyle`，所有窗口统一 `#F6F7F9` 背景、Segoe UI 字体、前景色与布局取整。
- 全局隐式样式覆盖 Button / TextBox / ComboBox / CheckBox / ToggleButton / TabItem / MenuItem：
  - 普通按钮白底细边框，主操作显式 `PrimaryButtonStyle`（蓝底白字）；
  - 输入框/下拉统一边框、内边距、焦点色；
  - 复选框 16px 圆角、选中蓝底白勾；
- 页签改为下划线式，不再使用默认灰色方块。
- ComboBox / TextBox 使用自定义圆角模板（含下拉浮层、焦点边框、勾选方框），不再混用系统 3D 外观；ListViewItem/ListBoxItem 也统一为柔和悬停/选中底。
- Project Manager / Pipeline Editor / Run History / About / Project Detail / 确认对话框都合并同一个主题字典，并补齐窗口图标；确认类窗口的 Apply/Confirm/OK/确定 统一为主按钮。
- Pipeline Editor 的 WPF `ToolBar`（系统灰底/抓手）替换为与主窗口一致的自定义命令栏。
- 回归：`UnifiedThemeTests` 验证窗口背景/字体/图标、自绘标题栏位于窗口顶部且不可缩放对话框隐藏最大化、主按钮样式、Pipeline 无系统 ToolBar，以及 ComboBox/TextBox/CheckBox 的模板标记。

### 自绘标题栏与 Fluent 图标

- `AppWindowStyle` 设置 `WindowStyle=None` + `WindowChrome`（Caption 36、ResizeBorder 6），所有窗口顶部改用 `Controls/WindowTitleBar`：
  应用图标 + 标题 + 最小化/最大化(还原)/关闭；不可缩放对话框自动隐藏前两个按钮。
- 标题栏按钮使用 Segoe MDL2 图标（E921/E922/E923/E8BB），关闭按钮悬停红色；拖动/双击/边缘缩放仍由 WindowChrome 处理。
- 顶栏运行/停止/设置/搜索/更多，Pipeline 运行/保存/载入/清空，底部面板箭头等改用 Fluent 图标字体，不再混用 emoji。
- 页签标题纯文字，不再依赖 emoji 做图标。
- 输入控件不再使用过窄固定宽度：工作区下拉 230、执行模式/Git 模式 140、全局配置 140、详情配置 180；数字输入框加宽到 52/64，避免数字被裁切。
- TextBox 模板不再重复叠加 Padding（由 TextBox 自身处理），修复 Project Manager 只显示半行文字的问题；可缩放窗口单行/多行文本都能完整显示。
- 可拖动分隔条统一为 `AppSplitterStyle`：透明命中区 + 1px 细线，悬停变蓝并显示 SizeWE/SizeNS 光标，替代原先的灰色粗条。
- ComboBox 选择区与下拉项统一 12px 字号、28px 行高、13px 左内边距；下拉浮层与选择框同宽，文本位置一致。
- Menu/MenuItem 改为自定义圆角浮层（白底、阴影、悬停/展开底色）；右侧菜单按弹层宽度自动右对齐，避免超出窗口。
- 顶栏 Run/Stop/Sync/Settings 统一 30px 高、14px 固定图标位 + 5px 间距，文字起点对齐；Stop 改为实心红色方块，Sync 改为自绘 16×16 双箭头 Path（避免 MDL2 字形大小/基线不一致），并改为 Button + 自定义 ContextMenu，彻底避开 Menu 的垂直偏移；Run 下拉与更多菜单改为 MDL2 箭头/省略号图标。

### Release 向导

- 版本页新增「发布向导…」入口；直接应用保留为次操作。
- 四步：发布预览 → 保存/提交/Tag → 推送确认 → 完成。
- 预览阶段只读：显示仓库、版本、Tag、操作范围、非 Git/无版本文件警告，不写盘、不调用 git。
- 执行阶段只做保存/提交/Tag；Push 留在下一步，必须勾选“我确认…”后「确认并推送」才执行。
- 可跳过 Push；完成页显示成功/失败/跳过和是否推送，推送结果单独列出。
- 入口复用版本页当前勾选与 Save/Commit/Tag/Push 开关；支持注入 `IGitService`，测试不碰真实远端。

### 版本页中文化与视觉收敛

- 输出/仓库、版本/Tag、应用到所有所选、保存版本文件、提交、创建 Tag、推送 Tag、操作、直接应用、取消等全部中文。
- 非 Git 警告、未配置版本文件、空状态提示与 `ApplyConfirmWindow`（标题/按钮/表头/提示）同步中文化。
- 去掉版本页旧的 `#EEE/#FAFAFA/#CCC` 灰底和粗边框，改用 `Surface/SurfaceAlt/Border` token；分隔条与按钮走全局 Fluent 样式。
- 「发布向导…」为主入口，「直接应用」保留为次操作，避免旧批量流程突然消失。
- 版本详情窄按钮改用纯文字居中（图标+文字在 180px 栏里容易整体偏左）；按钮/复选框勾选统一走全局居中字形。

### 控件单一来源

- 基础控件（Window/Button/TextBox/ComboBox/CheckBox/ToggleButton/TabItem/Menu/ContextMenu/ListViewItem/ListBoxItem/GridSplitter）只在 `Themes/AppTheme.xaml` 或 `Themes/Controls.xaml` 定义。
- 图标+文字按钮统一用 `Controls/IconTextButton` + `IconTextButtonStyle` / `PrimaryIconTextButtonStyle`，窗口不再手拼图标 StackPanel。
- 语义色、字号、卡片/警告卡/控制台、分隔条、标题栏按钮集中在 `Themes/Tokens.xaml` 与 `Themes/Controls.xaml`；视图只引用资源。
- 仍有个别域特定颜色/样式留在视图，作为后续迁移项；新增控件必须先落到 Tokens/Controls，再在视图使用。
- 守卫：`ThemeContractTests` 已禁止视图出现颜色/字体字面量/`ControlTemplate`，要求局部基础控件 `Style` 必须 `BasedOn` 全局样式，并要求所有窗口使用 `AppWindowStyle`。
- Pipeline 工具栏图标按钮统一迁移到公共 `IconTextButton`（含 `IconBrush`），颜色守卫覆盖 3–8 位十六进制字面量。
- CheckBox 模板改为两列 Grid，方框与文本都显式垂直居中；`UnifiedThemeTests` 校验中心误差 ≤1.5px。

### 统一消息框与状态样式

- 新增 `AppMessageDialog` / `AppMessageBox`：AppTheme 窗口壳、自绘标题栏、信息/警告/错误语义徽标、主/次/取消按钮、YesNoCancel、长消息滚动；替换全部业务 MessageBox，启动致命异常保留系统兜底。
- 新增公共 `StatusDotStyle`、`BuildStatusDotStyle`、`RunStatusBadgeStyle`、`RunStatusTemplate`；MainWindow/ProjectDetail/RunHistory 不再各自维护状态尺寸与颜色。
- 运行历史旧英文操作/状态在展示层转换为中文（原始数据保留，兼容旧历史文件）。

### DPI/视觉回归

- `VisualDpiTests` 对 MainWindow、ReleaseWizard、Pipeline、Apply/Operation 在 96/120/144 DPI 做真实 STA 渲染，校验位图像素缩放、关键控件边界与不塌缩。
- 当前 747 个测试全绿，构建 0 警告；golden 基线已入库。

## 4. 代码落点

| 改动 | 位置 |
| --- | --- |
| 命令栏/设置抽屉/状态条/Toast/详情卡/问题与汇总 Tab | `RepoForge/MainWindow.xaml` |
| 范围摘要、工程筛选视图、问题集合、运行状态、Toast、确认开关 | `RepoForge/ViewModels/MainViewModel.cs` |
| `ConfirmBeforeRun` 设置（默认 false） | `RepoForge/Models/ProjectConfig.cs` |
| 编辑器脏标记、非模态、`Ctrl+S`、关闭确认 | `PipelineWindowViewModel` / `PipelineWindow.xaml.cs` |
| 共享输出样式 | `RepoForge/Themes/OutputPanel.xaml`（上一轮） |
| 主题 token / 控件样式 | `RepoForge/Themes/Tokens.xaml`、`RepoForge/Themes/Controls.xaml` |
| 深色/高对比主题 | `Themes/Tokens.Light/Dark/HighContrast.xaml`、`Services/ThemeService.cs`、设置抽屉「主题」 |
| 可访问性 | MainWindow/10 个窗口/命令面板/Inspector 的 AutomationProperties、TabNavigation、AppFocusVisualStyle |
| Golden 基线 | `RepoForge.Tests/Assets/golden/*.png`、`GoldenImageTests.cs` |
| “下一步”卡片 / 底部折叠 | `MainViewModel.NextAction*`、`MainWindow.xaml` 的 `NextAction` 卡与 `BottomPanelRow` |
| Release 向导 | `ViewModels/ReleaseWizardViewModel.cs`、`Views/ReleaseWizardWindow.xaml(.cs)`、版本页「发布向导…」按钮 |

## 5. 测试

新增/调整：

- `RedesignUiTests`(5)：命令栏/设置抽屉/页签/范围摘要/固定状态栏；筛选只影响可见行；构建与脚本勾选在详情卡；紧凑摘要与「明细」一键展开；「下一步」空态→就绪态与底部面板默认折叠。
- `PipelineEditorDirtyTests`(3)：示例节点不算脏；画布/执行设置改动算脏；载入模板回到干净状态。`PipelineEmptyCanvasTests`(3)：生产路径空画布、空态可见且不拦截命中、示例节点显式 opt-in。
- `ProjectInspectorTests`(8)：快速详情空态/配置/三态构建方式/脚本勾选/依赖。
- `ProjectInspectorEditorTests`(18)：完整编辑依赖/脚本/模板/保存取消/脏保护。
- `CommandPaletteTests`(14)：命令过滤、上下选择、执行、禁用、快捷键帮助。
- `TaskbarProgressServiceTests`(14)：任务栏进度状态与 Attach/Detach；`MainWindowIntegrationTests`(8)：详情开关、任务栏运行/成功/失败/取消/连续运行、命令目录、工作区名称。
- `RunHistoryManagementTests`(15)、`RunNotificationServiceTests`(15)、`ThemeModeTests`(15)、`MainWindowAccessibilityTests`(8)、`AccessibilityTests`(9)、`GoldenImageTests`(5)。
- `MainViewModelScriptRunTests`：运行后 Toast、失败输出进入问题列表、问题清空。
- `ReleaseWizardViewModelTests`(6)：预览不改文件/不调 git；Start 只做 Save/Commit/Tag；Push 必须确认；跳过 Push 不碰远端；无 Push 直达完成；非 Git/保存失败。
- `ReleaseWizardWindowTests`(1)：窗口四步壳、预览首屏、Push 确认页与步骤指示器。
- 现有用例全部保留并通过；总计 **747**。

## 6. 本轮**没有**做（下一阶段）

1. ~~**Release 向导**~~ ✅ 已完成：见「Release 向导」一节。
2. ~~**全量中文化**~~ ✅ 已完成主要窗口/按钮/列头/状态/文件选择框；节点类型显示名与原始执行日志保留技术英文。
3. ~~**主题资源层剩余部分**~~ ✅ 状态点/徽标已提取；窗口图标与状态色已统一。
4. ~~**工程管理器内联/侧滑**~~ ✅ 右侧完整 Inspector 覆盖依赖/脚本/模板/保存取消；模态工程管理器仅保留为高级入口。
5. ~~**快捷键帮助/命令面板**~~ ✅ Ctrl+K 命令面板、F1 快捷键帮助。
6. ~~**任务栏进度/系统通知**~~ ✅ 运行中 Indeterminate；成功/失败/取消结果；可选托盘通知默认关闭。
7. ~~**深色/高对比主题**~~ ✅ 运行时切换、按工作区持久化、WCAG 对比度测试。
8. ~~**可访问性**~~ ✅ 主窗口/其余窗口/Inspector/命令面板命名、Tab、焦点视觉。
9. ~~**Golden 视觉回归**~~ ✅ 5 张基线。

## 7. 验收方式

- 启动 `RepoForge.exe`，主窗口应呈现上述骨架：命令栏一行、设置抽屉默认收起、范围摘要可见、底部四个页签、选中工程详情卡。
- 新建/切换工作区、筛选工程、运行脚本、清空问题、打开编辑器并关闭（有改动）逐项走查。
- `dotnet test` 全绿（747）。
