# VibrantbitLauncher 启动器框架蓝图

> 版本：蓝图 v1 · 2026-11-29
> 范围：用自研跨平台框架 **Vibrant.UI**（C# / .NET 10 / SkiaSharp 3.119.x 渲染）替换现有 Avalonia 12 界面层；
> 其余能力（下载、启动、账户、联机、设置、多语言……）全部沿用老启动器已有资源。
> 本文回答两件事：**哪些要自己写**、**老启动器的每一样东西搬到哪、用在哪**。

---

## 0. 一页结论

| 问题 | 结论 |
|---|---|
| 自己写什么 | 只写**界面框架**四层：平台窗口层（Win32 / X11 / AppKit）、渲染与布局核心、Fluent 控件库、启动器外壳。其余一行不重写。 |
| 老启动器留下什么 | `Services`（2.45 万行）、`Models`、大部分 `Helpers`、全部英文词表、`ViewModels` 的业务部分、全部图片 / 字体 / 图标 / 许可证文件。 |
| 淘汰什么 | Avalonia 12.1.4 全家（含 FluentAvaloniaUI、Xaml.Loader）、17,242 行 `Views/*.axaml`、`Styles/*.axaml` 模板写法、转换器写法。 |
| 现在到哪了 | 框架已在仓库里跑通：`VibrantUI/Vibrant.UI`（约 1.2 万行，41 项控件体检通过）+ `VibrantUI/Vibrant.UI.Fluent` + 外壳工程 `VibrantbitLauncher.Vibrant`（标题栏 / 侧栏 / 启动页已用新 XAML 重写，其余五页是占位）。Windows 单文件产物 **5~6 MB**（Avalonia 版 28.6 MB）。 |
| 还差什么 | 框架缺口 14 项（§6）、把无界面依赖的业务代码抽成 `Core` 类库（§5.3）、其余页面逐页迁移（§8）。 |
| 路线 | **框架长齐 → 抽 Core → 外壳接业务 → 逐页迁移 → 最后才删 Avalonia**。中间两套界面并存，互不引用。 |

---

## 1. 现状盘点

### 1.1 老启动器（Avalonia 版 1.0.37.1）各部分处置

| 目录 | 行数 | 与 Avalonia 的耦合 | 处置 |
|---|---:|---|---|
| `Services/` | 24,539 | 轻：`SettingsService`、`NotificationService`、`DialogService`、`InlineHost`、`NavigationService` 等少数文件碰界面类型 | **留下**，拆掉少数文件的界面依赖后进 `Core` |
| `Views/` | 17,242 | 全部是 Avalonia XAML（21 个页面 + 15 个窗口） | **淘汰**，用 Vibrant.UI 的 XAML 重写 |
| `ViewModels/` | 10,332 | 中：11 个文件里 8 个引用 Avalonia，集中在 `RunPage` / `MainWindow` / `AccountPage` 三个（各 11~15 处） | **留下**，把弹窗 / 窗口调用换成接口后进 `Core` |
| `Helpers/` | 6,974 | 混：动效类（`AnimationHelper`、`FluidPageTransition` 等）全是 Avalonia；`JavaHelper`、`Nbt`、`RoomCode`、`DownloadSources` 等与界面无关 | **拆**：与界面无关的进 `Core`，动效类淘汰 |
| `Localization/` | 2,953 | 词表（9 个文件约 2,400 行）零耦合；`Localize.cs` 524 行里 14 处耦合 | **词表原样留下**；挂钩部分重写 |
| `Styles/` | 1,607 | 全部是 Avalonia 样式 | **淘汰**，设计 token 搬进 `Theme.cs`，模板逻辑搬进控件绘制 |
| `Controls/` | 1,043 | 4 个自定义控件 | `PageHeader` / `SettingRow` / `TitleBar` 已在新框架重做；`InlineHostOverlay` 待做 |
| `Models/` | 869 | 轻：`AccentPreset` 8 处、`SettingSearchHit` / `LogEntry` 各 1 处 | **留下**，去掉brush 类型 |
| `Converters/` | 65 | 全部是 Avalonia 转换器 | **淘汰**，改用 ViewModel 计算属性或框架内置转换 |

统计口径：`Services + Helpers + Models + Localization` 共 114 个 `.cs` 文件，其中 **72 个完全不引用 Avalonia**，42 个有引用（多数只有 1~6 处）。

### 1.2 新框架已有能力（截至 2026-11-29）

