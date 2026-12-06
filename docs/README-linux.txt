VibrantbitLauncher  Linux 使用说明（1.0.14.0）
================================================

一、先选对架构
    x86_64 / AMD64（绝大多数台式机、笔记本） → linux-x64
    ARM64（树莓派 4/5、部分 ARM 小主机）     → linux-arm64
    在终端里执行 uname -m 可以确认：x86_64 → linux-x64，aarch64 → linux-arm64。

二、先装 .NET 10 Runtime
    这是「框架依赖」发布，包内不含 .NET 运行时，必须先装：
      · Debian / Ubuntu：
            sudo apt install dotnet-runtime-10.0
      · Fedora：
            sudo dnf install dotnet-runtime-10.0
      · Arch：
            sudo pacman -S dotnet-runtime
      · 其它发行版或包管理器里没有：用官方脚本
            https://dotnet.microsoft.com/download/dotnet/10.0
        选 Runtime，按页面提示装好即可。

三、启动
    1. 解压：
            tar -xzf VibrantbitLauncher-1.0.14.0-linux-x64.tar.gz
    2. 进入目录：
            cd VibrantbitLauncher-linux-x64
    3. 补执行权限（从 Windows 打包出来的 tar 可能丢了权限位）：
            chmod +x VibrantbitLauncher
    4. 运行：
            ./VibrantbitLauncher

    想放进应用菜单的话，把整个目录留在一个固定位置（例如 ~/Applications），
    再建一个指向 VibrantbitLauncher 的 .desktop 文件即可，程序会就地读写自己的
    settings.json 与 logs/，移动目录不会丢配置。

四、常见问题

    · 报「找不到 .NET runtime / You must install .NET」
      运行时没装或版本低于 10。用 dotnet --list-runtimes 看一下有没有
      Microsoft.NETCore.App 10.x。

    · 报「cannot open shared object file: libSkiaSharp.so」
      解压时漏了同目录下的原生库。整个目录一起解压，不要只拷贝可执行文件。

    · 界面上的中文是方块
      系统里没有任何中文字体。装一个即可，例如：
            sudo apt install fonts-noto-cjk

    · 窗口拖不动 / 不能最大化
      Wayland 会话下窗口管理由合成器接管，个别桌面环境对无边框窗口支持不完整。
      登录时选「Xorg / X11 会话」可以恢复正常。

    · 觉得动画或玻璃材质影响流畅度
      启动时带上环境变量关掉材质：
            VBL_GLASS=0 ./VibrantbitLauncher

    · 系统托盘
      Linux 版目前没有托盘图标（X11 后端未实现），点右上角的叉就是退出程序，
      不会有后台残留进程。

五、目录说明
    VibrantbitLauncher   主程序
    README.txt           本文件
    首次运行后会在程序目录生成：
      settings.json      配置
      logs/              日志（反馈问题时请附上这里最新的日志）
      .minecraft/        游戏目录（可在「设置 → 游戏」里改到别处）
