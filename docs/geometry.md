# 几何辅助

移动、数格和视线都是桌面提示。玩家可以手动处理卡牌、任务和棋子能力带来的例外。下文的页码是 PDF 正文页码。

- [官方规则参考手册][rrg]
- [官方 FAQ v4][faq]（官网列出的版本，封面生效日期为 2019 年 6 月 12 日）

## 地图

格子 `(x,y)` 由左上角定位，格点用同一套坐标。横边 `h:x,y` 从格点 `(x,y)` 到 `(x+1,y)`，竖边 `v:x,y` 从格点 `(x,y)` 到 `(x,y+1)`。超出宽高或缺失的格子按地图外处理。[契约第 2 节](CONTRACT.md#2-坐标和地图)

| 地形 | 移动进入 | 数格经过 | 视线穿过 |
|---|---|---|---|
| `.` 普通 | 1 点 | 可以 | 可以 |
| `~` 困难 | 2 点 | 可以 | 可以 |
| `#` 阻挡 | 禁止 | 禁止 | 禁止 |
| `x` 不可通行 | 禁止 | 可以 | 可以 |
| `_` 地图外 | 禁止 | 禁止 | 禁止 |

地形依据手册第 7 页 Blocking Terrain、第 9 页 Counting Spaces、第 11 页 Difficult Terrain、第 13 页 Impassable Terrain 和第 24 页 Terrain。地图外的效果来自平台契约。[规则参考手册][rrg]

整条墙、未开的门、阻挡边都禁止跨越。开门时移除门的阻挡效果，其他重合的阻挡边照常生效。边的 `open` 只对 `door` 生效。平台将 `blocking` 定义成整条阻挡边。参见手册第 7 页 Blocking Terrain、第 11 页 Doors、第 25 页 Walls 和 FAQ 第 15 页 Line of Sight。[规则参考手册][rrg] [官方 FAQ][faq-los]

不可通行边 `impassable` 只挡移动和推动，数格和视线可跨过。斜走时照常检查拐角两条路线。

## 移动

- 只为占 1 格的棋子算可达格。棋子在备战区、起点不能进入或移动点为负时，返回空列表。起点有效时花费为 0，自身不影响停留。
- 每步可走八个方向。直走要求目的格可进入，且两格之间的边不挡。斜走另查下文的拐角规则。参见手册第 19 页 Movement、Movement Points 和第 27 页附录 II。[规则参考手册][rrg-move]
- 进入困难地形加 1 点，进入有敌方棋子的格子再加 1 点。格内有多枚敌方棋子也只加 1 点。离开格子没有额外花费。参见手册第 11 页 Difficult Terrain 和第 19 页 Movement。[规则参考手册][rrg]
- 可以穿过有棋子的格子。进入后必须至少剩 1 点，且该格标为 `canEnd: false`。没有其他棋子的可达格可以停留。参见手册第 19 页 Movement 的 Through 定义。[规则参考手册][rrg-move]
- 每格返回在给定点数内所有合法路径的最小花费。输出先按 y 再按 x 排序。

```text
A F .    友方 F 花 1 点。2 点预算可路过 F，到右边停止。
A E .    敌方 E 花 2 点。2 点预算进不了 E，3 点预算可穿过。
A ~ .    进入 ~ 花 2 点，到右端总共 3 点。
```

## 数格和相邻

按八个方向走最少步数，每步算 1。检查墙、关门、阻挡边、`#`、`_` 和拐角。`x`、困难地形、棋子照常计步。到不了时返回 `distance: null`。参见手册第 9 页 Counting Spaces。[规则参考手册][rrg-count]

相邻等于数格距离为 1，原格距离为 0。大型棋子取两方占格之间的最小距离。格坐标本身也可以作为端点。参见手册第 4 页 Adjacent 和第 9 页 Counting Spaces。多格棋子的最小值取法由平台契约定义。[规则参考手册][rrg] [契约第 3 节](CONTRACT.md#3-几何辅助由-tb-线实现细节写进-docsgeometrymd)

### 移动和数格的拐角

从 A 斜到 B，分别检查 A → P → B 和 A → Q → B。一路可用要求中间格可通过、两条边都不挡。中间格只用于判断能否切角，单步只进入 B 并按 B 计费。默认有一路可用就允许斜走。两路都堵住时，拐角不通。移动把 `x` 当作堵路，数格把它当作可通。参见手册第 4 页 Adjacent、第 19 页 Movement 和第 27 页附录 II 例 1–5。[规则参考手册][rrg-move-examples]

```text
A P     A #     A #
Q B     . B     # B

两路通   只有下路  两路都堵
```

```text
+---+---+
| A | . |   A 与 B 斜对角。
+---+   +   A 右边和下边都有墙，两路都堵。
| .   B |   移掉一条墙就可以斜走。
+---+---+
```

## 视线

1. 枚举攻击方所有占格的四个起点角，再枚举目标所有占格的四条边。向所选目标边的两个端点各画一条线。两条线必须有同一个起点、长度大于 0，且只在起点相交。参见手册第 16 页 Large Figures、Line of Sight 和第 26 页附录 I 例 2–7。[规则参考手册][rrg-los]
2. 三角形内部必须畅通。阻挡边进入内部，或内部与 `#`、`_`、其他棋子的格子内部重叠，都会挡住这一对线。直线横穿一条阻挡边或者穿进障碍格内部，也会进入上述判定。攻击方和目标棋子的整个占格都不因棋子本身而挡线。默认可沿障碍的边擦过，也可以擦过单个障碍的角。参见手册第 16 页 Line of Sight、第 26 页附录 I 例 7–15，以及 FAQ 第 15 页 Line of Sight。[规则参考手册][rrg-los-examples] [官方 FAQ][faq-los]
3. 如果目标边挡路，且起点在该边外侧，即与目标格处于该边延长线两侧，这一对线无效。如果起点与目标格在同侧，该边可作为远侧的终点边。参见 FAQ 第 15 页 Line of Sight。[官方 FAQ][faq-los]
4. 每条线上经过的格点都检查四个角区，包括起点和终点。来向和去向所处角区必须能绕格点相连。绕行只允许经过非阻挡格，连接相邻角区的边也要畅通。沿格边走的线可以选两侧任一角区。端点用攻击方或目标的被选占格作为来向或去向。这样可以沿单一墙角看过去，墙、门或阻挡地形封住的拐角则不通。其他棋子不会封住格点。手册第 16 页和第 26 页附录 I 例 6、10、11、16、17 给出擦角和交汇例子。平台用角区相连定义覆盖贴边及端点的情形。[规则参考手册][rrg-los-examples]
5. 找到任意一对有效线就返回 `los: true` 和两条 `[x1,y1,x2,y2]` 格点线段。所有组合失败时返回 `los: false` 和 `losLines: null`。视线有方向。合法摆放的相邻棋子在默认设置下可互相看见。相隔一条有缺口可绕看的墙端也可能有视线，数格距离可以大于 1。参见手册第 16 页 Line of Sight、第 26 页附录 I 例 2、3、6。[规则参考手册][rrg-los-examples]

```text
                o     o、p 是同一条目标边的端点。
            /   |     | 若是阻挡边，且 B 在它右边，这一对线无效。
       /   *    | B   * 若有障碍进入两线中间，也会挡住。
   s ---------- p    s 是攻击方占格的一个角。
```

同一个棋子或同一格没有可画的自测视线，数格仍可为 0。两个不同对象的占格存在重叠时，视线只尝试不同格子的配对。用坐标测量只选格子，站在该格的棋子仍按其他棋子处理。数格和视线各自找组合，两个结果可以来自不同占格。能力使棋子进入阻挡地形、占据相同格子或改变挡线规则时，由玩家按能力处理。相关例外见 FAQ 第 3 页 Massive、第 13 页 Blocking Terrain、第 14 页 Companions。[官方 FAQ][faq]

攻击门时，测量忽略目标候选格内的棋子占用，其他格照常判断遮挡。[契约第 12 节](CONTRACT.md#可攻击的标记物和门)

## 内容包设置

`settings.geometry` 整段可省略，未填的字段用默认值。

| 字段 | 默认值 | 其他取值与差别 | 默认值依据 |
|---|---|---|---|
| `diagonal` | `"oneRoute"` | `"bothRoutes"` 要求两个直角路线都通，用于要求完全留出拐角的规则。 | 手册第 19 页和附录 II 允许经过单个拐角。 |
| `blockLosCorners` | `true` | `false` 允许从被夹住的交汇格点擦过，也跳过端点角区检查。只影响视线。 | 手册第 16 页和附录 I 例 16 禁止穿过封住的交汇角。 |
| `allowLosGrazing` | `true` | `false` 时，两条线的中段碰到障碍边或障碍格的边或角也挡线。端点仍按角区和目标边判定。只影响视线。 | 手册附录 I 例 8–11 允许沿边和擦角。 |

## 后端调用

`Tactable.Geometry` 是 .NET 10 类库。用房间当前 `width`、`height`、`terrain`、`edges` 和棋子列表建一个 `BoardGeometry`。把边的 `id`、`kind`、当前 `open` 传给 `MapEdge`。把已上场棋子的 `id`、座位和占格传给 `Figure`，矩形的占格为从 `(x,y)` 起的 `w × h` 格。上场的其他棋子也要传入。内容包设置用 `GeometrySettings`。对象构造时读取这份快照，门或棋子状态变化后用当前数据重新构造。

```csharp
using Tactable.Geometry;

var board = new BoardGeometry(3, 1, ["..."], [],
    [new Figure("a", "p1", [new Cell(0, 0)]),
     new Figure("b", "p2", [new Cell(2, 0)])]);

var cells = board.Reach("a", 2);
var measure = board.Measure(MeasureTarget.ForFigure("a"), MeasureTarget.ForFigure("b"));
var byCell = board.Distance(MeasureTarget.At(new Cell(0, 0)), MeasureTarget.At(new Cell(2, 0)));
```

`Reach` 的列表包进 `QueryReach` 的 `{cells}`。 `Measure` 的结果可直接映射到契约的同名字段。`Distance` 和 `IsAdjacent` 只走数格计算。地图外或未找到棋子时，测量返回空距离、空线和两个 `false`。库只对输入快照做计算，房间和座位日志由调用方记录。

## 用例

`tests/Tactable.Geometry.Tests` 用原创 ASCII 小地图和契约边 ID。覆盖移动花费、占格停留、地形、墙、门、阻挡边、地图边界、拐角设置、视线方向、穿格、擦边和大型棋子。

[rrg]: https://cdn.svc.asmodee.net/production-fantasyflightgames/uploads/2026/09/swi01_rules_reference.pdf
[rrg-count]: https://cdn.svc.asmodee.net/production-fantasyflightgames/uploads/2026/09/swi01_rules_reference.pdf#page=9
[rrg-los]: https://cdn.svc.asmodee.net/production-fantasyflightgames/uploads/2026/09/swi01_rules_reference.pdf#page=16
[rrg-move]: https://cdn.svc.asmodee.net/production-fantasyflightgames/uploads/2026/09/swi01_rules_reference.pdf#page=19
[rrg-los-examples]: https://cdn.svc.asmodee.net/production-fantasyflightgames/uploads/2026/09/swi01_rules_reference.pdf#page=26
[rrg-move-examples]: https://cdn.svc.asmodee.net/production-fantasyflightgames/uploads/2026/09/swi01_rules_reference.pdf#page=27
[faq]: https://cdn.svc.asmodee.net/production-fantasyflightgames/uploads/2026/09/swi_faq_v4.pdf
[faq-los]: https://cdn.svc.asmodee.net/production-fantasyflightgames/uploads/2026/09/swi_faq_v4.pdf#page=15
