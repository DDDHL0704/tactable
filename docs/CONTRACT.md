# 前后端接口契约 v0

前端（`clients/web`，Claude）和后端（`src/`，Codex）都按这份写。要改契约，先改这份文档，PR 里写明改了哪条；破坏性改动要在 PR 标题加 `[契约]`。

字段名一律 camelCase，JSON 传输。

## 1. 基本约定

- 后端：ASP.NET Core（.NET 10）+ SignalR，存储用 SQLite（`data/tactable.db`），图片等资源存 `data/assets/`。`data/` 不进 git。
- 默认端口：后端 `http://127.0.0.1:5288`，前端开发服务器 `5276`。
- 玩家身份：浏览器生成 `playerId`（UUID，存 localStorage）加昵称。没有账号和密码。
- 服务器说了算：所有状态改动走 SignalR 的 `Do(op)`；骰子只由服务器掷；暗牌只在服务器上。
- 每次状态改动后，服务器给房间里每个连接各推一份按座位过滤后的完整 `TableView`。状态量小（几百个对象），不做增量。

### 固定随机回放

仅服务端在专用 `Replay` 环境启动并设置非空 `TACTABLE_REPLAY_SEED` 时，骰面、洗牌、随机抽取和随机目标才使用固定序列。影响候选排序的实例编号按创建顺序生成，房间码继续使用安全随机数。该设置只供本机独立回放进程使用。玩家 API 没有设置种子的参数。相同后端、初始数据、种子和串行操作顺序下可复现游戏结果。

## 2. 坐标和地图

- 格子 `(x, y)`：x 向右、y 向下，从 0 开始。
- 格点 `(i, j)`：格子 `(i, j)` 的左上角。格子 `(x, y)` 的四个角是 `(x,y) (x+1,y) (x+1,y+1) (x,y+1)`。
- 边的 id：
  - `h:x,y`：格点 `(x,y)` 到 `(x+1,y)` 的横边，也就是格子 `(x,y)` 的上边。
  - `v:x,y`：格点 `(x,y)` 到 `(x,y+1)` 的竖边，也就是格子 `(x,y)` 的左边。
- 地形用字符串数组表示，每行一个字符串，每个字符一格：

| 字符 | 含义 | 能进入 | 挡视线 | 挡数格 |
|---|---|---|---|---|
| `.` | 普通 | 能 | 否 | 否 |
| `~` | 困难地形，进入多花 1 点 | 能 | 否 | 否 |
| `#` | 阻挡地形 | 不能 | 挡 | 挡 |
| `x` | 不可通行（坑洞等） | 不能 | 否 | 否 |
| `_` | 地图外 | 不能 | 挡 | 挡 |

- `wall` 墙、`blocking` 阻挡边和关闭的 `door` 门都挡移动、数格和视线。`door` 的 `open` 为 `true` 时放行。`impassable` 不可通行边只挡移动和推动，数格、相邻和视线可跨过。
- 地图可加 `tileCells?: Record<string, [number, number][]>`。每个键是地图上一个板块实例的显示名，重名板块须各自编号。每块至少有一个有效格，同一格不能重复归属。选项同时标明该板块第一个格子的位置。
- 地图可加 `interiorCells: [[x,y], ...]` 标出室内格。坐标必须是图内有效格。战役中巨型棋子的完整底座不得进入这些格，遭遇战不受此限制。没标的格按室外处理。
- 地图可加 `lookoutCells: [[x,y], ...]` 标出瞭望格。视线或数格的任一端在瞭望格上时，忽略墙和沿途棋子。门、阻挡边和阻挡地形照常。只影响视线和距离，隔着墙的格仍不相邻，也走不过去。普通近战、默认互动、爆炸、标记控制，以及内容里写 1 格的距离，都按“同格或相邻”判，不能隔墙。延伸近战、远程和写 2 格以上的按数格。
- 地图可加 `terrainOverrides: [{cells, terrain, seat?, unitDefIds?, trackerId?, minValue?, movementOnly?}]`。每格写 `[x,y]`，须在地图内且原地形可用。覆盖值可用 `.`、`~`、`x`、`#`。同格有多个匹配项时取最后一项。开启 `movementOnly` 时只影响移动。后续阶段地图同样支持。
- 边可加 `passThrough: [{seat?, unitDefIds?, trackerId?, minValue?, adjacent?, adjacentGroup?, openForAll?, tokenDefIds?, movementOnly?}]`。任一条匹配时可穿过该边，门的开关状态仍按原字段记录。`trackerId` 指双方各一份的计数器时，看发起棋子那一方的数值。`adjacent: true` 要求发起棋子占据该边任一侧的格子。移动按每一步出发前的占格检查，数格和视线按发起棋子当前占格检查。
- 多段门可在各段的 `passThrough` 中填写相同的 `adjacentGroup`（本图内非空分组名），仅限 `kind: "door"` 且 `adjacent: true`。发起棋子贴着组内任一段，即满足相邻要求。阵营、标记物等其他限制仍按所穿过的门段判定。省略时只看本段。
- 门的相邻规则可加 `openForAll: true`。指定一方只要有一枚在场棋子贴着该门，所有人移动、数格、判断视线和落点时都视作门已打开。省略时仍检查发起棋子。
- `tokenDefIds` 是非空的标记物定义 ID 数组。边两侧的格子须各有一枚同定义的公开正面标记，且该定义在数组中。两方都能看见、正面朝上的标记才生效。标记的移动、翻面和移除会即时更新条件，同时控制移动、推动、数格、相邻和视线。
- `movementOnly: true` 只放行移动和推动，数格、相邻和视线仍被这条边挡住。
- 两种例外里的 `seat` 和 `unitDefIds` 限定发起棋子的座位和单位定义 ID，可同时使用。用 `trackerId` 时要一起给整数 `minValue`，规则仅在该公开计数器达到阈值时启用。从坐标发起的测量只使用无棋子限制的规则。
- 门边可写 `openSeats`，值是由 `"p1"` 和 `"p2"` 组成的数组。只允许列出的座位用互动打开，空数组允许零个座位。写了 `openSeats` 时以它判定开门权限。省略时两方都有开门资格，仍受 `locked` 限制。关着的门无论谁能开，几何阻挡都相同。

```json
{
  "id": "demo-map-1",
  "name": "演示地图",
  "width": 12, "height": 10,
  "terrain": ["____........", "..."],
  "edges": [{ "id": "h:3,4", "kind": "wall" }, { "id": "v:6,2", "kind": "door", "open": false }],
  "background": { "assetId": "a1b2", "x": 0, "y": 0, "w": 12, "h": 10, "opacity": 0.8 },
  "images": [{ "assetId": "c3d4", "x": 0, "y": 0, "w": 4, "h": 4, "rotation": 90 }]
}
```

- `images`（可选）：地图板块贴图。玩家把自己扫描或拍照的板块图按格子坐标摆上去，`x y w h` 以格为单位，`rotation` 只取 0、90、180、270，绕贴图中心转。有贴图时前端以贴图为底，地形和墙只画半透明标注，可以开关。后端只负责原样保存和返回这个字段。

## 3. 几何辅助（由 TB 线实现，细节写进 `docs/geometry.md`）

都是提示，不强制。

- **移动**从棋子所在格出发，可走 8 个方向。进入一格花 1 点。困难地形加 1，格子里有敌方棋子再加 1。大底座只看这一步新进的格，已经压着的不再收，同一步每类只收一次。离开后再进去照常收。有其他棋子的格子不能停留，进入后至少要剩 1 点。不能进 `#` `x` `_`，不能跨墙、关门、阻挡边和不可通行边。
- **数格**同样走 8 个方向，每步 1。不能跨墙、关门和阻挡边，不能穿 `#` `_`。棋子、困难地形和 `x` 不影响计步。
- 数格距离为 1 时，双方**相邻**。
- 测**视线**时，从攻击方所占某格的一个角，向目标所占某格两个相邻的角各画一条线。两条线及其中间区域都要畅通。墙、关门、阻挡边、`#` 和 `_` 格的内部、攻防双方以外的棋子占格内部都挡线。连接两目标角的边也会挡线，条件是该边挡路且起点与目标格在该边两侧。
- **大型棋子**数格时取双方所占格之间的最小值，视线在所有组合里找。移动辅助 M1 只支持 1×1。
- **几何设置** `settings.geometry` 可省略。`diagonal` 同时控制移动和数格，默认 `oneRoute`，拐角两条直角路线通一条就可斜走。`bothRoutes` 要求两条都通。`blockLosCorners` 默认 `true`，阻止视线穿过夹住的角。`allowLosGrazing` 默认 `true`，允许视线擦障碍边角。角区和端点规则见 [几何辅助](geometry.md#视线)。

## 4. REST

| 方法 | 路径 | 说明 |
|---|---|---|
| GET | `/api/health` | 健康检查，返回版本号和提交号 |
| GET | `/api/packages` | `[{id, name, nameZh?, version}]`，中文名为空时省略 `nameZh` |
| GET | `/api/packages/{id}` | 内容包 JSON（第 6 节），响应头 `X-Package-Revision` 标识读到的修订 |
| PUT | `/api/packages/{id}` | 新建或整体替换内容包。编辑已有包时，把读到的 `X-Package-Revision` 放入同名请求头。修订过期返回 409 和 `{error}`，保存成功返回新修订响应头。省略请求头时直接替换 |
| POST | `/api/packages/{id}/assets` | multipart 上传一个文件，按文件头判断类型。图片上限 8 MiB，GLB 2.0 模型上限 16 MiB。返回 `{assetId, url}` |
| POST | `/api/packages/import` | 上传 zip（根目录 `package.json` 加 `assets/`），返回 `{id}`。图片和模型字段写 `assets/` 下的相对路径，导入时换成 `assetId` |
| GET | `/api/assets/{assetId}` | 取文件，带长缓存头。GLB 的 `Content-Type` 是 `model/gltf-binary` |
| GET | `/api/rooms` | 没归档、没结算的房间：`[{roomId, code, name, mode, packageId, seats, updatedAt, finished?}]`。已经分出胜负的带 `finished: true`，撤销回对局后不再带 |
| GET | `/api/rooms/{roomId}/package` | 房间开局时的内容包公开快照，不发效果定义 `effects`。已结算房间仍可读取。和 `/api/packages/{id}` 一样支持 gzip、br 压缩和 `ETag`，快照没变时返回 304。未知或已归档的房间返回 404 |
| POST | `/api/rooms` | `{name, mode, packageId, scenarioId, freeSetup?: boolean}` → `{roomId, code}` |
| POST | `/api/rooms/{roomId}/archive` | 结束并隐藏房间 |

`mode` 是 `skirmish`（遭遇战）或 `campaign`（战役）。

上传和导入用 `multipart/form-data`，包含一个文件。资源支持 PNG、JPEG、GIF 和 WebP，单图上限 8 MiB。zip 上限 24 MiB，其中 `package.json` 上限 8 MiB，解开后总量上限 48 MiB。写入和导入都会整体替换同 id 的内容包。

## 5. SignalR：`/hubs/table`

### 客户端调用

| 方法 | 返回 | 说明 |
|---|---|---|
| `JoinRoom(roomId, playerId, nickname)` | `TableView` | 进房间。这个 playerId 之前坐过的座位自动恢复 |
| `TakeSeat(seat)` | `Result` | `seat` 是 `p1` 或 `p2`；已被别人占的座位返回错误 |
| `LeaveSeat()` | `Result` | 让出座位。故事书活动房改为临时旁观，保留绑定和撤销请求 |
| `Do(op)` | `Result` | 所有状态改动（第 7 节） |
| `QueryReach(figureId, mp)` | `{cells: [{x, y, cost, canEnd, difficultExtra, enemyExtra, previous?: {x, y}}]}` | 移动辅助，不改状态 |
| `QueryRoute(request)` | `{viewOrder,ok,steps}` | 只向当前操作席预告一条移动路线，不推送 |
| `QueryMeasure(from, to)` | `Measure` | 测量。`from` / `to` 是 `{figureId}` 或 `{x, y}` |
| `QueryInteractionPreview(request)` | `InteractionPreview` | 本席互动前只读查询，无推送 |
| `QueryLanding({figureId, x, y})` | `{viewOrder, attackTargetIds: string[], effects: {id, label, targetIds: string[]}[]}` | 悬停落点时查询普攻和攻击能力，不推送 |
| `QueryTargetReason(request)` | `{viewOrder, ok, reason?}` | 点查一个对象的首要阻碍，仅回给操作席 |
| `QuerySurgePreview({choiceId, surgeIds})` | `SurgePreview` | 当前花电席试排整组和再加一项后的结果，不推送 |
| `QueryAttackPreview(request)` | `AttackPreview` | 仅向攻击方返回攻击预览，无推送 |
| `QueryCommandPlays(plays)` | `{viewOrder, canSubmit, reason, cards}` | 遭遇战主动出牌预览，只返回给调用的本席，不改状态、不推送 |
| `Activity(kind)` | 无 | 可选。仅接受当前行动席在公开行动阶段且没有待选、撤销请求或剧情部署时发送的 `move`、`attack`、`none`，其余静默丢弃。 |
| `Watching(info)` | 无 | 可选。入座后报自己正在看的演出，看完传 `null`。格式见下文 |
| `Ping(x, y)` | 无 | 广播一次标点，不记日志 |
| `Chat(text)` | 无 | 聊天，进 `view.chat` |

`Result = {ok: boolean, error?: string, seq?: number}`，`error` 是给人看的中文短句。

`Measure = {distance: number | null, adjacent: boolean, los: boolean, losLines: [[x1,y1,x2,y2], [x1,y1,x2,y2]] | null}`。`distance` 为 null 表示数不过去；`losLines` 是格点坐标，供前端画线。

同一连接的 `JoinRoom` 响应和 `View` 推送都有递增整数 `viewOrder`，按服务端生成完整视图的顺序分配。同一房间只应用本连接中更新的视图，包括 `seq` 没变的待选、聊天和座位更新。重新连接后从头比较，忽略旧连接的迟到消息。提交操作仍用 `seq`。

断线会保留座位，`connected` 表示这个玩家当前在该房间有连接。用相同的 `playerId` 再次调用 `JoinRoom` 会恢复座位。一个玩家在同一房间只能坐一个座位，换到空位会释放原位。

故事书活动房从开房起按存档保留席位。战役页后来加入的席主也立即占位。`seats[seat].playerId` 非空就有主，即使 `nickname` 还为空、`connected` 为假，也不能让别人坐。离座后 `you` 为空，原主可以重新入座或重连。在线只按房间连接判断。

故事书活动房按存档席主决定是否要征得同意。对方尚未进房时也挂起请求，原主首次进房能看到，发起方可先收回。临时旁观、回到原席和改昵称不算换席。

`QueryRoute({figureId,x,y,path?,strain?,choiceId?})` 预览当前可走的路。普通移动的落点、指定路线和主动支付疲劳与 `figure.move` 相同。不传路径按最省点路线，同价保留先找到的前驱，不按危险程度另选。已有 `moveLinks` 或 `previous` 时可直接传画好的完整路径，非法路径不改道。插入移动只传当前 `choiceId` 和所选落点，不指定路径。放置不产生沿途事件。越权或不合法回 `ok=false,steps=[]`。

- `steps` 从起点后的第一步到终点。每项 `{x,y,rotate,cost,difficultExtra,enemyExtra,events,skipped}` 按底座左上格定位，给当步花费，已含困难和穿敌加价。按格数移动时每步记 1 格。确定中止之后的步骤标 `skipped=true`，保留底座和转向供画虚线，费用和加价为 0，事件数组为空。
- `events` 每项 `{at:{x,y},kind,sourceId?,sourceLabel?,amount?,possible,targetId?,outcome?,count?}`。离格标实际离开的格，入格标条件命中的新进格。公开响应、伤害、停步分别为 `reaction/damage/stop`。确定伤害给受伤棋子 `targetId` 和预计实伤 `amount`，负伤翻面、退出、击败分别标 `outcome=wounded/withdrawn/defeated`。确定中断时另给 `stop`，`at` 标可停格或退场位置。每格都带数组，隐藏事件不占位。
- 要选择或待判定时标 `possible=true`。过路格受阻要选改道或放置时标在受阻处，不预选退回格。有公开救援或替代时，`outcome` 只表示未获救时的可能结果。后续照画原路和路费，事件只报可能，不继续推算实伤和中断。遍历目标为空时不报响应。
- 巨型棋子终点要推离时，末格只报一个 `push`，`count` 是当前重叠的可推棋子数。推离后本次激活不能再移动。落点和伤害等结算确定，不逐人预报。整段沿途伤害只标可能，不推算倒下。
- 点按和拖动共用本查询。切换局面、棋子、路线、疲劳支付或待选就丢弃旧答复，确认时提交所示路径。响应后按实际棋盘逐步复核。

`QueryReach` 对未部署、已击败或本席看不到的棋子返回空列表。多格棋子按当前朝向计算，坐标和 `previous` 均指底座左上格。路线不含转向，转向后重新查询。`QueryMeasure` 的坐标须在地图内。测量端点是未部署或已击败的棋子时，距离和视线线段为 null，`los` 为 false。

`QueryInteractionPreview({figureId, target: {kind, id}})` 在副本上按 `interact` 校验，不消耗行动、状态或掷骰随机数，不写战报和撤销记录。只有能操作该棋子的一席可查。返回的 `viewOrder` 过期就丢弃。不能执行时返回 `canSubmit=false`、`reason` 和空的选项列表。

```ts
type InteractionPreview = {
  undecided?: true
  viewOrder: number; canSubmit: boolean; reason?: string | null; notes: string[]
  options: {
    actionLabel?: string; // 检定互动的动作名，未追加费用和检定括注。按 label 相同的公开范围给出。
    optionId?: string; // 对应真正的多项互动待选。暗面列举可能检定时不给。仅在同一 viewOrder 下有效，提交前核对收到的候选。
    label: string; result?: string | null
    check?: {
      attribute: string; dice: {dieId: string; source?: string | null}[]
      automaticSuccesses?: 0 | 1 | null; required: number; priorRetained: number
      modifiers: {amount: number; source?: string | null}[]; keeps: boolean
      odds: {pass: number; successMean: number; successes: {value: number; p: number}[]} | null
    }
  }[]
}
```

顺序和名称同 `interact.choose`，单项也返回。暗面标记默认只提示互动。剧本标明公开时显示互动名和检定，仍然不发结果。按正面确定检定时列出所有不同的属性和难度组合，按属性、难度排序，不指出实际分支。当同一互动有多种可能检定时返回 `undecided: true`，各项只作说明，不让玩家选择。普通多选不发。`result` 只说明已公开的用途。免检时省略 `check`。成功数按骰面合并，扣除检定难度后再加上次保留值和额外修正。`pass`、`p` 是 0 到 1 的概率，`successMean` 是累计成功数的期望，`keeps` 表示未通过时是否保留成功。可选付费和重掷只在 `notes` 提示，无法确定分布时 `odds=null`。

`QueryLanding` 的坐标是当前朝向的底座左上格。普通移动由页面从可达格中选，查询只检查能否停留，不扣移动点，不检查剩余行动数。只按操作席可见的棋子和标记计算，已不能攻击、不能停留或无权操作时两列都为空。`attackTargetIds` 对应站在该处的普通攻击。`effects` 沿用 `effect.activate` 按钮的编号和名称，合并各合法落点能接着攻击的目标。不列没有目标或要先掷骰、由他人决定的能力。正在选择攻击前的放置或移动格时，只在 `attackTargetIds` 返回接下来那次攻击的目标。页面以 `viewOrder` 和当前悬停位置丢弃过期结果。

**花电预计**　`QuerySurgePreview({choiceId: string, surgeIds: string[]})` 只接受当前花电待选的编号和本次准备购买的选项编号。按购买顺序传，能重复的项可重复传。已扣过的项不再传，空数组表示从当前骰卡开始试排。不要传 `finish`。

```ts
type SurgePreview = {
  viewOrder: number; ok: boolean;
  preview: string | null; estimate: Roll["estimate"] | null; possible: boolean; possibleReason?: "pendingChoice" | "response" | "hidden" | null;
  options: {
    id: string; canSelect: boolean; reason: string | null;
    preview: string | null; estimate: Roll["estimate"] | null; possible: boolean; possibleReason?: "pendingChoice" | "response" | "hidden" | null;
  }[] | null;
};
```

- `ok=true` 时，顶层是花完整组的结果。`preview` 沿用选项上的短句，`estimate` 沿用骰卡小计。`hit` 表示是否命中，`netDamage` 是扣除格挡后的预计伤害，`netSurge` 是余电。
- `options` 按当前待选的顺序返回每个能力，不含结束。用 `id` 对应按钮。每项独立算在这组最后再加一次的总结果。不能再买时 `canSelect=false`，读 `reason`，预计和短句为 null。
- `possible=true` 时显示“可能”。只计确定的变化。部署或增援按排到该项时的余电检查合法目标，标价已计入总价，只另扣最低补费。此时 `netSurge` 是最多能剩的电，连最便宜的合法组也付不起就不能追加。实际选组、掷骰或响应的结果留待结算。整组和追加项各自判断。`possibleReason` 按下列顺序取第一个原因。
  - `pendingChoice` 表示购买项还要选择、掷骰或有未决分支。按牌区或武器持有人选择横置、重置哪张牌也算，直接指定牌不算选牌。
  - `response` 表示本次有公开响应或伤害替代可能改变结果。已经算入预计的固定修正不另提示。
  - `hidden` 表示按公开规则不能排除暗牌响应。持有与否都给同一提示，不能据此显示对方有牌。
- 只读查询不花电、不答题、不记战报、不存档、不增加步号或撤销点。
- 其他席、过期待选、非法组合都回 `ok=false`，短句、小计和选项均为 null。按 `viewOrder`、待选编号和本地排单顺序丢弃旧回包。同一桌面编辑多次时只采用最后一次查询。实际购买仍交 `choice.resolve`，提交时重新校验。

`QueryTargetReason({figureId, action, target:{kind,id}, weaponId?, effectId?, choiceId?, optionId?})` 只按本席已知局面预查，不扣费或推送。用 `attack`、`interact` 或 `effect.activate`，目标种类为 `figure/token/door/region`。武器用当前武器选项的牌编号，未指定时任一可用即成功。能力用 `action:"effect.activate"` 和按钮的 `effectId`（即 `action.available[].id`），`figureId` 是行动棋子，`target` 是点击的对象。发动前按本席候选和费用判断，能确定时才给建议落点。发动后选目标还要带本次 `choiceId`，只认该能力本席本次的选项，此时不再扣算行动或建议走动。带本次 `choiceId` 时可省略 `effectId`，仅在本席可见且能从该问认出已发动能力的选目标步骤时才可查询，否则返回 `unavailable`。逐个选人时每轮都用最新的 `choiceId`，已经选过的目标不能再选。页面按 `viewOrder`、棋子、操作和目标丢弃过期回复。

- 成功省略 `reason`。目标不可见（包括本席看不见的私有区域）、编号不存在、空地或越权同回 `ok=false` 和 `reason.code=unavailable`，不回显目标。其他失败只给一个结构化原因。页面自己写句子，`sourceLabel` 仅用于本席可见的规则名称。
- 先处理待选 `waiting`、次数用尽 `used`、不可选 `ineligible`、检定资格 `check`（`attribute`），再看 `protected`（`protectorId`）、行动 `action` 和移动点 `movement`，最后看关门 `doorClosed`、距离 `distance`、视线 `sight`。费用和格距给 `current/limit/missing`，无法数格时不报差值。能力选人（发动前和待选中）无法数格时，单独打开一扇门就能数通则回 `doorClosed` 并给该门的 `blocker`，否则回 `distance`，省略 `current` 和 `missing`。目标太近时回 `distance`，当前距离 `current` 小于最短距离 `limit`，省略 `missing`。远程精度在掷骰后比较。可确认的遮挡给 `blocker{kind,id?,x?,y?,edgeId?}`，棋子或地形标格，墙和门标边。
- `positionRelated=true` 表示位置影响判定。可换位时给 `nearest{x,y,cost,usesMoveAction,path:[{x,y,rotate}]}`。先试现有点数，再试花一个移动行动，仍须付得起目标操作。按总路费、步数、行、列取最近格，`cost` 含沿路加价。按费用分层，两次合计最多复核 16 个候选。买点会触发公开响应时不推荐花行动的路线，待选择结束后重查。按本席公开信息沿路径逐步扣点、累计伤害并应用必发限制，再查同一操作。途中强制停步、负伤翻面、退场、出手被禁止或需等待不确定的响应时不推荐这条路。没有可靠落点仍回原因。页面先确认是否走，按 `usesMoveAction` 决定是否先做移动行动，局面变化后重查。查询结果不替代正式提交。

`QueryAttackPreview` 在桌面副本上按声明攻击的规则校验，不扣行动、不改变选择、也不写入房间。仅已入座的攻击方可查。请求对应的视图或选项已改变时丢弃旧结果。不能声明时只读 `canSubmit=false` 和 `reason`。目标有多个合法占格时传所选格。需要选骰时返回 `needsDiceChoice` 和 `odds=null`，选齐后把整组 `attackDice` 带上重查。

遇到必须回答的能力，预览按第一项继续算。真实宣告仍由指定席位选择。`assumed` 按遇到的顺序列出假设，`source` 取待选的能力名或来源名，`seat` 是选择方。查询席看不到选项时省略 `option`，看不到来源时省略整项，没有可见假设就省略数组。合法声明后需要先掷骰或进行检定、攻击提前结束或推算达到上限时，仍可提交，保留武器、距离和目标生命，`odds=null`。

选骰以这次攻击生效的规则为准，包括临时替换。`count` 是总颗数，`options` 是此刻下一颗可选的骰子编号。`limits` 按骰子编号给整组上限，`maxPerColor` 限制整组里同色骰子的总数，颜色不分大小写。两种上限同时生效，省略 `maxPerColor` 时不另限颜色。预览和实际的 `attack.dice` 待选按同一规则拒绝超限选择，说明是哪项上限。

先不带 `attackDice` 查询。成功且没有 `needsDiceChoice` 时，这次预览不用挑骰，直接显示 `attackDice`，即使单位原本有选骰规则也一样。带整组选骰重查成功后不重复发已满足的规则。真实宣告后如果另选了可选效果，以新的待选为准。

```ts
type AttackPreviewRequest = {
  attackerFigureId: string;
  target: { kind: string; id: string };
  weaponCardId?: string;
  cell?: { x: number; y: number };
  attackDice?: string[]; // 先选骰的攻击，玩家选好的骰子
};
type AttackPreview = {
  assumed?: { source: string; seat: "p1" | "p2"; option?: string }[];
  viewOrder: number;
  canSubmit: boolean;
  reason?: string;
  weapon: { cardId?: string; name?: string; type: "melee" | "ranged"; reach?: number };
  distance: number | null;
  requiredAccuracy: number | null; // 近战没有门槛时为 null
  attackDice: { dieId: string; source?: string }[];
  defenseDice: { dieId: string; source?: string }[];
  removedAttackDice?: { dieId: string; source?: string }[];
  removedDefenseDice?: { dieId: string; source?: string }[];
  modifiers: { field: "damage" | "surge" | "accuracy" | "block" | "evade" | "pierce" | "dodge"; amount: number; source?: string }[];
  surges: { cost: number; label: string }[];
  targetHealth: { left: number; max: number } | null;
  odds: null | {
    hit: number;              // 0 到 1
    fullDodge: number;        // 被完全避开的概率
    accuracyMean: number;
    surgeMean: number;        // 抵消后可用的
    damageRolledMean: number;
    blockMean: number;
    damageMean: number;       // 按伤害最高的花法花电，未命中按 0
    damage: { value: number; p: number }[];
    defeat: number | null;
  };
  needsDiceChoice?: { count: number; options: string[]; limits: Record<string, number>; maxPerColor?: number };
  notes: string[];            // 没算进去的，例如可选重掷、对方可能的反应
};
```

合并相同骰面结果，按可用电选净伤害最高的组合，同伤害优先命中。未命中按零伤害计。均值中的掷出伤害只算骰面，格挡计入固定修正，尚未扣穿透。预览不预测双方后续可选响应。

`QueryCommandPlays` 只接收一个数组参数，格式同 `card.playCommands.plays`，即已选的 `[{cardId, figureId?}]`，初始传 `[]`。须已入座。手牌面板打开、已选项改变或收到新视图时按需查询。只采用当前连接、当前选项和最新 `View.viewOrder` 对应的结果，过期就丢弃重查。撤销、重连后按新视图重查。

- `viewOrder` 是本连接现有的视图顺序。`canSubmit` 表示当前已选的整批能否提交，空数组为 false。`reason` 为拒绝原因，成功时为空。不能主动出牌或已选牌失效时可返回空的 `cards`。响应、取消和后续选模板仍走原待选。
- `cards` 按本席手牌及可借用的指令牌实例返回 `{cardId, playable, figureIds, withoutFigure, reason, queueOnlyFigureIds?}`。`playable` 表示加上这张牌就可以提交。`figureIds` 是可用的棋子实例，`withoutFigure` 为 true 时直接省略棋子。不能直接打出时，`reason` 给最接近可用的棋子被拒的原因。
- `queueOnlyFigureIds` 仅在存在可先加入组合的棋子时发送。这些棋子也要点亮，加入后重查，用 `canSubmit` 控制整批提交。一次查询最多试 64 次补牌，达到上限时保留可能的组合。实际出牌仍由服务端按提交时的局面校验。

轮到哪方通过双方的 `View.activationTurn` 同步。当前激活通过 `View.activation` 同步。它包含 `groupId, seat, figureId, actionsLeft, doneFigureIds`。没有当前激活时可省略或为 null。部署组同时同步 `activationTokens` 和 `activationsUsed`。生命补偿通过棋子实例的 `health` 同步。

### 服务器推送

| 事件 | 内容 |
|---|---|
| `View` | `TableView`，每次状态变化后推给每个连接（按座位过滤） |
| `ActivityChanged` | `{seat, seq, kind}`，同房间除发送连接外都收，含旁观。只表示挑路线、挑攻击或清除，不含目标。动向改变立即转，仍在挑选时页面每 5 秒续报。同连接同席同一步的同值动向距上次转发不足 1 秒才丢弃，`none` 始终立即转。不保存、不记战报、不推进步号。页面只接受当前步当前席，换步、换人、掉线、收到 `none` 或 10 秒未更新即清除。 |
| `WatchingChanged` | `{kind, batchId?, index?, total?}`，仅同房对席接收。`{kind: null}` 表示清空 |
| `Pinged` | `{seat, x, y}` |
| `RoomArchived` | `{roomId}`，归档成功后通知该房间的所有在线连接。排在该连接此前已入队的推送之后 |
| `SeatTransferred` | `{campaignId, roomId}`，只通知这场战役中原席主的旧连接。收到后关闭该连接，停止重连和补发，处理见第 12 节 |

### 对方的播放进度

`Watching(info)` 的 `info` 与推送同形。`kind` 为 `attack`、`check`、`move`、`story`、`briefing`、`round` 或 `null`。`batchId` 是非空白字符串，最长 64 个字符。`index` 从 1 开始，和 `total` 都是可选的正整数，同时传时不能超过总数。传 `null` 或 `{kind: null}` 都结束播放。旁观者不收不发。

- 无批次只放行公开简报和换轮 `Watching({kind: "round"})`。公开简报单独报 `Watching({kind: "briefing"})`，不带批次、序号和总数。只用于故事书房间的公开简报。
- 公开剧情报 `Watching({kind: "story", batchId})`，用事件 `seq` 对应战报的批次。没有批次、无法核对事件或同批有任何一条剧情不对双方可见时，按没在看处理。私密剧情或无法确认时直接报 `Watching(null)`。
- 检定、攻击、移动都要带上战报的 `batchId`，例如 `Watching({kind: "attack", batchId, index: 2, total: 3})`。缺批次或接收方看不到这批、相关明细、骰卡或移动时按没在看处理。检定还要有可见的检定结果行和骰卡，停在重掷待选时先报 `Watching(null)`。已撤销的记录不作依据。
- 按没在看处理时，只清空之前的提示。已经空闲时不发消息，不保留种类和次数。限流后再发和重连补发时按当前可见范围重新核对。

每席任意 1 秒内最多转发 5 次，超出时只保留最后一份，到时自动补发。刷新、断线、离座或换房清空本席进度。新连接恢复座位或刚入座时，若对方正在看，服务器向该连接补发当前进度。请在 `JoinRoom` 前注册监听，进房响应返回前也可能收到。换房、离座或掉线时清掉本地提示。

进度只存在房间内存里，不改 `seq`、战报、存档或撤销。没有消息就照常显示等待栏，双方均可独立操作。

## 6. 内容包

```json
{
  "id": "demo", "name": "Demo Pack", "nameZh": "演示内容", "version": 1,
  "settings": { "geometry": { "diagonal": "oneRoute", "blockLosCorners": true, "allowLosGrazing": true } },
  "dice": [
    { "id": "atk-a", "name": "Attack A", "nameZh": "攻击 A", "color": "#c0392b", "pool": "attack",
      "faces": [ { "damage": 1, "surge": 1 }, { "damage": 2 }, { "accuracy": 2, "damage": 1 }, {}, {}, {} ] }
  ],
  "conditions": [ { "id": "stun", "name": "Stun", "nameZh": "眩晕", "textZh": "回合结束时移除此状态。", "color": "#8e44ad" } ],
  "units": [
    { "id": "u-trooper", "name": "Infantry", "nameZh": "步兵", "textZh": "步兵可以移动一格。", "side": "p1", "image": "assetId 或空",
      "model": "模型资源编号",
      "figures": 3, "size": { "w": 1, "h": 1 }, "health": 3, "strain": null, "speed": 4,
      "defense": ["def-a"], "attack": { "type": "ranged", "dice": ["atk-a", "atk-b"] },
      "surges": [ { "cost": 1, "damage": 1 }, { "cost": 1, "pierce": 1 }, { "cost": 1, "text": "Apply stun.", "textZh": "附加眩晕。" } ],
      "cost": 6, "notes": "" }
  ],
  "cards": [
    { "id": "c-move", "name": "Quick Advance", "nameZh": "快速推进", "deck": "command", "cost": 1, "image": null,
      "text": "Move one space.", "textZh": "移动一格。" }
  ],
  "tokens": [ { "id": "t-crate", "name": "Supply Crate", "nameZh": "补给箱", "color": "#f1c40f", "image": null, "model": "模型资源编号" } ],
  "tiles": [ { "id": "tile-01", "name": "板块 01", "assetId": "c3d4", "w": 4, "h": 4 } ],
  "maps": [
    { "id": "demo-map-1", "name": "Depot", "nameZh": "仓库", "width": 2, "height": 2, "terrain": ["..", ".."], "edges": [] }
  ],
  "scenarios": [
    { "id": "s1", "name": "Depot Patrol", "nameZh": "仓库巡视", "mapId": "demo-map-1",
      "tokens": [ { "defId": "t-crate", "x": 1, "y": 1 } ],
      "zones": [ { "seat": "p1", "name": "部署区", "cells": [[0,0],[1,0]] } ],
      "notes": "胜利条件、特殊规则等，玩家自己写" }
  ]
}
```

- 内容包本身和 `dice[]`、`conditions[]`、`units[]`、`cards[]`、`tokens[]`、`maps[]`、`scenarios[]` 可带 `nameZh`。前端有 `nameZh` 时优先显示中文名，悬停提示原名。服务器从定义生成标签和日志时也优先用去掉首尾空白的中文名，中文名为空时用原名。
- `GET /api/packages/{id}` 的每个 `scenarios[]` 项都返回 `hasScript: boolean`，表示场景是否关联剧本定义；剧本正文仍不随该接口返回。
- 状态的 `grantedTags?: string[]` 给持有棋子增加临时特性。数组非空，编号非空且不重复。效果、互动、速度和指令牌使用资格按棋子当前状态合并特性，状态移除后失效。组军和部署组仍读原定义，指令牌不读取旧备注中的标签。
- 状态可设 `preventVoluntaryExit: true`，持有棋子不能主动离格。设 `preventAdjacentSmallEnemyExit: true` 时，敌方小型棋子不能主动离开与持有者相邻的格子。按每一步的起点判定，包含经过格和主动效果移动，允许进入后停下。均不影响推动或攻击，不改变移动点。
- 状态定义的 `preventSurgeAbilities: true` 禁止持有者在攻击中购买电能力，保留骰面和结算统计。`preventSpecialActions: true` 禁止特殊行动及消耗行动的单位、卡牌和状态能力，含付费指令。两项均默认关闭，不影响普通攻击和移动。
- 状态定义可填 `category?: string`，例如 `harmful` 或 `beneficial`。类别按编号原值匹配。省略时视为无类别。
- `conditions[]`、`units[]`、`units[].surges[]` 和 `cards[]` 可带 `textZh`，分别填写状态说明、单位能力说明、电效果说明和整张卡的中文文字。前端在放大预览里显示 `textZh`。
- `nameZh` 和 `textZh` 都是可选字符串。值为 `null` 或缺省时，GET 响应省略该字段。
- 单位可带 `source?: string`，填中文出处名。缺省、`null` 或全空白时，GET 响应省略该字段。
- 单位可带 `cardId?: string`，填写同一内容包中已有的卡牌定义编号，用于显示完整卡面。缺省、`null` 或全空白时，GET 响应省略该字段。
- 单位的 `side` 是战役里的座位分工，可省略或填空值，表示两边都可用。遭遇战不看 `side`，两边都能选任意阵营，一支军队能否混编由组军检查按 `faction` 判断。
- 单位可填 `ignoreMissionAffiliation: true`，让该单位跳过剧本按控制座位或阵营筛棋子的规则。标记控制也跳过该单位，可以用单位定义或小组编号直接指定。战斗、卡牌效果和操控权限仍用棋子的正常归属。
- 单位可填 `faction?: string` 记录部署牌阵营，和控制座位 `side` 各自独立。`tags?: string[]` 记录单位特性编号。效果匹配标签时合并 `tags` 和原有的 `notes` 标签，按原值匹配。
- 单位可填非空 `printedName` 作为牌面名称，供同名部署组筛选。未填时使用 `name`，不根据显示名或组号推断。
- 单位可填 `mode: "skirmish" | "campaign"`，限制玩家在哪种房间通过 `group.create` 或 `plan.apply` 加入该单位。缺省或填 `null` 时两种房间均可使用。剧本按自己的开局与部署规则布置棋子。
- 单位的 `cost` 是整组部署费用。`reinforceCost?: number` 是补回一枚棋子的费用，省略时不能增援。费用是非负整数。独特单位填 `unique?: true`，按单位定义的 `name` 识别同一角色。
- 无对应部署牌的剧情单位可填 `hasDeploymentCard: false`，供效果目标筛选。普通部署组缺省视为有部署牌。英雄和同伴按组实例识别。
- 单位可用 `rank?: "regular" | "elite"` 记录部署牌的普通或精锐等级。
- 单位可用 `movementCostExemptions?: string[]` 忽略固定的额外移动点费用。`difficultTerrain` 忽略困难地形费用，`hostileFigure` 忽略敌方占格费用。地图上的该单位棋子随时适用，增援落位后立即生效。格子是否能通过或停留仍按原规则判断。
- `massive?: boolean` 标记巨型单位，省略时视为 false。移动时可穿过阻挡和不可通行地形及对应地形边，困难地形和敌方占格不加费。墙和关闭的门仍挡路，不能经过其他巨型棋子的占格。移动结束和部署落位时可推离非巨型棋子。向巨型棋子或从巨型棋子画视线时，沿途棋子不挡线，沿途阻挡地形仍挡线。巨型棋子所在的阻挡格可作视线和测距端点。这些规则不授予机动关键字。
- 单位可填 `allySpeedBonus: {tag, amount}`。`tag` 是非空标签，`amount` 是正整数。来源在场且未失能时，其他同方、带指定标签的棋子速度增加 `amount`。同一来源定义只加一次。普通移动和插入移动都按当前盘面计算，不再另配激活开始的速度修正。
- 单位可填 `attributes?: Record<string, string[]>`。键是检定属性的编号，值是骰子编号列表。负伤面可填 `wounded?: {health?, strain?, speed?, attack?, defense?, attributes?, surges?, textZh?, notes?}`。字段格式和健康面相同，`strain` 填耐力。省略的字段从健康面取值。整项数组或对象以负伤面的值替换。没有能力时用空字符串，没有电效果时用空列表。
- 单位可填 `immuneToCardEffects?: string[]`，列出本包中无法影响该单位的卡牌定义编号。健康面和负伤面共用该列表。
- 单位可填 `fixedAttributeSuccesses?: 0 | 1`。当前单位面没有所需属性的骰池时，普通单位填 0，精英单位填 1。适用于互动检定、剧本 `figure.test` 和效果 `test`。固定检定不掷骰，不消耗专注。没有属性骰池且省略该字段时，该单位无法进行此项检定。
- 卡牌可带 `side`（`p1` 或 `p2`），供前端在战役里按座位筛选。遭遇战的指令牌和升级牌不按 `side` 筛。
- 物品牌可带 `itemCategory: "armor" | "weapon" | "equipment"`。可再用 `itemLimitGroup` 把不同定义的物品归入同一个关前携带限制组，每名英雄每组最多携带 1 件。关前整理和旧内容的处理见第 12 节。
- 战役武器牌填 `itemCategory: "weapon"` 及 `weapon: {attack, surges?, modificationSlots?, traits?}`。`attack` 与 `surges` 沿用单位的定义。骰池至少有一颗攻击骰或一组自选攻击骰。省略 `surges` 时武器没有自带电能力。改装槽为非负整数，默认 0。`traits` 是该武器的特性编号。
- 改装牌填 `modification: {weaponType, traits}`。类型填 `melee` 或 `ranged`，只可装到同类型武器。特性用内容包约定的小写编号，例如 `["sight"]`。同一武器的改装不可重复使用任一特性。通用的「改装」特性不用填。改装牌省略 `itemCategory`，不计入携带上限。
- 场景的 `scenarios[].tokens[]` 可带 `name`、`nameZh`，写这枚标记在本场代表什么，例如 `{"defId": "t-crate", "x": 1, "y": 1, "nameZh": "监视器"}`。服务器拿它当 `TableView.tokens[].label`，日志、提示和互动名也用它。不填时用标记定义的名字。看不到正面的一方仍收到“暗面标记”。前端显示标记名时用 `label`，不要再用标记定义的名字盖掉。
- 遭遇战终端的标记物定义填 `tokens[].kind: "terminal"`。旧包未填类型时也识别定义编号 `terminal`。
- 通用补给箱的标记物定义填 `tokens[].kind: "crate"`，供第 12 节领取操作识别。字段可省略。
- 标记物定义可加 `tokens[].blocksSight: true`。公开、正面、未被携带的标记物所在格遮挡穿过该格的视线，也参与共角遮挡。仍可从该格看出或看到该格。移动、推动、数格和相邻不受此字段影响。多枚叠放时只要还有一枚生效，该格就继续遮挡。
- 标记物可独立配置 `tokens[].blocksDistance: true`。与遮挡视线的公开、正面、未携带要求相同。数格可以从该格出发或到达该格，不能穿过，可以绕行。此项不改变移动路径。
- 战役标记物可配置 `entryCost: {seat: "p1" | "p2", points: 正整数, attribute?: 属性名}`。只对该阵营主动花移动点进入公开、正面、未携带的标记格生效。平移和转向只看新覆盖的格子，取其中最高的标记费用替代基本入格费用，敌方占格附加费仍按原规则处理。推动和按格数移动不扣此费。
- 指定 `attribute` 时，当次激活的棋子可用 `interact` 对自己做一次免费检定，目标为 `{kind:"figure", id:figureId}`。互动选项的 `targetIds` 和 `targetLabels` 给出自身编号及检定说明。同一标记定义共享一次机会，零成功也计次。最终成功数逐点抵扣本次激活每一步的该项费用，最低为零。移动点用完后仍按 `figure.move` 的 `enabled`、`cellOptions` 和 `rotationOptions` 展示免费移动。
- 标记物定义可加 `tokens[].terrain`，取 `~`、`x` 或 `#`。公开且正面的标记随当前位置增加地形限制，叠放时取较强限制，再按第 2 节应用单位覆盖。移走、移除或翻回暗面即取消限制。攻击该标记时可以测量到它占据的阻挡格。
- 标记物定义可加 `tokens[].neutralFigure: true` 表示中立单位。公开、正面朝上且未被携带时，该格按棋子挡视线。经过不额外收费，移动、推动、放置或部署棋子都不能停在上面。攻击与互动仍由任务另行指定。若同时设 `transparentToSight: true`，只豁免中立单位本身的视线遮挡，仍占格。
- 标记物定义可加 `tokens[].hostileFigure: true`。占格和视线同中立单位。双方按穿过敌人计算移动费。这类单位在区域内或在标记物同格、相邻格时阻止双方取得通常的控制收益，自身不获得收益。彼此不敌对。标记转换为棋子时，原格不受该标记自身占位影响。
- 标记物定义可加 `tokens[].preventVoluntaryStop: true`。标记公开、正面朝上且未被携带时，主动移动或转向结束后的完整底座不得覆盖该格。可经过该格，照常计算移动费用并触发入格效果。推动和被推离不受此限制。
- 标记物定义可加 `tokens[].edgeDeploymentSeat: "p1" | "p2"`。公开、正面且摆在地图外缘上的标记物可作该座位的启用部署点。外缘格须与地图外或通向地图外的空白格共边。移走、移除、翻面或拿起时随桌面更新。剧情 `activeDeployment: true` 和省略位置的状态阶段部署、增援会读取这些部署点。
- 可携带的任务标记定义填 `tokens[].kind: "objective"`。标记实例的携带关系保存在房间里。
- 按规则参考手册第 22 页，任务标记和终端只有在定义显式填写 `allowVoluntaryDrop: true` 时，携带者才能提交 `token.drop`。缺省或填 `false` 均拒绝主动放下。指定地点交付及弃置换奖励仍走对应互动或效果。负伤、击败、伤害门槛和剧本事件引起的掉落仍按各自规则结算。
- 任务标记定义可加正整数 `dropOnDamage`。携带者单次实际承受的伤害达到门槛时，标记掉在受伤时的占格内。多格沿用 `token.chooseDropCell`。伤害和掉落在同一批次保存和撤销。手动修正伤害仍走原有流程。
- 标记定义可填 `backImage` 和 `backColor`。背面图沿用 `image` 的资源编号及 ZIP 路径格式，颜色沿用 `color` 的格式。字段都可省略。
- 桌面的 `TableView.tokens[]` 随可见实例返回背面字段。暗面实例按原有权限隐藏正面。前端按投影的 `faceUp` 决定是否使用背面图和颜色，两项都缺省时画默认背面。剧本 `token.assign` 分配正面时保留原实例的背面。
- 没有剧本的桌面（含遭遇战）也遮暗面标记。不知道正面的一方和旁观者收到 `defId: null`、`label: "暗面标记"`、`color: null`，不发 `health`、`damage` 和 `terrain`，日志只写“暗面标记”，互动和攻击候选也不透露它是哪种标记。
  - 谁知道正面：手动暗放的一方，和把它翻回背面的一方，仍收到 `faceUp: false` 和真实的 `defId`、`label`、`color`。翻到正面后双方都看得到。场景里写 `faceUp: false` 的标记开局就暗放在桌上，双方都不知道正面。没有剧本的战役桌面里，指挥官方始终知道。
  - `skirmishControl` 配了 `backPoints` 的计分标记两面都公开，朝下时照常发定义。
  - 旧存档里已经朝下的标记没有记录是谁放的，双方都看不到正面，翻开即可。
- 标记物定义可加 `tokens[].twoSided: true`，表示两面都公开。没有剧本的桌面上，它朝下只表示状态，`faceUp: false` 时照常发 `defId` 和 `label`，前端按 `backImage`、`backColor` 画另一面。按 `tokenDefIds`、`nearToken` 筛选时朝下的也算，要分两面就加 `tokenSide`。
- `tiles`（可选，缺省为空列表）：板块贴图库。玩家导入自己的板块图，标好占几格（`w`、`h`），地图编辑器从这里拖到地图上，落成地图的 `images`。后端只负责原样保存和返回，zip 导入时把 `assetId` 处的 `assets/` 相对路径换成资源编号。
- 骰面字段：`damage` `surge` `accuracy` `block` `evade` `dodge`，没写的算 0；可加 `label`。每颗骰 6 面。
- `pool` 是 `attack` 或 `defense`，只用来给前端分组。
- `attack` 可填 `reach`（近战能打到的距离，默认 1）、`rerolls`（攻击骰重掷次数，默认 0）、`focusDie`（专注追加的绿色攻击骰编号）。没有填写 `focusDie` 时，服务器在攻击骰中找编号或颜色为 `green` 的骰。
- `attack.diceChoice` 可填 `{count, limits, maxPerColor?}`，为自动攻击选择基本攻击骰池。`count` 是总颗数，`limits` 用攻击骰编号作键、用正整数写每种骰的上限。可选的 `maxPerColor` 是每色最多可选的颗数，取 1 到 `count`。启用时每种候选骰都须有 `color`，大小写不同的同一颜色值合并计数。编号和颜色上限合起来必须够选。服务器逐颗发 `attack.dice` 待选，达到编号或颜色上限的骰从候选去掉，只剩一种时自动补齐。专注和其他效果在基本骰池之外修正骰数。省略 `diceChoice` 时用 `attack.dice`。
- `surges` 是单位能用电买的能力。每项的 `cost` 是花费，自动攻击只提供正费用的能力。`maxUses` 可填正整数，表示本次攻击最多购买该项的次数，缺省为 1。伤害和穿透用 `damage` 和 `pierce`。可选数值还有 `accuracy`、`recoverDamage`、`recoverStrain`、`blast` 和 `cleave`，缺省为 0。用 `condition` 指向包内状态。默认加给受击棋子，`conditionOnAttacker: true` 加给攻击者。只填 `text` 或 `textZh` 的能力由玩家手动处理。

### 自动效果定义（P0）

内容包可以省略 `effects`。省略时按旧内容包导入，平台不会因为缺少效果定义而拒绝整包。填写时使用声明式数据，不能携带脚本、表达式代码或任意可执行内容。

```ts
type EffectDef = {
  id: string; schemaVersion: 1;
  orderBy?: "controller" | "activePlayer" | "mission";
  source: { kind: "unit" | "card" | "condition" | "scenario" | "storybook" | "mission"; ref: string;
    face?: "healthy" | "wounded"; attackScope?: TargetSpec; attackScopes?: TargetSpec[]; testScope?: TargetSpec; rollScope?: TargetSpec; weaponScope?: "holderAttack" | "holderDefense"; grantTo?: TargetSpec; grantToAnySeat?: true; duringAnyActivation?: true; groupAttachment?: "available" | "attached";
    groupAttachmentSeat?: "source"; roundGrant?: true; activationGrant?: true; activationActor?: true;
    secretAgenda?: boolean };
  mode: "passive" | "triggered" | "activated" | "replacement" | "script";
  timing: ("round.start" | "activation.turn" | "activation.beforeStart" | "activation.start" | "action.after" | "attack.declare" |
    "attack.roll" | "attack.after" | "figure.defeated" | "activation.end" | "activation.groupEnd" |
    "round.beforeStatus" | "round.status" | "round.end" | "mission.end" | "campaign.settle" |
    "resource.beforeIncrease" |
    "attack.targetCheck" | "attack.targeting" | "attack.replaceTarget" | "attack.beforeDeclare" | "attack.beforePowerMarker" | "attack.powerMarker" | "attack.dicePool" | "attack.beforeModifiers" | "attack.beforeSurges" | "attack.surgeSpend" | "attack.surgeResolve" | "attack.surgeAfter" |
    "attack.resolve" | "attack.damage" | "defense.resolve" | "figure.defeatCheck" | "damage.recoverCheck" | "figure.beforeDefeat" | "figure.beforeWound" | "interact.check" | "interact.before" | "interact.after" |
    "interact.beforeSupplyDraw" | "interact.supplyDraw" | "test.beforeRoll" | "test.roll" | "test.resolve" | "dice.roll" |
    "move.action" | "rest.after" | "mission.start" | "mission.openDeployment" | "mission.event" | "effect.activate" | "effect.after" | "special.after" | "deploy.cost" |
    "skirmish.beforeZones" | "skirmish.beforeDeployment" | "skirmish.groupDeployed" | "skirmish.setupComplete" | "deploy.after" | "group.attached" | "deploy.windowClosed" | "card.draw" | "card.discard" | "card.commandPlay" |
    "figure.beforeLeaveSpace" | "figure.leaveSpace" | "figure.enterSpace" | "figure.beforeDisplacement" | "condition.applyCheck" | "condition.applied" | "condition.discarded" | "figure.strainSuffered" | "figure.damageSuffered" | "figure.markerDiscarded" | "token.destroyed")[];
  operations: EffectOp[];
  recordDefeatAtMissionEnd?: boolean;
  conditions?: ConditionExpr;
  target?: TargetSpec;
  cost?: { type?: string; amount?: number; actions?: number; movementPoints?: number; actionOptions?: string[]; chooseMovementPoints?: boolean; repeatable?: boolean; strain?: number; damage?: number; exhaust?: boolean; exhaustForTask?: boolean; optional?: boolean; countsAsAttack?: boolean;
           marker?: { id: string; figure?: string; card?: string }; resource?: { id: string; amount: number; target?: "owner" | "p1" | "p2" } };
  choices?: { id: string; prompt: string; optionIds: string[] }[];
  completion?: { targetRef?: string };
  duration?: { type: string; amount?: number };
  limits?: { perRound?: number; perRoundByActivationTokens?: boolean; perRoundPerGroup?: number; perActivation?: number; perTask?: number; once?: boolean; oncePerAttackChain?: boolean };
  visibility?: "owner" | "all" | "p1" | "p2";
  name?: string; nameZh?: string; text?: string; textZh?: string; log?: string; logZh?: string;
  hint?: { text: string; textZh?: string };
  fallback?: "choice" | "manual"; fallbackReason?: string;
};
type ConditionExpr = { type: string; all?: ConditionExpr[]; any?: ConditionExpr[];
  not?: ConditionExpr; ref?: string; operator?: "eq" | "neq" | "gt" | "gte" | "lt" | "lte" | "in";
  value?: unknown; tag?: string; otherRef?: string; phase?: string; round?: number; distance?: number;
  lineOfSight?: boolean; state?: string; seat?: Seat; targetRef?: string; controlAttacker?: boolean; zoneOwner?: "self" | "opponent"; target?: TargetSpec };
type TargetSpec = { kind: "self" | "ally" | "enemy" | "attacker" | "target" | "adjacent" |
  "range" | "region" | "tag" | "random" | "playerChoice" | "context" | "all"; relation?: string;
  seat?: Seat; tags?: string[]; tagsAny?: string[]; faction?: string; range?: number; useAttachmentRange?: boolean; minRange?: number; tokensOnly?: boolean; attackTargetRadius?: number; selector?: string; anchor?: string;
  tokenDefIds?: string[]; controlledBy?: "owner" | "opponent"; awayFrom?: { ref: string; range: number }; nearest?: boolean; terrain?: "." | "~" | "x" | "#"; withoutMark?: string; groupMarker?: string; markerCount?: { markerId: string; operator: string; value: number | number[] }; carrying?: { tokenDefIds: string[]; minCount?: number }; carriedBy?: string; nearToken?: { defIds: string[]; range: number; none?: boolean };
  baseSize?: { w: number; h: number };
  sameGroupAs?: string; attackedByThisActivation?: string; attackableBy?: string[]; limit?: number;
  objectKind?: "figure" | "hero" | "space" | "damageable" | "token" | "door" | "deploymentGroup";
  emptySpaceOnly?: boolean; healthyOnly?: boolean; woundedOnly?: boolean; lowestBy?: "damage"; respectCardEffectImmunity?: boolean;
  deploymentState?: "ready" | "readyForExchange" | "used" | "spent" | "deployed" | "open" | "reserve" | "all" | "army";
  surgeDeployment?: "deploy" | "reinforce" | "deployAtPoint" | "reinforceAtPoint";
  attackReplacement?: boolean; attackReplacementIgnoreRange?: boolean;
  attackSightThrough?: boolean;
  unitUnique?: boolean;
  unitRank?: "regular" | "elite"; hasDeploymentCard?: boolean; hasGroupAttachment?: boolean;
  maxDeploymentCostOf?: string;
  minFigureCost?: number | { ref: string } | { sum: unknown[] };
  maxFigureCost?: number | { ref: string } | { sum: unknown[] };
  minDamage?: number; minStrain?: number; strainBelowEndurance?: boolean; hasConditionCategory?: string;
  includeSelf?: boolean; lineOfSight?: boolean; lineOfSightTo?: string; ignoreFigures?: boolean; excludeRef?: string; minCount?: number;
  includeIncapacitated?: boolean; includeWithdrawn?: boolean };
type EffectOp = { type: string; [key: string]: unknown };
```

把 `effects` 写在 `package.json` 顶层。每条用 `source.kind` 和 `source.ref` 指向包内的定义。单位和卡牌用 `unit` 和 `card`，`ref` 写定义编号。同一来源的效果按数组顺序编号，错误会带来源和条数。效果编号全包唯一。

`fallback: "manual"` 表示由玩家按文字提示处理。只有这种效果允许保留未知操作，允许 `timing: []` 或 `operations: []`。填写的时点和已知操作仍需通过校验。可用非空的 `fallbackReason` 记录人工处理原因。带人工效果的内容包无法标记为规则完整。效果执行成功后记中文日志，带发动者和能力名，说明优先使用 `logZh`。能力名优先读 `nameZh`，其次读 `name`。旧效果可沿用 `textZh` 或 `text` 里唯一的「能力名：说明」标题。取不到标题时，单位效果用效果编号，其余效果用来源名。同批费用和数值明细也用这个名称。费用、攻击数值修正、计数和棋子状态变化按实际结算追加明细，沿用来源、对象和计数器的可见范围。有时点的人工效果触发后写入「需手动处理」日志，并向控制座位发提醒。提醒不会暂停批次。

- `TargetSpec` 使用 `kind: "context"`、`objectKind: "space"` 引用单枚棋子时，目标是该棋子的锚点格。此引用直接读取棋子位置，不要求锚点格可作为普通空间候选。

- 单位效果可用 `source.face` 指定健康面或负伤面。一般省略时两面都可用。旧版人工效果的 `draft-序号-单位编号` 和 `draft-序号-单位编号-wounded` 仍按各自的面处理。
- 武器牌的单项效果可用 `source.weaponScope: "holderAttack"` 响应持牌棋子的攻击。来源牌须正面朝上、位于英雄的场上牌区且可用。持牌棋子用任意武器攻击时都能检查这项效果的条件，可用 `attack.weaponType` 限定攻击类型。省略时，攻击窗口只从本次使用的武器牌发现武器效果。填 `holderDefense` 时，持有者作为本次攻击的目标棋子才响应，沿用同样的牌状态校验。
- 武器改装也可用 `source.weaponScope: "holderAttack"` 响应持有者的攻击。改装牌须可用，且所附武器须由该棋子带进本关。可搭配 `attack.sourceEffect` 和 `attack.weaponType` 限定某项效果发起的临时攻击。
- 小组附属牌用卡牌来源的 `groupAttachment: "available"` 配置 `deploy.cost` 或 `deploy.after` 的触发效果，效果定义省略 `cost`。秘密议程可在部署后用 `attachToGroup.influenceCost` 设置附属费用。用 `groupAttachment: "attached"` 配置附上后由组内棋子获得的能力。`source.figure` 和 `self` 对应该组的棋子，`source.card` 指附属牌实例。攻击时默认只匹配该组的参战棋子。指定 `source.attackScope` 或 `source.attackScopes` 后，以每枚在场组员为来源检查参战棋子，允许组员在未参战时提供支援。`groupAttachmentSeat: "source"` 允许来源牌持有方响应另一方控制的部署费用窗口，并把牌附到符合筛选的目标组。
- 有来源棋子的效果可用 `source.groupId` 读取该棋子所属的部署组实例编号。可用于 `replaceActivation.from` 和 `returnGroup.groupRef`，无需预先指定存档中的英雄编号。
- 轮末每张附属牌只询问一次时，用普通卡牌来源和 `source.attachedGroup`。此引用读出可见的实际附属组编号，可用 `sameGroupAs` 选择该组在场棋子，再用所选棋子作为位置范围的锚点。
- 供应附属牌由单位效果用 `chooseGroupAttachment` 选择。战役双方共用每种一份，遭遇战每方有每种一份。整组部署后可选一张。每轮开始时，已有供应附牌的组可换成另一张。遭遇战首轮在开场布置完成后更换。两次选择都可跳过。同组由第一枚匹配来源面的在场棋子提出选择。
- 秘密议程用卡牌来源的 `secretAgenda: true`、`mode: "triggered"` 和任务内时点配置。可填 `cost: { type: "influence", amount: N }`。 也可用 `cost: { type: "threat", amount: N }` 支付桌面的威胁值，`N` 为正整数。撤销会退还这笔威胁。指挥官方手中有未公开或撤销退回的秘密议程且付得起费用时，服务器在该时点发私有待选。用 `choice.resolve` 确认，或选 `@skip` 继续。确认后扣费、公开牌并执行效果。秘密议程也可用 `groupAttachment: "available"` 配置无费用的附属操作，确认附上时公开。无费用的秘密议程也可填 `mode: "activated"` 和 `timing: ["effect.activate"]`。指挥官方在己方棋子激活期间可从自己的行动选项发动。确认发动即公开。可用 `activation.figure` 筛选正在激活的棋子。
- 持续议程可在任务中填 `cost: { type: "influence", amount: N, optional: true }`，由指挥官方确认后从战役存档扣影响力。余额不够时不询问。撤销会退还。其他来源不能用影响力费用。
- 秘密议程还可在 `figure.defeated` 以 `groupAttachment: "available"`、`groupAttachmentSeat: "source"` 及 `mode: "triggered"` 配置单个 `attachToGroup`。仅向该组所属的指挥方询问是否附到刚发生减员且仍在场的组，跳过时不公开手牌。
- 指挥方也可在己方棋子激活期间将秘密议程附到在场组。将卡牌来源设为 `groupAttachment: "available"`，填 `mode: "activated"` 和 `timing: ["effect.activate"]`，第一步为 `attachToGroup`，省略 `cost` 和 `secretAgenda`。
- 攻击类时点默认只提醒本次攻击和防守的在场棋子。单位定义编号对应部署组。同组有多枚棋子时，按参战棋子匹配。卡牌须正面朝上、位于持有者的场上区且可用。英雄牌按持有者棋子匹配，其余场上牌按参战棋子所属座位匹配。任务层效果按自己的条件判断。
- 单位、卡牌和状态来源中花费行动的主动特殊行动（`mode: "activated"` 且含 `effect.activate`）默认每次激活限用一次。牌面允许重复时显式填 `limits.perActivation`。场景、任务、故事书以 `source.activationActor: true` 授予当前棋子且消耗行动的能力可在效果上标 `specialAction: true`，同样受禁用、次数限制，并在完成后触发特殊行动响应。普通互动、花移动点和轮末操作不标。
- `limits.perRoundByActivationTokens: true` 以来源棋子所属组当前持有的激活标记数为本轮使用上限，不能同时配置 `perRound`。次数按同一效果实例累计，标记数变化时沿用本轮已用次数。没有棋子来源或标记数为 0 时不能发动。
- `limits.perRoundPerGroup` 填正整数，用于单位效果，或带 `source.activationActor: true` 的任务主动效果。该组内的棋子共享同一效果定义的本轮使用次数。不同部署组各自计数。达到上限后，服务端在提供发动选项或收取费用前拦截。可与按棋子实例计数的字段一起使用。
- `limits.oncePerAttackChain: true` 适用于 `attack.declare` 和 `attack.after`。按来源效果实例计次。从同一攻击插入的子攻击沿用外层次数。另一枚棋子的同一能力可各用一次。独立的新攻击重新计次。
- 单位、状态和卡牌的触发效果或响应可加 `orderBy: "controller"`。同一触发窗口内，同一方有多项这样标记的可用效果时，由该方选先后。攻击中断可改填 `orderBy: "activePlayer"`，由当前激活方排列同一窗口这样标记的中断，插入行动不改变激活方。跨座位只列公开效果。没有当前激活方时沿用原顺序。手动提醒和付电效果不参与排序。
- 场景、任务和故事书有多条同时触发的公开任务规则时，给各条填 `orderBy: "mission"`。战役由指挥官方选择先后，遭遇战由本轮先手选择。名称用 `nameZh` 或提示区分。仅限公开的触发效果，私有窗口不向另一方列出候选。
- 省略 `orderBy` 的效果保留原有位置。排序沿用 `action.choice.kind = "effect"`，每次选一项先结算。该项自己的响应和待选仍由原控制方处理。完成后重新检查剩余来源、条件和费用，仍有多个候选时再询问。整个过程随原批次保存和撤销。

- 单位、状态和卡牌效果可用 `source.attackScope` 指定攻击触发范围。服务器用目标筛选规则检查至少一枚参战棋子符合条件。相邻友军可填 `{"kind":"adjacent","relation":"ally","objectKind":"figure"}`。任意棋子发动攻击可填 `{"kind":"attacker"}`。卡牌可改填非空的 `source.attackScopes`，任一范围匹配参战棋子时即触发，且不能同时填写这两个字段。主人单位效果的 `source.companion` 引用其绑定同伴在场棋子。

**第二批时点**

- `visibility.check` 在自动攻击及效果视线判断中检查观察者能否看到另一枚棋子。场上卡牌可用单个被动操作 `ignoreFigureBlockers`，让己方看向符合条件的棋子时忽略中间棋子，墙、门与目标自身的隐藏条件照常生效。阻挡视线的来源可为被观察棋子的单位、状态或附属牌。填 `mode: "passive"`，时点只填此项，操作只填一个 `blockFigureSight`。条件成立时，观察者看不到来源棋子。操作可加 `transparent: true`，使该棋子也不遮挡同一观察者看向其他目标的视线。组附属牌逐枚判断。条件可读取 `visibility.observer` 和 `visibility.subject` 的棋子编号及各自的 `.owner`，以及双方底座间的最短数格距离 `visibility.distance`。
- 单位来源的主动效果可在 `effect.activate` 使用无参数操作 `ignoreFiguresForActivation`。本次激活期间，来源棋子攻击及效果选目标时忽略其他棋子的遮挡。地形、墙、门以及目标自身的视线限制仍有效。
- `attack.targetCheck` 用于列出和校验自动攻击候选。来源可为攻击者自身的单位或状态，也可为附属卡牌，`mode` 填 `passive`，`timing` 只填此时点，`operations` 只填一个目标规则。`blockAttackTarget` 在条件成立时排除候选，也可由本次候选棋子自身提供。`attackTargetAdjacentToVisibleSpace` 仅扩展远程攻击的候选。默认可指定与视线内空格相邻的敌方棋子。设 `includeObjects: true` 后也可指定相邻的可攻击标记物。仍按实际目标格计算距离和精度。两种规则都可读取 `attack.attacker`、`attack.target`、`attack.targetKind`、`attack.distance`、`attack.targetCanSeeAttacker`、`attack.seat` 和 `attack.weaponType`。`attack.targetCanSeeAttacker` 表示目标按当前地图和 `visibility.check` 规则能否看到攻击者。棋子目标在自动攻击宣告和后续攻防时点也可读取此字段。棋子距离取双方占格间的最短数格距离。单位、状态及 `source.groupAttachment: "attached"` 的附属卡牌可用 `modifyAttackSight` 提供被动视线规则。填 `ignoreSourceFigure: true` 可使符合条件的敌方来源棋子不再遮挡本次攻击视线。填 `ignoreFigures: true` 可让来源棋子的攻击视线忽略所有挡线棋子，地图遮挡照常判定。正面场上牌也可填 `source.attackScope` 和 `modifyAttackSight.ignoreFigures: true`，使范围和条件都满足的同方攻击忽略挡线棋子。`attack.sourceDistance` 表示来源棋子到攻击者的最短数格距离。目标待选、直接宣告、重定向和顺劈同时遵循这些规则。手动掷骰由玩家判断目标。
- `attack.replaceTarget` 在确认占格后、`attack.beforeDeclare` 前处理。`TargetSpec.attackReplacement: true` 可用于 `figure` 或 `hero` 候选，按当前攻击筛选其他合法目标。`attackReplacementIgnoreRange: true` 只跳过原攻击射程检查，仍检查目标状态和视线。可搭配 `hasTargets` 在询问费用前检查候选。第一笔成功的替代结束该时点的后续响应，后续时点读取新目标及其占格和距离。
- `attack.targeting` 在攻击方选定目标和占格后、确认攻击前处理。单位、状态或附属卡牌可用主动效果在此时修改视线或本次攻击。操作 `modifyAttackSight` 可修改视线，后续可横置来源卡或修改本次攻击骰。`modifyAttack` 以 `options` 提供本次攻击的可选 `id`、`label` 和至少一个修正字段，字段可为正整数 `reach`、整数 `damage`、非负整数 `recoverStrain`、`cleave` 或 `pierce`。也可填与 `addSurge` 相同的 `ability`。选中后仅为本次攻击增加一项可购买的电能力，仍须支付电才能生效。攻击候选会包含各选项可提供的最大射程，确认前只展示能覆盖当前距离的选项。增加近战射程的选项还会按当前视线检查所选目标和占格。`reach` 至少为当前攻击射程，不会降低射程。伤害和穿透修正用于本次攻击结算，疲劳恢复在攻击结算后应用，`cleave` 增加本次命中可选顺劈伤害。攻击候选会包含视线效果可能合法的目标，确认前再用所选视线复核。`ignoreFigures: true` 忽略挡线棋子，地图边缘、墙、门和阻挡边照常挡线。正整数 `originRange` 允许改从攻击棋子该距离内选定的格子检查视线，攻击距离仍按攻击棋子计算。`forActivation: true` 与 `ignoreFigures: true` 一起使用时，当前攻击及本次激活后续攻击都会忽略棋子遮挡。
- `attack.beforeDeclare` 在确认攻击声明前。`attack.beforePowerMarker` 在每个参战棋子的强化选择前触发。`attack.powerMarker` 在参战棋子确认花费一枚强化标记后触发，完成该时点的效果后继续攻击流程。两个窗口均提供 `attack.powerMarker.figure`（使用标记的参战棋子）和 `attack.powerMarker.role`（`attacker` 或 `defender`）。花费后可读 `attack.powerMarker.source`（扣除标记的棋子）、`attack.powerMarker.id`（实际扣除的标记）、`attack.powerMarker.field`（本次加值的字段）和 `attack.powerMarker.count`。累计值按扣除的标记编号计，用 `attack.powerMarker.attacker.<id>`、`attack.powerMarker.defender.<id>`、`attack.powerMarker.attacker.total`、`attack.powerMarker.defender.total` 和 `attack.powerMarker.total` 读取。该时点可用 `addSurgeFromFigure`，按指定范围让玩家选择另一枚友方棋子及其当前面的电能力，加入本次攻击的电待选。`attack.dicePool` 在掷攻击和防御骰前。`attack.roll` 在掷骰后处理效果。该窗口效果结算后若攻击棋子已离场，整次攻击结束，不再重掷或结算伤害。`attack.surgeSpend` 在确认花电时，`attack.surgeResolve` 在结算本次选定的电能力时。内容定义的电能力缺省每次攻击只能购买一次。多项定义相同的电按原顺序在待选标签末尾标“第 1 项”“第 2 项”等。每项单独计次，买掉其中一项后其余项不改号。公开的攻击明细只在双方可见的相同定义中按原顺序编号，仅一项公开时不标序号。未公开来源仍只写“电能力”。`surges[]` 可用 `maxUses` 设置次数。`modifySurgeUses` 在 `attack.beforeDeclare` 或 `attack.dicePool` 给本次攻击的每项能力增加次数。花费属于同一次选择，结算时不再扣一次。
- `convertRoll` 可在 `attack.roll`、`attack.beforeSurges`、`defense.resolve` 或 `attack.resolve` 把指定骰池里某图标的骰面结果换成另一图标。`to` 可以是一个图标，也可以是图标数组。数组形式会把每个被转换的来源图标变成数组中的全部图标。`count` 为最大转换数，按操作顺序处理，普通结果修正计入该图标原属的骰池。转换得到的图标保留来源骰池，可被后续操作继续转换。
- 加减攻防结果的效果放在 `attack.beforeSurges`，在花电之前算完，加抗电会让攻击方少花电。规则参考手册第 5、6 页，能改骰子结果的能力只能在这一步用。`defense.resolve` 和 `attack.resolve` 都在花完电以后，只留给要看花完结果的效果，比如减穿透、取消关键词、要求最低精度。同一方未指定排序的效果按在包里的位置结算，读取或转换当前结果的排在加减值后面。
- `defense.resolve` 在电结算后、计算伤害前处理防御。 `attack.resolve` 在防御结果确定后、计算最终命中和伤害前。攻击声明时对骰面结果的修正随本次攻击保存，合并到相应攻防结果。`attack.damage` 在算出命中和净伤害后、主目标承伤前。需要等整次攻击结束的效果用 `attack.after`，此时可读取实际承伤和击败结果。
- 本关耗尽的场上牌不再提供主动、触发或被动效果，也不符合 `cardState` 的 `ready` 条件。以耗尽为费用的那次效果继续结算。无额外费用的触发续步可在 `attack.after` 要求本牌的 `attack.flag.<键>` 为真，或在 `deploy.after` 要求 `source.card` 属于 `deploy.costCards`。这项比较必须是整个条件或 `all` 中的必需条件。普通横置仍按各自费用判断。效果选取地图上的棋子时，通用目标选项的 `cell` 给出棋子锚格。
- 卡牌定义可填 `retainAttachedConditionId`（包内状态编号）。正面启用且未耗尽的附属牌让该组保留指定状态，普通横置不影响。耗尽后即使小组离场，本关也不能重新附属。掷骰后、激活结束、主动弃置和效果移除都保留原状态实例。此字段不授予状态，也不阻止定时状态到期或离场清理。条件 `canDiscardCondition` 以 `ref` 指定棋子、`state` 指定状态编号，仅当棋子持有该状态且没有保留限制时成立。
- `condition.applyCheck` 在添加新状态前只读检查。单位来源填 `mode: "passive"`，时点只填此项，操作只填一个 `blockCondition`。规则作用于来源棋子，可用 `source.face` 限定当前面。场上牌也可填 `source.grantTo` 筛选本方在场棋子，使用相同的被动限制。牌须在场且正面朝上，横置不影响保护，停用、任务耗用或离开场上区后不再保护。条件中可读取 `condition.figure`、`condition.id` 和 `condition.category`。
- `figure.defeatCheck` 与 `damage.recoverCheck` 是只读检查。单位来源填 `mode: "passive"`，时点只填其中一项，操作分别填 `deferDefeatUntilActivation` 或 `blockDamageRecovery`。可用 `source.face` 限定当前面。
- `deferDefeatUntilActivation` 在来源棋子完成本轮任意一次棋子激活前延后规则击败和退出。伤害照常记到生命上限。棋子自己的 `activation.end` 响应结算后，若伤害仍达到生命上限，则进入常规击败窗口，沿用致命伤害的来源。下轮重新检查。棋子首次负伤照常翻面。
- `blockDamageRecovery` 在规则效果、剧本扣减伤害和休息时阻止来源棋子恢复伤害，疲劳恢复照常结算。桌面手动修正可直接更正伤害或在场状态。
- `interact.check` 在投影候选和校验互动发起者时运行。来源为单位、状态或遭遇战场景，`mode` 填 `passive`，`timing` 只填此时点，`operations` 只填一个 `blockInteraction` 或单位来源的 `allowHeroInteraction`。`blockInteraction` 省略操作的 `target` 时只限制来源棋子。可用 `{kind: "context", selector: "interact.figure", objectKind: "figure", relation: "enemy", range: 3}` 限制三格内的敌方发起者。也可用 `conditions` 检查 `interact.figureCost`。单棋子组用部署费用，多棋子组用增援费用，同伴为 0，缺费用时该引用为空。判定不支付费用或写入状态。规则覆盖旧补给、任务标记拾取及指定棋子的开门入口。
  - 场景来源只能用 `blockInteraction`，省略 `target` 时限制所有棋子。检查开门时提供 `interact.targetKind: "door"` 和门的编号 `interact.target`，其余互动不提供。比编号可以只限制某一扇门，比如只对室内的棋子上锁。例如部署区外的棋子不能互动开门：`conditions` 写成“`interact.targetKind` 等于 `door`，且 `interact.figure` 不在双方部署区”。
- `control.check` 在判断棋子是否参与控制区域计数时运行。来源为单位或状态，`mode` 填 `passive`，`timing` 只填此时点，`operations` 只填一个 `blockControl`。用 `target` 筛选不计入控制的棋子，例如 `{kind: "context", selector: "control.figure", objectKind: "figure", relation: "enemy", range: 3}`。`conditions` 可检查 `control.figureCost`，费用口径与 `interact.figureCost` 相同。剧情标记的 `controlled` 条件和遭遇战终端都调用该只读查询。省略 `target` 时仅排除来源棋子。
- `move.action` 在棋子执行移动行动、取得速度对应的移动点之后触发。此时棋子还未花费这些移动点。`movement.figure` 指执行行动的棋子。场上牌可用 `triggered` 配合 `cost.optional: true` 让持牌方决定是否付费响应。首步用 `extraAttack` 时可将 `movement.figure` 作为指定目标，并设置 `requireCandidate: true`。
- 同伴不遮挡视线，同格其他棋子照常遮挡。同伴不作为独立的常规激活组或插入组，仍可随所属组或由能力明确激活。职业、物品和补给牌不能把使用权泛授予同伴。指定 `source.companion` 或 `source.companion.<unitDefId>` 的授权和被动受益不受影响。
- 正面场上牌可填 `source.grantTo: TargetSpec`，按持牌方筛选 `effect.activate` 的当前激活棋子、`move.action` 的行动棋子或 `activation.start` 刚开始激活的棋子。后一种用 `mode: "activated"`，可选择发动或跳过，可用 `source.speed` 读取该棋子的当前速度。附属牌也可用它把效果按 `TargetSpec` 授予附属组外的本方棋子，常用 `{kind: "context", selector: "source.companion"}` 定位绑定同伴。实际发动者必须在场，归持牌方控制。`source.figure` 和 `self` 指实际发动者，`source.card` 仍指授予能力的牌。次数按牌实例和实际发动的棋子分别记。用 `cost.marker.figure: "source.figure"` 只向实际发动者扣标记。
- 正面场上牌的 `activated` 效果也可以在 `attack.dicePool` 用 `source.grantTo` 筛选持牌方本次攻击的在场棋子。由实际攻击者所属座位确认发动并选择骰子，`cost.strain` 由该棋子支付。用 `attack.dicePool.attack > 0` 检查当前攻击骰池还有可换的骰子。
- 场上牌可用 `source.duringAnyActivation: true` 让持牌方在任一方棋子激活期间使用 `effect.activate`。仅支持以 `cost.exhaustForTask: true` 为唯一费用的主动效果，不与授予能力或部署组附属混用。攻击、部署和待选期间没有该入口。持牌方从自己的 `action.available` 发动，当前激活棋子和剩余行动数保持不变。
- 对公开场上牌的 `effect.activate` 可再填 `source.grantToAnySeat: true`。双方当前激活的在场棋子都能按 `grantTo` 条件获得主动入口。筛选关系以持牌方为准，发动和付款归当前棋子所属座位。暗面牌和私有牌区的牌只向持牌方提供能力。
- 秘密议程可用 `source.roundGrant: true` 定义一个只在本轮授予后出现的 `effect.activate`。用 `source.grantTo` 筛选持牌方当前激活的在场棋子，费用须包含正数行动，且不能依赖来源牌。议程离场后，行动仍可在本轮使用。
- 秘密议程可在己方棋子的激活期间主动公开，并用 `grantActivationAction` 向这枚棋子授予本次激活专用的行动。目标效果使用同一牌定义、`source.activationGrant: true`、`mode: "activated"` 和 `timing: ["effect.activate"]`。效果须消耗正数行动，费用不能依赖来源牌。换到组内下一枚棋子或再次激活原棋子时，原授权不再可用。
- 公开的跨座位附属牌用 `groupAttachment: "attached"` 提供 `effect.activate` 时，由实际激活的附属组棋子发动并支付行动。附属牌仍属于原持牌方。
- `cost.damage` 让来源棋子承受指定伤害，可和标记或行动费用一起支付。伤害和疲劳费用只填一个。用 `source.grantTo` 授予能力时，战役中没有耐力的棋子用等量伤害支付疲劳费用。
- `figure.beforeDefeat` 在确定将击败某个棋子之后、移除之前。 英雄第一次受满伤害时不发这个时点，改发 `figure.beforeWound`，在翻到负伤面之前。两者窗口字段相同，将要负伤的英雄也用 `defeat.figure` 引用。`interact.after` 和 `rest.after` 分别在互动和休息成功后。`interact.figure` 和 `rest.figure` 分别指本次发起互动和休息的棋子，可与 `source.figure` 比较。
- `interact.before` 在激活棋子选定需要花一个行动的互动后触发。可读 `interact.figure`、`interact.target`、`interact.targetKind` 和标记物的 `interact.targetRef`。绑定棋子的效果匹配实际发起者，未绑定棋子的卡牌按发起方匹配。`activated` 卡牌响应需要正面、未横置的在场牌。选项可以用 `choose.chooseSeat` 交给对方，选完后互动仍按原来的一方继续。
- `waiveInteractionAction` 免除当前互动的行动费用。可放在 `interact.before` 的 `test.onSuccess`。响应结束后重新检查同一个互动目标和规则。跳过响应或检定失败时，有可支付的行动就照常互动，否则结束本次操作。移动点费用和本来免费的互动沿用原流程。
- 互动属性检定和效果操作 `test` 都提供 `test.beforeRoll`、`test.roll`、`test.resolve`。`test.beforeRoll` 在检定骰池掷出前触发，可用 `addDie` 增加检定骰。随后 `test.roll` 可用 `rerollDie` 重掷 `test` 骰池。指定 `choose` 时可逐颗选择。`test.rerollable` 为仍可重掷的骰数。结算前的 `test.resolve` 可用 `modifyRoll` 修正成功数。三个时点都提供 `test.attribute`（主要检定属性）、`test.figure`、`test.kind` 和 `test.source`。`test.kind` 区分互动检定与效果检定，`test.source` 分别是互动规则 ID 和发起效果检定的效果 ID，可用于筛选具体来源。单位、状态和绑定棋子的卡牌缺省只为实际检定棋子响应。它们可用 `source.testScope` 按目标筛选规则响应其他检定者，例如相邻友军或敌方棋子的检定。未绑定棋子的卡牌按检定方匹配。响应效果需要能看到本次检定。效果要求对方棋子检定时，骰面双方可见，检定方可以用自己的重掷和加值。
- 效果操作 `roll` 可用 `roller` 引用实际掷骰棋子，如 `source.figure` 或 `iteration.target`。提供棋子时，结果生成后先走 `dice.roll` 响应，然后把最终的图标合计写入 `storeAs` 和它的子字段，再继续原效果。响应可读取 `roll.figure`、`roll.rerollable`，可用 `source.rollScope` 按阵营和距离等筛选掷骰棋子。单位、状态和绑定棋子的卡牌缺省只响应自己的掷骰，未绑定棋子的卡牌缺省按掷骰方匹配。响应方须能看到掷骰。此窗口用 `rerollDie` 重掷 `free` 骰池。`choose` 由能看到骰面的掷骰方逐颗选择，每颗骰最多重掷一次。省略 `roller` 和玩家发起自由掷骰时沿用原流程。
- `skirmish.setupComplete` 在遭遇战首轮开场布置结束、首次激活前触发一次。先手方可在双方完成布置后确认。直接开始首次激活或手动结束首轮时，服务器也会关闭布置并结算该时点。有开场效果入队时，结算完再提交激活或结束回合。开场效果和布置确认一起保存及撤销。
- `skirmish.beforeZones` 和 `skirmish.beforeDeployment` 只在标准开场 `skirmish.prepare` 中各触发一次。前者在抽到任务、定下先手之后，选部署区之前。后者在选完部署区之后，留组和摆第一枚棋子之前。抽到的任务自己的效果当场生效。待选全部结清后开场才继续，和开场一起撤销。这时棋子都还没上场，选组用 `deploymentState: "army"`。手动摆放的自由开场不触发这两个时点。
- `skirmish.groupDeployed` 在轮流部署的场景里，每摆完一个部署组触发一次，全部结算完才轮到对方。可用 `deploy.groupId`、`deploy.figures`（组内棋子数组）和 `deploy.seat`。
- `figure.leaveSpace` 和 `figure.enterSpace` 提供布尔值 `movement.lastStep`，仅在走到本次移动路径的最后一步时为真。单步路径也为真。途中中止不会补发终点事件。分次提交的移动各有自己的终点。判断是否在某格结束移动时，用进格窗口结合 `movement.toSpaces` 检查完整底座，按需要筛选 `movement.mode` 排除放置。
- `figure.leaveSpace` 和 `figure.enterSpace` 按每个移动步骤依次入队，分别在棋子离开原格和进入新格时提供响应。窗口提供 `movement.figure`、`movement.figure.owner`、`movement.fromX`、`movement.fromY`、`movement.toX` 和 `movement.toY`。`movement.fromSpace` 和 `movement.toSpace` 是本步的 `cell:x:y` 引用，可作为距离筛选的 `anchor`。棋子走过多步时，引用仍指向触发本次响应的格子。正常移动、效果移动、插入移动及推离都会触发。`condition.applied` 和 `condition.discarded` 在状态实际增加或移除后触发，提供 `condition.figure` 和 `condition.id`。重复添加或移除不存在的状态不会触发。
- 离格前、离格和进格窗口可用 `compare` 检查三个布尔值。`movement.figure.mobile` 表示棋子或所属组当前具有机动能力，仅本次路线按机动通行不算获得能力。`movement.figure.massive` 表示巨型。`movement.crossedImpassable` 表示本步越过了地图上的 `impassable` 边，通行例外不抹掉边的类型。正交平移看底座前沿越过的边。斜移一格时，起点和终点分在线的两侧才算，从线的端头绕过去不算。转向看留在原地的占格和新占的邻格之间有没有线。离格前按计划的下一步判断。放置及非相邻跳转返回 false。推动也检查跨边，限定主动移动时须同时判断 `movement.mode` 为 `voluntary`。
- `condition.applied` 支持 `activated` 响应。攻击和有明确来源棋子的效果施加状态时，提供 `condition.applier`、`condition.applier.owner` 和 `condition.instance`，分别为施加棋子、所属座位和本次新增的状态实例编号。手动修正不提供施加棋子。
- `figure.strainSuffered` 在规则导致棋子实际增加疲劳时触发，包括支付费用、疲劳换移动点和剧本调整。窗口提供 `strain.figure` 与本次实际增加的 `strain.amount`。一次增加多点只触发一次。转为伤害的部分、恢复和手动修正不触发。
- `figure.damageSuffered` 在规则导致棋子实际增加伤害时触发，提供 `damage.figure`、`damage.figure.owner` 和本次增加的 `damage.amount`。一次受到多点只触发一次，转化自疲劳的伤害也算。致命伤害先触发它，再进入击败流程。直接击败、恢复和手动修正不触发。
- `figure.markerDiscarded` 在棋子实际花费标记或被效果移除标记后触发。窗口提供 `marker.figure`、`marker.id` 和实扣的 `marker.amount`。一次扣多枚只触发一次。同一批里的多次扣款各自触发。转交标记仍留在桌面上，归为转交。
- 普通的 `figure.move` 先校验整条路线，然后逐步更新底座和扣除当步移动点。当前一步的响应和待选结算后，按当时的门、占格和移动点校验下一步。棋子被搬离当步底座、离场或不能继续移动时，取消余步及其费用。中途待选可在重启后继续，一次撤销恢复整条移动及响应。
- `figure.beforeDisplacement` 在巨型棋子的 `figure.move`、插入移动或部署最终占格内有其他棋子时触发一次。响应期间，移动棋子仍在起点（启用逐步离格响应的遭遇战中为最后一步的起点），部署棋子已落在选定位置。窗口提供 `movement.mode`（移动为 `voluntary`，部署为 `place`）、`movement.figure`、`movement.figure.owner`、最终占格数组 `movement.toSpaces` 和重叠棋子编号数组 `movement.overlappingFigures`。两个数组可用作 `context` 选择器。响应及其击败替代结算后，只推离原名单中仍在场且仍与落点重叠的棋子。
- 两个移动窗口都提供 `activation.figure`，记录发生移动时正在激活的棋子。两个窗口也提供 `movement.mode`，普通移动、插入移动和主动效果移动为 `voluntary`，推动效果和被巨型棋子推离为 `push`。大型棋子无法推移而改为放置时为 `place`，只记录起点和最终底座，不虚构沿途格。`movement.fromSpaces` 和 `movement.toSpaces` 提供该步前后的完整底座占格，含转向产生的占格变化。`movement.leftSpaces` 和 `movement.enteredSpaces` 仅包含该步实际离开和新进入的格。四个字段均为 `cell:x:y` 数组，可作为 `context` 的 `selector` 或空间筛选的 `anchor`。斜移按实际落点算占格。巨型推离只提供起点和落点。
- `mission.start` 在任务布置完毕后发一次。其效果和待选全部完成后发 `mission.openDeployment`，使用同一组任务上下文。常规开放组在 `mission.start` 选，按战役取得记录补选的组在 `mission.openDeployment` 选。两个时点及其待选都结算后才进入首轮。 `effect.activate` 在玩家主动确认使用某项效果时。 `deploy.cost` 在部署或增援的威胁入账前。 `card.draw` 在结算一次抽牌并记录牌实例以后。 `card.discard` 在牌实例实际进入弃牌区后触发，窗口提供 `card.id`、弃置前牌区 `card.deck` 和布尔值 `card.supply`。实际补给牌实例的 `card.supply` 为 `true`，其他牌为 `false`。
- `mission.event` 在剧情事件执行完动作后入队，包括剧情待选选中的事件。用 `compare` 检查 `mission.eventId` 以匹配本次事件。事件仅对指定座位可见时，由该座位结算任务效果。公开事件沿用互动座位或批次座位。
- `cards[].commandUser?: {unitName?: string; unitDefIds?: string[]; faction?: string; tags?: string[]; tagsAny?: string[]; small?: boolean; large?: boolean; massive?: boolean; unique?: boolean; anyFigure?: boolean; adjacentTerminal?: boolean; adjacentEnemy?: boolean; visibleOpposingPair?: boolean; duringActivation?: boolean}` 用于 `deck: "command"`，至少声明一项。`card.playCommands` 的同一条记录须指定一枚本方在场且未失能的棋子，按单位的 `name`、阵营和全部标签共同匹配。`unitDefIds` 可代替 `unitName`，使用者须命中列表中的一个单位定义编号。列表非空，不得重复或引用未知单位。`tagsAny` 需要至少符合其中一个标签，两个标签数组都不能传空、空白项或重复项。`small: true` 要求只占一格，`large: true` 要求占多格，`massive: true` 要求巨型。小型不能与大型或巨型同时启用。`unique: true` 只允许独特单位。`anyFigure: true` 单独使用时只要求选棋子，和其他限制同时出现时仍须满足其他限制。打出的牌自身在 `card.commandPlay` 使用该棋子作为 `source.figure`。没有限制时可以不传棋子。
- `commandUser.duringActivation: true` 只允许当前激活的使用者打出，插入行动不算，不能与 `commandWindow` 同用。`commandUser.adjacentEnemy: true` 要求至少一枚在场、未失能的敌方棋子与使用者相邻。两者均在公开前校验。
- `commandUser.visibleOpposingPair: true` 要求使用者能看到至少一枚友方和一枚敌方在场棋子。使用者本人也算可见友方。公开指令牌前检查，选取时沿用相同的视线条件。
- `commandUser.adjacentTerminal: true` 要求使用者与至少一个公开正面、未被携带的终端相邻。按完整底座量距，距离正好为 1，同格不算。服务端在公开指令牌前核对。
- 遭遇战的 `skirmish.setupComplete`、`round.start` 和 `round.end` 先结任务效果。轮末再依次结算交付、控制、危害。然后由该时点开始时的先手方先选，再由另一方选。双方都结清后才让本轮临时生命到期。战役仍按任务、指挥官方、英雄方结算。
- 同方的 `orderBy: "controller"` 能力和当前可打的指令牌合并为 `effect` 待选。每次结算后重查条件、目标和费用。只有一项时沿用原提示。选择能力会直接接受单项发动提示，需要选目标或付款时仍会询问。只有可选项时可选 `@skip` 都不用，已跳过的本次不再询问。列表有手牌时，非本方视图的 `optionCount` 为 0，不含选项、提示和来源。重连和撤销沿用原批次。

- 指令牌可填 `cards[].commandWindow`。填 `round.start` 时在遭遇战开场发牌后及后续回合开始时询问，填 `round.status` 时在状态阶段开始、自动抽牌前询问。填 `round.end` 时在复位和自动抽牌后、交接先手前询问。插入行动结算完毕才进入下一轮。双方按先手顺序各自收到私有 `effect` 待选，列法见下条。选 `@skip` 保留手牌。不能另行主动打出，也不能与 `commandCancel` 或 `commandResponse` 并用。
- 同一时点能打的指令牌一次列完，阶段窗口（`commandWindow`）和手牌响应（`commandResponse`）相同。阶段窗口不列公开前检查通不过的牌（没有合法目标、不满足条件或付不起费用）。
  - 有两张以上时，每张牌一项，选项编号是手牌实例编号。复制牌当成另一张牌打时，编号是 `<实例编号>:<牌定义编号>`。只有一枚棋子能打时，`label` 带上这枚棋子。末项 `@skip` 是“都不打”，选了就结束该方本时点的询问。
  - 选中的牌有几枚棋子能打时，再问一次由谁打。选项编号是棋子编号，末项 `@back` 回到牌列表。
  - 只有一张时直接问打不打。选 `play` 打出，有几枚棋子可选时改选棋子编号，选 `@skip` 保留手牌。
  - 一张牌结算完，还有能打的就再列一次。打过的同名牌不再列出。响应之间夹着会生效的其他效果时，先结算那个效果，再列后面的牌。
  - 这些选项和取消响应、选实体牌的选项都带 `options[].cardId`，值是要打的手牌实例编号。借用的牌在对手公开弃牌区里找。对方和旁观者收到的 `optionCount` 固定为 0，不透露有几张。
- 遭遇战指令牌响应 `source.commandResponse: "afterSpecial"` 仅用于 `special.after`，须设置 `commandUser.duringActivation: true`。当前棋子花行动发动的特殊能力、花行动打出的指令牌或弃置状态行动全部结算完毕后，由该棋子响应一次。普通行动、未支付行动的效果、被取消的指令牌和插入行动不触发。
- 遭遇战指令牌可设 `commandUser.declareAttack`（`any`、`melee` 或 `ranged`）或 `commandUser.declareAbility`（主动效果编号）。两者互斥，只配一个给自己加状态的出牌效果。正常激活时由当前棋子出牌。宣告能力须单独打出。宣告攻击可在同一组 `plays` 中按顺序提交多张不同名的攻击宣告牌，不能混用其他牌或指定不同棋子。按合并状态预检目标，逐张公开和处理取消，最后按实际状态立即宣告一次并照常支付行动。插入攻击和追加攻击在选目标前可连续选择不同名的攻击指令，沿用原攻击的额度和目标限制。
- 指令牌响应 `source.commandResponse: "effectUser"` 仅用于 `effect.after`，须配置 `commandUser`。单位主动能力全部结算后，按 `effect.figure` 检查本方原使用者。可用 `effect.id` 限定能力。通过 `completion.targetRef` 导出原目标时，首步追加攻击可用 `effect.target` 锁定目标，并设置 `requireCandidate: true`，目标失效时不询问。
- 指令牌响应 `source.commandResponse: "exchange"` 仅用于 `effect.after`。原效果须为单项 `exchangeCommandDiscards` 并设置 `completion.targetRef: "exchange.payment"`。双方实际弃牌后，`effect.target` 指向本次支付的己方牌实例。用 `effect.figure` 核对使用者，并可按 `effect.id` 限定来源效果。跳过支付或该实例已不在本方公开弃牌区时不询问。
- 持牌方私下选择打出或跳过。首项操作须为 `returnExchangePayment`。打出后沿用取消流程，取消或跳过不撤回原支付，整批撤销时一并恢复。
- `searchCommandByFigureName` 是无参数操作。仅用于指定使用者的指令牌，在 `card.commandPlay` 以 `triggered` 触发，消耗一次行动且为唯一操作。没有相邻友方棋子时不能打出。先选相邻友方棋子，再按其 `printedName`（缺省用 `name`）精确匹配本方指令牌堆中的 `commandUser.unitName`。不按其他特性、牌名或说明文字匹配。只有一名相邻友军时自动选中该友军。检索到牌就由本人确认，只有一张也要确认，其他席看不到候选张数。
- 选牌仅出牌方可见。抽取所选实例到本方手牌并触发 `card.draw`，在公开日志中展示该牌名称，手牌保持私有。检索完成后洗牌。没有匹配牌或本轮禁止抽牌时只洗牌。被取消时不检索也不洗牌。
- `borrowCommand` 是无参数操作。仅用于指定使用者的指令牌，在 `card.commandPlay` 以 `triggered` 触发，消耗一次行动且为唯一操作。公开前对手弃牌区须有可用的公开指令牌。打出且未被取消后选择一个实例，只有一个时自动选中。牌仍在原弃牌区，不计入手牌，也不能作为手牌支付费用。
- 本方手牌区快照可带 `borrowedCommandIds?: string[]`，仅本人可见。用编号在对手公开弃牌区查牌。主动打出仍提交 `card.playCommands`，阶段、响应和取消仍走原询问，按借用方校验时点、使用者和费用。只有仍在原弃牌区且公开可用的实例可打出。每次借用限本轮一次，公开即消耗，被取消也不退回。换轮清除未用许可。打出时原实例进入借用方场上区，`commandReturnSeat` 指明原属方，通常弃置、被取消或解除附属时回原属方弃牌区。显式移牌效果按指定去向处理。
- `attachCommandToEnemyGroup` 是无参数操作。仅用于指定使用者的遭遇战指令牌，在 `card.commandPlay` 以 `triggered` 触发，消耗一次行动，操作序列只含这一项。公开前须有可见且有组员在场的敌方组。未被取消时由出牌方选组，仅一个候选时自动选择。牌在本方场上区正面留场，`commandAttachment` 为真，`attachedToGroupId` 保存敌方组实例。用 `source.attachedGroup` 核对攻击目标或被击败的组。全组被击败后先结算击败效果再弃牌，直接移除组则只弃牌。
- 有阶段窗口的指令牌可填 `cards[].commandAffiliation: string`，限定持牌方整支军队的阵营，例如 `"commandAffiliation": "station"`。编号须有单位使用。不符合时不询问，牌留在手里。军队阵营取部署单位和公开生效的升级牌的 `faction`，已被击败的也算，没有阵营的单位不影响判断。混编军队以授权混编的升级牌（`skirmishUpgrade.allies`）或单位（`validateRoster`）写明的本方为准，即使所有棋子都是外援也沿用授权方阵营。它不要求指定使用棋子，和限定使用者的 `commandUser.faction` 不同。
- `cards[].commandRequiresMatch: true` 只用于有阶段窗口且有带条件的 `card.commandPlay` 效果的指令牌。询问前按持牌方和候选使用者检查这些效果，至少一个效果条件成立且首步有可用候选才可出牌。预检不消耗本轮首次出牌，结算时仍检查效果条件。
- `cards[].commandStayInPlay: true` 让激活棋子打出的指令牌在结算后正面留在本方场上区，不附到部署组。须设置 `commandUser.duringActivation: true`，不能同时配置附属、阶段窗口或取消。被取消时照常弃置。该实例的 `card.commandPlay` 只响应本次打出。留场后可用 `source.grantTo` 向当前激活的友方棋子授予主动能力，横置后按正常轮次复位。
- 遭遇战指令牌可设 `cards[].commandAttachToUserGroup: true`。激活中附属须设 `commandUser.duringActivation: true`，轮初附属须设 `commandWindow: "round.start"` 和 `commandUser.unique: true`。成功结算后在本方场上区正面保留，实例标记 `commandAttachment: true`，`attachedToGroupId` 指向使用者所在组。被取消则不附属。可用 `source.groupAttachment: "attached"` 为该组配置能力。附属牌被效果弃置时清除两个附属字段。该组被消灭或移除时解除附属并弃牌。
- `cards[].commandCancelNext: true` 仅限 `round.start`。若打出后未被取消，该牌正面留场，自动取消任一方下一张指令牌，先弃目标牌再弃本牌。没有新牌时继续留场。使用行动支付的指令牌由当前激活棋子打出，服务端在公开前核对行动余额。
- 遭遇战指令牌可配置 `cards[].commandCancel`。不指定 `commandUser`。用 `maxCost` 设置非负费用上限，或用 `friendlyGroupTag` 按有相应特性棋子在场的友方组数计算上限，两者只填一个。`opponentOnly` 为真时只响应对方。只响应有明确费用且不超过上限的指令牌。
- 普通打出、从手中公开移入打出区、攻防及掷骰响应都在公开后、执行前按先攻顺序私下询问。沿用 `effect` 待选，选手牌实例编号或 `@skip`。取消牌只能在这里使用，也能被另一张取消牌响应。由最后公开的牌开始结算，取消成功时双方牌均公开弃置，被取消的牌仍计入出牌次数，但不执行效果，也不参加本次攻击的后续结算。
- 遭遇战指令牌可用 `source.commandResponse: "support"` 响应敌方棋子的 `activation.start`。只响应当前可见的敌方激活棋子，排除插入行动。须配置 `commandUser`，不填 `duringActivation: true` 或前置 `choices`。逐个检查使用者和条件，首步 `extraAttack` 可用 `requireCandidate: true` 校验能否攻击 `activation.figure`。仅向持牌方列出合法棋子和跳过选项。`source.groupReady` 表示来源棋子所在组符合 `exhaustGroup` 的横置条件。
- `cards[].commandCopyTag` 可指定一个使用者特性。复制牌须有 `commandUser`，不另配效果、窗口或留场。模板来自双方启用的公开弃牌区，须为正面可用、无秘密归属、`commandUser.tags` 含该特性的普通指令牌。不能复制其他复制牌、取消牌、独立留场牌或附属牌。
- 主动复制沿用 `card.playCommands`，提交实体牌和使用者。公开前由出牌方在私有 `effect` 待选中选择模板定义编号。同名模板只列一次。阶段或响应类模板在原时点询问，若原牌和复制牌都能用，确认后另选实体牌实例。须同时满足实体牌和模板的使用条件，仅免除模板的阵营限制。按模板检查行动费用、结算取消和后续效果。
- 复制期间场上区的 `defId` 是模板定义，`commandOriginalDefId` 是实体牌原定义。弃置时恢复原定义并清除此字段，被取消时也一样。模板实例不移动，借用的实体牌仍回原属方。
- `source.commandResponse: "ending"` 只用于 `activation.end`，按刚结束激活的在场棋子核对 `commandUser`，不能主动打出。
- 遭遇战指令牌的 `source.commandResponse: "active"` 只用于 `activation.start`。以当前激活棋子核对 `commandUser`，不提供给其他棋子或插入行动。仅持牌方可见询问，选择 `play` 或 `@skip`。同名手牌只询问一次，沿用指令牌取消与弃牌流程。不能通过 `card.playCommands` 随时打出。
- 遭遇战指令牌可配置卡牌来源 `source.commandResponse`。填 `attacker` 时由攻击棋子响应，受控攻击不提供。填 `defender` 时由作为目标的棋子响应。填 `support` 时逐枚检查持牌方在场棋子。每张牌只选一个攻防时点。可在同一时点分别配置一个 `attacker` 和一个 `defender` 响应，或只配一个 `support` 响应。须有 `commandUser`，模式为 `triggered`，不设费用、手动兜底或排序字段。只选一个时点，支持 `attack.declare`、`attack.dicePool`、`attack.roll`、`attack.beforeModifiers`、`attack.beforeSurges`、`defense.resolve`、`attack.resolve` 和 `attack.after`。攻击结束时仍需满足在场和使用条件。
- `attack.beforeModifiers` 在重掷结束后、应用攻击修正前触发。仅允许 `defender` 响应，且只能有一个 `move` 操作。移动后按新位置复核目标和距离，保留已掷骰面和行动花费。
- 遭遇战指令牌可用 `source.commandResponse: "support"` 配置 `dice.reroll`，限一个操作。同一效果的多颗骰全部重掷后才询问。跳过出牌保留手牌。攻击中双方都有响应时，攻击方先结算。
  - `removeRerolledResult` 由看得见本次掷骰的对手响应，选一颗移除结果。单颗自动选定。
  - `chooseReplacementFace` 仅在参战棋子用 `canReplaceRerollDie` 换骰并掷出新骰后由该棋子响应。从本批次自己换入且结果仍有效的骰中选一颗，单颗自动选定。选择该骰不同于当前结果的一个骰面，相同结果只列一次。也可选 `@skip` 放弃改面，已打出的牌照常弃置。改面不增加重掷次数，不再触发重掷响应。
- 移除重掷骰或指定防御骰的结果时，`rolls[].dice[].resultRemoved` 为 `true`，缺省为 `false`。掷骰历史保留此标记。实体骰面和重掷记录保留，该骰不再贡献图标，不算空白骰，不能再被选来翻面或扣除防御结果。固定修正不受影响。
- 同一张响应牌有独立行动用法时，在单独的 `card.commandPlay` 触发效果上配置 `source.commandAction: true` 和正数行动费用。手动打出走 `card.playCommands`，要求当前激活棋子能支付行动。攻防响应不扣这笔行动，也不执行行动效果。只有响应的牌仍不能主动打出。
- 遭遇战指令牌的 `source.commandResponse: "support"` 可在 `attack.replaceTarget` 响应。使用 `hasTargets` 和 `attackReplacement: true` 逐个检查使用者能否成为替代目标。可将 `anchor` 设为 `attack.target`，以 `kind: "adjacent"` 和 `relation: "self"` 限制到原目标相邻的使用者。`replaceAttackTarget` 可通过 `source.figure` 引用选中的使用者。成功替代后不再提供本窗口的后续响应。
- `source.commandResponse: "nonUniqueGroupDefeated"` 在 `figure.defeated` 响应。遭遇战开场完成后，本方非唯一普通部署组的最后一枚棋子被击败时，持牌方可选 `play` 或 `@skip`。不指定 `commandUser`。即使本方场上已无棋子，也先处理响应再计分和判胜。每次全灭同名牌只问一次，沿用指令牌取消和撤销流程。此响应的唯一操作是 `reduceDefeatPoints`。
- 遭遇战指令牌的 `source.commandResponse: "support"` 可在 `figure.beforeDefeat` 响应本方棋子受到的致命伤害。直接击败不触发。用 `commandUser` 和条件筛选使用者，`source.figure` 是使用者，`defeat.figure` 是即将被击败的棋子。普通响应结算后继续击败流程。替代响应须用 `mode: "replacement"` 和单个 `replaceDefeat`，其子操作默认作用于受伤棋子。替代成功后跳过本次击败的其余手牌响应。双方沿用支援响应的可见性和取消流程。
- 遭遇战指令牌可用 `source.commandResponse: "groupEnd"` 在 `activation.groupEnd` 响应本方普通部署组激活结束。开场完成后，有合法候选时持牌方收到一次私有待选。选 `play` 公开，选 `@skip` 保留手牌。不指定 `commandUser`，使用 `triggered`，唯一操作为 `insertGroupActivation` 或 `exchangeGroupReadiness`。前者要求尚未排入其他组。取消后不执行操作。
- 遭遇战指令牌可用 `source.commandResponse: "mover"` 响应 `figure.beforeDisplacement`。要求 `commandUser.massive: true`。开场完成后，仅本方巨型棋子普通移动或插入移动的最终落点触发，部署不触发。使用者和 `source.figure` 都是移动者。可用 `hasTargets` 预检 `movement.overlappingFigures` 中符合条件的目标。持牌方可选 `play` 或 `@skip`，结算或取消后再推离仍在场的棋子。
- 遭遇战指令牌可用 `source.commandResponse: "support"` 响应 `figure.beforeLeaveSpace`。普通移动、插入移动和效果路径逐步检查可见的敌方棋子。用 `movement.leftSpaces` 筛选相邻使用者，用 `movement.figure` 指定攻击目标。首项为 `extraAttack` 且 `requireCandidate: true` 时仅列出当前能攻击目标的棋子。响应时移动者仍在原格，本步还没扣移动点。响应结束后重新检查移动者与路径。已离场则不再移动。巨型棋子进入重叠格前也逐步检查离格，整批推离另按下文处理。
- 遭遇战指令牌的 `source.commandResponse: "support"` 也可响应 `figure.enterSpace`。只在可见的对方棋子进入格时检查手牌，按本步 `movement.enteredSpaces` 筛选使用者。同名牌同一步只问一次，可跳过。选定后 `source.figure` 指使用者，`movement.figure` 仍指移动者。
- 写明“某事之后使用”的指令牌，用 `source.commandResponse: "support"` 配在对应时点：`activation.end`（任一方每枚棋子激活结束，组内剩余棋子照常继续）、`activation.groupEnd`（任一方整组激活结束）、`figure.defeated`（用 `defeat.figure.owner`、`defeat.figure.unique` 区分）、`figure.damageSuffered`。逐个检查使用者和条件，仅持牌方收到询问，可跳过，不能用 `card.playCommands` 随时打出。
- `source.commandRedrawOnDefeat` 填非空、不重复的特性列表。仅限遭遇战指令牌，用 `triggered` 响应 `figure.defeated`，操作只填 `redrawSourceCommand`，不填费用和前置选择。己方棋子被击败前具有任一所列特性时，向该方私下询问是否从己方公开弃牌堆抽回原实例。选择 `draw` 抽回，选 `@skip` 保留弃牌。禁止抽牌、牌区停用或实例不可用时不提供。
- `source.commandDiscardFor` 填一项棋子特性。该指令牌在己方弃牌堆公开且可用时，己方具有该特性的攻击棋子可用 `attack.surgeResolve` 的主动电能力抽回该实例。受控攻击、禁止抽牌、牌区停用时不提供。单张牌的使用者条件只约束打出，不替代这里的特性要求。
- `support` 也可分别配置一个 `test.roll` 和一个 `dice.roll` 响应，只响应本方棋子的检定或效果掷骰。每个候选使用者分别按 `commandUser` 和 `conditions` 筛选。可用 `source.figure` 排除掷骰者本人。持牌方直接选棋子编号打出或选 `@skip`，仅发一次私有待选。后续效果用选中的棋子作为来源。
- 轮初指令牌可另配 `source.commandThisRound: true`，使用无费用、无兜底、无排序的 `triggered` 效果，时点为 `attack.roll` 或 `round.end`。从成功结算至换轮，按实际牌实例、阵营和原使用者（如有）触发。弃牌和使用者离场不影响后续触发。跳过或被取消时不生效，不能与 `commandCancelNext` 同用。
- 带本轮持续效果的轮初指令牌可配 `commandChooseTile: true`。地图缺少 `tileCells` 时不询问出牌。出牌未被取消时，持牌方选一个板块，公开记录到日志。本轮效果里用 `TargetSpec.onCommandTile: true` 限定当前底座至少有一格在该板块的棋子。没有所选板块时不匹配。
- `TargetSpec.exterior: true` 要求当前底座至少占一个室外格，`false` 要求全部在室内。两个位置筛选均要求 `objectKind: "figure"`，只匹配在场棋子。
- 同一张牌在攻击结束前响应后，还可配置另一个卡牌来源效果 `source.commandFollowUp: true`。只支持无费用、无兜底、无排序的 `triggered` 效果。时点为 `attack.after`。宣告时打出的牌也可以选 `attack.dicePool`，此时能读取已花费的强化标记和选定的攻击骰。服务器按本次攻击实际打出的牌实例、座位和使用棋子触发，弃牌后仍生效。跳过时不触发，插入攻击不继承。此效果不会再次询问或弃牌。
- 服务端核对参战棋子和手牌后向持牌方发私有待选，同一时点同名手牌只询问一次。选 `@skip` 保留手牌。攻方或防方选 `play`，支援选棋子编号，确认后公开该牌，按原攻击上下文执行效果，触发 `card.commandPlay` 后弃置。打出和攻击一起撤销。除另配 `source.commandAction` 的行动用法外，配置此响应的牌不能另用 `card.playCommands` 打出。攻击窗口用 `attack.attackerActive` 判断当前是否为攻击者的激活，插入行动时按暂停的原激活判断。需要激活开始视线的指令牌可读取 `attack.targetSawAttackerAtActivationStart`，即使激活开始时尚未抽到也适用。
- `card.playCommands` 的一次提交代表一个时点。本方私下抽到的指令牌也可打出，公开时清除保密归属。整批校验通过才逐张公开，当前牌的响应和待选结算后再正面放入本方弃牌堆并触发 `card.discard`。牌上的 `card.commandPlay` 效果没有一条满足条件，或首步没有可用目标时，公开前就拒绝，牌留在手里。效果已经移走时尊重效果去向。若上一张使后续手牌或使用者失效，跳过且不公开那张牌。整个时点一起撤销。不同提交的时点由玩家按牌面确定。
- `card.commandPlay` 在遭遇战把本方指令牌从手牌区正面移到本方公共场上区时触发。提供 `card.id`、`card.playSeat` 和布尔值 `card.firstPlayThisRound`。首次按座位和回合记录，撤销会还原。`card.opponentScoreLead` 为该牌公开时对手胜利分减去打牌方胜利分。正数表示打牌方落后。同批逐张取值，计入前面已结算的得分。
- `deploy.cost` 提供 `deploy.figure`、`deploy.groupId`、`deploy.seat`、`deploy.costKind`、`deploy.baseCost` 和 `deploy.optional`。整组部署时，常规状态阶段和明确标为可选部署的窗口为真。增援和开场盟友部署为假。`deploy.seat` 是被部署组的座位。整组部署用第一枚待部署棋子作为费用目标，增援用待补回的棋子。用 `context` 目标和 `selector: "deploy.figure"` 引用，待选也可用该引用。 `costKind` 取 `deploy` 或 `reinforce`。服务器合计本窗口同费用类型、同目标的 `modifyCost` 和该组的任务期修正，费用最低为零。待选、摆放和扣款共用同一批次。
- `deploy.cost` 和 `deploy.after` 都提供 `deploy.unitDefId`，取部署组的单位定义编号。用 `compare` 的 `eq` 匹配一个编号，或用 `in` 匹配多个编号。
- 在 `deploy.cost` 或 `figure.defeated` 给 `modifyCost` 加 `duration: {"type":"task"}`，按目标所属组保存修正，到本任务结束为止。击败窗口可用 `context` 目标的 `selector: "defeat.figure"` 引用刚被击败的棋子。修正计入该组同类的威胁费用，含当前费用窗口。
- `deploy.after` 在整组成功摆放后提供 `deploy.groupId`、`deploy.seat`、第一枚在场棋子 `deploy.figure` 和本次在场棋子的 ID 列表 `deploy.figures`。布尔值 `deploy.optional` 在常规状态阶段部署或标为可选部署的效果窗口中为真，其他整组摆放为假。`deploy.costCards` 列出本次费用结算采纳的一次性 `modifyCost` 的来源牌实例 ID。可用 `compare` 的 `in` 检查 `source.card` 是否在 `{"ref":"deploy.costCards"}` 中，再按需消耗奖励牌。开局部署的附属牌待选先于 `mission.start`。增援时沿用该组已有的附属牌。 `group.attached` 在附上成功后为本次附属牌和该组各在场棋子结算，可用 `modifyStat` 和 `duration: {"type":"attachment"}` 持续增减属性。牌脱离该组时结束属性修正。整组部署的 `deploy.cost` 中确认附牌后，等该组成功落位再把牌附到场上并触发 `group.attached`。 遭遇战标准开场在一方摆完全部棋子后，对该方各组依次触发，结算完再轮到对方部署。任务让双方轮流摆组时，每摆完一组触发一次。
- 服务端按当前在场实例调度效果。通常先结算任务，再按战役的 p1、p2 或遭遇战的先手方、后手方排序。检定和独立掷骰由掷骰方优先。攻击时点（`attack.*` 和 `defense.resolve`）按任务、攻击方、防守方排序。同层按效果在内容包数组的位置和稳定的实例效果编号排序。单位离场、牌离开场上区后，尚未执行的效果也会跳过。各流程负责在对应时点入队。

**目标和条件**

- 用 `compare` 读取 `room.mode`，按 `campaign` 或 `skirmish` 选择效果分支。
- `TargetSpec.woundedOnly: true` 只选在场、未失能的负伤棋子，用于 `figure` 和 `hero`，不能与 `healthyOnly: true` 同用。
- `TargetSpec.attackSightThrough: true` 用于 `token` 和 `damageable`，只留本次攻击的视线经过的标记物，写“借路障加防御骰”这类规则用。视线由攻击方来画：只要有一种合法画法不经过任何候选，就算都没经过。每种画法都绕不开时，任一画法经过的候选都算。攻击方和目标自己占的格不算经过。只在攻击棋子的时点有结果，按宣告的目标格和攻击方当前的视线能力计算。
- `TargetSpec.relation` 可填 `self`、`ally`、`enemy` 或 `any`。距离是非负整数，数量上限和数量下限 `minCount` 是正整数。`range` 目标要填 `range`，`tag` 目标要填非空 `tags` 或 `tagsAny`。`tags` 要求全部匹配，`tagsAny` 至少匹配一个。`region` 目标要填区域编号 `selector`，遭遇战可用的编号与 `regionControlled.ref` 相同。`excludeRef` 引用一个效果上下文或对象编号，在候选排序和数量限制前排除该对象，可用于从攻击后目标中排除本次攻击原目标。`healthyOnly` 只保留未受伤、未击败的棋子。`lowestBy: "damage"` 只保留当前筛选候选中累计伤害最少的棋子，并列者都会保留。`hasTargets` 使用 `minCount` 检查全部筛选后的候选数量。
- 战役的非空间英雄筛选可用 `objectKind: "hero"` 与 `includeWithdrawn: true` 纳入撤离英雄。要同时纳入失去行动能力的英雄，再填 `includeIncapacitated: true`。用 `forEachTarget` 逐人发放标记时，内层 `changeMarker.target` 用 `kind: "context"`、`selector: "iteration.target"`、`objectKind: "hero"` 和相同的纳入选项。
- `resolveAbility` 按 `effectId` 插入本包另一条效果的操作。调用时不再收取被引用效果自身的费用，`times` 可重复执行，`target` 和 `range` 可覆盖本次执行的目标与范围。对单位来源效果可填 `perActivation` 覆盖本次激活内最多执行次数，按单位棋子实例计数；同一调用的 `times` 受剩余次数限制。目标候选仍按正常的 `TargetSpec` 规则校验。被引用效果的条件不满足时跳过，能力引用嵌套最多 8 层。被引用能力的攻击保留其原编号。每次执行完按原能力的 `completion` 发结束通知，导出该次选择的目标，调用者自身不再响应这次通知。
- 卡牌效果的接收者筛选可填 `respectCardEffectImmunity: true`，按来源卡牌定义编号排除免疫棋子。选目标前可用同一筛选写 `hasTargets`，没有合法接收者时就不提供发动。固定影响持有者或事件中的棋子时，可用带该筛选的 `hasTargets` 检查 `self` 或上下文棋子。以持牌人为测距起点或转交卡牌时，照常使用原目标筛选。
- `hasTargets` 用 `target` 检查符合筛选的对象。默认至少一个候选，可用 `target.minCount` 要求更多候选。条件只读取当前可见候选。没有候选时可用 `not` 包住该条件。
- 棋子目标可用 `nearFigure` 要求附近有另一枚符合条件的可见棋子。内层填 `kind: "adjacent"` 或 `kind: "range"`，`objectKind` 填 `figure` 或 `hero`，可用 `minCount` 要求更多棋子。起点是正在筛选的外层候选，内层省略 `anchor` 和 `nearFigure`。秘密议程可在 `hasTargets` 和首个 `choose.source` 使用同一目标筛选。 `objectKind: "space"` 也可用 `nearFigure`，按格子到棋子完整底座的距离算，内层不能写视线和 `minRange`。
- `objectKind: "token"` 可用 `tokenDefIds` 筛选标记物，填一个或多个不重复的定义编号。仅公开身份的正面标记可匹配。可结合 `adjacent` 或 `range` 检查位置，也可用在待选中。
- `objectKind: "token"` 可用 `controlledBy` 按控制方筛选，`owner` 指效果当前这一方，`opponent` 指对方。沿用标记控制规则：同格或相邻处只有一方棋子才算控制，被携带的标记没有控制方。
- `kind: "all"` 取符合其他筛选条件的全部对象，不弹待选。只用在数数或逐个处理的地方，即 `hasTargets`、`forEachTarget.target`、`collectTargets.target` 和 `score.per`。要选出单个目标的操作不接受它。
- `awayFrom: {ref, range}` 只留下离 `ref` 超过 `range` 格的对象，隔着墙量不出距离的也留下。`ref` 与 `anchor` 的写法相同。和 `range`、`anchor` 一起用，可以找“离目标 2 格内、但离攻击者不在 2 格内”的标记。
- `nearest: true` 只留离 `anchor` 最近的对象，一样近的都留。先按其他条件筛，再比远近，可配合 `lineOfSight` 找“视线内最近的棋子”。隔着走不通、量不出距离的不算。用在 `place` 的 `destination` 上就是“尽可能靠近”，放不下的格子先排除。
- `terrain` 按当前地形筛选 `objectKind: "space"` 的格子，含标记物带来的地形。例如用 `{"kind":"context","objectKind":"space","selector":"movement.enteredSpaces","terrain":"~"}` 判断本步是否进入困难地形。
- 标记目标可填 `tokenSide: "front" | "back"`，只选正面或背面朝上的标记。
- `moreTargets` 填 `target` 和 `than` 两个筛选，前者的对象数严格多于后者时成立，例如比较双方在一个区域里的棋子数。只数数，不弹待选。加 `measure: "figureCost"` 改为比较两边棋子的单体费用总和，多人组按增援费算每枚。相等时都不成立。
- `selectedZone` 填 `value: "p1" | "p2"`，在当前这一方开局选的是场景里该编号的部署区时成立。轮换先手不影响结果。只用于遭遇战。
- `poolToken` 填 `ref`（随机堆编号）和 `value`（标记定义编号），该堆里有这种标记亮着时成立。随机堆见第 9 节。
- `withoutMark` 填 `markOnce` 的 `key`，去掉当前周期内已被同一效果按 `targetRef` 计过次的对象。用于“每个终端每轮限一次”，用过的终端不再列为选项，也不会让人白花行动。
- `groupMarker` 填标记编号，只留下所在部署组带有该标记的棋子。用于“被选中的组”一类规则。要按组筛选时用 `markerCount`。
- `markerCount: {markerId, operator, value}` 按对象身上某类标记的数量筛选，用于棋子、标记物和部署组目标，比较方式与同名条件相同，没有该标记时按 0 算。`markerId: "power"` 合计四类强化。例如只给还没有补给的箱子计分。
- `carrying: {tokenDefIds, minCount?}` 只留携带着这些标记的棋子，几种合起来至少 `minCount` 个，默认 1。用于棋子目标。例如 `{"kind":"all","objectKind":"figure","relation":"ally","includeSelf":true,"carrying":{"tokenDefIds":["supply-box"]}}`。
- `carriedBy` 用于标记物目标。填 `none` 只留无人携带的标记，与控制权无关。填 `owner` 或 `opponent` 按携带者属于哪方筛选，也可填棋子引用，例如 `source.figure`。
- 标记物目标的 `relation: "ally"` 和 `"enemy"` 按标记的归属方筛选，没有归属的标记两边都不算。归属来自场景标记的 `zone`、`placeToken` 或 `changeToken` 的 `owner`。
- `objectKind: "figure"` 或 `"hero"` 可加 `baseSize: { w, h }`，按棋子当前底座的宽、高精确筛选。宽、高均为正整数。
- `objectKind: "space"` 可加 `emptySpaceOnly: true`，排除在场棋子的完整底座和公开在地的中立人物占格。普通标记物的格仍可选。可在 `hasTargets` 中用同一筛选，在付款前确认有落点。
- `objectKind: "space"` 可加 `acrossWall: true`，只留下与 `anchor` 所在格共边、中间隔着一面墙（`kind: "wall"`）的格。`anchor` 可填前面选过的格，例如 `choice.first-cell`。
- `objectKind: "figure"` 或 `"hero"` 可用 `faction` 筛选单位定义上的部署阵营，值为非空编号。可同时用 `relation` 或 `seat` 筛选控制方。
- `objectKind: "figure"` 或 `"hero"` 可加 `nearToken: { defIds, range }`。服务端逐个检查候选棋子到符合定义的正面标记物的距离。至少有一枚当前座位可见的标记在指定范围内时，该棋子才符合。距离按棋子的完整底座测量。同格的距离是 0。`range` 为非负整数，`defIds` 填一个或多个不重复的定义编号。 `objectKind: "space"` 也可用，按格子到标记的距离算，例如用 `selector: "movement.enteredSpaces"` 和 `range: 0` 判断这一步走进了哪种标记所在的格，路过也算。 `objectKind: "token"` 也可用，按两枚标记的距离算，不和自己比，例如排除旁边已有同类标记的面板。 加 `none: true` 时反过来，要求指定范围内没有这类标记，例如 `range: 0` 用来避开已有箱子的格子。
- `activation.turn` 仅在对方也有可激活组时，在本方选定常规组后、`activation.beforeStart` 前触发。提供 `activation.seat` 和 `activation.groupId`。插入和轮末激活不触发。未让过时继续原组的激活前响应。
- `activation.start` 的 `activation.firstGroup` 表示本次是该方本轮第一次组激活。同组换棋子时仍为真。重置后再次激活同一组为假。
- `activation.beforeStart` 在确认一个普通或插入部署组可以开始激活后触发一次。此时提供 `activation.groupId`、`activation.seat`、`activation.hero` 及适用的 `activation.groupRef`。待选和部署窗口完成后重新检查该组与首枚棋子，再开始激活。组内换人和独立同伴激活沿用各自的时点。
- `activation.start` 和 `activation.end` 提供 `activation.figure`，指当次开始或结束激活的棋子。其他时点在有棋子激活时也提供它，指正在激活的棋子，插入行动不改变它。例如 `figure.defeated` 用 `{"type":"compare","ref":"activation.figure","operator":"eq","value":{"ref":"source.figure"}}` 表示“在你的激活期间击败”。没有棋子激活时该引用缺失。激活时还提供 `activation.seat`、`activation.groupId` 和 `activation.hero`。`activation.seat` 是开始激活的一方，`activation.hero` 表示该组是否为战役英雄组。`activation.start` 另提供布尔值 `activation.firstFigure`，只在组内第一枚棋子开始激活时为真。`mode: "activated"` 配在 `activation.start` 时，效果所属方可选择发动或跳过，不论刚开始激活的是哪一方；可比较 `activation.seat` 和 `source.seat` 来区分自己的激活与敌方响应。`source.activationTokens`、`source.activationsUsed` 和 `source.availableActivationTokens` 分别读取来源棋子所在组的激活标记总数、已用数和剩余数。`forEachTarget` 的遍历目标是棋子时，也可用 `iteration.target.activationTokens`、`iteration.target.activationsUsed` 和 `iteration.target.availableActivationTokens` 读取该棋子所在组的对应数量。剩余数最低为零。用比较 `activation.figure` 和 `source.figure` 的条件，可以限定效果只在来源棋子自己的激活时触发。
- `source.hasHeroCard.<牌定义编号>` 返回布尔值。来源棋子所属英雄自己的场上牌区有该正面可见的牌才成立。横置仍计入，停用和本任务已耗用的牌不计入。
- 英雄开始激活时，`activation.heroPlayZone` 指该英雄的场上牌区。可比较 `source.cardZone` 与该值，只在来源牌放在当次英雄场上区时响应。
- `activation.start` 和 `activation.end` 的 `activation.strain` 和 `activation.conditionCount` 读取当前激活棋子的疲劳值和状态数。
- `activation.end` 的 `activation.hasAttacked` 是布尔值。该棋子在自己的这次激活中进入过攻击掷骰步骤时为真，包含免费及插入攻击。掷骰前中止的攻击不计入。
- `heroActivationsUsed.p1` 和 `heroActivationsUsed.p2` 汇总指定座位可见的战役英雄组已用激活标记数。每组按标记枚数计，同座位的盟友部署牌不计入。没有符合条件的组时为 0。
- `board.round` 读取当前轮号，`source.unitDefId` 读取来源棋子的单位定义编号。遭遇战的卡牌来源可用 `source.discardCopies` 统计己方公开弃牌区中相同定义的其他正面牌。`source.discardCommandTag.<特性>` 统计该区其他正面指令牌中使用者条件 `tags` 或 `tagsAny` 列出该特性的牌数。每次 `removeAllConditions` 后可用 `removedConditions.count` 读取这一步实际移除的状态数，没有移除时为零。
- `source.speed` 读取来源棋子经修正的当前速度，`source.attackType` 读取当前单位面的攻击类型。没有来源棋子时引用缺失。
- `source.damage` 读取效果来源棋子当前累计承受的伤害。可用 `compare` 检查伤害阈值。没有来源棋子时引用缺失。
- 遭遇战非附属升级牌可填 `skirmishUpgrade.commandDrawSearchTag`（非空特性）。己方有该特性的在场棋子且牌可横置时，从本方指令牌堆抽入手牌前可横置并少抽一张。起手、状态阶段、手动和效果抽牌共用，每批只问一次。禁抽或实际可抽数为零时跳过。
- 先抽剩余张数，再从剩余牌堆按 `commandUser.tags` 或 `tagsAny` 私选一张匹配牌（只有一张也要确认，其他席看不到候选张数），公开牌名，盖面入手，洗混牌堆。检索入手不触发抽牌事件，也不进入仅限本批抽牌的弃置候选。检索无结果也洗牌。按检索牌费用由符合特性的己方棋子承受疲劳，零费用跳过。沿用 `effect` 待选，选棋子时带锚格 `cell`。
- `source.hasCommandTop` 在遭遇战中检查己方指令牌堆顶是否有可处理的指令牌。只返回布尔值，禁止抽牌时仍能展示或弃置。
- `source.deck` 指效果所属座位的牌堆编号，即 `p1-deck` 或 `p2-deck`。用 `source.drawableCards` 读取从牌堆顶连续可抽的张数。牌堆缺失或停用时是 0。主动抽牌效果可先用 `compare` 检查够不够抽。遭遇战中 `source.canDrawCommand` 为布尔值，按 `drawCommands` 的禁抽、牌区和顶牌条件判断能否抽一张指令牌。
- `effect.activate` 在棋子激活期间提供 `activation.figure`、`activation.seat`、`activation.groupId`、`activation.hero`、`activation.damage` 和 `activation.tokens`。后两个分别读取棋子累计承受的伤害和组的激活标记总数。场景、任务和故事书的主动效果只能由当前激活棋子的所属方发动。以这些来源配置时，`target.kind: "self"` 指当前激活棋子。 棋子激活期间，单位来源的能力只列当前行动棋子自己的。
- 场景、任务和故事书来源在单独的 `effect.activate` 时点可用 `source.activationActor: true`。当前激活且未失能的棋子成为 `source.figure`，由其所属座位发动，棋子费用和使用次数按该实例结算。效果保留任务规则的优先级。
- `context` 目标的 `selector` 是执行上下文中的对象引用。 `marker.figure` 指花费或移除标记的棋子。 `defeat.figure` 指待击败棋子，`iteration.target` 指当前遍历对象，也可在 `compare` 中按编号与已选数组比较。`choice.<id>` 引用同一效果中已完成的 `choose`，`attack.attacker` 和 `attack.target` 引用当前攻击对象。距离和相邻筛选的 `anchor` 可以指定同类引用，省略时以来源棋子为中心。关系以来源所属方判定。执行器确认引用有效且对象类型符合操作要求。
- 进入 `attack.resolve` 时，`attack.netDamage` 是花完电、处理完防御效果和无需付费或选择的最低命中距离限制后，按当前骰面算出的主目标净伤害。失手或避开为 0。这个数只用于判断此时是否询问，之后的修正和伤害替代仍照常结算。
- `attack.damage` 和 `attack.after` 时点可用 `attack.hit`、`attack.damage`、`attack.netDamage`、`attack.surge`、`attack.netSurge`、`attack.accuracy`、`attack.block`、`attack.evade` 和 `attack.dodge` 读取本次攻防结果。`attack.damage` 引用是总伤害图标数，`attack.netDamage` 是替代前的净伤害。`attack.after` 另提供 `attack.damageSuffered`，读取主目标实际承受的伤害，`attack.damagedFigures` 列出本次攻击实际造成伤害的棋子 ID，包含爆炸、顺劈和疲劳溢出，同一棋子只列一次，未造成伤害时为空数组。`attack.target.conditionsApplied` 列出本次攻击对主目标新施加的状态 ID。`attack.target.conditionApplied.<状态编号>` 可用于 `compare`，返回该状态是否在本次攻击中新施加到主目标。`attack.damagedFigures` 可用作 `forEachTarget` 的 `context` 选择器。数值可作为参数的 `{"ref":"..."}`，这些引用也可用于 `compare`。
- 自动效果可用 `completion` 在实际生效并完成全部操作后发出 `effect.after`。该窗口可读取 `effect.id`、`effect.figure`、`effect.seat` 及原窗口上下文。设置 `completion.targetRef` 可把 `choice.<id>` 等引用传给响应作为 `effect.target`。该引用没有实际值时不发窗口。窗口沿用原效果的可见范围。
- 攻击效果的顶层 `conditions`（含嵌套逻辑）可用 `compare.ref` 读取 `attack.targetSawAttackerAtActivationStart`。它按目标看向攻击者的方向，记录本次棋子激活开始、任何开始效果执行前的视线。插入行动沿用外层激活。目标是物件、任一棋子当时不在场或没有快照时不返回布尔值。仅当前内容有该条件时记录，卡牌来源还须已在场上正面启用。快照随激活保存和撤销。
- `recordAttackFlag` 用 `key` 在本次攻击记一项标记。后续攻击窗口可用 `attack.flag.<key>` 比较布尔值。同一个来源实例的不同效果定义可以读写同一项。卡牌按牌实例区分，组附属牌还按棋子区分。跳过主动响应或电购买的情况下不会登记，子攻击从空标记开始。后置窗口和攻击内的待选随存档恢复。
- `figure.strain.<棋子引用>` 读取在场可见棋子的当前疲劳。例如 `{"ref":"figure.strain.choice.neighbor"}` 读取 `choose` 保存的 `neighbor`，可作为另一枚棋子的效果数值。没有选到棋子时，可用 `hasTargets` 配合 `kind: "context"` 跳过依赖该引用的操作。
- 战役效果可通过 `mission.kind` 读取当前故事书中登记的任务种类，取值为 `intro`、`story`、`side`、`forced` 或 `finale`。共用场景按本次任务判断。
- `hand.p1.commandCount` 和 `hand.p2.commandCount` 只提供双方手上可用指令牌的数量。`threat-level` 可由双方读取。`mission.influence` 读取本任务累计获得的影响力，合计本关已同步和本批次尚未同步的影响力收入，再加上当前桌面尚未确认的影响力奖励。支出不抵扣收入，撤销的收入不计入。任务结果确定后，尚未确认的奖励包含本关满足条件的开场、任务、任务结果和路线奖励。上关延后领取的奖励不重复计入。
- `source.inOwnActivation` 表示效果来源棋子是否正在自己的激活中。插入行动沿用最外层激活者，轮末没有激活者时为假。
- 遭遇战可用 `source.figureCost` 读取效果来源棋子的单体费用，攻击窗口可用 `attack.target.figureCost` 读取目标棋子的单体费用。单人组取部署费，多人组取增援费，同伴为 0。棋子须在场且对效果座位可见。非棋子目标或缺少费用时对应引用无值，数值比较不成立。在目标费用上限等数值表达式里引用前，先用条件确认费用存在。
- 遭遇战攻击窗口可用布尔值 `attack.target.isHighestCostEnemy` 判断目标是否为全图在场敌方中单体费用最高的棋子。并列最高也满足。单人组按部署费用，多人组按增援费用，搭档按 0 计。已击败、已撤退或未放到地图上的棋子不参与比较。目标不是在场敌方棋子或有在场敌方棋子缺少单体费用时返回 `false`。
- 攻击窗口可用 `attack.target.strain` 读取目标棋子的当前疲劳数。目标是门或标记物时引用缺失。可用 `hasTargets` 和 `objectKind: "hero"` 限定英雄，用 `if` 给疲劳换算的加值设上限。
- 攻击目标检查和结算窗口可读取 `attack.targetGroup.inPlayCount` 与 `attack.targetGroup.initialCount`，分别表示攻击目标所属部署组当前在场棋子数和该组创建时的棋子数。
- 范围中心 `anchor` 支持在场实例、`cell:x:y`、`choice.<id>` 和当前事件提供的位置，也支持事件字段里的 `{ "x": 数字, "y": 数字 }` 格坐标，例如 `attack.targetCell`。按格坐标作为中心时，以该格计算距离和视线，可用于按本次选中的目标占格判断相邻。`defeat.origin` 保留击败或退出前的占格，`interact.origin` 保留成功互动目标的位置。门以全部门边两侧的可用格为中心。读取 `interact.targetKind` 可区分 `door`、`token` 和 `figure`。棋子互动可直接用 `interact.target`。多格中心按最短距离筛选，视线满足任一占格即可。找不到指定中心时没有候选。
- `interact.after` 中可用 `interact.ruleId` 匹配本次成功互动的剧本规则 ID。
- 标记物互动可用 `interact.targetRef` 读取目标的剧本引用。通过检定的互动可用 `interact.testSuccesses` 读取判定时的成功数，含累计并已扣除本次罚点。
- 在场棋子和英雄可用 `minRange` 限定最短距离，边界包含在内。可以只设下限。与 `range` 同用时下限不能超过上限，两个界限都按完整底座到中心的最短距离判断。
- `kind: "playerChoice"` 和 `objectKind: "damageable"` 或 `"figure"` 可配正整数 `attackTargetRadius`。填 `"figure"` 仅列棋子，不含门和标记。以本次指定的目标格为中心，沿用范围伤害测距，含中心格、可选棋子、正面可受伤标记和关闭的可受伤门。无需命中。缺少攻击目标格时无候选。不能同时指定 selector、anchor、range 或视线筛选。可配 `excludeRef: "attack.target"` 排除原目标，用相同筛选的 `hasTargets` 检查候选。配合 `damage` 只对选中的一项结算伤害和摧毁。
- `objectKind: "damageable"` 默认包含棋子和可受伤的物件，物件是正面、有生命值的标记物，以及关闭、有生命值、没被打坏的门。填 `tokensOnly: true` 时只选物件，不含棋子。门在边上，只有与门共边的格算相邻，数距离时数到共边的格后再加一步，和爆炸一致。`damage`、`extraAttack`、`forEachTarget` 都能对门生效，例如 `{"type":"forEachTarget","limit":8,"target":{"kind":"range","range":1,"anchor":"choice.target","objectKind":"damageable"},"operations":[{"type":"damage","amount":2}]}`。
- `context` 的 `selector` 可填 `mission.token.<ref>`、`mission.door.<id>` 或 `mission.group.<ref>`，分别查当前可见的标记物、门和组内在场棋子。用 `mission.role.<id>` 可选当前担任该岗位的可见英雄，未分配时没有候选。单个门或标记物可直接用作中心。组里只有一枚在场棋子时也可直接用作中心。组里有多枚时，用 `choose` 选一枚，再用选择结果作为中心。 `objectKind: "token"` 或 `"door"` 可列出当前对象供筛选和待选。
- 棋子离场时，它的单位效果在本次 `figure.defeated` 仍能匹配。用 `{"type":"compare","ref":"source.figure","operator":"eq","value":{"ref":"defeat.figure"}}` 限定为来源棋子自身。等于和不等于支持用 `{"ref":"..."}` 引用第二个值。引用缺失时条件不成立。
- 规则击败窗口提供 `defeat.activationTokens`，取受影响棋子所在组在处理本次击败前的激活标记总数。 `figure.defeated` 的 `defeat.kind` 区分 `wounded`（负伤）、`withdrawn`（退出）和 `defeated`（普通击败）。 `defeat.figure.owner` 是被击败时的所属座位，可与 `source.seat`（效果所属座位）比较。`tag` 可用 `ref: "defeat.figure"` 检查离场棋子的特性。用 `hasTargets` 筛选 `kind: "self"` 并指定 `anchor: "defeat.origin"`，可判断效果来源与击败前位置是否相邻或在范围内。`defeat.lastInGroup` 在该组最后一枚棋子被击败时为真。 `defeat.groupId` 是被击败棋子所在组的实例编号，开放组也提供。`setDeploymentGroupRestrictions.groupRef` 可直接引用它。若该部署组由剧本引用，`defeat.groupRef` 是该实例的剧本组编号，可用 `compare` 筛选。同单位定义的其他部署组各有自己的编号。击败响应结束后，若全组仍然被击败，其余附属牌留在持有方场上区并解除附属。
- `figure.defeated` 可用 `defeat.carried.<标记定义编号>` 读取被击败时带着几个这种标记。没带时没有这个值，比较条件不成立。响应时标记已经掉在地上。
- `token.destroyed` 在遭遇战标记物被攻击或效果摧毁、已经离场后触发，移除不算。窗口提供 `destroyed.tokenDefId`、`destroyed.owner`（归属方，没有时为空）、`destroyed.seat`（动手的一方）、`destroyed.figure`（动手的棋子，可能为空）、`destroyed.space`（原来所在格，可作 `anchor`）和 `destroyed.damage`（最后一次伤害实际承受的伤害，不超过剩余生命，直接摧毁为 0）。门被打坏不触发。
- `figure.defeated` 的 `context` 目标可用 `selector: "defeat.observers"`。从击败前能看到该棋子的其他在场棋子中选择。视线从各观察者出发，按当时的遮挡和视线能力计算。响应时仍须在场且对效果座位可见，可继续按座位等条件筛选。旧存档没有记录时没有候选。
- `figure.defeated` 可用布尔值 `defeat.canRedeploy` 判断己方被击败棋子能否通过 `redeployDefeatedFigure` 返场。整组离场查该组的再部署禁令，仍有在场成员查增援禁令，并检查启用部署点和落位。
- `figure.defeated` 可用 `defeat.figure.reinforceCost` 读取被击败棋子单位定义的增援费用。用 `defeat.figure.unique` 读取同一单位是否独特，返回布尔值。两者均受部署组可见性限制。`source.attachedGroup` 指来源牌当前所附的可见部署组。可比较 `defeat.groupId` 和 `source.attachedGroup`，并用 `defeat.lastInGroup` 确认全组被击败，再用 `finishAgenda` 处理牌。
- `figure.defeated` 可用 `defeat.figure.cost` 读取被击败棋子的单体费用：单棋子单位取部署费，多棋子单位取补员费，同伴为 0。用 `defeat.figure.unitDefId` 认出是哪个单位，例如 `{"type":"compare","ref":"defeat.figure.unitDefId","operator":"eq","value":"guard"}`。同样受部署组可见性限制。
- `objectKind` 可筛选棋子、英雄、格子或可受伤物件（含棋子）。 `lineOfSight` 筛选相对 `anchor` 的视线，缺省以来源棋子为准。设 `ignoreFigures: true` 时只忽略挡线棋子，地图遮挡照常判定。`includeSelf: true` 将来源棋子加入友方候选。要求 `lineOfSight: true` 时，明确设置 `includeSelf: true` 也允许视线起点选中场上的自己，适用于不限阵营的选人。其他筛选仍生效。`range: 1` 包含同格和相邻的目标，`adjacent` 只选相邻对象。
- `minFigureCost` 和 `maxFigureCost` 可为 `figure` 或 `hero` 设置费用下限和上限，均包含边界。两项都接受非负整数或数值表达式，也可放在 `nearFigure` 内筛选相邻棋子。单棋子组按部署费，多棋子组按增援费，同伴按零计算。用 `{ ref: "threat-level" }` 可按当前威胁等级判断。
- `minDamage` 按棋子当前已承受的伤害筛选 `figure` 或 `hero`。下限为非负整数，填 1 可只列出有伤害的棋子。
- `minStrain` 筛选当前疲劳达到指定下限的 `figure` 或 `hero`。`strainBelowEndurance: true` 要求目标有耐力，且疲劳严格少于含属性修正的当前耐力。
- `hasConditionCategory` 要求 `figure` 或 `hero` 当前至少有一项属于该类别的状态。类别取内容包 `conditions[].category`。
- `objectKind: "deploymentGroup"` 默认按实例列出双方公开、未横置且有棋子在场的非英雄部署组。正在激活的组不进入候选。可用 `seat`、`relation`、单位标签或 `maxDeploymentCostOf` 筛选。`tags` 要求全部匹配，`tagsAny` 至少匹配一个。`maxDeploymentCostOf` 填一个可见部署组引用，只保留部署费不高于该组的候选。`deploymentState: "open"` 列出指挥官方可部署且当前座位可见的备战区组，并遵循当前部署窗口的候选限制。`"reserve"` 列出尚未生成的剧本 p1 预备组，`"all"` 合并三类候选。省略时沿用已部署组。`choose` 可用 `maxCost` 按候选部署单位费用过滤部署组，或按棋子费用过滤棋子和英雄。单棋子单位使用整组部署费用，多棋子单位使用补员费用，同伴费用为 0；没有可用单棋子费用的候选不符合限制。费用上限支持数字或数值引用（可乘系数）；`remember: "task"` 会把选择保留到当前任务结束，`remember: "round"` 会保留到当前轮结束，两者均可供同一效果其他时点通过 `choice.<id>` 引用。需要在首个符合条件的激活后结束该选择时，在对应分支执行 `consumeChoice`。用 `choice.<id>` 引用已保存的组。剧本预备组候选使用 `setup.groups[].ref`，可直接传给剧本 `deploy` 操作。
- `recordDefeatAtMissionEnd: true` 允许已经入队的 `figure.defeated` 记账在判定任务结局后继续，并先于 `mission.end` 完成。可以无费用地用 `changeMarker` 调整 `source.card` 的标记。也允许无费用依次做两次 `if` 判断。若 `defeat.kind` 为 `wounded`，给 `defeat.figure` 减一枚普通英雄标记。若全体英雄的同种标记总数为零，用 `forEachTarget` 给每人发一枚。目标包含已退出和失能的英雄，不允许附带其他操作或 `else`。持续议程也可以用 `cost.exhaustForTask` 耗尽自身，并执行一次 `grantCampaignResource` 增加影响力，或一次 `resource` 调整威胁轨。调整威胁时，`resourceId` 填 `threat`，`target` 填 `p1` 或 `owner`。结局已确定时直接入账，条件和限次照常校验。
- `figure.beforeDefeat` 和 `figure.defeated` 可用 `defeat.source` 引用造成这次击败的棋子，并用 `defeat.source.owner` 读取该棋子的控制方。攻击伤害、攻击附带伤害和攻击疲劳溢出记录攻击者。棋子来源的伤害、击败和疲劳效果记录该来源棋子。任务或环境伤害没有棋子来源时，这两个字段都为空。用 `context` 目标引用时，仍会检查该棋子是否可见且在场。

- `attackedByThisActivation` 仅用于棋子目标，引用必须指向当前激活棋子。只匹配该棋子在本次激活中已掷攻击骰的直接目标，包含未命中，不含波及对象和其他棋子的攻击。
- `sameGroupAs` 用棋子或部署组引用筛选同一组的在场棋子。参考棋子可以已离场，例如 `figure.defeated` 中的 `defeat.figure`。引用找不到棋子或部署组，或所在组对效果座位不可见时，候选为空。配合 `relation: "ally"` 可排除来源棋子。
- 棋子目标可用 `hasGroupAttachment` 筛选当前小组是否有至少一张公开、正面、未停用的场上附属牌。多张也只匹配一次。
- `supplyBonus.storeStrainUntil` 为正整数。仍先按英雄耐力检查支付或计算强制疲劳溢出伤害。原本会增加到英雄身上的疲劳整批改放到持有的补给牌上，沿用 `strain` 标记。累计达到或超过阈值即弃置。规则承受窗口仍按实际承受量触发，手动 `figure.strain` 不额外触发该窗口。
- 补给牌可填 `supplyBonus: {objectRange?, woundedSpeed?, woundedEndurance?, storeStrainUntil?}`。仅当前英雄区的有效补给实例生效。物件互动距离为正整数，默认 1，多张取最大值。门从共边格再算一格，不放宽棋子距离和剧本额外相邻条件。负伤时速度、耐力加值为非负整数，默认 0，多张相加。
- 卡牌可填 `figureSpeedBonus: {amount, seat?, tag?, requiresAttachment?}`。该定义有公开、正面、未停用且未耗尽的场上牌时，符合所有条件的棋子速度增加正整数 `amount`，每种定义只计一次。横置仍生效。`seat` 限 p1 或 p2，省略时双方均可。`tag` 匹配单位标签。`requiresAttachment: true` 要求当前小组有附属牌，判定与 `hasGroupAttachment` 相同。
- 棋子目标可用 `hasDeploymentCard` 筛选是否有对应部署牌。填 `true` 只选有部署牌的棋子。填 `false` 可选英雄、同伴和单位定义标为无部署牌的棋子。可用于 `source.grantTo`。
- 棋子或英雄目标可用 `lineOfSightTo` 引用视线终点，例如 `mission.token.<标记引用>`。视线从每个候选棋子出发。若允许选自己（友方且 `includeSelf: true`），在场的终点棋子自己也算看得见。终点不可见或找不到时没有候选。可同时填 `ignoreFigures: true` 忽略棋子遮挡。
- 棋子目标可用 `unitUnique` 按单位定义的唯一性筛选。设为 false 只选非唯一单位，省略则不限。可与距离、关系和特性同时使用。
- 部署组目标可用 `unitRank` 筛出有匹配等级的单位。`deploymentState: "deployed"` 列出至少有一枚非英雄棋子在场的公开部署组，包含已用完激活标记的组。
- `deploymentState: "army"` 列出双方军队里还没全灭的部署组，棋子不必在场，包含留组，不含同伴。用 `relation` 限定本方或对方。
- `activated` 由玩家确认后执行，若时点是响应窗口则在该窗口提供选项。带费用的替代效果可放弃支付，原处理继续。费用的 `actions` 可以填写消耗的额外行动数，正整数，与 `type` 和 `amount` 描述的费用一起支付。单位可在 `effect.activate` 的主动效果中用 `cost: { type: "action", amount: 1, countsAsAttack: true }`，让含攻击的特殊行动计入本次激活的攻击次数。多个子攻击仍只记一次攻击行动。若牌面要求花两个行动，将 `amount` 设为 2。若第一步是 `extraAttack`，服务端先检查是否能发动第一段攻击。
- `cost.actionOptions` 给出按 1、2、… 个行动依次支付时的选项说明，至少两项，非空且互不重复。仅用于 `commandUser.duringActivation: true` 的指令牌，须为唯一的 `card.commandPlay` 触发效果，基础费用为 `type: "action", amount: 1`，不与其他费用合用。揭示前检查至少能支付一个通用行动。取消不扣费。结算时只列能支付的选项，只有一项时自动支付。效果用 `cost.actions` 读取实际支付量。
- `cost.chooseMovementPoints: true` 与固定移动点费用二选一。发动者在 1 到当前余额之间选择支付点数。后续操作用 `{"ref":"cost.movementPoints"}` 读取实际支付量。允许来源场上牌用 `source.allowExhausted` 在横置期间继续提供这项能力。
- `cost.movementPoints` 填正整数，用于激活期间的 `activated` 效果，时点为 `effect.activate`。指定 `commandUser.duringActivation: true` 的指令牌也可在 `card.commandPlay` 使用固定移动点作为唯一费用，须用 `triggered`。公开前检查移动点余额，取消不扣点。仅当前激活的来源棋子可支付，不能使用暂存移动点。点数不足、棋子失去行动能力或推离后禁止花点时不提供发动选项。确认时复查全部费用。支付移动点本身不扣行动，与效果及限次一起撤销。不能用于手动提示、秘密议程或电购买。
- `cost.strain` 是来源英雄支付的疲劳，填正整数。可以与行动或追踪项费用一起支付。`cost.resource` 可增加一笔按资源 ID 和付款方支付的附加资源费用，服务器在执行效果前同时检查并扣除所有费用。只需支付疲劳时可省略 `type` 和 `amount`。英雄须在场，支付后疲劳不得超过当前耐力。所有费用都够付时，`cost.optional: true` 给效果所属座位一个确认待选，可用 `hint.textZh` 指定提示。选择跳过或费用不足时继续原流程，跳过扣费、效果操作和次数扣减。电由购买窗口单独确认。
- `cost.exhaust: true` 可让场上牌的主动或触发效果支付横置来源牌的费用。来源牌须正面朝上且可用。可以只填这项费用，也可以和疲劳等费用一起结算。用 `cost.optional: true` 让所属座位确认。首步若为带 `requireCandidate: true` 的 `extraAttack`，先检查追加攻击是否合法，再询问并横置。
- `cost.exhaustForTask: true` 以耗尽来源牌支付费用。已横置的场上牌也能耗尽。任务结算会清除该状态。两种牌费用只可选一种。带 `cost.optional: true` 的主动响应只询问一次，直接列费用和跳过选项。
- `forEachTarget` 逐枚处理棋子时，里面的 `choose` 会在提示前写明棋子全名和所在的格，`action.choice` 同时带 `figureId`。同名的棋子有几枚时，用它来分清是替谁选。插入行动、挤开换位、花费强化标记这类替一枚棋子做的待选也带 `figureId`。只发给做选择的一方。示例：`{"kind": "effect", "prompt": "搬运机（第 2 组）（第 1 行第 3 列） · 选择行动", "figureId": "figure-7", "optionCount": 2}`。
- `choose.chooseSeat` 可选 `p1`、`p2`、`opponent`（效果所属方的对手）、`attack.attacker.owner`、`attack.target.owner` 或 `choice.<id>.owner`（先前所选在场可见棋子的当前所属座位）。只用于显式列出的选项。例外：场景、任务和故事书的 `choose` 从棋子里选时（`source.objectKind` 为 `figure` 或 `hero`）可填 `p1` 或 `p2`，例如 `{"type":"choose","choiceId":"helper","chooseSeat":"p2","required":true,"prompt":"选择检定的英雄","source":{"kind":"range","objectKind":"hero","range":1,"anchor":"mission.token.terminal"}}`。任务效果的所属方是触发它的一方，两方都可能触发时要写明谁选。省略时由效果所属座位选择。座位缺失或看不到效果时跳过该步。选项条件及后续操作沿用效果的来源，选择结果仍用 `choice.<id>` 读取。
- 场景、任务和故事书的 `choose` 显式选项与 `repeatChoice` 可用 `chooseSeat: "mission"` 处理任务规则的并列选择。战役由指挥官方决定，遭遇战由本轮先手决定。只转交该次选择，仍检查可见范围。
- 持续议程在 `mission.start` 用 `choose.remember: "campaignHero"` 选英雄时，`source.objectKind` 须为 `hero`。任务内与 `card` 一样，确认结算后还会把所选英雄的存档编号按 `choiceId` 写入该持有实例的 `agendaHeroChoices`。下次任务自动匹配新棋子，原英雄不在候选时跳过选择。放弃任务不保存本次选择。
- 卡牌来源的 `choose.remember: "card"` 按来源卡牌实例保存所选编号，任务结束时清除。同一牌实例的其他效果可用 `source.cardChoice.<choiceId>` 读取，单时点效果也能保存和读取。当前效果仍可用 `choice.<choiceId>` 读取本次选项。
- 多时点效果的 `choose.remember` 可填 `round` 或 `task`。同一效果来源实例和座位可在后续窗口用 `choice.<id>` 读取。填 `round` 时可以跨激活和攻击，进入下一轮时清除。填 `task` 时保留到本任务结束。再次执行同一待选时，已选项仍在候选中就直接复用。
- 结构化效果可用 `compare` 读取遭遇战公开计分 `vp-p1` 和 `vp-p2`。付费候选可按付款方当前余额筛选，再用 `resource` 修改两个座位各自的计分。扣分最多扣到 0，不会出现负分，对方得到的分不受影响。
- `ConditionExpr` 的 `all`、`any` 要填对应的非空子条件数组。`not` 要填对应的子条件对象。条件最多嵌套 24 层。
- `compare`、`counter`、`storyVariable` 需要 `ref`、`operator` 和 `value`。`eq`、`neq` 接受整数、字符串或布尔值。大小比较只接收整数。`in` 接收非空的标量数组。`compare` 的大小比较也可用 `{"ref":"..."}` 读取第二个整数。任一引用缺失或读到非整数时条件不成立。`compare` 的 `in` 可用同样的写法读取列表，例如 `deploy.costCards`。`counter` 只接收整数。
- `markerCount` 比较指定实例上某类标记的数量。填 `markerId`、`operator`、`value`，以及棋子引用 `ref` 或牌实例引用 `card`，两者选一。比较方式与 `counter` 相同。实例可见但没有该标记时按 0 比较，实例缺失或不可见时条件不成立。也可填 `target`，与 `ref`、`card` 三选一。`target` 的 `objectKind` 可填 `deploymentGroup`、`hero`、`figure` 或 `token`，合计座位可见且符合筛选的所有实例余额。没有符合的实例时按 0 比较。用 `markerId: "power"` 合计四类强化标记。用 `deploymentState: "open"` 只统计备战组。标记物也可作为 `ref`，例如 `interact.target`。可在发动提示和扣费前检查，例如 `{"type":"markerCount","ref":"attack.target","markerId":"spotted","operator":"gte","value":1}`。
- 棋子目标可用 `attackableBy` 列出非空且不重复的攻击者引用，例如 `["source.figure", "choice.ally"]`。每个候选必须同时通过所有攻击者的当前合法攻击预检。适用于 `figure` 或 `hero`，可用于 `choose.source` 和 `hasTargets`。引用失效时没有候选，沿用 `canAttack` 的状态、射程、视线和递归检查。
- `canAttack` 用 `ref` 引用发起棋子，可用 `targetRef` 指定目标棋子。省略目标时只需有一个合法目标。按当前可用攻击、视线、射程和棋子状态检查，可以在发出效果待选和支付费用前使用。填 `controlAttacker: true` 时，按 `extraAttack.controlAttacker` 的临时操控规则由效果座位预检。默认使用棋子所属座位。`controlAttacker` 仅适用于 `canAttack`。攻击目标或视线候选预检中该条件返回 false。
- `actionHistory` 需要 `scope`（`figure`、`group` 或 `seat`），可选 `action`（`move`、`attack`、`interact`、`rest` 或 `special`）和 `targetRef`。它检查本回合对应范围内已经完成的行动及目标。`firstActivation` 需要相同的 `scope`，用于判断本回合该棋子、部署组或座位是否刚开始首次激活。
- `activationMovement` 的 `state` 可填 `leftStartingSpace` 或 `atStartingSpace`，检查来源棋子本次激活是否主动离开开始时占据的格子。离开后再返回仍算离开。
- `deploymentZone` 检查 `ref` 指定的在场棋子占格是否与场景部署区重叠。省略 `ref` 时依次检查遍历目标和效果来源棋子。`zoneOwner` 可填 `self` 或 `opponent`，相对于该棋子的所属座位判断，省略时检查本方部署区。标准开场按实际选择的部署区判断。换先手不交换部署区。旧存档没有选区记录时沿用原座位。
- 遭遇战中，地图 `tileCells` 的每个实例和剧本标有 `controlTile: true` 的区域都可单独选择。编号冲突时只使用剧本定义，未揭示的区域不会从地图补回。选择范围包含同格和相邻格，判定板块控制只算实际占格。未标注板块时提供手动结算选项，不从背景图推算。标记按实例编号处理，仅选未被携带的正面标记或可计分的背面任务标记。先排除不参与控制的棋子再扣减，双方都还有人就继续争夺。轮末效果、控制计分和补抽完成后，换轮清除控制修正。
- `{"type":"regionControlled","ref":"dock","value":"p1"}` 判断指定剧本区域是否已揭示且由该方独占。`value` 可填 `p1`、`p2`，或相对当前结算方的 `owner`、`opponent`。遭遇战的 `ref` 也可填场景 `regions` 的编号、内建部署区 `zone.self` 和 `zone.opponent`，或地图 `tileCells` 的实例编号。任一底座占格落在区域内才参与，邻格不算。双方都有或都没有参与时无人控制。区域和标记的控制都不计中立、失能和被 `control.check` 排除的棋子。区域随剧本通过 ZIP 导入。此条件不可用于 `control.check` 本身。
- `{"type":"sourceControlsToken","ref":"panel"}` 要求来源棋子本人参与控制指定剧本标记，且该标记归本方独占。只认公开、正面、在场、未被携带且未失能的标记。`ref` 填剧本引用。和区域归属一样，不能在 `control.check` 条件内反查。
- `{"type":"hasInteractionCandidate","ref":"source.figure","asHero":true}` 按棋子当前位置检查是否有合法互动目标。可选的 `asHero` 与 `chooseInteract` 相同，默认关闭。不能用于 `interact.check`。
- `{"type":"canInteract","ref":"source.figure"}` 判断棋子当前能否互动，遵守 `blockInteraction` 限制。任务用 `source.activationActor` 提供互动时要加这个条件，因为它不走 `action.interact`，也不触发 `interact.*` 时点。不能在 `interact.check` 里使用。
- `tag` 需要 `tag`。填 `ref: "attack.weapon"` 时检查本次攻击所选武器的 `traits`，没有卡牌武器或该特性时条件不成立。其他引用沿用现有目标和单位特性检查规则。`sharedTag` 需要 `ref` 和 `otherRef`，两者可引用可见棋子或本效果刚展示的部署组 `revealedGroup`；至少有一个单位特性同时存在于两项引用时成立。`otherRef` 仅用于 `sharedTag`。`phase` 需要 `phase`（`setup`、`activation`、`resolution`、`status` 或 `ended`）。`round` 需要正整数 `round`，`distance` 需要非负整数 `distance`，`lineOfSight` 需要布尔值 `lineOfSight`。`figureState`、`cardState` 需要 `state`，`missionEvent` 需要 `ref` 引用剧情事件。缺省检查该事件是否曾触发。可填 `scope: "round"`，只检查当前轮已触发的事件。

**冻结的操作参数**

操作参数与 `type` 同级。下表中带 `?` 的字段可省略。目标参数使用 `TargetSpec`。必填目标参数缺省时从效果的 `target` 继承。`delta` 是有符号整数，其他数值按表校验。`amount`、`count`、`delta`、`difficulty`、`radius`、`points` 及费用变动的 `limit` 可用 `{"ref":"上下文键","multiplier":2}` 引用数值，也可用 `{"sum":[数值项...]}` 求和、`{"subtract":[被减数,减数]}` 求差或 `{"min":[数值项...]}` 取最小值。数值项可继续嵌套，最多 16 层，单个列表最多 16 项。数值项可以是整数或带可选整数 `multiplier` 的引用。执行时检查中间值和结果是否在整数范围内，并按该参数原有的最小值限制结果。骰子编号必须已在内容包定义。

| `type` | 参数 |
|---|---|
| `damage` | `amount` ≥ 0、`target`、`damageType?`、`resolveDamageHooks?`（布尔值）。有后续操作时默认先处理这次伤害排入的响应及其后续响应，包括击败前替代和击败后响应，再继续本效果。显式设为 `false` 可推迟响应，设为 `true` 则最后一步也等待。后续操作按棋子当前是否在场、底座等条件重新筛选。 |
| `distributeDamage` | `amount`（非负整数或数值表达式）和 `target`。效果所属座位从符合筛选的在场英雄中逐点分配伤害。每名英雄最多分到其持有的激活标记数，已用的标记也计入。总量超过候选容量时按容量结算。选完后，每名英雄所分到的伤害合成一笔按普通伤害结算。 |
| `distributeStrain` | `amount`（非负整数或数值表达式）和 `target`。沿用 `distributeDamage` 的英雄筛选、分配待选和激活标记上限。选完后，每名英雄所分到的疲劳合成一笔按普通疲劳结算，超出耐力的部分转为伤害。 |
| `destroyToken` | `target` 选一个对效果所属座位可见的地图标记物。移除标记物并清理其互动记录。剧本按 `destroyed` 记录，供标记物移除事件使用。 |
| `removeToken` | `target` 选一个对效果所属座位可见的地图标记物。移除标记物、清理互动记录，剧本原因记为 `removed`。移除物资箱时不抽补给牌，领取计数不增加。 |
| `strain` | `amount` ≥ 0、`target`。遭遇战中，目标棋子的所属座位可以从自己的牌堆顶弃置指令牌。通常每张抵消 1 点疲劳。对方场上区有公开生效的 `skirmishUpgrade.doubleEnemyStrainDiscard: true` 时，每两张抵消 1 点，不叠加。只列牌堆顶连续可弃的完整组数对应的张数与抵消点数，选项编号为弃牌张数，确认后公开弃置。凑不足一组或跳过时不弃，剩余疲劳转为伤害。 |
| `cleave` | `amount` ≥ 0、`target` |
| `addCleave` | `amount` 为非负整数或数值引用。在 `attack.declare`、`attack.beforeSurges`、`attack.surgeSpend`、`attack.surgeResolve` 或 `attack.resolve` 为本次攻击增加顺劈。默认与已有顺劈相加。填 `separate: true` 时单独保留这一项。普通合计项先选，再按登记顺序逐项使用 `attack.cleave`，每项可独立选择目标或跳过，全部选完再结算。未命中、主目标没有实际受伤或顺劈被禁止时均不询问。 |
| `recover` | `resource`（`damage`、`strain`、`strainThenDamage` 或 `both`）、`amount` ≥ 0、`target`。用 `strainThenDamage` 时，战役英雄先按总额度恢复疲劳，再用剩余额度恢复伤害。 |
| `restoreHeroFace` | `target` 可选取在场、未失能且没有伤害的负伤英雄。`allowDamaged: true` 也允许有伤害的英雄，原伤害保留。翻回健康面并保留生命加成，疲劳按翻面后的耐力（含持续效果加成）裁剪。可填正整数 `remainingHealth`，翻面后额外承受健康面总生命超过该值的部分。 |
| `applyCondition` | `conditionId`（包内状态编号）、`target`。可加 `duration: {type}`，支持当前攻击、激活、轮次或任务。花电时点对主目标施加的状态默认等该目标实际受到攻击伤害后结算。若独立于攻击伤害，填 `requiresAttackDamage: false` 即可当场施加。给攻击者自身的状态关键词须显式填 `requiresAttackDamage: true`，直接获得状态的句子不填。`attack.beforeSurges` 也可对攻方或主目标显式填 `true`。这些状态都等主目标实受至少 1 点攻击伤害才施加。 |
| `replaceAppliedCondition` | 仅用于 `condition.applied`。填 `category`，由效果所属方将棋子刚施加的状态换成同类另一种。原实例须仍在场且可弃置。候选不含已持有或免疫的状态。作为首步时，没有候选不询问、不付费。仅一种可选时自动选中。弃置和新获得分别触发通知，替换不会再算作原棋子施加。 |
| `gainConditions` | `target`、`category`、`count`（正整数或数值引用）、`chooseSeat?`。逐个为目标选择该类别中尚未持有且未免疫的不同状态。默认由效果所属座位选择，填 `opponent` 时由对手选择。候选不足时按可用数结算，数量引用为零时跳过。全部选完按次序获得，沿用状态触发和整批撤销。 |
| `discardConditionOrPower` | `target`、`optional?`。由效果方选择有可弃置状态或强化标记的棋子，再弃置一个状态或一枚强化标记。排除保留状态和免疫该牌效的棋子。同类标记只列一次。填 `optional: true` 可在选棋子时跳过。 |
| `removeCondition` | `target`、`conditionId?`（包内状态编号）。省略编号时按目标当前状态选一项，可用 `category` 筛选类别。默认由效果座位选择。填 `chooser: "targetOwner"` 时，由能看到效果和棋子的目标座位选择。填 `optional: true` 可跳过，即使只有一项也提问。必选且只有一项时直接弃置，没有候选时跳过。 |
| `removeAllConditions` | `target`、`category?`（类别编号）。移除该类别的全部状态及其有效期记录。省略类别时移除全部状态 |
| `blockCondition` | `category`（类别编号）。在 `condition.applyCheck` 中阻止来源棋子或获授能力的棋子获得该类别的状态 |
| `setConditionImmunity` | `target`（在场棋子）、`enabled`（布尔值）。按棋子实例启用或解除状态免疫。可填 `category` 仅操作指定类别。全部状态免疫和各类别免疫独立保存，任一命中就阻止新状态 |
| `setDamageImmunity` | `target`（在场棋子）、`enabled`（布尔值）。按棋子实例启用或解除伤害免疫，免疫期间伤害不增加，疲劳超出耐力也不会转为伤害 |
| `deferDefeatUntilActivation` | 无参数。用于 `figure.defeatCheck` |
| `blockDamageRecovery` | 无参数。用于 `damage.recoverCheck` |
| `reduceDefeatPoints` | `amount` 为正整数。仅限 `nonUniqueGroupDefeated` 响应。该组本次全灭的胜利分价值减少指定数值，最低为 0。若同时有 `halfVictoryPoints`，先减少部署牌分值，再将所得胜利分减半向下取整。原部署费用仍用于同分判定。 |
| `doubleDefeatPoints` | 无参数。只用于任务来源的 `figure.defeated`。本次击败的部署组全灭时，对方得到的胜利分翻倍，累计击败费用不变。通常配条件 `defeat.lastInGroup`。先算减分，再翻倍，最后算减半。 |
| `defeat` | `target`。可选布尔值 `halfVictoryPoints` 仅用于指令牌的 `card.commandPlay`，为真时本次击败若使部署组全灭，对方获得的该组胜利分减半并向下取整。击败被替代或仍有组员时不影响后续计分。 |
| `addDie` | `pool`、`die`（骰子编号）、`count` ≥ 1 |
| `setAttackDiceChoice` | `choice: {count, limits, maxPerColor?}`。仅用于 `attack.declare`，覆盖本次攻击的基本攻击骰选择规则，字段含义与 `attack.diceChoice` 相同 |
| `revealDeploymentGroup` | 战役卡牌在 `attack.declare` 用 `unitDefIds` 指定指挥官方单位名单。指挥官方私下从己方在场、开放、预备组中选一组，公开日志只显示所选单位名。原组保留其位置、可见范围和部署资格。首步无候选时跳过费用和响应。同一效果后续用 `sharedTag` 的 `ref` 或 `otherRef` 填 `revealedGroup` 比较单位特性，`revealedGroup.unitDefId` 可读单位定义编号。 |
| `replaceAttackDiceFromOpenGroup` | 无参数。战役卡牌可在 `attack.declare` 让所属座位选择一张备战区部署牌。候选沿用 `deploymentState: "open"`，牌上须有至少一枚伤害或电强化标记，单位须有攻击骰池。作为首步时，没有候选便跳过费用和效果。可用 `cost.exhaust` 横置来源牌。所选单位的固定骰池或选骰规则用作本次基本攻击骰池。攻击类型、防御骰及其他改骰效果照常结算，强化标记留在备战组上。与 `setAttackDiceChoice` 同时使用时，采用最后结算的宣告骰池效果 |
| `setDiceFromAttribute` | `pool: "attack"`、`attribute`（攻击者当前棋子面的属性名）。仅用于 `attack.dicePool`，用该属性骰池替换武器的基础骰池，保留专注和额外骰，再按顺序处理加骰、移骰和换骰 |
| `removeDie` | `pool`、`count` ≥ 1、`selector?`、`choose?`（`optional` 或 `required`） |
| `allowHeroInteraction` | `attributes`（非空属性名数组）。用于单位被动效果的 `interact.check`。允许来源棋子满足门和标记物互动中的 `hero: true` 发起者条件。只开放列出的属性检定，组合检定要求每项属性都在清单内。其余条件、检定方式和累计进度沿用原规则。 |
| `blockInteraction` | `target?`（棋子目标筛选）。`interact.check` 被动限制，筛选命中的发起者不能互动 |
| `blockControl` | `target?`（棋子目标筛选）。`control.check` 被动限制，筛选命中的棋子不参与控制计数 |
| `suppressAbilities` | `effectIds` 是单位效果编号数组，`target` 筛选棋子。省略时长时，目标棋子本轮不再触发所列能力，下轮自动恢复。正面场上牌用 `grantTo` 在 `activation.start` 授予主动效果时，首步可用 `duration: {type: "activation"}`，不填目标和前置选择。只停用激活棋子当前面持有且尚未停用的所列能力，没有匹配项就不询问、不付费。该次激活结束即恢复。附属牌可在 `group.attached` 使用 `duration: {type: "attachment"}` 代替 `target`，其所附部署组的棋子（含增援）在该牌生效期间停用所列能力 |
| `ignoreFigureBlockers` | 无参数。用于 `visibility.check`，同时作用于攻击和能力。 |
| `blockFigureSight` | 无参数。用于 `visibility.check` |
| `blockAttackTarget` | 无参数。单位、状态或附属卡牌的被动目标限制 |
| `suppressAttackKeyword` | `keyword`（`pierce`、`blast`、`cleave`）或 `conditionId`（包内状态编号），二选一。在 `attack.roll`、`defense.resolve` 或 `attack.resolve` 取消本次攻击的对应关键词。已购买的电照常花费，其余效果继续结算。 |
| `attackTargetAdjacentToVisibleSpace` | `attack.targetCheck` 被动规则。可选布尔值 `includeObjects` 默认关闭。开启后，除敌方棋子外，远程攻击也可指定与视线内空格相邻的可攻击标记物。保留物件攻击限制和沿途遮挡。门仍按共边空格的视线判定 |
| `extendAttackReach` | `reach`（至少为 2 的整数）。`attack.targetCheck` 被动规则，自动将来源棋子的近战射程提高到至少该值。候选、确认及结算前复核都使用修正后的射程。武器改装只影响所装武器。用 `attack.weapon.baseReach` 读取所用武器定义中的近战射程，缺省为 1。远程武器和无武器攻击没有该值。临时射程修正不会改写这个值，攻击预检和正式攻击效果都能读取 |
| `modifyAttackSight` | `ignoreFigures?`（只能填 `true`）、`originRange?`（正整数）、`ignoreSourceFigure?`（只能填 `true`）、`forActivation?`（只能填 `true`）。`ignoreSourceFigure` 仅用于 `attack.targetCheck`。在 `attack.targetCheck` 也可仅填 `ignoreFigures`，来源棋子的攻击视线会忽略所有棋子。其余字段用于 `attack.targeting`。`forActivation` 须同时填 `ignoreFigures: true` |
| `modifyAttack` | `options`（1–32 个选项；每项须有唯一 `id`、`label`，并至少填正整数 `reach`、整数 `damage`、非负整数 `recoverStrain`、`cleave`、`pierce`、状态定义编号 `conditionId` 或正费用电能力 `ability` 之一）。仅用于 `attack.targeting`。选中的 `conditionId` 在继续攻击宣告前施加给攻击者。无费用的 `triggered` 效果可只填一个 `modifyAttack`，直接让攻击方从合法分支中必选一项 |
| `rerollDie` | `pool`（`attack`、`defense`、`test`、`dice.roll` 的 `free`，或攻击时的 `attackOrDefense`）、`count` ≥ 1、`selector?`、`choose?`（`optional`、`required` 或仅攻击掷骰窗口可用的 `oneOrMore`）、`chooseSeat?`（攻击掷骰窗口）、`attackIcons?`（攻击掷骰窗口的攻击骰面图标总数）、`recordFlag?`（攻击掷骰窗口的重掷标记） |
| `rerollDie` 按骰池归属重掷 | `attack.roll` 可填 `rolledByOwner: true`，不与 `chooseSeat` 或 `opponentRerolls` 同用。效果方选骰，攻击骰由攻击方重掷，防御骰由防御方重掷。混合池只能选一颗。同池多颗先决定全部换骰方式，再一起重掷。重掷和响应完成后才执行下一步。 |
| `rerollDie` 指定对手重掷 | `attack.roll` 时用 `pool: "attack"`、`choose: "required"`、`count: 1`、`opponentRerolls: true`，不填 `chooseSeat`。效果方指定一颗骰，符合下文唯一公开选项规则时直接选定。仍由对手重掷，只有对手能选择换骰或指定骰面。重掷响应按对手实际重掷处理。 |
| `rerollDie` 按检定协助者计数 | 在 `test.roll` 用 `pool: "test"` 和 `choose` 时，可用 `countTargets: TargetSpec` 代替 `count`。每名匹配的棋子提供一次重掷额度，零名时跳过。由检定者从可重掷的骰子中选择。用 `excludeRef: "test.figure"` 排除检定者。 |
| `removeDefenseDieResult` | 仅用于 `attack.beforeSurges`。从重掷后有权查看的防御骰中选一颗，移除其结果。保留骰面、重掷记录、其他骰与固定修正。同一颗不能重复选择。此时 `attack.remainingDefenseDice` 返回还能选的颗数，结果已锁定时为零。 |
| `chooseDieFace` | `pool: "attack"`、`attackIcons?`、`choose?`（`optional` 或 `required`）。在 `attack.roll` 选一颗攻击骰并指定骰面，视为该骰已重掷。在 `attack.beforeSurges` 选一颗攻击骰和它的另一面。 |
| `replaceDie` | `pool`、`from?`（骰子选择器）、`to?`（骰子编号或非空编号数组）、`chooseFrom?`（`optional` 或 `required`）、`chooseTo?`（布尔值）、`differentFrom?`（仅 `true`） |
| `addSurge` | `ability` 用单位 `surges` 的单项格式，`cost` 为正整数。能力可在同一次购买中组合伤害、精度、穿透、恢复、爆炸、顺劈和状态等字段。攻击宣告效果可通过 `test.onSuccess` 给本次攻击增加一次可购买的能力。 |
| `addSurgesFromCarriedWeapons` | `cardDefIds` 为武器定义编号数组，只能在 `attack.beforeSurges` 使用。战役英雄本次攻击选用的武器以外，列出的已携带、公开且未停用武器所带电能力会加入本次攻击。 |
| `addSurgeFromFigure` | `target` 限定有范围的友方棋子。`attack.powerMarker` 时选择该范围内的另一枚友方棋子及其当前面的一项电能力，加入本次攻击。 |
| `shareFigureSurges` | 在 `attack.beforeSurges` 用单位来源的无费用触发效果，将来源棋子当前面 `surges[]` 加入本次攻击。必填 `target`，使用 `kind: "attacker"`、`relation: "ally"` 和 `range` 筛选另一枚友方攻击者，可加 `tagsAny` 限定标签。购买沿用原费用和 `maxUses`，效果作用于当前攻击及其参战棋子。 |
| `modifyRoll` | `field`（攻击时为 `accuracy`、`damage`、`surge`、`block`、`evade` 或 `dodge`，检定时为 `successes`）、`delta`、`roll`（`"current"`、`"attack"` 或本次掷骰 ID） |
| `convertRoll` | `pool`（`attack` 或 `defense`）、`from`、`to`（骰面图标或图标数组）、`count`（正整数或数值引用）。单个图标不能与 `from` 相同，数组可包含 `from` 以保留该图标。每个来源图标会生成 `to` 中的全部图标。配合 `choose` 的数值选项引用，可由玩家决定转换数量。 |
| `lockAttackResults` | 用于 `attack.beforeSurges`。可填 `results`，键为 `accuracy`、`damage`、`surge`、`block`、`evade` 或 `dodge`，值为该图标最终的非负整数总数。未列出的图标沿用当前总数。 |
| `allowPowerMarker` | `target` 筛选可借出强化的友军棋子，`markerIds?` 限定可借用的强化类别。只在 `attack.beforePowerMarker` 生效。 |
| `convertPowerMarker` | `markerId?` 限定原强化类别，`as` 是支付时视作的强化编号。只在 `attack.beforePowerMarker` 生效。 |
| `modifySurgeUses` | `amount` 或 `maxUses`（正整数，二选一）。多个 `maxUses` 和原上限取最大值，再加各项 `amount`。在 `attack.beforeDeclare`、`attack.dicePool` 或 `attack.beforeSurges` 给本次攻击的每项电能力增加可购买次数。 |
| `pierce` | `amount` ≥ 0、`roll`（同 `modifyRoll`） |
| `reducePierce` | `amount?`（正整数或数值引用），`convertTo?: "damage"`。在 `defense.resolve` 或 `attack.resolve` 扣减本次攻击穿透。省略 `amount` 时扣完，最低扣到 0。可把实际扣减量加为伤害 |
| `blast` | `radius` ≥ 1、`amount` ≥ 0、`target`（中心）、`damageType?`、`excludeRef?`、`includeCenter?`（布尔值）、`wholeFootprint?`（仅 `true`）。只在 `figure.beforeDefeat` 且显式指定 `target: {kind: "context", selector: "defeat.figure"}` 时可用 `wholeFootprint`。从该棋子各占格分别按原规则计算范围，合并去重后每个棋子、标记或门只结算一次。省略时沿用原中心格。 |
| `addBlast` | `amount`（正整数或数值引用）。用于 `attack.declare`、`attack.dicePool`、`attack.beforeSurges`、`attack.surgeSpend`、`attack.surgeResolve` 或 `attack.resolve`。给本次攻击加爆炸值，与固定爆炸及已购买的电爆炸一起结算 |
| `reduceBlast` | 用于 `attack.damage`。从 `attack.blast` 所示的累计爆炸值中扣减。填 `amount` 时最多扣该数（非负整数或数值引用），省略时最多扣完。填 `prompt` 后，若可扣数大于 1，由效果座位选择扣多少。可用 `storeAs` 保存实际扣减量，最低为 0。同一窗口的后续效果读取剩余值，`attack.after` 读取最终的爆炸值。显式 `blast` 操作独立结算 |
| `damageAroundAttackTarget` | `radius`、`amount`，均为正整数或数值引用。用于 `attack.after` 或 `attack.surgeAfter`。本次攻击命中时，从指定的目标格结算范围伤害。中心及范围内可受攻击的棋子、标记物和关闭的门各承受一次。主目标被格挡到零伤害时也照常执行 |
| `move` | `target`、`destination`（格子引用、`{x,y}`、同格式的坐标数组或筛选 `objectKind: "space"` 的 `TargetSpec`）、`points?` ≥ 0、`mode?`（`voluntary`、`voluntarySpaces`、`exactSpaces` 或 `push`）、`resolveMovementHooks?`（布尔值）。用格子筛选时可填 `optional: true` 让玩家跳过。可填 `allowStay: true` 把符合终点条件的当前格也列入候选。可用 `direction`（`north`、`south`、`east` 或 `west`）代替 `destination`，只用于 `mode: "push"`，沿直线推至多 `points` 格，被挡住就停下，一格都走不了则留在原地。可填 `requireCandidate: true` 筛掉没有合法终点的棋子。若本操作是效果首步，没有候选就不提供发动或扣费。用 `storeAs` 保存完成移动或选了原地的棋子 ID，供后续 `context` 目标引用。跳过或没有候选时保存空值。`occupiedTarget` 可替代 `destination`，填写筛选棋子的 `TargetSpec`，先选目标棋子，再从其占格中选择落点。可用 `storeOccupiedAs` 保存选中的棋子实例 ID，供后续 `context` 目标引用。此模式不支持 `allowStay` 和 `exactSpaces`。移动触发的响应默认先结算，再继续该效果。设 `resolveMovementHooks: false` 可推迟响应，离格打断仍先处理。可填 `onMoved` 操作数组，在棋子实际移动至少一格后执行，再继续剩余效果。跳过或原地停留时略过该数组。坐标从 0 起，单轴小于 256 |
| `interact` | `target`（棋子、标记物或门）、`figure?`（棋子引用）。复用互动候选、检定、费用和 `interact.after` 响应，完成后继续当前效果序列。互动作为当前效果的一部分执行，不另扣行动，但仍按互动规则扣除 `movementPointCost`。可填 `asHero: true`，只选门或标记物，并在本次互动满足剧本的 `hero: true` 发起者条件。可填 `bonusSuccesses`（正整数或数值表达式），只在本次互动需要检定时增加成功数。 |
| `openAdjacentUnlockedDoor` | `target`（作为位置基准的在场棋子）。从该棋子底座贴着的关闭门中排除已锁门，并应用效果座位的开门权限。单扇自动打开，多扇由效果座位选择一扇。直接改变门状态，触发剧情开门条件。可写在 `move.onMoved` 中，结合 `move.storeAs` 引用推动过的棋子，并以 `relation: "enemy"` 限定敌方棋子。 |
| `chooseDoorAction` | `figure?`（默认来源棋子或时点棋子）、`interact?`（默认 `true`）、`damage?`（正整数或数值表达式）。从底座贴着的关闭门中选择一扇及一项操作。互动走完整的免费互动流程，保留剧情条件、检定及响应。直接伤害只选有生命且仍可受伤的门，伤害足够时走正常的门摧毁流程。作为首步时先查候选，再提供效果和收取费用。使用现有 `effect` 待选。 |
| `closeDoor` | `target` 必须筛选 `objectKind: "door"`。只列出在场且已打开的门，关闭所选门的所有地图边。作为首步时先查候选，再提供效果和收取费用。跨门底座按合法推移路线寻找最近空位，若有并列则由棋子控制方通过现有 `effect` 待选决定。没有合法空位时该批次报错。 |
| `openDoor` | `target` 必须筛选 `objectKind: "door"`，`optional?`。只列出关着的门，打开所选门的所有地图边。不看上锁和 `openSeats`，没有关着的门时跳过。作为主动效果首步且未设为可选时，先检查范围内有可打开的门才提供行动。 |
| `chooseInteract` | `figure?`（棋子引用，默认来源棋子或时点棋子）。可以在与 `interact` 相同的时点使用。从发起棋子当前可用的门、标记物及棋子互动中选择。单一候选直接执行，多项用现有 `interact.choose` 待选。互动及其响应完成后，继续当前效果序列。同样支持 `asHero` 和 `bonusSuccesses`，费用沿用 `interact`。作为首步时，没有候选就不提供主动效果或支付效果费用。 |
| `waiveInteractionAction` | 只用于 `interact.before`。免除当前互动的行动费用，无参数。 |
| `replaceTestAttribute` | `attribute` 指替换后的属性。只用于 `test.beforeRoll` 的单属性检定。先按新属性重建骰池，再加状态及效果提供的骰子。多个替换取第一个。 |
| `place` | `target`（棋子）、`destination`（`TargetSpec`，必须筛选 `objectKind: "space"`）、`onPlaced?`（成功放置后执行的操作数组）、`requireCandidate?` 和 `fitAroundDestination?`（布尔值）。候选格按筛选条件由玩家选择，落点须可占用，不校验移动路线或移动点。`requireCandidate` 筛掉没有合法落点的棋子，且本操作为效果首步时，没有落点就不提供发动或支付费用。`fitAroundDestination` 允许所选空格位于完整底座内任意位置。可横放或竖放，若有多种合法落法，再选底座占格。可以在 `onPlaced` 中用 `extraAttack` 的 `optional` 提供攻击。若费用填 `countsAsAttack: true`，跳过攻击也占用本次激活的攻击行动额度。`optional: true` 允许跳过选格。即使只剩一个合法格也询问，跳过不执行 `onPlaced`。 |
| `pushOutsideRegion` | `target`（在场棋子）、`regionId`（当前地图区域编号）。底座与区域相交时，按合法推移路线找最近的可占格，完整底座必须在区域外。只在战役的此操作中，常规推移找不到落点时，两格或六格长方形底座可转向，巨型可经室内。按平移或转向步数取最短路线。途中不得穿墙或穿过关闭的门，巨型不能穿过其他巨型，落脚时整副底座仍须合法。唯一落点自动落位，并列时由棋子控制方选，需区分朝向时选项列出全部占格。进格和离格都按步触发。战役防循环计数对同一枚棋子的一次清场路线，按每种效果、每个时点各计一次。没有合法落点时该批次报错 |
| `placeToken` | `tokenDefId`（包内标记物定义编号）、`destination`（`TargetSpec`，筛选 `objectKind: "space"`，可指定范围等条件）、`count?`（正整数，默认 1）、`optional?`（默认 false）。依次选择不同的地图格，默认可与棋子同格。设 `allowOccupied: false` 可排除在场棋子的完整底座和公开在地的中立人物占格，普通标记物仍可同格。填写 `source?`（筛选 `objectKind: "token"` 的 `TargetSpec`）时，逐枚选择在场标记物作为来源，再选它对应的放置格。`destination` 直接填写相邻、范围或视线要求，省略 `anchor`。每个来源最多选一次，没有可用落点的来源不会出现。候选不足时按实际可用数量放置。设 `optional: true` 可提前结束选择。选完后一次放置全部公开标记物，随效果所在批次撤销。默认沿用定义的生命、防御和地形。可用 `health?`（正整数或数值表达式，如 `{"ref":"threat-level"}`）给当批物件设初始生命，沿用定义中的攻击阵营和防御。可用 `terrain?`（`~`、`x` 或 `#`）覆盖本批标记物实例的地形。卡牌效果可填 `linkToCard: true` 将单枚新标记关联到来源牌实例。此时省略 `source`，`count` 为 1。之后该牌可用 `source.placedToken` 读取这枚标记并以它的当前格为中心。标记离场、被携带或对效果座位不可见时引用为空。再次关联时以最新标记为准。 遭遇战可填 `owner: "owner" | "opponent"` 写明归属，`storeAs` 记下放置的标记，供后面的步骤用 `kind: "context"` 引用。 |
| `pushToken` | `target` 筛选可见且未被携带的在场标记物，须填 `objectKind: "token"`。`spaces` 为非负整数或数值表达式，例如引用检定的 `storeAs`。结果为 0 时直接继续后续效果。默认按格推动。可填 `movementSeat: "p1" | "p2"`，此时 `spaces` 为移动点，按指定阵营计算经过敌人和困难地形的费用，不可同时开启 `ignoreTerrain` 或 `allowOccupied`。按点移动的标记和带 `neutralFigure` 的标记可穿过中立单位，默认不能与其叠停。效果所属座位按剧情标记物推动规则选落点，或跳过并留在原格。`allowOccupied: true` 允许与棋子共格。可填布尔值 `excludeSameDef`，默认关闭。开启后，推动有定义的正面标记时，其他可见、正面、未被携带且定义相同的标记只阻挡终点，途中可经过。只更新原标记坐标，后续效果可用新坐标，整批可续跑及撤销。`ignoreTerrain: true` 忽略地形格和地形边，墙、关闭的门和地图外格仍阻挡。选格待选向选择方提供 `movingTokenId` 和选项 `cell`。只有实际改变坐标后才执行 `onMoved` 操作数组。逐格处理时用 `spaces: 1`，把下一步放入本步的 `onMoved`，跳过即停止。任务规定往哪走时，`toward`（引用，如 `choice.prey`）只留离它最近的终点，不能停在原地，已经不能更近就不动；`mostAdjacent`（用 `all` 或 `region` 的棋子筛选）只留相邻棋子最多的终点，原地就是最多时可以不动。两项不能同时填 |
| `placeGroupNearDeployment` | `groupRef`（己方在场组的实例引用，如 `activation.groupId`）。选择一个己方启用的部署点，再把该组所有在场棋子依次放到离该点最近的可占格。按完整底座到部署点的最短距离计算，同距由玩家选。移开整组原底座来算候选，等全部落点确认后一起更新。放不下整组时保留原位置 |
| `extraMovement` | `target`、`points` ≥ 1、`immediateOutsideActivation?: boolean` |
| `extraAttack` | `attacker`、`perAttackDie?`（按自身基础攻击骰数重复）、`weaponOf?`、`target?`、`controlAttacker?`（由效果座位临时操控攻击棋子，见第 7 节）、`attackerCondition?`（确认追加攻击后、宣告前给攻击棋子施加的状态编号）、`requireCandidate?`（首步在询问或扣费前校验合法候选）、`excludeTargetRef?`（普通攻击待选排除对象的引用）、`excludeTargetRefs?`（普通攻击待选排除的对象引用）、`excludeDiceRefs?`（临时攻击排除的选骰记录引用）、`excludeWeaponRef?`（普通攻击待选排除武器牌实例的引用，通常指向前一次 `storeAs` 的 `weaponCardId`）、`optional?`（由攻击棋子所属座位确认）、`attack?`（临时攻击定义）、`weapon?`（武器定义编号、桌面实例编号、`melee`、`ranged`、`attack.weapon`、`source.card` 或 `trait:<特性编号>`）、`attackType?`（`melee` 或 `ranged`，覆盖选中武器的本次攻击类型）、`attackFrom?`（借用攻击类型和骰池的来源）、`surges?`（临时攻击电能力）、`attackModifiers?`（本次攻击的精度、伤害、电、穿透、额外攻防骰、电能力、移除一颗攻击骰或临时抑制攻击能力响应）、`storeAs?`（战果引用前缀，结果含 `weaponCardId`） |
| `extraAction` | `target`、`actionKind?`、`perHostileDefeat?` |
| `insertAction` | `target`（行动棋子）、`actionKind?`（`move`、`attack`、`moveThenAttack`、`moveAttackSpecial`、`attackSpecial`、`additional` 或 `general`）、`points?`（移动点，≥ 1）、`attackTarget?`（指定攻击目标）、`attack?`（临时攻击定义）、`attackFrom?`（借用攻击类型和骰池的来源）、`weapon?`（武器定义编号、桌面实例编号、`melee`、`ranged`、`attack.weapon`、`source.card` 或 `trait:<特性编号>`）、`attackType?`（`melee` 或 `ranged`，覆盖选中武器的本次攻击类型）、`surges?`（临时攻击电能力）、`attackModifiers?`（本次攻击的精度、伤害、电、穿透、额外攻防骰、电能力、移除一颗攻击骰或临时抑制攻击能力响应）、`countsAsAction?`（攻击是否消耗本次激活的一个攻击行动）、`countsAsAttack?`（已支付行动的攻击是否占用本次激活的攻击额度） |
| `waitForInsertedActions` | 无参数。等本批已排入的插入行动完成或跳过，再从下一步继续当前效果。包括插入行动触发的响应、待选及新增插入行动。续跑随批次存档和撤销。队列为空时直接继续。只用于任务内。 |
| `choose` | `choiceId`、`source`（`TargetSpec` 或非空选项数组）、`required`（布尔值）、`prompt`、`excludeChoiceId?`（先前待选的 `choiceId`）、`remember?`（`round`、`task`、`card` 或 `campaignHero`）、`oncePerOption?: boolean`。数组元素可用编号或 `{id, label, condition?}`，可加 `chooseSeat?`。只显示满足条件的选项。没有候选时跳过 |
| `repeatChoice` | `prompt`、`chooseSeat?`（与显式选项的 `choose` 相同）、`options`（1–32 个 `{id, label, condition?, operations}` 对象）。每次只显示当前满足条件的选项。选中后完整执行该项操作，再重新检查条件并提示选择。跳过或没有选项时继续执行后续操作。战役任务中途结束时停止重选。各分支用 `condition` 检查费用和合法目标，并在 `operations` 内实际支付或消耗次数。投影与提交沿用普通效果待选。 |
| `consumeChoice` | `choiceId`。清除本轮按 `remember: "round"` 保存的对应选择 |
| `if` | `condition`（条件对象）、`then`、`else?`（操作数组） |
| `sequence` | `operations`（操作数组） |
| `resolveAbility` | `effectId`（本包另一条效果编号）、`times?`（1–8，默认 1）、`target?`（覆盖被引用效果的目标）、`range?`（覆盖目标范围）、`perActivation?`（单位来源效果在本次激活内的执行上限） |
| `payOpponentScore` | 防守方指令牌在 `attack.beforeSurges` 的首步。打出且未被取消后，由防守方选择正整数胜利分，最多支付现有余额。双方计分等额转移，后续操作用 `storeAs` 指定的键引用实付值。无可支付点数或结果已锁定时不询问。 |
| `transferScore` | `amount?`（正整数，默认 1），用于 `round.end` 或 `attack.declare`。将目标棋子所属座位的对手计分转给该座位，最多转移对手现有计分。省略目标时使用效果来源棋子。 |
| `markOnce` | `key`、`scope`（`round`、`activation`、`attack` 或 `task`）、`per?`（`source` 默认、`group`、`shared`、`seat` 或 `effect`）、正整数 `limit`。`per: "group"` 按来源棋子的部署组共用次数，要求效果有棋子来源；各组独立计数。`per: "shared"` 在同一周期内让不同来源和效果定义按 `key` 共用次数。`per: "effect"` 在同一周期内按效果定义和 `key` 共用次数，不同来源的该效果实例共用次数。`per: "seat"` 额外区分使用方，同一方的多个来源共用次数，对方单独计数。组内各效果使用同一个 `limit`。设为 `scope: "attack"` 时，每次攻击独立计数，子攻击也有自己的次数。未设置 `onSuccess` 时，达到上限会跳过本次效果中剩下的操作。设置 `onSuccess`（操作数组）时，只有成功计次才执行该分支，后续步骤继续。设置 `onSuccess` 后可另加 `targetRef`，按该引用解析出的单个目标实例独立计次，找不到或找到多个目标时跳过。用 `forEachTarget` 逐个处理标记物时，`targetRef` 可填 `iteration.target`。也可引用部署组，如 `activation.groupId`，用来做“每组每轮第一次”。攻击窗口的可选发动响应若首步是未配置 `onSuccess` 的共享攻击标记，达到上限时直接略过该响应。确认发动并执行到该步时才计次，跳过仍可询问下一来源。同一效果若另有前置待选，按实际首步判断。 `activation` 范围在没有棋子激活时仍可用。从上一激活结束到下一激活开始共用一次计数，首个激活之前也单独计数。 |
| `recordAttackFlag` | `key`。可在宣告、骰池、掷骰、`attack.beforeSurges`、电、防御和伤害窗口登记本次攻击标记。攻击还在进行时，`effect.after` 响应也可以登记。 |
| `emitStorySignal` | `id` 为剧情信号名，`figure?` 为发起棋子实例的上下文引用，例如 `attack.attacker`。省略 `figure` 时发出无发起棋子的信号。效果操作完成后按队列顺序处理。指定棋子但找不到实例，或任务已结束时跳过。 |
| `revealStoryEvent` | 可填 `prompt`。任务结束前由指挥官方从带 `earlyReveal` 且尚未触发、跳过或提前公开的事件中选择一项。候选为空时直接继续。选中后通过 `story.revealedEvents` 公开说明，事件照常等待自己的触发条件。 |
| `replaceAttackTarget` | 只用于 `attack.replaceTarget`。`target` 填棋子目标筛选或棋子引用。按当前武器、视线和射程重新检查。`ignoreRange?: true` 跳过原攻击射程检查，仍检查目标状态和视线。多个合法占格时由效果所属座位选择。 |
| `searchSupplyCrate` | `figure?`（棋子引用，默认来源棋子或时点棋子）。战役中让英雄方的绑定同伴从相邻或同格的可见补给箱中选择一箱，再从牌堆顶抽一张补给给携带该同伴的英雄。单一候选直接搜寻，多项走通用 `effect` 待选。每个箱子实例每场任务只能搜寻一次。箱子保留在地图上，仍可正常领取。搜寻无领取记录及信用点。作为主动效果首步时，找不到携带者、可搜箱子或补给牌就不提供该效果。 |
| `discardSupplyCrate` | 无参数。在 `interact.beforeSupplyDraw` 将本次互动的补给箱按普通移除记录。英雄照常抽牌，领取计数不增加。 |
| `discardSupplyDraw` | 无参数。在 `interact.supplyDraw` 把本次抽到的牌移入英雄方弃牌区，保留牌面可见性。 |
| `chooseSupplyPair` | 必填 `prompt`。仅供英雄方在 `interact.beforeSupplyDraw` 或 `card.draw` 使用。领箱前从牌顶两张中选一张，与其他替换抽牌只采纳先结算的一项。效果或同伴直接抽入英雄牌区时，用本次抽到的补给和牌顶一张供选择。未选实例放回牌底，不洗牌。只有一张时照常领取。待选只发给英雄方。 |
| `replaceSupplyDraw` | `count?`（正整数，默认 1）、`cardDefIds`（非空且不重复的牌定义编号数组）、`prompt`。只用于 `interact.beforeSupplyDraw`。英雄方从牌堆顶 `count` 张中筛选匹配牌定义，选一张代替默认抽牌并放入本次领取者的英雄牌区，然后洗匀剩余牌。没有匹配项时不待选，默认抽牌照常完成。候选只发给英雄方。 |
| `exhaust` | `card`（卡牌引用）、`zone`（牌区引用）、`weaponOf`（英雄棋子引用）三选一。待选参数同 `readyCard`。`weaponOf` 可加 `weaponType?: "melee" \| "ranged"`。直接引用可填 `forTask?` |
| `discard` | `card`（卡牌引用），可加 `destination` 牌堆引用 |
| `card.move` | `card`（卡牌实例引用，可用 `card.id` 指向本次事件牌）、`destination`（目标牌区引用，可用 `source.cardZone` 指向来源牌所在区）或 `destinationHero`（棋子目标，只列有场上牌区的战役英雄）二选一。移到英雄场上区时仍保留原持有记录。按目标牌区调整牌面可见性，移入弃牌堆触发 `card.discard`。英雄区和弃牌区的正面补给牌对双方公开。补给牌在英雄牌区之间转交时同步持有者，保留横置和标记。从弃牌堆移到英雄牌区时改由该英雄持有，并解除横置。 |
| `draw` | `deck`（牌堆编号或 `source.deck`）、`count` ≥ 1、`visibility`、`destination?`（指定牌区，可用 `source.cardZone` 指向来源牌区。补给牌直接抽入英雄牌区时登记接收英雄，不增加领取箱数）。`ifAvailable: true` 时若剩余张数不足则跳过这次抽取 |
| `chooseMoveCard` | `zone`、`destination`（效果所属座位的不同牌区编号，也可用 `owner.hand`、`owner.discard`、`owner.deck`、`owner.play`）、`prompt`、`deck?`（筛选牌种）、`optional?`、`shuffle?`、`onSuccess?`（移动成功后才执行的操作数组）。从手牌区公开弃置指令牌时，后续步骤可用 `discardedCommand.cost` 读取该牌登记的费用。 |
| `preventMutualAttacks` | 先选使用者视线内的一枚敌方棋子，再选视线内的一枚友方棋子。本轮这两枚棋子不能互相宣告攻击。重定向、顺劈等后续结算不受影响。 |
| `claimTerminals` | 遭遇战中本轮由效果所属方控制所有公开正面、未被携带的终端，覆盖通常的控制判断，包含轮末抽牌。 |
| `reduceOpponentControl` | 遭遇战中由使用者选所在或相邻的一个标记实例或一块已标注板块，本轮只对所选对象少计对方一枚参与控制的棋子。 |
| `preventCommandDraw` | 遭遇战本轮双方不能抽取指令牌。包括手动抽牌、效果抽牌和状态阶段自动抽牌。 |
| `preventOpponentCommands` | 遭遇战本轮对方不能打出指令牌，包括手动打出、阶段、攻防、掷骰和取消响应。 |
| `revealCommandForScore` | 无参数。仅用于 `round.end`。公开展示此时己方指令牌堆顶的牌名和费用。效果方可花费等量胜利分抽取、弃置并获得等量胜利分或原样放回。分数不足或禁抽时不提供抽取。零费用仍可选。空堆直接跳过。沿用抽牌和弃牌触发。 |
| `drawCommands` | 遭遇战中从本方牌堆顶私下抽 `count` 张指令牌，张数为正整数。对手能看到增加的手牌背面和数量，看不到牌面。遇到空堆或不可抽牌即止。若填写 `discardOnePrompt`，持牌方只能从本次抽到的牌中选一张公开弃置。仅抽到一张时自动弃置，没有抽到时跳过。 |
| `returnRandomCommand` | 遭遇战中随机从对手手中取一张可用指令牌，暗置回对手牌堆顶。空手时跳过。 |
| `inspectBothCommandTops` | 无参数。遭遇战中，发动方私下查看双方各自最上面的一张指令牌，可跳过或将其中一张公开弃至原持有方的弃牌区。空堆和不可用的顶牌不提供选项，不向下找牌。未弃的牌不移动。 |
| `inspectCommandTop` | 遭遇战中，效果所属方私下从对手牌堆顶连续可用的前 `count` 张指令牌中选一张公开弃置。可选的非空字符串 `prompt` 只给选择方看，省略时按实际可选张数问“从对方牌堆顶{n}张指令牌中弃掉哪张？”。仅一张时自动弃置，余牌顺序不变。仅实际弃牌后执行可选的 `onSuccess`，其中可引用已登记的 `discardedCommand.cost`。 |
| `discardRandomCommands` | 遭遇战中，从 `side` 指定方（`owner` 或 `opponent`）的可用指令手牌中随机公开弃置 `count` 张。不足时弃完，弃足才执行可选的 `onSuccess`。两种操作的 `count` 都是正整数。 |
| `removeOpponentCommandDiscard` | 无参数。限遭遇战指令牌的 `card.commandPlay`。移除对手公开弃牌区内的可用指令牌实例，同时清除这些实例的借用资格。不触发弃牌，不撤回本轮已结算的效果。空堆仍继续后续操作。 |
| `discardCommandTop` | 遭遇战中连续公开弃置对手牌堆顶的 `count` 张指令牌。遇到空堆或不可用的牌即停止。逐张触发弃牌，不触发抽牌。 |
| `redrawSourceCommand` | 用于 `source.commandDiscardFor` 或 `source.commandRedrawOnDefeat` 的单操作效果。支付电或确认抽回后，从己方弃牌堆将原牌盖回手牌，保留其他弃牌顺序并触发抽牌窗口。 |
| `redrawCommandHand` | 遭遇战中由效果所属方按 `prompt` 选择一个阵营。该方将手中可用指令牌洗回指令牌堆，再私下抽 `count` 张，牌不足时抽完。两项均必填，张数为正整数。 |
| `offerCommandDiscard` | 遭遇战中由对手选择是否从其指令牌堆顶连续公开弃置 `count` 张（正整数）。`prompt` 为必填写的提问。仅对手看到选项，不展示牌名。弃足才执行可选的 `onSuccess`，跳过或牌数不足时不弃牌并执行可选的 `onFailure`。不触发抽牌。 |
| `inspectCommandHand` | 遭遇战中仅向效果所属方展示对手的指令手牌名称，默认确认后继续。可填 `mayDiscard: true` 允许查看者选择其中一张公开移到对手弃牌区。仅实际弃置后执行 `onSuccess` 操作数组，可用 `discardedCommand.cost` 读取费用。跳过或空手时不执行。 |
| `returnExchangePayment` | 无参数。将本次己方支付的原实例盖回本方手牌，保留其他弃牌顺序。回手不触发抽牌，也不受禁止抽牌影响。后续 `drawCommands` 仍按正常抽牌规则处理。 |
| `exchangeCommandDiscards` | `prompt`、`paymentPrompt`。遭遇战中，效果所属方私下从对手手中选一张费用已登记的指令牌。再选自己手中费用等于或高于它的指令牌，也可跳过支付。支付时同时公开弃置两张牌，分别进入各自的弃牌区。 |
| `chooseSupplyCard` | `target`（本方在场的已登记英雄）、`cardDefIds`（非空且不重复的牌定义编号数组）、`prompt`。可用正整数 `topCount` 替代 `cardDefIds`。英雄方按编号检索或从牌顶指定数量中选一张牌，放到该英雄的牌区，再洗剩余的牌 |
| `searchDeck` | `deck`、查看数量 `count` ≥ 1、`destination` 牌区、`cardDefIds?`（从整副牌按定义筛选）、`returnUnselected?`（`bottom`）、`shuffle?`、`prompt?`、`chooser?`（`owner`、`p1` 或 `p2`） |
| `peekDeck` | `deck`、`chooser?`（`owner`、`p1` 或 `p2`）。查看牌堆顶牌后选择放回牌堆顶或牌堆底。默认仅选择者看牌，设 `reveal: true` 时在公开日志展示一次牌名，放回位置仍由选择者决定 |
| `arrangeDeck` | `deck`、`count` ≥ 1、`destination?` 弃牌区、`chooser?`。查看牌堆顶若干张，逐张选择弃置，再依次选择余牌的牌堆顶顺序。设 `orderOnly: true` 时仅查看和排序，不可指定弃牌区。牌数不足时处理剩余牌。 |
| `readyCard` | `zone`（牌区引用，可用 `source.cardZone`）或 `card`（卡牌引用，常用 `source.card`）二选一；按牌区待选可填 `requireCandidate?`（布尔值）、`deck?`（卡牌定义的牌种名称）、`deckKind?`、`cost?`（费用精确匹配）、`prompt?`、`chooser?`（`owner`、`p1` 或 `p2`）、`optional?`（布尔值）、`onSuccess?`（操作数组） |
| `readyGroup` | `target`（选组时用 `objectKind: "deploymentGroup"` 且 `deploymentState` 为 `used` 或 `spent`。按在场棋子筛选时用 `objectKind: "figure"`，只列出可重置的已用非英雄组成员，选中后重置整组）或 `groupRef`（部署组引用，常用 `choice.<id>`）二选一 |
| `reveal` | `object`（牌、标记物或牌堆引用）、`visibility` |
| `resource` | `resourceId`、`delta`、`target`（也可填 `p1`、`p2`、`owner` 或 `opponent`） |
| `reduceResourceIncrease` | `amount`（正整数或数值引用）。仅用于 `resource.beforeIncrease`，从本次待入账的增量中扣减，最低减到零。 |
| `roll` | `dice`（非空骰子编号数组）、`storeAs`、`visibility?`、`roller?`（棋子引用） |
| `test` | `attribute` 或 `attributes`、`target`（仅 `mission.event` 可改填 `heroRole` 岗位 ID，直接由任职英雄检定，离图也有效。无有效人选时跳过并向 `storeAs` 写 0）、`difficulty` ≥ 1、`onSuccess?`、`onFailure?`（操作数组）、`storeAs?`（保存修正后的成功数，分支及同一效果的后续操作可读取）。`attributes` 是不重复的属性编号数组，由实际检定棋子的控制方选一项。`successModifier?` 为有符号整数，与疲劳奖励和检定响应合计后应用，最终成功数最低为零，骰面数不变。`strainBonus?` 可填 `{cost, successes}` 固定支付，或 `{maxCost, successesPerCost}` 选择额度，两项均为正整数。选择额度时，检定英雄的控制方可在 0 至 `maxCost` 点间选择，且不能超过剩余耐力，每点增加 `successesPerCost` 个成功。费用在创建骰记录前通过通用效果待选处理，所获成功数计入 `test.successModifier`。费用窗口不使用 `strainBonus`。检定记录和检定响应沿用发起效果的私密座位。检定完成后再执行分支及剩余效果。岗位检定可加 `adjacentAllies: true`。仅在该次检定的三个响应窗口内，同方任职英雄、换图暂收的开场盟友及在场友军彼此视为相邻、距离 1 且有视线。响应沿用持有者及实际费用，不改变落点。 |
| `modifyCost` | `costKind`、`target`、`delta`、`limit` ≥ 0（改价幅度上限），`duration?: {type: "task"}`（在部署费用或击败窗口为目标组登记任务期费用修正）。指挥方在 `deploy.cost` 对本次 `deploy` 改价还可指定 `figureCount`，为 1 到组人数的整数，同次只能指定一次，不与 `duration` 合用 |
| `changeMarker` | `markerId`、有符号 `delta`、`label?`，以及棋子、标记物或部署组 `target`，或牌实例引用 `card`。发放一枚普通标记时可设正整数 `supplyLimit`，同种标记按全场合计，到上限不再增加。加 `moveExisting: true` 时，只要有合法来源就可挪一枚。供应有余时可改选从供应拿，已用尽时可跳过。 |
| `distributePowerMarkers` | `amount`（非负整数或数值表达式）和筛选在场棋子的 `target`。效果所属座位逐枚选择接收者和强化种类。同一棋子可接收多枚。默认每种最多选一次。可用 `powerId` 固定发放一种强化，允许重复，不能同时按防御骰分配。可填 `powerByDefenseDie`，键为防御骰编号，值为强化编号。此时只列当前面含匹配防御骰的棋子，每枚只选匹配的强化，允许重复。此操作作为首步且没有匹配棋子时跳过费用和待选。 |
| `transferMarker` | `markerId`、正整数或 `"all"` 的 `amount`，来源填 `target` 或 `card`，去向填 `destination`（棋子或部署组）或 `destinationCard`（牌实例引用）。`markerId: "power"` 时选余额足够的强化类型 |
| `readMarker` | `markerId`、`storeAs`，以及棋子或部署组 `target`，或牌实例引用 `card` |
| `spendMarker` | `markerId`、`storeAs`，以及棋子或部署组 `target`，或牌实例引用 `card`。由效果所属座位从 0 到余额选择数量并支付 |
| `spendMarkerForRoll` | `markerId`、参战棋子引用 `figure`（`attack.attacker` 或 `attack.target`）、非空且不重复的 `fields`（`damage`、`accuracy`、`block`、`evade`） |
| `attachToGroup` | `remainingFigures?`（正整数，限部署后、击败后或激活中附属，要求恰好有此数量的在场组员）、`faction?`（单位阵营编号）、`attackType?`（按所属单位定义筛选 `melee` 或 `ranged`）、`tags?`（必须具备的全部标签）、`tagsAny?`（至少匹配一项的非空标签列表）、`baseSize?: {w, h}`（组里每枚棋子的底座宽高都须匹配）、`storeAs?`（将是否确认附上写为布尔值，可供同次效果的分支读取）、`influenceCost?`（正整数）。给出的筛选须同时满足。整组部署可在 `deploy.cost` 或 `deploy.after` 询问是否附上来源牌。`effect.activate` 的秘密议程由指挥官方从符合筛选的本方在场组中选一组，可选正在激活组以外的组。没有候选时不显示主动选项。选 `@skip` 可跳过。附上时将手牌公开移到场上牌区。`influenceCost` 用于 `deploy.after` 的手持秘密议程，来源只填 `groupAttachment: "available"`。余额足够且组合法时才询问。确认后同步扣除战役影响力并公开附牌。撤销退费，牌回手牌并保留已公开的信息 |
| `chooseGroupAttachment` | `cardDefIds`（非空且不重复的牌定义编号数组）。仅用于无费用的单位触发效果，时点可填 `deploy.after`、`skirmish.setupComplete`、`round.start`。通过 `choice.resolve` 提交牌定义编号或跳过选项。确认后建立正面朝上的场上牌实例，标记 `supplyAttachment: true`、`attachedToGroupId`，再触发 `group.attached`。换牌时归还旧牌并清除它的附属期修正。小组无在场棋子或被移除时归还供应牌 |
| `finishAgenda` | `action: "discard" \| "shuffle" \| "choose"`。在任务内处理已公开的来源议程。弃置移出本战役。洗回将牌放回牌堆的随机位置。填 `choose` 时由指挥官方二选一 |
| `grantRoundAction` | `effectId`（同一秘密议程中设置 `source.roundGrant: true` 的效果编号）。在 `round.start` 公开议程后执行。特殊行动保留到本轮结束，议程可继续弃置或洗回。 |
| `grantActivationAction` | `effectId`（同一秘密议程中设置 `source.activationGrant: true` 的效果编号）。由 `secretAgenda: true` 的主动效果在 `effect.activate` 公开议程后执行。可用 `hasTargets` 按 `activation.figure` 的特性筛选可打出议程的时机。行动由这枚棋子支付，原议程可在授予时离场，也可在行动结算后用 `finishAgenda` 处理。 |
| `drawCampaignAgenda` | 无参数。指挥官方在启用整备的战役任务中免费取得议程牌堆的顶牌。秘密牌进己方手牌，持续议程进公开场上区，任务型议程按类型登记。强制任务在当前任务结算后进入队列。牌堆空时跳过。撤销后恢复牌堆顶和原持有状态。 |
| `validateRoster` | `faction`（来源单位阵营编号）、`maxGroups`（非负整数）。可填 `allowedFaction`（允许的异阵营编号）和 `tags`（非空且不重复的允许标签）。至少填一项。用于 `skirmish.setupComplete` 的无费用单位触发效果。在场来源的阵营匹配时，检查本方所有部署组，含备战区和载入方案的组。同伴和没有阵营的单位不算外援。`skirmish.prepare` 开场检查时就按同一规则核对，不合格不能开始部署。异阵营组须符合已填写的阵营和标签，标签至少命中一个，组数合计不得超过上限。可填 `forbiddenPlayDecks`（本包中存在、非空且不重复的牌堆名列表），禁止本方在场上区公开摆出这些牌。校验失败可改好阵容后重试 |
| `consumeCampaignReward` | 无参数。当前效果来源是战役奖励牌时，将牌从桌面和战役存档一并移除。撤销操作会恢复存档中的牌。任务结算后不能执行。 |
| `removeCampaignReward` | `seat`（`p1` 或 `p2`）、`cardDefId`（奖励牌定义编号）。用于 `campaign.settle`。确认结算时移除指定座位持有的该奖励的全部实例，没有持有时直接继续。房间牌区、持有记录与结算一起写入。 |
| `chooseCampaignCreditPayment` | 用于启用整备的战役的 `mission.start`，效果须对英雄方可见。填写 `amount`（正整数或数值表达式）、`prompt` 和 `onDeclined`（操作列表），可选 `onPaid`。英雄方确认后从战役扣团队信用点，再执行 `onPaid`。选择跳过或余额不足时执行 `onDeclined`。扣款与房间进度一起保存。 |
| `grantCampaignResource` | 用于启用整备的战役。填写 `resource` 和 `amount`（非负整数或数值表达式）。在 `mission.end`，`influence` 和 `xp` 给指挥官方，`credits` 给英雄方，经结算预览确认后入账。持续议程可在 `figure.defeated` 配置 `influence`，随触发的桌面批次写入战役存档，撤销批次会一并恢复余额。 |

`blast` 在攻击相关效果中沿用攻击结算，在其他效果时点立即结算。非攻击爆炸从中心格计算半径，伤害范围内可受攻击的棋子、标记物和关闭的门。非攻击爆炸填 `includeCenter: true` 时也伤害占据中心格的棋子和标记物。`excludeRef` 可引用来源或上下文棋子，使该棋子不受此次非攻击爆炸影响。标记物达到生命值时移除，门达到生命值时摧毁并触发开门事件。

`pool` 可填 `attack`、`defense` 或 `test`。`visibility` 可填 `owner`、`all`、`p1` 或 `p2`。引用、选择器和未列出枚举的名称使用非空字符串。每个操作数组最多 32 项，最多嵌套 8 层。骰子、选项数组最多 32 项，坐标路线最多 256 格。

`replaceDie` 可用 `chooseFrom` 让效果所属座位先从当前指定的攻击或防御骰池选择一颗匹配 `from` 的骰子，省略 `from` 时可选任意骰子。`optional` 允许跳过替换。`chooseTo: true` 再让该座位从包内同骰池的定义选择替换骰，此时可省略 `to`。同时使用 `chooseFrom` 和 `chooseTo: true` 时可填 `differentFrom: true`，替换候选排除原骰的编号，对应骰池须有至少两种骰子。骰子待选用于 `attack.dicePool`，防御骰也可在 `attack.declare` 选择。待选替换防御骰时，指定的 `to` 也须为防御骰。

棋子、牌、部署组和标记物的标记按房间实例记录，可用 `source.card` 引用来源牌。标记物的实例标记随标记物投影提供。加标记时可用 `label` 指定中文名。已有同类标记时沿用原名。减到零时移除记录。转交需要来源持有足够数量，数量不足时不转交。`readMarker` 把数量存入当前效果，后续数值参数可用 `{"ref":"<storeAs>"}` 读取。没有该标记时读到 0。

部署组标记使用 `objectKind: "deploymentGroup"`。用 `deploymentState: "open"` 选择还在备战区的组。部署成功后，在 `deploy.after` 可用 `{"kind":"context","objectKind":"deploymentGroup","selector":"deploy.groupId"}` 引用该组，并用 `sameGroupAs: "deploy.groupId"` 筛选接收标记的棋子。`markerCount.ref` 也接受可见的部署组实例引用。强化标记的持有上限适用于接收标记的棋子。

`transferMarker.amount: "all"` 从已选来源逐枚转交，直到余额为零或没有合法去向。每枚可另选接收者。使用 `destination` 时可加 `allowStop: true`，从第二枚起可以跳过接收者选择，余下的标记留在原处，继续执行后续操作。配合 `markerId: "power"` 可逐枚分配各种强化标记。选择过程可重连续跑，整批一起撤销。来源也可以是标记物。

标记物身上的标记双方都看得到，随标记物移动，标记物离场时一起消失。例如每轮末，双方把自己控制的补给箱上的强化标记分给箱子所在格或相邻的友军，每个箱子再得 2 分：

```json
{ "type": "forEachSeat", "operations": [
  { "type": "forEachTarget", "limit": 16,
    "target": { "kind": "all", "objectKind": "token", "tokenDefIds": ["supply-crate"], "controlledBy": "owner" },
    "operations": [
      { "type": "transferMarker", "markerId": "power", "amount": "all",
        "target": { "kind": "context", "objectKind": "token", "selector": "iteration.target" },
        "destination": { "kind": "playerChoice", "objectKind": "figure", "relation": "ally",
          "anchor": "iteration.target", "range": 1 } },
      { "type": "score", "points": 2 } ] } ] }
```

`distributePowerMarkers` 指定 `powerId` 时最多分配 32 枚，其余模式最多四枚。指定 `powerId` 时可加 `allowStop: true`，即使只有一个接收者也逐枚询问。选择跳过后不再分配，保留已分配的标记，已付费用不退。省略时仍按指定数量发放。数量为 0 或无合法接收者时直接跳过。用 `sameGroupAs: "activation.groupId"` 可限定到当前激活组。超出持有上限时，各棋子的控制方分别选保留项，整批选择完成后一起写入。待选沿用 `effect`，支持重连续跑和撤销。

`figure.defeated` 在棋子离场时保留离场前的标记余额。同一击败事件的响应共享余额，转交后立即扣减，响应结束后未转出的标记随事件结束。棋子留在地图上的负伤事件继续读取棋子当前余额。`markerCount` 用 `ref: "defeat.figure"` 检查余额，`readMarker` 和 `transferMarker` 可用 `{"kind":"context","selector":"defeat.figure"}` 作为读取或转出的来源。接收棋子可用 `anchor: "defeat.origin"` 按离场前的占格筛选。

`spendMarker` 将实际支付的数量存入 `storeAs`，后续操作可以引用该数量。没有可用标记时直接存 0。余额较大时先选数量范围，再选具体数量。确定数量后才扣标记，选择与扣款可以随同一批次续跑或撤销。

`spendMarkerForRoll` 用在 `attack.beforeSurges`、`defense.resolve` 或 `attack.resolve`。攻防时花标记改结果的能力填 `attack.beforeSurges`。结果锁定后不询问，也不扣标记。常用 `triggered`，按参战角色和武器类型设置条件。指定棋子须归效果所属座位控制且持有该标记，才会询问。每选一个字段就扣一枚标记，并给本次攻击的该字段加 1。用尽余额自动续跑，也可随时选择 `finish` 结束。同一窗口的每次选择沿用 `effect` 待选，重连和撤销沿用普通攻击批次。

补给牌主动或触发效果的 `cost.claimedCrate: true` 消耗当前持有英雄领取的 1 个补给箱。没有可用箱子时不能支付。转交牌不会转交箱子。任务结算只计算剩余箱子。旧桌面中没有领取人记录的箱子照常结算，不能用于付费。

标记费用填写 `{"type":"marker","amount":1,"marker":{"id":"charge","card":"source.card"}}`。付款实例可改用 `figure: "source.figure"` 或其他棋子引用。`figure` 和 `card` 二选一。存量不足时不能使用效果。只填 `type: "marker"` 和 `amount` 的旧定义仍读取编号为 `marker` 的计数器。

强化标记使用 `power.damage`、`power.surge`、`power.block`、`power.evade`。发放任意强化标记时，用 `changeMarker` 和 `markerId: "power"`。控制方在 `effect` 待选里逐枚选类别，一次最多选 32 枚。棋子默认最多同时持有两枚强化标记。任务期间可用 `modifyStat` 提高指定棋子的上限，叠加后最多 32 枚。发放或转入时若超出上限，控制方通过 `effect` 待选决定保留哪些标记。上限高于两枚时按类别选择保留数量，只有一种合法选法时自动选。

**第二批操作**

| `type` | 参数 |
|---|---|
| `modifyStat` | `stat`（`health` 生命、`speed` 速度、`strain` 耐力、`powerLimit` 强化标记持有上限、`accuracy` 攻击精度）、`delta`、`target`、`duration: {type}`（附属牌在 `group.attached` 可填 `attachment`）。`strain` 修正同步计入英雄疲劳费用、受疲劳溢出和休息恢复量。`accuracy` 修正加入攻击结果精度汇总。`powerLimit` 要求正整数 `delta` 和 `duration: {type: "task"}`。其他属性接受有符号 `delta`。轮末效果完成后、计分和换轮前移除本轮生命修正。已有伤害因此达到生命上限时，按正常流程处理负伤、击败及替代待选 |
| `modifyThreatLevel` | 有符号 `delta`、`duration: {type}`（`round` 本轮或 `task` 本任务）。临时修正战役威胁等级，并影响状态阶段的威胁增长和其他威胁等级引用。等级变化时立即刷新关联的生命上限，保留伤害。轮末与本轮生命修正同时到期。若在场棋子因此伤害达到上限，先结算击败替代、击败和剧情，再继续推进 |
| `ignoreMovementCost` | `cost`（`difficultTerrain` 或 `hostileFigure`）、`target`、`duration: {type}`。在有效期内，目标棋子忽略进入困难地形的额外移动点，或忽略进入敌方占格的额外移动点 |
| `grantMobile` | `target`（棋子）或 `groupRef`（部署组实例引用，涵盖增援棋子），以及 `duration: {type}`。有效期支持 `attack`、`activation`、`round`、`task`，附属牌在 `group.attached` 可填 `attachment`。机动忽略困难地形和敌方占格的额外移动点，可穿过阻挡边和不可通行边，也可进入及停在 `#` 和 `x`。墙、关闭的门、地图外和其他棋子的落点限制照常生效。阻挡地形中的机动棋子可作为视线和数格端点 |
| `setActivationLimits`、`incapacitate` | `target`、`actions?`（`setActivationLimits` 可填 1 至 3，`incapacitate` 可填 1）、`allowedKinds?`（行动类型数组）、`limits?`（行动类型到非负次数的对象）、`allowedEffects?`（可花行动的效果定义 ID 数组）、`preventPush?`、`movementPointsOnlyDuringActivation?`、`movementPointsOnlyFromMove?`、`priorityWhileDefeatDeferred?`（布尔值） |
| `limitActivationActions` | `actions`（0 至 3 的整数）。仅在 `activation.start` 将本次激活的基础行动数降到至多该值。额外行动和之后的激活各自照常结算。 |
| `setActivationActionAvailability` | `target`、`actions`（行动类型数组）、`available`（布尔值） |
| `allowRepeatSpecialAction` | 无参数。只用于激活开始时的 `active` 响应，且为唯一操作。本次激活中，当前棋子原本每次激活限用一次的付费特殊行动可用两次。仍须付费，攻击、每轮、整组和任务限制不变。 |
| `allowMultipleAttacks` | `target`（本次激活中的棋子）、`minDamage?`（当前伤害下限，整数 ≥ 1） |
| `replaceDefeat` | 非空 `operations`。取消本次击败，按顺序执行替代操作 |
| `forceAttackMiss` | 无参数。用于 `attack.declare`、`attack.surgeSpend` 或 `attack.surgeResolve`，使本次攻击失手。骰池、掷骰、花电和独立于命中的效果照常结算，主目标攻击伤害为零，伤害附带的状态、爆炸、顺劈均不触发。攻击骰卡的 `tally.hit` 为 `false`，`missReason` 为 `"effect"` |
| `requireAttackAccuracy` | `amount`（正整数或数值引用）。在 `attack.resolve` 提高本次攻击的命中精度门槛。多项取最高值。远程攻击同时满足测得距离，近战攻击可因这项效果检查精度。用最终精度判定，包括骰面、修正和已购买的电。 |
| `replaceDamage` | 只用于 `attack.damage`。填 `resource: "zero"` 把主目标净伤害置零，填 `resource: "strain"` 把棋子主目标的净伤害等量改成疲劳，溢出按疲劳规则转成伤害。替代后主目标没有受伤时，爆炸和顺劈不触发。按时点顺序采用第一笔伤害替代 |
| `chooseTargets` | `target`、`maxCount`（1–256，或仅在 `attack.after` 填 `"printedAttackDice"`，按在场攻击者当前面的基础攻击骰数，选骰池取可选数量，不算临时增减）、`storeAs`、`prompt`。默认所属座位逐个选择。棋子选项的 `cell` 为底座锚点。用 `<storeAs>.count` 读取选择时的数量，后续目标离场不扣减。若目标为棋子（`objectKind: "figure"`），可用 `chooseSeat: "opponent"` 让对手从双方都可见的候选中选择。敌友关系仍按效果所属座位计算。已选项不再出现，可以随时跳过剩余选择。将选中编号存为数组，可用于 `context` 选择器。无选择时存空数组 |
| `forEachTarget` | `target`、`limit`（1–256）、非空 `operations`、`order?`（`selection` 或方向）。默认按实例编号处理。`order` 填 `north`、`south`、`east` 或 `west` 时，从最靠这一边的目标开始，占多格的看最靠边的一格。用 `order: "selection"` 时，`target` 必须是带 `selector` 的 `context`，按引用数组的顺序处理仍符合筛选的目标。 |
| `forEachSeat` | 非空 `operations`、`order?`（`initiative` 默认，先手在前；`reverse` 后手在前）、`limit?`（1 或 2，默认 2）。只用于任务来源。双方依次把 `operations` 完整做一遍，前一方的待选结清后才轮到后一方。其中的 `owner`、`ally`、`enemy`、`controlledBy` 和待选都按轮到的一方算。填 `limit: 1` 时只由排在前面的一方做。遭遇战任务汇总按实际执行席署名，双方共同执行时只写任务名。填 `repeatWhile`（条件）时，双方都做完一遍后条件还成立就再来一遍，例如还有标记没移动过。每一遍都要让条件更接近不成立，否则会报错中止。一方跳过待选时不会沿用另一方的选择。`choose.oncePerOption` 在双方之间共用，可表示同一个对象只能被选一次。 |
| `score` | `points`（非负整数或数值表达式）、`per?`（目标筛选）、`reason?`（写进日志）。只用于任务来源。给当前这一方加胜利分。填 `per` 时得分为 `points` 乘符合筛选的对象数，只数数、不弹待选，因此 `per.kind` 不能填 `playerChoice` 或 `random`。得 0 分时不记日志。非遭遇战房间不加分。 |
| `collectTargets` | `target`（目标筛选，不能用 `playerChoice` 或 `random`）、`storeAs`。把符合筛选的全部对象记进名单，不弹待选。同一效果里多次用同一个 `storeAs` 时合并，重复的只留一个。之后用 `kind: "context"`、`selector: "<storeAs>"` 逐个处理，`<storeAs>.count` 是个数。名单在 `forEachSeat` 换边后保留，适合“双方各自选定后，被选中的棋子各受一次伤害”。 |
| `discardCarried` | `tokenDefIds`、`target?`（一枚棋子）、`count?`（数值或 `"all"`，默认 1）、`storeAs?`。弃掉该棋子携带的标记，不够时有几个弃几个，实际枚数记入 `storeAs`。没带时记 0 并继续 |
| `dropCarried` | 参数同 `discardCarried`。标记放回该棋子所在格，可再次拾取。占多格时由棋子所属方选落点 |
| `pickUpToken` | 只用于任务来源。`token`（标记引用，例如 `iteration.target`）、`target`（一枚棋子）、`optional?`。不花行动，直接让棋子拾取。仍按场景 `carry` 的上限和体型筛选棋子，没有合适的棋子或标记已被携带时跳过 |
| `changeToken` | 只用于任务来源。`target`（一枚标记）、`tokenDefId?`（换成哪种标记）、`owner?`（`owner`、`opponent` 或 `none`），至少填一个。位置和携带关系不变，换种类时按新定义重置生命 |
| `swapTokens` | 只用于任务来源。`target` 和 `with` 各选一枚标记，交换两枚的位置。`optional?` 允许不换。被携带的标记不能选，站在上面的棋子不动。`storeAs?` 记下这两枚，供后面的步骤引用 |
| `placeHiddenTokens` | 只用于任务来源。`tokenDefIds`（1 到 8 个标记定义编号，可重复）、`destination`（格子筛选）、`apart?`（这批标记彼此要超过几格，默认 0）、`storeAs?`。当前座位逐枚选格，全部选完一起暗放上桌，归属当前座位。对手只看得到位置和归属，看不到正面和选择过程，上桌顺序也会打乱 |
| `tokenToUnit` | 只用于任务来源。`target`（一枚标记）、`unitDefId`、`companion?`。拿掉标记，在原处放一枚棋子，归当前座位。原处被占时由当前座位选最近的空位。单位须是单棋子、`hasDeploymentCard: false`、不限于战役。默认是普通部署组，能激活，参与全灭判负。`companion: true` 时不算部署组：不激活，不参与全灭判负，被击败也没有击败分 |
| `removeMissionUnit` | 只用于任务来源。`target` 选一枚以 `companion: true` 加入的棋子，移出地图，不算击败。普通部署组不能移出 |
| `discardFigure` | 只用于战役任务。`target` 选场上指挥官方非唯一部署组的一枚棋子。弃置该棋子，掉落仍携带的标记。无需击败确认，不触发击败效果。空位可按原规则补员，最后一枚离场时收回部署牌。 |
| `flipToken` | `target`（标记筛选）、`side?`（`front` 或 `back`，指翻完朝上的一面，已经是这一面的不列入候选；省略时翻到另一面）、`optional?`。只用于任务来源，有剧本的桌面不执行，剧本用 `token.flip`。翻回背面后没有人单独知道正面，双面标记除外。 |
| `drawPoolToken` | `pool`（随机堆编号）、`previous?`（`keep` 默认，`hide`、`discard`）、`cases?`（`{标记定义编号: 操作[]}`）。只用于任务来源。从堆里面朝下的标记中随机翻开一枚，再按 `previous` 把原来亮着的留下、翻回背面或移出堆，然后执行翻出那种标记对应的 `cases`。刚翻回去的标记这次抽不到。没有面朝下的标记时只记日志。 |
| `hidePoolTokens` | `pool`。只用于任务来源。把堆里亮着的标记全部翻回背面。 |
| `setAsideGroup` | `target`（必须筛选 `objectKind: "deploymentGroup"`）。只用于任务来源的 `skirmish.beforeZones` 和 `skirmish.beforeDeployment`。把所选组放在一旁，规则和升级牌留组一样：`groups[].setAside` 为真，不上场、不激活，不参与全灭判负，仍计入组军费用。 |
| `deployAsideGroup` | `target`（必须筛选 `objectKind: "deploymentGroup"`）、`regionId`（场景 `regions` 里的编号）。只用于任务来源。当前效果结算完后，由组的主人把放在一旁的组逐枚摆进该区域，放不下时取最近的合法格。整组落位后清除 `setAside`，触发部署后效果。不在一旁的组跳过。 |
| `placeSecretMarkers` | `markers: {markerId, label, optional?}[]`（1 到 8 枚）、`target`（必须筛选 `objectKind: "deploymentGroup"`）。只用于任务来源。当前座位按 `markers` 的顺序逐枚选组，每组最多一枚，选过的组不再列出，`optional: true` 的可以跳过。全部选完才一起放下，对手只看到哪些组有标记，看不到放置先后。揭示前只有放置方看得到是哪一种。例如 `{"type":"placeSecretMarkers","markers":[{"markerId":"trap","label":"陷阱"},{"markerId":"cache","label":"储备","optional":true}],"target":{"kind":"playerChoice","objectKind":"deploymentGroup","deploymentState":"army","relation":"ally"}}`。 |
| `revealSecretMarkers` | `target`（必须筛选 `objectKind: "deploymentGroup"`）。只用于任务来源。揭示所选组上暗放的标记，变成普通的部署组标记，之后可用 `markerCount` 判断。没有暗放标记时跳过。 |
| `returnCard` | `card`（牌实例引用）、`position?`（`original`、`top` 或 `bottom`，默认 `original`） |
| `deploy` | `groupRef`（剧本部署组引用）、`regionId?`（本剧本的部署区域） |
| `reserveDeploymentGroup` | `groupRef`（效果窗口或选项提供的指挥官方部署组实例编号）。把当前可从备战区部署的一组保存为任务预留组，后续可由 `deploy` 部署。 |
| `addOpenDeploymentGroup` | `unitDefIds`、`prompt`，可选 `optional`、`maxCopies`、`firstDeployDiscount`。在 `mission.start`、`round.start`、`round.end` 或 `activation.end` 由指挥官方从内容包单位定义中选一项，创建该组并秘密加入开放部署组。首次落位时公开。`firstDeployDiscount` 为可选非负整数，记录在所选组上，只对该组首次成功整组部署的威胁费用生效，之后失效。填 `shareFirstDeployDiscount: true` 时要求减费大于零。此时 `unitDefIds` 中的所有指挥官方组共享一次减费，含任务开场时已在手上的组。首个符合的整组落位即用掉优惠。费用待选和摆放失败不会消耗，撤销整组落位会恢复。候选排除任务阵容限制、模式不符和已在场的同名唯一单位。默认允许每个非唯一单位定义重复选取，按任务可用模型数量设置 `maxCopies`。 |
| `deployTemporaryUnit` | 公开持续议程在 `round.start` 以此为首步时，可仅填 `cost: {"optional":true}`，有可部署单位和落点时才询问。跳过会保留议程，并跳过后续操作。在 `round.start` 或 `round.end` 按 `unitDefId` 免费部署一个新的指挥方单棋子组。初始、预备或开放组已含该单位，或没有合法落点时跳过。可填 `linkTo`（棋子或英雄 TargetSpec）和 `prompt`，部署方选格后选定一个关联棋子。没有可选棋子时跳过。用作首步时在打出秘密议程前检查这些条件。关联棋子被击败时，临时部署的棋子离场，不计击败。同一张来源牌可在后续效果中用 `source.deploymentLink` 读取最近一次关联的棋子编号。可选 `attackRestriction` 为 `noneAllowed`（本任务禁止宣告攻击）或 `linkedFigureOnly`（须填 `linkTo`，攻击棋子时只能选择关联对象，不限制合法物件）。 |
| `deployOpenGroupFree` | `unitDefIds`、`prompt`。用于 `round.status`、`round.end`、`activation.beforeStart` 或 `activation.end`。指挥官方从手牌里能部署的指定组中选一组，按可用部署点和最近合法格完成落位。剧本允许任意空格时直接选格。整组落位后触发 `deploy.after`。花费为 0。作为效果首步时，若无组能完成部署，跳过费用确认和秘密议程的打出提示。 |
| `reinforceAdjacent` | 遭遇战指令牌的 `card.commandPlay` 首步。按单位特性 `tag` 选择一枚已击败的本方棋子，放回同组在场成员的合法相邻格。无在场组员或无落点时不列为候选。只有一个候选时自动选定。轮初用法须启用 `commandRequiresMatch` 并指定增援费用上限 `maxReinforceCost`（非负整数，含上限），排除未登记费用的单位。激活中用法须指定 `commandUser.duringActivation: true`、一次行动费用和 `shuffleSource: true`，只能有这一项操作，不填费用上限。公开前检查候选和可用牌堆，放置成功后把打出的牌实例洗回本方指令牌堆。取消时不扣行动、不洗回。 |
| `redeployDefeatedFigure` | 只用于 `figure.defeated`。从效果座位的启用部署点中选择一个，再按完整底座选择最近的合法格。只有一个候选时自动选定。让被击败的同一枚本方棋子恢复并落位，保留原部署组。清除伤害、疲劳和状态。离场前正在进行的这枚棋子的激活结束。此次落位免付威胁。整组已离场时，先退回全灭组的旧附属，落位后部署组就绪并触发 `deploy.after`，可重新选附属。尚有组员在场时按补员处理，不重置激活次数和附属。操作作为效果首步且无合法落点时，跳过费用和秘密议程待选。 |
| `addEarnedVillainOpenGroup` | `prompt`、`factions?`。在 `mission.openDeployment` 从已取得且符合本关开放组资格的单位中为指挥官方秘密补一组。填 `factions` 时只列指定阵营。已有同定义组、同名唯一单位和无资格的候选会被排除。单一候选自动加入，无候选时跳过。首次落位才公开。 |
| `selectOpenDeploymentGroups` | `unitDefIds`、`count`、`prompt`，可选 `sharedSlotUnitDefIds`、`maxCopies`、`maxCopiesByUnitDefId`。在 `mission.start` 由 p1 私下选自选部署组。名单内的非唯一单位共占一个名额。 |
| `reserveDeploymentGroups` | `reservationId`、`unitDefIds`、`maxTotalCost`、`prompt`，可选 `noReinforce`、`noRedeploy`、`maxCopiesByUnitDefId`。在 `mission.start` 给 p1 私下选择部署组，总费用不能超过上限。 |
| `reserveDeploymentBatches` | `reservationIds`（至少两项且互不重复）、`unitDefIds`、`minBatchCost`、`maxBatchCost`、`maxTotalCost`、`prompt`，可选 `noReinforce`、`noRedeploy`、`maxCopiesByUnitDefId`。在 `mission.start` 给 p1 分批秘密预留部署组。 |
| `openDeploymentWindow` | `regionId?`、`allowInactiveRegion?`、`unitDefIds?`、`excludeUnitDefIds?`、`maxGroups?`、`allowReinforcement?`、`exhaustGroups?`、`strictRegion?`、`maxTotalCost?`、`optionalDeployment?`、`deploymentDiscount?`。从效果时点打开 p1 的剧本部署窗口。原有字段沿用 `deploy.openWindow`。开窗时将 `maxTotalCost` 数值表达式求值为非负整数，例如指挥官方效果可读 `{"sum":[{"ref":"threat-level"},2]}`。候选按费用响应后的可支付结果筛选。每次完整落位累计实际扣除的威胁。花费上限适用于窗口内的部署及允许的增援，随窗口保存和撤销。`optionalDeployment: true` 将本窗口的整组部署标为可选部署，默认 false。`deploymentDiscount` 填 `{"amount":1,"tagsAny":["侦察","守卫"]}` 这样的对象。减费点数为正整数，标签数组至少一项。每个符合任一标签的整组部署在本窗口内减费一次。与其他费用修正合计后最低为 0。增援和电支付沿用各自费用。 |
| `setDeploymentGroupRestrictions` | `groupRef` 或 `target`、`noReinforce?`、`noRedeploy?`、`duration`（`round` 或 `task`）。按部署组实例临时禁止增援或全灭后重新部署，周期结束自动清除。可在任务事件（`mission.event`）发生后为已有组设置限制。附属牌在 `group.attached` 时只填 `groupRef: "source.attachedGroup"` 和 `duration: {"type":"attachment"}` 指定对象和周期，离开该组后失效。 |
| `showDeploymentRoster` | 无参数。战役中在 `interact.supplyDraw` 或 `card.draw` 通过公开日志一次性展示指挥方部署手牌及预备组的单位名，保留同名副本。已上场组不展示，牌位、部署资格和可见范围不变。 |
| `revealOpenDeploymentGroups` | 无参数。仅用于 `mission.start`。公开指挥方本任务已选定及后续新增的开放部署组，包括额外开放组。各席可见组、棋子及组上标记。选择过程、剧本预备组和另行预留的组仍保密。不会改变费用和部署资格。 |
| `setOpenDeploymentEligibility` | 仅任务开始时点使用。`ignoreRosterExclusions?` 临时忽略本任务的阵容限制，`ignoreTags?` 忽略场景配置的开放部署组标签限制。 |
| `createDeploymentGroup` | `unitDefId`、`owner`（`p1` 或 `p2`）、`label?`。按单位定义创建备战区部署组，沿用模式和任务阵容限制。 |
| `deployWithSurge` | `groupRef`（部署组或 `choose` 选项引用）、`costKind`（`deploy` 或 `reinforce`）、`chooseDeploymentPoint?`（布尔值）。只能用于攻击中花电的时点，按单位部署或增援费用从本次攻击剩余电中支付，不扣威胁。 |
| `deployCompanion` | `unitDefId`（单棋子单位定义）、`owner`（主人棋子目标）、`placement?`（`adjacent` 或 `heroSpace`）、`sharedActivationWith?`（共享激活的单位定义编号，非空数组）。部署组记录主人棋子编号 |
| `placeSharedCompanion` | 战役 `mission.event` 专用。`unitDefId` 指定单枚单格同伴，`sharedActivationWith` 列出与之共享激活的单位定义编号，至少一个。所属座位在已启用且公开的部署区首格或有效标记部署点中选格，允许与棋子同格。没有合法点或同定义同伴在场时略过。 |
| `deploySeatCompanion` | `unitDefId`（单棋子单位定义）。在战役开场部署一枚所属座位的同伴。也可作为公开场上牌的 `effect.activate` 首步，在指挥官方的可选部署期间重新部署。 |
| `returnGroup` | `groupRef`（剧本部署组引用或战役英雄 ID）。收起该组棋子，保留棋子实例与状态。 |
| `exchangeGroupReadiness` | `sharedTags`（允许配对的单位特性，非空字符串数组）。仅用于遭遇战指令牌的整组激活结束响应。 |
| `exhaustGroup` | `groupRef`（公开部署组的实例编号或待选引用） |
| `insertGroupActivation` | `target`（`deploymentGroup` 的 `ready` 候选）、`maxCost?`（部署费上限，数字或数值引用）、`maxCombinedCost?`（两组部署费上限）、`samePrintedName?`、`unitIds?`（单位定义编号数组）、`tagsAny?`（单位特性数组）、`optional?`、`oncePerRoundKey?`、`suppressGroupKey?`、`storeAs?`（仅 `round.start`） |
| `insertCompanionActivation` | `hostScope?`（`owner`、`otherFriendly`、`friendly`）、`unitDefId?`（单棋子同伴定义编号）、`oncePerHostActivation?: boolean`、`optional?: boolean`。在 `activation.start`、`activation.end` 或 `activation.groupEnd` 插入同伴独立激活。 |
| `extraActivation` | `action`（`grant` 或 `transfer`）、`target`。转交还需 `from`（`TargetSpec`） |
| `claimInitiative` | 遭遇战中由效果所属方取得先手。可选 `first: "user"` 要求该方本轮第一次激活使用者所在组。组已不可激活时不限制其他组。轮末从实际持有方交给对方。 |
| `waitForReadyLead` | 遭遇战中本方暂缓激活。以双方可用且未横置的部署牌计数，不计同伴，也不因指定下一组而少计。己方数量首次超过对方时解除，本轮内不再自动恢复。换轮清除。 |
| `setRoundInitiative` | `seat`（`p1` 或 `p2`） |
| `prioritizeNextActivation` | `groupRef`（剧本部署组引用，也可用效果窗口或选项提供的部署组引用） |
| `chooseNextActivationGroup` | `prompt`、`chooseSeat?`（`p1`、`p2` 或 `opponent`，默认效果所属座位）。用于 `activation.start` 或 `activation.groupEnd` |
| `passActivationTurn` | 仅在 `activation.turn` 使用。本方让过，交给对方，不消耗激活标记，不触发所选组的激活前或开始效果。 |
| `setNextActivationGroup` | `target`（棋子或部署组）。指定目标所属方下次常规激活的组，复用下一激活组优先权。 |
| `setRegularActivation` | `groupRef`（同上）、`enabled`（布尔值） |
| `setGroupController` | `groupRef`（剧本组引用）、`seat`（`p1` 或 `p2`）。改变公开非英雄组及其棋子的控制方 |
| `replaceActivation` | `from`（原组的剧本引用或英雄编号）、`groupRef?`（同方公开非英雄组的剧本引用）。省略 `groupRef` 时解除替换 |
| `missionRoute` | `storybookId`（包内故事书）、`next?`（该书流程节点）、`forced?`（该书不重复的强制任务编号数组）。至少填一项路由 |

- 附带时长的状态在对应周期结束时移除。已有同一状态时沿用现有状态实例。
- 属性修正针对属性上限或基础值，叠加后按具体属性规则计算。 `duration.type` 只能是 `attack`、`activation`、`round` 或 `task`。在本次攻击、本次激活、本轮或本任务结束时移除修正。适用的周期须在执行时存在。
- 替代击败只用于时点为 `figure.beforeDefeat`、`figure.beforeWound` 或两者并列的 `replacement` 效果。牌面写“被击败时改为……”并且能救健康英雄的，两个都要填。只处理退场的只填前者。子操作默认指向待击败棋子，同一次替代的子操作不能再使用 `replaceDefeat`。子操作成功后跳过原击败流程及其后续事件。如果替代条件不满足或未支付费用，继续原击败流程。
- 防守单位可在 `attack.declare` 配置带计数器费用的 `replacement` 效果，用 `modifyRoll` 的 `roll: "current"` 和 `field: "block"` 增加本次格挡。指定单位成为防守方且余额足够时，服务器在掷骰前向防守方发出 `effect` 待选。选 `pay` 才扣费并加格挡，选 `@skip` 或余额不足时直接继续攻击。扣费与本次攻击一起撤销。
- `priorityWhileDefeatDeferred: true` 让处于暂缓击败状态的棋子所在组优先进行本方的常规激活。只在原本可用的组中筛选，不改变双方交替顺序，也不增加激活次数。候选有多组时先保留全部优先组，再按下一组指定效果筛选。解除暂缓或组不再可用时不再限制其他组。默认关闭。
- `setActivationLimits` 按棋子实例保存整套限制，持续到本场任务结束。基础行动数在开始激活时读取，默认为 2。行动类型和次数限制立即生效。行动类型可用 `move`、`attack`、`interact`、`rest` 或 `special`。移动行动和花费已有移动点分别处理，次数按实际花费的行动计算。
- `preventPush: true` 时，目标不能被推动。推动及推离区域的效果跳过该目标，后续操作继续。巨型棋子不能停入其占格。目标底座跨门时，该门不能作为关门推离效果的目标。
- `movementPointsOnlyDuringActivation: true` 时，目标只能在自身激活期间获得移动点。激活外不给它预存或即时发点，也不提供按移动点执行的效果移动和插入移动。插入普通行动不算开始激活。按格数移动和推动不受此字段影响。
- `movementPointsOnlyFromMove: true` 时，只有在自身激活中执行移动行动才可获得移动点，包括该期间插入的移动行动。额外发点、疲劳换点、按点数直接移动均不可用。已获得的点仍可花，按格数移动和推动另按原规则处理。该字段已包含自身激活要求。三个开关默认关闭，可与 `limits: {"move":1}` 合用。
- `setActivationActionAvailability` 只影响当前激活。`available: false` 会禁止指定行动，`true` 会解除限制。限制移动时也会阻止本次激活中的主动移动；击退等强制移动不受影响。新棋子或下一次激活不会继承限制。
- `allowedKinds: []` 禁止花行动做常规操作。`allowedEffects` 限制该棋子激活时能用哪些效果支付行动。填内容包里的效果定义 ID。空数组禁止所有效果支付行动，省略字段沿用普通费用规则。带棋子来源的效果由当前激活的棋子自己发动。主动效果的候选和提交共用费用判定。
- `allowMultipleAttacks` 只对目标棋子当前激活生效，允许非英雄在花费一个攻击行动后继续攻击。仍受剩余行动数及其他行动限制约束。填 `minDamage` 时，每次列出或宣告攻击都读取棋子的当前伤害。受伤达到下限即开放再次攻击，恢复至下限以下即收回。多条门槛取最低值，省略下限的授权始终有效。
- `incapacitate` 同时写入 `flags.incapacitated`，清除已有状态，默认给下一次激活 1 个基础行动。用在 `replaceDefeat` 内可让棋子保留位置和控制方。失去行动能力的棋子不挡视线，其他棋子可按普通费用穿过其占格，落点仍受占用限制。它不能成为攻击目标，规则伤害、疲劳和新状态对其跳过。普通效果目标默认跳过该棋子，剧本可用 `includeIncapacitated: true` 把它纳入效果候选。
- 遍历在子操作执行前取得符合条件的目标快照，默认按稳定对象编号顺序逐个执行。子操作默认指向当前对象，可显式覆盖。没有目标时结束该操作。候选数超过 `limit` 时整个遍历报错，任何子操作都还未执行。目标自身的 `limit` 仍按目标筛选规则生效。
- 遍历中的 `choose` 遇到当前待选座位可见且在地图上的棋子，会在提示开头加棋子名称和起始格。
- `iteration.target.endurance` 读取当前遍历英雄当前牌面的耐力。遍历目标须为有耐力的战役英雄。
- `iteration.target.remainingHealth` 读取当前遍历棋子的剩余生命。按读取时的牌面和生命修正算出生命上限，再减去已承受的伤害，最低为 0。可填入恢复量等数值参数的 `{"ref":"iteration.target.remainingHealth"}`。
- 范围检定用 `forEachTarget` 包住 `test`。服务器按实例编号顺序保存目标，每枚棋子单独掷自己的骰池。检定分支里的待选结束后继续处理下一枚。范围效果共用骰伤时，先在遍历外用 `roll` 保存结果，再让每个目标的 `damage.amount` 引用同一个 `{"ref":"<storeAs>.damage"}`。
- 回牌使用该牌记录的原区。 `original` 恢复原位置，`top` 或 `bottom` 只对有顺序的原牌堆有效。部署使用剧本部署组，缺省区域沿用该组的剧本配置。返回组将该组在场棋子移回预备部署池并保留组引用。引用和区域可用性由任务上下文检查。
- 增加额外激活标记时给目标放一个可消耗标记。转交从 `from` 移一个额外标记给 `target`。目标及转出方须是可激活对象，转出方必须持有额外标记，转交本身不刷新标记。轮转标记随最后一枚额外标记一起转交，轮末由实际持有人交出。放置标记时只记账。
- `extraAction` 增加当前激活的剩余行动数。带 `actionKind` 时只能用于对应的行动类型（如 `move`、`attack`、`interact` 或 `rest`），同类操作会优先花掉限类行动。行动费用从通用行动中扣除。
- 遭遇战指令牌的 `extraAction` 可设 `perHostileDefeat: true`。要求 `commandUser.duringActivation: true`，在 `card.commandPlay` 只执行这一步，目标为 `self`，不填 `actionKind`。按当前激活内实际被击败的敌方棋子数增加通用行动。打出前的击败一并补计，后续只加新增的次数。插入行动期间的击败归外层激活。替代击败和手动确认不计。
- `mission.event` 在剧情事件执行动作后入队，自动触发、手动触发和剧情选项均适用。用 `mission.id` 和 `mission.eventId` 匹配任务及事件。`mission.id` 在剧本房的所有时点都能读，激活、攻击、击败等窗口也按当前任务取值。`mission.eventId` 只在 `mission.event` 有值。由互动引发的事件可用 `context` 的 `selector: "mission.interactingFigure"` 选中当次互动的棋子。经过剧情待选仍指向原互动者。事件直接结束任务时进入任务结算时点。
- 规则时点触发的剧情事件，其任务作用域效果按入队顺序运行，排在同一时点尚未执行的钩子前。剧情或效果待选恢复后沿用该顺序。
- `extraMovement` 给正在激活的棋子增加移动点。给其他棋子时，默认存到该棋子的下次激活。填写 `immediateOutsideActivation: true` 时，激活外由控制方在当前批次选择合法终点或跳过。按地形、占格和状态计算合法路线，沿途触发移动及区域钩子，落点要能容纳完整底座。巨型棋子沿用插入移动的推离流程，推离结算完才继续原效果。花费这些点数不触发行动结束。未用完的点数立即丢弃。棋子无法移动或没有合法终点时，效果直接继续。
- `move.mobileTransit: true` 仅用于 `mode: "voluntarySpaces"`、`destination.kind: "playerChoice"` 的选格移动。只在本条路线内按机动计算通行，墙、关闭的门及地图边界仍阻挡。终点底座的每一格都不能是阻挡或不可通行地形，即使棋子原有机动也一样。离格响应后继续校验剩余路线，移动结束后恢复原通行规则。
- `move` 用 `TargetSpec` 选格时，先按规则筛选，再列出能沿合法路线抵达且能容纳完整底座的终点。没有候选时跳过操作。坐标数组从起点后的第一步开始。省略 `mode` 时按自愿移动处理，`points` 是可花的移动点。`voluntarySpaces` 按经过的格数计算上限，忽略困难地形和敌方占格的额外移动点费用，`destination` 为玩家待选时可用 `@skip` 走零格。它仍受通行边、地形和占格限制，眩晕或本次激活已被推离时继续后续效果而不移动。`push` 按走过的格数计算上限，困难地形和敌方占格均按一步计。推动仍受通行边、地形和占格限制，大底座只可正交平移。两种方式均逐步触发离格和进格，不扣激活的行动数和移动点。省略 `points` 时使用棋子的当前速度。
- `move.mode: "exactSpaces"` 要求 `points` 为 1 到 256 的整数，`destination` 为 `{kind: "playerChoice", objectKind: "space"}`，可用目标条件筛最终落点。服务器逐步列出能走满且合法结束的路线，允许经过占格。选齐后一次移动，逐格登记触发，不扣行动和移动点。受移动限制或无完整路线时跳过。只有显式配置 `optional: true` 才在第一步提供跳过。此模式不接受 `allowStay`。
- `move.choosePath: true` 让玩家逐格选路线，配 `mode: "voluntarySpaces"` 和 `destination.kind: "playerChoice"`。不填时玩家只选终点，服务器走最短路线，遇到棋子会绕开。经过格子才触发的能力（推开、伤到途中的棋子）要填它。每步只列剩余步数内还能合法停下的格，允许经过占格。当前格能停时多一项 `finish`“停在这里”，第一步可以跳过。选完后一次移动，逐格登记触发。此选项不接受 `allowStay`。例：`{"type": "move", "target": {"kind": "self"}, "mode": "voluntarySpaces", "points": 3, "choosePath": true, "destination": {"kind": "playerChoice", "objectKind": "space"}}`。
- `insertAction` 在本批次后续规则和正在进行的攻击结算完毕后，按入队顺序给棋子控制方发 `action.inserted` 待选。无合法选项时自动略过。省略 `actionKind` 时可在移动和攻击之间选一次。移动使用指定点数，省略时用棋子的当前速度。攻击沿用当前单位面及普通攻防待选，可指定一个合法的棋子或可攻击物件（标记物和门）。提供 `attack` 时，本次插入攻击临时使用该定义；`weapon` 可筛选携带武器的近战或远程类型、定义编号、桌面实例、当前攻击的 `attack.weapon` 或效果来源武器的 `source.card`，且只能用于没有临时攻击定义的 `attack`。`surges` 可覆盖单位当前面的电能力。只有存在合法攻击目标时才提供攻击选项，候选检查会应用本次攻击的 `attackModifiers.suppressAbilities`。
- `insertAction` 填 `actionKind: "additional"` 时，只给当前正常激活的棋子追加一次通用行动。沿用本次激活的攻击和能力限次，不扣原有行动余额。后续操作用 `waitForInsertedActions` 等待选择、跳过及整项结算结束。
- `insertAction` 填 `actionKind: "general"` 时，棋子控制方可以选择一次合法的移动、攻击、互动、休息或特殊行动，也可以跳过。`moveAttackSpecial` 沿用此流程，只允许移动、攻击、特殊行动或跳过，不能互动或休息。`attackSpecial` 只允许攻击、特殊行动或跳过。特殊行动使用由该棋子支付一个行动的 `effect.activate`，沿用效果的条件、费用和限次。行动、后续待选和追加攻击结算完毕后，恢复原轮次流程。组激活次数不受影响。
- `insertAction` 和 `extraAttack` 可带 `attackModifiers`。其中 `accuracy`、`pierce`、`surge` 是可选的非负整数，`damage` 是可选整数。`attackDice` 和 `defenseDice` 分别把非空列表中的骰加到本次攻击的骰池。`surges` 将非空列表中的电能力附加到本次攻击，保留武器或单位面的能力。精度和伤害修正参与本次攻击结果，`surge` 计入本次可用的电，穿透修正参与伤害结算。`blast` 是可选的非负整数，直接给本次攻击附加爆炸，与电购买的爆炸值相加，沿用攻击伤害门槛和关键词取消规则。这些修正只作用于该次攻击，纯移动的 `insertAction` 不可带此字段。两种操作沿用现有攻击待选。
- `attackModifiers.removeAttackDie` 是可选布尔值，默认 `false`。设为 `true` 时，先处理本次攻击的骰池效果，再由攻击者用现有 `effect` 待选选一颗攻击骰移除。攻击骰池已空时直接继续。移除后即使没有任何骰，也按剩余修正结算。
- `attackModifiers.clearDefenseDice` 是可选布尔值，默认 `false`。设为 `true` 时，本次插入攻击的防御骰池为空。单位和物件的防御骰、`attackModifiers.defenseDice` 及响应增加的防御骰均不入池。掷骰前查询防御骰数返回 0。固定格挡和其他攻防响应继续结算。两侧骰池都为空时，按剩余修正结算。
- `extraAttack` 和 `insertAction` 的 `attackModifiers` 可指定 `fixedAccuracy`（正整数），本次远程攻击以该值代替距离作为精度要求，其他精度下限仍生效。`figureSightRegionId` 可填当前剧本区域编号，远程攻击对该区域内的棋子占格视为有视线。区域不存在或占格在区域外时照常检查视线。友敌、隐藏和目标限制不变，门和标记物不享受该视线例外。
- `attackModifiers.ignoreFigureBlockers` 是可选布尔值，默认 `false`。`extraAttack` 和 `insertAction` 设为 `true` 时，本次攻击的候选预检、选目标和确认视线均忽略棋子遮挡。墙、关门和地形照常遮挡，后续攻击重新判断视线。
- 指定使用者、无固定阶段的指令牌在 `card.commandPlay` 可配置正数行动费用和 `cost.countsAsAttack: true`。公开前检查使用者本次激活的攻击额度和首步追加攻击的合法目标。成功支付后只占一次攻击额度，取消不占用。
- `attackModifiers.suppressAttackerAbilities` 为可选布尔值，默认关闭。打开时，该次攻击的目标预检和攻防响应跳过攻击棋子自身的单位和卡牌能力，且不再提供自身的电能力。此时仅可购买本次攻击由 `attackModifiers.surges` 明确授予的电，禁止使用电的状态仍生效。防守方能力、其他棋子的支援和状态仍可结算。
- `attackModifiers.suppressAbilities` 是可选布尔值，默认 `false`。设为 `true` 时，本次 `extraAttack` 或插入攻击不发现攻击和防御窗口的内容效果响应。候选预查同样忽略这些响应提供的射程和视线扩展；没有合法目标时跳过该攻击。它只作用于这次攻击，攻击目标和攻击骰仍按普通流程校验和结算。
- `insertAction` 和 `extraAttack` 可同时填 `weapon` 与 `attackType`，不可同时提供临时 `attack` 或 `attackFrom`。服务器按 `weapon` 选取原武器实例，再将本次攻击类型改为 `attackType`。攻击骰、重掷次数、电能力及改装归属均沿用该实例。
- `attackFrom: "defeat.figure"` 用于 `figure.defeated` 的插入攻击，`actionKind` 填 `attack` 或 `moveThenAttack`，省略 `attack`。攻击借用事件棋子击败前单位面的攻击类型和骰池，包含该面声明的选骰规则。电能力由 `surges` 或行动棋子的当前单位面决定。攻击按借用类型的默认距离规则结算。没有单位面骰池时跳过整个插入行动，可先用 `compare` 检查 `defeat.hasAttack` 为 `true`，再提供可选付费。
- `actionKind: "moveThenAttack"` 可先移动再攻击。`cell:x:y` 先结算移动及行动后效果，再按新位置和当时状态开始攻击。有合法目标时可选 `attack` 原地攻击，`pass` 跳过整段。移动后无合法目标时结束插入行动。
- 已支付行动的特殊效果可用 `insertAction` 配置 `actionKind: "attack"`、`countsAsAttack: true`。棋子须正在激活，且符合当前的攻击额度、行动限制与目标规则。确认合法目标格时占用攻击额度，剩余行动数沿用效果扣费后的值。跳过或攻击目标未确认时保留额度。`countsAsAttack` 和 `countsAsAction` 二选一。可先使用 `move.mode: "voluntarySpaces"` 按格数移动，再给出这个攻击待选。 `countsAsAction` 在开始攻击时才扣行动，同样看剩余行动、攻击额度和合法目标。首步是这种计费攻击的主动能力，打不了时不列出。
- 耗行动且首步必选自己或友方的能力，普通按钮和插入行动中的能力选项用 `targetIds` 列出可选棋子实例。仅恢复伤害时只列能实际恢复的目标。没有目标时普通按钮给 `enabled: false` 和 `reason`，插入行动不列该项。取消选人只关闭本地选择，不发操作、不生成日志、步号或撤销点。插入行动退回原菜单，只有明确选 `pass` 才跳过。目标过期或不合法时拒绝整次提交，不扣费。旧页面未带 `targetId` 时付费后按原待选继续。
- `action.inserted` 的 `attackAfterMove` 只给选择方。为 true 时选移动格后还会尝试攻击，落位后仍须有合法目标。同源、同棋子、同席紧随移动排队的公开攻击也算，两次独立待选仍能分别跳过。为 false 时移动不接攻击。旧回包缺省时沿用原交互。
- `action.inserted` 待选可提供 `cell:x:y`（合法终点）、`attack`（进入普通攻击流水线）或 `pass`（跳过）。只有选择方能看到选项，使用 `choice.resolve` 提交。完成后执行行动后钩子，再处理下一项插入行动或恢复原流程。插入行动不占用行动数、已有移动点或激活标记。`countsAsAction: true` 只适用于攻击，选择攻击时按普通攻击行动校验并消耗当前激活的一个攻击行动。待选和结果随触发批次一并保存和撤销。
- `claimInitiative` 和 `waitForReadyLead` 用于 `round.start` 或 `card.commandPlay`。轮初指令牌用 `commandWindow: "round.start"`。牌被取消时不改变先手和激活资格。暂缓期间不能插入整组激活，另一方也不能向暂缓方让过。
- 任务用 `setRoundInitiative` 指定每轮先手。开局在 `mission.start` 设置即可。双方仍按常规规则交棒。有进行中的激活时，按原顺序把该轮打完。
- `prioritizeNextActivation` 把指定组排到下一轮的第一次激活。该组可激活时，投影和提交只接受该组。该组无法激活时沿用常规候选。下一轮开始第一次激活时消耗这次优先权。需要可选先手时，用内容待选决定是否登记优先权。
- `chooseNextActivationGroup` 让指定座位从该方公开、在场且还有常规激活标记的组中选一组。正在激活的组不列入候选。只有一项时直接选定，零项时跳过。该座位下次开始常规激活时，所选组可激活就只能选择该组，否则沿用常规候选。剧本指定的轮首激活优先。每座位保存最近一次的有效选择，随该座位下次成功开始常规激活消耗，待选和结果随批次保存及撤销。
- `setNextActivationGroup` 可在攻击后用 `target: {kind: "target"}` 指定实际防守棋子所属组。登记时只接受公开、在场、有常规激活标记且当前未激活的组。零项时跳过。生效、失效和消耗规则沿用 `chooseNextActivationGroup`，命中等前提由效果条件声明。
- `exchangeGroupReadiness` 在公开指令牌前检查本方是否有可交换的两组。先选就绪组，再选部署费用不高于它的已用组。两组都须公开、有棋子在场且不是同伴。两组单位的 `tags` 必须有至少一项相同且列入 `sharedTags` 的特性，不读取备注。每步只列能完成配对的组。选完后同时横置第一组、重置第二组，不插入激活。
- `exhaustGroup` 用完所选部署组的激活标记。该组本轮用自己的标记发起激活时会被拦截。任务指定的替代激活仍使用原组的标记。随轮次复位，和触发效果一起撤销。候选失效时跳过横置。
- `chooseMoveCard` 由效果所属座位选择本方牌区内可见且可移动的一张牌实例。候选排除停用牌、补给牌及小组附属牌。无候选时跳过。设 `optional: true` 时可跳过。按目的牌区调整正反面和可见性，进入弃牌堆触发 `card.discard`。移入牌库默认放在堆底。设 `shuffle: true` 时，目的地须为牌库，移入后洗整副牌。选择、移牌和后续操作随同一批次保存及撤销。
- `readyCard` 用 `zone` 时只列出该区内可见、横置、未停用且未标记为本任务耗用的卡牌。`source.cardZone` 指来源牌当前所在区。用 `card` 时直接重置该卡牌引用。两种方式都可按牌种及精确费用筛选，补给牌不可重置。
- `exhaust` 用 `zone` 时按相同筛选规则选择并横置一张可用牌。`weaponOf` 只列出指定英雄实际带入任务、可见且当前可横置的武器。可用 `weaponType` 筛选近战或远程。`forTask` 只用于直接牌引用。
- `exhaust` 和 `readyCard` 待选可用 `storeAs` 保存实际横置或重置的卡牌实例编号，可交给 `completion.targetRef`。跳过待选时不写入，也不执行 `onSuccess`。
- 两种牌区待选的 `deckKind` 按当前战役的整备牌堆分类筛选，支持 `commanderClass`、`heroClass`、`agenda` 和 `shop`。可与 `deck`、`cost` 一起使用。没有对应整备分类时，候选为空。`optional: true` 增加跳过选项。只有选中且改变牌状态后才执行 `onSuccess`，跳过或候选为空时直接继续下一操作。控制方排序时，首步即使必选且没有候选，也要保留有独立后续操作的效果。由另一席选牌时，不按该席的候选过滤排序，也不能由来源席代为跳过选牌。
- `deploymentState: "spent"` 在 `used` 候选中加入至少用过一枚激活标记的公开在场英雄组。正在激活的组不进入候选。选中英雄时，`readyGroup` 只恢复一枚已用标记，组的标记总数不变。选中非英雄部署组时，重置整组。
- 部署组目标的 `deploymentState: "readyForExchange"` 从 `ready` 候选中，只保留同一控制方有另一组满足 `used` 且部署费用不超过本组的组。可先选该组，再用 `used` 和 `maxDeploymentCostOf` 选择要重置的组，两次选择后再横置第一组。
- `readyGroup` 使用 `used` 或 `groupRef` 时只处理场上已用完激活标记的公开非英雄部署组，重置后本轮激活标记恢复为未使用状态。可用组标签筛选，`maxDeploymentCostOf` 可引用先前选择的可见组以限制部署费用。直接组引用仍须满足相同的公开、在场及已用完激活标记条件。
- `setRegularActivation` 可从常规候选中排除一个组，之后可恢复。排除期间，用 `insertAction` 给组里的棋子安排独立行动。切换配置随任务存档和撤销。旧存档沿用常规候选与先手。
- 移动时，同伴可以停在其他棋子所在格，其他棋子也能停在同伴所在格。同伴不产生敌方占格的额外移动费用。同格的普通棋子照常影响落点和费用。可达格预览与实际移动使用相同判定。指定空格的放置仍检查全部棋子。
- `deployCompanion` 省略 `placement` 时部署在主人所在格。`placement: "adjacent"` 由主人所属座位选合法相邻格。`placement: "heroSpace"` 由主人所属座位选一个可见在场英雄的占格，允许与英雄同格，选项带 `cell`。没有合法格时略过。同一主人可绑定不同单位定义的同伴。战役每个同伴定义全场最多一枚，遭遇战每方每个定义最多一枚。同伴定义的 `side` 只在战役里要与主人座位一致。已有同一主人绑定的在场独立同伴时沿用原棋子。重新部署时，选定合法落点后移除本方该定义的原实例，按新实例放入地图。同一格可重新选作落点。
- 单位效果的 `source.companion` 引用首个在场的绑定同伴，或来源方允许与该单位定义共享激活的同伴。用 `source.companion.<unitDefId>` 按同伴定义定位。在场没有匹配同伴时引用为空。设置 `sharedActivationWith` 的同伴无独立激活标记。
- 战役 `mission.event` 可用 `source.companion.<unitDefId>` 引用效果座位在场的共享同伴，包括由棋子部署的同伴。`placeSharedCompanion` 放出的组带 `seatCompanion: true` 和 `sharedActivationWith`，没有独立激活标记。之后可用带共享激活的 `deployCompanion` 重新部署。选点沿用 `effect` 待选和选项的 `cell`。
- `deploySeatCompanion` 由效果所属座位选择启用的部署点和最近的合法格。可选部署指允许部署的状态阶段，或标有 `optionalDeployment: true` 的剧本窗口。剧本窗口指定部署区时沿用该区和 `allowInactiveRegion`，`strictRegion` 要求整个底座都在区内。没有候选时略过效果并保留费用。重新部署在确认落点后用同定义的新棋子替换原棋子。该组在 `View.groups` 中带 `seatCompanion: true`。
- 公开牌和附属牌可用 `source.companion.<unitDefId>` 引用本方在场的同定义座位同伴。用 `source.companionGroup.<unitDefId>` 引用其组，可交给 `readyGroup.groupRef`。使用 `insertCompanionActivation`，用 `hostScope: "friendly"` 和 `unitDefId` 调度。座位同伴有一枚独立激活标记，结束激活时用掉，重置后可再次插入。常规激活和威胁部署候选排除该组。
- 共享同伴可随本方匹配的任意组激活。常规和插入的小组激活均在组开始时登记在场同伴。后来入场的同伴从下一次匹配的组激活起才登记。每个登记的同伴可在本次组激活中选一次，行动顺序由所属座位决定。共享同伴在匹配的组激活中攻击时可借该组单位面的基础电和该单位定义的结构化电。效果以实际攻击的同伴为来源。
- `insertGroupActivation` 可在 `round.start` 或 `activation.groupEnd` 运行。`round.start` 从本方公开、在场且可用的部署组中选择一组，所有轮初钩子跑完后立即开始其完整激活。`activation.groupEnd` 的棋子来源只在本组结束时执行。填写 `unitIds` 或 `tagsAny` 时，满足任一编号或标签即可，且仍须满足 `target` 和费用筛选。`optional: true` 提供跳过。选中的组只有一枚可行动棋子时直接开始。多于一枚时，`activation.figureId` 为空，控制方从 `action.available` 的 `activation.figure` 候选中选择首枚。选定后沿用普通行动和组内切换流程，整组结束后消耗一个激活标记。轮初插入激活结束后按正常激活顺序继续，组末插入激活结束后再让下一方行动。
- 仅在 `activation.groupEnd`，`insertGroupActivation` 可设非负整数 `maxCombinedCost`，按刚结束的组和候选组的单位部署费用之和筛选，包含上限。另设 `samePrintedName: true` 时两个单位的牌面名称必须完全相同。两项限制和已有的候选条件一起生效。
- 轮初的 `insertGroupActivation` 填 `storeAs: "key"` 时，同一效果的后续操作等本次整组激活及组末响应和插入行动结算完再执行。读取 `key.groupId` 可得到所选部署组实例编号。未选组时该值为空，后续操作立即执行。读取 `key.status` 可区分 `completed`（整组结束）、`skipped`（未选、失效或被移除）和 `missionEnded`（等待期间任务结束）。任务提前结束时在奖励结算前执行后续操作。可接 `finishAgenda` 处理来源议程。等待跨操作保存，撤销回到该步之前。
- `insertCompanionActivation` 默认在来源棋子所属部署组的激活中运行。用 `hostScope: "otherFriendly"` 限定为同座位的其他组，用 `"friendly"` 匹配同座位任一组。可用激活窗口条件进一步限定宿主组。只在整组开始时询问可检查 `activation.firstFigure`。同伴组的激活跳过此操作。指定 `unitDefId` 时，有来源棋子就按该棋子和同伴定义匹配。公共场上牌没有来源棋子，可用 `hostScope: "friendly"` 和 `unitDefId` 匹配同座位唯一可行动的绑定同伴。省略 `unitDefId` 时沿用 `source.companion`。
- 同伴在组首开始激活时先暂停当前棋子，结束后恢复原激活和行动状态。在 `activation.end` 插入时，同伴先于下一枚棋子开始激活。已选下一枚会在同伴结束后接上。宿主组已结束时，同伴完成后正常交棒。独立同伴激活不消耗部署组激活标记。开始和结束的操作都填 `oncePerHostActivation: true` 时，同一主人绑定的每种同伴在宿主组的本次激活期间只能成功插入一次。同一首尾时点接受多个不同的同伴，按登记顺序依次激活。填 `optional: true` 时，有可行动的同伴且额度可用才由效果所属座位决定是否激活。可在开始时询问，结束时自动补上未发生的激活。
- 同一座位的 `insertGroupActivation` 共享 `oncePerRoundKey` 时，每轮至多成功插入一次。若填写 `suppressGroupKey`，被选组在本轮结束其激活时跳过使用同一键的插入操作。两项都在所选组实际开始时生效。
- `activation.end` 按棋子触发。`activation.groupEnd` 在最后一枚棋子的结束钩子之后触发，每次组激活一次。透露给效果的上下文为 `activation.seat`、`activation.groupId`、`activation.groupRef`（有剧本引用时）及 `activation.hero`（是否为英雄阵容组）。可据此匹配一名英雄或一整个部署组的结束。插入行动结算完毕再交棒。
- 任务路由只用于 `mission.end` 或 `campaign.settle`，两个窗口都提供 `mission.id`、`mission.resultId` 和 `mission.winner`。结算队列跑完后写入本场任务的结算记录。 `next` 覆盖结算后的下一节点。 `forced` 按给定顺序排在原有强制队列之前，重复的任务编号只入队一次。任务逐一出队后恢复下一节点。路由沿用第 11 节的故事书规则。

普通效果目标（含 `playerChoice`）、`modifyAttack` 的攻击修正和攻击中的效果重掷，先算出全部合法选项。效果必发或已经决定发动，来源和效果对双方公开，不能跳过或提前结束，且只剩一项公开选择时，服务端直接选定。战报照常写明选了什么。自动选定目标后整项效果没有变化时，战报仍写明选择，不计使用次数。撤销退回整次操作之前。多项仍由玩家选，同名的不同目标分别计数。待选和同批次余下的效果随桌面存档，选完后接着结算。

自动选定只适用于双方可见的棋子、格子、门、已部署的组、公开骰子和攻击修正。前提是棋子上图时，棋子和所属组都已向双方公开。自动选定的战报只用公共名称和公共序号，不复制回答席的选项文字。

按规则判断候选范围。选标记或可受伤物件、按标记距离筛选、从可能含未公开组的名单选组，都保留询问。即使唯一合法目标是公开棋子，也不能据此跳过。牌、暗牌来源、私有选择、看牌确认、支付、是否发动、是否推动、宣告攻击选目标、移动或推动选落点仍照常询问。通用 `choose` 保留确认步骤。选定攻击修正后，是否顺劈和顺劈目标仍由玩家决定。

`choose.excludeChoiceId` 从本次候选中排除先前选中的编号，再应用目标的 `limit`。先前待选被跳过或尚未选择时保留全部候选。

`choose.oncePerOption: true` 在本次效果内按 `choiceId` 记录已经选中的编号。在遍历不同目标时，同一个编号只能选一次。跳过一项会清空这一步的 `choice.<choiceId>`，不会占用任何编号。此选项用于本次效果，不能与 `remember` 同用。

### 完整内容包导出

在服务器上运行以下命令导出已保存的内容包。ZIP 包含完整的 `package.json` 和引用的资源，可通过 `POST /api/packages/import` 重新导入。

```sh
dotnet run --project src/Tactable.Server -- export-package 包编号 输出.zip
```

普通 JSON PUT 可按 ID 修改已导入故事书的 `source`。PUT 保留书的其他字段、剧本场景的剧本和初始标记。改这些内容时导出 ZIP，修改后重新导入。

### 模型约定

- `units[].model` 和 `tokens[].model` 是可选的 GLB 2.0 资源编号，用法和 `image` 一样。缺省或为 `null` 时 GET 省略该字段。ZIP 包里使用 `assets/` 下的相对路径。贴图嵌在 GLB 内，最长边 1024 像素。
- 用 glTF 标准右手系，Y 朝上，正面朝 +Z。1 个单位长度等于地图 1 格。X、Z 包围盒的中心在原点，最低点在 `y=0`。
- 单位以贴地薄层的水平宽度作为底座宽，缩放到占格长边的 0.9 倍。例如 1×1 单位的底座宽 0.9 格，2×3 单位的底座宽 2.7 格。标记物的最长水平边为 0.6 格。
- 保留模型自带的底座。前端垫上本方颜色的底座，再按底座厚度下沉模型。
- 模型可用 `EXT_meshopt_compression` 和 WebP 贴图。前端加载器支持这两种格式。

## 7. 操作（`Do(op)`）

`op` 是带 `type` 的对象。写操作可以带可选的 `requestId` 和发起时看到的 `seq`。服务器在房间锁内按顺序执行，成功操作写中文日志并递增 `seq`。只有入座的连接能调用 `Do` 和 `Ping`。

| type | 字段 | 说明 |
|---|---|---|
| `group.create` | `unitDefId, owner, label?` | 建部署组，按单位卡的 `figures` 生成棋子，放在备战区（坐标为 null） |
| `group.remove` | `groupId` | 删组和它的棋子 |
| `group.setActivated` | `groupId, activated, reason?` | true 用掉一个激活标记，false 恢复一个，已用次数限制在 0 到标记总数。可填修正理由，双方日志可见 |
| `group.setActivationTokens` | `groupId, tokens` | 调整本方部署组的标记总数，范围 1～3，已用次数最多保留到新的总数 |
| `activation.start` | `groupId, figureId?` | 轮到的一方开始激活本方可激活的组，同时只能激活一个组。可指定本次可行动的棋子。省略时取第一个可行动棋子。有共享同伴可行动时，省略后等待用 `activation.figure` 选择首枚棋子。每枚初始剩 2 个行动。英雄开始激活时复位自己 `p2-hero-<heroId>` 区里的职业、装备和奖励牌。补给牌按牌面使用 |
| `activation.figure` | `figureId` | 选择本次尚未激活的棋子，含本次登记的共享同伴。标有 `reselect` 时直接换人。否则当前棋子仍在激活时，先结束它的激活并放弃余点。结束钩子处理完才开始下一枚，下一枚有 2 个行动 |
| `activation.setActions` | `actionsLeft, reason?` | 手动修正剩余行动，范围 0～2。可填修正理由，双方日志可见。普通操作由服务器扣减 |
| `activation.end` | `endRemaining?: boolean` | 默认结束当前棋子的激活并放弃余点。等待选择下一枚棋子时请用 `activation.figure`。传 `endRemaining: true` 可在当前棋子行动中或等选组内棋子时结束本组。余下棋子按组内顺序逐枚激活，不执行行动。每枚的开始、结束响应照常提问，答完继续。合记一步、一条留守记录、一个撤销点，触发的效果另记。组内可激活棋子都结束后用掉一个激活标记，再按下文规则交棒。若响应打开部署窗口，留守暂停。部署或跳过并关窗后，才继续处理下一枚、交棒或进入状态阶段 |
| `activation.pass` | 无 | 遭遇战常规让过，或剧本允许的让过。交给对方，不消耗激活标记 |
| `activation.passTurn`、`activationTurn.set` | `seat, reason` | 两次组激活之间，手动交给仍有可激活组的一方。须填写理由，记日志，可撤销 |
| `action.move` | 无 | 当前棋子花 1 个行动，获得当前速度对应的移动点 |
| `action.strainMove` | 无 | 当前英雄支付 1 点疲劳，获得 1 点移动。一次激活最多两次，不能超过耐力 |
| `figure.move` | `figureId, x, y, path?, strain?, reason?` | 校验并扣除移动点。正在激活的英雄可带 `strain: 1` 或 `2`，每点按 `action.strainMove` 的规则换移动点，和移动同批撤销。付不起或路线不合法时整次拒绝。付款引出的响应结束后才走，途中中断不退疲劳。原路线失效且当前格不能停时，控制方必须在 `effect` 待选中确认新的落点，即使仅有一项。能继续走时给 `cell` 和 `moveCost`，从中断处按剩余点数续走。无法继续时清空移动点，只给最近可放置的底座，不收移动费用。手动修正、上场不带。省略 `path` 时取可落脚的省点路线。指定路线时传每一步 `{x,y,rotate?}`，从起点后的第一步开始，最后一步是目标格。长方形两格和六格底座可在一步里给 `rotate: true`，坐标是转向后的左上格。转向花 1 点，新压上困难地形时再加 1 点，交换宽高，至少保留一半原占格，检查地形、墙、关门和棋子。其余步按当前朝向平移。手动修正须填 `reason`，回备战区时给两个 null。两次激活之间可把备战区棋子放上地图。直接上场时，多格底座按当前朝向检查完整占格和内部各条边，不能越界、跨墙或跨关闭的门。普通棋子不能推离占格者。战役状态阶段，指挥官方从备战区上场须走整组部署，手动摆放须填修正理由 |
| `figure.adjust` | `figureId, damage?, strain?, conditionsAdd?, conditionsRemove?, flags?` | 手动修正。伤害、疲劳是增减量。`flags` 如 `{wounded: true}` |
| `figure.strain` | `figureId, amount, mode: "pay" \| "suffer" \| "recover"` | 手动修正，不花行动。`amount` 为正整数。支付只能由战役英雄承担且不能超过耐力。承受时，英雄超出耐力的部分转为伤害，其他棋子全转为伤害。战役英雄恢复时，先清疲劳，余量治伤 |
| `figure.rest` | `figureId` | 休息行动。当前行动的本方战役英雄花 1 个行动，以当前面的耐力为恢复量。先清疲劳，余量按任务设置治伤 |
| `figure.conditionDiscard` | `figureId, conditionId` | 特殊行动。当前行动的本方棋子花 1 个行动，弃置身上的眩晕或流血 |
| `figure.defeatConfirm` | `figureId` | 确认手动修正或旧房间留下的可见满伤棋子被击败。按第 8 节处理负伤、退出或移除 |
| `figure.defeat` | `figureId` | 击败：移出地图，标记 `defeated` |
| `figure.restore` | `figureId` | 取消击败，回备战区 |
| `token.place` | `defId?, label?, color?, x, y, faceUp?, owner?` | 放标记物 |
| `token.move` | `tokenId, x, y, correction?` | 与翻面、移除、开关门、摧毁门、调整物件伤害共用可选字符串 `correction`。去掉首尾空白后非空的理由写进双方战报。私下操作单独公开修正人和理由，保留原操作的可见范围。省略或留空时照旧 |
| `token.flip` | `tokenId, correction?` | |
| `token.remove` | `tokenId, reason?, correction?` | 剧本仍用 `reason` 枚举判定移除原因，`correction` 只记战报 |
| `interact` | `figureId, target?: {kind: "door" \| "token" \| "figure" \| "region", id}` | 用本方棋子做一次互动行动。可指定目标。多个合法选项时用待选完成 |
| `token.claimSupply` | `tokenId, figureId` | 领取补给箱并抽牌，见第 12 节 |
| `token.pickup` | `tokenId, figureId` | 用当前激活棋子拾取同格或相邻的任务标记，花 1 个互动行动 |
| `token.drop` | `tokenId, figureId, x?, y?` | 放下该棋子携带且定义允许主动放下的任务标记。坐标同时填且须在棋子占格内。省略时单格直接放下，多格显示待选 |
| `door.destroy` | `target: {kind: "door", id}, correction?` | 手动摧毁门 |
| `object.adjust` | `target, damage, correction?` | 手动增减门或标记物的伤害 |
| `door.toggle` | `doorId` 或旧 `edgeId`，`correction?` | 手动开关整扇门。遭遇战关门时，跨门棋子有多个最近空位的，由所属方回答 `door.push`。全部选完后一起关门和移位，一次撤销。配置了 `openSeats` 或剧本互动规则的门须用 `interact` 打开 |
| `card.add` | `defId, zoneId, count?` | 往区域里加卡（组卡组用） |
| `card.removeInstance` | `cardId` | 从游戏里拿掉一张 |
| `card.draw` | `fromZoneId, toZoneId, count` | 抽牌。效果中的 `draw` 还可指定目标牌区 |
| `card.move` | `cardId, toZoneId, faceUp?, toTop?` | 手动摆牌、弃牌、放回。有使用条件的指令牌从手牌进场须走打出操作。 |
| `card.playCommands` | `plays: {cardId: string; figureId?: string}[]` | 遭遇战同一时点打出一张或多张本方手中或获准借用的指令牌，按提交顺序处理。不能重复同名，结算后公开弃置。 |
| `card.shuffle` | `zoneId` | 洗牌 |
| `card.setExhausted` | `cardId, exhausted` | 横置 |
| `card.exhaust` | `cardId, forTask?` | 耗用一张可用的牌。缺省横置，填 `forTask: true` 则本任务内保持耗用。这个操作不扣行动 |
| `dice.roll` | `dice: [dieId], label?` | 自由掷骰 |
| `attack.declare` | `attackerFigureId, target?: {kind, id}, weaponCardId?, cell?: {x, y}` | 自动攻击。目标可以是敌方棋子、可攻击标记物或关着的可攻击门。省略目标时由服务器列出合法目标。实际攻击没有骰子且没有可用的供骰效果时，不列任何目标，指定目标宣告也会被拒绝 |
| `attack.roll` | `attackerFigureId, targetFigureId, attackDice, defenseDice, weaponCardId?` | 攻防同时掷，附带当时的测量结果。剧情指定的攻击方式生效时，按该方式测量，此时不能指定武器牌。其余情况按以下规则测量。`weaponCardId` 与 `attack.declare` 一样，须为攻击者当前可用的武器牌实例 ID。指定时按该武器的近战或远程类型测量。省略时，若可用武器类型唯一，按该类型测量，否则沿用单位当前面的攻击类型。骰子仍按请求掷出 |
| `roll.reroll` | `rollId, dieIndex` | 重掷一颗 |
| `roll.addDice` | `rollId, dice, pool` | 加骰（立即掷出） |
| `roll.removeDie` | `rollId, dieIndex` | 去掉一颗 |
| `roll.modify` | `rollId, damage?, surge?, accuracy?, block?, evade?, dodge?, pierce?, surgeSpent?, note?` | 手动修正，都是增减量 |
| `attack.apply` | `rollId` | 把净伤害记到目标身上，标记已结算 |
| `tracker.create` | `name, owner?, value` | |
| `tracker.set` | `trackerId, value, reason?` | 可填修正理由，双方日志可见。私有计数器的名称和数值仍保密 |
| `tracker.adjust` | `trackerId, delta, reason?` | 修正理由同 `tracker.set`，省略时沿用原日志 |
| `tracker.remove` | `trackerId` | |
| `initiative.set` | `seat` | |
| `round.end` | 无 | 战役任一方进入状态阶段，保留当前轮号。遭遇战复位双方组和卡牌，回合加一，交换先手 |
| `status.deploy` | `groupId, cells?, regionId?, chooseCells?` | 战役状态阶段和剧本部署窗口内由 p1 使用。默认部署整组并扣威胁。`cells` 按组内棋子顺序给出 `{x,y}[]`。费用效果指定人数时只部署前几枚，落点可给实际数量，给满组数量时只取前几格。余员标记 `awaitingReinforcement: true`，不触发击败。组内还有在场棋子时可以按现有规则增援，全部离场后仍按原限制重新部署 |
| `status.deployDone` | 无 | p1 关闭当前剧本部署窗口，可直接跳过部署。同一批次发出 `deploy.windowClosed` |
| `status.reinforce` | `groupId, cell?, regionId?, chooseCells?` | 由 p1 在战役状态阶段或允许增援的剧本部署窗口使用。补回同组第一枚被击败的棋子并扣威胁。`cell` 为 `{x,y}` |
| `skirmish.prepare` | 无 | 双方入座后各确认自己的阵容。第二席确认后同时公开，按第 9 节定先手、选区、部署。撤销部署后用同一操作重新部署。 |
| `skirmish.unready` | 无 | 双方公开前，已确认的一方可取消准备并修改自己的阵容。 |
| `skirmish.setupComplete` | 无 | 遭遇战首轮首次激活前由先手方确认双方完成开场布置。操作项由 `action.available` 提供。 |
| `round.statusDone` | `askConfirmation?: boolean` | 战役由 p1 完成部署和增援，处理轮末剧本条件。传 `askConfirmation: true` 时先生成 `status.confirmFinish` 待选。遭遇战由本轮先手方确认进入下一轮 |
| `effect.activate` | `effectId, targetId?, requestId?, seq?` | `effectId` 取行动选项的 `id`。仅当前方可使用。可选部署期间，指挥官方可使用已列出的同伴部署效果。有 `targetIds` 时在本地选一枚棋子，随发动提交 `targetId`。服务端按当前棋盘验目标，再付费、执行，合为一步。不传时沿用先付费再选。 |
| `choice.resolve` | `choiceId, optionId, requestId, seq, targetId?, combined?, nextSurgeIds?` | 完成当前待选。只能由待选绑定的座位提交。仅 `action.inserted` 中带 `targetIds` 的能力选项可附带 `targetId`。成功后继续同一批次的剩余队列 |
| `undo` | `undoTargetId?` | 任一席可发起。传 `undoPoints` 中的任一编号，省略时只撤最后一步。编号失效返回 `staleUndoTarget`。两席都有人时返回 `undoStatus: "requested"`，只发请求。对席空缺或本席独自准备保密阵容时直接撤，返回 `"undone"` |
| `undo.answer` | `undoRequestId, accept: boolean` | 只有另一席可答。一次同意撤销目标和之后的所有步骤，返回 `undoStatus: "undone"`。拒绝返回 `"declined"` |
| `undo.cancel` | `undoRequestId` | 只有发起席可收回，返回 `undoStatus: "cancelled"` |

同一房间同时只有一条撤销请求。答复和收回传 `undoRequest.requestId` 作为 `undoRequestId`，操作自己的 `requestId` 仍另取。断线保留座位和请求，重连后可答。新桌面操作成功或换席后原请求失效。同席用恢复码换设备是例外，撤销请求保留，沿用原 `undoRequest.requestId`。请求、拒绝、收回都只更新视图，不增加 `seq`、战报或快照，请按 `viewOrder` 接收。真正撤销才写战报。对席从答复结果知道处理情况，发起席单独收到 `undoResult`，下一次桌面操作清除。请求的 `seq` 是目标步号，`steps` 按有效快照计数，跳过已撤步骤和撤销记录。摘要写明回到第几步之前。多步只报步数，单步有公开说明时再附说明。旁观者不收到请求和结果。

巨型棋子部署时，普通棋子占格若能全部推离，仍可作为部署落点。遇到其他巨型棋子、禁止推动的棋子或没有合法推离空位时排除该落点。自动部署按完整底座到部署点的最小格距取最近合法位置，固定坐标仍限于剧本给出的范围。推离沿用 `figure.massivePush` 待选，部署、扣费与推离同批撤销。

战役状态阶段和剧本部署窗口只向指挥官方发 `statusDeployment`。在场组列为增援，场外组列为部署。可选的进 `candidates`，旧版两个编号列表只列这些组。暂时不能选的进 `unavailable`，每项带可直接显示的 `reason`。按 `reasonCode` 区分满编（`full`，显示 `onMap/total`）、差费（`shortfall`）、没有合法位置或可用部署点（`noSpace`）、窗口费用上限（`limit`）和其他关卡或单位限制（`restricted`）。窗口指定区域时带 `regionId`。待选时两列都为空。

`cost` 是牌上原价，`baseCost` 是本次窗口基础价，`actualCost` 是计入自动修正后要付的总额，`shortfall` 是还缺的资源数，够付为 0。部署和增援按各自的价格算。没有增援费用的组不填印刷增援价。满编或被规则拦住时不试扣。若费用还要玩家选择，给 `costPending: true`，省略实付和缺额。按钮和悬停提示按组号和操作类型（`groupId`、`kind`）取 `statusDeployment.candidates` 里的 `actualCost`，0 表示免费。费用待选时才标待定并显示窗口基础价或原价，不推算余额。实际付款和余额看落位后的战报。

状态阶段和剧本窗口用威胁（`resource: "threat"`）。攻击用电选组时，指挥官方从 `action.choice.options[].deployment` 读同样的报价，`resource` 为 `"surge"`。总价已包含发动能力付的 `prepaid` 点电，只需再付差额。另一席和旁观者看不到这些选项或组数。

战役状态阶段的 `statusDeployment` 候选对应只带 `groupId` 的请求。服务端按提交时相同的费用窗口和自动落点规则检查，至少有一条待选路径可付清且能落位才列出该组。投影在桌面副本上计算。需要掷骰或随机目标的费用窗口，请明确提交部署或增援请求来实际结算。待选期间候选为空。明确提交 `cells`、`cell` 或 `regionId` 时，服务端校验请求指定的位置。

普通可选部署整组共用一个启用的部署点。每枚从该点最近的合法格中选，部署点本身可用时距离为零。已经选好的底座占格后再算下一枚。增援每枚可另选一个启用点，落在该点最近的合法格。其他点空着也可以选被占用的点。多格底座按所有占格中离所选点最近的一格量距。自动落位和指定坐标用同一套规则。剧本指定区域和全图选格仍按各自限制处理。

`status.deploy` 和 `status.reinforce` 可传 `chooseCells: true` 并省略坐标和 `regionId`。费用确定后，指挥官方从 `story.placeCell` 的 `options[].cell` 高亮本次可选格，按 `optionId` 逐枚确认。单一候选自动选。整组选完才摆放和扣费，可整批撤销。

剧本可选填正整数 `script.optionalDeploymentMinHeroDistance`。状态阶段部署和标为 `optionalDeployment: true` 的剧本窗口部署，底座每格到任一在场英雄的数格距离都不得小于此值。按当前门、墙和地形计算，无法数到的格不受限。先排除过近的格，再找最近合法位置。自动部署、指定坐标、逐枚选格和可选部署期间的指挥方同伴部署均适用。开场剧情同伴、增援、非可选窗口、剧情直接部署和电部署不受限。省略时沿用原规则。

剧本可设 `script.statusPlacementAnywhere: true`，让状态阶段的部署和增援在整张当前地图选空格。先结算费用窗口，再为 p1 逐枚发 `story.placeCell` 待选。默认朝向的选项编号为 `"x,y"`，单一候选自动选。选完才摆放和扣威胁。指定 `cells` 或 `cell` 时也检查底座、地形、占位和阻挡边。此配置下省略 `regionId`，通常只提交 `groupId` 即可。费用与落点待选同批恢复和撤销。

剧本可设 `script.ignoreAccuracyPenalties: true`，整个任务里攻击不受精度减值影响。隐匿等状态的减值，以及单位、牌和议程等效果的负数 `modifyRoll` 精度修正都不算。来源是 `scenario` 或 `mission` 的效果照算，所以任务自己的减值仍写成效果，例如夜间攻击 −2 精度。各种加值不受影响。

同一房间内，已入座玩家用同一个 `requestId` 重试时直接拿到第一次的结果。房间持久化最近 256 条结果，按玩家 ID 和 `requestId` 查找。除逐枚部署外，一次成功的 `Do` 和它触发的剧本连锁共用一个 `batchId` 和 `seq`。日志、状态变化和可撤销操作的快照属于同一批次。整批错误不写入桌面，`undo` 一次撤回整批。

带 `seq` 的普通写操作在桌面版本不一致时返回 `staleSeq`，并带中文错误短句。旧客户端可继续省略 `requestId` 和 `seq`。

待选、剩余队列和去重记录随房间保存。重连或重启后仍使用同一个待选 ID 和选项。暂停期间接受 `choice.resolve`、`undo`、`undo.answer` 和 `undo.cancel`，其他写操作返回 `choicePending`。一般撤销恢复批次开始前的桌面并清除待选。指挥官方逐枚部署时恢复到上一次选格前。没有待选的旧房间照常运行，旧客户端可继续直接调用 `round.statusDone`。

`choice.resolve` 提交 `action.choice.id`、选项 ID、当前视图的 `seq` 和新请求的 `requestId`。网络重试沿用原 ID 和参数。对手继续操作后也用原请求取回结果，不能按本席日志有无新增序号判断待选是否生效。续跑和原操作共用 `seq`、`batchId` 和撤销快照，同一个 `seq` 可以收到多份桌面更新。下一次待选有新的待选 ID。状态确认样板的 `finish` 完成本轮部署，`continue` 返回部署窗口。

只有回答席可能收到 `action.choice.combined?: {kind,prompt,options,figureId?,attack?}`。它与原问共用 `choiceId`，提供另一种答法。原 `kind,prompt,options,optionCount` 以及等待席能看见的信息不变。新页面在提交前可返回重选。确认后发一次 `choice.resolve`，带 `combined:true` 和新选项的 `optionId`，不另传 `targetId`。没有合并问时不能这样提交。缺省或 `false` 仍按原列表逐问。旧存档停在选人、选格、确认攻击时直接答原问，不再付费。不另起撤销点。

- `giveMovement` 的 `figureId` 是给点者。问句写横置代价和点数。选项给人名和 `target` 或“跳过”，只剩自己也要决定用不用。无人能收点不问。选中他人后照旧单独选落点。
- `moveNow` 的 `figureId` 是移动者。问句写横置和疲劳，选项带 `cell,moveCost`，也可“付费不走”或“跳过”。前者照付，后者不付。沿路打断及中断后的新选择仍按原移动流程处理。
- `counterattack` 的 `attack` 给完整攻击信息，先用它调用 `QueryAttackPreview`。选攻击即确认，跳过仍可用。`attackTarget` 的 `attack` 给攻击者和武器。目标列表仍展示原 `options` 全集，只有编号在 `combined.options` 里的目标能合并。补所选项的 `target,cell` 查预览，最后一问保留“重选”，确认后才提交选中的目标。需要另选武器、占格或测距方式时仍按原待选答完。两种都不代答后续响应、选骰或重掷。

供应附牌沿用 `action.choice.kind: "effect"`，在所属小组旁显示。牌带 `supplyAttachment: true` 时，`card.draw`、`card.move`、`card.removeInstance` 不接受该实例。归还时该实例从场上区移除。

移除终局前最后一项强制任务时，已延后的固定奖励直接入账。仍需指定英雄的奖励通过战役 `story.choice` 的 `campaign.preparation` 待选逐项领取。用原有 `POST /api/campaigns/{id}/story/choice` 提交最新版本和选项，不能再次延后。全部到账后才公布胜方和尾声。

任务结束后的 `action.choice.kind: "campaign.reward"` 也用 `choice.resolve`，由奖励所属座位选择。选项可能包含 `hero:<heroId>`、`accept`（现在领取）和 `defer`（延后领取）。以服务器发来的选项为准。奖励待选全部处理后，用最新的 `rewardPreview` 打开结算确认。

| 错误码 | 中文提示 |
| --- | --- |
| `choicePending` | 还有待选，请先完成选择或撤销 |
| `choiceExpired` | 这个待选已过期，请刷新桌面 |
| `choiceSeat` | 这个待选由另一方选择 |
| `staleChoice` | 待选版本已过期，请刷新桌面 |
| `choiceOption` | 这个待选没有该选项 |

牌库最前面是顶牌。暗区只允许所属座位操作，牌库只能按区加牌、抽牌或洗牌。对外隐藏真实实例 id，避免追踪暗牌。

`roll.reroll` 和 `roll.removeDie` 的 `dieIndex` 从 0 开始。自由掷骰加骰用 `pool: "free"`。已结算的攻击不能重复结算或修改，可以撤销结算。

### 自动攻击

界面上 accuracy 写作距离。自动攻击的骰卡增加 `steps?: AttackSteps`，待选期间显示当前进度，结算后显示最终结果。手动掷骰和旧存档可能没有此字段。骰子下标从 0 开始，对应当前 `dice`，含防御骰。看不到来源时只显示通用说明。额外受伤和状态只列公开棋子。

重掷、指定骰面等窗口里，两席各按可见范围读取 `Roll.estimate`。它表示保留这些骰子、维持已作出的选择、不再额外花电时的预计，字段与 `tally` 相同。只在投影时计算，不写入房间。已经结算的攻击沿用 `tally`。旧骰卡缺少目标、测量结果或距离时原样返回。旧待选缺少已入队修正的数值可见范围时，按当次攻击的公开实例核对。任一项无法核实，两席都只收原骰卡，省略 `estimate`，不能据此断言打不中或没有伤害。

同一时刻，明置装备和职业牌、场上组的正面附牌、公开单位能力等已确定生效的数值两席都计入。来源文字限某席时，`steps.modifiers` 仍给 `field` 和 `amount`，不公开来源名。未公开的手牌、暗议程和暗标记不向另一席透露数值或名称。尚未选择的响应不提前计入。

- 距离、伤害、格挡、电的骰面分别读 `steps.accuracy.dice`、`steps.damage.dice`、`steps.blockDice`、`steps.surge.dice`。逐项加减和公开来源读 `steps.modifiers` 的 `field/amount/source`，已购的电另见 `steps.surgesSpent`。加成已算入合计，不重复相加。
- 合计依次读 `estimate.accuracy/damage/block/surge`。距离门槛用 `steps.accuracy.need`，空值表示不用比距离。按 `estimate.hit` 判断是否命中，`dodge` 是修正后大防御数，`netSurge` 是可用电，`netDamage` 是预计净伤害。伤害替代、分担和实际损血以最终战报为准。
- 检定改骰时，`test.rolled/successModifier/total/passed` 同样按保留原骰计算，包括已确定的检定修正。未完成时 `applied` 仍为 `false`。待选能力和私有选项不列入预计。

攻击预览和骰卡步骤的来源文字只用公开信息。攻方或目标棋子自身的能力只写能力名，其他棋子支援时写“棋子名「能力名」”。无能力名时沿用棋子名。待选的结构化来源见 `ChoiceSource`，能力名与战报取法一致，不用效果编号代替。

攻击预览和骰卡步骤中的 `removedAttackDice`、`removedDefenseDice` 按实际移除顺序逐颗列出，包含选定移除的攻击骰和被清空的防御骰。没有移除时省略，旧记录也可能没有。来源只写公开名称，无法公开时省略 `source`。剩余骰池已扣除这些骰子。换骰只在新骰上标来源，不计入移除。

```ts
type AttackSteps = {
  blockDice?: number; // 预计中的格挡骰面合计，未加修正
  targetOutcome?: "wounded" | "withdrawn" | "defeated"; // 主目标实际负伤、退出或被击败
  removedAttackDice?: { dieId: string; source?: string }[];
  removedDefenseDice?: { dieId: string; source?: string }[];
  attackSources: { dieIndex: number; source: string }[]; // 额外骰子的来源
  modifiers: { field: string; amount: number; source?: string }[];
  accuracy: { dice: number; modifiers: number; surge: number; total: number; need: number | null };
  surge: { dice: number; modifiers: number; evaded: number; spent: number; left: number };
  surgesSpent: { label: string; cost: number; damage?: number; pierce?: number; accuracy?: number }[];
  damage: { dice: number; modifiers: number; surge: number; block: number; pierce: number; net: number };
  rerolls: { dieIndex: number; seat: "p1" | "p2"; source?: string; fromFace: number; toFace: number }[];
  target: { before: number; after: number; max: number; defeated: boolean } | null;
  others: { figureId?: string; label: string; damage: number; reason: "blast" | "cleave" | "effect" }[];
  conditions: { figureId: string; conditionId: string; change: "gained" | "removed" }[];
};
```

`steps.others` 按结算顺序列出本次攻击中因爆炸、顺劈或效果实际受伤的其他棋子、标记物和门。主目标和实际伤害为 0 的对象不列。只有棋子带 `figureId`。名称和伤害与当时的战报一致，看不到该条战报、物件或标记正面的席位收不到该条明细。预览不预记伤害，旧骰卡不补写。独立于攻击的效果只写战报。

`damage.net` 是结算伤害，可能被后续效果替换。主目标实际承伤读 `damageSuffered`，生命读 `target`。确认电花费后，后续重掷不改变已结算的电。

场景可填 `attackOverrides: [{unitDefId, seat?, tracker?: {id, value}, attack, surges?}]`。按单位编号、可选阵营和公开计数器的当前值匹配，同一棋子命中多条时用最后一条。合法目标和宣告使用临时攻击定义，并在本次攻击内保存该定义。 `surges` 省略时沿用单位当前面的能力，空数组可清空单位面自带能力。

攻击覆盖可填 `unarmed: true`，只在战役英雄手上没有可用武器时生效。装备牌翻至暗面或停用后按徒手攻击，拿回后自动换回武器。需要再按剧情限定时可加 `tracker`。`attack` 使用近战、相邻范围和两颗固定攻击骰，内容包填写对应的骰子编号。可攻击目标限相邻敌对棋子，`action.available` 中的攻击标签为“徒手攻击”，客户端仍提交 `attack.declare`。省略 `surges` 时从空的能力列表开始。剧本可在 `attack.beforeDeclare` 检查 `attack.unarmed`，用 `test` 和 `addSurge` 在检定通过时给本次攻击增加电能力。

场景可填 `attackRedirects: [{unitDefId, strain, healthyOnly?}]`，让该单位的同阵营英雄可替它成为攻击目标。`healthyOnly: true` 时负伤的英雄不能替。服务器要求英雄在场、与原目标相邻，且该英雄的占格对本次攻击合法。防守方在 `attack.redirect` 中选择一个替代占格或保留原目标。替代者立即承受指定疲劳，再以它为目标继续宣告。装备与防御都按实际目标计算。疲劳、占格选择和这次攻击一起撤销。

`attack.declare` 由当前激活的棋子使用。宣告成功扣 1 个攻击行动。非英雄每枚棋子每次激活只能花 1 个行动攻击。激活中的 `attack.declare` 和手动 `attack.roll` 共用这个额度。英雄有剩余行动时可以再次攻击。效果给的额外攻击按效果规则处理。目标省略时，只有一个合法目标就直接选择，有多个就发出待选。大型棋子的合法占格有多个时，攻击者选一格。距离和视线都以指定格计算。

战役英雄用场上的武器时，按牌实例选定本次攻击的类型、骰池和电能力。普通攻击的 `action.available[].weapons` 给出 `{cardId, label, targetIds}`，原 `targetIds` 汇总各武器的合法目标。`attack.declare.weaponCardId` 填房间牌实例编号。省略时，服务器自动使用唯一可攻击该目标的武器，有多个合法选项则先发 `attack.weapon` 待选。待选的选项编号就是武器牌实例编号。自动掷骰的 `weaponCardId` 记录所选实例。

插入攻击也可选武器。临时攻击和任务攻击覆盖优先。没有配置可用武器时沿用单位当前面或任务覆盖。`weapon: "attack.weapon"` 复用当前攻击实际选定的武器牌实例，供嵌套攻击和插入攻击继续使用同一把武器。`attackType` 可改变该武器仅用于本次攻击的类型，攻击骰、重掷次数、电能力和改装仍取自原实例。武器牌在攻击时只对本次使用的武器生效。攻击者的改装只在使用其已装配武器时生效。防守参战者的改装在防御窗口按其所持英雄的已装配武器发现。效果可以读取 `attack.weaponCardId` 和 `attack.weaponOwnedCardId`，分别取得房间牌实例和存档持有实例。合法目标检查也可读取这两个字段。

攻击骰取自本次使用的武器或攻击定义，棋子的防御骰取自当前面。攻击物件时按物件的 `attackable` 校验阵营，掷防御骰并加上固定格挡（见第 12 节）。服务器保存骰面。专注加一颗指定绿骰并消费。重掷时由攻击者选择骰子，每颗骰最多重掷一次。电待选展示每个能力的花费、预计结果和剩余电。攻击者可结束重掷或电花费。

距离不足或结算后仍有大防御时未命中。服务器先从格挡中扣掉穿透，再计算净伤害。同一击购买多项爆炸或顺劈时，各自加总。爆炸按指定格查相邻棋子和有生命的可攻击物件；棋子与同格标记物视为相邻，门只与其共边的格相邻。顺劈有合法的其他目标时，攻击者可选择一个或跳过，即使只有一个候选。爆炸、顺劈和电附带状态都要求主目标实际受到至少 1 点伤害，按伤害替代以后的结果算。伤害被改成 0，或改成疲劳后没有溢出成伤害，都不触发，也不再问顺劈目标。牌面单独写明的效果照常。战役英雄每次攻击可花 1 点电使用一次通用恢复，恢复 1 点疲劳。恢复伤害和疲劳可以在未命中时结算。 门为主目标且实际受伤时，爆炸只影响与门共边格内的棋子和可受伤物件，包括攻击者自己。门被摧毁时沿用命中前的门边。跨格目标只结算一次。

`attack.declare.cell` 指定目标的合法占格。同格有多种攻击位置时仍须选择。直接宣告已经在页面确认，服务端不再问。插入行动、追加攻击和指令牌引出的攻击，在武器、目标和位置选定后先停在 `attack.confirm`。选 `attack` 才继续扣行动和攻击额度、处理响应及强化标记。有其他武器、目标或位置可选时可用 `back` 重选。原有的放弃入口不变。中断后重新选格不再确认。

`attack.weapon`、`attack.target`、`attack.cell`、`attack.confirm`、`attack.dice`、`attack.powerMarker` 和 `attack.redirect` 待选的 `action.choice.attack?: {attackerFigureId, target?: {kind, id}, weaponCardId?, cell?: {x, y}}` 只给已经确定的信息。等待方也能看到，攻击者或目标不可见时省略。回答方的 `attack.target` 选项另带 `target: {kind, id}`。在这些待选中调用 `QueryAttackPreview` 时沿用当前攻击的武器、骰子和效果修正。逐颗选骰仍用待选回答。

攻击中的能力选项可带三项提示，只发给回答席。可跳过的直接选择只给实际选项附加提示。掷骰后、花电前的 `maxDamage` 只在能确定当前骰面花电的最高净伤害时提供。不计后续重掷或尚未选择的其他能力。缺省时不显示“花完电最多”或“花完电也打不出伤害”，不能拿 `estimate.netDamage` 代替。攻击方选择附加爆炸或顺劈时，`blastTargets` 列出当前可能波及的可见目标，`cleaveTargets` 列出当前可选的可见目标。空数组表示当前没有目标，省略表示未给提示。最终范围按实际结算。

只有回答席收到选项和 `purpose`。通用待选可用它区分重掷、改骰和防御骰处理。指向格子的选项给本席可见的 `cell`。互动选项指向在地标记时另带 `tokenId`，被携带的标记和棋子目标不带这个字段。选已掷出的骰时，`dieIndex` 从 0 起，对应关联骰卡的 dice，横置牌改面也带这个序号。挑骰种或骰面时 `dieId` 指骰种。掷前移骰、选换出或换入的骰子时，能确定单一骰种的只给 `dieId`，不给 `dieIndex`。选面时数字 id 为从 0 起的面号。付款、放弃、跳过、结束不带骰子字段。电能力给出实际 `surgeCost`，免费也给 0，结束项省略。仍按原选项 id 作答。旧待选可缺这些字段。

攻击掷骰时，同一席免费选攻防骰池再必选一颗，且选池没有其他作用时，合成一问“免费重掷哪一颗？”。复用 `kind: "effect"`、`purpose: "reroll"`、`rollId` 和 `options[].dieIndex`。按关联骰卡 `dice[dieIndex]` 读攻防、骰种和骰面，同色同面也按序号分开。原骰直接重掷只给序号，换骰或指定面继续用原来的 `dieId`、`face` 区分做法。跳过没有序号。只有回答席拿到选项，另一席看不到数量。

仍用 `choice.resolve` 提交所选的 `optionId`，不上传骰面或池名。旧待选缺字段按原选项显示和作答。已经选了池的只在原池续选。付费、跨席、重掷整池或选池另有作用的仍分开问。

以下信息只给回答席。字段缺省时仍可显示原文。

- 花电候选按可获益、跳过、当前无收益排列，同档保留原序。只按本席能看到的对象判断。`noEffect: true` 时显示 `noEffectReason`（无人会被波及、只会波及友军、没有可恢复的伤害或疲劳、没有可移除的状态等）。仍可购买，仍按编号提交。混合收益不因其中一项无效而后排。只有能确定整项没有收益时才标。恢复按实际溢出治伤和禁疗规则判断。波及范围内有未翻开的物件时，无论其身份都不标。可转伤或可能有后续收益时也不标。缺少标记不保证有收益。
- `kind: "surge"` 的 `surgeCost` 单位是电。`surgeLabel` 是不含费用前缀的能力名，保留同名项的区分文字。仅加距离、仅加穿透、只加这两项时，`surgeOnly` 分别为 `accuracy`、`pierce`、`accuracyPierce`。不确定或另有收益时省略，不能据此判断白花。
- 花电时 `surgeUsesLeft` 是这项本次攻击还可购买几次，仍受剩余电限制。旧待选可能没有该字段，按原来逐项问。想一次交一组，用 `choice.resolve` 的 `optionId` 交首项，`nextSurgeIds: string[]` 顺序交后面的选项 ID。传 `[]` 表示只花首项，余电不用。省略或传 null 按原来买一项再问。`finish` 表示结束，不能夹在订单中间或后面。
- 仅花电可带 `nextSurgeIds`，不能与 `combined: true` 合用。服务端先校验整单的选项、必选对象、次数和总费用，按排单顺序计入每项标价和最低补费。已知付不起的整单在首笔扣费前拒绝。逐项执行时，选对象、重掷、部署引出的响应和后续选择全部结清，再按实际余电重验下一项。失效且还有可选项时，只向原席重问未花部分，`choice.nextSurgeIds` 从失效那一项起供改选，须重新提交。没有可选项就结束。重连和读档保留进度。对席的 `steps.surgesSpent`、预计和战报只含已经支付的项，`steps.surge.spent` 含实际补费。每次答复重试沿用原 requestId，撤销仍按整次攻击。
- 只剩数值加成，且按公开信息能证明所有可付组合都不影响命中、实伤和后续效果时，自动结束花电，`attackDetails` 写“剩 N 电，花了也不改变结果”。恢复、状态、范围、脚本花费、可能改骰或无法判断的仍问。
- 掷前移骰、换出、换入分别用 `purpose: "removeDie" | "replaceFrom" | "replaceTo"`。选已掷骰时用 `rollId` 和 `dieIndex` 找到原骰及其 `pool`。换骰重掷时 `dieId` 指换入的骰种。指定骰面时 `face` 是从 0 起的目标面号，含横置牌改面。重掷的 `finish` 表示结束。
- `campaign.reward` 的 `grantId` 对应本次结算 `rewardPreview.cardGrants` 或 `resourceGrants` 中的 `id`，包括选牌和决定领取方式。
- 互动、剧情选项唯一指向本席可见的一扇门时，用 `target.kind = "door"` 和 `target.id` 定位，无需按格子猜门名。

待选沿用 `choice.resolve`。客户端按 `action.choice.kind` 展示目标（`attack.target`）、占格或攻击位置（`attack.cell`）、重掷（`attack.reroll`）、花电（`surge`）或顺劈（`attack.cleave`）。重连会收到当前待选和保存的骰面。整批撤销会撤回掷骰、花费、伤害和状态。自动攻击的骰面结果由服务器结算。

宣告完成后、准备骰池前，持有强化标记的攻击者和防守棋子依次选择。每个参战棋子可花费一枚标记，给本次攻击结果增加一项对应数值。待选 `kind` 为 `attack.powerMarker`。提交服务器给出的选项编号。自身原样花费的选项编号仍为标记编号，`finish` 表示不花费。选择随当前攻击批次保存，可重连和整批撤销。

`allowPowerMarker` 将符合 `target` 的在场友军加入当前参战棋子的付款候选。距离可用 `anchor: "attack.powerMarker.figure"`。省略 `markerIds` 时可借任何强化标记。主动效果的第一个操作填 `allowPowerMarker`，有符合条件且持有相应标记的友军时才询问是否发动。

`convertPowerMarker` 为符合条件的强化添加一种支付方式，借来的强化也可以转换。省略 `markerId` 时适用于所有强化种类。可同时提供多种转换方式。确认后从选中的棋子扣除一枚实际标记，只将选中的图标加入本次攻击。

攻击宣告后至结算伤害前，原目标棋子移位或原目标格失效时，只从同一棋子当前合法占格中重选。唯一合法格自动选定，多格沿用 `attack.cell`。测距和爆炸中心随之更新，已付费用、骰面和重掷记录保留，不重复宣告。无合法格时不对目标造成伤害。

自动攻击按 `attack.beforeDeclare`、`attack.declare`、`attack.dicePool`、`attack.roll`、重掷、`attack.beforeSurges`、电、`defense.resolve`、`attack.resolve`、`attack.damage`、`attack.after` 结算。同一时点按任务、攻击方、防守方处理效果。`attack.declare` 可以用 `setAttackDiceChoice` 覆盖本次攻击的基本骰选择规则。`attack.dicePool` 可以增删或替换攻击骰、防御骰，也可用攻击者当前面的指定属性骰池替换攻击骰。`attack.roll` 之后可以重掷或修正结果，每颗骰最多重掷一次。

`extraAttack` 暂停当前效果及队列，由所选棋子发起一次自动攻击。可指定目标，省略时由攻击方按普通攻击选择。只提供合法的攻击者、目标和武器，无合法候选就跳过这步。子攻击免费执行，处理完整的攻击流水线和 `attack.after` 等待选，然后继续父效果。父效果完成后，仍在进行的原攻击会重新检查攻击者和原指定的占格，并重新计算距离。失效时结束原攻击并触发 `attack.after`，费用保留。已掷的骰面仍可查看，结果记为未命中。已进入伤害收尾的攻击会完成其击败和后置流程。

`extraAttack.perAttackDie: true` 需要显式的 `attacker.kind: "self"` 和固定非空骰池的临时 `attack`。首次宣告时按使用者当前单位面的基础攻击骰数确定攻击次数。可选骰池取 `diceChoice.count`，不计本次临时攻击骰和掷骰时增加的骰。重掷和专注骰沿用单位配置，临时近战未指定距离时沿用单位近战距离。每击重验合法目标，无目标时结束。费用和攻击额度由父效果一次结算。

`extraAttack.controlAttacker: true` 由效果座位选择临时操控棋子的攻击目标、武器和电。棋子可攻击双方任一合法目标，自身除外。防守选择由防御棋子所属座位处理。受控棋子的单位和附属能力由操控方处理，可花费它自身的强化标记。攻击中的 `attack.seat` 和 `attack.attacker.seat` 指本次操控方，`attack.attacker.owner` 指棋子所属方。整组归属及激活额度沿用原值。仅需临时移动时，可在效果中用普通 `move` 选格移动并结算移动响应。

`readyCard` 用 `zone` 挑牌且是效果首步时，可设 `requireCandidate: true`。按实际选牌条件检查横置牌，没有可重置的牌就不列出主动效果，也不询问发动或支付费用。`optional` 只管有候选后能否跳过。不根据另一席的私有候选决定本席菜单或排序。省略或填 `false` 时沿用原流程。直接指定 `card` 时不能填此项。

效果的首个操作为 `extraAttack` 且填 `requireCandidate: true` 时，先用该步的攻击者、指定目标和武器选择检查候选。有合法攻击才列出主动效果或电选项、询问发动或支付费用。可把 `target` 填为 `{kind: "attacker"}`，锁定本次攻击的发起棋子。`weapon: "source.card"` 锁定提供当前效果的武器牌实例。装到已携带武器的改装牌可在持有英雄当前激活时提供 `effect.activate` 主动效果。`extraAttack` 或 `insertAction` 填 `weapon: "source.attachedWeapon"`，使用该改装实际附着的武器实例。

`extraAttack.weaponOf` 引用在场可见英雄（例如 `interact.target`）。攻击方从该英雄实际携带的武器中选择，攻击者、攻击位置和目标选择规则不变。沿用武器实例的类型、骰池和电，不能同时设置 `attack`、`attackFrom` 或 `surges`。第一击填 `storeAs: "first"`，下一击填相同的 `weaponOf` 和 `weapon: "first.weaponCardId"` 可锁定同一实例，单独选择目标。持有者离场、武器不可用或没有合法目标时跳过该击。

`extraAttack` 在 `figure.defeated` 时点可用 `attackFrom: "defeat.figure"` 借用事件棋子击败前单位面的攻击类型和骰池，包含该面声明的选骰规则。此时省略 `weapon`，按借用类型的默认距离规则判定合法目标。将借用攻击放在付费效果的第一个顶层操作，服务器会先检查借用骰池、可攻击的棋子和合法目标，三项都具备才询问或扣除费用。`surges` 只用于这次子攻击，省略时沿用攻击棋子本来会用的电能力。

`extraAttack` 可填 `attackFrom: "target"`，并用 `target` 选一枚在场棋子。服务器按每枚候选棋子当前单位面的攻击类型和基础骰池分别检查合法性。没有攻击骰池的棋子不列入候选。所选棋子同时是本次攻击的目标。借用内容包含选骰规则，攻击仍由 `attacker` 发起。此写法省略 `attack` 和 `weapon`。作为付费效果的首个顶层操作时，无合法候选就不提供发动或收取费用。

用 `storeAs` 保存子攻击战果，当前效果后续步骤可读取 `<前缀>.hit`、`<前缀>.netDamage`、`<前缀>.damageSuffered`、`<前缀>.defeated`、`<前缀>.target`、`<前缀>.targetCell`、`<前缀>.weaponCardId`、`<前缀>.chosenDice` 和 `<前缀>.performed`。`target` 是本次攻击在结算时的目标实例编号。`targetCell` 是本次攻击指定的目标格，目标移动、离场或攻击未命中时也保留。可用它作为后续范围筛选的 `anchor`。`weaponCardId` 是实际选用的武器牌实例编号，未命中也会保存。跳过攻击、没有对应战果或来源座位看不到战果时，目标、目标格和武器读到 `null`，其余战果字段分别读到 false 或 0。

后续 `extraAttack` 可以用 `target: { kind: "context", selector: "first.target" }` 攻击同一对象。目标已离场或当前攻击不合法时跳过。需要选其他目标时，省略 `target` 并填 `excludeTargetRef: "first.target"`，由攻击方从剩余的合法普通攻击候选中选。若要改用另一件武器，可填 `excludeWeaponRef: "first.weaponCardId"`，排除前一次实际选择的武器牌实例。若显式填写 `target` 筛选条件，在筛选内用 `excludeRef`。排除引用为空时保留候选。

`excludeTargetRefs` 可列出多个目标引用，如 `["first.target", "second.target"]`。普通攻击候选会排除其中每个实际目标。也可沿用单个 `excludeTargetRef`。

`performed` 表示有可见的实际攻击目标。跳过攻击或战果不可见时为 false，攻击失手仍可为 true。后续可选攻击可用这个值决定是否继续。

`chosenDice` 保存子攻击在基本骰选择中选出的骰定义编号列表。跳过、没有选骰记录或战果不可见时读到空列表。用于连续攻击时，可用 `excludeDiceRefs: ["first.chosenDice", "second.chosenDice"]` 从当前临时攻击的 `attack.diceChoice.limits` 排除已选过的骰种。剩余骰种无法满足选择数量时跳过这次攻击。

`attack` 可提供临时攻击类型、骰池及其选骰规则，须省略 `weapon`、`attackType` 和 `attackFrom`。有合法候选后可按 `optional: true` 询问攻击棋子的所属座位。整批共用撤销记录，子攻击本身不另扣行动。需要在当前攻击完成后另发插入行动待选时用 `insertAction`。

双方收到的 `action.choice.rollId` 指向正在结算且各自可见的攻击骰。选项内容仅发给选择方。如果该攻击还未掷骰，该字段省略。子攻击结束后，新的原攻击待选可能指向一张更早的骰卡。

正面朝上且可用的场上牌可用 `source.kind: "card"`、`mode: "activated"` 和 `timing: ["attack.declare"]` 配置宣告时的主动效果。条件成立后，服务器在掷骰前向牌的所属方发出 `kind: "effect"` 待选。用 `choice.resolve` 提交服务器给的选项。确认后才支付费用、执行包括横置在内的操作。选 `@skip` 继续攻击。`attack.attacker.seat` 与 `attack.seat` 都指攻击方。卡牌操作的 `card: "self"` 指这张牌的实例。手动效果和电费用沿用各自的结算入口。

用 `removeDie.choose` 让效果所属座位逐颗选择要移除的骰，最多选择 `count` 颗。防御骰可在 `attack.declare`、`attack.powerMarker` 或 `attack.dicePool` 选，攻击骰在 `attack.dicePool` 选。`selector` 可按骰子编号筛选。`optional` 可以提前结束并保留已经选中的移除。`required` 会继续选到指定颗数或候选耗尽。候选已应用前序骰池改动。对应时点可用 `compare` 读取 `attack.dicePool.attack` 或 `attack.dicePool.defense` 判断当前颗数。在引用末尾加 `.<骰子编号>` 可只统计该编号的骰子，例如 `attack.dicePool.attack.strike`。统计包含之前已经结算的加骰、移骰和换骰，池中没有该编号时返回 0。需要自愿付费移骰时，可先检查骰池非空，再用 `cost.optional` 和 `choose: "required"`。

每次确认花费都会触发 `attack.surgeSpend`，接着触发 `attack.surgeResolve`。电待选会列出费用为 `surge` 的当前攻击者效果。必选对象没有合法候选时不列出该项，包括先横置再选棋子、选组部署、必选牌区横置或重置等。首项、余单和旧待选续答都要复核。逐项续问或余单失效重问时，新满足条件的能力接在已有编号后，原编号保留。传空数组或余单全部执行完毕时不追加问题。每项每击可买一次，结构化效果和单位旧的 `surges` 共用一次攻击的电预算。用 `attack.surgeCost` 读取本次花费。`attack.cleaveCandidates` 提供主目标以外、按该攻击类型可合法指定的棋子候选。副目标依顺劈规则承受指定伤害，不再以本次攻击的精度值检查射程。

只花电的主动效果可单独设置 `timing: ["attack.surgeAfter"]`。在这个时点可填 `cost.repeatable: true`，同一次攻击中只要电足够就能反复购买该项，每次都要付费。其他能力的购买上限不变。按普通电规则选择并一次支付。攻击伤害、状态和 `attack.after` 响应结算后，按购买顺序执行，每次购买各执行一次。继续使用 `attack.surgeCost` 和攻击结果引用。效果的 `conditions` 用于购买和执行资格，依赖结算结果的分支写在操作的 `if` 中。需要在激活外当场花掉移动点时，用 `extraMovement` 的 `immediateOutsideActivation: true`。

场上牌的无费用手动提醒（`fallback: "manual"`）可设 `source.allowExhausted: true`，表示该能力不要求横置这张牌。省略时横置后不提醒。停用或本任务已耗用的牌仍不提醒，提醒只发给对应座位。

付电的场上牌效果（包括攻击结算后的 `attack.surgeAfter`）可设 `source.allowExhausted: true`，使该效果在来源牌横置时仍可购买和结算。停用或本任务已耗用的牌仍不会提供该效果。只在横置时提供该选项的效果可加 `cardState` 条件检查来源牌的 `exhausted` 状态。

`deployWithSurge` 只能在当前攻击的花电时点执行。它沿用状态阶段的部署或增援资格、部署区和自动落点规则，部署组须由效果或 `choose` 提供。单位费用从本次攻击剩余电扣除，已支付的电能力费用计入该费用，威胁计数器不变。部署放置整组，增援放置一枚棋子。设 `chooseDeploymentPoint: true` 时，从可以完成落位的启用部署点向指挥官方发出格子待选。`choice.resolve` 提交选项 ID，服务器从所选点按距离摆放棋子。只有一个合法点时直接用该点。

在电花费或结算窗口选组时，`TargetSpec.surgeDeployment: "deploy"` 搭配 `objectKind: "deploymentGroup"` 和 `deploymentState: "open"`，筛出指挥官方当前付得起且能自动落位的开放组。`surgeDeployment: "reinforce"` 搭配 `deploymentState: "deployed"`，筛出当前付得起且能自动增援的在场组。启用部署点选择时，分别用 `deployAtPoint` 和 `reinforceAtPoint` 筛出至少有一个合法点的组。筛选与提交用同一费用和落点校验。

`attack.attacker.groupId` 和 `attack.target.groupId` 引用效果座位可见的攻击者和目标棋子所属部署组，可用作 `markerCount.ref` 或 `objectKind: "deploymentGroup"` 的上下文选择器。物件目标没有部署组。

效果可以用 `attack.attacker`、`attack.target`、`attack.targetKind`、`attack.targetCell`、`attack.seat`、`attack.attacker.owner`、`attack.target.owner`、`attack.distance`、`attack.weaponType` 读取本次攻击。`attack.attacker.owner` 和棋子目标的 `attack.target.owner` 是双方座位 ID。攻击物件时没有 `attack.target.owner`。`attack.target.unitDefId` 是目标棋子的单位编号，用来写“除某个单位以外”，例如 `{"type":"not","not":{"type":"compare","ref":"attack.target.unitDefId","operator":"eq","value":"infantry"}}`。攻击物件时同样没有。 `attack.attacker.faction` 读取攻击者单位定义的 `faction`，适用于目标预检和正式攻击窗口。单位没有配置阵营时，该引用缺失。主目标实际承受伤害后，电附带的状态在伤害和击败结算后、`attack.after` 效果前施加。结构化爆炸和顺劈在主目标承伤后结算。爆炸按指定中心和半径查找对象。 `attack.after` 提供 `attack.hit`、`attack.netDamage`、`attack.damageSuffered` 和棋子目标的 `attack.defeated`。棋子实际承受的伤害封顶于其剩余生命，超出的部分只记在 `attack.netDamage`，`attack.damageSuffered` 记实际承受量。如果宣告或掷骰前的效果让目标棋子离场，先处理击败替代和离场，再结束本次攻击。服务器跳过剩余的攻防掷骰流程，直接触发 `attack.after`，此时 `attack.hit` 为 false，`attack.netDamage` 和 `attack.damageSuffered` 为 0。攻击待选与攻击后钩子处理完才触发 `action.after`。整批撤销会退回攻击结果及宣告消耗的行动。

从目标预检到结算，`attack.weaponType` 始终表示这次攻击的类型。`attack.printedWeaponType` 表示所用武器牌原有的攻击类型，没用武器牌时为空。`attack.unitAttackType` 只看攻击者当前单位面的攻击类型，没有骰池和选骰规则时为空。临时改变攻击类型不会改变后两项。`attack.targetHasMelee` 和 `attack.targetHasRanged` 计入目标携带的武器，忽略空骰池的占位类型。

`attack.sourceEffect` 读取发起本次攻击的效果定义编号。通过 `extraAttack` 或 `insertAction` 发起的攻击，从候选预检到结算都使用同一个编号。普通攻击的值为 JSON `null`。同一效果发起多次攻击时，每次攻击都使用该效果编号，可再按 `attack.weaponType` 筛选。嵌套攻击读取各自的来源。

在 `attack.roll` 使用 `rerollDie` 时，`choose` 让效果所属座位逐颗选择攻击骰或防御骰，最多选 `count` 颗。同一效果选齐或提前结束选择后，服务器才一起重掷，选择期间保留原骰面。`pool: "attackOrDefense"` 会把两个骰池合并为同一个待选，必须同时提供 `choose`。`selector` 仍可按骰子编号筛选。只提供本次攻击中尚未重掷的骰。`optional` 可以随时结束重掷。`oneOrMore` 至少选择一颗后才可提前结束。换骰、指定骰面和提前结束都算独立选项。符合唯一公开选项规则时，直接选定剩下的必选骰。省略 `choose` 时按骰池顺序重掷相符的骰。

在 `attack.roll` 重掷攻击骰并指定 `choose` 时，可用 `countAttribute`（属性名）和 `attributeOwner`（唯一棋子的 TargetSpec）代替 `count`。按该棋子当前面的属性骰数计次，`excludeDie` 可排除指定骰种。没有唯一对象或可计骰时跳过。

公开场上牌的 `canSetAttackRerollFace: true` 在己方棋子的攻击骰重掷待选中，允许该方横置这张牌，把所选骰改为另一面。此选项使用原有重掷次数，不单独提供重掷。普通重掷和效果选骰都适用。多骰时先横置，选齐后统一改骰，已改的骰视为重掷过。横置、停用和任务耗用的牌不提供此选项。

单位的 `canReplaceRerollDie: true` 允许在攻防重掷待选时，把本方参战棋子自己的骰换为同一骰池的另一种骰。选项保留原骰，并提供各替换骰选项。选齐后统一掷骰，新骰直接占用该位置的重掷次数。客户端照常回传选项 ID。

`rerollDie` 在 `attack.roll` 同时填写 `choose` 时也可填 `chooseSeat`，取值同显式选项待选。重掷须对该座位可见。攻击方可用主动效果确认是否发动，再用 `choose: "required"` 让防守棋子的所属座位选一颗防御骰。

`rerollDie` 在 `attack.roll` 可填 `recordFlag`。至少实际重掷一颗骰时登记该键，沿用 `recordAttackFlag` 的来源作用域。跳过待选或没有合格骰时，跳过登记。即使另一座位选择骰子，后续攻击窗口仍可由原效果来源通过 `attack.flag.<键>` 读取标记。

`attack.roll` 的重掷在当前效果完成后结算。下一项效果用 `compare` 读取 `attack.rerollable.attack` 或 `attack.rerollable.defense`，得到前序效果处理后该骰池尚可重掷的颗数。在引用末尾加 `.die.<骰子编号>` 时只计符合该编号的骰子，和 `rerollDie.selector` 的候选一致。需要自愿付费重掷时，先检查对应颗数大于 0，再用 `cost.optional` 和 `choose: "required"`。

在 `attack.roll` 重掷攻击骰时可填 `attackIcons`，只保留当前骰面伤害与电图标总数正好等于该值的骰。精度单独计算。用 `attack.rerollable.attack.attackIcons.<数量>` 读取符合该图标数且仍可重掷的骰子颗数，再决定是否询问发动或付款。

在 `attack.roll` 用 `chooseDieFace` 选择一颗攻击骰并指定骰面。指定结果算作该骰已重掷，后续重掷窗口不会再次提供它。在 `attack.beforeSurges` 用 `chooseDieFace` 翻转一颗攻击骰，可用 `attackIcons` 筛选当前骰面，已重掷的骰也能翻。效果所属座位选择一颗骰，再从它的其他面中选一面。选定后按新骰面结算，保留该骰的重掷记录。需要允许跳过时填 `choose: "optional"`。省略 `choose` 时有候选就选一颗。

在 `attack.roll`、`attack.beforeSurges`、`defense.resolve` 和 `attack.resolve` 中，`attack.blankDice.attack`、`attack.blankDice.defense` 分别提供当前攻击骰和防御骰的空白面颗数。骰面的伤害、电、精度、格挡、抗电和大防御均为 0 时计为空白。重掷取最新骰面，汇总修正不改变这个计数。需要在花电前增加抗电时，用 `attack.beforeSurges`、`compare` 和 `modifyRoll`。`attack.targetHasRanged` 对远程攻击类型使用与近战相同的判断。`attack.targetHasMelee` 在目标为棋子时表示其当前单位面攻击类型或所携带武器中是否有近战攻击，目标为其他物件时为 false。
攻击掷骰、花电之前、防御结算和攻击结算时，可用 `attack.defenseDie.<骰子定义编号>.<图标>` 读取指定防御骰的图标总数。图标可用 `accuracy`、`damage`、`surge`、`block`、`evade` 或 `dodge`。同编号的骰子合计，按重掷后的骰面读取。未掷出该骰时返回 0。汇总修正不会改动骰面图标。

`attack.beforeSurges` 在首次重掷流程全部结束后触发，每次自动攻击触发一次。`attack.result.accuracy`、`attack.result.damage`、`attack.result.surge`、`attack.result.block`、`attack.result.evade`、`attack.result.dodge` 分别读取当前各图标总数。数值包含当前骰面、状态和已生效的结果修正，最低为 0。格挡、抗电和伤害按各自图标读取。

`attack.rolled.attack.<图标>` 和 `attack.rolled.defense.<图标>` 在 `attack.beforeSurges`、`attack.surgeSpend` 和 `attack.surgeResolve` 按骰池统计重掷后的当前骰面。图标名同上。只计骰面上的图标，排除强化、状态、固定修正和结果转换。`attack.surgeAfter` 在列出可购买效果时也可读取这些引用。攻击结算后执行已购买的效果时，读取购买时保存的数值，失手时也可读取。

在该时点执行的 `modifyRoll` 和 `convertRoll` 即时生效，后续条件和数值引用读取更新后的结果。可以先用 `compare` 检查图标数量，再提供 `choose` 或可选发动。检查某一骰池可转换的数量时，用 `attack.result.attack.<图标>` 或 `attack.result.defense.<图标>`。数量采用与 `convertRoll` 相同的骰池归属规则。该时点处理完后按新结果计算可花的电。

`lockAttackResults` 保留原骰和骰面，修改汇总后锁住本次结果。后续重掷、翻面、加减或转换图标和穿透修正不再影响本次攻击。电能力的伤害、精度和穿透修正同样不生效。只剩这些修正的电能力不会列为选项。

### 攻击汇总规则

`attack.roll` 的结果里服务器算好 `tally`：

- 各符号分别求和：攻击骰的 `damage surge accuracy`，防御骰的 `block evade dodge`，再加上 `roll.modify` 的修正。
- `netSurge = max(0, surge - evade) - surgeSpent`
- `netBlock = max(0, block - pierce)`
- `netDamage = max(0, damage - netBlock)`
- `hit`：有 `dodge` → false；远程攻击且 `accuracy < distance` → false；距离未知 → null；否则 true。
- `attack.apply` 只在 `hit` 不为 false 时把 `netDamage` 加到目标的 `damage` 上。标记物和门的攻击见第 12 节。

## 8. TableView

整组逐枚放置的效果待选也提供 `placement.selectedCells`，按选择顺序列出本组已选格子。

`undoPoints` 从新到旧列出本席可撤的最多 50 步。页面按 `seq` 找本席日志，缺少日志时只显示步号。不可见的步骤不带 `seat`。保密开场只列本席连续操作。旁观、已结算或无可撤步骤时给空数组。撤回时恢复目标操作前的桌面和待选。旧页面仍可只用 `undoTarget`。

`undoTarget` 向已入座且可以撤销的玩家提供当前撤销栈顶。用 `batchId` 和恢复点的 `seq` 匹配本席日志，并用 `seat` 判断这一步由谁发起。私有操作和缺少座位记录的旧操作只提供确认用的 `id`。缺少对应日志时显示通用的整步回退。确认时用 `undoTarget.id` 作为 `undoTargetId`，并传预览时的桌面 `seq`。

```ts
type Seat = "p1" | "p2";
type DeploymentOption = {
  groupId: string; unitDefId: string; kind: "deploy" | "reinforce"; resource: "threat" | "surge";
  onMap: number; total: number; regionId?: string;
  cost?: number; baseCost?: number; actualCost?: number; shortfall?: number; costPending?: true; prepaid?: number;
  reasonCode?: "full" | "shortfall" | "noSpace" | "limit" | "restricted"; reason?: string;
};
type TableView = {
  roomId: string; code: string; name: string;
  mode: "skirmish" | "campaign"; packageId: string; scenarioId: string;
  viewOrder: number; // 当前连接的完整视图顺序，重连后重新计数
  seq: number; round: number; initiative: Seat; phase: "activation" | "status" | "resolution" | "ended";
  statusStarting?: true;                 // 战役状态阶段开始的待选尚未结清，仅供显示
  threatPerRound?: number;               // 按当前局面进入状态阶段会增加的威胁，能确定为零时发 0
  statusEnding?: true;                   // 战役已确认部署和增援完成，仍在结算本轮，仅供显示
  you: Seat | null;                       // 这个连接坐的座位
  seats: Record<Seat, { label: string; playerId: string | null; nickname: string | null; connected: boolean }>;
  map: MapDef;                            // 第 2 节；门的 open 是当前状态
  movementLinks?: { seat?: "p1" | "p2", from: { x: number; y: number }, to: { x: number; y: number } }[];
  activationTurn: Seat | null;
  activation?: { groupId: string; seat: Seat; figureId: string | null; actionsLeft: number; doneFigureIds: string[] } | null;
  pendingDefeat?: { figureId: string };
  statusDeployment?: {  // 战役状态阶段或剧本部署窗口的 p1
    deployableGroupIds: string[]; reinforceableGroupIds: string[];
    candidates: DeploymentOption[]; unavailable: DeploymentOption[];
  };
  action: ActionContext;                    // 当前阶段、轮到谁和可做的事
  undoRequest?: { requestId: string; requester: Seat; targetId: string; summary: string; steps: number; seq: number };
  undoResult?: { requestId: string; status: "accepted" | "declined" | "cancelled" | "expired" };
  undoPoints: { id: string; seq: number; seat?: Seat }[];
  undoTarget?: { id: string; seat?: Seat; batchId?: string; seq?: number };
  groups: { id: string; owner: Seat; unitDefId: string; label: string; displayLabel?: string; activated: boolean;
            activationTokens: number; activationsUsed: number; figureIds: string[]; heroId?: string; attachedTokenCount?: number; setAside?: boolean;
            secretMarkers?: { id?: string; label?: string }[] }[];   // 暗放在组上的标记，一枚一项。对方和旁观者收到空对象
  figures: { id: string; groupId: string; owner: Seat; unitDefId: string; label: string; displayLabel?: string;
             x: number | null; y: number | null; w: number; h: number;
             health?: number; speed?: number; endurance?: number; damage: number; strain: number; conditions: string[];
             flags: Record<string, boolean>; defeated: boolean; evacuated?: true; evacuatedRound?: number;
             markers?: { id: string; label: string; count: number }[] }[];
  tokens: { id: string; defId: string | null; label: string; color: string | null;
            x: number; y: number; faceUp: boolean; owner: Seat | null; kind?: "crate" | "objective";
            markers?: { id: string; label: string; count: number }[];
            carrierFigureId?: string }[];
  doors?: StoryDoor[];                     // 遭遇战场景的门组，剧本桌面仍从 story.doors 读
  tokenPools?: { id: string; name: string; faceUp: string[]; faceDown: number }[];  // 地图旁的随机堆，faceUp 是亮着的标记定义编号，暗面只给枚数
  zones: { id: string; owner: Seat | null; kind: "deck" | "hand" | "discard" | "play";
           name: string; visibility: "none" | "owner" | "all"; count: number; disabled?: boolean;
           cards: { id: string; defId: string | null; faceUp: boolean; exhausted: boolean; supply?: true;
                    exhaustedForTask?: true; fallback?: "manual"; disabled?: boolean; attachedToGroupId?: string;
                    supplyAttachment?: true;
                    markers?: { id: string; label: string; count: number }[] }[] }[];
  trackers: { id: string; name: string; owner: Seat | null; value: number }[];
  rolls: Roll[];                           // 最近 20 次
  log: {                                 // 最近 200 条
    seq: number; batchId?: string; at: string; seat: Seat | null; text: string; undone: boolean; movement?: Movement;
    kind?: "attack.result" | "attack.primary" | "check.result" | "undo" | "activation.reselect" | "round.start" | "round.status"
         | "story.trigger" | "agenda.reveal" | "score.tie";
    rollId?: string; undoneSeq?: number; undoneToSeq?: number; order?: number; summary?: string;
    changes?: ({
      kind: "damage" | "heal" | "strain" | "condition.add" | "condition.remove" | "defeat" | "wound"
          | "deploy" | "reinforce" | "token.remove" | "token.destroy" | "door.open" | "door.destroy" | "interact" | "supply"
          | "reveal" | "actionTurn" | "ruling";
      cardId?: string; used?: boolean; revealed?: string[];
      revealId?: string; destination?: "top" | "bottom" | "discard" | "shuffle" | "hand" | "stay";
      event?: "insert" | "additional" | "replace" | "resume" | "end"; from?: TurnView; to?: TurnView;
      subject?: "damage" | "defeat"; reason?: "immune" | "replace" | "redirect" | "defer"
        | "attack" | "blast" | "cleave" | "condition" | "terrain" | "overflow" | "ability" | "rule";
      toResource?: "strain" | "zero"; toTarget?: { kind: string; id: string }; until?: "activationEnd";
      sourceLabel?: string;
      figureId?: string; tokenId?: string; doorId?: string;
      amount?: number; conditionId?: string; sourceFigureId?: string; pathIndex?: number; order?: number;
      hpBefore?: number; hpAfter?: number;
    } | {
      kind: "balance"; seat: Seat; heroId?: string; trackerId?: string; resource: "threat" | "credits" | "xp" | "influence" | "score";
      before: number; after: number; delta: number; sourceLabel?: string; order: number; pathIndex?: number;
    })[];
  }[];
  chat: { at: string; seat: Seat | null; nickname: string; text: string }[];             // 最近 50 条
};
type TurnView = {
  activationId: string | null; seat: Seat; groupId: string; figureId: string | null;
  actionsLeft: number; movementPoints: number; sourceLabel?: string;
};
type ActionContext = {
  suspended?: TurnView[];
  insertedActor?: TurnView;
  phase: "setup" | "activation" | "status" | "resolution" | "ended";
  activeSeat: Seat | null;
  activationId: string | null;
  groupId: string | null;
  figureId: string | null;
  actionIndex: number;
  baseActions: number;
  actionsLeft: number;
  movementPoints: number;
  strainMoveUses: number;
  strainMoveRemaining: number;
  available: ActionOption[];
  objectiveInteractions?: ObjectiveInteraction[];
  targetDistances?: Record<string, number>; // 当前棋子到公开标记的格距，键为标记实例编号
  waitingFor: Seat | null;
  deploymentWindowSeat?: Seat | null;
  choice?: ChoiceView | null;
  pendingMovement?: Movement;
  notices?: { id: string; text: string }[];
};
type MovementCost = { cost: number; difficultExtra: number; enemyExtra: number };
type Movement = MovementCost & {
  figureId: string; mode: "move" | "push" | "place";
  path: { x: number | null; y: number | null; w: number; h: number }[];
};
type ObjectiveInteraction = {
  objective: true; wins?: true; enabled: boolean;
  objectiveId: string; seat: Seat; figureId: string; label: string;
  target: { kind: "token" | "figure" | "region" | "door"; id: string };
  distance: number | null;
  shortfalls: {
    kind: "distance" | "unreachable" | "count" | "nearby" | "adjacentEnemy" | "adjacent"
        | "action" | "movement" | "activate" | "activationSpent" | "waiting" | "blocked";
    current: number | null; limit: number | null; missing: number | null;
    regionId: string | null; regionLabel: string | null; seat: Seat | null;
  }[];
};
type ActionOption = {
  objective?: true; wins?: true;
  objectiveTargetIds?: string[]; winningTargetIds?: string[];
  reasonKind?: "range" | "blocked"; // 互动灰显时，range 表示附近没有合适目标，blocked 表示费用、条件或行动受限。最近目标只算本席可见的对象。双面公开的物件翻面后仍写物件名。看不到正面时只写公开种类，没填种类时写“暗面标记”。不要按 reason 原文判断。
  id: string; type: string; label: string; enabled: boolean; reason?: string | null; reselect?: true;
  targetIds?: string[] | null; targetLabels?: Record<string, string>; cellOptions?: [number, number][] | null;
  rotationOptions?: [number, number][];
  rotationCosts?: number[];
  moveLinks?: [number, number, number, number][];
  moveCosts?: MovementCost[]; rotationDetails?: MovementCost[];
  baseCost?: number; description?: string; cost?: string;
};
type ChoiceView = {
  attackAfterMove?: boolean;
  purpose?: "reroll" | "setFace" | "defense" | "removeDie" | "replaceFrom" | "replaceTo";
  waitText?: string; rollId?: string; grantId?: string;
  movingTokenId?: string;
  nextSurgeIds?: string[];
  figureId?: string;   // 这次选择是替哪枚棋子做的，可在图上标出来
  optionCount: number; id?: string; kind?: string; prompt?: string;
  options?: { id: string; label: string; preview?: string; cell?: { x: number; y: number }; w?: number; h?: number; cardId?: string;
              tokenId?: string; dieIndex?: number; dieId?: string; face?: number;
              deployment?: DeploymentOption;
              noEffect?: true; noEffectReason?: string;
              surgeCost?: number; surgeUsesLeft?: number; surgeLabel?: string; surgeOnly?: "accuracy" | "pierce" | "accuracyPierce";
              target?: {kind: string; id: string};
              targetIds?: string[]; // 插入行动里的能力可选棋子
              region?: {id: string; label: string; cells: {x: number; y: number}[]; actionLabel?: string; movementPointCost?: number};
              maxDamage?: number;
              blastTargets?: { kind: "figure" | "door" | "token"; id: string }[];
              cleaveTargets?: { kind: "figure" | "door" | "token"; id: string }[];
              moveCost?: MovementCost; source?: ChoiceSource }[];
  source?: ChoiceSource;
  placement?: { figureId: string; figureLabel: string; index: number; total: number;
                selectedCells: { x: number; y: number }[] };
};
// 仅棋子来源有能力名时给 ability。label 仍是棋子名（含编号）。来源对本席不可见时整个 source 省略。
type ChoiceSource = { kind: "card" | "unit" | "condition" | "mission"; id: string; label: string; ability?: string };
type Roll = {
  id: string; seq: number; seat: Seat; kind: "free" | "attack" | "test"; label: string | null;
  attackerFigureId: string | null; targetFigureId: string | null;
  weaponCardId?: string; // 自动攻击选定或手动指定的武器牌实例。手动未指定时仅有一件可用武器才记录。
  automatic?: boolean; targetCell?: { x: number; y: number }; seed?: string;
  targetLabel?: string; targetMultiCell?: boolean;
  // 自动攻击的 los 表示宣告时的视线。区域免查视线时，隔墙为 false，仍可攻击。旧快照缺记录按 true。
  measure: { distance: number | null; los: boolean; ranged: boolean } | null;
  dice: { dieId: string; pool: "attack" | "defense" | "free" | "test"; face: number; rerolled: boolean; rerollCount: 0 | 1 }[];
  modifiers: { damage: number; surge: number; accuracy: number; block: number; evade: number; pierce: number; surgeSpent: number; notes: string[]; dodge?: number };
  steps?: AttackSteps;
  estimate?: NonNullable<Roll["tally"]>;
  tally: { damage: number; surge: number; accuracy: number; block: number; evade: number; dodge: number;
           netSurge: number; netDamage: number; hit: boolean | null } | null;
  test?: { ruleId: string; required: number; rolled: number; penalty?: number; automaticSuccesses?: 0 | 1;
           priorRetained?: number; successModifier?: number; total: number; retained: number; passed: boolean };
  attackDetails?: string[];
  damageSuffered?: number;
  missReason?: "effect";
  requiredAccuracy?: number;
  applied: boolean;
};
```

花电待选的 `options[].label` 只写花费和效果。`options[].preview` 可选，按当前骰面和修正估算选中这一项后的命中、伤害和电收支。内容效果在单个电时点直接执行固定数值的 `modifyRoll` 或 `pierce` 时，这些修正也计入估算。需要选择、额外支付或执行其他操作的内容效果可以省略估算。最终以结算日志为准。「结束花费」没有估算。旧房间可能保留先前生成的待选文字。

`Roll.attackDetails` 是自动攻击的中文结算明细，跟随该掷骰记录的可见范围。关掉电选择后，电明细沿用花费时的骰面和修正。攻击完成后，最后一行是主目标实际受到的伤害。旧记录可以没有该字段。房间日志同时保留初掷和重掷的骰面效果以及最终明细。

自动攻击完成时，`Roll.damageSuffered` 记录主目标实际承受的伤害，包括 0。`tally.netDamage` 记录伤害替代和生命上限生效前的净伤害。旧记录可能缺少 `damageSuffered`。因效果失手的攻击在 `missReason` 返回 `"effect"`，骰卡可显示「未命中：效果使攻击失手」。

效果固定或提高本次命中精度门槛时，`Roll.requiredAccuracy` 返回结算使用的门槛。骰卡可用该值减 `tally.accuracy` 计算差额，实际距离仍读 `measure.distance`。界面上 `accuracy` 写作“距离”，目标有多远写“相距几格”。

`Roll.automatic` 标出自动攻击。`targetCell` 是本次使用的格坐标。`seed` 仅供识别旧记录，新视图不再发送。房间按用途和骰种分别记住下一颗的顺序。撤销同时还原顺序和牌堆，换目标或同色武器不改变点数，散骰、检定、先手不消耗攻防序列。两席和旁观都收不到随机密钥和序号。旧的骰子记录会从 `rerolled` 得出 `rerollCount`。

区域互动的检定在 `rolls[].targetLabel` 记录当时公开的区域显示名，优先中文。未揭示的隐藏区域不提供互动，检定记录仍只对原本可见的座位返回。

自动攻击和手动攻击在掷骰时把目标显示名记入 `rolls[].targetLabel`，按原有可见范围返回整条记录。暗面标记只写“暗面标记”。棋子或物件占多个不同格时，`targetMultiCell` 为 true，即使当时只有一格可以瞄准。门占边，省略该字段。目标移除或读档后仍保留这些信息和瞄准格 `targetCell`。旧记录可缺这两个字段，前端沿用原有显示逻辑。

检定记录的 `test.rolled` 是骰面取得的成功数。固定检定的 `dice` 为空，`test.rolled` 为 0，固定成功数放在 `test.automaticSuccesses`，包括 0。互动检定的 `test.priorRetained` 是本次计入的上次累计，`test.successModifier` 是效果修正的净值，可正可负。结算后的 `test.total` 按 `max(0, max(0, rolled + automaticSuccesses - penalty) + priorRetained + successModifier)` 计算。公式中缺省的数值按 0 计算。`test.retained` 是本次失败后留给下次的累计。通过或规则关闭累计时为 0。旧记录可能缺少这两个新增字段，显示旧记录时以保存的 `total` 为准。

移动途中停下等人选择时，`action.pendingMovement` 给出从起点到当前位置的累计路线，形状同战报的 `movement`。每次停下都包含之前走过的格子和已花的点数，不含下一格。尚未迈步、已结束、撤销回移动前，或本席看不到起点或棋子时省略。等待席不需要看到待选内容也能看到公开路线。这份提示不另记战报，不重复扣点。

按 `viewOrder` 收更新。同一 `seq`、同一 `figureId` 和 `mode` 下，若已演的路线是新路线的开头（逐步比较 x、y、w、h），只演新增的步子。走完时同样对照该步新出现的战报 `movement`，它仍是完整路线。撤销或换步清掉旧进度。首次打开或重连从当前棋子位置开始，把收到的已走部分视作已演。

私有战报中本席看得见的扣血、恢复、疲劳、状态、负伤、击败和公开物件损毁或移除，合到同批公开的剧情触发行。没有可挂的行时，每批最多补一行“任务效果生效”或“效果生效”。不附私有来源。公开可数的牌堆抽到同席手牌时，只向其他人报起点、去向和张数。结算归还未用的公开补给，在结算行逐张记从英雄牌区到补给堆的 `cardMove`，重建整副牌堆不另记。

同一 `batchId` 内，把每个 `changes[].order` 和带 `movement` 或 `rollId` 的条目自身的 `order` 放在一起，按升序播放。按发生时刻取号，续答沿用同一批，路线从迈出第一步算起。掷骰、主目标扣血和攻击结论可以指向同一张骰卡，按 `rollId` 识别同一次掷骰。每次投影先过滤，再把本席可见的序号从 1 连续排起。序号只用于这份视图内排序，旧记录缺号时沿用战报顺序。

折叠战报时，`summary` 是本席能看到的结果短句。非空时保留原来源，正文显示这句。空串表示结果另有明细或当前没有公开结果，折叠时略过。规则待选只用双方可见的实际结果写摘要，例如本次花电买了什么。选部署位置期间不提前公开落点。缺省时沿用原来的 `text` 显示规则，旧档不补算。展开一律显示原文。摘要不参与播放、排序和撤销判断。

`kind: "balance"` 每次入账一项，含 `seat, resource, before, after, delta, order`。个人经验另带 `heroId`，桌面计数器带 `trackerId`，额外计分与可花的胜利分分开。公开事件的公开收支双方都能看到数字。来源私有时只向可见席发送 `sourceLabel`。私有账户或私有事件仍按原受众过滤整笔。按实际先后播，净零也保留每笔。封顶只显示实收，`delta = after - before`，可为 0。预览、未领的奖励和私下不可见的账目都不播。缺字段时只看原记录和当前值。

手动修正棋子、门和物件时，`damage`、`heal` 可带 `hpBefore, hpAfter`，表示该面修正前后的剩余生命，最低为 0。不能公开生命时省略。输入的 `damage` 仍是伤害增减量。整次修正无变化（如满血再加）返回 `{ok:false, code:"noChange", error}`，不推进步号、不生成战报和撤销点。疲劳按已受量显示。

生命写结算时剩余的点数，如「步兵受4伤害，生命6→2」「步兵恢复2伤害，生命2→4」。同次修正按顺序连写，如「本次攻击距离+2，伤害+1」。攻击结论如「步兵攻击护卫，命中，伤害3，挡掉1，实受2，生命6→4」「步兵攻击护卫，未命中，距离差1」。双方都能数到的手牌和公开弃牌只报张数，如「红方抽了2张指令牌」。保密转区仍按原受众显示。

战报的 `changes` 列出本条的变化。有对应明细的挂在明细上，其余挂在操作摘要上。摘要仍排在明细前。对象用棋子、标记或门的实例编号。伤害、治疗的 `amount` 是实际点数（正数），疲劳增减带正负号。状态得失给 `conditionId`。先受伤后治疗分两项。仅在有公开来源棋子时给 `sourceFigureId`。途中触发的变化用 `pathIndex` 指明走到第几步，离开起点的第一步为 1。路径仍读 `movement`，骰卡仍读 `rollId`。

对局内实际换区时，`changes[]` 可带 `{ kind: "cardMove", fromZoneId, toZoneId, amount?, cardId?, event?, groupId?, order }`。两端沿用牌区编号，区外持有用 `owned`，移出用 `removed`。`amount` 为张数。能看牌面时逐张给定义号 `cardId`，只看得到牌背时不发牌号，同条连续同向的暗牌合计张数。动作或任一端保密时对无权席和旁观整项省略，按写入时的可见范围过滤后连号。不给实例号、堆内下标和洗后顺序。

同区翻面用 `event: flipUp / flipDown`，附上、拆下用 `attach / detach`，仅公开小组带 `groupId`。洗混只给 `event: shuffle` 和牌区。借牌按实际弃牌区到场上、再回原弃牌区分两项，只有许可或复制效果时不动原牌。顺序按同一 `batchId` 的 `order`。已有 `reveal`、`supply` 展示的同一次移动只补可选的 `fromZoneId`，不要再演一遍。撤销跟随快照，重连不补演，旧记录无这些字段照旧显示。

开箱的 `{ kind: "supply", figureId, cardId, used?, revealed?, order }` 中，`figureId` 是英雄棋子实例编号，`cardId` 是抽到的补给牌定义编号。开出的牌已确定、还要等人选择时，仅开箱席在移除物资箱的原条目上先收到这项，省略 `used` 和 `revealed`。不要把缺省当成入手。答完在原条目上更新，以 `seq + cardId` 认同一次开箱，只补结果，不再翻牌。撤销后忽略已撤销的条目。留在英雄牌区时 `used: false`，当场用掉时 `used: true`。若展示部署手牌，`revealed` 按亮牌顺序给出 `unitDefId`，同一种两张就列两次，空手给 `[]`，未展示时省略。预备区仍按原规则写进文字战报。续答时同一步可能补上开箱结果，按 `order` 播放，先显示开箱再演出换轮。

`reveal` 表示一次公开展示，`cardId` 是牌定义，部署牌用 `revealed` 按展示顺序列单位定义，可重复。按同一 `batchId` 和 `revealId` 更新原项，续答只补去向，不再翻一次。去向可为牌顶、牌底、弃置、洗回、手牌、留在原处。看不到去向或仍在待选时省略，不能猜。开场检索和按标签检索后展示入手只发选中牌的定义与 `hand`，不发实例号。展示后遇到替换抽牌，等选择结束才补去向。另取一张时原牌记 `shuffle`，另取的牌按实际去向单独记。附组或手动公开后留场的议程记 `stay`。附到公开组时原项带 `event: "attach"` 和 `groupId`，有权知道起点的席位见实际区号，其余只见 `owned`。私看不发公开项。开箱仍只播一次 `supply`。非开箱领取补给也等牌选定后才发一条 `cardMove`。未选的牌不发。洗混只向有权知道的席位发 `shuffle`，不发顺序。

`actionTurn` 只在实际交接时记，`from/to` 是当时的行动者。临时接手用 `insert`，同一激活追加行动用 `additional`，换人用 `replace`，交还用 `resume`，没有接手者用 `end`。候选、放弃、无合法选项不算交接。重连按 `action.suspended` 从外到内画暂停者。单次移动或攻击可能保留原激活，这时当前临时行动者读 `action.insertedActor`，其余读 `activation`。宣告前出牌待选已经算接手，正式宣告不重复记。交还时 `from` 取内层结束时的余额。可见来源用 `sourceLabel`，缺失时不补。

`damage.reason?` 说明实际扣血的来路。主攻击为 `attack`，爆炸和顺劈为 `blast`、`cleave`，与骰卡 `steps.others` 里的同名值一致。状态为 `condition`，同时给 `conditionId`。进格或停留触发的地形、地图物件为 `terrain`。疲劳超出耐力改扣生命为 `overflow`，由已知状态引起的优先标状态。单位或牌的能力为 `ability`，任务规则为 `rule`。伤害转移后在实际承受者上保留原来路。手动修正、旧记录、该席看不清来源或不能确定时省略，按普通扣血显示，不从相邻记录推断。

`ruling` 仅说明已触发的裁定。伤害免疫、改零或转疲劳、转移分别为 `damage` 的 `immune/replace/redirect`。转移时原目标用原编号，新目标用 `toTarget`。击败被替代或推迟是 `defeat` 的 `replace/defer`，`activationEnd` 指该棋子激活结束。已扣生命照常显示。`amount` 只表示受裁定影响的点数，实际扣减只按原伤害和疲劳变化播。未命中、格挡或生命封底不推断裁定。旧记录缺字段时沿用原文，跳过已撤销的批次，重连不重播。

流血实际增加的 `strain` 和转成的 `damage` 也可带 `conditionId`，用内容包原编号。只有触发来源唯一且公开才带。行动费用、其他伤害和恢复不借用身上的状态。完全抵消时没有这笔变化。先按 `kind` 判断，只有 `condition.remove` 表示解除。

每席先按战报可见范围过滤，再去掉当时看不到的对象，离场看离场前。没有可见变化就省略数组。旧记录可以缺省。撤销沿用原条目的 `undone`，重连不重复播放。显示最终数值以桌面视图为准。

战报只给部分记录标 `kind`。攻击结论、主目标受伤、检定结论分别是 `attack.result`、`attack.primary`、`check.result`。本席仍能看到对应骰卡时，`rollId` 指向那张卡。插入攻击与原攻击各用自己的编号。`undo` 的 `undoneSeq` 是被撤销的最新步号。多步时另带 `undoneToSeq`，表示往回撤到哪一步，含该步。旧记录和单步只带前者。`activation.reselect` 用 `undoneSeq` 标明被替换的选人步骤。进入新轮、进入状态阶段、剧情触发、议程公开和同分裁决依次是 `round.start`、`round.status`、`story.trigger`、`agenda.reveal`、`score.tie`。

`Roll.steps.targetOutcome` 只在本次攻击的主目标实际负伤、退出或被击败后给能看到这次结果的席位。物件被摧毁也用 `defeated`。只波及别处、取消击败或结果尚未确定时省略。撤销和重连按对应快照显示。旧记录不补字段，缺字段时仍可显示原文。

可见的移动和部署可报实际行列，坐标从 1 开始。指挥方专属的起点名只给指挥方。其他位置用公开区域名描述，没有公开名称时省略。多扇无名门按从上到下、从左到右的顺序指认。剧情调整写实际变化，未公开的互动不展开细节。旧战报不重写。

移动战报的 `movement.path` 从起点开始，按实际顺序列出每步底座左上角和宽高，原地转向也占一步。逐格移动在结束时给完整路线，未走的部分不计。普通、插入和效果移动用 `move`，推动用 `push`，直接放置和手动摆放用 `place`，只列起终点，备战区坐标为空。路径跟随战报可见性，看不到棋子时不发。旧记录可无此字段，撤销后按 `undone` 忽略。

`cost` 是移动点总花费，已含困难地形的 `difficultExtra` 和穿过敌方占格的 `enemyExtra`。不花移动点时三项都是 0。`QueryReach` 返回同一口径。`figure.move` 的 `moveCosts` 和 `rotationDetails` 分别与 `cellOptions` 和 `rotationOptions` 同序。插入移动等按点选落点的待选可带 `moveCost`。

`QueryReach` 的起点省略 `previous`，其余格给出上一步的坐标。`figure.move` 有平移落点时另给 `moveLinks`，每项为 `[x, y, 上一步x, 上一步y]`，含只可路过的格，起点没有连线。大型棋子按底座左上角取格。从目标倒推到起点后反转即可画路线。以当次局面和移动点为准，同价时沿用不指定 `path` 的实际移动选路。转向仍看 `rotationOptions`。

`action.available` 按座位给出当前操作。禁用项带中文 `reason`，候选 `targetIds` 只包含该座位能看到的实例。 互动项的 `targetIds` 按当前棋子能提交的互动筛选，包含可互动的门、标记物、棋子和剧本区域。 入口和部署点标记只用于布置。移动行动项的 `type` 是 `move`，提交 `action.move`。花点移动项的 `type` 是 `figure.move`，`cellOptions` 列出当前移动点能抵达且可停下的格子，坐标为 `[x,y]`。`rotationOptions` 列出当前可一步转向的左上格。`rotationCosts` 按相同下标给出各落点要花的移动点，无转向选项时两者都省略。转向后用棋子的 `w,h` 画底座。英雄可以显式提交 `action.strainMove`。

效果的“发动 / 跳过”待选标题和 `effect.activate` 按钮标签依次取 `hint.textZh`、`hint.text`、效果名和来源名称。

`figure.move` 和插入移动允许巨型棋子停入非巨型棋子的占格。先结算 `figure.beforeDisplacement` 响应，再按可通行路线的最少步数找空位，先推友方再推其他棋子。一个落点直接使用。并列时，该棋子控制方通过 `choice.kind = "figure.massivePush"` 选 `choice.options[].cell`。中立棋子由移动方选。选完后按推离顺序检查 `figure.beforeLeaveSpace`，推离和无法平推时的改放均按实际离开的格子计算。响应后重新核对重叠名单和落点，移除已离场的棋子，保留仍合法的选择，不重复询问已处理的棋子。最后统一搬动，撤销一次恢复响应、原位置和移动点。没有可用落点且未运行响应时拒绝移动。响应已结算但无可用落点时，巨型棋子留在原位并结束本次激活的移动。停入重叠占格后，该棋子在当前激活、回合开始或回合结束时段内不能再移动。其他棋子的移动点不变。

大型棋子优先保持朝向，沿正交路线推到最近空位。没有可达的推移落点时，改为按原底座到新底座的最小格距找合法放置位置，允许换朝向。此时待选的 `cell` 是左上格，选项文字列出全部占格。同一左上格可能有不同朝向，按选项编号提交。

`available` 里的 `effect.activate` 用 `label` 作为按钮文字。单位和牌优先用能力名（`nameZh`、`name`），没有能力名时牌用牌名，单位沿用原提示。本席同时可用的按钮重名时，重名的单位和牌改用各自的整句说明。任务和场景仍用原提示。询问、排序和插入行动的待选不随按钮缩短。

可选的 `description` 给出按钮没写全的说明。单位和牌先用 `hint`，没有或与按钮相同时用正文（`textZh`、`text`）。任务和场景仍用正文。说明为空或与最终按钮文字相同时省略。`cost` 仍单独给出行动、移动点和疲劳费用，例如 `"1 个行动、1 疲劳"`。最终按钮文字已写全费用时省略。

开始激活项的 `targetLabels` 按组编号给出按钮名称。部署组和棋子的 `displayLabel` 在名称需要带组号时给出，否则用 `label`。同一方的公开同名组按桌面组顺序编号，已激活的组也在编号顺序里。未公开组在指挥官方视图排在公开组之后。激活、插入行动及棋子待选提示沿用同一编号。休息项只给战役英雄。可解除状态时，`figure.conditionDiscard` 项的 `targetIds` 列出当前棋子的状态编号。选定状态后用当前 `figureId` 和该 `conditionId` 提交。

剧本部署窗口打开时，双方和旁观者都从 `action.deploymentWindowSeat` 读取部署方，目前为 `p1`。窗口关闭时该字段为 `null`，旧视图可以省略。激活途中开窗也会给出该字段，等待方可用它显示「等对方选择」。窗口可能还有别的方案，等待方不要写成部署。部署方从 `action.available` 读取 `status.deploy` 的候选组和 `status.deployDone`。允许增援的窗口还会给出 `status.reinforce` 及其候选组。两项仅对部署方提供。候选按剩余名额、独特单位限制、当前威胁与费用效果筛选，有能付清费用的选法才列出。预验不消耗费用或次数，手选落点仍由提交时校验。两项都没有候选也能完成部署。窗口另定了基础费用时，这两项各带整数 `baseCost`，对该项的所有候选组都适用，0 表示免费。没有另定时不带这个字段，按单位费用算。窗口内暂停普通行动和主动效果。部署费用提出待选时，先按 `action.choice` 处理，部署方字段仍然保留。

`figures[].endurance` 是英雄当前的实际耐力，按健康或负伤面计算，含物品和属性修正。没有耐力的棋子省略。`action.strainMoveRemaining` 是本席现在能为当前英雄补的移动点数，取本次激活剩余次数和可支付疲劳的较小值。不能换点时给 0，包括等待对方、待选中和禁止移动时。

`actionIndex` 和 `actionsLeft` 分别是当前棋子本次激活已用和剩余的行动数。`baseActions` 是开始激活时适用的基础行动数，包含失去行动能力或任务限制，不含激活中追加的行动。`movementPoints` 是当前棋子可花的移动点。`strainMoveUses` 是当前棋子本次激活已支付疲劳换点的次数。无激活或正在选择下一枚棋子时均为 0。旧存档的移动点和换点次数默认 0。

地图选项优先用 `options[].cell`（从 0 开始的 x、y）定位，无须解析标签。攻击和顺劈选目标时给出首个合法目标格，随后选占格时给出该项对应的格子。移动、逐步选格、落地、放置与标记物选格给出目的格或底座锚点。跳过和没有对应格的选项省略该字段。

`story.event` 选项的动作能确定唯一可见位置时，选择席收到 `cell`。在地标记另带 `tokenId`，移动标记时指移动前的位置。指定携带者、行动者或组内唯一在场棋子时指该棋子，门用门边的可用格。在门边固定放置公开标记并修改同一扇门时，指向标记的落格。固定放置和单格区域直接给格子。部署或放置还需选格时，只标唯一的公开起点，不代表最终落点。多目标、位置不确定或目标对选择席不可见时不标。等待席不收选项。

剧情效果通过 `choose` 的固定选项指定范围中心时，若该中心是选择席可见的在地标记，选项带它的 `cell` 和 `tokenId`。范围内有多少受影响的棋子不影响定位。

无待选时 `choice` 为 null。暂停时 `available` 为空，`activeSeat` 指向选择方。选择方收到实际的 `choice.optionCount`。另一方和旁观者看得到公开选择的数量。以下待选的数量保密，等待方收到 `optionCount: 0`，仍按 `waitingFor` 等待答复。

- 未公开组的名单、减费、部署点、逐枚落点和朝向。普通部署、免费部署、用电部署和剧情部署都按这条处理。组公开后，普通补员选位照常给数量。
- 手牌、从私有牌堆筛牌、按暗牌决定的支付选项、含私有来源的效果排序，以及等待方看不到的效果、剧情或检定。
- 暗放标记、涉及私有标记的互动，以及普通效果选标记、可受伤物件或按标记距离筛选的目标。

选择方另收到待选的 `id`、类别 `kind`、中文 `prompt` 和 `options[]`，每项有 `id` 和中文 `label`。另一方及旁观者使用 `waitingFor` 显示正在等该座位选择。仅支付疲劳的效果确认可在支付选项的 `label` 中显示付款棋子、疲劳变化和耐力上限。目标改向的选项用一基行列显示位置，地图准星取选项的 `cell` 零基坐标。

`choice.source` 写明这次待选从哪来，例如 `{"kind": "card", "id": "card-field-kit", "label": "野战工具包"}`。`kind` 是 `card`（卡）、`unit`（单位）、`condition`（状态）或 `mission`（任务），`id` 是对应的内容编号，任务用剧本编号，`label` 可以直接显示。同一种单位有几枚时，`label` 带编号。各选项来自不同的牌或单位时，写在每项的 `options[].source`，例如先结算哪个效果、打哪张手牌、花电买哪项效果和插入行动里的能力。“跳过”一类选项，还有单位和武器自带的电没有来源。规则本身的询问（选武器、选攻击格、重掷次数等）和升级前存下的待选也没有来源，两个字段都可能省略。

等待方只在来源公开时收到 `choice.source`，提示和选项照旧不发。手牌、秘密议程等未公开的来源省略该字段。

`seats[*].playerId` 在房间列表和桌面里是不可用于入房的公开占位标识，空位为 null。当前座位由 `you` 表示。浏览器本地的 UUID 只用于自己调用 `JoinRoom`。

暗牌的过滤：

- `visibility: "none"`（牌库）：双方都只看到张数，`cards[].defId` 为 null。

公开牌的 `cards[].heroId` 保留其所属英雄 ID。暗牌或不可见牌不会提供该字段。
- `visibility: "owner"`（手牌）：自己看得到 `defId`，对方看到的是 null。
- `visibility: "all"`：都看得到。

任务标记只在携带棋子可见时返回 `carrierFigureId`。牌的 `exhaustedForTask: true` 表示本任务已耗用。只有内容包标为人工处理的效果牌带 `fallback: "manual"`。这两个字段只随该座位可见的牌返回。互动检定的骰卡和结果日志沿用检定方的可见范围。英雄方检定时双方可见，指挥官方的私有检定不发给英雄方。暗面棋子继续按原可见性过滤。

`interact.checkThreat` 在掷骰前预留 `rollId`，之后的骰卡沿用这个编号。`interact.checkStrainReroll` 带当前检定的 `rollId`。仅双方都可见时，等待方收到 `waitText`。旧待选可能没有编号。

`figures[].markers`、`groups[].markers` 和 `zones[].cards[].markers` 每个编号最多一项，数量为正整数。实例上没有标记时省略字段。标记随房间快照、重连和撤销保存。牌换区或组部署时沿用原实例的标记。棋子被击败并移出地图时清除标记。暗牌和未公开组的标记明细只发给能看到对应实例的座位。

部署组默认有 1 个激活标记，已用 0 个。`activated` 等于 `activationsUsed >= activationTokens`。只有旧布尔值的快照按原标记恢复已用次数。手动改动用完当前组的标记或移除当前组时，清空当前激活。`activation.*` 和组操作都能撤销。

剧本部署组投影的 `attachedTokenCount` 是本席能看见的挂标数量。零枚时省略。挂标离开地图，继续随房间快照保存。

剧本设置激活替换后，行动候选列出原组，原组即使暂未上场也可激活。替代组必须有可行动棋子，并从常规激活候选中移除。一次替代激活只消耗原组的标记。`activation.groupId` 是原组，存在 `activation.actingGroupId` 时由该组的棋子实际行动。激活中解除替换只影响后续的激活。本次激活仍使用记下的行动组，并按正常规则结束。替换不可串联，同一个组不能代替多个组。正在激活、参与攻击或处于激活替换关系的部署组须先结束相关流程或解除替换，再改变控制方。

刚选好行动单位且没动过时，只有本席的 `action.available` 会标出 `reselect: true`。其他组用 `activation.start`，组内用 `activation.figure`。按当前桌面 `seq` 提交。组内选下一枚之后只能重选本组尚未行动的棋子。选人时仅复位个人牌可以重选，触发效果、掷骰、抽牌、展示、付费或出现待选后不能重选。换人成功直接替换原步骤，撤销一次回到选人之前。若想主动放弃当前棋子的行动，先发 `activation.end`。

`figureId` 指向正在行动的棋子。`doneFigureIds` 按结束激活的顺序记录棋子。组内逐枚激活，每枚开始时有 2 个行动和 0 移动点。等待选择下一枚时 `figureId` 为 null，从 `action.available` 中 `activation.figure` 的 `targetIds` 取候选。旧快照载入时使用原有剩余行动，并选择组里第一枚可行动的棋子补上缺失的 `figureId`。

`groups[].sharedActivationWith` 记录同伴可随哪些单位定义激活。`activation.companionFigureIds` 记录组开始时登记的共享同伴棋子编号。首枚、下一枚的服务器候选都可能属于其他部署组。待选期间可结合 `companionFigureIds`、当前在场棋子和 `doneFigureIds` 显示尚未行动的同伴。

每轮激活阶段优先由先手方开始。组须已公开、有可用的激活标记，且至少有一枚在地图上、未击败且未退出任务的棋子。战役英雄须等其他能激活的英雄完成第一次激活，才能使用额外标记。预备组部署后才参与轮转。

当前棋子的两次行动结算且移动点用完后，如果已经没有别的事可做，自动结束该棋子的激活。行动用完后，可以继续花已有的移动点、付疲劳换移动点（`action.strainMove`）、使用不花行动的能力（`effect.activate`）或免费互动。只要还有其中一项可用，就由本方提交 `activation.end` 结束。只剩秘密议程可用时照常自动结束，免得对方猜到暗牌。当前棋子被击败、负伤或退出时立即结束它的激活。结束钩子完成后，如果组内还有可激活的棋子，由本方选下一枚。全组结束后优先交给对方。对方无组可激活时由本方继续。双方都用完后进入状态阶段。`activationTurn` 在状态阶段和任务结束后为 null。旧存档没有交棒记录时，从当前先手方找起。

手动攻击的 `attack.roll` 在激活内扣行动并触发 `action.after`。后续 `roll.reroll`、`roll.modify` 和 `attack.apply` 各自是独立操作，不再扣行动或触发流血。每次撤销只退回最近一批。撤销到掷骰时才退回行动和该次行动结束效果。自动攻击的 `choice.resolve` 续接原宣告批次，整批撤销。

激活内 `attack.declare`、`attack.roll`、`interact`、`token.interact`、`token.claimSupply`、`token.pickup`、带 `figureId` 的 `door.toggle` 和 `figure.rest` 各花 1 个行动。`attack.apply` 等攻击后续步骤沿用已扣的行动。互动待选沿用已扣的行动，完成互动和 `interact.after` 后再跑 `action.after`。自动结算房间中，没人行动时提交 `token.interact` 或 `token.claimSupply` 会被拒绝，提示“先让一个单位行动”。包括增援阶段和组内尚未选人时。自由桌面、手动修正和激活外手动攻击掷骰沿用原规则。眩晕禁止攻击和主动离格。

遭遇战完成布置后，两组激活之间，本方轮到且待激活部署卡少于对方时，`action.available` 提供 `activation.pass`。按在场的常规组数比较，不计同伴。指定下次激活组不改变组数。手动修正仍可用 `activation.passTurn` 并写明理由。

`figures[].health` 是应用英雄补偿及负伤面后的棋子生命上限。缺省读取当前面的 `health`。剩余生命按上限扣除 `damage` 计算。

`figures[].speed` 在场且有单位定义的棋子会提供此字段，与移动行动发点使用的当前速度一致。

规则伤害达到生命上限时，服务器在同一个批次里立即结算击败，写日志并派发击败事件。整批撤销会一起回退伤害、击败和后续效果。手动修正和旧房间的满伤仍通过 `pendingDefeat` 提示。每个座位只收到可见的第一项。玩家可用 `figure.defeatConfirm` 确认，或把伤害修正到上限以下。

- 手动确认与规则伤害使用同一英雄判定。战役房有故事书时按登记组识别，没有故事书时按英雄方且单位有耐力值识别。健康英雄清伤、设置 `flags.wounded`，切换到负伤面并保留生命补偿。疲劳超过新耐力的部分移除，新耐力包含补给和持续效果的加成。英雄正在激活时结束本次激活并用掉一个标记。
- 负伤英雄再次被击败便退出。棋子离开地图，`defeated` 和 `flags.withdrawn` 置为 true，并保留负伤标志。部署组的标记总数和已用次数都归零，标记数保持为零。个人卡区为 `disabled: true`。个人卡保留并停用，结算仍可分发奖励给该英雄。
- 其他棋子移出地图，清掉伤害、疲劳和状态，`defeated` 置为 true。
- 旧客户端通过 `figure.adjust` 设置战役英雄的负伤和退出标志时，也执行上述桌面变更。用撤销回退。

基础状态通过内容包的状态编号或中文名识别。兼容编号为 `stun/stunned`、`bleed/bleeding`、`weaken/weakened`、`focus/focused`、`hidden`。其他状态仍可作为手动标记。

- 单位用 `blockCondition` 阻止获得指定类别的状态。攻击、效果、剧本和手动修正都会检查。已有状态保留，仍可弃置。
- 剧本用 `setConditionImmunity` 保护一个棋子实例。开启后，攻击、效果和手动修正添加的新状态都会被略过。已有状态仍可按原规则弃置，解除免疫后可再次获得状态。任务结束即清除该配置。

- 眩晕时不能攻击或主动离格。用 `figure.conditionDiscard` 弃置。被推拉不受此限制。
- 流血棋子在自己的激活中，每个行动结算后承受 1 点疲劳。解除流血的行动先弃置流血。能力、指令牌或装备实际花费行动时，等整项能力和插入的移动、攻击、待选都结清后，给付费棋子发一次 `action.after`。同一行动内的攻击不重复结算流血，替队友执行插入行动也不触发自己的流血。遭遇战中这 1 点疲劳和 `strain` 操作一样，先问控制方是否从牌堆顶弃置指令牌抵消，再结算伤害和击败。待选的 `kind` 是 `effect`，`source` 指向流血状态，`figureId` 是流血的棋子。没有可弃的牌时不问。
- 虚弱使攻击结果少 1 电、防御结果少 1 抗电，在该棋子的激活结束时弃置。
- 专注在准备攻击或属性检定骰池时加入一颗绿骰。结算后弃置当次用到的专注。后来新获得的专注留到下一次。
- 隐匿时自身攻击多 1 电，来袭攻击少 2 精度。完成自身攻击后弃置。

## 9. 模式预设

房间创建时按模式生成座位名称、计数器和卡区：

| | 遭遇战 `skirmish` | 战役 `campaign` |
|---|---|---|
| 座位 | p1 红方，p2 蓝方 | p1 指挥官，p2 英雄方 |
| 计数器 | 双方胜利分（目标 40） | 威胁值、威胁等级（属于 p1） |
| 卡区 | 每方：牌库、手牌、弃牌堆、场上 | 同左 |
| 先手 | 开局 p1，每回合结束交换 | 固定 p2（英雄方先动） |
| 回合结束 | 进入状态阶段，先手方确认后复位部署组和卡牌、回合加一并交换先手 | 进入状态阶段，确认部署和增援完成后才换轮 |

**遭遇战标准开场**

遭遇战场景有两个非空部署区或配置了双方任务牌堆时，新房间默认先分别组军。按规则参考手册第 18 页，双方确认后同时公开。建房选 `freeSetup: true` 则用自由桌面，允许手摆并用 `skirmish.setupComplete` 完成开场。只有明确选了自由桌面的遭遇战房间才在 `TableView` 返回 `freeSetup: true`，重连和重启后保留，再来一局时建房沿用。没有标准部署条件的场景仍可手摆。升级前已公开阵容的旧房间沿用原流程，双方入座、备战区各有组且未摆棋时，任一方仍可发 `skirmish.prepare` 开始部署。

`TableView.skirmishReadySeats` 有四种状态。

- 省略或为 `null` 时不在保密组军期。标准开场已公开、自由桌面和战役都属于这种情况。
- `[]` 表示双方正在准备。
- `["p1"]` 或 `["p2"]` 表示该席已确认。该席须先取消准备才能编辑。
- `["p1","p2"]` 表示撤销了已公开的部署。双方阵容锁定，只能重新部署，不能取消准备或继续撤回组军。

组军期快照、推送、牌区数量、操作日志和撤销提示只含本方阵容信息。观众看不到任何一方的阵容。未确认的一方可操作本方的 `group.create`、`group.remove`、`plan.apply`、`card.add`、`card.removeInstance`、`card.move`、`card.draw`、`card.shuffle`，不能手摆。撤销只允许本人撤销最近一步。首次公开阵容前，主动离座或换到空座时，自动清空原座位的部署组、棋子、各牌区、确认状态和私有记录。对方的阵容和确认状态保留，撤销也不会恢复离座方的内容。双方公开阵容再撤销部署后，离座或换座保留两席的阵容和确认状态。原玩家回座或其他玩家接手时仍只能重新部署。断线不算离座。首次确认只检查本方，另一席确认时复核双方，全部通过才公开并继续以下步骤。

1. 校验双方部署费用各不超过 40。按同名部署牌分别限制独特 1 份、精英 2 份、普通 4 份。独特牌取逗号前的主名称。已标注的阵营默认须相同，混编由升级牌或部署单位的 `validateRoster` 规则检查。无棋子的升级牌由 `cards[].skirmishUpgrade?: {faction?: string; rank?: "regular" | "elite"; unique?: boolean; allowedArmyUnitIds?: string[]; requiredUnitId?: string; commandCostBonus?: number; uniqueArmy?: boolean; chooseZoneDeployLast?: boolean; doubleEnemyStrainDiscard?: boolean; commandDrawSearchTag?: string; attachment?: {tagsAny?: string[]; grantedTags?: string[]; unique?: boolean; massive?: boolean; allyRange?: number; outsideActivationMoveBonus?: number; replaceEnemyStrainWithDiscard?: boolean; transferOnDefeat?: boolean; openingCommandId?: string; deployAfterSpentGroups?: number; surges?: SurgeDef[]}; allies?: {faction: string; limit: number}}` 声明，费用取 `cost`。标准开场可用 `allowedArmyUnitIds` 限制本方所有部署组（含备战区，不含同伴和升级牌）。名单为不重复的遭遇战部署单位定义编号，至少一个，多张限制须同时满足。专属升级牌填写本方必须部署的独特单位编号 `requiredUnitId`，同一单位只可配一张。仅专属升级牌允许负费用，抵扣不得超过该单位费用。抵扣计入组军总价和先手比较，不改变单位定义的击败分值。升级牌放在所属方场上区且正面公开，计入费用和份数。可用 `commandCostBonus` 提高指令牌总费用上限（非负整数，张数不变），`uniqueArmy` 要求本方所有部署牌含升级牌均独特。带阵营的升级牌可用 `allies` 允许指定的另一阵营加入，按部署组和升级牌合计，`limit` 为正整数。单张授权须覆盖完整阵容。
2. 双方各备 15 张 `deck: "command"` 的指令牌，费用合计不超过 15 加本方升级牌的指令费用加值，手牌和弃牌区为空。重复的同名指令牌必须声明 `cards[].commandLimit` 正整数，按牌面上限检查。错误不含对方牌名或牌序。
3. 部署费用低的一方选择首轮先手。同费双方各掷一次先手骰，精度高的一方先手，平手重掷。骰子取 `settings.skirmishInitiativeDie`，省略取 `blue`，没有时兼容演示包的 `aim`。须为精度有变化的攻击骰。日志记录每次精度。
4. 开房场景可声明 `skirmishMissionDecks?: {p1: string[]; p2: string[]}`。双方各一份非空场景编号列表，同一份内不重复，所有候选都须有双方部署区。确定先手后从该方列表等概率抽一个场景，按所抽场景的地图、门、公开标记和部署区重新布置。只抽一次，不递归使用抽到的场景所带牌堆。未配置时沿用开房场景。当前任务编号、棋盘、待选随快照恢复，撤销标准开场会回到抽取前。
5. 通常由先手选区并部署本方全部棋子，再由另一方部署在另一区。每方摆完后先结算该方各组的 `deploy.after`。若仅一方场上区有公开生效的 `skirmishUpgrade.chooseZoneDeployLast: true`，抽取任务后由该方选本方部署区，对手取得首轮先手并在剩余区先部署。双方都有时仍按通常顺序。选区不会重抽任务。选择棋子和朝向用 `effect` 待选。棋子和朝向确定后，仅有一个合法格时直接落位，多个合法格时用 `story.placeCell` 选格。玩家按待选提交服务端给出的选项编号。服务端保留能尽量填满部署区的合法落位。区内放不下剩余底座时按数格距离提供最近合法格。双方完成后自动发起手牌并处理开场效果。待选期间沿用座位、版本和请求编号检查，撤销回到本次标准开场前。

遭遇战附属牌的 `skirmishUpgrade.attachment.grantedTags` 给所附部署组及组内每枚棋子增加特性。数组非空，编号非空且不重复。只计本方场上正面朝上、公开且未禁用的附属牌，横置仍生效。效果、指令牌使用资格与按特性统计的友方组数均计入。棋子状态给的特性仍只对单枚生效。组军和开场附属资格按原单位定义判断。

遭遇战附属牌可填 `skirmishUpgrade.attachment.allyRange`（正整数）。仅在单位能力的目标规格中显式填写 `useAttachmentRange: true` 时，才把原有的相邻或较短距离扩展到该范围。目标须为以来源为中心的其他友军（`relation: "ally"`），保留特性等其他筛选条件。未附属时沿用原距离。

`skirmishUpgrade.attachment.deployAfterSpentGroups` 是正整数，不能与转附同时使用。标准开场在选区后、双方放置首枚棋子前按先手顺序确定留组。多个合法组用 `effect` 待选，选项编号为组实例编号，保留其他附属牌的合法选择。自由开场确认布置时只允许整组尚未摆放的组作为留组。场景须有双方部署区。

留组的 `groups[].setAside` 为真，附属牌通过 `attachedToGroupId` 关联。留组仍计入组军费用，跳过开场摆放，不参与激活和全灭判负。第二轮起，每次对方普通组激活结束时，本方已横置的在场组和已全灭组各计一次，不计同伴和留组。合计达到门槛时，由留组方用 `effect` 选择任一部署区（选项编号为区所属座位），再按开场的棋子、朝向与 `story.placeCell` 待选整组部署。选格选项带 `cell`。整组落位后清除 `setAside`、触发部署后效果，再按当前在场组交棒。撤销回到触发部署的操作前。

`skirmishUpgrade.attachment.transferOnDefeat: true` 在所附部署组全灭的击败响应结束后，允许持牌方转附到符合原限制、在场且尚无附属升级的己方普通部署组。有候选时发出 `effect` 待选，选项编号为组实例编号或 `@skip`。跳过或没有候选时解除附属。横置状态随牌保留，耗尽的牌不能转附。每个持有此牌的组全灭时分别计入附属费用。手动确认击败仍按手动修正处理。

`skirmishUpgrade.attachment.replaceEnemyStrainWithDiscard: true` 在所附组成员自己激活期间生效。敌方棋子通过 `strain` 操作承受正数疲劳时，先问激活方是否横置这张附属牌。确认后减少 1 点疲劳，随机从承受方手中公开弃置 1 张指令牌，无法弃置则该棋子承受 1 点伤害。仍有疲劳时再由承受方决定是否从牌堆顶弃牌抵消。跳过不横置。横置或停用后不再询问。

`skirmishUpgrade.attachment.outsideActivationMoveBonus`（非负整数）给组员在自己激活外执行的插入移动增加移动点。`move` 操作省略 `points`、按速度自愿移动时同样增加。只获得移动点、指定固定点数的效果移动、推动、按格数移位或自己激活内的追加行动不加。移动候选和确认落点均按相同预算计算。

指定 `requiredUnitId` 的专属升级牌可用 `skirmishUpgrade.attachment.surges` 替换附属组的单位电列表，格式与单位相同。省略时保留原列表，空数组清空。攻击和借用、分享单位电时均读取替换结果，武器和临时攻击单独指定的电不受影响。

升级牌填 `skirmishUpgrade.attachment` 后须附到本方有部署牌的非同伴组，每组至多一张这种升级牌。空对象不额外限组。可给非空且不重复的 `tagsAny` 取至少一种单位特性，或按 `unique`、`massive` 筛选。指定的条件和 `requiredUnitId` 须同时满足。标准开场在抽任务前检查是否能分配全部附属牌，每方部署完自己一方时确定附属。自由开场在确认布置时按先手顺序分配，只认已在场的组。仅一个合法组时自动附属，否则持牌方用 `effect` 待选指定组实例。选项排除会使剩余牌无组可附的分配。沿用 `attachedToGroupId`、`group.attached` 和 `groupAttachment: "attached"`。省略 `attachment` 的老包沿用原处理。

遭遇战确认开场布置时（包括首次激活或手动结束首轮自动确认），每方分别检查自己的牌库。手牌为空且牌库正好有 15 张可抽的 `deck: "command"` 指令牌时，自动洗匀并抽 3 张，再处理开场效果。已手抽和不完整的自由牌库不自动发起手牌。

`skirmishUpgrade.attachment.openingCommandId` 可指定包内一张指令牌。确认附属后、自动洗发前，从本方完整牌库中取出一张匹配的牌，公开记录牌名并将原实例盖面加入本方手牌。这一步不触发 `card.draw`。洗混剩余牌库，每张生效的此类附属升级使起手少抽一张，最低为零。牌库里没有匹配牌时仍洗混并少抽，不补造牌。后续轮次照常抽牌。

完成布置后，确认状态阶段或用 `round.end` 结束回合时，先复位双方部署组和卡牌，再各抽 1 张指令牌。每控制一枚公开正面终端，多抽 1 张。同格或相邻有本方棋子且没有对方棋子才算控制，每枚只算一次。忽略失能、禁止参与控制或不计阵营的棋子。按牌顶依次抽，遇到空牌库或不可抽的牌就停。自动抽牌同样触发 `card.draw`，对方只看张数。轮末效果全部完成后，未决胜才交换先手并进入下一轮。

遭遇战完成开场布置后（含首次激活或手动结束首轮时自动完成布置），普通部署组最后一枚棋子被击败时，对方获得该组单位定义的 `cost` 加上本批次开始前该组公开生效的附属升级牌费用。同批次内转附后再全灭的组按收到的附属费用计算。负费用同样计入，先合计再处理减分和减半。按组实例计分，单枚击败不拆分费用。同伴不单独计分，也不阻止全灭判定。击败费用与全灭得分一起累计。使用 `defeat.halfVictoryPoints` 时，达标判胜按减半后的得分计算，同分比较仍累计完整部署费用。移除已全灭的组、调整胜利分均不改变累计费用，撤销击败时一起回退。旧存档只能从仍保留的全灭组补记。任务额外得分可由场景控制规则、任务效果或玩家调整计数器处理。

任务让棋子和标记互动时，写成带 `source.activationActor` 的主动效果。例如每组每轮可和联络点互动一次得 2 分：

```json
{ "id": "contact", "schemaVersion": 1, "nameZh": "联络",
  "source": { "kind": "scenario", "ref": "supplies", "activationActor": true },
  "mode": "activated", "timing": ["effect.activate"],
  "cost": { "type": "action", "amount": 1 }, "limits": { "perRoundPerGroup": 1 },
  "conditions": { "type": "all", "all": [
    { "type": "canInteract", "ref": "source.figure" },
    { "type": "hasTargets", "target": { "kind": "range", "anchor": "source.figure", "range": 1,
      "objectKind": "token", "tokenDefIds": ["contact-point"] } } ] },
  "operations": [{ "type": "score", "points": 2, "reason": "联络" }] }
```

遭遇战场景可填 `skirmishHazard: {tokenDefId: string, damage: number, movement: number, defeatPoints: number, deployRegionId?: string}`。`deployRegionId` 填场景 `regions` 里的区域编号，轮末增援只能放在该区域能站的格子；省略时由先手在全图任选。例：`{ "tokenDefId": "sensor", "damage": 1, "movement": 2, "defeatPoints": 6, "deployRegionId": "camp" }`。需要双方部署区和公开、可摧毁、不在击败后保留的同类标记，不能与控制或运送共用定义。三个数值均为正整数。棋子通过攻击或带棋子来源的伤害摧毁标记时，其所属座位获得 `defeatPoints`，手动移除不计分。

轮末任务效果、交付和控制计分后，按每枚正面危险标记的视线选最近在场棋子，含并列和同格，合并去重后各承受 `damage` 点伤害。结算相关响应后由本轮先手通过 `skirmish.hazardAction` 选择逐枚移动或增援一枚。每次 `skirmish.hazardCell` 通过 `choice.resolve` 提交选格。逐枚移动时，只有选择方收到 `action.choice.movingTokenId`，对应本次正在移动的 `tokens[].id`。进入下一枚时更新，增援选格时省略。`options[].cell` 是各候选目的格。移动允许留在原格，最多走 `movement` 格，遵守墙、关门和地形边界。增援格由先手按场景说明手动指定，服务端只校验底图是普通或困难格，不核对专用增援区。全部选完后处理双方能力和指令牌。全部结清且尚未分胜负才交换先手，撤销恢复整个轮末批次。

遭遇战场景可填 `skirmishDelivery: {tokenDefId: string, points: number, speedPenalty?: number}`。须有双方部署区和公开摆放的 `kind: "objective"` 任务标记，不能与控制计分共用同一标记定义。携带至少一个指定标记的棋子速度减去 `speedPenalty`（非负整数，默认 0），同类不叠加。轮末任务效果结清后、控制计分前，每枚占格与本方部署区重叠的在场携带者给本方增加一次 `points`（正整数），并移除该棋子携带的全部指定标记。部署区沿用开局实际选择，先手变化不影响归属。

遭遇战的场景标记可填 `zone: "p1" | "p2"`，表示它属于选了该部署区的一方，例如“与己方部署区同色”的标记。选区后写进 `TokenView.owner`，轮换先手不影响。场景要有双方部署区，不能和剧本同时使用。省略时没有归属。

```json
{ "tokens": [{ "defId": "battery", "x": 2, "y": 3, "zone": "p1" }, { "defId": "battery", "x": 9, "y": 6, "zone": "p2" }] }
```

例如电池被摧毁时，归属方的对手得 6 分：

```json
{ "id": "battery-down", "schemaVersion": 1, "source": { "kind": "scenario", "ref": "supplies" },
  "mode": "triggered", "timing": ["token.destroyed"],
  "conditions": { "type": "compare", "ref": "destroyed.tokenDefId", "operator": "eq", "value": "battery" },
  "operations": [{ "type": "forEachSeat", "operations": [
    { "type": "if", "condition": { "type": "compare", "ref": "destroyed.owner", "operator": "neq", "value": { "ref": "source.seat" } },
      "then": [{ "type": "score", "points": 6 }] }] }] }
```

任务单位的例子。向导先是一枚标记，轮初控制营房的一方把它变成自己的单位：

```json
{ "type": "forEachSeat", "operations": [
  { "type": "if", "condition": { "type": "regionControlled", "ref": "camp", "value": "owner" }, "then": [
    { "type": "forEachTarget", "limit": 1, "target": { "kind": "all", "objectKind": "token", "tokenDefIds": ["guide"] },
      "operations": [{ "type": "tokenToUnit", "unitDefId": "guide-unit" }] }] }] }
```

轮末每名随行的向导移动至多 4 格，走到另一枚友军旁边。移动者自己用 `excludeRef` 排除：

```json
{ "type": "forEachTarget", "limit": 8,
  "target": { "kind": "all", "objectKind": "figure", "relation": "ally", "includeSelf": true, "tags": ["guide"] },
  "operations": [{ "type": "move", "mode": "voluntarySpaces", "points": 4, "allowStay": true, "resolveMovementHooks": true,
    "target": { "kind": "context", "objectKind": "figure", "selector": "iteration.target" },
    "destination": { "kind": "playerChoice", "objectKind": "space", "nearFigure": { "kind": "adjacent", "objectKind": "figure",
      "relation": "ally", "includeSelf": true, "excludeRef": "iteration.target" } } }] }
```

标记换位、暗放和按方向推动的例子。轮末先手起，双方各可交换两个信标的位置，同一个信标一轮只动一次：

```json
{ "type": "forEachSeat", "operations": [
  { "type": "swapTokens", "optional": true, "storeAs": "moved",
    "target": { "kind": "playerChoice", "objectKind": "token", "tokenDefIds": ["beacon"], "withoutMark": "moved" },
    "with": { "kind": "playerChoice", "objectKind": "token", "tokenDefIds": ["beacon"], "withoutMark": "moved" } },
  { "type": "forEachTarget", "limit": 2, "target": { "kind": "context", "objectKind": "token", "selector": "moved" },
    "operations": [{ "type": "markOnce", "key": "moved", "scope": "round", "limit": 1, "targetRef": "iteration.target",
      "onSuccess": [{ "type": "collectTargets", "storeAs": "done",
        "target": { "kind": "context", "objectKind": "token", "selector": "iteration.target" } }] }] }] }
```

双方各暗放一枚真坐标和两枚假坐标，彼此超过 3 格。之后用 `flipToken` 翻开，按 `tokenDefIds` 找出真坐标结算：

```json
{ "type": "forEachSeat", "operations": [{ "type": "placeHiddenTokens", "tokenDefIds": ["real", "fake", "fake"], "apart": 3,
  "destination": { "kind": "playerChoice", "objectKind": "space", "terrain": "." } }] }
```

轮末从最东边开始，把室外每枚棋子向东推 1 格：

```json
{ "type": "forEachTarget", "limit": 64, "order": "east", "target": { "kind": "all", "objectKind": "figure", "exterior": true },
  "operations": [{ "type": "move", "mode": "push", "direction": "east", "points": 1, "resolveMovementHooks": true,
    "target": { "kind": "context", "objectKind": "figure", "selector": "iteration.target" } }] }
```

遭遇战场景可填 `carry: [{tokenDefIds: string[], limit?: number, speed?: number, health?: number, baseSize?: {w, h}, interact?: boolean, tokenOwner?: "owner" | "opponent", noAttackBaseSize?: {w, h}, blockedByImpassable?: boolean, denyOpponentVictory?: boolean, stack?: boolean, movementLoss?: number}]`，声明本任务里哪些标记可以拾取：

- 列出的标记不必是 `kind: "objective"`，补给箱也可以。同一种标记在别的场景里不受影响。暗放的标记要能拾取，定义仍须写 `kind: "objective"`。
- `limit` 是每枚棋子最多带几个，按整条规则合计，省略不限。到上限后不再列为互动目标，直接提交也会被拒绝。
- `speed`、`health` 是携带时的加减，可为负数。默认带几个都只加一次，填 `stack: true` 时按个数累加，不同规则可以相加。失去生命加成后伤害已够的棋子按现有流程击败。
- `movementLoss` 是拾取时失去几点移动，不够就全部失去。只影响正在激活的棋子。
- `baseSize` 只允许这种体型的棋子拾取。`interact: false` 表示不能互动拾取，只能由任务效果用 `pickUpToken` 给。 `tokenOwner` 限定只能拾取属于本方或对方的标记，没有归属的标记不能拾取。 带生命的标记写进规则后也能拾取，已受的伤害保留。
- 能互动拾取的标记在桌面视图里带 `kind: "objective"`，和任务标记一样显示。拾取仍走 `interact` 或 `token.pickup`，花 1 个互动行动。被击败时标记掉在所在格。携带时的攻击和防御加减用现有攻击时点写。 遭遇战里正被携带的标记不能被攻击。
- 遭遇战里，标记只有能拾取、能翻面、任务写了互动规则，或任务效果使用 `interact.before`、`interact.after` 时，才列入 `interact` 的 `targetIds`。终端只看控制权，任务没写互动规则就不列。提交其他标记会被拒，不扣行动。没选任务的自由桌和没有 `defId` 的手放标记不过滤。
- `noAttackBaseSize` 让这种体型的棋子带着标记时不能攻击，攻击候选和直接提交都会给出原因。放下后立刻恢复。
- `blockedByImpassable: true` 时，只隔一条不可通行的边或一个不可通行的角，不算和这种标记相邻，不能拾取。其他相邻判断不变。
- `denyOpponentVictory: true` 时，只要有棋子带着这种标记，它的对方就不能获胜，满 40 分也继续打。标记掉落或被弃掉后，按当时的分数判胜。携带方自己满 40 分照常获胜，分数比对方低也算。
- 同一种标记只能属于一条规则，也不能是计分标记。不能和剧本同时使用。

```json
{ "carry": [{ "tokenDefIds": ["supply-box"], "limit": 1, "speed": -1 },
            { "tokenDefIds": ["beacon"], "blockedByImpassable": true, "denyOpponentVictory": true },
            { "tokenDefIds": ["heavy-crate"], "noAttackBaseSize": { "w": 1, "h": 1 } }] }
```

遭遇战场景可填 `skirmishControl: {tokenDefId: string, points: number, backPoints?: number, markers?: {count: number, initiativeLabel: string, opponentLabel: string}}`。选用实际抽到的场景。编号须对应场景中公开摆放的标记。轮末交付后、危害和双方能力前，按终端同样的同格或相邻独占规则逐枚计分。正面给 `points`（正整数）。配置的计分标记不允许拾取或手动翻面。遭遇战的标记处于阻挡地形时，都可作为互动和判断控制的量距端点，效果里的 `controlledBy` 也一样，不能借此穿过阻挡格。以下两种选项互斥。

- `backPoints` 为非负整数。棋子可通过 `interact` 翻转该类标记，每方每轮合计一次。反面也参与控制，按 `backPoints` 计分。
- `markers` 让双方开局各领 `count` 枚标记（正整数）。首轮先手和对手分别使用两个不同的非空标签。只读计数器 `control-p1`、`control-p2` 记录余量。每方在同一目标上只得分一次，须有余量。得分后将一枚本方标记移到目标的 `markers`，编号与该方计数器相同。交换先手不交换标记。

遭遇战每项效果结清后立即入账并判胜，胜负已定就不再执行下一项。同一项任务规则给双方的分一起结算。击败替代和击败分响应先结清，同一组在同一批次不重复计分。双方在不同步骤全灭时，先全灭的一方输。同一次范围伤害同时全灭沿用原判定。

除上述固定写法外，任务计分可写成来源为 `scenario` 的 `round.end` 效果，用 `forEachSeat` 和 `score` 组合。它在 `skirmishDelivery`、`skirmishControl` 之前结算，双方都算完且待选结清后才判胜。第一轮不触发 `round.start`，每轮开始时的任务效果要把 `skirmish.setupComplete` 和 `round.start` 都写进 `timing`。例如每控制一个补给箱得 5 分：

```json
{ "id": "crate-score", "schemaVersion": 1, "source": { "kind": "scenario", "ref": "supplies" },
  "mode": "triggered", "timing": ["round.end"],
  "operations": [{ "type": "forEachSeat", "operations": [
    { "type": "score", "points": 5, "reason": "控制补给箱",
      "per": { "kind": "all", "objectKind": "token", "tokenDefIds": ["crate"], "controlledBy": "owner" } }
  ] }] }
```

遭遇战场景可以改动开局部署，两个字段都只用于没有剧本的场景：

- `alternateDeployment: true` 改为轮流部署，场景须有双方部署区。从先手开始，每次选一组并摆完，再轮到对方。未部署的组比对方少时可以让过，选项编号为 `@pass`，和激活时的让过规则一样。一方摆完后，另一方接着摆完剩下的组。同伴跟着它所属的组一起摆，不单独计数。选组用 `effect` 待选，选项编号为组实例编号。只剩一组又不能让过时不询问。
- `zones[].deployCells: [[x,y], ...]` 是开局可摆放的格子，比部署区大时填写。部署区本身仍按 `cells` 判断，得分、区域和控制都不受影响。

例如双方轮流部署，每组部署后各棋子可以移动至多 3 格。另一个任务让双方各留一组，第一轮结束时从升降台进场：

```json
[{ "id": "advance", "schemaVersion": 1, "source": { "kind": "scenario", "ref": "supplies" },
   "mode": "triggered", "timing": ["skirmish.groupDeployed"],
   "operations": [{ "type": "forEachTarget", "limit": 8,
     "target": { "kind": "context", "objectKind": "figure", "selector": "deploy.figures" },
     "operations": [{ "type": "move", "mode": "voluntarySpaces", "points": 3, "allowStay": true,
       "target": { "kind": "context", "objectKind": "figure", "selector": "iteration.target" },
       "destination": { "kind": "playerChoice", "objectKind": "space" } }] }] },
 { "id": "aside", "schemaVersion": 1, "source": { "kind": "scenario", "ref": "vault" },
   "mode": "triggered", "timing": ["skirmish.beforeDeployment"],
   "operations": [{ "type": "forEachSeat", "operations": [{ "type": "setAsideGroup",
     "target": { "kind": "playerChoice", "objectKind": "deploymentGroup", "deploymentState": "army", "relation": "ally" } }] }] },
 { "id": "arrive", "schemaVersion": 1, "source": { "kind": "scenario", "ref": "vault" },
   "mode": "triggered", "timing": ["round.end"], "conditions": { "type": "round", "round": 1 },
   "operations": [{ "type": "forEachSeat", "operations": [{ "type": "forEachTarget", "limit": 16,
     "target": { "kind": "ally", "objectKind": "deploymentGroup", "deploymentState": "army" },
     "operations": [{ "type": "deployAsideGroup", "regionId": "lift",
       "target": { "kind": "context", "objectKind": "deploymentGroup", "selector": "iteration.target" } }] }] }] }]
```

任务留组时，如果某张附属升级只有留着的组能用，开场先不附，该组上场后自动附上。

遭遇战场景可填 `regions: { id, name, nameZh?, cells }[]`，给任务用到的房间或点位命名。结构沿用剧本区域，只收这四个字段，不能和剧本同时使用。编号在场景内唯一，不能以 `zone.` 开头，也不能和地图 `tileCells` 的编号重复；刚好是一整块板块时直接用板块编号。区域按底座实际占格判断，相邻不算。

- `zone.self` 和 `zone.opponent` 是内建编号，指当前结算方和对方的部署区。开局换过部署区时按换后的归属。
- 任务效果引用的区域不存在时，导入会报错。可引用的有场景 `regions`、地图板块编号和这两个内建编号。
- 只要有棋子在区域内就得分，用 `hasTargets` 配 `region` 目标；要独占才得分，用 `regionControlled`。
- 一个编号点位可配成一格或几格的区域。掷骰后按数值分支，把标记放进对应区域；区域有多个格子时由当前结算方选。效果的 `roll` 默认跟随效果的可见范围，显式指定的 `visibility` 只能进一步缩小范围。

例如进入大厅得 6 分，再由先手掷骰决定补给箱的位置：

```json
{ "regions": [
  { "id": "hall", "name": "大厅", "cells": [[5, 0], [6, 0]] },
  { "id": "point-2", "name": "点位 2", "cells": [[3, 0]] } ] }
```

```json
[ { "type": "forEachSeat", "operations": [
    { "type": "if", "condition": { "type": "hasTargets",
        "target": { "kind": "region", "selector": "hall", "objectKind": "figure", "relation": "ally" } },
      "then": [{ "type": "score", "points": 6, "reason": "进入大厅" }] } ] },
  { "type": "forEachSeat", "limit": 1, "operations": [
    { "type": "roll", "dice": ["blue"], "storeAs": "spawn", "visibility": "all" },
    { "type": "if", "condition": { "type": "compare", "ref": "spawn.accuracy", "operator": "eq", "value": 2 },
      "then": [{ "type": "placeToken", "tokenDefId": "crate",
        "destination": { "kind": "region", "selector": "point-2", "objectKind": "space" } }] } ] } ]
```

任务可以让双方在部署前暗选部署组，都选完才同时公开。做法是在同一个效果里用 `forEachSeat` 依次选，选择只记在效果里，全部选完再放公开标记。中途对方只知道有人在选，日志不写选了哪组。例如双方各暗选一组侦察组，侦察组全灭时击败分翻倍：

```json
[{ "id": "pick", "schemaVersion": 1, "source": { "kind": "scenario", "ref": "supplies" },
   "mode": "triggered", "timing": ["skirmish.beforeZones"],
   "operations": [
     { "type": "forEachSeat", "operations": [
       { "type": "choose", "choiceId": "pick", "required": true, "prompt": "选择本方一组",
         "source": { "kind": "playerChoice", "objectKind": "deploymentGroup", "deploymentState": "army", "relation": "ally" } },
       { "type": "collectTargets", "storeAs": "picked",
         "target": { "kind": "context", "objectKind": "deploymentGroup", "selector": "choice.pick" } }] },
     { "type": "forEachTarget", "limit": 2, "target": { "kind": "context", "objectKind": "deploymentGroup", "selector": "picked" },
       "operations": [{ "type": "changeMarker", "markerId": "scout", "label": "侦察组", "delta": 1,
         "target": { "kind": "context", "objectKind": "deploymentGroup", "selector": "iteration.target" } }] }] },
 { "id": "double", "schemaVersion": 1, "source": { "kind": "scenario", "ref": "supplies" },
   "mode": "triggered", "timing": ["figure.defeated"],
   "conditions": { "type": "all", "all": [
     { "type": "compare", "ref": "defeat.lastInGroup", "operator": "eq", "value": true },
     { "type": "markerCount", "ref": "defeat.groupId", "markerId": "scout", "operator": "gte", "value": 1 }] },
   "operations": [{ "type": "doubleDefeatPoints" }] }]
```

没有剧本的场景可用 `trackers: { id, name, nameZh?, perSeat, value, controlledTokenDefIds?, bonus? }[]` 声明公开计数器，抽任务的场景在抽中后生效。

- `value` 是初始值，非负整数。`perSeat: true` 双方各有一份，桌上的编号是 `<id>-p1`、`<id>-p2`；填 `false` 时双方共用一份。
- 效果里一律写 `id`，每方一份的自动取当前结算方的那份。可用于 `resource`、`cost.type`、`cost.resource`、`counter` 条件和数值引用。`resource.target: "opponent"` 改对方的那份。
- 双方都看得到数值，变动写进公开日志。玩家可以手动调数值，不能移除。
- 编号不能用 `vp`、`control`、`threat` 这类预设编号，也不能和剧本同时使用。
- 填 `controlledTokenDefIds` 后数值由引擎维护，等于这一方现在控制了几个这些标记（正面朝上的才算）。移动、拾取和效果结算后都会重算，手动改的数值也会被盖掉。要写 `perSeat: true`、`value: 0`，不能和 `bonus` 同时填。
- `bonus` 把计数器算作额外胜利分，须填 `perSeat: true`。判胜和比较分数时加上，不写进已得的胜利分，也不能花掉或转走。桌上的计数器带 `bonus: true`，双方都看得到。
  - `bonus: {}` 由任务效果用 `resource` 加减。
  - `bonus: { per, points }` 按当前局面算，每符合一个给 `points` 分。`per` 是 `all` 或 `region` 的棋子、标记物筛选，站在各自一方看。局面变了，每次操作结算完就重算。
  - `tiers: [2, 5, 10]` 代替 `points`，表示有 1、2、3 个时各给几分，再多按最后一档。
  - `condition` 可再加一个条件，不满足时为 0。

地图边的 `passThrough.trackerId` 可以直接写这种编号，这样控制某个标记的一方可以穿过一段墙，移动、视线、数格和相邻都放行，对方照样被挡：

```json
{ "trackers": [{ "id": "bridge", "name": "控制台", "perSeat": true, "value": 0, "controlledTokenDefIds": ["console"] }] }
```

```json
{ "id": "v:6,3", "kind": "wall", "open": false, "passThrough": [{ "trackerId": "bridge", "minValue": 1 }] }
```

例如双方各有 1 枚人情，激活期间可交给对方换 2 移动点；浓雾有几枚，攻击精度就减几：

```json
{ "trackers": [
  { "id": "favor", "name": "人情", "perSeat": true, "value": 1 },
  { "id": "fog", "name": "浓雾", "perSeat": false, "value": 3 } ] }
```

```json
[{ "id": "give", "schemaVersion": 1, "nameZh": "欠个人情",
   "source": { "kind": "scenario", "ref": "supplies", "activationActor": true },
   "mode": "activated", "timing": ["effect.activate"], "cost": { "type": "favor", "amount": 1 },
   "operations": [
     { "type": "resource", "resourceId": "favor", "delta": 1, "target": "opponent" },
     { "type": "extraMovement", "points": 2, "target": { "kind": "self" } } ] },
 { "id": "mist", "schemaVersion": 1, "source": { "kind": "scenario", "ref": "supplies" },
   "mode": "triggered", "timing": ["attack.roll"], "operations": [
     { "type": "modifyRoll", "roll": "current", "field": "accuracy", "delta": { "ref": "fog", "multiplier": -1 } } ] }]
```

例如每控制 1 座信标视为多 6 分，走开就没有：

```json
{ "trackers": [{ "id": "beacons", "name": "信标加分", "perSeat": true, "value": 0,
    "bonus": { "points": 6, "per": { "kind": "all", "objectKind": "token",
      "tokenDefIds": ["beacon"], "controlledBy": "owner" } } }] }
```

任务效果里的待选默认由触发这次时点的一方做，轮末就是点结束回合的人。要由先手做，套一层 `limit: 1` 的 `forEachSeat`。例如每轮末巡逻兵各向最近的棋子走 2 格，几枚一样近时由先手选：

```json
[{ "id": "hunt", "schemaVersion": 1, "source": { "kind": "scenario", "ref": "supplies" },
   "mode": "triggered", "timing": ["round.end"], "operations": [
     { "type": "forEachSeat", "limit": 1, "operations": [
       { "type": "forEachTarget", "limit": 8, "target": { "kind": "all", "objectKind": "token", "tokenDefIds": ["rover"] }, "operations": [
         { "type": "choose", "choiceId": "prey", "required": true, "prompt": "选择追赶谁",
           "source": { "kind": "playerChoice", "objectKind": "figure", "anchor": "iteration.target", "nearest": true } },
         { "type": "pushToken", "spaces": 2, "toward": "choice.prey",
           "target": { "kind": "context", "objectKind": "token", "selector": "iteration.target" } }] }] }] }]
```

遭遇战场景可填 `doors: [{id, edgeIds, name?, nameZh?, locked?, attackable?, openSeats?}]`，把几条门边算成一扇门。字段和规则沿用第 11 节的剧本门。同一张地图的不同任务可以各写各的，抽到哪个任务就用哪个。`edgeIds` 须是地图上的门边，每条边只能属于一扇门。省略 `locked`、`attackable`、`openSeats` 时取地图门边的初值，各边须一致。没写进 `doors` 的门边仍各算一扇。不能和剧本同时使用。

门组的当前状态从 `TableView.doors` 读，字段和 `story.doors` 相同，双方都看得到。打坏的门不再列出。例如一扇双边门上锁，生命 5、格挡 2，每轮末从后手起双方各打开一扇：

```json
{ "doors": [{ "id": "gate", "name": "闸门", "edgeIds": ["v:3,0", "v:3,1"], "locked": true,
    "attackable": { "health": 5, "defense": { "block": 2 } } }] }
```

```json
{ "id": "open-doors", "schemaVersion": 1, "source": { "kind": "scenario", "ref": "supplies" },
  "mode": "triggered", "timing": ["round.end"],
  "operations": [{ "type": "forEachSeat", "order": "reverse", "operations": [
    { "type": "openDoor", "target": { "kind": "playerChoice", "objectKind": "door" } }] }] }
```

没有剧本的场景可写随机标记，抽任务的场景在抽中后生效。洗乱和翻开的结果随房间保存，撤销和重启后不变。

- `randomTokens: [{defIds, cells}]`：开局把 `defIds` 洗乱，`cells` 每格暗放一枚，双方都不知道正面。`defIds` 可重复，枚数不少于格数，多出来的不进场。组内是 `kind: "objective"` 时暗面实例也带 `kind: "objective"`，可以拾取。
- `tokenPools: [{id, name, nameZh?, defIds, faceUpDefIds?}]`：放在地图旁的一堆标记，`faceUpDefIds` 里的开局亮着，其余面朝下。用 `drawPoolToken` 和 `hidePoolTokens` 操作，条件用 `poolToken`。双方看到亮着的标记和暗面枚数，看不到暗面是哪几种。
- 同一组或同一堆的标记须 `kind`、`backImage`、`backColor` 都相同，不能是 `twoSided`。

例如每轮从堆里翻开一枚天气，翻到大雾时补给箱翻到背面。补给箱是双面标记，正面的每个 5 分：

```json
{ "tokenPools": [{ "id": "weather", "name": "天气", "defIds": ["clear", "clear", "fog"] }] }
```

```json
[{ "id": "weather-draw", "schemaVersion": 1, "source": { "kind": "scenario", "ref": "supplies" },
   "mode": "triggered", "timing": ["skirmish.setupComplete", "round.start"],
   "operations": [{ "type": "drawPoolToken", "pool": "weather", "previous": "hide", "cases": {
     "fog": [{ "type": "forEachTarget", "limit": 8,
       "target": { "kind": "all", "objectKind": "token", "tokenDefIds": ["crate"], "tokenSide": "front" },
       "operations": [{ "type": "flipToken", "side": "back",
         "target": { "kind": "context", "objectKind": "token", "selector": "iteration.target" } }] }] } }] },
 { "id": "crate-front-score", "schemaVersion": 1, "source": { "kind": "scenario", "ref": "supplies" },
   "mode": "triggered", "timing": ["round.end"],
   "operations": [{ "type": "forEachSeat", "operations": [
     { "type": "score", "points": 5, "per": { "kind": "all", "objectKind": "token", "tokenDefIds": ["crate"],
       "tokenSide": "front", "controlledBy": "owner" } }] }] }]
```

每项效果结清后判胜。击败前插入的攻击连同其击败响应结清时，先判这次攻击的胜负。若对局已结束，不再恢复外层击败。只有一方的全部普通棋子被击败时对方胜出。否则，任一方胜利分达到 40 即比较总分，高分胜出。同分依次比较击败的对方部署组总费用（高者胜）、本方在场棋子的总伤害（低者胜），再相同由本轮先手胜出。同分判胜沿用 `points`，日志记录比较依据。桌面新增可选 `skirmishResult: {winner: "p1" | "p2", reason: "elimination" | "points", defeatedCosts?: {p1: number, p2: number}}`。每席的 `defeatedCosts` 是该席累计击败对方部署组的费用，含当时的附属费用，与同分比较共用一份记录。旧结局若没有累计记录则省略，不能按剩余单位或总分倒推。结束后 `action.phase` 为 `ended`，不提供行动候选。桌面只接受撤销，撤销会一起回退得分和判胜。

遭遇战胜利分用 `vp-p1` 和 `vp-p2`，初始值为 0。战役威胁值用 `threat`，初始值为 0，按《规则参考手册》第 24 页限制在 0～20。手调、剧本配置和动作、每轮增加及部署扣费统一按此范围取值。威胁等级用 `threat-level`，初始值为 1。预设计数器可以调值，删除操作只用于自定义计数器。战役的 `initiative.set` 只接受 `p2`。

战役 `round.end` 或最后一组激活结束后，先结算阶段开始事件、`round.status` 效果及它们引出的效果和待选。从阶段开始到转入部署前，双方在待选期间都收到 `TableView.statusStarting: true`，顶栏显示“状态阶段”。这包括 `round.beforeStatus`、本轮常规威胁和盟友追加威胁的响应，以及它们引出的待选。待选期间 `phase` 仍为 `activation`，可用操作仍以 `action.available` 为准。进入部署或任务结束后省略该字段，其他时点单独调整威胁也不会显示它。

指挥官方确认完成部署和增援后，战役轮末仍在结算或英雄方正在分配下一轮额外激活标记时，双方和旁观者都收到 `TableView.statusEnding: true`。无剧本战役也适用。确认前、选择继续部署和增援、撤销回到部署、换轮或任务结束后均省略。重连按当前进度显示，操作权限仍以 `action.available` 为准。

任务仍进行时，威胁值加威胁等级，日志给出等级和计数前后值。部署、增援费用带基础值、修正和剩余威胁。随后清空当前激活和各组已用次数，复位 p1 的卡牌。桌面停在 `phase: "status"`，指挥官方可从备战区部署整组，或给仍有棋子在场的缺员组补回一枚棋子。指挥官方确认后处理轮末事件。任务仍进行时，按第 12 节轮转额外激活标记，回合加一，切回 `phase: "activation"`。状态阶段期间重复发送 `round.end` 会报错。

- 战役 `round.beforeStatus` 在计算本轮应得威胁前触发。可用主动效果响应并使用 `modifyThreatLevel` 影响本轮发放。待选完成后才进入部署和增援。
- `resource.beforeIncrease` 在战役威胁正向增量入账前触发，可用主动效果响应。此时可读 `resource.id`（`threat`）、`resource.source` 和 `resource.increase`（扣除先前响应后，本次尚待增加的点数）。来源为状态阶段常规威胁 `status`、状态阶段盟友追加威胁 `allyStatus`、开场盟友部署 `openingAlly`、效果操作 `effect`、剧情调整 `mission` 或手动调整 `adjust`。
- 响应完成后把剩余增量加到当前威胁，沿用威胁值 0 至 20 的范围，再续跑调用的效果或剧情。威胁已达 20、剧情禁止增加、直接设置计数器或增量不大于零时跳过响应窗口。
- 剧本可用第 11 节的 `status.setRules` 调整状态阶段。`increaseThreat: false` 只跳过按威胁等级增加威胁。`optionalDeployment: false` 禁止常规状态阶段的整组部署，候选 `deployableGroupIds` 为空，提交部署请求会报错。增援、独立的剧本部署窗口、电付费的效果和换轮仍照常处理。
- 备战区的部署组可通过手动建组或载入方案准备。未揭示的剧本预备组继续等剧本部署。首次部署付整组费用，非独特组全灭后回手，再部署也付整组费用。独特组按名称限制重复上场，全灭后本任务不能再次部署。旧房间从仍保存的全灭组补记独特组。依据《规则参考手册》第 10–11、25 页。
- 增援按每枚棋子的费用支付。费用缺省时不能增援。威胁不足时操作报错。扣费和摆放一起保存和撤销。候选投影按组的状态列出，余额在执行时校验。依据《规则参考手册》第 22–23 页。
- 指挥官方可指定落点或 `regionId`。省略落点时，从当前地图第一个启用的 p1 部署区按数格距离由近到远摆放，也可用 `regionId` 选另一个启用区。初始地图未定义 p1 剧本部署区时用场景的第一个 p1 部署区。没有可用区或自动摆不下时请指定落点。

阶段随房间保存。没有阶段字段的旧房间从 `activation` 开始。自动进入状态阶段属于最后一次激活的结束批次，确认完成另记一批。两批都可撤销。确认后若任务结束，桌面保留当时的轮号和阶段，以结局为准。

规则参考手册第 23 页对应状态阶段与疲劳，第 3、12、21 页对应激活和卡牌复位，第 22 页对应恢复和休息。遭遇战的结构化 `strain` 效果按第 6 节给出弃指令牌防伤待选。

## 10. M2 战役存档与开局方案

战役存档跨任务保留双方资料。玩家在任务结束时手动填写结算后的数值和物品。军队与卡组方案可以保存成一份，也可以各存一份。桌面操作继续走 `Do`，独立存档和方案的读写走 REST。

### 接口

| 方法 | 路径或调用 | 请求与结果 |
|---|---|---|
| GET | `/api/campaigns` | 返回存档列表，每项含 `id, name, packageId, activeRoomId, updatedAt`，可带 `storybookId`、`missionId`、`preparationTurn` 和下文的进度字段 |
| GET | `/api/campaigns/active-choices` | 返回当前等本人选择的故事书任务，每项含 `campaignId, roomId` |
| POST | `/api/campaigns` | 提交 `{name, packageId, sides}`，返回新存档，初始 `tasks: []` |
| GET | `/api/campaigns/{id}` | 返回存档详情，包括历次任务记录 |
| GET | `/api/campaigns/{id}/package` | 按存档详情的权限读取建档时的故事包。不发效果定义 `effects`。沿用公开包的地图、剧本和标记过滤。没有存档或没有故事包快照时返回 404。 |
| PUT | `/api/campaigns/{id}` | 提交 `{name, sides}` 覆盖资料并返回更新后的存档。任务进行中时返回 HTTP 409 |
| DELETE | `/api/campaigns/{id}` | 删除存档及任务记录，成功返回 HTTP 204。任务进行中时返回 HTTP 409 |
| POST | `/api/rooms` | 建房可加 `campaignId`，返回仍为 `{roomId, code}` |
| GET | `/api/plans?packageId={id}` | 返回当前玩家在该内容包下的方案列表 |
| GET | `/api/plans/{id}` | 返回一份方案 |
| PUT | `/api/plans/{id}` | 提交 `{name, packageId, groups, cards}` 并返回保存后的方案。新方案的 `id` 由客户端生成 UUID |
| DELETE | `/api/plans/{id}` | 删除自己的方案，成功返回 HTTP 204 |
| SignalR | `Do({type: "campaign.settle", sides, notes?})` | 提交双方最终资料，返回 `Result` |
| SignalR | `Do({type: "plan.apply", planId})` | 载入自己的方案。保密组军期替换本方，其他阶段追加。返回 `Result` |

存档资料供同一服务器上的双方查看，房间暗区沿用第 8 节的过滤。方案接口用 `X-Player-Id` 传浏览器已有的 UUID。方案只对创建它的玩家可读写，载入时用当前 SignalR 连接的玩家身份查找方案。其他连接的桌面只收到载入后的公开部署组以及按座位过滤的卡区。

故事书存档在列表里带 `storybookId` 和 `missionId`，写明打到哪一关：正在打的任务，没有就是最近打过的，还没开打就是第一关。大厅不用再为这个读整份存档。示例：`{"id": "campaign-1", "name": "货运站行动", "packageId": "demo", "activeRoomId": null, "updatedAt": "2026-12-07T12:00:00Z", "storybookId": "depot", "missionId": "supplies"}`。

故事书列表只向本存档的参与者返回进度。新字段在保存时写入轻量索引。旧索引缺项就省略，沿用原入口，不按缺项推算开局或完结。

- `settledCount` 只数已结算的任务。最近一次结算的任务和该场胜方分别是 `lastSettledMissionId`、`lastWinner`（`p1` 或 `p2`）。放弃任务不覆盖它们。没有记录时省略。胜方只指这一场。
- `phase` 表示进度，`nextAction` 只给本席下一步。轮到另一席时为 `wait`，不附候选、奖励或对方的操作内容。普通任务按流程的 `chooseBy`，议程支线只归英雄方。只有双方各有可选项（含允许跳过）时，双方才都收到 `chooseMission`。

| phase | 进度 | 本席可做的 nextAction |
| --- | --- | --- |
| `playing` | 正在打 | `enterRoom` 回房，仍优先看 `active-choices` |
| `preparation` | 待整备 | `prepare` 开局设置或整备，`claimReward` 先领终局延后奖励 |
| `missionSelection` | 待选任务 | `chooseMission` 选关或处理关末选择，`startMission` 开始已定任务 |
| `finished` | 已打完 | `review` 回顾战役 |

故事书存档正在整备且没有活跃任务时，列表向已入席的玩家返回 `preparationTurn`。值为 `"you"` 表示轮到本人，为 `"opponent"` 表示轮到对方。终局仍有延后奖励待领取时，也标明当前领取方，并向本人返回 `preparation.choiceRequired: true`。强制任务暂停整备或整备和领奖都结束时省略字段。

`GET /api/campaigns/active-choices` 用 `X-Player-Id` 匹配存档绑定的座位。结果只包含该席正在待选的活跃任务，没有待选或没有绑定时返回空数组。战役页按 `campaignId` 和当前 `activeRoomId` 匹配，大厅可用同一份结果更新存档入口。选择可能在同一桌面 `seq` 内结束或交给另一席，每次读取以当前待选为准。

### 战役存档和任务记录

存档写入版本和冲突响应见第 12 节。

```json
{
  "id": "campaign-1",
  "name": "货运站行动",
  "packageId": "demo",
  "activeRoomId": null,
  "updatedAt": "2026-12-07T12:00:00Z",
  "sides": {
    "p1": {
      "values": [{"name": "经验", "value": 4}, {"name": "影响力", "value": 2}],
      "items": [{"name": "侦察方案", "count": 1, "cardDefId": "p1-card-01"}]
    },
    "p2": {
      "values": [{"name": "经验", "value": 5}, {"name": "金钱", "value": 30}],
      "items": [{"name": "备用工具", "count": 2}, {"name": "救援训练", "count": 1, "cardDefId": "p2-card-01", "group": "巡线员"}]
    }
  },
  "tasks": []
}
```

每个座位都有自填的 `values` 和 `items`，可以用空数组。数值提交绝对值，物品写数量，可选的 `cardDefId` 指向本内容包的卡牌定义。每个数值和物品可以加 `group`，例如角色名字，前端按组展示。省略或填 null 表示全队共用。内容包改动后，历史记录仍可按保存的名称展示。任务之间用 PUT 修改名称和资料，原任务记录保留。每次任务追加一条按结束时间排列的记录，结构如下。

```ts
type CampaignSide = {
  values: { name: string; value: number; group?: string | null }[];
  items: { name: string; count: number; cardDefId?: string; group?: string | null }[];
};
type CampaignTask = {
  roomId: string;
  scenarioId: string;
  status: "settled" | "abandoned";
  endedAt: string;
  notes: string | null;
  before: Record<Seat, CampaignSide>;
  after: Record<Seat, CampaignSide>;
};
```

- 带 `campaignId` 建房时，`mode` 必须是 `campaign`，`packageId` 须与存档一致，`scenarioId` 由玩家选择。每份存档同时有一个进行中的任务房间。上一间还在进行时，建房返回 HTTP 409。
- 房间列表项和 `TableView` 加可选的 `campaignId` 和 `campaignTaskStatus`（`active` 或 `settled`）。前端通过存档详情读取上一任务结算后的资料。
- 任一座玩家可提交双方的完整 `sides`。结算用一笔 SQLite 事务写入任务记录、保存双方新资料、清除 `activeRoomId` 并将房间标记为已结算。结算记一条桌面日志并递增 `seq`。已结算房间退出活跃列表，当前连接收到最终 `View`，归档前仍可回看桌面。
- 战役参与者可以用已结算剧情任务记录的 `roomId` 调用 `JoinRoom`。响应恢复本人座位，并提供第 11 节的 `story.result` 供回看。已归档或找不到原房时，进房失败，存档仍保留任务记录，客户端可回到该记录。
- 玩家也可以直接归档进行中的任务房间。服务器在开房绑定任务时保存开局资料。归档时退回任务内的战役资源变动，恢复任务内打出或消耗的持有牌和议程牌堆。保留带理由的手动修正，余额按实际增减计入开局余额，持有牌按手动增删处理。服务器记录一次 `abandoned` 任务，`before` 和 `after` 都取开局快照，并释放存档的活跃房间，任务可以重开。升级前缺少开局快照的房间仍使用原有的归档方式。

### 军队和卡组方案

```json
{
  "id": "062accea-f110-4087-adbe-ebecf480687e",
  "name": "补给队开局",
  "packageId": "demo",
  "groups": [{"unitDefId": "p1-unit-1", "count": 1, "label": "补给队"}],
  "cards": [{"cardDefId": "p1-card-01", "count": 2}]
}
```

`groups` 和 `cards` 各可用空数组，至少有一项。每项数量为正整数。`groups[].label` 可省略。开局载入时，服务器按房间所用内容包快照检查单位与卡牌引用。引用有误时整次载入失败。战役房间里单位的 `side` 非空且与当前座位不同，也整次载入失败。遭遇战不看 `side`。保密组军期仅未确认的一方可载入。整份校验通过后，先清空本方部署组、棋子和各牌区，再装入新方案。失败时保留原阵容，对方始终不受影响。自由桌面、战役及其他允许载入的阶段仍追加部署组和牌库卡牌。每组和每张卡使用新生成的实例 id。

### 撤销和重启

- `plan.apply` 将一次载入作为一个桌面操作记日志和递增 `seq`。桌面 `undo` 可一次撤销这批组和卡，替换前的本方阵容和所有牌区随之还原。前端防止连续点击载入。战役结算是任务结束点，结算后的桌面拒绝所有 `Do`，返回“任务已结算”。`Chat` 和 `Ping` 照常。战役存档、历史任务和保存的方案独立写入 SQLite，房间 `undo` 只作用于桌面。
- 服务重启后，存档、任务记录、保存的方案、活跃房间关联和最后的桌面快照都能恢复，玩家用原 UUID 重连。重启后仍能撤销最近的步骤，任务结算后清空撤销记录。

## 11. 战役剧本

故事书和任务剧本来自内容包。服务端自动结算攻击、移动、检定和剧情动作。玩家选择目标、路径和可选能力。手动修正只用于补救，须填写理由。第 6、7、8、9、10 节在启用故事书时按本节补充。

### 故事书与路径

任务书的 `missions[].cardDefId` 可关联任务牌。公共包和房间包不发关联。两席读 `GET /api/campaigns/{id}/package` 时，已开局或已确定的下一关双方可见，待选分支只给本席此刻可选的任务（含预选）。选关状态变化后重新取战役包，不能按包版本复用上次的候选。

任务牌定义可填 `rewardCardDefId?: string`、`rewardUnitDefId?: string`，分别引用牌和单位。只标正面印出的公开奖励，随牌定义公开。结局另给的不填，实际发奖仍按原规则。

内容包可加 `storybooks: Storybook[]`，缺省为空。场景可加 `script: MissionScript`。新增文字沿用第 6 节的中文优先规则。标题使用 `name/nameZh`，简报、目标、剧情、提示、尾声和奖励说明使用 `text/textZh`，原文供悬停查看。


故事书的 `source` 填中文出处名，与同出处单位的 `source` 使用同一个字符串。前端按出处分组，当前故事书的出处组排在首位。GET 省略空值。PUT 中出现的书按 ID 更新出处，传 `null` 或留空可清除出处。

```ts
type StoryText = { text: string; textZh?: string };
type StoryName = { name: string; nameZh?: string };
type StorySide = StoryName & { color?: string; emblem?: string; background?: string };
type Storybook = StoryName & {
  id: string;
  source?: string;
  intro: StoryText;
  sides: Record<Seat, StorySide>;
  background?: string;
  opening?: { text: StoryText; rewards?: Reward[] };
  missions: { id: string; scenarioId: string; kind: "intro" | "story" | "side" | "forced" | "finale"; cardDefId?: string }[];
  flow: { start: string; steps: StoryStep[] };
};
type StoryStep = {
  id: string;
  kind: "mission" | "choice";
  missionId?: string;
  missionIds?: string[];
  chooseBy?: Seat;
  reserveStepId?: string;
  threatLevel?: number;
  after?: StoryText;
  next?: string | null;
  byResult?: Record<string, StoryRoute>;
};
type StoryRoute = {
  next?: string | null;
  forced?: string[];
  epilogue?: StoryText;
  rewards?: Reward[];
  campaignWinner?: Seat;
};
```

- `missions[].id` 在书内唯一，`scenarioId` 指向同一个包里有剧本的场景。同一个场景可以被多本书引用。书的开场和尾声可为同一任务提供额外剧情与奖励。场景结果可用 `storybookId` 条件限制到一本书。
- `flow.start` 指向一个流程节点。普通节点填 `missionId`，选关节点填 `missionIds` 和 `chooseBy`。选关区分支线和主线，见本节「扩展书补充」。按牌堆抽取的支线可由玩家登记已翻开的候选，服务器取它们与该步允许任务的交集。固定节点可按 `resultId` 查 `byResult`。几条路线可以指到同一节点。没有命中时用节点默认的 `next`，空值代表战役结束。若分支或支线之间还要打一场，给中间任务单独建节点。
- `forced` 按序插在下一节点之前。插入的任务沿用刚结束任务的威胁等级，结算完一项就出队。完成这些任务后回到先前选定的路径。节点的 `after` 可写升级和购买提示。`epilogue` 与本次结果一起揭示，奖励与任务结算合并。
- `color` 用 `#RRGGBB`。`emblem` 与 `background` 是现有图片资源编号，ZIP 中按第 6 节规则用资源路径。各座位的战役界面使用自己阵营的颜色、徽记和背景。缺背景时用书的公共背景，再缺时用通用主题。选书页可展示公共背景和双方徽记。

### 地图引用和布置

- `script.regions[]` 使用 `{id, name, nameZh?, cells: [[x,y],...], deployment?: {seat, active}, hidden?, mapImageIndices?}`。格子沿用场景 `zones[].cells`。有 `deployment` 的区域可用作部署点，单格点也写成列表。每个区域必须引用本场景地图的有效格。需要精确顺序时，按 `cells` 顺序放置整组，内容作者可给出备用格。
- 静态区域可写 `speedBonusBySeat: {p1?: number, p2?: number}`，按棋子控制座位增减当前速度。棋子底座有格子在区域内就应用该区一次，多个可见区域的修正相加。位置和地图阶段改变后，下次计算速度时读取新区域，已经发出的移动点照常保留。移动行动以及默认按速度计算的效果移动和插入移动共用此规则。
- `hidden: true` 将区域格子、四周地图边、相关门和 `mapImageIndices` 指定的地图贴图从当前桌面及公开地图包隐藏。隐藏格不可通行、布置或作为部署点。揭示区域时恢复其地图数据，之后仍可正常开关门或拆边。多格门必须完全属于一个隐藏区域。隐藏区域的格子不可重叠，不能用作普通开局部署区或初始标记位置。
- `mapImageIndices` 是该地图 `images` 数组的非空索引列表，只能用于隐藏区域，揭示时一并显示对应贴图。没有分块贴图时省略。
- 同图移动时，英雄方控制的棋子沿移动路径逐格检查隐藏区域。棋子底座任一格与隐藏区域任一格按桌面几何判定相邻时揭示该区域。隐藏格按原地图格参与距离计算，地图边状态照常生效。

- `script.doors[]` 使用 `{id, edgeIds: string[], name?, nameZh?, openSeats?}`。门日志优先用 `nameZh`，其次用 `name`，未填写时按从 1 数的行列显示。门名随地图公开。一扇跨两格的门可引用多条第 2 节的门边。门组全部边打开才为打开，一次操作可开关整组。门组的 `openSeats` 覆盖门边的设置。门组省略时，各边须使用相同设置。换图后按目标阶段的配置判定开门阵营。场景或剧本初始标记可带本场唯一的 `ref`。组定义用本场唯一的 `ref`，组内棋子从 1 开始。剧本存的是这些引用，服务器另存与房间实例 id 的对应关系。
- `script.interactions[]` 使用 `{id, target: {kind, ref?, defId?, figure?}, actor?, noNearby?, noAdjacent?, check?, when?}`。门目标用 `ref` 引用门组或独立门边。棋子目标可用 `ref` 引用部署组，也可用 `figure` 按棋子筛选条件匹配所有在场棋子。筛选条件支持 `seat`、`groupRef`、`reservationIds`、`unitDefId`、`hero`、`wounded`、`incapacitated`、`carries`、`carriesNoneOf`、`markerCount`、`tags` 和 `tagsAny`。`tags` 要求全部单位标签匹配，`tagsAny` 至少匹配一个。标记物目标填 `ref` 或 `defId`，两者只能填一个。按定义指定时，所有匹配的明面标记物都可使用这条规则，包括动态放置的实例。累计成功数和通过记录按实例保存。暗面标记物用 `ref` 配置规则，避免互动选项暴露身份。棋子目标须可见、在场且与发起棋子不同。每条规则允许一种互动方式。
- 通过 `target: {kind: "token", defId}` 指定 `kind: "objective"` 的任务标记时，拾取规则可填正整数 `carryLimit`。发起者携带的同定义标记数达到上限后，这条拾取规则暂停可用，掉落或移除后重新计算。
- 同一标记可另配 `carriedByActor: true` 的使用规则。只有实际携带者能使用，费用和资格按这条规则检查。不能同时填 `carryLimit`、`requireAdjacent: true` 或 `requireSameSpace: true`。使用时发出普通标记互动，是否移除由剧本决定。未配置时保留原先禁止再次互动的行为。
- 同一目标有多种互动时可用 `label` 区分选项。标记物互动可填 `requireAdjacent: true`，要求发起棋子正好与标记相邻，同格不算。不能与 `requireSameSpace` 同时开启。
- 标记物互动可设 `requireSameSpace: true`，要求发起棋子实际占据标记物所在格。棋子筛选可填 `small: true` 只匹配 1×1 底座，填 `false` 匹配其他底座。候选和提交都检查当前占格。
- `movementPointCost` 可设为非负整数。省略时花一次互动行动，填 0 时免费。配置该字段的场景在选中互动方式时扣费，只列出当前激活棋子付得起的选项。移动点互动不耗行动，也不触发行动后时点。行动用完后，只要当前棋子还有付得起的互动，`action.available` 仍启用互动并列出对应目标。行动和移动点用尽时，若仍有免费互动，可先互动再结束激活。
- `firstFreePerActivation: true` 写在互动规则上。当前棋子每次激活首次使用该规则不花行动，同次激活再用花一个行动。开始互动即记次，检定失败也算。整条规则的目标和属性共用这一次免费机会，服务端只列当次适用的费用。激活外不享受这次减免。不能同时指定 `movementPointCost` 或在规则、检定上设 `oncePerActivation: true`。
- 互动名后面由服务端补上费用。`movementPointCost` 大于 0 补“（N 移动点）”，等于 0 补“（不花行动）”，`label` 里已经写了“移动点”的不重复补。例如 `{"id":"leave","label":"撤离","movementPointCost":1}` 显示为“撤离（1 移动点）”。
- 剧本里的 `action.available` 仍只有一个普通 `interact` 入口。有可做的目标互动才带 `objective: true` 和 `objectiveTargetIds`，其中一步即胜的再带 `wins: true` 和 `winningTargetIds`。不要给同一按钮下的其他物件加标。检定、待选、轮末结算和暗面结果不预报胜利。互动前只要还可能询问响应，双方均不带 `wins`，也不在缺口里透露响应或牌名。响应不再可用后，按当前局面重新判断。字段缺省表示没有相应提示。
- 常驻目标用 `action.objectiveInteractions`。用 `objectiveId` 对应当前目标，按 `figureId` 和 `target.kind/id` 区分棋子和物件。显示 `label`，按 `wins` 突出一步即胜。双方公开的机会可在对方页面提示，行内 `enabled` 指该棋子此时能做。实际提交仍要求本席的 `available` 可用且目标在其名单里。用原 `interact` 提交该目标，不自动代选。同一物件有多项可选时沿用选择流程。
- 不可用时逐项读 `shortfalls`。距离、行动、移动点分别是 `distance/action/movement`，`current/limit/missing` 分别给现值、要求和缺口。人数 `count` 给区域编号、名字、阵营、现值、上限和超出数。一枚棋子只算一次。`nearby/adjacentEnemy` 给阻拦人数和范围，`adjacent` 要求相邻。`activate` 需先激活，`activationSpent` 表示本轮激活已用尽，`waiting` 表示当前流程未结束，`unreachable` 表示无法量到，其他情况为 `blocked`。有指定行动者时，结束激活仍可显示其缺口。
- 详情用 `action.targetDistances[token.id]`，目标条目用该行的 `distance`。按可见占格的最近距离量，多格物件包括共同受击的各部分，以及由完整矩形外围界定的机身。相邻为 1，同格为 0。格距不代表移动费用，缺值时不自行按图标补算。
- `interact` 的 `targetLabels` 按目标编号给出互动名，标记、门、区域和棋子都有。只有一种互动可选时提交就直接结算，前端要在点之前显示它。有多种互动时会弹待选，不给名字。看不到正面的标记也不给，免得从名字看出是什么。
- 战役里有定义的标记，只有剧本写了互动规则、效果写了检定、事件或结局在等 `interacted`，或任务效果使用 `interact.before`、`interact.after` 且没有点名别的目标时，才列入 `interact` 的 `targetIds`。只等某一方的事件只对那一方算数。提交其他标记会被拒，不扣行动。看不到正面的标记按整个任务判断，不会从名单看出哪一枚是空的。没有 `defId` 的手放标记不过滤。
- 区域互动用 `target: {kind: "region", ref: 区域编号}`，区域须在至少一个地图阶段存在。棋子在当前阶段已公开的区域格内，或距其中任一格 1 格时可以互动。物件互动距离加成不适用。检定进度按区域编号和互动规则保留，换人或换图后可在同编号区域接着检定。检定未通过不触发 `interact.after`。成功后 `interact.targetKind` 为 `region`，`interact.target` 为区域编号，`interact.origin` 为当前区域各格。
- 互动行动的 `regionShortfalls?: {id: string, label: string, cost: number, missing: number}[]` 只给行动席。棋子已经站在可见区域里，其他条件都满足，只差移动点时，列出区域编号、区域名、总费用和还差几点。这些提示不算可选目标，不能据此提交。没有可选目标时仍给提示，`enabled` 仍为 false。没有差额就省略。
- 互动行动的 `targetRegions` 只列可选区域，每项有 `id`、`label` 和 `cells`（每格为 `{x,y}`）。选择时提交 `target: {kind: "region", id: 区域编号}`。多项待选中的区域选项用 `region` 给出同样的信息。没有区域时省略相应字段。 唯一动作可带 `actionLabel?: string`（追加费用前的名字）和 `movementPointCost?: number`（本次移动点费用，0 表示免费，省略不代表免费）。同一区域有多项动作时，这两项只在各选项的 `region` 上给出。
- 指向单个标记（`target.kind = token` 且指定 `ref`）时也可填 `actorRegionId`。除原有互动距离外，棋子占当前地图阶段该区域任一格也满足距离要求。不能和 `requireSameSpace` 或 `requireAdjacent` 同用。其他资格和费用照常检查。
- 门互动可填 `actorRegionId`。棋子占当前地图阶段该区域内任一格，或占与门共边的格，即满足距离要求。区域须与门出现在至少一个相同阶段。设置 `keepDoorClosed: true` 后，可对关闭的门发起互动，成功后门继续关闭，锁定状态照旧。
- `actor` 可写 `{seat?, groupRef?, unitDefId?, hero?, wounded?, incapacitated?, carries?, carriesNoneOf?, markerCount?, reservationIds?}`，须同时满足已填条件。`incapacitated: false` 可排除失能棋子。`reservationIds` 是非空的预留批次 ID 列表。棋子所在部署组属于其中任一批即满足，按部署组实例匹配。`carries` 是任务标记 `ref` 的列表。棋子携带其中任一枚即满足。`carriesNoneOf` 也用任务标记 `ref` 的列表。棋子未携带其中任何一枚时满足。`markerCount: {markerId, min?, max?}` 比较该棋子上指定标记的数量。标记不存在时按 0 处理。上下限都包含边界，至少填一个，且下限不能大于上限。多条规则可放行不同棋子。需要共用累计检定时，用非空的 `actors` 数组代替 `actor`。数组每项与 `actor` 写法相同，满足任一项即可。检定进度和通过后停用状态由这些棋子共用。可加 `noNearby: {distance, figure}`，`figure` 用同样的筛选写法。目标任一占格到任一符合条件的在场棋子距离不超过 `distance` 时，该规则不可用。按普通数格规则计算。只要排除相邻棋子时可填 `noAdjacent: {seat?, ...}`，筛选写法同 `actor`。同格不算相邻。
- `when` 可加当前桌面的剧本条件，例如区域内某阵营的棋子不超过两枚。标记物可用 `type: "token"` 和 `state: "inside"` 检查指定区域内未被携带的标记物，按 `refs` 或 `defId` 筛选，最少数量用 `minCount`。服务器在投影互动候选和提交时都检查。轮次时点、进入区域等瞬时条件用于剧本事件。
- 目标配置了规则后，互动候选与提交都按这些规则检查，门的 `locked` 和 `openSeats` 在未配置规则的门上继续生效。标记物的旧互动和拾取操作也检查资格。互动扣一个行动，检定失败也扣。可加 `check: {attributes, requiredSuccesses}`。当前棋子有多项可用属性时，由座位选择。未达标的成功数按目标实例和规则保留，同一规则列出的属性共用累计数。通过后执行规则指定的互动。基础门槛可设为 0，此时掷出 0 个成功也算通过。
- `check.combineAttributes: true` 把 `attributes` 的骰池按列出顺序合成一次检定。当前单位面须具备全部骰池。缺任一骰池时使用单位的固定成功数一次，未配置固定成功数时不能互动。专注等加骰效果只处理一次。骰卡标题以 ` + ` 连接属性编号。该项与 `byTokenDef` 互斥。
- `check.threatResponse: {cost, penalty}` 允许指挥官方在选定互动和属性后、揭示标记及掷骰前花费威胁。两项均为正整数。威胁充足时，p1 收到 `interact.checkThreat` 通用待选，可选择 `pay` 或 `skip`。威胁不足时直接检定。付款扣除威胁，将 `penalty` 加到本次成功数的扣分值。后续检定和互动仍归发起座位。付款、检定和行动费用属于同一个可续跑、可撤销的批次。
- `check.strainReroll` 可设为正整数。英雄掷骰后，若剩余耐力足够，会收到 `interact.checkStrainReroll` 待选，可用 `pay` 承受疲劳或用 `skip` 保留原结果。付款后用 `interact.checkRerollDie` 逐颗选择尚未重掷的骰，或用 `finish` 结束。骰子不可重复重掷。待选通过 `rollId` 关联骰卡。选择结束时才记入本次检定进度。断线恢复和批次续跑沿用同一检定，整批可撤销。
- 同时填写正整数 `check.strainRerollLimit` 可限定一次付费最多重掷几颗。达到上限时自动完成选骰并继续检定。其他效果已重掷的骰不可再选，也不计入这次付费的上限。省略上限时使用原有选骰流程。
- `check.strainBonus: {cost, successes}` 允许检定英雄在选定互动和属性后、揭示标记及掷骰前承受疲劳，增加本次成功数。两项均为正整数。剩余耐力足够时，发起座位收到 `interact.checkStrainBonus` 通用待选，可用 `pay` 支付或用 `skip` 跳过。同时配置威胁响应时，先选疲劳，再选威胁。掷骰前从实际检定的英雄扣费，成功数计入 `test.successModifier`，失败时随规则累计。费用、检定和互动属于同一个可续跑、可撤销的批次。
- `check.requiredSuccessesDelta` 可用整数或 `{trackerId, multiplier}`，按提交时计数器值调整基础门槛。基础门槛为 0 时最低为 0，其余最低为 1。累计成功数按原规则保留。
- 标记物检定可填 `check.targetAdjacentModifiers`，例如 `[{"figure":{"hero":true},"delta":1},{"figure":{"groupRef":"guard"},"delta":-2}]`。以标记物为中心检查相邻，排除发起棋子。单项加 `includeSameSpace: true` 时也计入底座覆盖标记物所在格的棋子。每项只要有一枚符合条件的在场棋子就生效一次。先合并各项，正数加入本次成功修正，负数计入本次扣分，不扣以前保留的进度。
- 剧本场景的暗面标记可填 `tokens[].publicKind?: string`。只填双方已知的种类，同类统一，不含正面、颜色或编号。可见实例带同名字段，看不到正面的席位以它作 `label`，未填仍为“暗面标记”。正面权限不变。
- 初始目标和 `objective.set` 的 `objective` 可填 `interactionIds`（脚本互动编号数组）、`doorIds`（普通门）、`tokenRefs`（无专用规则的普通标记）。只写本阶段已公开的动作。缺少 `interactionIds` 时，可由未换过目标的同名互动，或由已触发的公开换目标事件和同名自动胜利结果共同指向的唯一互动推导。指挥官私有目标不标。目标改写、移除后不沿用旧关联。
- 明确的一步互动、最后一次公开翻面或移除，由服务端对照结局条件判断。经事件获胜时可补 `finishes: [{ interactionId, when? }]`。导入时须能从无检定的关联互动追到自动公开事件，再追到本方自动结局。支持互动直接触发，或区域互动经场景效果发出对应信号。结局须由该事件、行动者撤离或固定增量达到公开计数器阈值来证明。计数须写 `when`，限制为同一计数器在互动前等于目标值减增量。
- 提示时再核对现场的触发条件、可触发次数、撤离人和位置、计数及实际结局顺序。不执行剧情。无法证明的关联只写 `interactionIds`。仅凭固定伤害 `damage` 无法证明受伤对象，导入拒绝此类声明。旧房间里的无效声明只保留目标提示。关联字段不发到目标正文，也不改变互动和结局规则。
- 只有简报已经写明的互动才可在 `script.interactions[]` 填 `publicWhileHidden: true`。必须用 `target.kind="token"` 和 `ref` 指定，另填公开的 `label`，不能把正面、结果或只对特定正面成立的条件写进去。多项中有一项未公开时，预览仍只写互动。
- 标记物的检定可用 `byTokenDef: { [defId]: {attribute, requiredSuccesses} }` 代替 `attributes, requiredSuccesses`。须列出该标记可能使用的定义。服务器用实际定义选骰池。暗面未揭示时，棋子须具备各候选属性，待选只显示暗面标记。
- 标记物检定可写 `reveal: "before"`，发起座位开始检定时可见正面。`reveal: "beforePublic"` 在掷骰前翻到正面并产生 `flipped` 信号，检定失败也保持正面。标记物原有可见范围仍生效。`reveal: "passed"` 会在通过时公开翻面并产生 `flipped` 信号，标记物原有可见范围仍生效。通过后仍产生常规互动信号。
- 以 `target.kind: "token"` 和 `target.defId` 匹配多枚标记时，可设 `check.sharedProgress: true`。同一任务内同一互动规则在不同标记上累计成功数，检定通过后归零。骰卡、互动事件和限次仍按实际目标记录。不能与 `oncePerTarget: true` 或 `retainSuccesses: false` 同用。
- `oncePassed: true` 在同一目标实例通过后停用该规则。`retainSuccesses: false` 每次从零计数。可加 `penalty: {distance, figure, successes}`。发起棋子距任一符合 `figure` 筛选的其他在场棋子不超过 `distance` 时，本次掷出的成功数扣 `successes`，最低为零，已保留的成功数照常加入。`RollView.test.rolled` 为原始点数，`penalty` 为本次扣分值，`total` 为用于判定的累计值。
- `oncePerTarget: true` 每条规则对同一目标实例只允许一次检定。无论通过或失败，都在检定和重掷全部结算后停用，失败不保留成功数。不同棋子共用该目标的尝试次数。另一个同定义的目标仍可检定。尝试次数随桌面恢复和整批撤销。
- 棋子目标的 `check.damagePerSuccess` 可设为正整数。通过检定后，用本次最终成功数乘以该值，给目标造成伤害。重掷和成功数修正全部完成后只结算一次，失败不累计进度。伤害接入原有击败响应和整批撤销。
- `oncePerActivation: true` 在同一棋子的同一次激活中最多允许开始一次检定，无论检定成功与否。下一次激活可再次检定。
- 门互动可用 `target.refs` 代替 `target.ref`，填写一组不重复的门编号。每次选一扇门。若设 `oncePerActivation: true`，同一棋子在一次激活内只能尝试其中一扇，失败也算用过。
- 没有检定的互动把 `oncePerActivation: true` 直接写在互动规则上（与 `check` 平级）。同一棋子在同一次激活里只能用一次这条规则，用 `target.defId` 匹配多枚标记时合计一次。有检定的规则写在哪一层效果相同。
- 部署区可加 `tokenDefId`，填写标记物定义 ID。当前地图上该定义的公开明面标记未被携带时，它的坐标会并入该区的 `cells`。静态 `cells` 可填空数组。同格只算一次。有权看到该区的座位的 `story.deployRegions`、服务器部署和剧本选格都用实时格子。给标记定义加 `terrain: "~"`，同一落点也会增加困难地形。
- `script.setup` 写 `{groups, openGroupCount?, sharedOpenSlotLimits?, round?, roundByHeroCount?, roundCardCount?, trackers?, actions?, instructions?}`。`groups[]` 每项是 `{ref, unitDefId, seat, reserve?, regionId?, cells?, stats?, rotateOnSetup?}`。普通组和预备组的长方形底座都可用 `rotateOnSetup: true`。首次建组时交换宽高，再次部署沿用当前朝向，坐标仍指旋转后的左上格。只影响该组，不改变单位定义或消耗移动点。普通组用 `regionId` 或精确 `cells` 摆放。预备组直到剧情部署才进入桌面。英雄阵容从存档的 `heroes` 读，按场景为英雄方配置的部署区放置。`trackers[]` 每项是 `{id, name, nameZh?, owner?, value, hidden?}`，可覆盖战役预设计数器。`hidden: true` 标明只给剧本判断用（如记一件事做没做过）：不发到 `trackers`，变动不进双方的日志和事件动作，手动调整也会拒绝，条件和数值引用照常可用。玩家要看的进度不要标。地图的 `terrainOverrides`、`passThrough` 要按数值画在图上，引用标了 `hidden` 的计数器会校验失败。流程传入的 `threatLevel` 先成为威胁等级初值，再执行开局动作。
- 剧情事件可用 `choice: {seat, options, optional?, extraThreatCost?, repeatResourceId?}` 暂停在选项待选。`options` 引用同一剧本的手动事件。选项可配正整数 `resourceCost`，扣除 `repeatResourceId` 指定且归属 `seat` 的计数器。设置 `repeatResourceId` 后，服务器按剩余资源重新提供可付费的选项，直到余额不足或玩家跳过；同一选项可在这轮待选中重复选择。未设置时选项仍按普通剧情事件的重复限制处理。
- `roundByHeroCount` 可按战役存档登记的英雄数覆盖起始轮次。键为 `"2"`、`"3"` 或 `"4"`，轮次填大于 0 且小于 2147483647 的整数。缺少对应人数时使用 `round`，未填 `round` 时从 1 开始。首轮时点、状态阶段和任务结束条件都使用实际轮号。
- `roundCardCount` 与 `tracker.adjust.cardCount` 使用同一套牌区和定义筛选。开房载入携带的战役牌后，服务器将得出的牌数乘以 `multiplier`，加到按上述规则选定的起始轮次上。开局动作和首轮事件使用计算后的轮次。结果须小于 2147483647，否则开房失败。
- `stats` 支持 `health`（覆盖基础生命）、`healthBonus` 和 `speedBonus`（增减量）。每项可写整数或 `{trackerId, multiplier}`。只影响这个部署组的实例。计数变化立即刷新棋子生命和击败阈值，累计伤害保留。移动行动发点时按当前速度计算。
- `stats.allowMassiveInterior: true` 允许本部署组的巨型棋子进入和占据室内格，适用于部署、移动、放置和换图。未设置时仍禁入。其他组、巨型棋子间的阻挡和格子的室内属性均不变。
- `stats.moveThroughDoors: true` 让本部署组的棋子自愿移动时可穿过关闭的门。门保持关闭，不改变视线、距离、推动或其他组的通行。
- `stats.interactionDamageOnly: true` 只允许棋子承受 `check.damagePerSuccess` 的伤害。攻击、效果、剧本伤害调整和溢出疲劳造成的伤害均为 0。`stats.noDamageRecovery: true` 保留已受伤害，仍可正常恢复疲劳。两项分别按部署组实例生效。玩家用于裁定的 `figure.adjust` 和手动击败入口仍可修正桌面。
- `stats.suppressedEffectIds` 列出该组单位定义上要停用的效果 ID。任务期间按部署组实例生效。同定义的其他组保留这些效果。 剧本可先于效果导入。编号在当前单位定义下没有对应效果时不生效。
- `stats.preventExitAdjacentTo` 可填 `p1` 或 `p2`。该组棋子与指定阵营的在场棋子相邻时不能主动离格或转向。按完整底座逐步检查，进入相邻格后可停下。墙和关门照常阻隔相邻。推动不受影响。
- `stats.blockBonus` 可填整数，默认 0。该组的棋子在自动攻击中防御时，将此修正与防御骰及携带标记的格挡修正相加。
- p1 剧本组可设 `activateAtRoundEnd: true`。该组不参加常规轮转和插入激活。确认部署后，按此时可行动的组生成名单，沿用 `activation.start` 选择顺序并逐组行动一次。离场组跳过，名单清空后才触发轮末条件。期间不能用 `round.end` 再次进入状态阶段。
- 战役中，指挥方的单棋子剧本组可填 `setAsideOnDefeat: true`。棋子在场时，规则伤害的击败前响应处理完仍将击败，或手动修正后确认击败，就将它放在一旁。清除伤害、疲劳、状态、棋子标记和剩余移动点，携带物落在离场占格。多格底座由所属方选格。不会产生击败或全灭事件。
- 暂离时保留组和棋子编号，`groups[].setAside` 为真，棋子无坐标且 `defeated` 为假。此时不能通过普通部署返场。事件可用 `figure` 的 `state: "setAside"` 检查，再以 `deploy` 免费部署原组。实际放置后才解除搁置。未配置时沿用普通击败流程。
- `noReinforce: true` 禁止该剧本部署组增援。`noRedeploy: true` 禁止该组全灭后重新部署。两项可以独立配置。同定义的其他组各自按配置判断。省略时沿用普通部署规则。
- `script.carrierStats` 以任务标记物的 `ref` 为键，每项可填整数 `speedBonus`、`blockBonus`。修正只在棋子持有该标记物时生效。多个标记物的修正相加，格挡修正计入自动攻击的防御掷骰。
- `script.movementLinks` 可填 `[{fromRef, toRef, seat?}]`。可选的 `seat` 限制移动棋子的归属方（`p1` 或 `p2`），不填则双方通用。快照两个方向都带上同一限制。每项引用两个不同的任务标记物，两端都在地图上、公开朝上、未被携带且未失去功能时，单格棋子移动可从任一端直接走到另一端。跨区一步照常检查落格地形、占位和移动花费。可达格和提交的移动路线都用标记当前坐标。`TableView.movementLinks` 也发当前坐标，一条双向连接分别给出两个方向，可用于拼接拖动路径。没有可用连接时省略。具体棋子能否走这一步、能否停在终点，仍由服务端按该棋子的移动规则判断。数格、视线、互动和推动仍按地图本身判断。
- `script.rangedAttackLinks` 可填 `[{fromRegionId, toRegionId, attackerRef?, defenderRef?, accuracy, optional?}]`。两个区域要不同且在同一地图阶段存在，方向不可重复。按顺序匹配当前可见区域，攻击方和目标各有一格在对应区域即命中，取第一条。仅远程攻击生效。至少填一端标记引用，两端都填时必须不同。攻击方可借位攻击棋子、标记物或门，目标借位只适用于棋子。
  - 借位的一方按对应公开标记的当前格计算视线和距离，标记可用条件同跨区移动。`accuracy` 必填整数，表示本次攻击的精度净修正，可为 0。只影响本次攻击，棋子实际位置不变。掷骰记录的 `targetCell` 是测距所用的目标格。
  - 默认必须借位，标记不可用时不能走这条路线。`optional: true` 同时保留合法的原位攻击。有多个合法位置时沿用 `attack.cell`，按选项编号提交，即使目标格相同也要区分借位和原位。
- 初始布置在第一个房间快照提交前完成。正文指定选兵、随机藏标记、付费部署、特殊初始位置时，可在 `instructions` 给指挥官方操作提示。若全组放不下，留下待处理说明及所在区域，由指挥官方摆放。已有场景的地图、门和标记物仍可作为默认布置。

### 任务结构与有限条件

```ts
type Objective = StoryText & { id: string; seat: Seat; audience?: "all" | Seat };
type MissionScript = {
  briefing: StoryText;
  objectives: Objective[];
  regions?: StoryRegion[];
  doors?: StoryDoor[];
  rosterExclusions?: Partial<Record<Seat, string[]>>;
  restDamageRecoveryThroughRound?: number;
  passActivationSeat?: Seat;
  heroDamageRecoveryLimit?: { throughRound: number; cardDefIds: string[] };
  restCost?: { trackerId: string; amount: number };
  setup?: StorySetup;
  events: StoryEventDef[];
  results: StoryResultDef[];
  rewards?: Reward[];
};
type StoryEventDef = StoryName & {
  id: string;
  when: StoryCondition;
  repeat?: "once" | "perRound" | "eachMatch";
  mode?: "auto" | "manual";
  audience?: "all" | Seat | "only:p1" | "only:p2";
  story?: StoryText;
  hint?: StoryText;
  earlyReveal?: StoryText;
  actions?: StoryAction[];
  choice?: {seat: Seat; options: string[]; optional?: boolean; extraThreatCost?: number};
  maxUses?: number;
  threatCost?: number;
};
type StoryResultDef = {
  id: string;
  when: StoryCondition;
  mode?: "auto" | "manual";
  winner: Seat | null;
  story: StoryText;
  rewards?: Reward[];
};
```

`StoryRegion`、`StoryDoor` 和 `StorySetup` 用上一小节结构。`winner: null` 可写无单一胜方的共同结局。事件默认为一次性自动触发。手动事件需有 `hint`，写明时点、选项和人工操作。服务器可按可见前置条件缩小待触发范围。条件本身完全靠人判断时用 `manual`。结束条件也可设 `mode: "manual"`，由指挥官方提交。

普通手动事件的顶层 `when` 为 `round`，或为指向回合开始、状态阶段开始、回合结束的 `timing` 时，服务器在命中时点后将其保留在指挥方的 `story.pending`，换轮和重连后仍可用 `story.trigger` 确认。该提醒不暂停换轮。同一事件未确认时只列一项，重复命中按最近一次的回合登记。确认后按命中回合计算重复限制和相对回合。剧情选项仍走 `action.choice`。

可提前公开的事件用 `earlyReveal` 写给双方看的触发条件和规则。任务简报和结果由各自的字段定义。选定后，`story.revealedEvents` 返回 `{id, seq, title, text}`，其中 `text` 来自 `earlyReveal`。正常触发的记录仍由 `story.events` 提供，按原有可见范围投影。提前公开随原批次保存与撤销。

必须当场选择的剧情在自动事件上写 `choice`。事件执行自身动作后，服务器按 `options` 的顺序列出当前时点满足条件的手动事件。至少有一项时暂停本批次。`action.choice` 使用 `kind: "story.event"`，指定座位看到事件名和选项，其他连接看到 `action.waitingFor`。用 `choice.resolve` 提交其中一项，只有选中的事件执行，随后在同一时点续跑。换轮、激活等操作要等待选完成。待选和原批次一起恢复与撤销。英雄方作答后，两席应读到的结果写在选中事件的 `story`，手动事件的 `hint` 不作公开结果。跳过或结果仅指挥官方可读时，英雄方只收到自己的简短回执。

`options` 填同一剧本中的手动事件编号，每项只填一次。选项事件只从 `action.choice` 提交，普通手动事件仍由指挥官方从 `story.pending` 触发。自动触发事件和选项事件均通过本组待选定义调度，`event.run` 只调用其他事件。换图使用原手动换图入口。

选项事件可写正整数 `maxUses`。服务器按任务房间和选项事件编号累计成功选择的次数，用尽的选项从所有待选中消失。全部用尽时直接续跑，只有一项可用时仍由座位确认。填写 `maxUses` 后，省略选项的 `repeat` 时按 `eachMatch` 处理。填写了 `repeat` 时同时遵守该频率。次数随任务保存和撤销。

`choice.optional: true` 在列表末尾附加「跳过」（`optionId: "$skip"`）。跳过直接续跑当前时点。没有任何可执行项时自动续跑。选项的 `when` 可检查当前门、标记、棋子或计数器等条件。每个候选目标可写成一个带对应条件的手动事件。

选项事件可写正整数 `threatCost`。服务器只列支付得起的选项，在标签上显示费用，提交该选项时扣除威胁。自动事件的 `choice.extraThreatCost` 可写正整数，且至少配置两个选项。第一项执行完后，服务器按当前状态、次数和剩余威胁计算第二轮可选项，已选的那项在同批次内排除。第二轮总价为选项本身的 `threatCost` 加上这笔附加费，可以跳过。两次选择和中间的放置待选随同一批次恢复与撤销。

`restDamageRecoveryThroughRound` 填非负整数。英雄休息可治伤到该轮为止，含当轮。填 0 时所有轮次只恢复疲劳。省略时每轮都可治伤。该设置只影响休息行动。`rest.after` 在每次成功休息后触发。给事件设 `repeat: "eachMatch"` 可处理同一轮内多次休息。

`heroDamageRecoveryLimit` 用于“某轮之后英雄只能靠指定的牌治伤”。第 `throughRound` 轮（含）之前照常。之后英雄的伤害只能由 `cardDefIds` 列出的牌的 `recover` 效果恢复，休息、电、单位能力和其他牌都不再治伤，疲劳照常恢复。非英雄单位不受影响。

`passActivationSeat` 填座位。轮到该方激活部署组时可提交 `activation.pass` 让回对方，不比较双方待激活的组数，也不消耗激活标记。对方没有可激活的组时不提供。

`restCost` 可指定英雄每次休息的计数器费用。`trackerId` 引用开局计数器或战役预设计数器，`amount` 为正整数。费用按计数器基础余额扣除。余额不足时休息按钮禁用，提交操作也会拒绝。扣款、恢复和 `rest.after` 效果随同一批次撤销。

| 条件 `type` | 字段与判定 |
|---|---|
| `all`、`any`、`not` | `conditions` 或 `condition`。组合触发和当前状态。 |
| `round` | `timing: "start" \| "end" \| "statusStart"`。可用 `rounds: number[]` 指定轮号，或用 `eventId, roundOffset` 指定距事件上次触发的轮数。两种都省略表示每轮。 |
| `timing` | `timing: "round.start" \| "activation.start" \| "activation.end" \| "action.after" \| "figure.defeated" \| "round.status" \| "round.end" \| "deploy.windowClosed" \| "rest.after"`。只匹配对应的批次时点。 |
| `moveAction` | 在 `action.move` 发放移动点后的 `action.after` 匹配。可填 `seat` 限定发起座位。花点走格、疲劳换点和插入移动均略过此条件。 |
| `storySignal` | `id` 匹配效果用 `emitStorySignal` 发出的同名信号。可配合 `figure.inside` 的 `byActor: true` 检查发出信号的棋子。信号和棋子随剧情待选续跑，`repeat: "eachMatch"` 可在同一批次的不同信号分别匹配。 |
| `door` | `doorId, state: "opened" \| "interacted" \| "open" \| "closed" \| "removed"`。省略 `doorId` 匹配任一门。`interacted` 匹配 `interact` 成功处理的门，含保持关闭的互动。可和 `mapStage` 组合触发换图。换图后清除本次互动信号。`count` 可指定同一任务第几扇不同的门第一次打开。 |
| `token` | `refs`，`state: "interacted" \| "checked" \| "flipped" \| "removed" \| "present" \| "faceUp" \| "pickedUp" \| "carried" \| "attached" \| "entered" \| "inside" \| "controlled" \| "adjacent"`，可加 `reason, seat, minCount`。区分普通移除、摧毁、拆除和拿取。 |
| `occupied` | `regionId` 或 `refs` 指定的格中至少一格有在场棋子的底座或公开在地的中立人物。不填 `within`。携带中、背面和私有标记物不计。 |
| `figure` | `selector, state: "deployed" \| "setAside" \| "defeated" \| "wounded" \| "withdrawn" \| "evacuated" \| "heroCardsReleased" \| "entered" \| "inside" \| "adjacent" \| "lineOfSight" \| "interacted"`，`interacted` 匹配作为互动目标的棋子，可加 `seat` 限定发起座位。`inside` 和 `entered` 使用 `regionId` 或 `refs`，可加 `within`。可用 `op: "eq" \| "gte" \| "lte", value` 按满足条件的棋子数判断。 |
| `figureDamage` | `selector, op, value`。比较棋子当前累计伤害与非负整数。 |
| `compareFigureCounts` | `left, op, right`。按当前桌面比较两组棋子的数量。可用在互动的 `when`。 |
| `tracker` | `id, op: "eq" \| "gte" \| "lte", value`。 |
| `event` | `eventId`，可选 `timing: "ever" \| "thisRound" \| "now"`，默认 `ever`。 |
| `result` | `resultId`。供奖励引用已选结果。 |
| `storybook` | `storybookId`，用于同场景在不同战役中的结果或奖励。 |
| `manual` | 指挥官方确认才成立。可与可机读的前置条件组合。 |

`figure.selector` 可写 `{groupRef, index?}`、`{unitDefId, seat?}`、`{heroes: true}`、`{seat}` 或 `{carryingRef}`。可追加 `carryingRef` 筛选指定任务标记的携带者，追加 `onMap: true` 筛选当前在场者，追加 `wasDeployed: true` 筛选曾在场者，或用 `wounded: true | false` 筛选当前负伤状态。用 `mobile: true | false` 筛选棋子此时是否有机动，按实际移动规则读取棋子和组的效果。普通条件用 `match: "any" | "all"`，默认 `any`。`all` 要求集合非空。统计数量时省略 `match`。全体英雄负伤包含因伤退出的英雄。

`figure.selector` 还可单用或追加 `claimedRef`，按任务标记引用筛选领取它的棋子。用 `token.remove` 配 `byActor: true, reason: "claimed"` 并省略 `ref` 记录实际互动者。标记离场后仍能判断该棋子负伤、退出或撤离。重新放置同一引用时清除记录。仅有座位的领取记录和缺少棋子编号的旧存档均不匹配。

`figureDamage` 沿用上述棋子筛选与 `match`，支持 `eq`、`gte`、`lte`。无匹配棋子时条件不成立。可用在结算奖励条件中，以 `wasDeployed: true` 读取已撤离棋子的伤害，以 `onMap: true` 限定在场棋子。

`inside` 检查棋子当前占格。判定全体英雄到齐时（`heroes: true, match: "all"`），移动途中的棋子须能在当前底座停留。穿过队友占格时仍会检查 `entered`。`entered` 检查从外到内的变化，普通移动逐步检查，手动摆放或修正只检查起点和终点。使用 `refs` 时，目标是这些引用对应的未被携带标记的格子。各棋子可以抵达不同格子。`within` 默认 0，大于 0 时按数格规则扩展目标。区域不在当前地图或标记都已离场时，空间条件不成立。

`figure` 的 `adjacent` 可用 `regionId` 代替标记物 `refs`。棋子底座到该区域最近格的数格距离须恰为 1。与区域重叠或无法到达均不算相邻。指定全体英雄时按开场登记的英雄检查。

`figure` 的 `inside` 可加 `byActor: true`，只检查本批次的发起棋子是否符合 `selector` 并占据目标范围。适用于移动行动及互动，也包括标记物互动检定失败。剧情待选续跑时沿用同一发起棋子。此用法不能组合人数比较或 `match: "all"`，也不能用作互动入口的 `when`。

`lineOfSight` 用 `refs` 指定观察标记。按当前地图的视线规则检查这些未被携带的在场标记所在格到棋子占格的视线。任一标记能看到在场棋子即匹配，多枚标记看到同一棋子也只计一次。没有可用标记时匹配零枚。

`token` 的 `adjacent` 比较两组地面标记物。`refs` 是要计数的标记，`adjacentToRefs` 是目标。两组都必须引用剧本标记。按当前地图判定相邻，每个标记与任一目标距离为 1 即计一次。被携带或已移除的标记不参与。用 `minCount` 指定所需数量，默认 1。

`adjacent` 用 `refs` 指定一组未被携带的在场标记。按当前地图的相邻规则检查棋子。到任一标记格的距离为 1 即匹配。一个棋子只计一次。

`compareFigureCounts` 的 `left` 和 `right` 都采用与 `tracker.adjust.figureCount` 相同的 `{where, weightBy?}`。用 `weightBy: "heroActivationTokens"` 按英雄组的激活标记总数加权。`op` 可用 `eq`、`gt`、`gte`、`lt` 或 `lte`。互动候选和实际提交都检查当时的棋子数量。

剧本可在 `mobileDistanceEndpointRefs` 列出已有的标记物引用。列出的标记落在阻挡地形时，剧本的标记物控制、棋子与标记物的相邻判定和正式互动允许从该格计距或计距到该格。墙、关门和其他阻挡格照常影响计距。移动和视线按原地形计算。

剧本可另填 `objectSightEndpointRefs`，列出非空的标记物引用列表。标记物在阻挡格上时，攻击该标记物的候选和手动掷骰可量到该格。效果选取标记物或用它作锚点时可从该格或到该格计距、检查视线。剧情条件 `figure.lineOfSight` 也可从该标记物检查视线。只对被引用的标记物实例生效。其他阻挡格、墙和关闭的门照常遮挡。该格仍阻挡移动和经过它的视线，移除标记物不会清除底图地形。互动和控制的计距仍由 `mobileDistanceEndpointRefs` 决定。

`present`、`faceUp` 或 `interacted` 可省略 `refs` 并填写 `defId`。`minCount` 按匹配的在场实例计数，`interacted` 只匹配本批次实际成功互动的标记物。要判断同类标记物已清空，用 `not` 包住按定义匹配的 `present`。

`checked` 在标记物互动检定最终结算后匹配，含完成重掷及成功数修正后的结果。用 `refs` 指定目标，可用 `passed: true | false` 选结果，用 `seat` 和 `selector` 筛选实际检定者。省略 `passed` 时通过和失败都匹配。用 `token.remove` 配 `byActor: true` 可移除该标记并记为检定者所为。失败仍不会触发成功互动的 `interacted` 和 `interact.after`。

`pickedUp` 只在玩家成功拾取时成立。`seat` 和 `selector` 筛选实际拾取者。首次拾取用默认的一次性事件，可用 `token.flip` 翻开标记。暗面任务标记可通过 `script.interactions` 配置拾取资格，翻面前仍只显示暗面。

`interacted`、`flipped` 和 `faceUp` 可加 `defId`，按标记物的实际定义分支。`flipped` 带 `defId` 时只匹配翻到公开正面的标记。`faceUp` 可配合 `minCount` 按已公开翻面数量继续剧情。
`token` 的 `interacted` 可加 `interactionId` 指定成功完成的标记物互动规则编号。选项未确认或检定失败时不触发。可将不同费用的互动分别接到不同事件，用 `figure.place` 移动发起者，或用 `token.move` 移动标记物。前往指定出口时可用 `placement.origin: {kind:"token",ref:"exit"}` 和 `nearest: true`。

`token` 的 `entered` 需要 `refs` 和 `regionId`。本批次的剧情动作 `token.move` 将标记从区域外移入区域时匹配，即使下一步又离开也保留。用 `minCount` 按不同标记计数。每次只记录所选落点，需要逐格触发时连续安排 `pushSpaces: 1`，允许停在原地。原地不动、区域内换格和单次跨越区域都不算进入。

`interacted` 可加 `nearby: {distance, figure}`，检查实际发起棋子与符合筛选的在场棋子的距离。发起者自身满足筛选时距离按零格算。

`roundOffset` 为非负整数，`eventId` 须引用本任务事件。事件触发前条件不成立。若事件在第 2 轮触发，`{type: "round", timing: "end", eventId: "signal", roundOffset: 3}` 在第 5 轮结束时匹配。填 0 匹配事件触发当轮尚未经过的时点。

`token` 的 `inside` 用 `regionId` 检查当前地图区域内地上的标记。提供 `refs` 时按不同的引用计数。省略 `refs` 并提供 `defId` 时，按该定义的实际标记实例计数。`minCount` 默认 1。两种写法都排除正在被携带的标记。

`token` 的 `controlled` 用 `refs, seat, minCount?` 检查地上的任务标记是否由指定座位控制。标记所在格或相邻格有该座位的在场、未失去行动能力棋子，且没有对方棋子时，才算控制。双方都按 `control.check` 排除受限制的棋子。被携带的标记不受控制。

`attached` 用 `groupRef` 限定剧本部署组，用 `refs, minCount?` 检查挂标数量。

`carried` 用 `seat, selector` 筛选在场的携带者。`byActor: true` 要求携带者就是本批次发起互动的棋子。`regionId` 检查携带者的占格是否落在当前地图的区域内。`nearby: {distance, figure}` 检查携带者到另一枚符合条件的在场棋子的距离，`figure` 使用互动资格的筛选写法。区域和距离条件可以同时用。`minCount` 按符合条件的不同 `ref` 数量计。

`opened`、`interacted`、`flipped`、`now` 和阶段转换只在发生时成立。当前状态条件在初始布置后首次检查，之后从不成立变为成立时触发。可组合阶段信号与当前状态，例如轮末某门仍关着。战役 `round.end` 按当前轮号发出 `statusStart`。任务仍进行时加威胁、复位，再停在部署和增援窗口。指挥官方发 `round.statusDone` 后，等轮末激活全部完成才按当前轮号发出 `end`。如任务仍进行，回合加一并发出新轮的 `start`。初始布置之后发出第一轮 `start`。

绑定战役时，指挥官方通过 `group.create` 和 `plan.apply` 自选唯一单位，须已取得该单位的永久部署资格或持有其 `cardId` 对应的牌。未取得的单位列入指挥官方的 `rosterExclusions`，整份不合格方案会被拒绝。剧本指定的初始组、预留组和效果直接授予的组不受这项限制。

`script.setup.sharedOpenSlotLimits` 可按指挥方非唯一单位定义编号填写正整数总份数。启用时必须指定 `openGroupCount`。指挥方通过 `group.create` 和 `plan.apply` 添加的名单内各组共占一个开放名额，其他组各占一个。初始组、预备组和额外组只占份数。移除手动组释放相应份数，移除共享名额内最后一组才释放该名额。整份方案超限时不生效。未配置时保留原手动建组流程。使用 `selectOpenDeploymentGroups` 的剧本仍由剧本选定阵容。

`script.rosterExclusions` 按座位列出本任务不能自行加入阵容的单位定义编号。服务器在 `group.create` 按目标座位校验，在 `plan.apply` 按提交座位校验。方案含受限单位时整份拒绝。英雄方开场选择盟友时，也按 `p2` 的限制分别筛选普通和精英单位。全部受限时跳过盟友待选。剧本布置、剧情部署和存档已登记英雄沿用各自入口。各座位从 `story.rosterExclusions` 读取自己的限制，用于筛选加组和载入方案。省略字段时沿用原操作权限。

`script.openDeploymentExcludedTags` 和 `script.openDeploymentExcludedFactions` 可分别列出选择任务开放部署组时默认排除的单位标签和阵营编号。任务开始效果可用 `setOpenDeploymentEligibility` 忽略其中指定标签、指定阵营或全部阵容限制。忽略阵营限制不影响 `rosterExclusions` 中的单位名单。指挥方手动建组与应用方案同样检查这些限制及任务已放开的条件。指挥方看到的 `story.rosterExclusions` 包含按当前标签和阵营限制排除的单位编号。

### 动作与撤销

`selectOpenDeploymentGroups` 和 `reserveDeploymentGroups` 的 `unitDefIds` 可列出包内全部指挥官方单位定义。每项引用必须存在且不得重复。

`selectOpenDeploymentGroups` 从指定的指挥官方单位中选满 `count` 个名额。每个单位定义占一个名额，同名唯一单位只能选一组。可用 `sharedSlotUnitDefIds` 列出 `unitDefIds` 内的非唯一单位定义。这些定义可以混选和重复选，合计占一个名额。每个共享名额的定义最多选 `maxCopies` 组，默认 256。名额选满后可结束，或继续选择已占共享名额的定义。候选排除已给布置或阵容分配的单位、任务禁用单位及其他模式的单位。`maxCopiesByUnitDefId` 可为共享名额中的指定定义填写总份数，键为单位定义编号，值为正整数。每个指定定义用总份数扣掉已分配给布置或阵容的组数，有余量才可继续选择。配置须提供足量候选。选定的组进入可部署阵容，默认第一次有棋子落位才公开。后续秘密预留会排除已选的单位。启用此操作的任务选完后，指挥官方不能用 `group.create` 或 `plan.apply` 另加组。其他任务仍可手工组建阵容。

`reserveDeploymentGroups` 的候选单位由内容指定，排除已给布置或阵容分配的单位、任务禁用单位和其他模式的单位。有候选时先选一组，之后可结束选择或继续选费用够付的其他组。默认每个单位定义只能选一次。可用 `maxCopiesByUnitDefId` 指定候选中非唯一单位的总份数（1～256）。先扣除已分配给布置、自选和先前预留组的份数。本次每选一组再扣一份并按组付费，用尽即不再列出。选择结束后创建棋子并保存预留组，英雄方看不到组，普通部署候选也不包含预留组。`noReinforce: true` 禁止为这批组增援，`noRedeploy: true` 禁止这批组被全灭后再次部署。两项默认关闭，按组实例记录。

`reserveDeploymentBatches` 沿用同一候选规则，按 `reservationIds` 的顺序逐批选择。默认同一单位定义及同名唯一单位在整次操作中至多选一次。可用 `maxCopiesByUnitDefId` 给候选中的非唯一单位指定总份数（每种 1 至 256）。扣掉已编组和布置预留的份数后，同批和各批共用余量。同种牌只列一项，每选一次扣一份。每一批的费用须落在单批上下限内，各批合计不得超过总费用。候选只包含选中后仍能完成所有批次的单位。达到下限且后续批次可完成时可确认本批。如果当前批次已达下限且没有合法增选，自动进入下一批。若没有任何合法组合，开场会报告配置错误。全部选完才登记，之后可分别引用各批编号整批部署。

| 动作 `type` | 字段与效果 |
|---|---|
| `deploy` | `groupRef, regionId?, cells?, placement?`。放入预备组或按配置部署已定义的组。用 `placement` 时只填 `groupRef`，座位须与组的座位一致。 |
| `deploy.addOpen` | `groupRef` 指向 `script.setup.groups` 中 `seat: "p1", reserve: true` 的组。公开加入备战区，走常规部署流程和费用。已公开的同组再次执行会跳过。可用 `rosterExclusions` 阻止玩家自行加入同定义，剧本动作仍可建立该组。 |
| `ally.reserve` | 仅用于 `setup.actions`。填唯一的 `reservationId` 和非空 `unitDefIds`，候选为 p1 的单棋子独特战役单位。p2 用 `story.reserveAlly` 选择未编组的单位编号。选择公开，棋子暂置，p1 的自选组排除所选单位。 |
| `ally.deploy` | 填上述 `reservationId` 和 p2 的 `placement`。沿用部署选点和 `story.placeCell`，由 p2 控制。成功落位后重复执行无效。 |
| `deploy.openWindow` | `regionId?, regionIds?, nearestToClaimedTokenRefs?, optionalDeployment?, allowInactiveRegion?, unitDefIds?, excludeUnitDefIds?, maxGroups?, allowReinforcement?, exhaustGroups?, strictRegion?, queue?`。在 `setup.actions` 或事件动作中打开剧本部署窗口。 |
| `status.setRules` | `increaseThreat?, optionalDeployment?`。至少填一个布尔值，省略的字段保留当前设置。两项初始为 true。设置随房间保存，并随触发批次撤销。 |
| `deploy.defeated` | `groupRef, index, placement`。在后续剧情中免费重新部署原组已击败的一枚棋子。`index` 从 1 开始，按原组顺序编号。在场、撤离、退出或尚未创建的棋子跳过。落点按普通剧情部署规则选择，保留组和棋子编号，清除伤害、疲劳、状态和旗标。每枚可单独指定起点。此动作不受组的常规增援和重新部署禁令影响，也不解除禁令。 |
| `deploy.reserved` | `reservationId` 和 `regionId` 或 `placement`。按选择顺序部署同一批预留组。指定 `regionId` 时在该区部署，已成功部署的组公开。使用 `placement` 时座位为 `p1`，整批落位后一起公开。 |
| `hero.assignRole` | 事件动作，填 `id, roleLabel`。由 `chooseSeat` 指定的座位（默认 `p2`）在 `story.assignRole` 选择可见的英雄棋子，暂时离图的英雄也可选。可填 `blockDeclarationWhenGuarded: true`，有健康且未失能的同阵营棋子相邻时，敌方不能对该英雄宣告攻击。已有攻击和其他伤害照常处理。剧情条件的棋子选择器可用 `heroRole` 指定岗位编号，不能与组、单位、座位或序号混用。每组按持有的激活标记总数分配，排除已击败、退出或撤离的英雄。重复岗位和无剩余名额时跳过。重置换图清空岗位。 |
| `hero.place` | `unitDefId?, heroId?, offMapOnly?, includeOpeningAlly?, damage?, placement`。用 `p2` 选位。可按存档英雄 ID 限定对象，或用 `offMapOnly: true` 只选坐标已收起的英雄。使用原棋子及其状态，落位后可用 `damage` 增加伤害。剧情事件中可用 `includeOpeningAlly: true` 一并放回最近一次换图收起、仍在图外且由 p2 控制的开场盟友。排除已击败、退出、撤离和剧情固定组。须填写 `offMapOnly: true`，并省略 `heroId`、`unitDefId` 和 `damage`。 |
| `figure.place` | `selector?, offMapOnly?, placement`。为在场棋子选格传送。省略 `selector` 时只移动本批次实际发起互动的棋子。提供时依次移动符合筛选的在场棋子。填写 `offMapOnly: true` 时改为放回入过场、现在不在图上的棋子，用在 `reset: true` 的换图之后，须填写 `selector`，已击败、撤离和从未部署的棋子不算。`allowOccupied` 须为 false。保留棋子的激活、剩余行动、移动点、伤害和状态。待选可重连续跑，并随原互动整批撤销。 |
| `region.setActive` | `regionId, active`，更新部署点是否启用。 |
| `region.reveal` | `regionId`，揭示当前地图阶段中带 `hidden: true` 的区域，恢复其格子、贴图和地图边。操作进入同一批日志和撤销；重复揭示不再产生变化。 |
| `token.place`、`token.remove`、`token.flip` | 放置用 `ref, defId, x, y, faceUp?, audience?, name?, nameZh?`，可用 `placement` 代替坐标。`name`、`nameZh` 是这枚标记在本场的名字，见第 1 节场景标记。动态放置可以省略 `ref`，每次生成新的标记物实例，供重复事件使用。移除用 `ref?, reason?`。省略 `ref` 时移除本批次实际成功互动的标记物，缺少互动目标时动作失败。可省略 `ref` 并加 `byActor: true`，移除检定目标（或无检定时的成功互动目标），并记录实际发起者的座位。翻面用 `ref`。 |
| `token.assign` | `refs, defIds, shuffle?, revealOnAttackOrDamage?`。两份数组须等长，`refs` 为不同的未公开暗面标记。标记和候选定义须是同类普通标记。默认按数组顺序分配正面身份，`shuffle: true` 时服务器先随机打乱定义顺序。格子、实例编号和可见范围随原标记保留。可攻击标记可填 `revealOnAttackOrDamage: true`，分配后指挥方也看不到暗面身份。自动攻击确认目标后、宣告效果前翻开，手动攻击在掷骰时翻开。未成为主目标的标记实际受到正伤害时也翻开。预览和手动修正不翻开。揭示仍受标记原有可见范围限制。 |
| `token.reveal` | `ref?`。翻开指定标记，省略时用当前互动目标。已翻开的标记保持正面。结果沿用标记的可见范围。 |
| `token.carry` | 用 `ref, groupRef, index?` 绑定或转交一枚现有任务标记。用 `ref, byActor: true` 把指定标记交给本批次实际发起互动的棋子，此时省略 `refs`、`groupRef` 和 `index`。也可用 `refs` 转交发起棋子携带的第一枚匹配标记，按 `refs` 顺序选。用 `refs` 时接收者默认是本次互动的棋子目标，也可指定 `groupRef, index?`。写组时省略 `index` 表示组内第一枚棋子。剧本负责配置互动或距离等前置条件。`audience` 设置当前可见范围，`dropAudience` 设置首次掉落时的新可见范围。 |
| `token.claim` | `chooseSeat, tokenOptions: [{ref, when?}]`。按当前桌面条件筛选该座位可见、正面朝上且无人携带的在场标记物。无候选跳过，单项直接拿取，多项由该座位通过 `story.chooseToken` 选择一枚。以标记物实例编号选择，移除原因是 `claimed`，记在选择方名下。 |
| `token.moveEach` | 同上，另填正整数 `spaces`。用 `story.chooseToken` 自选顺序，每枚至多移动一次，选 `done` 结束。落点用 `story.placeCell`，按 `pushSpaces` 算路径。可与棋子同格，不能与列表中其他可见的地面标记同格，包含已经移动或条件不成立的标记物。 |
| `token.dropOn` | `ref, refs`。从互动发起者携带的标记物中按 `refs` 顺序取第一枚，放到 `ref` 指向的地面标记所在格。原标记保留，可再次拾取。无匹配标记或落点时跳过。 |
| `token.consume` | `refs, selector?, reason?, chooseSeat?, damage?`。按 `refs` 顺序移除符合携带者条件的第一枚。默认用互动发起者，也可用 `selector` 选择在场携带者。默认以 `claimed` 记录移除原因和携带者座位。提供 `chooseSeat` 时，从该席可见且携带该席可见标记的符合条件棋子中选一枚棋子。多枚棋子时发出 `story.chooseCarrier` 待选，选项 ID 是棋子 ID。只有一枚时自动选择。零枚时跳过。若填非负整数 `damage`，消费后让同一棋子承受这笔伤害，沿用正常负伤与击败流程。 |
| `token.attachToGroup` | `groupRef, refs`。发起者与指定组的在场棋子互动后，从发起者携带的标记中，按 `refs` 顺序取第一枚并挂到组上。交付时保留标记的可见范围，弃置留待结算。 |
| `token.settleGroup` | `groupRef, index?, refs, damage, reason?`。移除该组上匹配的全部挂标，默认记录 `removed`。用枚数乘以非负整数 `damage`，给指定在场棋子一次伤害。单棋子组可省略 `index`，如棋子已离场则只移除挂标。 |
| `token.move` | `ref, placement`。为已摆在地图上且选择方可见的标记物选新格。标记物被携带、已移除或不可见时，本动作记失败，后续动作照常执行。移动保留原实例和状态。 |
| `object.set` | `target, attackable?, locked?, healthDelta?`。对可攻击物件累加生命时，`healthDelta` 可用整数或 `{trackerId, multiplier}`。生命最低为 1，保留已有伤害、阵营限制和防御。 |
| `door.set` | `doorId, state: "open" \| "closed" \| "removed"`。剧情关闭或恢复门时，跨门棋子推到最近合法空位。多个空位由归属席通过 `story.doorPush` 选格，选完接着执行后续动作。 |
| `door.restore` | `doorId?` 指定一扇门，省略时处理当前地图的全部门。补回已拆除门的地图边及初始属性，伤害从 0 开始。在场门保留已有伤害、锁定和攻防属性。可用 `state: "open" \| "closed"` 同时设置目标门的开关。省略时在场门保留当前开关，补回的门使用地图初值。补回的门沿用本场首开记录。 |
| `map.edge.set` | `edgeId, state: "present" \| "removed"`。移除当前地图上的非门边，或按剧本地图初始属性恢复。 |
| `tracker.set`、`tracker.adjust` | `id, value` 或 `id, delta`。增减值可用整数或 `{trackerId, multiplier}`。`tracker.adjust` 也可用 `figureCount: {where, weightBy?}` 或 `cardCount: {zoneId?, decks?, cardDefIds?, side?, multiplier?}` 代替 `delta`。`figureCount` 按棋盘上的符合条件棋子数增加计数器。`where` 使用棋子条件。`weightBy: "heroActivationTokens"` 时，每名战役英雄按其部署组的激活标记数计入，其他棋子各计 1。`weightBy: "figureCost"` 时，单棋子组按部署费用，多棋子组按每枚匹配棋子的增援费用累计，同伴和缺少费用的棋子计 0。`cardCount` 按当前启用牌区中符合定义筛选的牌数增加计数器，未指定 `zoneId` 时统计所有牌区。`decks`、`cardDefIds` 和 `side` 是定义筛选，`multiplier` 默认为 1。停用牌和没有定义的牌不计入。 |
| `tracker.blockIncrease` | `id, active`。为 true 时暂停计数增长，覆盖状态阶段、剧情、效果和玩家操作。仍允许扣减。为 false 时恢复增长。 |
| `figure.recover` | `groupRef, index?`。清除在场棋子的全部伤害，省略编号时处理该组全部在场棋子。失能棋子同时解除失能并移除该棋子的激活限制，当前激活按基础行动差额调整。未失能棋子的行动限制保留。不会重新部署或改变组的横置状态，需要横置可再用 `group.setActivated`。 |
| `figure.adjust` | `groupRef, index?, damage?, strain?, movementPoints?, conditionsAdd?, conditionsRemove?`。沿用第 7 节的数值与状态语义。`movementPoints` 可填非负整数或 `{trackerId, multiplier}`，给目标棋子增加可保存的移动点。正在激活的棋子立即增加当前移动点，其他在场棋子在下次激活时获得。也可填写 `chooseSeat`、`selector`，由指定座位从符合条件且可见的在场棋子中选择一枚并应用调整。没有候选时跳过，只有一枚时自动选中，多枚时使用可恢复和撤销的剧情待选。选择模式省略 `groupRef` 和 `index`。只填 `selector` 时，自动调整每枚符合条件的在场棋子。自动模式省略 `match`、`groupRef` 和 `index`。同一事件换图后调整时，按新图上的棋子及其当前机动状态筛选。 |
| `figure.grantMovement` | `selector, regionId, movementPoints, chooseSeat?, requireAdjacent?, reduceByAdjacent?, countSpaces?`。配置 `chooseSeat` 时可同时填 `countSpaces: true`，把额度作为可移动格数，经过困难地形等不额外扣点。默认给区域内符合筛选条件的每枚在场棋子指定数额的移动点。可填正整数 `minDistance`，改为只给到区域最近格的距离至少为该值的棋子。按底座和当前地图数格，区域不可达时不发点。`requireAdjacent` 是不带 `match` 的棋子筛选器。发放时只给与至少一枚符合筛选的其他在场棋子相邻的棋子发点。后续移动不重算资格。`reduceByAdjacent` 是不带 `match` 的棋子筛选器，按与受益棋子相邻且符合筛选的在场棋子数量逐枚扣点，最低为零。相邻按地图几何和完整底座判断，每枚只扣一次，排除自身。所有额度在本动作执行时冻结。`chooseSeat` 可为 `p1` 或 `p2`，由指定座位逐枚选择移动，控制权保留。省略时，当前激活棋子直接加点，其他棋子由各自控制方选择。通过 `action.inserted` 花点移动，可跳过，剩余点数在本次插入行动结束时清空。金额写法沿用 `figure.adjust`。 |
| `waitForInsertedActions` | 无参数。等本批规则钩子和插入行动结算完，再从下一步继续剧情动作。可让前一个事件用 `mission.event` 效果排入行动，再由独立的自动后续事件等待并按移动后的位置处理检定。任务已结束时跳过续跑。 |
| `moveAction.reducePoints` | `value` 为正整数。在移动行动的剧情中减少本次发放的移动点。最多减去本次剩余新增点数，保留行动前的余额。选择、移动行动费用及后续剧情属于同一可撤销批次。 |
| `figure.test` | `selector, test: {attribute, requiredSuccesses, onSuccessEventId?, onFailureEventId?}`。在当前剧情时点让指定棋子检定，按结果跟进对应事件。两条分支至少填一条，成功门槛填正整数。可填 `selector.match: "entered"` 和 `regionId` 或 `refs`，并可填 `within`。位置字段沿用 `figure` 入格条件。 |
| `figure.testTargets` | `selector, targetWithin, test: {attribute, requiredSuccesses}`，以及 `targetDefIds, minimumTargetCount` 或 `targetTrackers: [{tokenRef, trackerId, minimumValue, successDelta}]`。按棋子当前底座与标记物格的桌面距离，依次让符合条件的棋子选择一处可及的目标格或目标标记，或跳过，并进行一次检定。普通模式通过时移除所选格的一枚指定标记物，目标格数量门槛按每格实例计数。计数器模式按对应标记的剧情引用读取计数器门槛，通过时调整对应计数器并保留标记。两种模式不能混用，计数器模式的标记引用不能重复，门槛为正数，调整量不能为零。目标按棋子所属座位的可见性筛选。检定和选择沿同一批次保存、撤销。待选 `story.figureTestTarget` 的目标选项带 `cell`，计数器模式还带对应 `tokens[].id` 的 `tokenId`，按钮显示标记名称及计数器数值。 |
| `figure.evacuate` | `selector, regionId?, refs?, within?, movementCost?`。默认让当前占格符合出口条件的在场棋子撤离。指定 `selector.match: "entered"` 时只撤离本批次从出口外进入的在场棋子，沿用进入区域判定，路线中经过后离开也算。`movementCost` 省略时不扣移动点，配置时从每枚实际撤离的棋子扣除对应移动点。当前激活的棋子用当前余额，其他棋子用各自已存的移动点。任一枚余额不足时整批失败。用 `state: "evacuated"` 判定，撤离棋子不能再进场。携带的标记随棋子离场，以 `claimed` 记账。离场状态与批次一起保存和撤销。`TableView.figures[]` 对已撤离棋子发 `evacuated: true`，坐标为空。`evacuatedRound` 是撤离发生的轮次。旧存档仍显示已撤离，轮次字段省略。 |
| `figure.replace` | 用 `groupRef, sourceGroupRef?` 将在场的单棋子剧情组替换成目标单棋子组。省略来源时取本次互动的发起者。可改用 `sourceTokenRef` 从场上剧情标记替换成目标棋子，并用 `owner?` 指定目标控制方。或用 `sourceGroupRef?, ref, defId` 将来源剧情棋子替换成剧情标记，可选 `audience?`、`faceUp?`。待部署目标使用来源落点，标记和棋子之间替换时保留位置。原位站着别的棋子时改放最近的空格，一样近的有几格就发 `story.placeCell` 待选，由控制目标棋子的一方选，中立棋子由 p1 选。来源离场，携带的标记随单位替换交给目标。当前激活可移交给同方目标，保留剩余行动和激活编号。 |
| `group.setOwner` | `groupRef, owner: "p1" \| "p2" \| "neutral"`。改变已建立的剧情组和组内棋子控制方，保留位置、伤害和已用激活标记。变更当前激活组的控制方前须结束其激活。 |
| `group.changeUnit` | `groupRef, unitDefId`。给已在场的剧情组换一张部署牌，例如组内一名棋子被击败后，剩下的改按精英单位算。棋子留在原地，编号、伤害、状态、携带物和激活标记都不变，生命上限和攻防按新单位算，剧本加的生命照旧保留。两种单位的人数和底座必须一致。组里没有在场棋子时跳过。 |
| `group.setActivated` | `groupRef, activated`。 |
| `heroCards.hold` | `decks?: string[]`、`cardDefIds?: string[]`（至少填一项）。将各英雄个人区内、来自指定牌堆或指定定义 ID 的可用正面牌翻至暗面并停用，可同时填写两者。 |
| `heroCards.release` | 在标记物或棋子的互动事件中使用。只将本次发起互动的英雄被暂扣的牌翻回正面并恢复使用。默认即使没有暂扣牌，也登记该英雄已完成取回互动。互动可加 `requiresHeldCards: true`，没有暂扣牌时不提供该互动，暂扣时没有物品的英雄直接视为已取回。取回时恢复装备的常驻生命、速度和耐力加成，横置不取消这些加成。用 `figure` 条件的 `state: "heroCardsReleased"` 配合 `selector: {heroes: true, match: "all"}` 判断开局登记的英雄是否全部完成。只允许英雄选择器。重复互动只记一次，下次暂扣时清空登记。 |
| `objective.set`、`objective.remove` | 增改用 `objective`，移除用 `objectiveId`。 |
| `event.run`、`event.skip` | `eventId`。立即跟进或跳过一次性事件。被调用的手动事件进入等待。 |
| `mission.end` | `resultId`。按指定结果结束任务。 |

`figure.adjust` 可用 `byActor: true` 调整本批次发起互动的在场棋子，包括执行互动开门的棋子。标记物互动检定通过或失败时使用实际检定者。剧情待选解决后仍使用同一个发起者。此写法省略 `groupRef`、`index`、`chooseSeat` 和 `selector`。找不到在场发起者时跳过动作，只给指挥官方记原因。

`byActor: true` 或 `chooseSeat` 指定座位选一枚棋子时，可用 `damageDice: [骰子 ID, ...]` 代替固定 `damage`。最多掷 100 枚已登记的骰，只合计骰面伤害。选目标时先确定棋子再掷骰。只有一枚候选时直接掷骰，没有候选时跳过。掷骰和调整共用本批次，投影使用现有 `Roll.kind: "dice"`，受事件可见范围限制。即使掷出零伤害，动作里的其他调整仍会执行。

`figure.test` 可用于开局动作或事件，例如状态阶段。用 `selector` 指定一枚在场棋子，例如 `{groupRef: "guard", index: 1}`。在进入区域事件中可用 `selector: {seat: "p2", match: "entered"}, regionId: "depot"` 对本批次进入该区域的棋子检定。用 `refs` 时按地上的标记定位。沿移动路径经过目标格也计为进入。匹配零枚、多枚或当前单位面缺少属性骰池时，记一条仅指挥官方可见的原因，接着处理后续动作。

每个电符号计一次成功。检定会使用专注等检定骰修正，不扣行动，也不保留成功数。骰面与结果沿用 `Roll.test`，`ruleId` 为事件编号，开局动作为 `"figure.test"`。结果只在棋子所属座位和事件受众的可见范围内返回，指挥官方可查阅。分支沿用 `event.run` 的重复次数和手动确认语义。仅由分支调用的自动事件可填 `when: {type: "manual"}`，省略 `mode`。状态阶段每轮都要跑的事件和分支填 `repeat: "perRound"`。

剧情组的初始 `seat` 可为 `neutral`，使用未限定阵营的单位定义。桌面上该组与棋子的 `owner` 均为 `neutral`。中立棋子照常占格。互动由 `script.interactions` 授权，双方都可获得授权。中立组没有玩家可发动的激活。

中立棋子默认免受伤害，攻击、能力和效果的操作目标会过滤它。剧情组 `stats.allowNeutralTargeting: true` 可明确允许它作为目标，`stats.allowNeutralDamage: true` 可明确允许它承受伤害。两项独立配置，默认 `false`，随组实例保存、恢复和撤销。承伤例外仍执行已有的伤害免疫及互动检定限定。攻击候选与提交共用目标保护，剧情伤害、范围伤害、互动检定伤害及疲劳溢出共用承伤保护。

中立组可另设 `stats.neutralAttackSeat`（`p1` 或 `p2`），只允许这一方选它为攻击主目标并结算主伤害。与上面两个宽泛开关互斥。爆炸、顺劈和能力仍受保护，相邻健康英雄的免伤照常生效。省略时沿用原规则。

任务组可设 `stats.preventMoveAndAttackUntilEventId`，值为本任务的事件 ID。该事件首次触发前，组内棋子不能主动移动或攻击，包括其他效果给予的插入行动。仍可被攻击或被推动，其他限制照常检查。事件内给予的行动已解除此限制。省略时不限制。

剧情组可设 `stats.protectedByHealthyHero: true`。每次结算伤害时，若与另一枚在场且未负伤的英雄相邻，本组该棋子免受伤害。按当前底座、门和墙判定。该保护不改变目标资格，也覆盖检定伤害和疲劳溢出。

剧情组可设 `stats.strainImmune: true`，本组棋子不会承受疲劳，也不会因此转成伤害。其他伤害照常结算。

效果的条件查询、计数和空间锚点可以读取中立棋子。剧情授权的移动沿用 `figure.grantMovement`。带理由的手动 `figure.adjust` 可直接裁定修正数值。
固定暗面分配可以由 `p1` 剧情待选决定。把分配动作写入各选项事件，并为选项事件设置 `audience: "p1"`。分配结果沿用暗面投影，随房间保存和撤销。随机分配批次撤销后再执行时重新抽取。

剧本部署窗口允许指挥官方分次为备战区的合法组选择部署区或逐枚指定落点，沿用 `status.deploy` 的落点、费用和威胁校验。指挥官方手动或用方案准备的开放组、棋子及建组日志只对本席可见。第一枚棋子落位时整组公开，任务明确公开部署手牌时例外。可用 `group.create` 或 `plan.apply` 准备本方开放组。窗口期间暂停激活和换轮。开场窗口关闭后才触发首轮开始。轮末窗口关闭后才进入下一轮。关闭即恢复当前阶段的常规操作权限。窗口随房间保存，每次部署及关闭分别可撤销。

剧本各地图阶段的静态区域可设 `preventMovementExit: true`。平移、转向、移动连线和推动逐步检查底座。若一步开始时有任一占格在该区内，走完这一步仍须有至少一格留在区内。`QueryReach` 和插入移动按相同规则筛选。带理由的手动修正以及剧本指定的换图迁移沿用其原有校验。

静态区域可填 `confinedUnitDefIds: string[]`。列出的单位在普通移动、推动和插入移动中，整个底座都不能进入区域外的格子，其他棋子照常进出。同一单位写在多个区域时，可活动范围是这些区域合起来。

静态区域可用 `voluntaryMovementDirections` 按控制座位限制主动平移。例如 `{"p1":[[-1,-1],[0,-1],[1,-1]]}` 允许向西北、北、东北走。每项是一步的 `[dx,dy]`，坐标增大为向右、向下。每步出发时底座任一格在区域内，就按该区的方向校验。重叠区域须同时满足。可达格查询、普通移动、插入移动和自愿效果移动共用校验。转向、推动、摆放及手动修正沿用各自的校验。

剧本的静态区域可用 `deploymentUnitDefIds` 填有效单位定义 ID。同一地图阶段中，名单里的单位只可部署或增援到列出它的区域，完整底座都须在这些区域的并集内。区域无需写 `deployment`，启用状态只控制它能否充当部署点。不兼作部署点时该名单可搭配空格集 `cells: []`，表示本区不提供落格。同一单位若没有其他适用区域，则本阶段禁止部署。设 `deploymentExemptMobile: true` 时，当前具有机动能力的棋子不受本区名单限制。剧本部署、状态阶段部署和从备战区直接摆上地图都执行此限制。地图上正常移动和带理由的手动修正不受限制。

`placement` 可填 `{seat, regionId?, strictRegion?, activeDeployment?, origin?, within?, minDistance?, nearest?, visibleFromSeat?, allowOccupied?}`。服务器在当前地图找合法格。格子须可站立且无其他棋子占用，多格棋子底座还须能跨过内部边。区域默认筛锚格。指定 `strictRegion: true` 时必须填写 `regionId`，并且底座每格都要落在该区。`activeDeployment: true` 只从该座位当前启用的部署区选锚格，可与 `regionId` 一起使用。省略区域和部署区限制时，在当前整张地图查找。标记物可和别的标记物共格。标记物使用 `allowOccupied: true` 时也可放在棋子占格。仅 `token.move` 的 `placement` 可填 `ignoreTerrain: true`。计距和落点均忽略格子地形、标记物地形和阻挡地形边。墙、关闭的门和地图空白仍阻挡计距。要允许留在原地，可把移动的标记物填为 `origin`，使 `minDistance` 为 0，并用 `allowOccupied: true`。

距离用数格规则。填写 `origin` 时须填写非负整数 `within` 或启用 `nearest: true`。两项可一起使用。`minDistance` 和 `within` 一起填，默认 0，可填 1 来排除起点。`nearest: true` 只保留到最近起点距离最小的合法格。多枚棋子每次选格都重新计算。起点可以是 `{kind: "cell", cell: [x,y]}`、`{kind: "token", ref}`、`{kind: "openedDoor", ref?}` 或 `{kind: "defeatedGroup", ref}`。标记物须摆在桌面上并对选择方可见。也可用 `{kind: "door", ref}` 取指定门当前仍在场的各段门边两侧，门可开可关。开门起点取本批次刚打开的门两侧。击败组起点取本批次击败前的占格。`visibleFromSeat` 要求该座位至少一枚选择方可见的棋子对目标格有视线。

`token.move` 的 `placement` 可填非负整数 `pushSpaces`。只提供从该标记物当前格沿合法移动路线能抵达的落点。困难地形和路过棋子各按一格算。落点仍检查占位，可用 `allowOccupied: true` 允许与棋子共格。当前格满足落点条件时也可选。连着几条 `token.move` 由同一方推同一枚标记时，选当前格就是停下，后面几条不再问。中立人物标记只填同一座位和 `pushSpaces: 1` 逐格推时，可经过棋子和其他中立人物。经过有人格时不能停下，且剩余步数内必须能走到空格。此配置与 `ignoreTerrain: true` 互斥。

只有一个落法时自动选，多个落法时按 `action.choice.kind: "story.placeCell"` 发给指定座位，默认朝向的选项编号为 `"x,y"`。放标记时 `prompt` 写明放什么、放在哪个区域，例如“把信标放到仓库的哪格？”。用 `pushSpaces` 推标记时，当前那格的选项写“停在这里”，不带 `cell`，前端按普通按钮显示。`prompt` 末尾写还剩几格，可以停时写“最多还能推 2 格”，必须推满时写“还要推 2 格”。零格时本动作记失败，后续动作照常执行。多枚棋子依次选格，已选格计入占用，全部选完才摆放。棋子放置与状态阶段部署的待选给选择方 `placement`。它带当前棋子、从 1 起的顺序和总数，以及按选取顺序排列的零基落点。标记物放置省略此字段。没选完时，后续剧情动作和首轮开始都会等候。待选可重连和重启后续跑，摆放与触发操作同批撤销。

`origin: {kind: "activeDeployment"}` 从该座位当前启用的部署区和有效部署标记取起点。剧本 `token.place` 可用此起点和 `within`。每个格取到所有起点的最短距离，按 `within` 和可选的 `minDistance` 筛选，直接让该座位选落点。此用法只接受范围放置，省略 `nearest`。

剧本 `deploy` 可用 `origin: {kind: "figureCells", cells: [[1,2],[8,3]]}` 和 `nearest: true` 为同组棋子分别指定起点。按组内原顺序每枚一个，可重复，数量须等于单位定义的组员数。跳过已击败或已撤离的棋子时保留其序号。每枚从自己的起点找最近合法格，并列时由部署方选择，全部选完后一起入场。

`figure.place` 可用 `origin: {kind: "splitCells", cells: [[4,7],[7,7]]}` 和 `nearest: true` 把选中的棋子均分到几处起点。各起点分到的棋子数最多差一枚，每枚由放置方在没满的起点附近挑最近的合法格。

剧本 `deploy` 可用 `origin: {kind: "activeDeployment"}` 和 `nearest: true`。每组先选一个起点，整组依次围绕同一个起点找最近的合法落点。起点多于一个时沿用 `story.placeCell`，省略待选的 `placement` 字段。剧本 `deploy` 的距离取棋子底座任一占格到起点的最短距离。区域仍按锚格筛选。

剧本部署可以用 `origin: {kind: "region", ref: "yard"}` 和 `nearest: true`。区域内所有格同时作为起点。先放在区域内，放满后逐枚选择最近的合法格。未揭开的区域不提供起点和落点。此写法不同时填 `regionId` 或 `activeDeployment`。

剧本 `deploy`、`deploy.defeated` 和 `deploy.reserved` 也可用 `origin: {kind: "deploymentRegions", regionIds: [...]}` 和 `nearest: true`。服务器从当前地图上指定座位的这些部署区各取第一个格作起点，允许部署区暂未启用。多个起点时沿用 `story.placeCell`，选项 ID 为 `"x,y"`，省略 `placement` 字段。选好起点后，同一动作的所有棋子围绕它逐枚找最近合法落点。最近格并列时由同一座位选择。空的预留批次直接跳过，后续剧情照常执行。

`deploy.reserved` 使用 `deploymentRegions` 时，可设 `placement.origin.perGroup: true`。每组开始放置时重新选择起点，可以沿用上一组的点。同组所有棋子按该点就近放置，已选格计入占位。整批放完才公开并继续事件。省略时整批共用起点。

`origin.kind: "deploymentRegions"` 可加 `nearestToOpenedDoor: true`。先从本批次刚打开的门两侧数格，只保留距离最近的指定部署点。没有开门信号或所有指定点都数不到时，本动作记作没有可用部署点。距离并列时仍可选择。选定起点后按上述规则找棋子落点。开门事件带的剧情待选解决后，仍可使用同一开门信号。

剧本动作 `deploy.openWindow` 可填 `optionalDeployment: true`，让本窗口触发可选部署专用的能力和 `deploy.optional`。省略时沿用普通剧本窗口。

战役部署、增援和效果放置长方形棋子时，负责落位的一方选择完整底座。把原朝向和宽高互换的朝向一起检查地形、墙和占位。要求最近时按底座最近一格的距离合并筛选，只留最近一层。只有一种落法就自动确定。图上固定的开局布置不变，`rotateOnSetup` 仍指定默认朝向，推动不能转向。

棋子落位选项用 `cell` 表示左上格，`w`、`h` 表示该选项实际占用的列数和行数。同格可有多个选项，按 `id` 提交，不要用坐标去重。原朝向沿用原编号，转向选项在坐标编号后加 `:turn`。效果 `place` 的占格选择沿用序号。旧待选没有宽高时按原朝向显示，仍提交存档中的编号。状态阶段要手选落法用 `chooseCells: true`，旧式直接指定坐标仍按原朝向校验。

战役的 `story.placeCell` 选格待选在 `options[].cell` 返回候选落点，适用于英雄、盟友、剧本部署和标记移动。`story.chooseToken` 的标记选项返回标记当前格，结束移动的 `done` 不带坐标。地图定位读 `cell`，提交仍用选项编号。旧存档里已生成的待选可能没有该字段。

按认领位置选点时，同时填 `nearestToClaimedTokenRefs`（任务标记引用列表）和 `regionIds`（指挥方部署区列表），省略 `regionId`、`allowInactiveRegion` 和 `strictRegion`。在当前地图阶段，从指定标记中取最后一次以 `claimed` 移除、指挥方可见且未携带的标记原位置。各区首格为部署点，按数格规则选最近的启用点，并列时指挥方用 `story.placeCell` 选一个。整次窗口只使用这个点。没有认领记录或可达点时跳过开窗，继续后续动作。

窗口的 `regionId` 默认指向当前地图已启用的 p1 部署区，优先于 `script.statusPlacementAnywhere`。填写 `allowInactiveRegion: true` 时必须指定 `regionId`，可临时使用尚未启用的 p1 部署区。窗口开启期间指挥官方的 `story.deployRegions` 包含该区。地图的 `activeRegions` 保持原状，关闭窗口后按原状态显示和部署。服务器从该区自动寻找落点，手选时可从每枚棋子最近的合法格中挑选。指定 `strictRegion: true` 时必须填写 `regionId`，自动和手选的部署与增援都要求底座每格落在该区。 `unitDefIds` 指定允许部署的单位，`excludeUnitDefIds` 从候选中排除指定单位。两者均填单位定义 ID。 `maxGroups` 为正整数，每次成功部署或增援扣一个名额。达到上限后仍由 p1 确认关闭。默认只开放部署。设置 `allowReinforcement: true` 后，可以按同一区域和单位限制花费威胁补回缺员。设置 `exhaustGroups: true` 后，每次成功部署或增援都会用完该组本轮的激活次数。两项默认 false，随窗口保存和撤销。窗口已打开时再次执行 `deploy.openWindow` 会保留当前窗口和剩余名额。要各开一次的填 `queue: true`，例如一步揭示了两块板，每块各有一次部署。新窗口排在后面，前一个关闭后接着打开，顺序随房间保存和撤销，任务结束时清空。示例：`{"type":"deploy.openWindow","regionId":"storage","allowInactiveRegion":true,"strictRegion":true,"queue":true}`。

剧本动作 `deploy.openWindow` 可选填 `windowCosts: {deploy?, reinforce?, unusedThreat?}`，至少填一项。`deploy` 和 `reinforce` 用非负整数指定整组部署和单枚增援的基础费用，省略时沿用单位费用。增援定价需同时启用 `allowReinforcement`。费用响应继续作用于本次基础费用，电支付不变。`unusedThreat` 为正整数，须同时填写 `maxGroups`。本窗口一次部署和增援都没成功时，指挥方确认关闭才按此数值增加威胁，先结算资源响应，再触发关窗剧情。免费增援也占名额。可用操作的 `baseCost` 给出指定的基础费用，`label` 也会写明，还会写放弃时可得的威胁。客户端读字段，不要从文字里取数字。带 `windowCosts` 的窗口只向指挥官方提示候选方案，英雄方只看实际部署、增援或威胁变化。普通窗口仍公开部署提示。

依赖部署完成的剧情可监听 `deploy.windowClosed`。关闭窗口产生的剧情动作和待选与关闭共用同一批次，在首轮开始或轮末换轮前完成。

事件自带 `story` 时一并揭示。持续规则可以写在剧情或目标里。如果达不到全自动条件，编为 `manual`，可先执行能固定表达的动作，再由玩家按提示处理。摆放和攻击等桌面操作继续使用第 7 节。增援、条件性强制行动和临时修改单位定义可写提示。事件需要解释后再选的选项，由指挥官方确认后只宣读实际选项。

服务器在房间串行处理一次 `Do`。同一时点通常按任务、p1、p2 的顺序运行钩子。攻击时点按任务、攻击方、防守方排序，见第 6 节的效果说明。操作和后续动作改动桌面时检查结果，在状态阶段开始和当前轮末也检查。每次按结果数组顺序取第一项满足的自动结果。没有结果时按事件数组顺序找匹配。结果一旦确定就写日志，停止后续普通钩子，运行任务结束清理，再算奖励预填。全体英雄负伤可用 `figure` 的 `heroes: true, match: "all"` 和 `state: "wounded"` 自动判断。服务器按任务开局登记的英雄逐一检查。退出的英雄仍算负伤。删掉健康英雄的部署组后，条件仍未满足。

每条事件本批至多执行一次，`perRound` 同轮至多一次，`eachMatch` 可在之后的匹配再次执行。导入时检查引用和显式调用环。手动触发或连锁指向已触发的一次性事件时跳过已完成项。若由门动作替代了某个事件，先登记同批的 `event.skip`，再检查开门触发。

指挥官方逐枚部署时（含同伴和遭遇战手选部署），只选来源点、后续还要选格的，不单独记步。每次手选最终落点都单独增加 `seq`，沿用原 `batchId`。撤销一步回到选该枚之前，先前的落点和开门等触发动作保留。整组付费仍在整组落定时扣，撤回最后一枚时一并退还。直接交整组 `cells` 或自动落位不另记步。最多保留最近 50 步。

除此之外，发起操作、事件动作、结局、预填和奖励待选属于同一个桌面批次，日志共享这次 `seq`，用数组顺序展示。无待选时提交后推送一次 `View`。有待选时，每次保存待选或续跑结果后推送同一 `seq` 的新视图。一次 `undo` 撤销整个批次，包括标记、事件记录、已揭示目标、待选和未确认的奖励。重启后恢复该批次的已触发项、待选和已揭示结果。确认结算后沿用第 10 节的结算规则。

### 房间操作和可见范围

| 操作 | 调用方 | 字段和行为 |
|---|---|---|
| `story.trigger` | 指挥官方 | `eventId`。执行当前列为待触发的一项，服务器检查前置条件和重复限制。 |
| `token.interact` | 标记物已揭示给本座位，自动结算时由本席正在行动的棋子互动 | `tokenId, figureId`。记下互动对象、座位和棋子，供条件匹配。 |
| `story.end` | 指挥官方 | `resultId`。按当前任务的指定结束结果收场，便于人工裁定。 |
| `story.doorPlacement` | 激活中的英雄方 | 填 `edgeId` 放门，或填 `doorId` 打开英雄放置的门。每次激活限一次，消耗配置的疲劳。打开后收走门并返还一扇备用门。 |

`token.remove` 在剧本房间可加 `reason`，取值 `removed`、`destroyed`、`disarmed`、`claimed`，日志依次显示移除、摧毁、拆除、拿取，省略时按移除处理。`door.toggle` 可改传 `doorId` 开关整扇门，旧 `edgeId` 照常使用。前端从 `TableView.story.doors` 找门的编号和对应边。

桌面只读提示随当前视图刷新。撤销、读档和重连后按该时刻的公开范围重算。旧内容没标进度时可不显示。

- `TableView.threatPerRound` 按当前威胁等级、增长规则、盟友追加和上限依次计算。私下改变增长规则的剧本、公开区有可改变增量的响应、增长结算中、任务已结束或无法确定时省略。
- `story.result.reason?: "roundLimit" | "heroesWounded" | "objective"` 表示到回合上限、英雄全部负伤或退出、达成目标。双方和旁观者相同。只在自动判定时记下能明确归类的公开条件。旧结局、手动结束、私有或原因不明时省略。
- `story.hasAllHeroesWoundedEnding: boolean` 表示本席已知全体英雄负伤本身就能令指挥官方获胜。为 false 时不按负伤人数推断胜负。旧服务端可能缺此字段。
- `story.protectedFigureId?: string` 指向公开且唯一的保护对象。用该棋子的有效生命上限减去伤害显示剩余生命，不从目标文字猜。无法确定时省略。
- `story.result.reasonText?: string` 是自动判定时记录的公开原因。优先写保护对象被击败或轮末超时。能公开归因为达成目标，且胜方当时只有一条公开目标时，写“达成目标：目标原文”。未能公开区分或旧记录缺失时仍按 `reason` 和结局正文显示。
- `story.roundLimit?: number` 是当前结局条件里的轮末截止轮。多轮可满足的窗口不算。初始上限已在简报公开。随事件改期时，未公开的事件正文不给出新期限。
- `story.objectives[].counts?` 是当前这条公开目标的数量数组。每项带 `kind, label, current, target, op, direction, missing`。例如清空仓库时，`current: 3, target: 0, op: "eq", direction: "down", missing: 3`。上限用 `lte`，下限用 `gte`，恰好等于用 `eq`。`up` 表示还要增加，`down` 表示还要减少。达标时差额为零。多项分别展示，不能据此判定胜负、猜测与或关系或跳过后续互动。
  - `tracker` 可带 `trackerId`，`removed` 带地面上的 `tokenIds`。`wounded` 含已退出的英雄。`inside`、`adjacent`、`deployed` 和 `wounded` 给 `figureIds`，按棋子计数，大底座只计一次。`cells` 是区域格 `[x,y][]`，`adjacent` 只数在区域外且相邻的英雄。可另带 `seat, regionId, regionLabel`。互动目标还可带 `tokenIds` 和行动者可站的 `actorCells`。人数超限时 `shortfalls` 的 `count` 直接读同一项。目标明确公开周边限制时可用 `progressKinds: ["nearby"]`，对应 `noNearby` 或 `noAdjacent`。此时 `nearby` 或 `adjacentEnemy` 的人数目标为零，原缺口的 `limit` 仍是范围格数。检定次数用 `checked`，累计成功数用 `retainedSuccesses`。
  - 仅取当前双方已知的目标及条件。已有明确 `progressKinds` 的公开结局和已关联的公开区域互动可直接给数。不能唯一推导时，作者可在该版目标用 `publicCounts` 列出正文已公开的计数条件，语法与剧本条件相同。支持公开计数器、标记移除、全员负伤、区域人数和在场人数。默认双方可读的英雄目标只按显式声明给数。声明随 `objective.set` 替换，不发给页面，也不参与判胜。未公开、无法辨认或不能确定时整项省略。没有可给的项时省略 `counts`，原进度字段不变。
- `story.progress?: { objectiveId?: string; seat: "p1" | "p2"; label: { text: string; textZh?: string }; done: number; total: number; trackerId?: string; tokenIds?: string[] }[]`。seat 为取胜方。目标或 `objective.set` 的 `progressKinds` 明确标出这一阶段公开哪些结局计数（`removed` 含领取、`wounded`、`tracker`、`checked`、`retainedSuccesses`）。只取本席可见、唯一对应的目标。私有计数器、隐藏标记和不能确定的数量省略。任一和全部条件各项分列，不能相加推断胜负。
  - 数公开计数器时，`trackerId` 对应本席 `trackers[].id`。数移除或领取标记时，`tokenIds` 对应本席 `tokens[].id`，只列仍在地面上的实例。符合条件的已移走标记只计入 `done`。整组已知但没有在地标记时给空数组。总数读 `total`，不能从数组长度反推。
  - 只按当前公开的目标、计数类型和结局条件关联。同席同类目标无法唯一配对时不猜。标记还没出现、或本席还不能辨认整组归属时省略整个 `tokenIds`，看到背面或公开种类不算看到正面。负伤、检定等其他进度不带这两个字段。
- 仅指挥官方收到的 `story.script.tokens` 列出场景中有引用的标记，形如 `{ ref, defId, name, nameZh? }[]`，实例名称优先。内容包仍在场景定义标记。
- `action.choice.waitText?: string` 只给另一席。开场选英雄及其格子时显示“摆放英雄”，双方都已看到对应事件时显示“决定剧情”，战后分配时显示“选奖励”。在公开的攻击选目标、占格、确认、重掷、用电或推开棋子时提示等待原因。缺省只显示等待对方，不推断候选。
- `action.available` 中 `effect.activate` 的 `cardId?: string` 是来源牌实例编号。非牌来源省略，不解析选项编号。

双方和旁观者都能看 `TableView.story.supplyCrates?: { total: number; byHero: Record<string, number>; opened: { heroId: string; cardId: string; used: boolean }[] }`。按英雄 ID 统计还持有的物资箱，领取、花费和撤销都会更新。没有箱子也没有历史时省略。

`opened` 按开箱先后保留开箱英雄的编号、补给牌定义编号和当场是否用掉。跟随撤销回退，日志截断、后来弃牌或花掉箱子不改历史。旧房间可能缺领取人和开箱记录，不补猜。结算箱数以 `total` 为准。

`TableView.story` 发 `storybookId, missionId, missionNo, briefing, objectives, events, result`。已揭示事件含 `id, seq, title, text?, actions`，只有一方看得到的事件另带 `onlySeat`（`"p1"` 或 `"p2"`），其中 `actions` 是当前座位可见的动作摘要。房间日志记录事件名称和触发时点或条件类别。计数器变化带计划增减和实际前后值，私有计数器的明细仅向所属座位显示。剧本里写了 `owner` 的计数器，`trackers` 也只发给归属方（剧本由指挥官方主持，英雄方的它也收得到），双方都该看到的计数器不写 `owner`。标了 `hidden` 的两边都不发。威胁值、威胁等级和胜利分照旧发给双方。支付公开计数器的费用时，归属席不限制战报可见范围。私有计数器的支付明细只发给归属席，内部计数器不发。私有效果仍按原受众限制。目标按 `audience` 过滤，缺省发给所属 `seat`。事件缺省向双方揭示。英雄方在一条事件里既没有正文、没有轮到自己的待选，也没有一条看得见的动作时，整条不发给英雄方，日志里也没有标题；之后出现看得见的动作再一起公开。指挥官方照常看到全部触发记录。事件写 `audience: "p2"` 时指挥官方也看得到，因为剧本由指挥官方主持。要连指挥官方也瞒住，写 `"only:p2"`，事件、日志和其中的待选内容都只发给英雄方，例如英雄方私下看一枚暗面标记的颜色。`"only:p1"` 与 `"p1"` 效果相同。`result` 在结束时才出现，带 `id, winner, story, epilogue?, after?, rewardPreview?`。`after` 是整备提示。第一个任务的 `story.opening` 显示开场。放弃后重开时仍显示开场。

- 剧本可配 `doorPlacement: {afterEventId, reserveTrackerId, edgeCount, strainCost, health, block}`。事件首次触发后，英雄可选择放置或打开一扇门。门由连续的同方向地图边组成，两侧都须为可用格，不能覆盖现有地图边或切开在场大底座。放置时扣一扇备用门，门上锁，`health` 可取固定正整数或按计数器计算，`block` 给固定格挡。摧毁门不返还备用门。换图时收走已放置的门。剧本恢复原门时，收回与原门重叠的已放置门并返还备用门。
- 可用时，英雄方收到 `TableView.story.doorPlacement: {edgeCount, strainCost, edgeIds, doorIds}`。`edgeIds` 是每个合法放置位置的起始边，`doorIds` 是可打开的已放置门编号。放上地图后由双方通过 `story.doors` 看到，并沿用现有门的攻击入口。

- `TableView.story.revealedRegions?: string[]` 向双方公开当前地图阶段已揭示的隐藏区域编号。含隐藏区域的剧本中才发送。桌面地图本身只包含已揭示的格子、贴图和门边。
- 剧情部署战报按任务指定或实际选中的部署点、标记或门记名。只限制落格的区域不算起点。英雄返场写实际落格。`summary` 每组写“部署 步兵 ×3，从入口进场”，本席看不到点名时只写“部署 步兵 ×3”。多组用句号连接。可见的移动和部署可报实际行列，从 1 开始计数。部署的 `text` 保留实际落格，指挥方专属的起点名只出现在指挥方的摘要和明细中。
- `TableView.story.deployRegions?: StoryRegion[]` 按座位列出当前地图阶段已揭示且启用的部署区。指挥官方部署区仅发给 p1，英雄入口仍公开。公开战报不引用指挥官方部署区名称。仅用作剧情落点的区域也可设置 `privateName: true`，对其他座位隐藏区域名称。可见区域，保留区域的名称、格子和部署定义。窗口指定部署区时，p1 视图里的本方部署区只列该区。换图后按新阶段重新计算。非部署区和 `activeRegions` 仍只随指挥官方的视图发送。
- 只有绑定在本存档 `p1` 的连接收到当前任务的完整 `script` 和 `pending: [{id, title, hint}]`。英雄方收到公开或已向自己揭示的事件、剧本文字、目标、结果和候选任务。未部署的预备组、暗面朝上标记物的正面也只发给指挥官方。未入座连接只获公开信息。桌面、日志、错误和推送都按同一可见范围处理。
- 公开包保存时，若提交的地图与当前公开地图完全相同，服务器用原地图校验和保存，保留未揭示的区域。改动过的地图仍按提交内容校验。
- 普通内容包 GET 发送书的目录字段和主题图片，省略书的 `flow` 和场景的 `script`。地图、场景备注和公开初始布置沿用现有字段。暗面初始标记省略 `defId` 和 `attackable`，格子和朝向仍公开。没有剧本的场景同样省略暗面标记的定义。保存公开版本时按格子找回原定义，可以删除暗面标记，移动或新增要通过 ZIP。完整剧本随内容包 ZIP 导入和导出。首版编辑器不编辑剧本。

### 存档和奖励预填

角色起始牌、任务间整备及结算卡牌奖励见第 12 节。

- `POST /api/campaigns` 启用故事书时加 `storybookId, seat, heroes: [{id, unitDefId, name, nameZh?}]`。须选 2～4 名英雄，否则返回 400 和“战役需要 2～4 名英雄”。服务器把请求头 `X-Player-Id` 中的创建者 UUID 绑定到所选座位。固定 `p1` 为指挥官方，`p2` 为英雄方。另一座位可凭第 12 节的入席邀请绑定，也可在该存档的房间内第一次有人成功 `TakeSeat` 时绑定。服务器校验两人不同，并把检查和首次绑定作为一次写入。
- 存档房间按绑定自动恢复本人座位。两座绑定后，`TakeSeat` 只允许回到本人座位。`LeaveSeat` 和断线保留存档的绑定。服务器保存内容包版本和书的快照。对外只发座位占用及本人座位，沿用第 8 节的公开标识。战役存档的剧本状态由已绑定的参与者用 `X-Player-Id` 读取和写入。
- `POST /api/rooms` 对该类存档改用 `campaignId, missionId` 选择任务，服务器按书找场景并检查当前流程和选择方。存档详情带 `story: {storybookId, active, played, next, choicesBy?, sideChoices?: string[], campaignWinner?}`。每个已结算条目加 `missionId, resultId, winner, stepId, nextStepId, rewardPreview?`。服务器保存当前节点、已登记支线候选、待打强制任务队列、分支记录和已确认奖励。归档未结算房间可重开同一任务，按第 10 节保留中止记录。
- 未启用第 12 节支线牌堆时，`PUT /api/campaigns/{id}/story/side-choices` 提交 `{missionIds}`，由任一已绑定的参与者在无活跃房间时登记。非空列表按当前可选支线取交集，并在存档详情的 `story.sideChoices` 返回已登记的候选。`missionIds: []` 清除登记，省略响应中的 `sideChoices`，`story.next` 恢复为当前全部可选支线。实际选关仍由 `chooseBy` 所指的玩家在开房时决定。开房或结算与流程写入串行。结算成功后才推进节点、公开符合条件的下一步并存下分支。
- `Reward` 为 `{seat, kind: "value" | "item" | "note" | "agendaDraw" | "earnedVillain", name, nameZh?, amount?, unit?: "fixed" | "perHero" | "eachHero" | "perTrackerStep", trackerId?, step?, cardDefId?, unitDefId?, group?, heroId?, heroUnitDefId?, chooseHero?, chooseCardDefIds?, when?, text?, textZh?, mayDefer?, optionalAgendaDraw?}`。`fixed` 是一次固定量，`perHero` 按开场登记人数乘算并记团队总值，`eachHero` 分别写到每个英雄组，`perTrackerStep` 按计数器满 `step` 的次数乘算。`heroUnitDefId` 适用于英雄方的结构化奖励，服务器按开场登记的英雄单位定义映射到战役内英雄 ID。物品引用已有卡定义。`earnedVillain` 仅供 `p1` 使用，`unitDefId` 指向 `mode` 为空或 `campaign` 的 `p1` 单位定义，数量只能为一且不能带其他结构化字段。结构化资源、奖励牌和额外议程抽牌见第 12 节。
- 结束时服务器按清理后的快照计算通用奖励、结果和实际尾声的增加值，第一次结算还计入故事书的开场奖励，生成 `rewardPreview: {sides, notes, calculations?, earnedVillainUnitDefIds?}`。其中 `sides` 是可编辑的双方结算后资料，`notes` 是说明文本数组，`earnedVillainUnitDefIds` 是本批次要永久加入 `story.earnedVillains` 的单位定义编号，预览中按编号排重。`calculations` 每项为 `{text}`，列出奖励来源和计算，例如每名英雄的金额和人数。私有奖励和计数器的明细按座位过滤。历史预览也可带该字段。结算成功后，房间同一批日志列出余额、数量变化、发放的卡和新增的永久单位，私有卡只向领取座位显示。故事奖励的永久单位仅在确认 `campaign.settle` 时写入，任务撤销不会写入，任务奖励来源牌编号为空。该名单与起始牌及整备购牌取得的单位共用，按单位定义编号排重，后续开放部署组沿用同一名单。自动结束用第 7 节的待选处理接收者和延后领取。确认用既有 `campaign.settle` 提交双方最终绝对值，一次事务写桌面结果、资料、历史和流程。同一个 `requestId` 重试复用结果，该房间只入账一次。手动 `story.end` 可用于人工裁定，仍在结算时指定接收者。普通战役继续用第 10 节的手动结算。
- 本房间同步议程、扣款或绑定座位使存档版本前进时，未结算的任务按同步后的存档重算奖励预览和待选。旧房间读回时，只有战役仍指向该房间且预览版本落后才重算。使用最新预览的 `campaignVersion` 和奖励编号确认，旧版本提交仍会被拒绝。
- 房间外修改存档后，用旧版本确认仍返回 `campaign_version_conflict`。若战役仍指向本房间且奖励预览已过期，服务器会重算、保存并向两席推送新预览，玩家核对后可以再次确认，无需重启。已结算的房间不会重算。

### 战役推进

- 确认结算时，服务器按当前节点的 `byResult` 匹配任务结果。没有匹配时用节点的 `next`。存档记录任务胜方、结果、下一节点及可选的任务尾声 `tasks[].epilogue`。同一战役内已结算的任务不能再次开启。强制任务按 `story.forcedQueue` 的顺序完成，再回到原定节点。队列会移除重复项及已结算任务。放弃房间保留本节点，跳过支线按 `skipTo` 推进并记录座位。
- 无活跃房间时，`story.nextKind` 可为 `mission`（固定下一关）、`forced`（强制任务）、`choice`（分支）或 `epilogue`（战役结束）。固定及强制任务使用 `story.next[0]` 开房。开房按任务定义布置地图，任务内耗用从新桌面开始。角色进度和持有牌继续从存档读取。两个开房入口都使用第 12 节的关前整理方案。
- 启用整备的故事书可在非首个选关节点加 `reserveStepId`。指向自身时，进入该节点前先选定一关或按 `skipTo` 跳过。也可从固定去向的支线节点指向紧随其后的主线选关节点，先定主线，再按原顺序打支线。只在启用此配置的任务结算及其连续跳过时产生关末待选。旧存档已过关末的节点沿用开房时选择。
- 确认结算后、开始整备或开强制任务前，指定座位收到 `story.choice`。沿用 `kind: "campaign.preparation"`，以 `id` 前缀 `reserve:` 区分关末选关。主线提示“请选择下一张剧情任务，选定后不能更改”，可选任务提示“请选择要插入的任务，或跳过”。`options` 为 `{id:"mission:<任务编号>",label:"任务名"}`，可跳过时另有 `{id:"skip",label:"跳过"}`。本席 `preparation.choiceRequired=true`。另一席只见 `story.waitingFor` 和选项数。此时没有整备轮，`story.next=[]`，不提供 `nextKind` 或单独跳过入口。
- 沿用 `POST /api/campaigns/{id}/story/choice` 提交 `{version,choiceId,optionId}`。选任务和跳过均返回更新后的战役存档，不开房。按返回值继续显示待选，直到整备或强制任务出现。跳过不发奖励、不多开整备。已选任务跨支线和强制任务保留，到达该节点后按固定任务开房。
- 待选期间整备写接口返回 HTTP 409，正文 `{"error":"请先完成关末选关"}`。版本过期仍按原冲突格式返回。开房也被挡住。普通支线和未标记的选关沿用原行为。
- 未在关末定下的任务，整备完成后由指定座位选择。`story.choice` 给出 `id, kind, prompt, optionCount, options`。支线为 `campaign.sideMission`，主线分支为 `campaign.nextMission`。另一方收到 `story.waitingFor` 和选项数量。用 `POST /api/campaigns/{id}/story/choice` 提交 `{version, choiceId, optionId}`。任务选项直接开房并返回 `{roomId, code}`。有 `skip` 选项时，提交该项推进节点并返回更新后的存档。刷新或重启后从存档读取当前待选，版本过期时重新读取。旧开房和跳过入口沿用原校验。
- 关末选定后，双方的 `story.reservedMissionId` 都返回选定的任务编号。中间打支线、强制任务、进入选定的任务或放弃后重开时保留，直到该任务结算。未选定、跳过或没有登记选择的旧存档省略此字段。等待对方选关时，`story.choice` 只有 `optionCount`，`next` 为空且没有 `nextKind`。等待对方领取终局延后奖励时不发 `story.choice`。
- 最后一个节点和强制队列结束后，存档进入尾声。优先用路线给出的 `campaignWinner`，否则沿用终局路线对应任务的胜方。尾声正文用 `story.epilogue` 返回，由路线提供。
- `campaign.settle` 在写存档和房间快照的同一事务里执行 `RuleTiming.CampaignSettle`。钩子日志共用结算的 `seq` 和 `batchId`。钩子失败则回滚。跨任务选择在结算完成后由战役页处理。

### 示例

书里的仓库巡视开北门后增援。英雄清走补给箱即胜。这里省略包里已有的地图、单位及标记物定义。

```json
{
  "id": "depot-patrol",
  "name": "Depot Patrol",
  "nameZh": "仓库巡视",
  "mapId": "depot",
  "script": {
    "briefing": { "text": "Recover the supply crate.", "textZh": "回收补给箱。" },
    "objectives": [
      { "id": "hold", "seat": "p1", "text": "Hold the depot.", "textZh": "守住仓库。" },
      { "id": "retrieve", "seat": "p2", "text": "Take the crate.", "textZh": "拿走补给箱。" }
    ],
    "regions": [
      { "id": "north", "name": "North Entrance", "nameZh": "北门入口", "cells": [[0, 0]], "deployment": { "seat": "p1", "active": true } }
    ],
    "doors": [{ "id": "north-door", "edgeIds": ["v:1,0"] }],
    "setup": {
      "groups": [{ "ref": "reserve", "unitDefId": "u-infantry", "seat": "p1", "reserve": true }],
      "actions": [{ "type": "token.place", "ref": "crate", "defId": "t-supply", "x": 1, "y": 0, "faceUp": true }]
    },
    "events": [{
      "id": "reinforcements",
      "name": "Reinforcements",
      "nameZh": "步兵增援",
      "when": { "type": "door", "doorId": "north-door", "state": "opened" },
      "story": { "text": "Infantry arrive at the north entrance.", "textZh": "步兵抵达北门入口。" },
      "actions": [{ "type": "deploy", "groupRef": "reserve", "regionId": "north" }]
    }],
    "results": [{
      "id": "supplies-recovered",
      "when": { "type": "token", "refs": ["crate"], "state": "removed", "reason": "claimed" },
      "winner": "p2",
      "story": { "text": "The crew recovers the supplies.", "textZh": "小队拿回了补给。" },
      "rewards": [{ "seat": "p2", "kind": "value", "name": "Credits", "nameZh": "信用点", "amount": 20 }]
    }, {
      "id": "depot-held",
      "when": { "type": "round", "timing": "end", "rounds": [5] },
      "winner": "p1",
      "story": { "text": "The infantry hold the depot.", "textZh": "步兵守住了仓库。" }
    }]
  }
}
```

```json
{
  "id": "freight-route",
  "name": "Freight Route",
  "nameZh": "货运路线",
  "intro": { "text": "A crew investigates a missing shipment.", "textZh": "一支小队调查失踪的货物。" },
  "sides": {
    "p1": { "name": "Depot Guard", "nameZh": "仓库守卫", "color": "#87483F", "emblem": "demo-guard-emblem", "background": "demo-guard-background" },
    "p2": { "name": "Recovery Crew", "nameZh": "回收小队", "color": "#35636C", "emblem": "demo-crew-emblem" }
  },
  "background": "demo-depot-background",
  "missions": [{ "id": "patrol", "scenarioId": "depot-patrol", "kind": "intro" }],
  "flow": {
    "start": "opening",
    "steps": [{
      "id": "opening",
      "kind": "mission",
      "missionId": "patrol",
      "byResult": {
        "supplies-recovered": { "next": null, "campaignWinner": "p2" },
        "depot-held": { "next": null, "campaignWinner": "p1" }
      }
    }]
  }
}
```

### 扩展书补充

#### 同一任务内揭图和换图

`MissionScript` 可加 `mapStages?: StoryMapStage[]`。开局阶段的 ID 固定为 `initial`，使用场景 `mapId`、`script.regions` 和 `script.doors`。后续阶段各自提供切换完成后的整张地图。

```ts
type StoryMapStage = {
  id: string;
  map: MapDef;
  regions?: StoryRegion[];
  doors?: StoryDoor[];
};
type StoryMapSwitch = { type: "map.switch"; stageId: string; reset?: boolean; restoreDoors?: boolean; offset?: [dx: number, dy: number]; offsetRegionId?: string; offsetRotation?: 90 | -90; stowTokensInRegionId?: string; tokenLandings?: Record<string, [x: number, y: number]>; departingRegionId?: string; departingLandingRegionId?: string; factionAdjustments?: Record<string, { damage: number; strain: number }>; ownerAdjustments?: Record<string, { damage: number; strain: number }>; nearestLanding?: boolean };
type StoryMapMoves = {
  seq: number;
  figures?: { figureId: string; cell: [number, number] | null }[];
  tokens?: { tokenId: string; cell: [number, number] | null }[];
};
```

- 阶段 ID 在本场唯一，后续阶段的 `map.id` 等于阶段 ID。地图用第 2 节格式，尺寸、地形、边、贴图都按目标阶段填写。追加区域、替换板块及滚动地图都预先拼好各个布局。连接口或朝向有多个合法布局时，为各布局写对应的手动事件，由指挥官方选本次实际的一项。
- 阶段地图只写在 `script.mapStages` 里。地图内的资源依第 6 节解析和导出。普通内容包 GET 发开局地图，省略后续阶段及其资源引用。整个房间都使用当前阶段的地图，格子、边、门名和贴图跟随 `TableView.map` 与 `story.doors` 更新。`story.mapStageId` 在有阶段的任务里发给所有连接，只给当前阶段。待触发事件、后续地图和提示随完整剧本仅发给绑定的 `p1`。已落桌对象仍按原有座位和暗面规则投影。测量、移动辅助和标点也只使用当前地图。
- 切换后使用目标阶段的区域和门。相邻两次快照都定义的同 ID 部署区保留启用状态，其余按目标阶段初值启用。相同门 ID 且边集合相同的门组保留开、关或已拆除状态，包括已拆除的边。其余门按目标地图初始化。`reset: true` 时所有区域和门按目标阶段初始化。不同的门使用不同 ID，首开记录按门 ID 在本任务内累计。
- `restoreDoors: true` 时用目标阶段的定义布置全部门并恢复已拆除的门。目标阶段可承伤的同编号门继承原阶段在场门的伤害。门的边、开关、攻防和锁定使用目标阶段的设置。棋子和标记物的落点按下文处理。
- 条件 `{type: "offsetClear", eventId}` 检查指定事件的换图动作是否会使棋子重叠。事件首个动作须为指定 `offsetRegionId` 的 `map.switch`，不设最近落点或离场区域。按完整底座平移或旋转，跨界棋子留在原格。来源区域不存在或目标是当前阶段时不匹配。只预查占位，实际换图仍校验地形和标记物。
- 条件可加 `{type: "mapStage", stageId}`，判断当前阶段，支持 `initial`。门、区域的条件只检查当前阶段内声明的对象。暂未出现的门也不会匹配 `removed`。同一 ID 可在多个阶段表示同一处部署区或同一扇门。导入时按阶段检查每张地图、区域格子和门边，检查剧本的地图引用至少存在于某个阶段。开局布置必须引用开局地图，切换事件跟在换图之后的坐标和地图引用必须在目标阶段有效。其他事件可用 `mapStage` 限定有效阶段，动作执行时检查当前地图和引用。
- `map.switch` 写在事件的第一个动作，每个事件至多一次，目标须与当前阶段不同，也可切回 `initial`。自动事件在条件满足时换图，落点按本节的剧本设置和默认规则处理。需要恢复已毁门时填写 `restoreDoors: true`。手动事件由指挥官方用 `Do({type: "story.trigger", eventId, mapMoves?})` 触发。只有含 `map.switch` 的事件接收 `mapMoves`。提供该字段时，`seq` 必须等于当前桌面的 `seq`，棋子和标记物的 ID 分别指当前地图上的实例且各填一次。省略 `mapMoves` 时按剧本设置和默认规则处理所有实例。自动事件落点无效时整批失败，可修正桌面后重试原操作。
- 场上棋子和标记物的默认落点为 `[x + dx, y + dy]`。`offset` 缺省时取 `[0, 0]`，导入时检查该字段由两个整数组成。同一事件的后续动作仍使用目标阶段的坐标。指定 `cell` 时直接使用该目标格。棋子的 `cell: null` 表示回备战区，标记物的 `cell: null` 表示从旧地图收起。`reset: true` 时忽略偏移，未指定落点的场上棋子和标记物分别回备战区及收起。保留或移动的实例沿用 ID、引用、归属、状态和可见性。回备战区的棋子也沿用这些数据。清图和迁移只更新布置状态，轮次、计数器、任务进度和已揭示剧情随房间延续。
- 填写 `offsetRegionId` 时，偏移只用于完整占格都在来源区域内的棋子，以及格子在区域内的标记物。区域使用切换前阶段声明的 `cells`。其余对象使用原坐标，显式 `mapMoves` 优先。该字段要求填写 `offset` 且关闭 `reset`。导入时区域须在至少一个可用的来源阶段中声明。切换时当前阶段须有该区域。
- `offsetRotation` 只和 `offsetRegionId`、`offset` 一起用，不能同时设 `departingRegionId`。先旋转再平移。顺时针 90 度把每格映到 `[dx-y, dy+x]`，逆时针 -90 度映到 `[dx+y, dy-x]`。完整底座随区域旋转，宽高互换，取旋转后左上格为锚点。跨区域的底座保持原状。显式落点覆盖锚点，保留旋转后的宽高。标记物仍优先使用手动落点和剧本指定落点。缺省只平移。
- 填写 `stowTokensInRegionId` 时，切换前收起该来源区域格内未被携带的标记物。检查位置时使用偏移前的坐标。`mapMoves.tokens` 和 `tokenLandings` 优先。该字段要求关闭 `reset`，导入时区域须在至少一个可用的来源阶段中声明，切换时当前阶段须有该区域。收起操作只改变布置，可随换图一起撤销。
- `tokenLandings` 按剧情标记物引用指定目标格，只迁移换图时仍在桌上的实例。导入时检查引用已定义、坐标是目标地图的有效格。手动提交的 `mapMoves.tokens` 优先，其次用 `tokenLandings`，其余标记物按收起、重置和默认落点规则处理。
- 指挥官方的 `story.pending[]` 在手动换图事件上可带只读 `tokenLandings`，以桌面标记实例 ID 为键，值为目标格 `{x, y}`。只列当前在场且对该座位可见的指定标记。没有匹配项时省略。
- 填写 `departingRegionId` 时，换图前检查完整占格与来源区域是否重叠。位于区域内且阵营出现在 `factionAdjustments` 中的棋子，在迁移前按该阵营设置增加伤害和疲劳。若伤害使棋子离场，该棋子不再迁移。调整数不能为负数。区域引用须在来源阶段有效，且不可与 `reset` 同用。
- `ownerAdjustments?: Record<string, { damage: number; strain: number }>` 可改为按棋子当前控制方 `p1` 或 `p2` 结算同一离场调整。需填写 `departingRegionId`，两种调整只配一种。
- `departingLandingRegionId?: string` 限制离场棋子的完整底座留在目标阶段的指定区域。须同时填写来源离场区域并启用 `nearestLanding`。先安排其余棋子的正常落点，再从离场棋子加过 `offset` 的坐标找该区域内最近的合法空位。距离计算使用整个偏移量。手动指定坐标也须满足区域限制。
- 填写 `nearestLanding: true` 时，默认落点无效的棋子或标记物会从其平移后的默认位置开始，按切比雪夫距离寻找最近的有效落点。距离相同时依次选择行号、列号较小的格。棋子按完整底座避开已占格子，并应用目标阶段的地形、地形例外和该棋子的机动状态。先保留原地不动的棋子，再安排有效的平移落点和手动落点，最后按桌面中的棋子顺序逐枚就近放置。巨型棋子在指定范围内找不到合法落点时，仅在这次自动找位时忽略室内禁入再找一次。仍然放不下则收回备战区并记入战报。手动指定落点和后续移动仍受原有限制。关闭该选项时，无效落点会使整批操作回退。
- 桌面视图的 `figures[].mobile` 为只读字段，服务器按换图时的同一判定返回当前机动状态。有机动时返回 `true`，否则省略。
- 每个留下的标记物格及棋子的完整占格必须在目标地图的有效格内。标记物可以和棋子同格。手动指定的棋子落点与其它已保留落点重叠时，整批回退并返回“落点被占”。偏移或指定落点在新地图外时，整批回退并提示指定位置或收起。指挥官方可通过 `mapMoves` 改落点或收起。权限、地图和实例查询错误沿用本节的可见范围。
- 新板块上的标记、部署组及目标更新用同一事件后续的已有动作。切换只更新当前状态，可与 `mapStage` 一起触发后续事件。换图迁移本身不产生走进区域、开门、击败或移除标记物的操作信号。旧地图收起的标记物也不新增任务中的 `removed` 记录。需要同时记录撤离、伤亡或目标销毁时，用相应的剧本动作或人工确认。
- 公开动作摘要和日志写“切换到地图「北侧仓库」”，名称从目标地图取，沿用中文优先。换图日志和当前地图一起公开。其他动作逐条按本节过滤。发起操作、换图、迁移、后续动作和结局沿用同一 `seq` 和同一批撤销。一次 `undo` 恢复旧地图、门、区域、实例位置和可见剧情。服务重启从最后的房间快照恢复当前阶段。

例如仓库入口解锁后，指挥官方触发以下事件。东侧货仓的组合图已写在 `script.mapStages` 中。默认保留入口处的补给小队与地上的箱子。

```json
{
  "id": "reveal-east-storage",
  "name": "Open east storage",
  "nameZh": "打开东侧货仓",
  "mode": "manual",
  "when": { "type": "mapStage", "stageId": "initial" },
  "hint": { "text": "Confirm the crew has unlocked the hatch.", "textZh": "确认小队已解锁舱门。" },
  "actions": [
    { "type": "map.switch", "stageId": "east-storage" },
    { "type": "token.place", "ref": "supply-east", "defId": "t-supply", "x": 3, "y": 1, "faceUp": true }
  ]
}
```

#### 主线选关和跳过可选任务

- `kind: "choice"` 节点的候选可全是 `kind: "side"` 的支线，也可全是 `kind: "story"` 或 `"finale"` 的主线任务。未在关末定下时，两类候选均按现有的 `next` 和 `choicesBy` 发给存档参与者，并由 `chooseBy` 指定的座位开房。支线候选登记只作用于支线选关，主线选关使用节点的候选。选中的任务沿用现有房间日志、任务记录和结算语义。开房后放弃或房间内撤销时沿用第 10 节。
- 支线选关节点可加 `skipTo?: string`，指向本书的后续节点。任务打完仍依本节点的 `byResult` 或 `next` 推进。导入检查跳过目标存在，连续的跳过链接不能成环。
- 关末已选定的任务不能再跳过。其余可跳过节点用 `POST /api/campaigns/{id}/story/skip` 提交 `{stepId}`，返回更新后的存档详情。仅该节点 `chooseBy` 所指的已绑定玩家可跳过。服务器检查当前步骤及 `skipTo`，且没有活跃房间、强制队列已清空。可打候选为空仍可跳过。步骤已经推进、活动房间和未清空的强制队列返回 HTTP 409，座位不符返回 HTTP 403。
- 跳过与开房、结算串行。一次存档写入清除本步登记候选、记录跳过并推进当前节点。跳过没有任务记录、奖励、尾声或该任务后的整备提示。双方看到更新后的 `story.next` 与 `choicesBy`，以及按发生顺序排列的 `story.skipped?: { stepId: string, by: "p1" | "p2", afterTasks: number }[]`。其中 `by` 是该节点 `chooseBy` 指定的跳过座位，`afterTasks` 是跳过时已有的任务记录条数，包含中止记录。节点写了 `skipStory: {text, textZh?}` 时，跳过记录另带 `story`，是只有跳过才读的那段剧情，例如 `{"text":"You take the short road.","textZh":"你们抄了近路。"}`。`skipStory` 要和 `skipTo` 一起写。界面按 `afterTasks` 把跳过插入任务历史，并用 `by` 显示“英雄方跳过可选任务”或“指挥官方跳过可选任务”。快照和公共响应中的节点 ID 用中性名称。可跳过时，`story.skippableStepId?: string` 只发给当前有权跳过的玩家。将去往的节点在提交成功后按常规候选投影揭示。跳过属于存档流程写入，撤销仍遵循第 10 节的房间范围。

```json
{
  "id": "optional-stop",
  "kind": "choice",
  "missionIds": ["resupply"],
  "chooseBy": "p2",
  "threatLevel": 4,
  "next": "main-route",
  "skipTo": "main-route"
}
```

#### 沿用现有条件和玩家提示

- 小战役用 `byResult` 的 `epilogue`、`rewards`、`next` 和 `campaignWinner` 结算。胜负分别给不同座位选关时，路由接各自的 `chooseBy` 节点。延后公布的主线经过中间选关节点，到主线成为当前步骤时公开。两种战役共用场景时，用 `storybook` 条件分开事件、结果和奖励，按实际书的流程读尾声。开场就要花掉的奖励可在创建或首次开房前编辑存档资料时手填，并按 `opening.text` 升级。第一场自动结算的 `opening.rewards` 留给需要在第一场结算入账的奖励。
- 同名普通组、精英组和重复预备组用各自的 `ref`。固定位置的增援、部署区开关、首开门、标记翻面或拿取、固定轮次的威胁增减和组合目标沿用已有动作与条件。依阶段失效的截止条件可加 `mapStage` 或 `not(event)`。玩家确认选项后，可触发各自的手动事件，只揭示选中的正文。
- 临时改变激活和视线、动态跨区连接、按单位算费用、同伴时点、控制权或身份变化用手动提示。控制权改变后可由新操控方接手，也可重建对应座位的棋子并手填状态。原实例与剧本引用有联动时，用手动事件确认后续目标。可领取的门可收去原边，再用普通标记物表示领走或重摆的门，玩家裁定阻挡及再次开门。两个固定的独立区域可放在同一地图，以地图外格隔开。
- 玩家按书管理牌堆、抽取、时代限制和隐藏候选，再登记当次公开的支线候选。下一任务需要的跨关物品可记入存档。开局费用换算、跨任务计数、位置或队伍状况产生的可变奖励、下次升级的限制和选人，可用提示、预设计数器、奖励备注和可编辑的结算预填处理。

## 12. 战役整备、场景物件受击与存档版本

### 故事书战役恢复码

每场战役每个已绑定的席位一串码。建档、战役页入席、提前入席挑支线、房间内第一次坐下时发码。旧档启动时自动补齐。自由战役和遭遇战不发码。

以下请求都用本机现有的 `X-Player-Id`。成功返回 200，响应均为 `Cache-Control: private, no-store`。只在下列专用接口的正文传码，不放到网址、本地存储、日志、战报、普通存档或推送中。

| 方法 | 路径 | 请求和结果 |
|---|---|---|
| GET | `/api/campaigns/{id}/recovery-code` | 无正文。返回本人 `{seat, code}`，`seat` 为 `p1` 或 `p2`，`code` 为带横线的 4-4 字符串 |
| POST | `/api/campaigns/{id}/recovery-code/rotate` | 无正文。仅换本席的码，返回新的 `{seat, code}`。旧码立即失效 |
| POST | `/api/campaigns/recover` | 大厅提交 `{code}`。战役链接提交 `{campaignId, code}`，必须属于该战役。返回 `{campaignId, seat, activeRoomId}`，没有活动房时 `activeRoomId` 为 null |

码由 `23456789ABCDEFGHJKMNPQRSTUVWXYZ` 中的 8 个字符组成。输入忽略大小写、空格和横线。可重复使用。恢复只换目标战役这一席的绑定，同一席重试直接成功。已经绑定对席的编号不能恢复本席，临时旁观也一样。

- 缺少有效玩家编号返回 400，`code: "invalid_player"`。非席主看码或换码返回 403，`code: "seat_required"`。
- 恢复失败（含码错、战役不符、已坐对席）统一返回 403，`{code:"recovery_failed", error:"无法恢复席位"}`。按服务端直连来源地址跨战役计数，不读取代理转发的地址。同一来源 1 分钟内第 30 次失败起暂停 1 分钟。此时返回 429，`code: "recovery_limited"`，`Retry-After` 响应头为剩余秒数。错误正文均带中文 `error`。
- 战役页按 `story.you` 提供查看、复制、确认换码。大厅始终可输码。战役链接打不开时也可输码，和加入空席的 `/join` 分开。成功后清空待发操作，重读战役，有活动房时新建连接，将本地记录的 `viewOrder` 清零，再用本机编号调用 `JoinRoom`。
- 换席不动步号、版本、待选、撤销请求和原有回执。新设备按最新视图继续回答或处理撤销。普通断线后仍在本席时沿用原请求号和步号补发。
- 旧设备收到 `SeatTransferred`，或原先有席但重连后 `you` 为空、重读战役返回 403 时，停止操作和自动重连，关闭这条连接，清空待发操作和私密画面，忽略迟到响应。显示“席位已在另一台设备上打开”，可再输码换回，换回时也须新建连接并从零比较 `viewOrder`。

### 战役整备

故事书可加 `preparation`。配置随书和内容包版本一起固定在存档中。启用的牌堆只列本书允许使用的卡。已有 `cards[].deck` 继续用于目录分组，允许同一目录混有多本书的卡。

`storybooks[].preparation.timePeriod` 可指定战役年代整数。卡牌可加 `cards[].timePeriod?: { min: number; max: number }`，上下界均为整数且包含端点。创建战役时排除超出年代的个人、可选和随机支线牌。议程套组内有任意一张超出年代，整套排除。未指定战役年代或卡牌没有区间时不限制。导入时拒绝倒置区间或筛选后不能满足选组、选牌、随机抽取和盟友去重要求的配置。现有存档不重新筛选。

```ts
type PreparationDeck = { id: string; name?: string; nameZh?: string } & (
  | { kind: "heroClass"; unitDefId: string; currency: "xp"; cardIds: string[]; startingCardIds: string[]; prerequisites?: Record<string, string[]> }
  | { kind: "commanderClass"; currency: "xp"; cardIds: string[]; startingCardIds: string[]; prerequisites?: Record<string, string[]> }
  | { kind: "shop"; tier: string; currency: "credits"; cardIds: string[] }
  | { kind: "agenda"; currency: "influence"; cardIds: string[] }
);
type StoryPreparation = {
  timePeriod?: number;
  decks: PreparationDeck[];
  agenda?: { setsToChoose: number; cardsPerSet: number; draw: number; limit?: number };
  shop?: { drawPerTier: number; sellRoundUpTo: number; sellUnpricedFor: number };
  startingBalances: { heroXp: number; commanderXp: number; credits: number; influence: number; creditsPerHero?: number };
  startingAwards?: { heroCount: number; eachHeroCardIds: string[] }[];
  startingUpgrade?: { shopTiers: string[]; drawPerTier?: number };
  sideDeck?: StorySideDeck;
  supply?: { cardIds: string[]; creditsPerCrate: number; collection?: { cardIds: string[]; rewardCardDefId: string } };
};
type OwnedCard = {
  id: string; cardDefId: string;
  seat: Seat; heroId?: string; acquiredForHeroId?: string;
  agendaHeroChoices?: Record<string, string>;
  source: "starting" | "purchase" | "reward" | "manual";
  visibility: "all" | "owner";
};
```

- 牌堆可填写显示名 `name` 和 `nameZh`。内容包 GET 在 `storybooks[].preparation.decks` 返回显示名。PUT 按书和牌堆 ID 更新已存在的牌堆的显示名。在提交的牌堆中省略某个名字或传 `null` 会清除该名字。牌堆成员和整备规则通过 ZIP 更新。
- 四类牌堆使用第 6 节卡定义的 `cost`，单位由牌堆决定。价格为非负整数，起始牌显式列入 `startingCardIds`，自动发放且退出待售列表。目录里的旧卡只有经内容作者核价并加入该书 `cardIds` 后才参与整备，零价可表示实际免费。导入检查卡、英雄、档位和起始牌引用，以及同一本书内各可购牌的归属。不同档位的同名卡按不同卡 ID 记录。
- 卡定义可加 `preparation: {sellable?, sellUnpriced?, sellFor?, agendaKind?, missionId?, deploymentOnly?, requiredForMission?, heroMods?, persistentHeroMarker?}`。`agendaKind` 对议程必填，取 `secret`、`ongoing`、`sideMission` 或 `forcedMission`。任务型牌用 `missionId` 指向本书对应任务，导入时校验种类。可选的议程套组由内容作者按本书时段筛选。商店物品默认可卖。无标价但可卖的起始物品用 `sellable: true, sellUnpriced: true`。职业牌和奖励牌依牌类及规则配置标明可售性。议程不参与出售。部署选择奖励用 `deploymentOnly: true` 标记，保留持有记录，开任务时由玩家按需选用。`requiredForMission: true` 将该持有实例绑定到开局发放时的英雄，并在整备中禁止转交、出售或留在存档，开房时强制随英雄携带。整备响应的 `loadout.items[]` 增加 `requiredForMission: boolean`。
- `persistentHeroMarker?: string` 指定战役持有该牌时要跨任务保留的一种普通英雄标记。确认结算才按战役英雄编号保存剩余标记及数量，放弃任务不覆盖。新任务在 `mission.start` 前还原。旧档或全员都没有时不放标记，由开场效果决定是否发放。强化标记不能指定。
- `heroMods?: { health?: number; activation?: "extra" | "rotatingExtra"; modificationSlots?: number }`。开任务时叠加英雄持有卡上的 `health` 到该英雄棋子的生命上限，开场满血。本任务耗尽此牌时立即扣回这部分生命上限，按已有伤害检查负伤或撤退。普通横置不扣。持有 `extra` 的英雄组有 2 个激活标记。只要有英雄持有 `rotatingExtra`，全队共用 1 个轮转标记。开场给英雄名单里第一名只有 1 个标记的英雄。每轮结束把它交给另一名只有 1 个标记、未被击败、退出或撤离的英雄。多人可接时由英雄方通过 `choice.resolve` 选组，选择前仍在本轮状态阶段。只有一人可接时自动交接。没有可交接的英雄时留在原组。每张由英雄携带且带有 `modificationSlots` 的牌，为该英雄每件武器增加对应数量的改装槽。 同一张牌启用自动 `mission.start` 效果时，顶层 `modifyStat(health)` 和 `extraActivation(grant)` 分别接管对应的旧加成。用 `self` 指向持牌英雄。开场摆放、选盟友和选议程期间，桌面先显示公开持牌的固定生命、速度、耐力加成和额外激活标记。对应效果结算后只显示一次。迁移轮转标记时，内容包也要用 `extraActivation(transfer)` 定义交接时机。
- 存档新增 `ownedCards: OwnedCard[]`。同一卡定义的多份奖励各有一个持有实例。英雄个人牌用开局登记的 `heroId`，团队牌省略 `heroId`。原有 `sides.*.items` 继续记录文字物品，含旧的可选卡定义引用。它们可以照常读取和编辑。旧存档按原模式继续，持有卡从显式发放、交易或手动修正产生。
- 统一使用 `sides.*.values` 记账，每行可加稳定的 `resource: "xp" | "credits" | "influence"` 与 `heroId?`。按座位、资源和英雄 ID 找唯一一行，`name`、`group` 用于展示。英雄经验值每名英雄一行，信用点只记英雄方团队一行，指挥官方的经验值和影响力各记一行。整备自动维护这些行，旧账本的无资源键行照常手填。启用整备的书可在第 11 节数值奖励加 `resource`。服务器用同一账行预填和确认奖励。`eachHero` 按英雄 ID 展开。单个英雄的奖励可带 `heroId`，或用 `heroUnitDefId` 按单位定义指定开场登记的英雄，或用 `chooseHero: true` 让玩家在结算时选择。数值奖励的 `resourceGrants` 项含 `id, resource, amount, seat, heroId?, chooseHero?`。需要选人的项通过 `resourceRecipients?: {grantId, heroId}[]` 提交。
- `rewardPreview.agendaDrawGrants?: {seat: string, amount: number, label?: string, optional?: true}[]` 按笔列下次整备多抽议程的席位、张数和来由。来由沿用资源奖励的短名规则。可放弃的标 `optional: true`。只给能看这笔算式的席位，没有可见项就省略。
- `rewardPreview.cardGrants[].note?: string` 是这笔发牌在 `notes` 里的原说明。只随可见的奖励牌发，没有说明就省略。原有 `notes` 保留，旧存档缺新字段时照旧读取。
- 奖励有 `cardDefId` 时，启用整备的存档在 `rewardPreview` 另给 `cardGrants`，每项包含 `id, cardDefId, count, seat, heroId?, chooseHero?`。固定奖励由服务器列出。个人卡奖励可带 `heroId` 或 `chooseHero: true`，也可用 `eachHero` 给每名英雄各发一份。手动结束的任务用 `campaign.settle` 的 `cardRecipients?: {grantId, heroId}[]` 确认分配，到账时生成 `ownedCards` 实例。重复预填或重试不会再次发同笔奖励。物品奖励可用 `chooseCardDefIds: ["spare-lamp","spare-rope"]` 代替 `cardDefId`，由所属座位从里面选一张，已经拥有的不列出，只剩一张时直接发，一张不剩就不发。候选要两张以上，不能是议程牌，也不能和 `cardDefId`、选英雄、延后一起用。任务结束后服务器用 `kind: "campaign.reward"` 的待选来问，选项 ID 是 `card:<cardDefId>`，自动和手动结束都一样。选定前 `cardGrants` 那一项带 `options: string[]`，`cardDefId` 先放第一张；选定后写回 `cardDefId`，去掉 `options`。`Reward.kind: "item"` 无卡引用时仍走旧账本。首关开场奖励仍按第 11 节结算，起始牌和起始余额由开局配置发放。
- 自动结束时，待选完成后服务器把选中的 `heroId` 写回 `cardGrants` 或 `resourceGrants`。数值奖励同时更新 `sides`。结构化资源和带 `cardDefId` 的奖励可设 `mayDefer: true`。战役还有后续任务时会提供延后选项。选了延后的条目带 `deferred: true`，本次跳过入账，下一任务结束时用原奖励 ID 重新预填。手动结束仍支持 `cardRecipients` 和 `resourceRecipients`。

#### 开局与阶段

- 启用整备的故事书由 `p1` 或 `p2` 建档。创建者绑定到 `seat` 所选的座位，并选好有英雄职业组的英雄。只有绑定的 `p1` 能在战役页选指挥官职业组和议程套组。`preparation.setupComplete` 为 `false` 时须等指挥官方完成设置。如果 `story.seats.p1` 也为 `false`，英雄方先邀请指挥官方入席。服务器检查套组和数量，一次写入初始余额、起始牌、人数奖励及议程牌库。完成设置后才能开第一关。存档保留选择和发放状态，重复设置请求或重开首关都只发一次。开房沿用第 11 节的座位绑定。整备分工依据《入门规则书》第 10 页、《规则参考手册》第 4、7、8 页。
- 故事书存档使用存档 ID 作为入席邀请。受邀者用自己的 `X-Player-Id` 调用 `POST /api/campaigns/{id}/join`，无须正文。入席检查和绑定在同一次写入完成，返回调用者所在座位的存档详情。已绑定的玩家重试时取回本席详情，版本保持原值。两席已绑定时其他人收到 403。缺少有效的玩家 UUID 返回 400，无此存档返回 404，未启用故事书的存档返回 409。
- 起始团队信用点为 `startingBalances.credits` 加上开场登记英雄人数乘以 `creditsPerHero`。省略 `creditsPerHero` 时按零计算。设置 `startingUpgrade.shopTiers` 时，设置请求会开一轮首关前整备，英雄方完成职业升级后按配置抽取商店，指挥官方仍可购买职业牌。首关前保留完整议程牌库。两方都完成整备后才可开首关。省略 `startingUpgrade` 时设置完成后可直接开首关。
- `StoryStep` 可加 `preparationAfter: {shopTiers: string[], drawPerTier?: number}`，按战役流程表写当次整备的档位，`after` 保留双语提示。基础战役开局信用点、经验值与影响力均为零。档位按该次完成的流程节点取值，过渡阶段可同时列两档。只有有 `preparationAfter` 的节点会开启整备。跳过、放弃及战役结束不新开整备。结算排入剧情强制任务时，先按第 11 节的队列与威胁等级完成全部强制任务，再开启原定整备。排队期间不显示整备轮次和商店。强制任务自身不另开整备。依据《基础战役指南》第 44 页、《规则参考手册》第 17–18 页。
- 节点的 `preparationAfter.shopSearch` 可写 `{tier, discount, resultIds}`。指定已有商店档位、正整数信用点和不重复的非空结果编号列表。结果须在本节点 `byResult` 中有后续节点。命中结果后，英雄方在这次整备通过 `campaign.preparation` 选择 `card:<牌编号>` 或 `skip`。候选排除本轮已发、已持有及已停售的牌。若有强制任务，选择随整备延后。开局整备不支持该字段。
- 选中的物品加入公开的 `preparation.shopOffers`。单独开放的档位标记 `searchOnly: true`，不会扩大其他整备牌可用的档位。英雄方看到 `preparation.itemDiscount: {cardDefId, amount}`，仅该牌本轮减价，与首笔物品折扣可叠加，最低零价。购买后该字段消失，撤销购买后恢复。
- 普通任务结算时，服务器洗出并保存本轮整备的商店和议程候选，重连或刷新继续使用同一批。商店按 `shopTiers` 每档各抽 `drawPerTier` 张，基础战役各六张，候选双方公开。`startingUpgrade` 和 `preparationAfter` 可各写自己的 `drawPerTier`（正整数），只改那一轮，例如 `"startingUpgrade":{"shopTiers":["1"],"drawPerTier":10}`，省略时用 `shop.drawPerTier`。议程从已选套组组成的牌库秘密抽取，基础战役开局选六组三张，每次抽四张，只给 `p1`。可抽牌不足时翻剩余牌。抽牌依据《入门规则书》第 13–14 页、《规则参考手册》第 4、14、21 页。
- 配置议程牌库的故事书可用 `Reward.kind: "agendaDraw"` 补发下一次议程抽牌。座位填 `p1`，`amount` 填正整数，`unit` 可省略或填 `fixed`。可用 `when` 限制生效条件。任务确认结算时累加到存档，下一次开启整备抽议程时一次用完，期间若有强制任务先处理队列。已经发出候选的整备继续用原候选。结算预览沿用 `calculations` 显示奖励，议程候选继续沿用本席待选。
- 仅 `agendaDraw` 可加 `optionalAgendaDraw: true`。指挥官方整备开始时先处理抽牌前效果，再按奖励顺序逐笔询问。沿用 `campaign.preparation`，选 `draw` 加上该笔张数，选 `skip` 放弃该笔。全部选完才发本次候选，跳过的奖励不结转。
- 指挥官方持有牌可加 `preparation.earnedVillainChoices: {unitDefIds: string[], prompt: string, faction?: string}[]`。每项给出可取得的战役单位定义。填 `faction` 时名单中的单位均须属该阵营。开局发牌或整备购牌后，由指挥官方按数组顺序选择，每项永久取得一个尚未取得的单位。候选为空时跳过。撤销购牌会撤回该牌带来的取得记录。
- 指挥官方的支线议程可填 `preparation.otherSideMissionVillainUnitDefId`，值为指挥官方可用于战役的单位编号。议程须有 `agendaKind: "sideMission"` 和对应的 `missionId`。议程登记后，完成另一场 `kind: "side"` 任务时，指挥官方会看到永久取得该单位的奖励预览。确认结算后才弃置这张议程、移除登记并取得单位。重复单位只记一次。放弃任务、完成主线或强制任务均不触发。完成议程自身任务仍按其原有奖励处理。省略字段的议程沿用原规则。
- 同时取得多个单位时改填 `preparation.otherSideMissionVillainUnitDefIds`，数组非空、编号互异，每项都须是指挥官方战役单位。不能与单个单位字段同填。奖励预览列出全部单位，确认后原议程只弃置一次。
- 同一触发条件也可改用 `preparation.otherSideMissionRewardCardDefId`，指定一张指挥官方的非议程牌。它不能与单个或多个单位奖励同时填写。完成其他支线时，奖励预览列出一张牌，确认结算后发给指挥官方并弃置原议程。完成本议程自己的支线时仍按任务奖励结算。
- 故事结果奖励可用 `kind: "earnedVillain"` 把指定 `unitDefId` 永久加入同一名单。确认任务结算后才入账，单位定义须属于 `p1` 且可用于战役，重复奖励只保留一条。此奖励不带来源牌编号，因此撤销购牌不会影响它。
- 持有的卡可加 `preparation.effect`。下列效果的费用与数量填正整数。
  - `{op: "payToDiscard", cost, resource: "agendaDraw" | "influence", amount}` 用于持续议程。任务后整备开始时，英雄方可以支付 `cost` 团队信用点。跳过时，指挥官方获得 `amount` 张额外议程候选或 `amount` 点影响力。两种选择均弃置该持有实例。
  - `{op: "payToDiscardAtCommanderStart", cost, resource: "agendaDraw" | "influence", amount}` 用于持续议程。英雄方完成本轮整备后，指挥官方开始升级、花经验前，由英雄方回应 `campaign.preparation` 待选。付 `cost` 团队信用点时弃置该牌。跳过时保留该牌，指挥官方获得 `amount` 张额外议程候选或 `amount` 点影响力。余额不足时直接按跳过结算，继续处理后续议程。余额足够时由英雄方决定是否支付。英雄方回应时，其整备状态仍为 `finished`，`choiceRequired` 为真。
  - `{op: "orderAgenda", amount}` 用于持续议程。在指挥官方抽本轮议程前，私下查看牌堆顶最多 `amount` 张。依次选牌放回堆顶，最先选择的牌在最上方。完成时弃置未选牌，再继续处理抽牌。额外候选和普通候选一起抽取。
  - `{op: "replaceSide", cost}` 用于秘密议程。指挥官方整备期间可支付 `cost` 点影响力，弃置一张已翻开的支线并从支线堆顶翻开替代牌。弃置此议程实例，双方看到新支线。
  - `{op: "addShopOffer", creditsPerHero}` 用于不可出售的英雄方牌。英雄方本轮尚未购买物品时，可从当前档位选择一张未发出、未持有且可售的牌加入商店，并弃置此持有实例。团队本轮第一笔物品购买减免 `creditsPerHero` 乘以本战役登记英雄人数，实际价格最低为零。多个减免相加。撤销该笔购买时恢复折扣。
  - `{op: "drawExtraShopOffer", amount}` 用于英雄方持有牌。在生成本轮商店候选时，按持有实例累加额外张数。多档位时按本轮 `shopTiers` 的顺序从各档的余牌补足这笔总量。额外牌沿用普通商店候选的保存与购买流程。本轮新增的持有牌从下次生成商店候选起生效。
- 存档详情加 `preparation`，含 `setupComplete: boolean`。设置前，`p1` 收到职业组 `commanderDeckIds`、议程套组 `agendaSetIds` 和服务器要求的 `agendaSetsToChoose`。议程套组也出现在本席的 `story.choice`，类别为 `campaign.agendaSetup`。提交前端暂选的套组时一次送齐。套组名称按 `nameZh`、`name`、ID 的顺序取值。
- 整备期间双方的 `story.waitingFor` 都是当前整备座位。英雄方 `p2` 先，指挥官方 `p1` 后。 `preparation.status` 为 `Record<Seat, "waiting" | "inProgress" | "finished">`。`shopOffers: {tier, cardDefIds}[]` 双方可见。`availableCardIds` 仅给出本席当前可选的候选，余额仍以 `sides.*.values` 为准。各方先买职业牌，再买卖物品或买议程。当前席的 `classUpgradePending` 为真时只可买职业牌，先处理强制待选。没有可买的职业牌或经验不足会自动跳过。旧存档已抽好的候选沿用，视为已完成职业升级。职业组可通过 `prerequisites` 为每张可购牌列出必须先持有的同组卡，英雄组按同一英雄检查。旧配置省略该字段时无前置。
- 英雄方的 `preparation.shopModificationTargets?` 按在售改装的牌定义 ID 给出 `{heroId, weaponOwnedCardIds}[]`。只列同类型、有空槽且与目前已装改装的特性不重复的武器持有实例。改装可暂存，候选为空仍可购买。
- 轮到 `p1` 时，议程候选进入该席的 `story.choice`，类别为 `campaign.agenda`。每个 `agenda:<cardDefId>` 选项买一张牌，同一候选只能买一次，按余额可买候选中的任意张。完成选项为 `finish`，未购牌洗回。英雄方只收到等待座位，议程候选、选项数和秘密牌流水仅向本人返回。双方都完成后照第 11 节开启下一任务。
- 整备流水 `preparation.log[].changes?` 和结算战报 `log[].changes?` 共用 `balance` 和 `cardMove`。整备按每行内的 `order` 播，结算按同批战报的 `order` 播。两处都先按写入时的受众过滤再从 1 连号。旧记录没有变化项时照旧显示原文，重连不重播。
- `cardMove` 的 `fromZoneId`、`toZoneId` 是起点和去向。物品、职业、议程分别从 `shopOffers`、`class`、`agendaOffers` 进入持有区 `owned`。领奖从 `reward` 进入 `owned`，售出或移出到 `removed`。翻开的支线或威胁任务从 `sideDeck` 或 `threatDeck` 进入 `revealed`，用完后移出。未购议程退回 `agendaPool`，私看后放回仍为 `agendaPool`。归还只给有权查看的本人，不表示牌堆顺序。
- 旧式按数量结算的公开道具有牌定义时，按原明细给实际增减的绝对张数。每张已落定的可见牌给 `amount: 1`、定义号 `cardId`，有接收英雄时 `groupId` 用战役英雄编号。开任务确认装备时，在 `owned` 内按实际变化给 `event: detach | transfer | attach`，拆下写原持有人，转交和装上写新持有人。只改方案、预览、未定候选和开局铺牌不记。撤销交易时撤去原交易的过区项，保留收支流水。私有交易、暗牌和未公开的候选不向其他人发动作、张数或顺序。
- `preparation.log` 保留交易流水。买、卖和撤销的 `transaction` 含 `kind, cardDefId, ownedCardId, resource, heroId, delta`。其中 `heroId` 是付款英雄，`delta` 是该笔记入余额的有符号增量。修正条目在本席日志中带 `reason`。
- 任务型议程买下时公开并登记。议程支线留到支线选关节点，由 `p2` 和普通支线一起选择。选中便按该节点的结果推进，未选继续保留。强制任务成为必须先打的下一关，沿用上一场已结算任务的威胁等级。买入强制任务暂停当前整备，任务结算后用原候选和进度继续。存档的 `story.agendaSideMissionIds?` 列出本次可选的议程支线，已登记且对当前座位可见的持有实例列在 `story.resolvedAgendaCardIds?`。开对应房间时服务器在开局批次发 `mission.start`，把 `mission.id`、`agenda.ownedCardId`、`agenda.cardDefId` 交给效果执行器。用任务或故事书来源的效果读取这些值。依据《规则参考手册》第 4、17–19 页。

#### 整备接口

使用存档绑定验证 `X-Player-Id`。以下接口都在 `/api/campaigns/{id}/preparation` 下，提交必填的 `version`。成功返回按请求座位投影的存档。买卖由当前整备座位为自己提交。服务器读牌价和余额，一笔事务更新余额、持有卡和候选。

| 方法与相对路径 | 请求 | 判定与效果 |
|---|---|---|
| `POST /setup` | `{version, commanderDeckId, agendaSetIds, choiceId?}` | `p1` 开第一关前一次性选组并发放。书未配置议程时用空数组。 `choiceId` 取自 `campaign.agendaSetup`。 |
| `POST /finish-class` | `{version}` | 当前席确认完成职业升级，之后不能购买或撤销职业牌。英雄方此时才抽商店，指挥官方此时才开始抽议程前的效果和抽牌。确认前不生成或展示本席随机候选，不能直接完成整备。 |
| `POST /buy` | `{version, cardDefId, heroId?}` | 核对可购候选或已选职业组中的未购卡、付费人和余额。英雄职业牌给对应英雄，商店物品由英雄方指定接收英雄。扣款并按牌种登记持有。 |
| `POST /sell` | `{version, ownedCardId}` | 英雄方须在本轮首次购买物品前出售已有的可售物品。开始买物品后，出售返回 HTTP 409。撤销本轮全部物品购买可恢复出售。可售物品的 `preparation.sellFor` 是非负整数，指定固定售价，不改变出售资格和购入价。省略时仍按原价一半向上取整至指定倍数，标有 `sellUnpriced` 的物品和用经验购买的职业物品走无标价默认值。售出的职业物品本战役不再提供，撤销出售时恢复。基础战役分别为 25 的倍数和 50。售出移出本战役并增加团队信用点。 |
| `POST /undo` | `{version}` | 本方点完成前，依次撤销本方最后一笔买卖。以反向增量恢复本方余额、持有卡和候选。撤销议程购买时同时撤销该牌本轮加入的任务。强制任务仍未开房时可撤销其购买。结算后这笔交易不能撤销。 |
| `POST /finish` | `{version}` | 当前座位确认本方完成，由服务器洗回本方未购牌。两方均完成后解除选关限制。 |
| `POST /resolve-agenda` | `{version, ownedCardId}` | `p1` 可为旧存档或手动补登的任务型议程登记任务。购买时已经自动登记。同一张牌只确认一次。 |
| `POST /adjust` | `{version, reason, values?: {resource, heroId?, value}[], addCards?: {cardDefId, heroId?}[], removeCardIds?: string[]}` | 两方可随时修正自己的余额和持有卡。添加时校验卡定义与归属，来源记为 `manual`。一笔事务写入及记日志。理由只向本席显示。 |

议程整备待选使用 `POST /api/campaigns/{id}/story/choice`，提交 `{version, choiceId, optionId}`，返回本席的最新存档。买入和完成都复用整备接口的校验。按第 11 节，关末选关返回存档，直接开房的任务选择返回房间。

整备牌效果沿用同一接口。本席的 `story.choice.kind` 为 `campaign.preparation`，按服务器给的 `options` 提交。`agenda.limit` 是指挥官方整备结束时手里和场上合计最多留几张议程，省略时不限。超过时点完成不会结束整备，本席改为收到同一种待选，选项是可弃的议程（选项 ID 为持有牌 ID），一次弃一张，弃到上限后自动完成整备。弃牌途中打完强制任务或手动改账，议程已经不超上限时，这个待选收起，重新点完成即可。可选效果支持本轮跳过。选中效果后可以按候选取消，抽牌前效果须处理才能继续。此时本席收到 `preparation.choiceRequired: true`，买卖、撤销和完成整备会返回 409。选择和候选随存档恢复。英雄方有尚可使用的物品折扣时，收到 `preparation.firstShopDiscount`。战役单位取得也用 `campaign.preparation` 待选。开局设置后即使没有 `preparation.status` 也可能出现。单位候选只给指挥官方，双方的 `story.waitingFor` 都是 `p1`，处理完才能开任务。

议程排序待选只向指挥官方提供 `story.choice.agendaReturnOrder`，格式为 `{cardDefId, label}[]`。数组按放回后的牌堆顺序排列，第一项在最上面。首次待选为空数组。`options` 列出剩余可选牌及完成选项。此字段只在排序期间出现。

整备视图的 `canUndo: boolean` 表示本席此时能否撤销上一笔买卖。买卖、撤销、交接座位和重读存档后都以最新视图为准。

出售依据《规则参考手册》第 21–22 页。牌的去向按该手册第 2 页的规则优先顺序采用第 21 页的做法。待售候选随整备状态保存在存档中。手动加入的牌按存档状态在下次开任务时摆放。桌面 `undo` 撤桌面操作，整备交易用上表接口撤销。

#### 公开范围与自动摆卡

- 拥有的职业牌、装备、奖励、公开议程和已启用的任务公开。未翻牌库、议程候选、未打出的秘密议程按《规则参考手册》第 4、13–14 页过滤。对另一方和观战者省略秘密牌条目及其交易明细。保存的牌和历史按同一规则投影，包括存档详情、任务前后快照、奖励预填、冲突响应和日志。双方仍可看到公开的总余额。普通内容目录可以显示卡定义，抽取和持有状态由存档和房间按座位提供。
- 每次开启任务用存档持有牌初始化桌面。英雄职业牌、装备和可摆放的奖励进该英雄的公开场上区（`id: "p2-hero-" + heroId`），团队牌进英雄方公开区。指挥官方职业牌、公开奖励及持续议程进己方公开区，秘密议程进 `visibility: "owner"` 的己方手牌。已启用的任务型议程随任务候选显示。与部署选择相关的奖励仅供选用。依据《入门规则书》第 10–11、13–14 页、《规则参考手册》第 4、13、18 页。
- 自动摆卡实例加 `ownedCardId?`，只在该卡可见时返回。按持有实例摆一次。重连读桌面当前状态，下一任务按存档重新摆。桌面用 `Do({type: "campaign.useAgenda", campaignVersion, ownedCardId, action: "reveal" | "discard"})` 将秘密议程翻开到公开区，或将已公开的议程移出本战役。只允许拥有者提交。内容包可按上述效果契约配置自动公开、影响力费用和弃置或洗回。桌面与跨关状态同批写入，视图发出新的 `campaignVersion`，日志按可见范围显示牌名、费用和处理结果。普通卡区操作只改当局。撤销恢复费用、桌面与持有及牌堆记录。撤销打出时议程回到原持有区域，公开状态保留。在本房间撤销退回指挥方手牌的秘密议程，可在下次满足时机和费用条件时再次打出。待选仍只发给指挥方。手动将已打出的公开牌移回手牌不会恢复打出资格。任务型议程在对应任务结算后移出，放弃房间时保留。

#### 英雄开局部署

- 剧本可用 `script.setup.beforeHeroPlacementEventId` 指定一个开局事件。在初始组就位后、固定英雄落位和英雄选格前运行一次。事件用 `when.type=manual`，不设手动模式。可用 `story.event` 让指定席选择一次，主事件及手动选项只允许固定格放标记、分配标记、由指定组携带标记，不支持付费或循环待选。选开放组后先处理这个事件，再处理开局设置。任务或场景的 `mission.start` 脚本若只做选组或预留组，也在这个事件之前完成。
- `script.setup.beforeHeroPlacementCount` 指定 `setup.actions` 中前几项在英雄摆位前执行。默认 0，不能超过动作数。前段不允许 `hero.place`。待选和部署窗口结束后再摆固定英雄、其余英雄，然后执行剩余动作。自选盟友及其额外部署仍在英雄之后。已进入英雄摆位的旧房间会在摆完后完整执行一次开局设置。
- 规则参考手册第 18 页。开场 `mission.start` 的强制剧本效果在条件满足时直接用 `returnGroup` 收起的英雄，不参加固定格预留、排位和入口选格。英雄明置的开场常驻牌仍按持有人结算一次，可选自身。返场不重复结算。普通能力仍要求棋子在场。转交激活等效果按原时序执行。旧档和撤销点里未完成的排位或选格按任务重建，读档时不代答。
- 剧本可用 `script.setup.fixedHeroPlacements: [{ unitDefId, cell: [x, y] }]` 在入口部署前指定开局格。每种单位只能配置一次，且其英雄只有一枚棋子。按战役阵容顺序匹配第一名同单位英雄。阵容中没有该英雄时跳过。固定格须满足整个底座的部署规则，全部固定落位完成后再布置其余英雄。
- 开局有公开朝上且未被携带的 `entrance` 标记时，默认由英雄方部署。`p2` 用 `story.chooseOpeningHero` 选下一组英雄，用 `story.placeCell` 选落点。只剩一个可部署组时直接进入选格，唯一合法格直接落位。第一次手选英雄或落点时建立撤销快照，整批英雄及落点共用。任一席可撤回到首次选择。显式设 `script.chooseOpeningHeroPlacement: true` 也会开启选格。依次使用公开朝上的 `entrance` 标记、可见的 `entrance` 区域、启用的英雄方部署点、场景英雄方部署区作为入口。
- 落点须符合整个底座的地形、占位和剧本部署限制。入口格可用时先占入口。离入口最近的合法格有多个时由英雄方选择，唯一时自动采用。待选和落点随桌面存档恢复。全部英雄落位后才结算开场剧情动作和 `mission.start`。
- 可用 `script.setup.openingSplit` 指定两个优先于入口的部署点，例如 `{"regionIds":["west","east"],"includeAllies":true}`。两个区域必须在开局地图上可见、已启用、属于 `p2`，且各自首格不同。此设置自动开启选格，不能同时关闭 `chooseOpeningHeroPlacement`。
- 固定部署完成后，其余英雄按棋子数尽量均分。只要最终两侧能相差至多一枚，就能连续选同一侧。两侧分别取最近合法格，重叠的格优先计入人数少的一侧。一侧无可用格时用另一侧。英雄先均分，`includeAllies` 为真时开场盟友接着补齐人数差。省略时盟友照常部署。开场动作换图或停用其中一点后，盟友也按普通规则部署。
- 显式设为 `false` 时沿用自动布置。未指定均分且未显式开启选格、没有上述入口标记时，或启用选格但找不到可用入口时，也沿用自动布置。没有英雄方部署点和部署区时，开场动作 `setup.actions` 中有 `hero.place` 负责选位的英雄跳过自动布置，其他英雄仍提示手动摆放。

#### 开场盟友

- 英雄方奖励牌可配置 `preparation.extraAllyUnitDefIds`，列出一个或多个不重复的英雄方战役单位。不能与 `deploymentOnly: true` 合用。普通盟友选完或跳过后，每张此类奖励可再选一组免费部署，也可跳过保留。沿用 `story.openingAlly` 和选格流程。禁带盟友、阵容排除、已在编的同一唯一单位和无法落位的单位不提供。落位后才消耗奖励，撤销时恢复。额外组不改普通盟友的出场记录，不增加威胁、分期或指挥方可选部署窗口。

- 可选的 `script.openingAlly` 仅改变本场开场盟友流程。可用 `storybookId` 限定所属故事书，其他故事书仍按默认流程。`disabled: true` 关闭选择。`requiredUnitDefIds` 为非空且不重复的英雄方战役单位编号列表，设置后必须从已获得的名单交集中选择一组，不能跳过。二者互斥。
- 只有指定必选名单时才能设置 `loanIfUnowned` 和 `unusedOnly`。前者在未获得名单内任何单位时临时开放整份名单，不发放永久奖励。后者排除本战役已结算任务的 `tasks[].openingAllyUnitDefId`。旧档缺字段时不计。最后仍按阵容限制和落位筛选。必选但无合法候选时明确报错。
- `splitCost: true` 时，盟友实际部署费用的一半向上取整立即入账，指挥方获得可选部署窗口。另一半向下取整为追加次数。每次状态阶段常规增威胁结算后消耗一次，独立增加 2 威胁，来源为 `allyStatus`。该组全灭后清空剩余次数。禁带盟友时不能开启此项。若仅分期限于某本故事书，填 `splitCostStorybookId` 并省略 `storybookId`。其他书保留相同的盟友选择规则，部署时一次付清。

- 英雄方奖励牌或单位自身的部署牌（该单位的 `cardId` 指向本牌）可设 `preparation.deploymentOnly: true` 和 `allyUnitDefId`。填英雄方可用于战役的普通单位 ID。可用 `allyEliteUnitDefId` 指定对应的精英单位。战役已持有两张关联同一普通单位的奖励时，精英也可进入候选。
- 布置完毕后，`p2` 在 `story.openingAlly` 待选中选择一组或跳过。按剧本的英雄方入口计算距离，没有入口时用英雄方部署区。逐枚从最近且能容纳剩余组员的合法格中选择，沿用 `story.placeCell`，唯一合法落点直接采用。
- 选齐后结算 `deploy.cost`，整组落位时将实际费用加到指挥官方威胁，再发 `deploy.after`。开场效果结算完毕后，`p1` 可立即部署或结束部署。关闭窗口后进入首轮。剧本布置赠送的小组沿用剧本的落位和费用流程。
- 选组、选格和费用选择可重连继续。撤销该次开场部署时，恢复开场选组、落位前的棋子和威胁值。

#### 关前整理物品

- 第 6 节的物品牌可加 `cards[].itemCategory`，取 `armor`（护甲）、`weapon`（武器）或 `equipment`（装备）。每名英雄每关最多携带 1 件护甲、2 件武器、3 件装备。可用 `cards[].itemLimitGroup` 把不同定义的物品合并成额外的限制组，每名英雄每组最多携带 1 件。该字段须填写有效编号，且物品必须有 `itemCategory`。奖励牌若属于物品，按类别和限制组计数且不可转交。依据《规则参考手册》第 15、22 页。
- 旧卡省略分类可照常上桌且不计入上限。未分类的商店物品及标有 `preparation.sellUnpriced: true` 的旧物品仍可参加整理。团队牌、议程和专用于部署选择的牌沿用原流程。
- 完成开局设置及所需整备后，有可开启的任务、且没有活跃房间时，英雄方的存档详情提供 `preparation.loadout`。用 `items[].ownedCardId` 查 `ownedCards` 得到当前持有英雄和卡定义。下列 `plan` 为空时，可以直接开房，使用当前持有者和全部物品。超出上限时，保存方案及开房均返回 409，`error` 写明英雄、类别和上限。

```ts
type ItemCategory = "armor" | "weapon" | "equipment";
type MissionLoadout = {
  transfers: { ownedCardId: string; heroId: string }[];
  leftBehindCardIds: string[];
  weaponAttachments?: { modificationOwnedCardId: string; weaponOwnedCardId: string }[];
};
type MissionLoadoutView = {
  items: { ownedCardId: string; itemCategory?: ItemCategory; itemLimitGroup?: string; transferable: boolean }[];
  plan: MissionLoadout | null;
  lastLeftBehindCardIds?: string[];
  limits: Record<ItemCategory, number>;
};
```

- `PUT /api/campaigns/{id}/preparation/loadout` 由已入席的 `p2` 提交 `{version, transfers?, leftBehindCardIds?, weaponAttachments?}`，成功返回最新存档。两组列表均替换前次方案，省略视为空。按全部转交后的持有人校验携带数量，允许互换。同一张持有实例在各列表中分别最多出现一次。发送空方案可取消已经保存的方案，仍需满足携带上限。英雄方的持有卡发生买卖或修正时，服务器移除旧方案。
- 正常固定任务允许两席开房时，`p2` 有未保存的改动可调用 `PUT /api/campaigns/{id}/preparation/loadout-editing`，提交 `{version, editing: true}`。成功返回 204，状态保留 30 秒。继续编辑时续期，放弃改动时以 `editing: false` 清除。成功保存方案或开房也会清除。接口只收整理状态，存档版本和更新时间保持原值。
- 状态有效期内，`p1` 的存档详情包含 `loadoutEditingUntil`，指挥官开房返回 409 和 `code: "campaign_loadout_editing"`。等待解除后由玩家重新点击开始。英雄方可以保存并开始。强制任务、分支和已开房任务沿用原流程。
- `weaponAttachments` 是本次拟保留的完整改装列表。省略时沿用仍然有效的已装配组合，空数组卸下全部改装。保存方案和开房时，按转交后的持有者校验双方归属、近战或远程类型、槽位和重复特性。
- 开房成功时，`ownedCards[].attachedToOwnedCardId` 记录已装配的武器持有实例。房间的可见改装牌也提供该字段，可用它匹配武器牌的 `ownedCardId`。武器留在存档时，其改装也随之留在存档。改装留在存档时，本关只带武器。有效的装配关系会保留到下一关，英雄可在下次开房前重新整理。买卖或转交使组合失效时，开房会清掉该关系。依据《规则参考手册》第 16 页。
- 方案随存档保存供刷新读取。开房成功时在同一事务更新持有者并清除方案。首次转交时用 `ownedCards[].acquiredForHeroId` 记录最初持有的英雄，供职业组检查重复购买。留在存档里的牌本关不上桌，也不应用开局加成。下一次开房可以重新选择。放弃房间保留已经生效的转交。
- 开房成功时另存本次主动留下的物品实例。下次关前整理时，`preparation.loadout.lastLeftBehindCardIds` 提供其中仍持有且可留存的实例，供英雄方手动填入草稿。没有可复用的实例时省略该字段。保存方案和开房照常按本次提交的清单校验。

#### 补给箱和补给牌

- 启用整备的书可在 `preparation.supply` 配置补给牌堆，随故事书固定在存档中，通过 ZIP 更新。`cardIds` 按实体牌份数列定义 ID，同一 ID 可写多次。`creditsPerCrate` 是每箱团队信用点，为非负整数。补给牌用英雄方或不限阵营的卡定义，与同一本书的可购牌分开。
- `preparation.supply.collection` 可指定一组跨任务收集的补给和一张独立的团队奖励牌。组内至少两种，每种在牌堆中恰好一张。按结算预览时英雄区持有的牌记录进度，确认结算后才写入战役。未集齐的下关回原英雄区，不触发抽牌。首次集齐时发一次团队奖励，整组退出游戏。已收集的牌始终从补给堆排除。
- 开任务时洗好本关可用的补给牌。桌面用 `id: "supply-deck"`、`kind: "deck"`、`owner: null`、`visibility: "none"` 表示公开的牌堆位置和张数。抽牌前对所有人隐藏牌的身份与顺序，普通加牌、抽牌和移动操作不能操作此区。已登记的英雄组带 `heroId`。可见的补给箱带 `kind: "crate"`，暗面箱子的颜色和定义仍按剧情可见性返回。
- 确定领取后，补给牌正面朝上放在英雄区。双方都能看到牌面，领取、使用和弃置的公开战报写明牌名。开箱、同伴搜箱、效果抽取、指定领取、弃牌取回和跨任务带入都适用。旧存档中已领取的正面补给牌也按公开处理。
- `chooseSupplyPair`、`chooseSupplyCard`（含 `topCount`）和 `replaceSupplyDraw` 只向英雄方显示候选和数量。另一席收到的 `optionCount` 为 0。选择完成前，直接抽出供挑选的第一张也保密。放回或放到牌底的牌不公开，不在战报里点名。
- `p2` 可用本方在场的已登记英雄，通过 `interact` 或 `token.claimSupply` 领取可见的通用补给箱。领取移走箱子，把堆顶一张牌放进该英雄的 `p2-hero-<heroId>` 区，并增加任务领取数。领取日志写明领取者和牌名，结清后在同一条日志的 `changes` 中增加 `supply`。剧情同时收到该箱的 `interacted` 信号和原因是 `claimed` 的移除。撤销会一并恢复箱子、牌堆顺序、领取数和本次剧情变更。牌抽完时整笔操作失败。
- 单位定义的 `canCarrySupplyCrates: true` 让绑定英雄方棋子的同伴通过 `interact` 或 `token.pickup` 拾取普通补给箱。每次花一个互动行动，沿用同格和相邻判定。场景有专用互动时仍按场景处理。拾取时不抽牌也不记领取。箱子跟随同伴移动，英雄可在互动范围内领取，正常抽牌并记账。
- `interact.supplyDraw` 的卡牌来源可用布尔引用 `source.isDrawnSupply` 判断本次抽到的是否为该牌实例。
- 领取前处理 `interact.beforeSupplyDraw`。可用 `interact.figure` 找到领取者，执行 `test` 后在 `onFailure` 用 `discardSupplyCrate`。弃箱时仍花已支付的行动并照常抽补给牌，箱子记为普通移除。英雄方可用 `replaceSupplyDraw` 从牌堆顶限定张数中选匹配牌，代替默认抽牌。无匹配牌时仍抽牌堆顶。抽牌后先处理 `interact.supplyDraw`，再处理 `interact.after`。双方可配置主动响应，待选走通用 `effect`。另一方可用 `discardSupplyDraw` 拦截本次牌实例，弃牌后双方仍能看见牌面。
- 领取的牌实例带 `supply: true`。只有内容包明确标为人工处理的牌才带 `fallback: "manual"`。横置时，只有没有自动效果的补给牌才提示按牌面手动处理。只有英雄方能操作补给牌，可用 `card.exhaust` 耗用、用 `card.move` 弃到 `p2-discard`，或用 `card.removeInstance` 移除。只有明确允许转交的效果能转交补给。普通补给只在本任务使用，确认结算时收回并洗匀，含本局已经用掉的牌。
- `chooseSupplyCard` 的候选只发给 `p2`。`topCount` 模式按牌顶顺序列出实例，余牌不足时列出剩余实例，选中的牌触发 `card.draw`，未选的不触发。按定义检索时每种牌只列一次，`choice.resolve.optionId` 填所选定义编号。筛不到牌时跳过待选并洗牌。任务领取箱数和剧情箱子事件仍由箱子互动结算。
- 结算预览的 `resourceGrants` 增加团队奖励 `id: "supply-crates"`、`resource: "credits"`、`seat: "p2"`、`label: "补给箱"`、`editable: true`。该行的 `crateCount` 是领取箱数，零箱时也返回。默认金额为箱数乘每箱金额。编辑金额时箱数沿用原值。`Do({type: "campaign.settle", ..., resourceAmounts?: {grantId, amount}[]})` 可改标记为 `editable` 的金额，填非负整数，未提交的行用预填金额。确认时一次入账并写入任务记录，重复提交不会再次入账。
- 旧房间和未启用补给牌堆的故事书沿用手动拿取和结算。依据《规则参考手册》第 10、15、19、23 页及《入门规则书》第 13 页。

#### 支线牌堆

任务牌（支线、威胁、主线和议程任务）的 `textZh` 第一段可写带小标题的行，小标题和正文之间用一个全角空格，例如 `地点　某地 · 荒野。`、`英雄　某人。`、`奖励　「某牌」奖励牌。`，第二段写任务的由头。网页选下一关时把地点、英雄、奖励和由头摆在候选旁边，认不出的行只在大图里显示。

`StoryPreparation` 可加 `sideDeck?: StorySideDeck`。牌池配置随故事书固定在存档中，只通过 ZIP 更新。没有配置的书和旧存档继续按第 11 节手动登记支线。

```ts
type StorySideDeck = {
  personal: { cardDefId: string; missionId: string; heroUnitDefId: string }[];
  chosen: { cardDefId: string; missionId: string; allyKey?: string }[];
  random: { cardDefId: string; missionId: string }[];
  chooseCount: number;
  randomCount: number;
  drawAfterFirst: number;
  drawAfterSide: number;
  threat?: {
    cards: { cardDefId: string; missionId: string; rewardCardDefId: string }[];
    drawAfterFirst: number;
    drawAfterMissions?: Record<string, number>;
  };
};
```

- `personal` 是红色个人支线，`chosen` 是绿色自选支线，`random` 是灰色随机支线。导入检查卡定义存在，任务属于本书且为 `kind: "side"`。三池内卡和任务各自不得重复。个人牌的 `heroUnitDefId` 对应本书英雄职业组的 `unitDefId`。数量都是非负整数。选取数量不能超过池子大小，绿池还须能按 `allyKey` 限制选足。
- 建堆时加入存档 `heroes` 对应的个人牌、全部选中的绿牌、从灰池不放回随机取出的 `randomCount` 张。服务器把它们洗匀并保存顺序。绿池大小等于 `chooseCount` 时，`p1` 的 `POST /setup` 自动纳入全部绿牌并建堆。
- 需要手选时，已绑定的 `p2` 在开局设置完成后选牌。若 `p2` 还未入席，指挥官方发入席邀请。英雄方可调用通用 `POST /api/campaigns/{id}/join`，原 `POST /api/campaigns/{id}/preparation/side-deck/join` 也可继续使用。原接口只用于需要手选绿牌的书，只能绑定 `p2`，已绑定的 `p2` 重试会取回本席存档。英雄方建档时已绑定 `p2`，等指挥官方完成设置即可选牌。
- 开局设置完成后，`p2` 调用 `POST /api/campaigns/{id}/preparation/side-deck`，提交 `{version, chosenCardDefIds}`。服务器校验选了恰好 `chooseCount` 张不同的绿牌，不能重复同一个 `allyKey`。成功时一笔写入并返回按座位投影的存档。更新过的版本返回 409 和最新存档。已建堆时也返回 409。开局设置已完成且牌堆未建好时，开第一关返回 409「等英雄方挑支线」。
- `preparation.sideDeck` 返回 `{built, revealed: {cardDefId, missionId}[], remaining, needsChoice, chooseOptions?}`。双方看到相同的翻开区和剩余张数。未翻牌的内容和顺序保存在服务器。需要手选且未建好时，`chooseOptions` 只给 `p2`，元素是 `{cardDefId, missionId, allyKey?}`。
- 首次结算 `flow.start` 的任务时翻 `drawAfterFirst` 张。之后每结算一场已翻开牌对应的支线，无论胜负都移出该牌并翻 `drawAfterSide` 张。牌堆不足时翻完剩牌。更新和结算同一笔写入，放弃任务、奖励预填和重复结算都不会抽牌。双方的整备日志记「翻开支线」和牌名，优先使用中文名。
- `threat` 是和支线分开洗、分开翻的威胁任务牌堆，例如 `{"cards": [{"cardDefId": "card-shortage", "missionId": "shortage", "rewardCardDefId": "low-supplies"}], "drawAfterFirst": 2, "drawAfterMissions": {"convoy": 1}}`。首次结算 `flow.start` 后翻 `drawAfterFirst` 张，`drawAfterMissions` 里的任务结算后再翻对应张数，不足时翻完。翻开时把 `rewardCardDefId` 那张牌发给指挥官方，这场威胁任务结算后收回，任务自己的结算已经收走的不重复收。打完威胁任务，两堆都不补牌。翻开的威胁任务和支线一起进 `story.next`，由 `p2` 选。`preparation.sideDeck.threat` 返回 `{revealed: {cardDefId, missionId, rewardCardDefId}[], remaining}`。导入检查卡牌、任务和奖励牌存在且不重复，任务为 `kind: "side"`。替换支线的整备效果只能换支线牌堆里的牌。
- 在支线选关节点，先取已翻开牌与本节点 `missionIds` 的交集，再加已登记的议程支线，并去掉已结算的任务。由 `p2` 开房或跳过。议程支线同时列入 `story.next` 和 `story.agendaSideMissionIds`，按该节点推进流程。结算议程支线不补抽支线牌。启用牌堆的存档调用 `PUT /api/campaigns/{id}/story/side-choices` 会返回 409「支线候选由支线牌堆决定，无需登记」。

依据《规则参考手册》第 17 页。基础书的 `chooseCount`、`randomCount`、`drawAfterFirst`、`drawAfterSide` 依次为 4、4、2、1。

### 可攻击的标记物和门

任务规则指定哪类物件能受攻击、生命值和防御。规则参考手册第 6 页。同格棋子和标记物分别选作目标，互不挡视线。不同对象有共同占格就有视线，距离和普通远程攻击所需距离均为 0，相邻为 1。大型棋子部分重叠和巨型棋子压住标记同样处理。同一棋子对自己没有视线。规则参考手册第 17 页允许近战攻击同格物件。另选视线起点时，只有双方实际占用该格才算同格。门仍按边测量，关闭的门仍挡移动、数格和视线。锁门是否打开由任务规则决定，见规则参考手册第 11、20 页。

- 第 6 节标记物定义及第 2 节门边可加 `attackable: {health, attackerSeats?, heroAttackersOnly?, defense?, ignoreFigureBlockers?, ignoreFigureBlockerSeat?}`，`health` 为正整数。场景初始标记、剧本 `token.place` 与 `script.doors[]` 可覆盖为同一结构或用 `null` 关闭攻击能力。门边、门组可加 `locked?: boolean`，默认未锁。一个门组以整扇门记录状态。组有配置时优先用组配置，组未配置时各引用边须使用一致的初值。初始伤害为零。
- `attackerSeats` 列出可攻击该物件的棋子阵营，值用 `p1`、`p2`。省略或填 `null` 时双方都可攻击，空数组禁止双方选作目标。可另设 `heroAttackersOnly: true` 限定攻击者为战役英雄。两项同时配置时必须都满足。自动攻击和手动攻击都检查这些限制。物件能否承受爆炸或由玩家手动记伤，仍按该物件是否有生命判定。
- `ignoreFigureBlockerSeat` 可填 `p1` 或 `p2`。对该物件的攻击预览、自动攻击和自由掷骰仅忽略指定阵营的棋子遮挡，与攻击方已有的视线例外合并。剧情中不参与阵营判定的棋子仍会挡线。不会腾空门边落点，也不会绕过墙。若同时设 `ignoreFigureBlockers: true`，仍忽略全部棋子。剧本动作 `object.set` 省略此字段时沿用原值，显式填 `null` 时清除阵营例外。
- `ignoreFigureBlockers: true` 使对该物件的攻击候选预览、目标确认和实际视线检查忽略挡线棋子。墙、关门、阻挡边和地图仍照常遮挡。省略或填 `false` 时按普通视线规则检查。
- 场景初始标记物可用 `attackTargetRef` 把自己的格作为另一枚标记的附加目标格。填写唯一公开主标记的 `ref`。两者都须公开且正面朝上，附加标记不能自带生命或串联引用。主标记可由剧本稍后设置生命。公开剧本包省略引用名。
- 桌面附加标记的 `attackTargetId` 是当前主标记的实例编号。主标记移除、不可见、未设生命或翻到背面时省略。点附加格攻击时传主标记编号。攻击列表中同一物件只出现一次，`attack.cell` 通过 `options[].cell` 选择可瞄准的格。只有一个合法格时直接使用。每格独立判距离和视线，忽略该格自身标记的阻挡，保留其他格阻挡。自由掷骰优先采用可见且最近的格，等距时主格优先。多格攻击记录 `targetCell`，伤害、防御和击毁归主标记。爆炸从命中格计算，波及同一物件多格只伤一次。其他标记的清理仍由剧本决定。
- 以格为中心的爆炸也伤及与该格相邻的可攻击物件。棋子与同格标记物视为相邻。门的相邻格是与门共边的格，扩大爆炸半径时从中心数到其中任一格，再数一步到门。同一对象每次爆炸只受一次伤害。
- `defense` 可填 `{block?, dice?, adjacentBlock?: {seat, block, perFigure?, includeSameSpace?}, adjacentHeroTest?}`。固定 `block` 为非负整数，`dice` 填防御骰编号。自动攻击掷骰时，指定阵营若至少有一枚在场且对攻击者可见的棋子相邻，就把 `adjacentBlock.block`（正整数）加一次。设置 `perFigure: true` 后，每枚符合条件的棋子各加一次。标记物按所在格判断相邻。设 `includeSameSpace: true` 时，站在标记物上的棋子也算，默认仍只加一次。门只按棋子是否占用与门共边的格判断。所有格挡一起扣穿透。省略防御时用零格挡和空骰池，现有房间存档也使用此默认值。
- 战役物件的 `defense.adjacentHeroTest` 可指定 `strength`、`insight` 或 `tech`。物件将受到正伤害时，所有相邻、在场、公开、健康且有该检定能力的英雄各检定一次，要求 1 个成功。每位通过者按自身激活标记总数减伤（含已用），最低减至 0。多格物件只算每位英雄一次。门以占据门边格为准。检定走常规三个时点，`test.kind` 为 `effect`，`test.source` 为 `object.guard`。检定记录属于英雄方。自动攻击的 `damageSuffered` 记录主目标减伤后的实伤，骰面合计不变。爆炸和顺劈逐个物件结算。间接伤害全免时不会因承伤揭示暗面标记。手动修正数值不触发。
- 第 11 节加剧本动作 `object.set {target, attackable?, locked?}`，`target` 用 `{kind: "token", ref}` 或 `{kind: "door", doorId}`，`locked` 只用于门。它可在事件中改变物件生命、攻击规则或锁定，保留已有伤害。只写 `attackable.health` 时沿用当前阵营、防御和忽略棋子遮挡设置。写 `attackerSeats` 或 `defense` 时替换该字段，填 `null` 可恢复默认值。写 `ignoreFigureBlockers` 时替换该字段，填 `false` 恢复普通视线。剧本 `door.set` 仍按任务规则开门、关门或拆除。玩家 `door.toggle` 开普通锁门时返回“门已锁”，走旧 `edgeId` 也判整扇门的设置。配置了 `openSeats` 的门通过 `interact` 花一个行动打开，照常触发开门事件。有效的 `openSeats` 随桌面的门边或 `story.doors` 返回。前端给开门和攻击各自入口。切换地图沿用第 11 节的门状态保留条件，保留同一扇门时一并保留锁定和伤害，重置或换成新门时按新初值布置。
- `attack.roll` 可提交 `target: {kind: "figure" | "token" | "door", id}`，一次只传 `target` 或旧的 `targetFigureId`。门用第 11 节组 ID，无组的门用边 ID。`Roll` 加可选 `target`，非棋子目标的旧 `targetFigureId` 为 null。服务器只接受在场、可见且可攻击的对象。已打开或已拆除的门不能攻击。防御骰和固定格挡继续由玩家按任务规则填入骰池和修正值，无防御骰可传空数组。
- 标记物测量用所在格，目标格内的棋子与标记物可分别选择。门的测量候选为所占边相邻的有效格。攻击者站在候选格上时，距离按 1、视线按有。远程攻门只从有视线的门边空格取最近距离，沿途棋子照常挡线。普通近战须与门共边，延伸近战从攻击者数至可见的门边格再加一步。现有骰池、修正和命中判定继续适用。相关规则见《规则参考手册》第 6 页。
- `attack.apply` 把净伤害加到本次记录的目标实例。目标已离场或被替换时拒绝结算。`Do({type: "object.adjust", target, damage})` 可手动增减标记物或门的伤害，伤害下限为零。攻击和调整日志用对象的可见名称，未揭示的标记物用公开标签。当前可攻击物件在 `TableView.tokens[]`、`story.doors[]` 或无组的 `map.edges[]` 返回 `health`、`damage`。所有门均可返回 `locked`，缺省为未锁。沿用第 8、11 节的暗面投影。
- 剧本条件 `{type: "retainedSuccesses", id, target: {kind: "token", ref}, op: "eq" | "gte" | "lte", value}` 比较指定互动在当前标记实例上保留的成功数。`id` 指向按引用指定该标记、单独累计成功的互动，`value` 为非负整数。标记不存在时条件不成立。尚未检定或进度已清空时按 0 算。结局奖励按结算当时的进度判断。
- 攻击使物件伤害达到生命值时，服务器在同一批次中立即摧毁。标记物按 `token.remove` 的 `reason: "destroyed"` 记录并移除，门移除其边并产生开门信号。手动伤害调整仍只修改伤害，不自动摧毁。剧本可用 `{type: "objectDamage", target, op: "eq" | "gte" | "lte", value}` 读取在场物件当前伤害，`target` 用上述剧本引用。还可用 `{type: "objectDamage", target, op: "gte", value: "health"}` 判断达到生命值。任务事件可用标记物 `removed` 且 `reason: "destroyed"`，或门 `opened`、`removed` 条件响应自动摧毁。攻击写入、摧毁与触发的事件沿用第 11 节批次和撤销。
- `attackable.retainOnDefeat: true` 使物件达到生命值时留在原位，保留实例、引用和互动。攻击和爆炸的实得伤害最多为该物件的剩余生命。伤害达到生命值时，物件从攻击和爆炸目标中排除，桌面投影返回 `incapacitated: true`，剧本可用 `objectDamage` 判断。手动调伤或剧本改生命后，服务器根据当前值重新判定是否失能。`object.set` 省略该字段时保留当前设置，显式填 `false` 时恢复默认行为。
- 标记物或门的 `attackable.defense.threatResponse: {cost, block}` 可在 p2 自动宣告攻击后、掷骰前由 p1 响应。两项均为正整数。威胁充足时，p1 收到通用待选 `attack.objectDefense`，可选 `pay` 或 `skip`。付款扣除 `cost` 点威胁并为本次防御加 `block` 点格挡。余额不足时直接继续。待选可重连，费用和伤害随攻击整批撤销。手动掷骰仍由玩家调整费用和结果。

### 存档版本与冲突

采用递增版本。选关、结算和整备会读写双方共用的流程与账目，按座位提交仍可能基于过期状态推进流程。用同一个版本让所有入口看到同一份已保存状态。

- 存档详情新增整数 `version`，新建及旧档首次读取从 0 开始。更新资料、结算、整备、发起任务、绑定、归档、跳关和登记支线每次成功写入递增一次。服务器先验证访问权限，再用同一事务核对版本、写入存档和相关房间变化。撤销可撤回的跨关改动时同样递增版本，房间内普通动作继续用桌面 `seq`。
- `PUT /api/campaigns/{id}`、登记支线、跳关和带存档的 `POST /api/rooms` 在原请求体加可选的 `version`。删除存档可用 `If-Match: "<version>"`。旧接口省略版本时按旧方式写入，新前端的存档写入都提交所读取的版本。房间归档及首次座位绑定使用事务内的当前版本，校验目标仍是活跃房间，并只更新其负责的字段。
- `campaign.settle` 可带 `campaignVersion`，新操作 `campaign.useAgenda` 提交必填的 `campaignVersion`，房间视图发当前 `campaignVersion`。结算预填记录生成时的版本，前端以开始编辑时所用的版本提交。启用整备后，结算的货币调整按已确认奖励和稳定资源键处理，秘密持有信息由服务器保管，客户端提交的旧 `sides` 只写可编辑账目。仍按原接口接受普通战役的整份 `sides`。
- 请求版本和存档当前版本不相等时，REST 返回 HTTP 409 及 `{code: "campaign_version_conflict", error, campaign}`。SignalR 返回 `{ok: false, code: "campaign_version_conflict", error, campaign}`。其中 `campaign` 为按本人权限过滤的最新存档。其它 409 继续用原含义。客户端展示已保存的新状态，保留本地草稿供玩家核对并重新提交。

### 实现拆分

- 后端三个 PR。第一个给存档写入和结算加版本与冲突响应。第二个接版本规则，实现战役页开局设置、双方并行整备、交易与手动修正、可见性和开局摆卡。第三个实现标记物及门的攻击、地图与剧本兼容，可和前两个并行。
- 前端三块。先接版本字段和冲突恢复，再接整备选择、购买、出售及公开桌面区。攻击对象的选择、锁门、伤害和摧毁界面可并行。整备和攻击分别用原创占位内容联调，再在玩家本机验证完整战役。

### 开场秘密选择开放组

英雄摆放前，指挥官方收到 `action.choice.kind = "story.openGroups"`。单独画选组面板。只在本地加减，选齐后一次确认。不要自动回答唯一的确认项。

- `choice.openGroups: {count: number, candidates: {unitDefId: string, cost: number, total: number, remaining: number, shared: boolean}[], unavailable: {unitDefId: string, cost: number, total: number, reason: string}[]}`。按单位编号取牌名和图。费用是部署费用，选牌时不付。每种可选 0 到 remaining 份。所有 shared 的份数合起来只占一个名额，其他每份占一个。count 是本次应占的名额，候选不足时已下调。没有可选组直接继续。
- 仅指挥官方看得到两份名单。`total` 是本关这种牌的总份数。`unavailable` 只列符合条件、但被本关初始组或预备组用完的部署牌。按 `reason` 显示原因，不能选入。旧待选缺少 `total` 时，按开房时的内容包和本关共享上限补齐，保留原候选和剩余数。
- `choice.options` 只有 `{id:"confirm",label:"确认开放组"}`。照常带上 requestId、seq、choiceId，提交 `choice.resolve`，另带 `optionId:"confirm", unitDefIds:["u1","u1","u2"]`。同一种选几份就写几次。无效名单整份拒绝，仍可重选。
- 等待席和旁观只有 `optionCount:0, waitText:"选开放组"`。不显示候选、已选内容或数量。掉线重连以当前待选为准。已有专门选组效果的任务仍按原效果回答。已开局房间不补问。
- 单位可填 `openGroupEligible?: boolean`。填 false 时，通用开放组和剧本指定的自选开放组都不列它，不影响剧本指定部署、预留、回手或增援。同一 `cardId` 只列一次，初始组和预备组的变体共用份数。没有牌号时按单位编号计。
- 专门选组、秘密预留和分批预留只给选择方候选，其他人收到的 `optionCount` 为 0。暗组落位前，公开费用记录和撤销摘要不写组名。
- 单位可填 `deploymentCopies?: number`，正整数，缺省 1。页面只用本次候选里的 remaining，不自行扣初始组和预备组。
