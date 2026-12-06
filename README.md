# Vibrantbit Launcher

一个 Minecraft 启动器。界面跑在自己写的 UI 框架上 —— 布局、绘制、文本、输入、窗口后端全部自研，
不依赖 Avalonia / WPF / WinUI，只用 SkiaSharp 画像素，Windows 走 Win32、Linux 走 X11。

![设置页](docs/preview-settings-glass-card.png)

## 特性

- **自研界面框架**：`VibrantUI/` 里两个工程 —— `Vibrant.UI`（元素树、布局、渲染、文本整形、
  输入分发、窗口后端）和 `Vibrant.UI.Fluent`（Fluent 风格控件：导航项、卡片、分区、提示条）。
  XAML 只是「结构描述」，运行期解析，不做代码生成。
- **液态磨砂玻璃**：标题栏、侧栏、浮层、卡片真的去回读背后像素再糊一层 —— 壁纸的颜色会透上来，
  上沿一道亮边、底下压一层很淡的投影。老机器可以用 `VBL_GLASS=0` 关掉。
- **四种加载器**：Forge / Fabric / NeoForge / Quilt，安装、修复、换版本都在一个页面里。
- **Modrinth 模组中心**：搜索、详情、依赖体检、一键装。体检会联网核对前置（jar 里的 `depends`
  不等于下载页上标的 required，很多模组只在页面上写前置）。
- **CurseForge 支持**：下载中心切来源就能搜 CurseForge 的模组、整合包、资源包与光影，
  装整合包时会自动把包里的模组下齐。密钥在构建时注入（`-p:CurseForgeApiKey=...`），
  **不进源码** —— 仓库是公开的，源码里出现密钥就等于公开密钥。发布流程从
  GitHub Actions 的 `CURSEFORGE_API_KEY` secret 传进来；自己构建时命令行给参数，
  或运行前设环境变量 `VBL_CF_KEY`。没注入时 CurseForge 功能会明确提示，
  Modrinth 完全不受影响。
- **内置联机**：EasyTier 组虚拟局域网，房间码分享，自动把 `servers.dat` 改好。
- **崩溃修复 / 日志分析**：启动失败直接给结论，不用自己去翻 latest.log。
- **完整多语言**：中文 / English 逐条对照，切换即时生效。

## 平台

| 平台 | 架构 | 包 |
| --- | --- | --- |
| Windows | x64 | `VibrantbitLauncher-win-x64.zip` |
| Linux | x64 | `VibrantbitLauncher-linux-x64.tar.gz` |
| Linux | arm64 | `VibrantbitLauncher-linux-arm64.tar.gz` |
| macOS | arm64（Apple 芯片） | `VibrantbitLauncher-osx-arm64.tar.gz` |
| macOS | x64（Intel） | `VibrantbitLauncher-osx-x64.tar.gz` |

发布包是**框架依赖**的单文件：机器上要有 .NET 10 运行时（不是 SDK），程序本身只有一个可执行文件。
Linux 包的目录里带一份 `README.txt`，讲清楚装运行时、补执行位和常见问题；
macOS 包里是一个 `VibrantbitLauncher.app` 加 `install.command` 和 `README.txt`，
由 CI 在 macOS runner 上做好 ad-hoc 签名再压缩。

## 从源码构建

需要 .NET 10 SDK。

```bash
# 运行（开发）
dotnet run --project VibrantbitLauncher/VibrantbitLauncher.csproj

# 发布单文件（以 win-x64 为例）
dotnet publish VibrantbitLauncher/VibrantbitLauncher.csproj \
  -c Release -r win-x64 -o out/win-x64
```

产物是 `out/win-x64/VibrantbitLauncher.exe` 一个文件，加上 `.NET 10 桌面运行时`就能跑。

> 界面资源（字体、壁纸、图标）在 csproj 里打进 `payload.bin`（Brotli 压缩后内嵌），
> 所以发布目录里只有一个 exe。第一次构建会慢一点，之后只改 `.cs` 不会重新打包载荷。

## 发布流程

推送 `v*` 标签就会触发 `.github/workflows/release.yml`：

```bash
git tag v1.0.15.0
git push origin v1.0.15.0
```

五个目标并行构建 → 汇总 → 重算 `SHA256SUMS.txt` → 创建 GitHub Release，
正文取 `CHANGELOG.md` 全文。版本号以标签为准，同时会覆盖编译进程序集的 `<Version>`。

## 目录

```
VibrantUI/
  Vibrant.UI/          自研界面框架：Element / 布局 / 渲染 / 文本 / 输入 / 平台后端 / 玻璃材质
  Vibrant.UI.Fluent/   Fluent 风格控件层
VibrantbitLauncher/    启动器本体
  Core/                游戏安装、下载、Java、联机、崩溃分析、载荷解包
  Ui/                  外壳、页面、主题上色
  ViewModels/          各页面的数据与命令
  Assets/              字体、壁纸、图标（打进载荷）
  tools/PayloadPacker/ 载荷打包工具（独立小工程，不进发布）
docs/                  预览图、Linux 包说明模板、框架蓝图
```

## 排障开关

| 环境变量 | 作用 |
| --- | --- |
| `VBL_GLASS=0` | 关掉液态玻璃，退回纯色面板（老机器 / 掉帧时用） |
| `VBL_FONT=builtin` | 强制用包内字体（系统缺中文字体时排障用） |
| `VBL_FONT=system` | 强制用系统字体 |
| `VUI_HEADLESS=1` + `VBL_PNG=<目录>` + `VBL_PAGES=settings` | 离屏渲染成 PNG，不弹窗 |

## 许可

AGPL-3.0-only，见 [LICENSE.txt](LICENSE.txt)。
