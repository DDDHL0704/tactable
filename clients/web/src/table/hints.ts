// 地图上的地形和通行例外提示（#184）：哪些格对哪些棋子按别的地形算、哪些墙和门谁能穿过。
// 只拼提示文字，判定（移动范围、数格、视线、合法目标）全按服务器的查询，前端不重算。

import type { EdgePassage, ExceptionScope, MapDef, Seat, TerrainOverride, Token, TokenDef, Tracker, UnitDef } from "../api/types";
import { attributeName, tokenName, zhName } from "./labels";
import type { MapHint } from "./MapView";
import { isTerrainNow } from "./terrain";

const TERRAIN_NAMES: Record<string, string> = { ".": "普通地形", "~": "困难地形", "x": "不可通行", "#": "阻挡地形" };

type Names = { units: Map<string, UnitDef>; trackers: Tracker[]; seatName: (s: Seat) => string };

/** 规则管哪些棋子：某一方的某几种单位、某一方、某几种单位，都没写就是所有棋子。 */
function who(r: ExceptionScope, n: Names) {
  const units = (r.unitDefIds ?? []).map((id) => {
    const u = n.units.get(id);
    return u ? zhName(u) : id;
  });
  const unitPart = units.length ? units.join("、") : null;
  const seatPart = r.seat ? n.seatName(r.seat) : null;
  if (seatPart && unitPart) return `${seatPart}的${unitPart}`;
  return unitPart ?? seatPart ?? "所有棋子";
}

/** 挂在公开计数器上的规则：还没到阈值时说一句什么时候才算；到了就不再提。 */
function when(r: ExceptionScope, n: Names) {
  if (!r.trackerId || r.minValue == null) return "";
  const t = n.trackers.find((x) => x.id === r.trackerId);
  if (t && t.value >= r.minValue) return "";
  return `，${t?.name ?? r.trackerId}到 ${r.minValue} 才算`;
}

const exception = (o: TerrainOverride, n: Names) =>
  `${who(o, n)}在这里按${TERRAIN_NAMES[o.terrain] ?? o.terrain}算${o.movementOnly ? "，只影响移动" : ""}${when(o, n)}`;

/** 边两侧的格子：h 是上下两格，v 是左右两格（编号写法见契约第 2 节）。 */
function edgeCells(id: string): [number, number][] {
  const [x, y] = id.slice(2).split(",").map(Number);
  return [[x, y], id[0] === "h" ? [x, y - 1] : [x - 1, y]];
}

/** 一条边的通行例外写成一句。要靠两侧标记才能过的，标记没凑齐时现在就过不去，返回 null，不画。 */
function passage(p: EdgePassage, edgeId: string, tokens: Token[], tokenDefs: Map<string, TokenDef>, n: Names) {
  const notes: string[] = [];
  if (p.tokenDefIds) {
    // 两侧要是同一种标记，各出一种不算。
    const id = p.tokenDefIds.find((d) => edgeCells(edgeId).every(([x, y]) => tokens.some((t) => t.defId === d && t.faceUp && t.x === x && t.y === y)));
    if (!id) return null;
    const def = tokenDefs.get(id);
    notes.push(`两侧各要一枚${def ? zhName(def) : id}`);
  }
  if (p.movementOnly) notes.push("只限移动和推动");
  if (p.adjacent) notes.push(p.adjacentGroup ? "要贴着这扇门任一段" : "要贴着这条边");
  return `${who(p, n)}可以穿过${notes.length ? `（${notes.join("，")}）` : ""}${when(p, n)}`;
}

/** 困难地形：连成一片的算一处，描出轮廓，角上写走进来多花几点。map 是画图用的那份（terrainNow）。 */
export function roughHints(map: MapDef): MapHint[] {
  const left = new Set(map.terrain.flatMap((row, y) => [...row].flatMap((ch, x) => (ch === "~" ? [`${x},${y}`] : []))));
  const out: MapHint[] = [];
  for (const start of left) {
    const cells: [number, number][] = [];
    const queue = [start];
    left.delete(start);
    for (let key = queue.pop(); key; key = queue.pop()) {
      const [x, y] = key.split(",").map(Number);
      cells.push([x, y]);
      for (const next of [`${x + 1},${y}`, `${x - 1},${y}`, `${x},${y + 1}`, `${x},${y - 1}`]) if (left.delete(next)) queue.push(next);
    }
    out.push({ key: `rough${start}`, cells, tag: "困难 +1", text: "困难地形：每走进一格多花 1 点移动" });
  }
  return out;
}

export function mapHints(map: MapDef, tokens: Token[], tokenDefs: Map<string, TokenDef>, n: Names): MapHint[] {
  const out: MapHint[] = [];
  // 公开正面、放在地上的标记物（路障之类）让所在格多一层地形限制，有的还收入格费、挡数格。
  const onTokens: MapHint[] = [];
  const told = new Set<string>();
  for (const t of tokens) {
    const def = t.defId ? tokenDefs.get(t.defId) : undefined;
    const rules = tokenRules(t, def, map, n);
    if (!rules.length) continue;
    onTokens.push({ key: `k${t.id}`, cells: [[t.x, t.y]], text: `${tokenName(t, def)}：${rules.join("；")}` });
    if (def?.terrain) told.add(`${t.x},${t.y}`);
  }
  (map.terrainOverrides ?? []).forEach((o, i) => {
    // 标记的说明里已经写了这格的例外，不再叠一条：悬停只出一条，叠着会漏掉“不可通行”。
    const cells = o.cells.filter(([x, y]) => !told.has(`${x},${y}`));
    if (!cells.length || isTerrainNow(o, n.trackers)) return;
    out.push({ key: `t${i}`, cells, text: exception(o, n) });
  });
  if (map.lookoutCells?.length) out.push({ key: "lookout", cells: map.lookoutCells, text: "瞭望格：从这里看出去、从外面看进来，视线和距离都不受墙和棋子阻挡" });
  for (const e of map.edges) {
    const text = (e.passThrough ?? []).flatMap((p) => passage(p, e.id, tokens, tokenDefs, n) ?? []).join("；");
    if (text) out.push({ key: `e${e.id}`, edgeId: e.id, text });
  }
  return [...out, ...onTokens];
}

/**
 * 标记物对移动和数格的影响，一条一句：地形、入格费（#1091）、挡数格（#1091）。
 * 这几条都只在标记公开、正面朝上、没被带着时生效，别的时候返回空。地图提示和标记详情共用。
 * 地图对这一格另有例外的（路障只挡一方）跟着写出来：服务器先叠标记再算例外，只写标记的地形会让能过的一方以为过不去。
 */
export function tokenRules(t: Token, def: TokenDef | undefined, map: MapDef, n: Names) {
  if (!def || !t.faceUp || t.carrierFigureId) return [];
  const out: string[] = [];
  if (def.terrain) {
    out.push(TERRAIN_NAMES[def.terrain]);
    for (const o of map.terrainOverrides ?? []) if (o.cells.some(([x, y]) => x === t.x && y === t.y)) out.push(exception(o, n));
  }
  const cost = def.entryCost;
  if (cost) out.push(`${n.seatName(cost.seat)}进入要花 ${cost.points} 点移动${cost.attribute ? `，可先做${attributeName(cost.attribute)}检定减费` : ""}`);
  if (def.blocksDistance) out.push("数格不能穿过");
  return out;
}
