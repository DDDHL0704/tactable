// 地图上的地形和通行例外提示（#184）：哪些格对哪些棋子按别的地形算、哪些墙和门谁能穿过。
// 只拼提示文字，判定（移动范围、数格、视线、合法目标）全按服务器的查询，前端不重算。

import type { ExceptionScope, MapDef, Seat, Token, TokenDef, Tracker, UnitDef } from "../api/types";
import { tokenName, zhName } from "./labels";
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

export function mapHints(map: MapDef, tokens: Token[], tokenDefs: Map<string, TokenDef>, n: Names): MapHint[] {
  const out: MapHint[] = [];
  (map.terrainOverrides ?? []).forEach((o, i) => {
    if (!o.cells.length) return;
    const only = o.movementOnly ? "，只影响移动" : "";
    out.push({ key: `t${i}`, cells: o.cells, text: `${who(o, n)}在这里按${TERRAIN_NAMES[o.terrain] ?? o.terrain}算${only}${when(o, n)}` });
  });
  for (const e of map.edges) {
    if (!e.passThrough?.length) continue;
    const text = e.passThrough.map((p) => `${who(p, n)}可以穿过${p.adjacent ? "（要贴着这条边）" : ""}${when(p, n)}`).join("；");
    out.push({ key: `e${e.id}`, edgeId: e.id, text });
  }
  // 公开正面、放在地上的标记物（路障之类）让所在格多一层地形限制。
  for (const t of tokens) {
    const def = t.defId ? tokenDefs.get(t.defId) : undefined;
    if (!def?.terrain || !t.faceUp || t.carrierFigureId) continue;
    out.push({ key: `k${t.id}`, cells: [[t.x, t.y]], text: `${tokenName(t, def)}：${TERRAIN_NAMES[def.terrain]}` });
  }
  return out;
}