| 层 | 位置 | 已有内容 |
|---|---|---|
| 平台窗口层 | `Vibrant.UI/Platform/` | `Win32Backend`（1160 行，已实机验证）、`X11Backend`、`MacBackend`、`HeadlessBackend`（离屏出图 / 自动化）、`BackendFactory` |
| 渲染与布局核心 | `Vibrant.UI/` | `Element`（测量 / 排布 / 绘制 / 命中 / 焦点 / 帧驱动 `Tick`）、`RenderContext`、`TextLayout` + `Fonts`、`Geometry`、`Input`、`Theme`、`Xaml/`（解析器 + `{Binding}`，支持 `INotifyPropertyChanged`）、`Overlay` / `Dialog` / `Popup` |
| Fluent 控件库 | `Vibrant.UI.Fluent/` + `Vibrant.UI/Controls/` | 41 项：TextBlock、Border、Image、Icon、Button（4 种 Kind）、IconButton、CaptionButton、Card、Chip、StackPanel、DockPanel、Grid、WrapPanel、Canvas、UniformGrid、CheckBox、RadioButton、Slider、ProgressBar、ToggleSwitch、TextBox / PasswordBox、ListView、ComboBox、NavItem、PageHeader、SettingRow、InfoBar、TitleBar、ScrollViewer、Menu、Popup |
| 启动器外壳 | `VibrantbitLauncher.Vibrant/` | `Ui/MainWindow.xaml`（标题栏 44 + 侧栏 184/48 + 页面宿主）、`Ui/Pages/Launch.xaml`、`ShellController`、`SkiaNative`（native 库压缩内嵌 + 自解压） |

---

## 2. 目标架构

```
┌──────────────────────────────────────────────────────────────────────┐
│  启动器外壳  VibrantbitLauncher（现名 VibrantbitLauncher.Vibrant）     │
│  Ui/MainWindow.xaml · Ui/Pages/*.xaml · Ui/Dialogs/*.xaml             │
│  ShellController · Program.cs（启动链） · SkiaNative · Assets/        │
├──────────────────────────────────────────────────────────────────────┤
│  业务层（老启动器资源，原样沿用）  VibrantbitLauncher.Core              │
│  Services · Models · ViewModels · Localization 词表 · 界面无关 Helpers │
│  第三方：MinecraftLaunch · CommunityToolkit.Mvvm · Serilog ·          │
│          Microsoft.Extensions.Hosting/DI · Downloader                 │
├──────────────────────────────────────────────────────────────────────┤
│  控件库  Vibrant.UI.Fluent（自己写）                                   │
│  Fluent 配色的 41+ 控件 · ScrollViewer · Shell 模板 · 图标字形 Glyphs  │
├──────────────────────────────────────────────────────────────────────┤
│  渲染与布局核心  Vibrant.UI（自己写）                                   │
│  Element 布局系统 · RenderContext(SkiaSharp 3.x) · TextLayout/Fonts   │
│  输入路由与焦点 · 动效(Motion) · Theme(token) · XAML 解析器 · 绑定     │
├──────────────────────────────────────────────────────────────────────┤
│  平台窗口层  Vibrant.UI.Platform（自己写）                              │
│  Win32（P/Invoke + DIB + BitBlt）· X11 · AppKit · Headless            │
│  平台服务：剪贴板 · 光标 · IME 定位 · 文件对话框 · 托盘 · 热键 · 拖放    │
└──────────────────────────────────────────────────────────────────────┘
```

分层铁律：

1. `Vibrant.UI` 与 `Vibrant.UI.Fluent` **不得出现任何启动器概念**（不引用 `MinecraftLaunch`、不认识 settings.json）。
2. `Core` **不得引用任何界面框架**（不引用 Avalonia，也不引用 Vibrant.UI）；需要弹窗时只依赖自己定义的接口（`IDialogService`、`IFilePickerService`）。
3. 界面层只做三件事：摆界面、把事件转给 ViewModel / Service、把结果显示出来。
4. 过渡期两个界面工程并存：`VibrantbitLauncher.Avalonia`（老，冻结只修 bug）与 `VibrantbitLauncher.Vibrant`（新）。主工程已显式排掉 `VibrantUI/**` 与 `VibrantbitLauncher.Vibrant/**`，不会再把源码重复编译。

---

## 3. 目标工程结构

```
VibrantbitLauncher.Avalonia.slnx
├─ VibrantUI/
│  ├─ Vibrant.UI/                  框架核心 + 基础控件（net10.0，SkiaSharp 3.119.x）
│  └─ Vibrant.UI.Fluent/          Fluent 外观层
├─ VibrantbitLauncher.Core/        【新建】业务层类库，无界面依赖
│  ├─ Services/ Models/ ViewModels/ Localization/
│  └─ Helpers/（仅界面无关那部分）
├─ VibrantbitLauncher/             新启动器（由 VibrantbitLauncher.Vibrant 改名）
│  ├─ Program.cs                   启动链（§7.1）
│  ├─ SkiaNative.cs                native 库自解压
│  ├─ Ui/MainWindow.xaml
│  ├─ Ui/Pages/*.xaml              逐页迁移的产物
│  ├─ Ui/Dialogs/*.xaml            由老窗口改成的内嵌浮层
│  ├─ Assets/                      从老工程搬入（§4.2）
│  ├─ Native/<rid>/libSkiaSharp*.deflate   每个 RID 一份压缩内嵌
│  ├─ app.manifest                 沿用
│  └─ VibrantbitLauncher.csproj
└─ VibrantbitLauncher.Avalonia/    老工程：迁完后整体归档，不删历史
```

---

## 4. 老启动器资源去向总表

> 「方式」列：**原样** = 文件一字不改直接复用；**移植** = 逻辑保留、换 API 重写外壳；**重写** = 只保留设计意图；**淘汰** = 不再需要。

