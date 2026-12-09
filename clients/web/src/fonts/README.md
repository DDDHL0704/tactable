# 字体

都是 SIL OFL 1.1，原授权文件放在各自目录的 `OFL.txt`。

| 目录 | 用途 | 来源 | 说明 |
|---|---|---|---|
| `tactable-display/` | 标题（页面标题、任务名、胜负、“现在”栏主句） | 得意黑 Smiley Sans 2.0.1，atelierAnchor，经 Fontsource `@fontsource/smiley-sans` 5.2.2 | 子集化到 GB2312 全部汉字加 ASCII、中文标点和全角符号，约 0.9 MB。子集是修改版，按 OFL 第 3 条不能再用保留字名“Smiley”“得意黑”，字体内部名改为 Tactable Display。重新生成见 `subset.py`。缺字自动回落到系统字体。 |
| `saira-condensed/` | 数字（生命、行动数、回合数、价格、骰子点数） | Saira Condensed，The Saira Project Authors，经 Fontsource `@fontsource/saira-condensed` 5.3.1 | 只含拉丁字符的 600、700 两个字重，原样未改。 |
| `jetbrains-mono/` | 日志时间、编号 | JetBrains Mono，The JetBrains Mono Project Authors，经 Fontsource `@fontsource/jetbrains-mono` 5.3.1 | 只含拉丁字符的 400 字重，原样未改。 |

中文正文用系统字体（苹果平方、微软雅黑）。思源黑体按常用字子集也有好几 MB，一个字重就超过上面三套字体的总和，先不放进仓库。
