#!/bin/sh
# VibrantbitLauncher - macOS 首次运行修复（双击本文件执行）
#
# 从浏览器下载的 tar.gz 解压出来有两道坎：
#   ① 归档里的可执行位不一定还在，没有 x 位 .app 双击毫无反应；
#   ② 解压后会带上 com.apple.quarantine，Gatekeeper 直接拦下并说「已损坏」。
# 这个脚本把两件事都做掉，再顺手做一次本地签名（Apple Silicon 必需）。
set -e
cd "$(dirname "$0")"

APP="VibrantbitLauncher.app"
BIN="$APP/Contents/MacOS/VibrantbitLauncher"

if [ ! -f "$BIN" ]; then
    echo "[X] 找不到 $BIN"
    echo "    请确认本脚本与 $APP 在同一个目录下。"
    printf '按回车键退出...'; read -r _ || true
    exit 1
fi

# ① 补可执行位
chmod +x "$BIN"

# ② 去掉隔离属性
xattr -dr com.apple.quarantine "$APP" 2>/dev/null || true

# ③ 本地签名：不需要开发者证书、不需要联网
if command -v codesign >/dev/null 2>&1; then
    codesign --force --deep --sign - "$APP" >/dev/null 2>&1 || true
fi

echo ""
echo "[OK] 修复完成。"
echo "     接下来：把 $APP 拖进「应用程序」，双击启动即可。"
echo ""
echo "提醒：本包是「框架依赖」版本，机器上需要先装 .NET 10 运行时（不是 SDK）。"
echo "      官方下载：https://dotnet.microsoft.com/download/dotnet/10.0"
echo "      Homebrew 装的 dotnet 可能需要手动指定运行时位置："
echo "        export DOTNET_ROOT=\$(brew --prefix)/opt/dotnet/libexec"
echo ""
printf '按回车键关闭此窗口...'; read -r _ || true