### 4.1 代码资源

| 资源 | 老位置 | 新位置 | 方式 | 用在哪 |
|---|---|---|---|---|
| 下载引擎 | `Services/Download/*`、`DownloadTaskService` | `Core/Services` | 原样 | 下载中心、下载任务页、整合包安装、资源修复 |
| 版本与加载器安装 | `VanillaDownloader`、`FabricDownloader`、`LoaderInstaller`、`ModpackInstaller*`、`ModpackInstallCoordinator` | `Core/Services` | 原样 | 安装页、下载中心 |
| 模组与整合包 | `ModrinthApi`、`ModrinthSearchService`、`ModMetadataReader`、`ModDependencyResolver`、`LoadoutShareService`、`InstancePackExporter` | `Core/Services` | 原样 | 模组页、配装码、实例导出 |
| 启动链路 | `GameSessionService`、`JavaRuntimeService`、`Helpers/JavaHelper`、`JavaRequirement`、`InstanceIntegrityChecker`、`AssetRepairService`、`CrashRepairService` | `Core` | 原样 | 启动页「启动游戏」、启动前自动装 Java、体检 |
| 账户与皮肤 | `AccountRestorer`、`SkinService`、`TranslateService` | `Core/Services` | 原样 | 账户页、皮肤管理 |
| 联机 | `LanRoomBridge`、`LanModInstaller`、`EasyTierService`、`PublicRelayResolver`、`ServerListService` | `Core/Services` | 原样 | 多人页、房间中继 |
| 工具 | `ToolboxService`、`SaveBackupService`、`DiskUsageService`、`FolderLinkService`、`SpeedTestService`、`NetworkDiagnostics`、`MinecraftVersionCache`、`MojangNewsHelper` | `Core/Services` | 原样 | 工具箱窗口、设置页、新闻 |
| 更新 | `UpdateService`、`UpdateInstaller` | `Core/Services` | 原样 | 启动时检查更新、更新窗口 |
| 日志 | `LogService` + `Serilog`（88 个文件在用） | `Core/Services` | 原样 | 全局 |
| 数据模型 | `Models/` 13 个文件 | `Core/Models` | 原样（`AccentPreset` 去 brush） | 全局 |
| 英文词表 | `Localization/Translations/*.cs`（`UiShell` 165 行、`UiSettings` 348、`UiTools` 287、`UiMessages1~4` 280/334/382/420、`UiNetwork` 105、`UiUpdate` 73） | `Core/Localization` | **原样** | 所有界面文案的中 → 英对照，键仍是中文原文 |
| 翻译挂钩 | `Localization/Localize.cs` | 框架 `Vibrant.UI` 加文本钩子 + `Core` 保留 `Localize.T` 与 `Changed` | 移植 | XAML 里继续只写中文；`ToolTip` 只写中文原文 |
| 服务容器 | `Services/AppServices.cs`（`Microsoft.Extensions.Hosting` + DI） | `Core/Services` | 移植（去掉 4 处界面类型） | 启动时装配全部服务 |
| 设置存取 | `Services/SettingsService.cs`（1340 行） | 数据部分进 `Core`；应用主题 / 强调色 / 字体的部分进外壳 `ThemeApplier` | **拆** | 设置页读写；`ApplyTheme` / `ApplyAccentCore` / `ApplyTypography` 改为写 `Theme` |
| 导航 | `NavigationService`、`AppNavigation`、`ContentControlNavigationHost`、`INavigationService` | 外壳 `ShellController` | 重写 | 侧栏切页、向导接管导航、内嵌子页返回栈 |
| 对话框 | `DialogService`、`IDialogService` | 接口留 `Core`；实现用框架 `Dialog` / `Overlay` / `InfoBar` | 移植 | 确认框、输入框、提示条 |
| 通知 | `NotificationService`（6 处耦合） | 外壳，基于 `InfoBar` / `Overlay` | 重写 | 轻提示 |
| 文件选择 | `IFilePickerService` | 接口留 `Core`；实现进 `Vibrant.UI.Platform` | 移植 | 选择 Java、游戏目录、导入文件 |
| 图片加载 | `Helpers/RemoteImageLoader`、`Converters/SkinPathToImageConverter`、`Helpers/RgbaBitmap` | 外壳图片服务 + 框架 `Image` | 移植 | 头像、皮肤、新闻封面、Modrinth 封面 |
| 托盘 | `Helpers/TrayIconHost` | `Vibrant.UI.Platform` 的 `ITrayIcon` | 移植 | 关窗最小化到托盘、托盘菜单（菜单要自己翻译） |
| 全局热键 | `Helpers/GlobalHotkey` | `Vibrant.UI.Platform` 的 `IHotkeyService` | 移植 | 游戏中呼出快捷功能 |
| 单实例 | `Helpers/SingleInstanceGuard` | 外壳 `Program.cs` | 原样 | 第二实例把已有窗口调到前台后退出 |
| 启动诊断 | `Helpers/StartupTrace`、`StartupFailureReporter`、`AppEnvironment` | 外壳 `Program.cs` | 原样（去掉「自动降级软件渲染」分支） | 启动轨迹、崩溃上报 |
| 动效 | `Helpers/AnimationHelper`、`MotionSettings`、`MotionLoops`、`ListMotion`、`FluidPageTransition`、`PageTransitionHelper`、`WindowMotion`、`WindowSizing`、`TransformOperationsAnimator`、`InteractionFeedback` | 框架 `Vibrant.UI/Motion.cs` + 各控件 `Tick` | **重写** | 100 / 150 / 250 / 300ms 阶梯、三档开关、列表逐项落定、页面转场 |
| ViewModel | `ViewModels/Pages/*`（9 个）、`MainWindowViewModel` | `Core/ViewModels` | 移植（去 Avalonia） | 每个新页面的数据源，`{Binding}` 直接绑定（框架已支持属性变更通知） |
| 页面与窗口 | `Views/Pages/*`（21 个）、`Views/Windows/*`（15 个） | `Ui/Pages`、`Ui/Dialogs` | **重写** | 见 §8.2 页面映射 |
| 自定义控件 | `Controls/PageHeader`、`SettingRow`、`TitleBar` | `Vibrant.UI.Fluent` | 已完成 | 页头、设置行、标题栏 |
| 内嵌浮层宿主 | `Controls/InlineHostOverlay` | `Vibrant.UI.Fluent` | 待做（PCL2 风格：保留原窗口标题栏与尺寸，居中浮在主窗口上） | 工具箱、皮肤管理、崩溃分析等由窗口改成内嵌浮层 |
| 样式 | `Styles/Controls.axaml`、`TitleBar.axaml`、`Surfaces.axaml`、`Animations.axaml` | 控件绘制代码 + `Theme.cs` + `Motion.cs` | 重写 | 见 §4.3 |

