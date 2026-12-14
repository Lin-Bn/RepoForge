# 发布流程（Release）

本文档是 RepoForge 的发布清单：版本来源、发布前检查、打包、可选签名、SHA256、上传、回滚与发布相关的已知限制。

- 适用版本：**1.0.0** 及以后。
- **Tag 口径**：本次发布使用小写 `v1.0.0`；仓库历史存在大写 `V0.2.1`（早于本版本），
  不覆盖、不移动该历史 tag，也不复用其资产。发布前同时确认 `git tag --list 'v1.0.0'` 为空
  且远端无同名小写 tag。
- 版本号唯一来源：仓库根 [`Directory.Build.props`](../Directory.Build.props)。`RepoForge/RepoForge.csproj` 不再重复定义版本/产品属性。
- 变更摘要：[`CHANGELOG.md`](../CHANGELOG.md)；许可证：[`LICENSE`](../LICENSE)（专有软件，未获开源授权）。

## 0. 版本号从哪来

| 元数据 | 来源 | 当前值 |
| --- | --- | --- |
| `Version`（三段，InformationalVersion 基值） | `Directory.Build.props` | `1.0.0` |
| `AssemblyVersion` / `FileVersion`（四段，约定 `<Version>.0`） | `Directory.Build.props` | `1.0.0.0` |
| `Company` / `Authors` / `Copyright` / `Product` / `NeutralLanguage` | `Directory.Build.props` | `Jelly Jelly` / `Lin` / `Copyright © Jelly Jelly 2025` / `RepoForge` / `zh-CN` |
| `Deterministic` | `Directory.Build.props` | `true` |

程序集的 `AssemblyInformationalVersion` 由 SDK 从 `Version` 生成；本地或 CI 构建可能追加
`+<提交哈希>`（源码版本信息）。发布 tag、`AboutWindow` 展示和校验脚本都使用去掉 `+sha`
后的三段版本。

### 修改版本

1. 修改 `Directory.Build.props` 的三行：`Version`、`AssemblyVersion`、`FileVersion`
   （四段必须等于 `<Version>.0`）。
2. 在 `CHANGELOG.md` 增加对应版本小节。
3. 运行 `pwsh scripts/verify-version.ps1`，确认版本源自洽。
4. 提交到目标分支，然后创建 **annotated tag**：`git tag -a v1.0.0 -m "RepoForge 1.0.0"`。
   **tag 一旦推送就不要移动或复用**（见「回滚」）。

## 1. 发布前检查

在干净的工作区、发布分支上逐项确认：

- [ ] 工作区干净：`git status --short` 无输出（发布内容已提交，不是未提交的本地改动）。
- [ ] 版本源自洽：`pwsh scripts/verify-version.ps1 -Tag v1.0.0`。
- [ ] 构建 0 警告：`dotnet build RepoForge.slnx -c Release -warnaserror`。
- [ ] 全量测试（**本地必须包含 golden**）：`dotnet test RepoForge.slnx -c Release`。
- [ ] 对**已构建的产物**再校验一次：
      `pwsh scripts/verify-version.ps1 -Tag v1.0.0 -AssemblyPath RepoForge\bin\Release\net10.0-windows\RepoForge.dll`。
- [ ] 打包后对发布产物做冒烟：`pwsh scripts/smoke.ps1 -PublishDir artifacts\publish`
      （临时数据根启动、单实例、正常关闭）。
- [ ] 文档数字一致：readme / CHANGELOG 中的版本号与测试数与本轮实际一致。
- [ ] tag 尚未存在：`git tag --list v1.0.0` 为空；远端也没有同名 tag。
- [ ] 在干净的机器或 CI 上跑一次安装/启动冒烟（发布包能启动、单实例生效、临时数据根可用）。

### 关于 golden 测试

- Golden 基线位于 `RepoForge.Tests/Assets/golden/*.png`，`GoldenImageTests` 渲染 5 个
  关键界面并按逐像素差（≤0.5%）比较。
- **本地发布前必须跑包含 golden 的全量测试**：golden 是视觉回归的唯一守卫。
- **CI 跳过 golden**（字体与 Windows 版本相关，CI runner 与开发机渲染结果不同）：

  ```powershell
  dotnet test RepoForge.slnx -c Release --filter "FullyQualifiedName!~GoldenImageTests"
  ```

  因此「CI 绿」不等于「发布可发」——发布前仍要在本机跑全量（含 golden）。
