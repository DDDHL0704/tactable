// 地图上的地形和通行例外提示（#184）：哪些格对哪些棋子按别的地形算、哪些墙和门谁能穿过。
// 只拼提示文字，判定（移动范围、数格、视线、合法目标）全按服务器的查询，前端不重算。

import type { ExceptionScope, MapDef, Seat, TerrainOverride, Token, TokenDef, Tracker, UnitDef } from "../api/types";
import { attributeName, tokenName, zhName } from "./labels";
import type { MapHint } from "./MapView";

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

/** 对所有棋子都算数、而且现在就生效的地形覆盖（塌方、涨水这类）：它就是地形，不是谁的例外。 */
const isTerrainNow = (o: TerrainOverride, trackers: Tracker[]) =>
  !o.seat && !o.unitDefIds?.length && !o.movementOnly && (!o.trackerId || (trackers.find((t) => t.id === o.trackerId)?.value ?? 0) >= (o.minValue ?? 0));

/** 画图用的地图：把现在生效的地形覆盖画进 terrain，和印在板上的困难、阻挡地形一个样子。没有这种覆盖时原样返回。 */
export function terrainNow(map: MapDef, trackers: Tracker[]): MapDef {
  const now = (map.terrainOverrides ?? []).filter((o) => isTerrainNow(o, trackers));
  if (!now.length) return map;
  const rows = map.terrain.map((row) => [...row]);
  // 写在后面的盖住前面的，和服务器一致。
  for (const o of now) for (const [x, y] of o.cells) if (rows[y]?.[x]) rows[y][x] = o.terrain;
  return { ...map, terrain: rows.map((r) => r.join("")) };
}

export function mapHints(map: MapDef, tokens: Token[], tokenDefs: Map<string, TokenDef>, n: Names): MapHint[] {
  const out: MapHint[] = [];
  (map.terrainOverrides ?? []).forEach((o, i) => {
    if (!o.cells.length || isTerrainNow(o, n.trackers)) return;
    const only = o.movementOnly ? "，只影响移动" : "";
    out.push({ key: `t${i}`, cells: o.cells, text: `${who(o, n)}在这里按${TERRAIN_NAMES[o.terrain] ?? o.terrain}算${only}${when(o, n)}` });
  });
  if (map.lookoutCells?.length) out.push({ key: "lookout", cells: map.lookoutCells, text: "瞭望格：从这里看出去、从外面看进来，视线和距离都不受墙和棋子阻挡" });
  for (const e of map.edges) {
    if (!e.passThrough?.length) continue;
    const text = e.passThrough.map((p) => `${who(p, n)}可以穿过${p.adjacent ? "（要贴着这条边）" : ""}${when(p, n)}`).join("；");
    out.push({ key: `e${e.id}`, edgeId: e.id, text });
  }
  // 公开正面、放在地上的标记物（路障之类）让所在格多一层地形限制，有的还收入格费、挡数格。
  for (const t of tokens) {
    const def = t.defId ? tokenDefs.get(t.defId) : undefined;
    const rules = tokenRules(t, def, n.seatName);
    if (rules.length) out.push({ key: `k${t.id}`, cells: [[t.x, t.y]], text: `${tokenName(t, def)}：${rules.join("；")}` });
  }
  return out;
}

/**
 * 标记物对移动和数格的影响，一条一句：地形、入格费（#1091）、挡数格（#1091）。
 * 这几条都只在标记公开、正面朝上、没被带着时生效，别的时候返回空。地图提示和标记详情共用。
 */
export function tokenRules(t: Token, def: TokenDef | undefined, seatName: (s: Seat) => string) {
  if (!def || !t.faceUp || t.carrierFigureId) return [];
  const out: string[] = [];
  if (def.terrain) out.push(TERRAIN_NAMES[def.terrain]);
  const cost = def.entryCost;
  if (cost) out.push(`${seatName(cost.seat)}进入要花 ${cost.points} 点移动${cost.attribute ? `，可先做${attributeName(cost.attribute)}检定减费` : ""}`);
  if (def.blocksDistance) out.push("数格不能穿过");
  return out;
}