### 4.2 静态资源（`Assets/`）

| 文件 | 大小 | 老位置与用途 | 新位置 | 用在哪 |
|---|---:|---|---|---|
| `bg1.png` 草地 | 597 KB | 设置 → 个性化 → 壁纸选项 | `VibrantbitLauncher/Assets/Wallpapers/` | 主窗口壁纸层（画布之上、遮罩之下） |
| `bg2.png` 暮色 | 657 KB | 同上 | 同上 | 同上 |
| `bg3.png` 峡谷 | 529 KB | 同上 | 同上 | 同上 |
| `bg4.png` 雪原 | 650 KB | 同上 | 同上 | 同上 |
| `Blank.jpg` | 33 KB | 主窗口壁纸的默认空图 | `Assets/Wallpapers/` | 「不使用壁纸」时的占位 |
| `Grass_Block.png` | 23 KB | 启动页 / 下载页 / 运行页的实例图标兜底 | `Assets/` | 实例列表 20×20 图标兜底（新 `Launch.xaml` 已在用） |
| `steve.png` | 1.7 KB | `SkinService` 默认皮肤；账户默认头像 | `Assets/` | 启动页身份卡 62×62 圆形头像（已用）、皮肤管理默认皮肤 |
| `gravatar.png` | 11 KB | 非微软 / 离线账户的头像兜底 | `Assets/` | 账户页头像兜底 |
| `icon.ico` | 68 KB | exe 图标、15 个窗口的图标、托盘图标 | `Assets/icon.ico`（exe 与托盘）+ `Assets/icon.png`（窗口左上角，新增导出） | `ApplicationIcon`、`WM_SETICON`、托盘、安装包 |
| `Fonts/NotoSansSC-Subset.otf` | 5.16 MB | 系统没有中文字体时兜底 | `Assets/Fonts/`（内嵌资源） | `Fonts.LoadBundled`：`SKFontManager` 探测不到汉字字形时启用 |
| `Fonts/OFL.txt` | 4 KB | 字体许可证 | `Assets/Fonts/` | 关于页 / 许可证窗口 |
| `HarmonyOS_Sans_Black.ttf` | 146 KB | 早期标题字体，**代码里已无任何引用** | 不迁移 | — |

四张壁纸合计约 2.4 MB，是包体的第二大项（仅次于字体）。建议迁入时转 WebP 或按 1920 宽重采样；不转也能用，只是包大。

### 4.3 设计 token（`Styles/AppTheme.axaml` → `Vibrant.UI/Theme.cs`）

`Theme.cs` 已按 `AppTheme.axaml` + `Surfaces.axaml` 的真实色值对齐。**以代码为准**：圆角是 8 / 12 / 20 / 胶囊，页标题 30（早期文档里的 6 / 10 / 16 与 28 已作废）。

