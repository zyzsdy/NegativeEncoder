# 工具库管理

## 已确认的产品规则

工具库独立安装，不使用系统已有的编码工具、Python、Python 用户包或 VS 插件。
默认使用本地用户数据目录下的 `NegativeEncoder/Libs`。Windows 基目录为 `%LOCALAPPDATA%`，macOS 为 `~/Library/Application Support`，Linux 为 `$XDG_DATA_HOME`（未设置有效绝对路径时使用 `~/.local/share`）。
已保存的自定义路径优先。切换路径时保留原目录及其内容。路径区域始终解释这一行为。

启动时，如果当前工具库目录中没有可识别的工具，程序会询问是否立即下载工具库。
选择“是”打开工具库管理窗口，选择“否”或按 Esc 关闭本次提示。选择“不再弹出”后，程序会在以后的启动中跳过这项检查。

从工具库管理面板点击“打开设置”，或选择“文件 → 设置”，即可配置代理服务器。
支持无需认证的 HTTP 和 SOCKS5 代理。点击“保存设置”后，后续程序更新检查、工具库版本检查和下载均使用该配置。
留空并保存可恢复系统网络设置。无效输入或保存失败时保留原配置，代理连接失败会报告错误。

全局设置沿用应用配置目录中的 `NegativeEncoder/network.json`，兼容已有代理配置，独立于工具库保存位置。

硬件检测是建议，不是安装门槛。缺少适配 OS、CPU 架构、最低系统版本或 ABI 的
二进制发行包时禁用安装。无法检测和未检测到硬件是不同状态。

FFmpeg 只追踪官方最新稳定版。硬件编码器按 GitHub 的发布顺序选择首个非草稿版本，
包括预发布版，界面会标明预发布状态。两者均排除源码和 AviUtl 插件。
Python 是 VapourSynth 的依赖，分行展示、联动管理。推荐 VS 插件使用固定兼容组合，
不跟随上游最新版自动变化。手工插件不升级、不覆盖、不删除。

安装采用新目录准备、校验、实际运行检查、最后切换清单的流程。失败和取消保留原环境，
详细诊断对用户可见。系统驱动、系统框架、C/C++ 运行库是运行前提，不由管理器安装。
不源码编译。macOS 首套推荐 VS 组合以 15+ 为目标。

## 工具版本清单

