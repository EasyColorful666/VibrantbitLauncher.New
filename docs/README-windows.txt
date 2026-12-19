VibrantbitLauncher  Windows 使用说明（1.0.17.11）
==================================================

一、先装 .NET 10 运行时（只需装一次）
    这是「框架依赖」发布，包里不含 .NET 运行时，没装过的话双击 exe 会弹
    「You must install .NET」的提示页。提前装好：
      · 打开 https://dotnet.microsoft.com/download/dotnet/10.0
      · 在「.NET Runtime」一栏选 Windows x64 的安装包下载安装即可
        （不是 ASP.NET，也不是 SDK，普通 Runtime 就够）。
    装完不用重启，直接双击 VibrantbitLauncher.exe。

二、启动
    1. 把 zip 解压到一个固定位置（不要在压缩软件里直接双击运行）；
    2. 双击 VibrantbitLauncher.exe。
    程序会就地读写自己的 settings.json 与 logs/，移动目录不会丢配置。

三、常见问题

    · 双击 exe 弹出「You must install .NET」网页
      运行时没装或版本低于 10。按上面第一条装好即可；
      拿不准的话在命令行执行 dotnet --list-runtimes，能看到
      Microsoft.NETCore.App 10.x 就是装好了。

    · Windows 7 上托盘图标找不到
      可能被系统收进了任务栏的「^」溢出区；先启动一次程序，
      再到 任务栏设置 → 其他系统托盘图标 里把本程序设为显示。

    · 觉得动画或玻璃材质影响流畅度
      「设置 → 外观 → 性能模式」可以一键关掉全部动效与透明材质。

四、目录说明
    VibrantbitLauncher.exe   主程序
    README.txt               本文件
    首次运行后会在程序目录生成：
      settings.json          配置
      logs/                  日志（反馈问题时请附上这里最新的日志）
      .minecraft/            游戏目录（可在「设置 → 游戏」里改到别处）