| Token | 老键 | `Theme.cs` 现状 | 去向 |
|---|---|---|---|
| 明暗两套面色 / 文字 / 细线 | `Surfaces.axaml` 的 ThemeDictionaries | `Theme.Light` / `Theme.Dark` | 已完成 |
| 语义色 | `AppSuccessBrush` / `AppCriticalBrush` / `AppCautionBrush` | `Success` / `Danger` / `Warning` | 已完成 |
| 愚人节标识色 | `AppAprilFoolsBrush` `#9B51E0` | 无 | 补 `AprilFools` |
| 强调色系 | `AppAccentBrush` / `AppAccentDeepBrush` / `AppAccentSurfaceBrush`(8%) / `AppAccentSurfaceStrongBrush`(14%) / `AppAccentHairlineBrush`(30%) | `Accent` / `AccentHover` / `AccentPressed` / `AccentSubtle` / `FocusRing`，**全是 `init` 只读** | 补 `AccentSurfaceStrong`、`AccentHairline`；强调色改成**可写**（§6 第 2 条） |
| 光晕 | `AppAccentHaloBrush` | 无 | 不迁移（老设计已让光晕退场） |
| 遮罩 | `AppBackgroundScrimBrush`（壁纸遮罩）、`AppDropOverlayBrush` | `Scrim` | 补 `WallpaperScrim`（随明暗切换） |
| 图上文字 | `AppOnImageTextBrush` | 无 | 补 `OnImage` |
| 字号 | 30 / 20 / 16 / 14 / 12 | `FontDisplay` / `FontTitle` / `FontSubtitle` / `FontBody` / `FontCaption` | 已完成 |
| 行高 | 40 / 24 / 22 | 无（`TextLayout` 固定 1.45 倍） | 补 `LineHeight*` 三档，供标题与正文使用 |
| 图标尺寸 | 12 / 16 / 20 / 28 / 36 / 56 | 无（各控件自带 `IconSize`） | 补 `IconSize*` 六档 |
| 间距 | `SpaceXS`~`SpaceXXL` = 4 / 8 / 12 / 16 / 24 / 32 | 无 | 补 `Space*` 六档 |
| 页内边距 | `PagePadding` 40,32,40,36；`PageHeaderMargin` 0,0,0,28；`CardGap` 0,0,16,16 | `PagePadding` 已有 | 补后两项 |
| 圆角 | `RadiusS` / `RadiusM` / `RadiusL` / `RadiusPill` = 8 / 12 / 20 / 999 | 已完成 | — |
| 外壳 | 标题栏 44、侧栏 184 / 48、导航项 40 | 已完成 | — |
| 缓动曲线 | `EaseFeedback`(0.33,0,0.67,1)、`EaseEnter`(0.05,0.7,0.1,1)、`EaseExit`(0.3,0,1,1) | `Anim` 只有指数逼近与 `EaseOut` | 进 `Motion.cs`：补三次贝塞尔与三档时长 |
| 按压回缩 | `PressScale` 0.985 | 各控件写死或没有 | 进 `Motion.cs` |

### 4.4 第三方包

| 包 | 老版本 | 处置 | 说明 |
|---|---|---|---|
| `Avalonia` / `Avalonia.Desktop` / `Avalonia.Themes.Fluent` / `Avalonia.Markup.Xaml.Loader` | 12.1.4 | **淘汰** | 由 `Vibrant.UI` 取代 |
| `FluentAvaloniaUI` | 3.1.0 | **淘汰** | 主题由 `Theme` 取代；`Symbol` 图标改成 `Glyphs` 的路径数据（§6 第 8 条） |
| `SkiaSharp` + `NativeAssets.*` | 4.153.1 | **统一到 3.119.1** | 老工程只有 `Helpers/RgbaBitmap.cs` 一处引用；合并后全仓库只能有一个 SkiaSharp 版本 |
| `MinecraftLaunch` / `MinecraftLaunch.Base` | 4.0.7 / 1.1.19 | 保留 | 下载、解析、启动的核心库 |
| `CommunityToolkit.Mvvm` | 8.4.2 | 保留 | 26 个文件在用；框架绑定支持 `INotifyPropertyChanged` |
| `Serilog` / `Serilog.Sinks.File` | 4.4.0 / 7.0.0 | 保留 | 88 个文件在用 |
| `Microsoft.Extensions.Hosting` / `DependencyInjection` | 10.0.13 | 保留 | `AppServices` 装配 |
| `Downloader` | 5.10.1 | 保留 | 17 个文件在用 |

### 4.5 工程与发布资源

| 资源 | 老位置 | 去向 | 说明 |
|---|---|---|---|
| 发布配置 | `Properties/PublishProfiles/Windows`、`WindowsPortable`、`WindowsTrimmed` | 新工程各建一份 | 沿用「框架依赖 + 单文件」；剪裁配置里的 `TrimmerRootAssembly` 名单要换成 `Vibrant.UI`、`Vibrant.UI.Fluent`、`MinecraftLaunch` 等 |
| 一键发布 | `publish-all.sh` / `publish-all.ps1` | 末尾阶段改成发新工程 | 脚本不精简，只换工程路径与产物名；更新包命名 `VibrantbitLauncher.Avalonia-<os>-<arch>` 要定新名并同步 `UpdateService` 的反查规则 |
| 应用清单 | `app.manifest` | 新工程原样带上 | DPI 感知、长路径、兼容性声明 |
| CI | `.github/workflows/build.yml`、`notify-site.yml` | 指向新工程 | 三平台构建 |
| 图标 | csproj `<ApplicationIcon>` | 新 csproj 原样带上 | — |
| 许可证 | `LICENSE.txt`（AGPL-3.0-only） | 内嵌资源 | 许可证窗口；`Vibrant.UI` 同为 AGPL |
| 文档 | `README.md`、`CHANGELOG.md`、`docs/design-notes.md` | 保留 | `CHANGELOG` 面向玩家；设计说明以 `Theme.cs` 为准回写 |

