import os, sys
from fontTools import subset
from fontTools.ttLib import TTFont

ROOT = r"E:\VibrantbitLauncher"
SRC = r"C:\Windows\Fonts"
OUT = os.path.join(ROOT, "VibrantbitLauncher", "Assets", "Fonts")

# 1) 收集项目源码 / 界面 / 文档里的全部字符（含中文标点、全角符号）
chars = set()
for base, dirs, files in os.walk(ROOT):
    dirs[:] = [d for d in dirs if d not in ("bin", "obj", ".git", ".workbuddy")]
    for fn in files:
        if fn.lower().endswith((".cs", ".xaml", ".md", ".json", ".txt", ".xml", ".pubxml", ".slnx")):
            try:
                with open(os.path.join(base, fn), "r", encoding="utf-8", errors="ignore") as f:
                    chars.update(f.read())
            except Exception:
                pass

# 2) GB2312 全量（6763 汉字 + 符号），保证所有常用简体字都不缺
for hi in range(0xA1, 0xF8):
    for lo in range(0xA1, 0xFF):
        try:
            chars.add(bytes([hi, lo]).decode("gb2312"))
        except Exception:
            pass

# 3) 基本拉丁 / 拉丁补充 / 常用标点 / 全角
for cp in list(range(0x20, 0x7F)) + list(range(0xA0, 0x100)) + list(range(0x2000, 0x2070)) + list(range(0x3000, 0x3040)) + list(range(0xFF00, 0xFFEF)):
    chars.add(chr(cp))

unicodes = sorted(ord(c) for c in chars if ord(c) >= 0x20)
print("charset:", len(unicodes))

for name in ("HarmonyOS_Sans_SC_Regular.ttf", "HarmonyOS_Sans_SC_Bold.ttf"):
    src = os.path.join(SRC, name)
    dst = os.path.join(OUT, name)
    opts = subset.Options()
    opts.layout_features = ["*"]
    opts.name_IDs = ["*"]
    opts.name_legacy = True
    opts.name_languages = ["*"]
    opts.drop_tables += ["DSIG"]
    font = subset.load_font(src, opts)
    sub = subset.Subsetter(options=opts)
    sub.populate(unicodes=unicodes)
    sub.subset(font)
    subset.save_font(font, dst, opts)
    check = TTFont(dst).getBestCmap()
    missing = [c for c in "下载中心任务原版游戏模组整合包鸿蒙" if ord(c) not in check]
    print(name, "glyphs=", len(check), "sizeMB=", round(os.path.getsize(dst) / 1048576, 2), "missing=", "".join(missing))