打开工具库或手动刷新时，客户端只请求一次 [tools.json](https://raw.githubusercontent.com/zyzsdy/NegativeEncoder/updates/tools.json)。
清单按工具和平台列出版本、预发布标记、来源、下载地址、文件名及 SHA-256。
安装时直接下载上游发行包并核对摘要。固定版本的 havsfunc、mvsfunc、adjust 使用
`codeload.github.com` 的 `legacy.zip` 直链，保留压缩包和内部文件两层校验。

[Publish tool catalog](.github/workflows/tool-catalog.yml) 每天在 UTC 00:17、06:17、12:17、18:17
启动，使用 Actions 内置的 `GITHUB_TOKEN` 查询 GitHub 发行信息。工作流、生成脚本或其测试
进入 `main` 时也会触发，可在 Actions 页面手动运行。首次成功时创建独立的 `updates` 分支，
后续只向该分支提交 `tools.json`。工作流需要对该分支有写入权限。

生成器用 `null` 标记尚未发布的工具或缺少构建的平台，不会选用更早的版本。
请求失败、发行包匹配不唯一或缺少可靠校验值时，工作流失败，上一份清单保持不变。
客户端拒绝超过 24 小时或比本机时间超前 1 小时以上的清单。遇到时间错误时，
先核对系统时钟，再检查最近的工作流运行记录。清单检查失败不影响已安装的工具。

在仓库根目录可运行以下命令验证生成器。第二条会访问上游，未设置 `GITHUB_TOKEN` 时使用匿名请求。

```sh
python3 -m unittest discover -s scripts -p test_tool_catalog.py
python3 scripts/generate_tool_catalog.py
```

## 发行来源

| 组件 | 来源及资源规则 | 限制 |
|---|---|---|
| FFmpeg Windows x64 | GyanD/codexffmpeg，数字稳定 tag 的 full_build.zip | 与 FFmpeg 官方最新稳定版本核对，不选 nightly |
| FFmpeg macOS/Linux x64、ARM64 | Martin Riedl 的 release ZIP 和 SHA256 | 选择 release，不选 snapshot；保留独立 ffmpeg/ffprobe |
| NVEnc | rigaya/NVEnc，`NVEncC_*_x64.7z`、Linux amd64.deb | Windows/Linux x64，Linux 包可能还需要发行版原生库 |
| QSVEnc | rigaya/QSVEnc，`QSVEncC_*_x64.7z`、Linux amd64.deb | Windows/Linux x64 |
| VCEEnc | rigaya/VCEEnc，`VCEEncC_*_x64.7z`、Linux amd64.deb | Windows/Linux x64 |
| VTEnc | zyzsdy/VTEnc，`vtenc-*-macos-arm64.zip` | macOS ARM64 |
| Python | astral-sh/python-build-standalone，CPython 3.13 普通 GIL install_only_stripped | 按平台锁定 URL 和 SHA256，不使用宿主 Python |
| VapourSynth | PyPI 官方 VapourSynth wheel | 固定兼容版本，检查 Python ABI 和系统最低版本 |
| VS 插件 | 上游 PyPI wheel、VSRepo 记录的上游/社区构建 | 锁定版本及 SHA256，逐功能执行 smoke probe |

FFmpeg 官方只提供源码；Windows 构建源由官方下载页列出。macOS/Linux 使用有稳定
release 通道和校验值的静态构建，避免把发行分支的每日构建称为稳定版本。
deb 只在 Libs 中解包，不执行维护脚本、不调用 sudo/dpkg、不修改系统。
动态库或驱动缺失必须报告，不能借用 PATH 中其他编码器伪装成功。

## 推荐功能组

基础：L-SMASH-Works、VIVTC、Subtext、Bwdif。QTGMC：havsfunc r33、mvsfunc、adjust、
MVTools、Miscfilters、RGVS、fmtconv、ZNEDI3/权重、EEDI3m（r33 初始化时即访问）。
Windows 字幕兼容：xy-VSFilter、VSFilterMod。旧 Yadif：Yadifmod、NNEDI3CL，需 OpenCL。

生成器按当前环境实际通过探测的能力启用选项，明确区分字幕和反交错算法。
失效选项阻止重新生成并保留原脚本；没有静默算法替换。QTGMC 不直接升级到已移除
旧接口的 havsfunc 新版。更换实现需独立验证。

## 范围

Avalonia 工具库管理已连接脚本生成器与编码任务执行。卸载、任意插件市场、
历史版本 UI、系统驱动安装不在当前范围。旧 WPF 项目已移除。

## 来源

- https://ffmpeg.org/download.html
- https://github.com/GyanD/codexffmpeg/releases
- https://ffmpeg.martin-riedl.de/
- https://github.com/rigaya/NVEnc/releases
- https://github.com/rigaya/QSVEnc/releases
- https://github.com/rigaya/VCEEnc/releases
- https://github.com/zyzsdy/VTEnc
- https://github.com/astral-sh/python-build-standalone
- https://pypi.org/project/VapourSynth/
- https://github.com/vapoursynth/vsrepo
- https://github.com/Stefan-Olt/vs-plugin-build

## 支持矩阵与维护

| 组合 | Windows x64 | macOS ARM64（15+） | Linux x64（glibc 2.28+） | Linux ARM64（glibc 2.28+） |
|---|---|---|---|---|
| Python / VS | 有包 | 有包；ARM64 已实测 | 有包 | 有包 |
| 基础处理 | 有包 | 已实测 ARM64 | 有包 | 有包 |
| QTGMC | 有包 | 已实测 ARM64 | 有包 | 缺少配套二进制，禁用 |
| xy-VSFilter / VSFilterMod | 有包 | 禁用 | 禁用 | 禁用 |
| Yadifmod / NNEDI3CL | 有包；需要 OpenCL | 禁用 | 禁用 | 禁用 |

“有包”仅表示已锁定匹配资产，并不等同于该平台已执行测试。每次安装均执行真实
取帧验证，失败不启用。固定组合标识 `2026-11-18.1`，具体 URL、版本、SHA256
及逐文件映射见 `NegativeEncoder.Desktop/ToolLibrary/runtime-catalog.json`。
fmtconv 使用 VSRepo 记录的独立构建；其 PyPI r31 仅有 Windows wheel。

`library.json` 记录活动版本，`.managed/<组件>/<generation>` 保存各代组件，
`.downloads/<SHA256>` 缓存经过校验的包。安装验证通过并原子切换清单后，自动删除本次安装
使用的下载包及其空缓存目录，并清理所有组件中未被清单引用的旧代（仅限管理器生成的 GUID 目录）。
安装失败或取消时只清理
本次准备目录和未完成的下载文件，保留原活动版本及经过校验的下载缓存。
清理保护清单中的目录、可执行文件及活动环境链接引用的文件；不会清理手工目录。
安装、清理共用排他锁；工具检测和使用方通过 `AcquireUsageLease()` 持有共享锁，
从解析工具路径直到进程退出，防止其他实例在使用期间切换或删除版本。
“帮助 → 启动工具包命令行”按打开时的活动版本和手工工具生成 PATH。已安装 VapourSynth 时，该终端也使用对应版本的私有运行时配置。
手工启动的工具（含工具包命令行中的工具）使用打开时的目录。请在它们退出后执行安装或清理，升级或切换工具库后重新打开终端。
清理失败会报告目录与错误；若新版本已经启用，不会回滚或删除它。
在“工具库管理”中点击“清理工具库”，核对当前生效的路径后确认，即可移除闲置的受管旧版本，以及 `.downloads/<SHA256>` 中遗留的安装包。操作日志列出删除的版本目录和安装包路径。也可通过命令行清理并重新检测活动环境：

```sh
dotnet run --project scripts/ToolLibrary.Verify -- /absolute/path/to/Libs cleanup
```

自定义插件使用 `vapoursynth/user-plugins`，脚本使用 `vapoursynth/user-scripts`；
升级也保留旧代中不在受管理文件清单内的手工文件，与推荐包冲突时中止。
普通工具可识别 Libs 根目录、组件名目录、组件 ID 目录及其 bin 子目录内的二进制；
不扫描 PATH。VS 必须使用此管理器创建的独立环境，旧版环境应先备份再自行整理插件。

维护者更新固定版本后运行 `python3 scripts/refresh-vs-catalog.py`，审查清单差异，
再在目标机器明确执行以下验证（会下载并在指定目录安装）：

```sh
dotnet run --project scripts/ToolLibrary.Verify -- /absolute/test/Libs runtime basic qtgmc
dotnet run --project scripts/ToolLibrary.Verify -- /absolute/test/Libs ffmpeg
dotnet run --project scripts/ToolLibrary.Verify -- /absolute/test/Libs probe
dotnet run --project scripts/ToolLibrary.Verify -- /absolute/test/Libs generated
```

常规开发只运行相关测试，不隐式安装外部组件：

```sh
dotnet test NegativeEncoder.Desktop.Tests --filter 'FullyQualifiedName~ToolLibraryTests|FullyQualifiedName~VapourSynthTests'
```

本次 macOS ARM64 已验证独立环境首次安装、重复升级、手工脚本保留、原生 vspipe、
全部基础功能及 QTGMC 取帧，以及 FFmpeg 9.0.2 和 ffprobe。Windows/Linux 的真实
运行尚未在本机验证，不将构建/清单检查等同于运行验证。

Windows 编码器安装使用顺序读取方式解压 solid 7z，避免对每个文件重复解码整个压缩块。
NVEnc 9.41 发行包实际使用 256 MiB LZMA2 字典；`SafeArchive` 首次使用时将 LZMA/LZMA2
上限统一设为 256 MiB，保留有限上限及路径/链接检查，不在每次解压时修改全局配置。
此设置对应 [SharpCompress 的进程级字典限制](https://github.com/adamhathcock/sharpcompress/blob/0.50.9/src/SharpCompress/Common/DictionarySizeLimits.cs)。