---

## 5. 关键接缝设计

### 5.1 外壳与业务：`ShellController` ↔ `MainWindowViewModel`

```
XAML {Binding Path}
   │  DataContext = 页面 ViewModel（来自 Core）
   ▼
ViewModel ──► Service（来自 Core）──► 磁盘 / 网络 / 游戏
   │
   └─► 需要弹窗时只调 IDialogService / IFilePickerService
                ▲                        │
                └── 外壳里注册实现（框架 Dialog / 平台文件对话框）
```

约定：
- 每个页面一份 `Ui/Pages/Xxx.xaml`，`DataContext` 设成对应 ViewModel；事件（`Click="OnStart"`）落在页面的 code-behind 或 `ShellController`，只做一行转发。
- `ShellController` 负责壳层状态：当前页、侧栏紧凑态、主题、弹层栈、轻提示。**不放业务**。
- 主题色与图标数据继续由 `ShellController` 以属性暴露给 XAML（现状），后续挪到独立的 `ShellTheme` 对象并实现属性通知。

### 5.2 多语言

| 部件 | 做法 |
|---|---|
| 词表 | 9 个文件原样进 `Core`，键 = 中文原文，带 `{0}` 的键按模式匹配 |
| 框架钩子 | `Vibrant.UI` 的 `TextBlock.Text`、`Element.ToolTip`、`Button.Text` 写入时经过一个静态 `TextTransform`（由启动器注册为 `Localize.T`）；元素记住原文 |
| 切换语言 | `Localize.Changed` → 遍历元素树按原文重算 → 整树重绘；托盘菜单自己订阅 `Changed` 重建 |
| 约束不变 | XAML 里只写中文；`ToolTip` 只写中文原文；新文案必须补词条，键与源码逐字一致 |

### 5.3 抽出 `Core` 的顺序

1. 先搬 **72 个零耦合文件**（原样移动，老工程用 `<Compile Include="..\VibrantbitLauncher.Core\**\*.cs">` 链接回去，保证 Avalonia 版继续能编译发布）。
2. 再拆 42 个有耦合的文件，按「数据留 Core、应用进外壳」处理。大头三个：`SettingsService`（1340 行，16 处）、`Localize.cs`（524 行，14 处）、`AccentPreset`（8 处）。
3. `ViewModels` 去界面化：把 `Window`、`VisualRoot`、`TopLevel` 相关调用换成接口或事件（共约 55 处，集中在 3 个文件）。
4. 老工程改为引用 `Core`，删掉重复源码；跑一遍 Avalonia 版确认无回归后，再让新工程引用 `Core`。

---

## 6. 框架缺口清单（迁移页面之前必须补）

| # | 缺口 | 为什么要 | 优先级 |
|---|---|---|---|
| 1 | **`Motion.cs`**：三档开关（完整 / 精简 / 关闭）与性能模式、三条缓动曲线、100/150/250/300ms 时长、`AllowMovement` 查询 | 老启动器的全部动效约定要落在新控件上；新动效必须同时响应性能模式与减动效 | P0 |
| 2 | **可变主题**：`Theme` 的强调色系改成可写并触发重绘 | 设置里的强调色预设（`Models/AccentPreset.cs`）靠运行期改强调色；现在 `init` 只读写不进去 | P0 |
| 3 | **绑定转换器**：至少 `IValueConverter`、布尔取反、枚举描述；评估多绑定 | 老界面大量依赖 `Converter` 与 `MultiBinding`；框架现在只支持属性路径 | P0 |
| 4 | **列表虚拟化**：`ListView` 只排可见行 | 下载任务、版本列表、模组搜索上千行，全量排布会卡 | P0 |
| 5 | **内嵌浮层宿主**（PCL2 风格）+ 浮层栈 + 返回 | 15 个老窗口里大部分要改成主窗口内的浮层；首次向导也是一整层 | P0 |
| 6 | **平台服务接口**：文件对话框、托盘、全局热键、拖放 | 四个功能现在各是一个 Win32 helper，要变成 `Vibrant.UI.Platform` 的跨平台抽象 | P0 |
| 7 | **文本钩子**（§5.2） | 多语言 | P0 |
| 8 | **图标字形**：`Glyphs` 目前 9 个，补到覆盖老界面用到的全部 `Symbol`（`Download`、`Refresh`、`Globe`、`Play`、`Forward`、`OpenFile`、`Contact`、`Code` 等），以 SVG 路径数据存放 | 导航、按钮、设置行图标 | P1 |
| 9 | **富文本 / 可选中文本 / 超链接** | 新闻正文、崩溃分析、更新日志 | P1 |
| 10 | **图片管线**：内存位图、URL 异步加载、圆角裁剪、占位 | 头像、皮肤、封面、壁纸 | P1 |
| 11 | **数值输入、日期、页签、折叠面板、工具条** | 设置页与下载中心 | P1 |
| 12 | **Linux / macOS 实机验证** + macOS 的 Skia native 包 | 后端文件已在仓库，完成度未确认；`Vibrant.UI.csproj` 现在只带 Win32 与 Linux 的 native | P1 |
| 13 | **无障碍（后续）**：Windows UI Automation 提供程序 | 自绘界面对读屏软件不可见；密码管理器 / 输入法也受影响 | P2 |
| 14 | **右键菜单的键盘导航、`Canvas.Right/Bottom`、`ScrollViewer` 惯性** | 已知不支持项 | P2 |