- 基线与环境强相关（见 [已知限制](#7-已知限制)）。确认视觉变化是预期的之后，才可在有代表性的
  机器上用 `REPOFORGE_UPDATE_GOLDEN=1` 重新生成基线并提交；不要为了「让测试变绿」直接更新基线。

## 2. 打包（自包含 win-x64）

**当前发布范围**：自包含 win-x64 便携 ZIP（目录形态）。不包含 MSI/EXE 安装器、
Microsoft Store 包或自动更新器；安装器/自动更新属于单独的产品与发布通道决策，
不在本版本范围内（见第 7 节）。

自动化入口（与发布流水线一致）：

```powershell
pwsh scripts/publish.ps1 -Version 1.0.0
```

`publish.ps1` 的产物与约定：

- `artifacts\publish\`：staging 目录（自包含 win-x64、未修剪、非单文件）；
- `artifacts\RepoForge-1.0.0-win-x64.zip`：压缩包（名称为 `RepoForge-<Version>-<Runtime>.zip`）；
- `artifacts\SHA256SUMS.txt`：压缩包的 SHA256（sha256sum 兼容格式）；
- 包内附带 `readme.md`、`CHANGELOG.md`、`LICENSE`、`Docs/release.md`；缺文档默认直接失败
  （本地演练可加 `-AllowMissingDocs`，正式发布不允许）。

WPF 依赖反射/BAML 资源与同目录程序集探测，发布包**刻意保持目录形态**（`PublishTrimmed=false`、
`PublishSingleFile=false`），不要为了「只有一个 exe」改成裁剪或单文件。

### 单文件 EXE（可选分发）

如果需要真正的一个文件，可单独生成单文件自包含 EXE：

```powershell
pwsh scripts/publish-single.ps1 -Version 1.0.0
```

- 产物：`artifacts\RepoForge-1.0.0-win-x64-single.exe`（约 72～76 MB，未签名时需注意 SmartScreen）。
- 使用 `PublishSingleFile + IncludeNativeLibrariesForSelfExtract + EnableCompressionInSingleFile`；
  WPF 原生库会进 EXE，首次启动解压到临时目录，本机实测启动约 1.1s（目录版约 0.9s）。
- 外层文档（readme/CHANGELOG/LICENSE/release.md）不能塞进 EXE，仍需发布页单独提供。
- 外部插件仍放 EXE 同目录的 `plugins\`；宿主按 BaseDirectory 扫描。
- 单文件是**可选分发格式**；目录 ZIP 仍作为官方默认产物，便于诊断、替换运行库和插件。

手工等价步骤：

```powershell
dotnet publish RepoForge\RepoForge.csproj -c Release -r win-x64 --self-contained true `
  -p:DebugType=None -p:DebugSymbols=false `
  -o artifacts\publish

Copy-Item readme.md, CHANGELOG.md, LICENSE artifacts\publish\
New-Item -ItemType Directory -Force artifacts\publish\Docs | Out-Null
Copy-Item Docs\release.md artifacts\publish\Docs\

$staging = @(Get-ChildItem -LiteralPath artifacts\publish -Force | ForEach-Object FullName)
Compress-Archive -Path $staging -DestinationPath artifacts\RepoForge-1.0.0-win-x64.zip -Force
```

说明：

- 包内附带 `readme.md`、`CHANGELOG.md`、`LICENSE`，便于离线用户确认版本与授权条款。
- 发布包不应包含 `*.pdb` / `*.xml` 等调试产物（`publish.ps1` 已关闭调试符号）。
- 发布内容只来自 tag 指向的提交，不要在脏工作区打包。

## 3. 签名（可选）

默认发布包**未签名**，Windows SmartScreen 会提示「未知发布者」，这是已知限制（见第 7 节）。
持有 Authenticode 代码签名证书时：

- 自动化：`scripts/publish.ps1` 在**压缩前**检测 `REPOFORGE_SIGN_CERT_BASE64`；配置了证书就调用
  `scripts/sign.ps1` 签名 staging 里的 `RepoForge.exe`，未配置则明确打印 skipped。
  证书与密码通过环境变量传入，不写进仓库或日志：
  `REPOFORGE_SIGN_CERT_BASE64`（.pfx 的 base64，必需）、`REPOFORGE_SIGN_CERT_PASSWORD`（可选）。
- 手工：

  ```powershell
  pwsh scripts/sign.ps1 -Path artifacts\publish\RepoForge.exe
  # 或直接调用 signtool（与脚本相同的参数）
  signtool sign /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 `
    artifacts\publish\RepoForge.exe
  ```

要求：

- 先签名、再压缩、最后计算 SHA256；签名会改变文件字节。
- 证书已配置但签名失败时 `publish.ps1` 会以非 0 退出，不允许「悄悄发未签名包」。
- 使用 RFC 3161 时间戳服务，证书过期后签名仍然有效。
- 签名后重新启动一次发布包做可见性冒烟（签名不应改变运行时行为）。

## 4. 计算 SHA256

```powershell
$zip = 'artifacts\RepoForge-1.0.0-win-x64.zip'
$hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
"$hash  $(Split-Path -Leaf $zip)" | Set-Content -LiteralPath 'artifacts\SHA256SUMS.txt' -Encoding ascii
Get-Content artifacts\SHA256SUMS.txt
```

- `publish.ps1` 会自动写出 `artifacts\SHA256SUMS.txt`（小写 hash + 两个空格 + 文件名，
  与 `sha256sum -c` 兼容）；手工打包时按上面的命令生成。
- 校验和与 zip 一起上传；`.zip` 与 `SHA256SUMS.txt` 必须来自**同一次**打包（先签名、后算哈希）。
- 用户侧校验：`Get-FileHash .\RepoForge-1.0.0-win-x64.zip -Algorithm SHA256`，或
  `certutil -hashfile .\RepoForge-1.0.0-win-x64.zip SHA256`。

## 5. 上传

自动（推荐）：推送 tag 触发 release 流水线（`.github/workflows/release.yml`），由它完成
版本校验、测试、打包、校验和与 GitHub Release 资产上传。

手工等价：

```powershell
gh release create v1.0.0 `
  artifacts\RepoForge-1.0.0-win-x64.zip `
  artifacts\SHA256SUMS.txt `
  --title "RepoForge 1.0.0" `
  --notes-file CHANGELOG.md
```

上传后检查：

- [ ] tag、Release 标题、资产名与 `Directory.Build.props` 的版本一致。
- [ ] 下载 zip 后 SHA256 与 `SHA256SUMS.txt` 一致。
- [ ] 解压后的 EXE 能启动；「关于」窗口显示的版本为 `1.0.0`（不含 `+sha`）。

## 6. 回滚

原则：**已发布的 tag 与资产不覆盖、不移动、不重算哈希**；撤回通过「标记 + 重新发布上一版本」
完成，修复后发新的 patch 版本。

1. 在 Release 页面把问题版本标为 pre-release（或在说明顶部写明撤回原因），必要时 `gh release edit v1.0.0 --prerelease`。
2. 找到上一稳定 tag：

   ```powershell
   git tag --sort=-v:refname | Select-Object -First 5
   git describe --tags --abbrev=0 'v1.0.0^'
   ```

3. 用上一版本已发布的资产回填（下载后重新上传到问题 Release，或引导用户去上一版本）：

   ```powershell
   gh release download v<上一版本> -D artifacts\rollback
   ```

4. 若问题来自代码：在发布分支 `git revert <发布提交>`，修复并发布新的 patch（例如 `1.0.0`），
   **不要复用** `v1.0.0` 的 tag 或资产。
5. 更新 `CHANGELOG.md`：写明撤回原因、受影响的版本范围和建议版本。

## 7. 已知限制

发布与验证相关的限制（功能缺陷清单见 `Docs/known-issues.md`）：

1. **Golden 基线绑定字体与机器**：像素基线由「生成它的机器 + Windows 字体版本」决定。
   同一台机器重复运行稳定，同一台机器换 Windows 用户可复用（展示路径固定、不含用户名/`%TEMP%`）；
   换机器或系统字体更新后可能出现超过 0.5% 的像素差。处理方式是先人工确认视觉差异，再在有代表性
   的机器上重新生成基线，而不是无条件更新。
2. **`C:\RepoForgeGolden` 固定路径**：`GoldenImageTests` 在 `C:\RepoForgeGolden` 下创建真实工程文件，
   以保证工程展示路径固定且不含用户目录信息。需要当前用户能在 `C:\` 根创建目录
   （默认 Windows 安装对 `Authenticated Users` 授予 `CreateDirectories`）；组策略/受控机器不允许时
   golden 测试会失败——CI 因此跳过 golden，本地仍应执行。
3. **系统通知受 OS 限制**：托盘通知（WinForms `NotifyIcon` 气泡）依赖 `explorer.exe` 与 Windows
   通知设置；专注助手、关闭通知、无托盘环境或服务会话下可能不显示，也不保证送达。通知默认关闭，
   不能作为关键结果（成功/失败）的唯一反馈——任务栏状态与运行历史才是权威记录。
4. **单实例按登录会话生效**：同一 Windows 登录会话只允许一个 RepoForge；不同会话（RDP、快速用户切换）
   可各运行一个，可能同时写不同工作区。第二实例通过命名管道激活第一实例；管道未就绪或旧版本没有
   激活管道时回退为「已在运行」提示。
5. **未签名包的 SmartScreen 提示**：不配置代码签名证书时，Windows 会提示未知发布者；这是预期行为，
   不是包损坏。需要消除提示请按第 3 节签名。
6. **仅支持 Windows 桌面**：目标框架 `net10.0-windows`（WPF），发布包不支持 Linux / macOS。
7. **单文件 EXE 的额外代价**：首次启动解压原生库、体积约 72～76 MB、杀毒/SmartScreen 对单文件更敏感；
   且不能把外部文档塞进同一个 EXE。需要排障时优先使用目录 ZIP。

## 8. 发布后记录

- [ ] 在 `CHANGELOG.md` 保留该版本的最终条目（发布日期、变更）。
- [ ] 记录发布提交、tag、zip 的 SHA256 与（如签名）证书指纹。
- [ ] 若发布过程中发现清单缺项，先更新本文档再发下一个版本。
