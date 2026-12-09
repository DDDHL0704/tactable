"""把得意黑子集化到 GB2312 常用字加 ASCII 和中文标点，按 OFL 保留字名条款改名。

用法（要先装 fonttools 和 brotli）：
    python subset.py smiley-sans-chinese-simplified-400-italic.woff2 tactable-display-italic.woff2
原字体取自 Fontsource 的 @fontsource/smiley-sans 5.2.2（得意黑 2.0.1）。
"""
import sys
from fontTools import subset
from fontTools.ttLib import TTFont

src, out = sys.argv[1], sys.argv[2]
chars = set(range(0x20, 0x7F))
for hi in range(0xB0, 0xF8):
    for lo in range(0xA1, 0xFF):
        try:
            chars.add(ord(bytes([hi, lo]).decode("gb2312")))
        except UnicodeDecodeError:
            pass
# 中文标点、全角符号、常用记号（【】·…—“”‘’《》、。，！？：；（）〔〕）
chars.update(range(0x3000, 0x3040))
chars.update(range(0xFF00, 0xFF60))
chars.update([0x00B7, 0x2026, 0x2014, 0x2013, 0x201C, 0x201D, 0x2018, 0x2019, 0x00D7, 0x2192, 0x2190])

opts = subset.Options()
opts.flavor = "woff2"
opts.layout_features = ["*"]
opts.name_IDs = ["*"]
opts.notdef_outline = True
font = TTFont(src)
sub = subset.Subsetter(opts)
sub.populate(unicodes=chars)
sub.subset(font)
# 子集是修改版，按 OFL 第 3 条不能再用保留字名“Smiley”“得意黑”。
name = font["name"]
family = "Tactable Display"
for rec in list(name.names):
    if rec.nameID in (1, 16):
        rec.string = family
    elif rec.nameID in (4,):
        rec.string = family + " Italic"
    elif rec.nameID in (3,):
        rec.string = "Tactable Display Italic; subset of Smiley Sans 2.0.1"
    elif rec.nameID in (6,):
        rec.string = "TactableDisplay-Italic"
font.flavor = "woff2"
font.save(out)
print("glyphs", len(font.getGlyphOrder()))