---

## 7. 启动链与发布

### 7.1 `Program.cs`（新）

```
Main()
 ├─ 0. SkiaNative.Ensure()            任何 Skia 调用之前解出 native
 ├─ 1. StartupTrace.BeginAndClassify() 写下 BEGIN（沿用）
 ├─ 2. AppDomain 未处理异常 → StartupFailureReporter（沿用）
 ├─ 3. SingleInstanceGuard.TryAcquireOrActivate()（沿用）
 ├─ 4. Serilog 初始化 + AppServices 装配（沿用）
 ├─ 5. SettingsService.Load → Theme（明暗 + 强调色 + 字体）
 ├─ 6. 字体：系统有汉字字形 → 用系统字体；没有 → Fonts.LoadBundled(NotoSansSC)
 ├─ 7. Localize.Init（词表 + 注册文本钩子）
 ├─ 8. 托盘 / 热键（可选）
 ├─ 9. 首次运行 → WelcomeLayer；否则 → 更新检查
 └─10. new Application(...) { MinClientSize } → Xaml.LoadResource("MainWindow.xaml") → Run(root)
```

与老启动器的差别：**没有「连续启动失败自动降级到软件渲染」**这一支（新框架恒为 CPU 渲染），`StartupTrace` 的计数与上报逻辑保留，只删掉降级分支。其余顺序照搬，账户检查与令牌刷新仍在 Java 匹配之前。

### 7.2 体积与发布

| 项 | 取值 | 依据 |
|---|---|---|
| 产物形态 | framework-dependent 单文件 | 自包含任何方案都 >10 MB；框架依赖 + native 压缩内嵌 ≈ 5~6 MB |
| native 库 | 每个 RID 一份 `libSkiaSharp*.deflate`（raw deflate），内嵌资源，启动自解压到 `%TEMP%` | win-x64：10.86 MB → 4.43 MB；首次启动多约 45 ms |
| 换 SkiaSharp 版本 | 必须重新生成 `.deflate` 并同步 `SkiaNative.ExpectedLength` | 否则长度校验失败、启动崩 |
| 目标平台 | win-x64 / win-x86（面向 Win7 低端机）、linux-x64 / linux-arm、osx（按 `publish-all.sh` 现有矩阵） | 现只有 win-x64 一份 native |
| 剪裁 | 先不剪；稳定后再评估 `PublishTrimmed=partial` + 新的保留名单 | XAML 解析靠反射，剪裁要逐类验证 |

---

## 8. 迁移路线

### 8.1 阶段

| 阶段 | 内容 | 完成标准 |
|---|---|---|
| 0 已完成 | 框架骨架、41 项控件、XAML、Win32 后端、外壳与启动页、单文件出包 | 控件体检 41/41；离屏截图正常 |
| 1 框架补缺 | §6 的 P0（1~7），顺带 P1 第 8 项 | 每项有离屏体检；三页整页回归像素数不回退 |
| 2 抽 Core | §5.3 四步 | Avalonia 版引用 `Core` 后编译通过、功能无回归；新工程引用 `Core` 编译通过 |
| 3 外壳接业务 | 启动链 §7.1、设置页（主题 / 强调色 / 壁纸 / 语言 / 字体）、托盘、更新检查、首次向导 | 能完成「启动 → 改设置 → 重启后设置还在」 |
| 4 逐页迁移 | 按 §8.2 顺序 | 每页：中英双语零缺失、亮暗双主题、`VBL_PREVIEW` 离屏回归通过 |
| 5 收尾 | 删 Avalonia 包与 `Views/Styles/Converters`、工程改名、三平台出包、`publish-all` 切新工程、CHANGELOG | 三平台单文件产物 + 启动到游戏 |

每页的「完成」定义（四条全满足才算）：
1. 界面用 `Vibrant.UI` 的 XAML 重写，无 code-behind 业务；
2. 数据与命令接到 `Core` 里的旧 ViewModel；
3. 不新增中文文案而缺英文词条；
4. 亮 / 暗主题 + `VBL_PREVIEW=1` 离屏截图越界检查为 0。

### 8.2 页面映射

