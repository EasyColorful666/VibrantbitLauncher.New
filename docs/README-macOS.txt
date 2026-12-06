VibrantbitLauncher  1.0.15.0  macOS 使用说明
=================================================

一、先选对架构
    Apple 芯片（M1/M2/M3/M4…） → osx-arm64
    Intel 芯片                  → osx-x64
    （「关于本机」→「芯片 / 处理器」一栏即可确认）

二、先装 .NET 10 运行时
    这是「框架依赖」发布，包内不含 .NET，必须先装：
      · 官方安装包 https://dotnet.microsoft.com/download/dotnet/10.0
        选 Runtime（装 SDK 也能用）
      · 或 Homebrew：brew install --cask dotnet
    用 Homebrew 装的话，启动时报「找不到 .NET runtime」，
    在「终端」里执行下面这行，把运行时位置告诉程序：
        export DOTNET_ROOT=$(brew --prefix)/opt/dotnet/libexec
    （想永久生效就把它写进 ~/.zshrc）

三、安装与启动
    1. 解压 VibrantbitLauncher-osx-arm64.tar.gz（双击即可）
    2. 双击同目录下的 install.command，它会补上可执行位、去掉下载隔离属性，
       并在需要时重做一次本地签名
    3. 把 VibrantbitLauncher.app 拖进「应用程序」，双击启动

    若双击 install.command 提示没有执行权限，在「终端」里进入该目录后跑：
        sh install.command

四、启动不起来怎么办
    · 提示「已损坏，无法打开」/ 双击闪退
        → 多半是签名没生效，在「终端」里执行：
            xattr -dr com.apple.quarantine /Applications/VibrantbitLauncher.app
            codesign --force --deep --sign - /Applications/VibrantbitLauncher.app
    · 提示找不到 .NET，或者双击毫无反应
        → 装 .NET 10 Runtime；Homebrew 安装的按第二步设 DOTNET_ROOT
    · 想看具体报错
        → 在「终端」里直接跑可执行文件，日志会打在终端上：
            /Applications/VibrantbitLauncher.app/Contents/MacOS/VibrantbitLauncher
    · 首次启动系统会问「是否允许 App 访问网络 / 文件」，选「允许」

五、已知差异
    · 托盘图标只在 Windows 上提供，macOS 上关窗就是退出程序
    · 自动更新会整块替换 .app，替换后由更新脚本重做本地签名；
      若更新后打不开，按上面第四条手动重签一次
    · 游戏数据在 ~/.minecraft，与 Linux 版一致

六、卸载
    直接从「应用程序」拖进废纸篓即可。
    游戏数据在 ~/.minecraft，需要一并清理时手动删除。