| 老页面 / 窗口 | 新形态 | 阶段顺序 | 用到的老资源 |
|---|---|---|---|
| `RunPage`（启动） | 页面 `Ui/Pages/Launch.xaml` | 1（已起头） | `RunPageViewModel`、`JavaRuntimeService`、`AccountRestorer`、`steve.png`、`Grass_Block.png` |
| `AccountPage` | 页面 | 2 | `AccountPageViewModel`、`SkinService`、`gravatar.png`、`steve.png` |
| `DownloadHubPage` / `DownloadPage` / `DownloadResourcesPage` / `ModPage` / `InstallPage` | 页面（下载中心内分类切换） | 3 | `ModrinthSearchService`、`ModrinthApi`、`VanillaDownloader`、`FabricDownloader`、`LoaderInstaller`、`ModpackInstaller*` |
| `DownloadCenterPage`（下载任务） | 页面 | 4 | `DownloadTaskService`、`DownloadEngine` |
| `MultiplayerPage` | 页面 | 5 | `LanRoomBridge`、`LanModInstaller`、`EasyTierService`、`ServerListService` |
| `SettingsPage` | 页面 | 3（外壳接业务时一并做） | `SettingsService`、`AccentPreset`、`SettingsBackupService`、四张壁纸 |
| `DashboardPage` / `NewsDetailPage` | 页面 | 6 | `MojangNewsHelper`、`DashboardViewModel` |
| `VersionManagePage` / `JavaDownloadPage` | 页面或内嵌浮层 | 6 | `MinecraftVersionCache`、`JavaRuntimeService` |
| `HelloEffectPage` | 不迁移（动效演示页） | — | — |
| `WelcomePage` / `WelcomeSetupPage` / `WelcomeAccountPage` / `WelcomeCompletePage` | 主窗口内整层 `WelcomeLayer`（盖住侧栏与标题栏，自带标题栏） | 3 | 三个 Welcome 页的 ViewModel 逻辑、`AppNavigation` 的接管与归还 |
| `ToolboxWindow` / `InstanceToolsWindow` / `SkinManagerWindow` / `SkinUrlInputWindow` / `LoadoutImportWindow` / `CrashAnalysisWindow` / `AssetRepairWindow` / `ModpackProgressWindow` / `InstallEasyTierWindow` / `OfflineAuthenticatorWindow` / `YggdrasilAuthenticatorWindow` / `LicenseWindow` | 内嵌浮层（保留原标题栏与尺寸，居中浮在主窗口上） | 随所属页面 | 对应 Service；`LICENSE.txt`；`icon` |
| `UpdateWindow` | 内嵌浮层 | 3 | `UpdateService`、`UpdateInstaller` |
| `MicrosoftAuthWindow` | 内嵌浮层 + 系统浏览器 + 本地回调 | 2 | `AccountPageViewModel` 的登录流程（老 csproj 未引用任何 WebView 包，登录走浏览器） |
| `MainWindow` | `Ui/MainWindow.xaml` | 0（已完成） | `MainWindowViewModel`（壁纸、拖放整合包、托盘联动） |

---

## 9. 风险与对策

| 风险 | 影响 | 对策 |
|---|---|---|
| SkiaSharp 双版本（老 4.153.1 / 新 3.119.1） | 合并时包冲突或运行期绑定失败 | 全仓库统一 3.119.1；`RgbaBitmap.cs` 改引用后先编译验证 |
| `Theme` 不可变 | 强调色预设无法落地，设置页做不了 | 阶段 1 第 2 条先做 |
| 绑定能力弱 | 老页面搬不动，到处写 code-behind | 补转换器；补不上的改成 ViewModel 计算属性 |
| 无虚拟化 | 大列表卡顿，低端机明显 | 阶段 1 必做；在此之前不迁下载任务页 |
| IME 与复杂输入法 | 中文输入在部分平台异常 | `Win32Backend` 已有组合串与光标定位；Linux / macOS 实机逐个输入法验证 |
| 自绘界面没有无障碍 | 读屏、密码管理器不可用 | 阶段 5 之后补 UIA；先在文档里如实说明 |
| 两套界面并存期 | 改了一边忘另一边 | 老工程进入冻结：只修阻塞性 bug，新功能只进新工程 |
| 更新包改名 | 老用户升不上来 | 新包名与 `UpdateService` 的反查规则同一提交改动；下完核对 sha256 |
| Linux / macOS 后端未验证 | 三平台目标落空 | 阶段 1 末在真实机器各跑一遍体检 |

---

## 10. 验收清单

- [ ] `Vibrant.UI` 与 `Vibrant.UI.Fluent` 不引用 `MinecraftLaunch` 与任何启动器程序集
- [ ] `Core` 不引用 Avalonia 与 `Vibrant.UI`
- [ ] 控件体检全绿，且每项在性能模式 / 减动效下不播位移
- [ ] 系统无中文字体的机器上界面中文正常（`Fonts.LoadBundled` 生效）
- [ ] 切换语言后全部界面（含浮层与托盘菜单）即时更新，切回中文无残留
- [ ] 强调色、明暗、壁纸、字体四项设置改完立即生效，重启后保持
- [ ] 首次向导铺满主窗口并盖住侧栏；关窗 = 放弃配置退出，不改首次运行标记
- [ ] 下载、安装、启动游戏、联机房间、更新五条主链路在新界面上各走通一遍
- [ ] Windows / Linux / macOS 三平台单文件产物可启动，`publish-all` 不精简
