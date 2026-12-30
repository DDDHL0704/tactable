// 任务内换图（第 11 节扩展书补充）：指挥官方触发换图事件前，先看目标地图，给棋子和标记物定落点。
// 不动的对象默认原地保留，带 offset 时整体平移（滚动地图），限定了来源区域的只平移区域里的（#459）；reset 的换图默认回备战区、收起。
// 区域带转向的（#1144）先把区域里的对象转 90 度再平移，转过的底座宽高对调。
// 剧本开了 nearestLanding 时，放不下的由服务器就近找格子，这里按同一套找法和顺序预先摆出来（#619、#676），
// 棋子还要按目标地图的地形判断能不能落（#699），有机动的不看地形（#722）。离场棋子可以限定只落在目标地图的某个区域里（#701）。
// 剧本给标记物定了落点的，默认就放在那一格（#713）。
// 新地图放不下的、和别的棋子底座重叠的必须挪或收，才能提交。

import { useEffect, useMemo, useRef, useState } from "react";
import type { ContentPackage, MapDef, Owner, TableView, TerrainOverride, TokenDef, Tracker, UnitDef } from "../api/types";
import { MapDefs } from "../table/mapDefs";
import { CELL, Edges, isVoid, Terrain, TileBase, TileImage } from "../table/MapView";
import { figureNo, sayFigure, zhName } from "../table/labels";
import { skin, toBody, useEsc } from "./StoryParts";
import { storyZh, type StoryState, type StoryText, type Storybook } from "./story";

type Cell = [number, number];
export type MapMoves = {
  seq: number;
  figures?: { figureId: string; cell: Cell | null }[];
  tokens?: { tokenId: string; cell: Cell | null }[];
};
type CellTest = (x: number, y: number) => boolean;
type Adjust = { damage: number; strain: number };
/**
 * inRegion：限定了来源区域时，这一格在不在区域里；没限定是 null，所有对象都平移。
 * stowIn：这些格子里没人拿着的标记物换图时收起。departing、adjust：占格碰到离场区域的棋子先受的伤害和疲劳，
 * adjustBy 说 adjust 按单位阵营还是按棋子的控制座位查（#701）。landIn：离场棋子在目标地图上只能落在这些格子（"x,y"），没限定是 null。
 * nearest：默认落点放不下时就近找格子（#619）。
 * tokenLandings：剧本给标记物定的落点（#713），键是标记实例 ID。
 * rotation：区域转向（#1144），90 顺时针、-90 逆时针，只作用于平移的那些对象；没有是 null。
 */
export type MapSwitch = {
  stageId: string;
  reset: boolean;
  offset: Cell;
  rotation: 90 | -90 | null;
  map: MapDef;
  inRegion: CellTest | null;
  stowIn: CellTest | null;
  departing: CellTest | null;
  adjust: Record<string, Adjust> | null;
  adjustBy: "faction" | "owner";
  landIn: Set<string> | null;
  nearest: boolean;
  tokenLandings: Map<string, Cell>;
};

/** 这个待触发事件是不是换图：第一个动作是 map.switch。返回目标阶段、整体偏移、平移的来源区域和它的整张地图。 */
export function mapSwitchOf(story: StoryState, eventId: string, pkg: ContentPackage, scenarioId: string): MapSwitch | null {
  const first = story.script?.events?.find((e) => e.id === eventId)?.actions?.[0];
  if (first?.type !== "map.switch" || !first.stageId) return null;
  // 切回开局阶段用场景本身的地图（内容包里有）；后续阶段的地图只在指挥官的剧本里。
  const map =
    first.stageId === "initial"
      ? pkg.maps.find((m) => m.id === pkg.scenarios.find((s) => s.id === scenarioId)?.mapId)
      : story.script?.mapStages?.find((s) => s.id === first.stageId)?.map;
  if (!map) return null;
  // 各种来源区域都按换图前（当前）阶段声明的格子算，和服务器一致；当前阶段没有这个区域时服务器会拒绝，这里就当没有对象在区域里。
  const stageId = story.mapStageId ?? "initial";
  const regions = stageId === "initial" ? story.script?.regions : story.script?.mapStages?.find((s) => s.id === stageId)?.regions;
  const regionTest = (id?: string | null): CellTest | null => {
    if (!id) return null;
    const cells = new Set((regions?.find((r) => r.id === id)?.cells ?? []).map(([x, y]) => `${x},${y}`));
    return (x, y) => cells.has(`${x},${y}`);
  };
  const departing = regionTest(first.departingRegionId);
  // 离场落点区域按换图后的阶段找（#701）。
  const targetRegions = first.stageId === "initial" ? story.script?.regions : story.script?.mapStages?.find((s) => s.id === first.stageId)?.regions;
  const landRegion = departing && first.departingLandingRegionId ? targetRegions?.find((r) => r.id === first.departingLandingRegionId) : undefined;
  return {
    stageId: first.stageId,
    reset: Boolean(first.reset),
    offset: first.offset ?? [0, 0],
    rotation: first.offsetRotation === 90 || first.offsetRotation === -90 ? first.offsetRotation : null,
    map,
    inRegion: regionTest(first.offsetRegionId),
    stowIn: regionTest(first.stowTokensInRegionId),
    departing,
    adjust: departing ? (first.ownerAdjustments ?? first.factionAdjustments ?? null) : null,
    adjustBy: first.ownerAdjustments ? "owner" : "faction",
    landIn: landRegion ? new Set(landRegion.cells.map(([x, y]) => `${x},${y}`)) : null,
    nearest: Boolean(first.nearestLanding),
    tokenLandings: new Map(
      Object.entries(story.pending?.find((p) => p.id === eventId)?.tokenLandings ?? {}).map(([id, c]): [string, Cell] => [id, [c.x, c.y]]),
    ),
  };
}

/** stow：在收起区域里、没人拿着的标记物。departing：占格碰到离场区域的棋子。adjust：离场前要受的伤害和疲劳，没有是 null。 */
type Piece = {
  key: string;
  id: string;
  kind: "figure" | "token";
  /** 棋子的单位，地形覆盖按它认（#699）；标记物是 null。 */
  unitDefId: string | null;
  /** 棋子当前有机动（#722），落点不看地形；标记物是 false。 */
  mobile: boolean;
  name: string;
  label: string;
  seat: Owner | null;
  color: string | null;
  /** 落到新地图上的宽高：随区域转向的（turned）已经对调过。 */
  w: number;
  h: number;
  from: Cell;
  /** 整个底座随区域转了 90 度（#1144）：换图前的宽高是 h、w。 */
  turned: boolean;
  stow: boolean;
  departing: boolean;
  adjust: Adjust | null;
};
type Footprint = { id: string; from: Cell; w: number; h: number; turned?: boolean; stow?: boolean };

/** 落点合法：完整占格都在新地图里，且不是地图外的空格。null（收起、回备战区）总是合法。 */
const fits = (map: MapDef, p: { w: number; h: number }, at: Cell | null) => {
  if (!at) return true;
  for (let dx = 0; dx < p.w; dx++)
    for (let dy = 0; dy < p.h; dy++) {
      const x = at[0] + dx;
      const y = at[1] + dy;
      if (x < 0 || y < 0 || x >= map.width || y >= map.height || isVoid(map, x, y)) return false;
    }
  return true;
};

/** 一枚棋子能不能落在 at（左上格）：合法格子里再加棋子自己的地形规则。 */
type LandTest = (p: Piece, at: Cell) => boolean;

/** 地形覆盖对这枚棋子生不生效：座位、单位、公开计数器都对得上才算；计数器没写门槛的不算（和服务器一样）。 */
const overrideFor = (o: TerrainOverride, p: Piece, trackers: Tracker[]) =>
  (!o.seat || o.seat === p.seat) &&
  (!o.unitDefIds || (p.unitDefId !== null && o.unitDefIds.includes(p.unitDefId))) &&
  (!o.trackerId || trackers.some((t) => t.id === o.trackerId && t.owner === null && o.minValue != null && t.value >= o.minValue));

/**
 * 棋子落点的判断，照服务器（#699）：
 * - 没开 nearestLanding：完整底座都在新地图里、不是空格就行。
 * - 开了：另外每格按目标地图的地形，套上对这枚棋子生效的地形覆盖（只影响移动的也算，后写的盖前面的），必须是空地或困难地形；
 *   旧图的标记物还没迁过去，不算它们的地形。有机动的棋子不看地形（#722），只要底座都在图里。
 */
function figureLanding(target: MapSwitch, trackers: Tracker[]): LandTest {
  const { map } = target;
  if (!target.nearest) return (p, at) => fits(map, p, at);
  const terrains = new Map<string, Map<string, string>>();
  const overrides = (p: Piece) => {
    let over = terrains.get(p.key);
    if (!over) {
      over = new Map();
      for (const o of map.terrainOverrides ?? []) if (overrideFor(o, p, trackers)) for (const [x, y] of o.cells) over.set(`${x},${y}`, o.terrain);
      terrains.set(p.key, over);
    }
    return over;
  };
  return (p, at) => {
    if (!fits(map, p, at)) return false;
    if (p.mobile) return true;
    const over = overrides(p);
    return footprint(p, at).every((c) => {
      const [x, y] = c.split(",").map(Number);
      const t = over.get(c) ?? map.terrain[y][x];
      return t === "." || t === "~";
    });
  };
}

/** 换图前的完整底座（宽、高）都在平移区域里：没限定区域时总算在里面。 */
function shifts(target: MapSwitch, from: Cell, w: number, h: number) {
  const { inRegion } = target;
  for (let dx = 0; dx < w; dx++) for (let dy = 0; dy < h; dy++) if (inRegion && !inRegion(from[0] + dx, from[1] + dy)) return false;
  return true;
}

/**
 * 平移后的格子：限定了来源区域时，棋子完整占格、标记物所在格都在区域里才平移，其余留在原坐标（#459）；没限定就全部平移。
 * 区域带转向时（#1144）照契约先转再移：顺时针每格 (x, y) 到 (dx - y, dy + x)，逆时针到 (dx + y, dy - x)，取转后底座的左上格。
 */
function shiftedCell(target: MapSwitch, p: Footprint): Cell {
  const w = p.turned ? p.h : p.w;
  const h = p.turned ? p.w : p.h;
  if (!shifts(target, p.from, w, h)) return p.from;
  const [dx, dy] = target.offset;
  const [x, y] = p.from;
  if (target.rotation === 90) return [dx - (y + h - 1), dy + x];
  if (target.rotation === -90) return [dx + y, dy - (x + w - 1)];
  return [x + dx, y + dy];
}

/** 底座占的格子，写成 "x,y"。 */
function footprint(p: { w: number; h: number }, at: Cell): string[] {
  const out: string[] = [];
  for (let dx = 0; dx < p.w; dx++) for (let dy = 0; dy < p.h; dy++) out.push(`${at[0] + dx},${at[1] + dy}`);
  return out;
}

/**
 * 和服务器 nearestLanding 同一套找法：从平移后的格子起按切比雪夫距离找最近的合法落点，同距离先取行号小的、再取列号小的；
 * 棋子按完整底座，并避开 taken 里已经有棋子的格子（#676，标记物不传，和棋子同格不算冲突）。
 * 逐行逐列扫、只在更近时替换，扫描顺序本身就是平局规则。整张图都放不下返回 null。
 */
function nearestCell(map: MapDef, p: { w: number; h: number }, from: Cell, ok: (at: Cell) => boolean, taken?: Set<string>): Cell | null {
  let best: Cell | null = null;
  let bestDistance = Infinity;
  for (let y = 0; y < map.height; y++)
    for (let x = 0; x < map.width; x++) {
      const d = Math.max(Math.abs(x - from[0]), Math.abs(y - from[1]));
      if (d < bestDistance && ok([x, y]) && !(taken && footprint(p, [x, y]).some((c) => taken.has(c)))) {
        best = [x, y];
        bestDistance = d;
      }
    }
  return best;
}

/**
 * 标记物换图后默认落在哪：剧本定了落点的放在那一格，reset、收起区域都不管（#713，和服务器一样，放不下就标“放不下”）；
 * 其余 reset 收起；收起区域里没人拿着的收起；再其余按平移后的格子。
 * 开了 nearestLanding 时平移后放不下的就近挪（#619），标记物之间、和棋子同格都不算冲突；整张图都放不下就仍给平移后的格子，界面照样标“放不下”。
 */
function tokenCell(target: MapSwitch, p: Footprint): Cell | null {
  const scripted = target.tokenLandings.get(p.id);
  if (scripted) return scripted;
  if (target.reset || p.stow) return null;
  const at = shiftedCell(target, p);
  if (!target.nearest || fits(target.map, p, at)) return at;
  return nearestCell(target.map, p, at, (c) => fits(target.map, p, c)) ?? at;
}

/**
 * 棋子的落点和状态：ok 照常；near 被就近挪过；bad 放不下；taken 和已保留的棋子底座重叠（服务器回“落点被占”）；
 * out 离场棋子指定的落点底座超出了落点区域（#701）。
 */
type Landing = { cell: Cell | null; state: "ok" | "near" | "bad" | "taken" | "out" };
const blockedState = (l: Landing) => l.state === "bad" || l.state === "taken" || l.state === "out";

/**
 * 全部棋子换图后落在哪，照服务器的顺序（#676）：
 * 1. 先保留原地不动的（平移后的格子就是现在的格子），再保留平移过去的，最后是玩家指定的；同一档按桌面顺序。
 *    落点放不下或和已保留的底座重叠时：指定的、没开 nearestLanding 的直接判失败，其余留到第 2 步。
 * 2. 按桌面顺序，把还没落下的逐枚就近放，避开前面已经占的格子。
 * 限定了离场落点区域时（#701），离场棋子不留原地也不按默认落点：起点总按整个偏移量算（不看平移区域），
 * 没指定的等第 2 步在区域里找完整底座放得下的最近空位，指定的底座要整个在区域里。
 * reset 的换图没指定的回备战区；指定回备战区（null）的总是合法。
 */
function planFigures(target: MapSwitch, figures: Piece[], moves: Map<string, Cell | null>, ok: LandTest): Map<string, Landing> {
  const { map } = target;
  const out = new Map<string, Landing>();
  const taken = new Set<string>();
  const entries = figures.map((p) => {
    const zone = p.departing ? target.landIn : null;
    const origin: Cell = zone ? [p.from[0] + target.offset[0], p.from[1] + target.offset[1]] : shiftedCell(target, p);
    const explicit = moves.has(p.key);
    // 服务器的默认落点只看左上格在不在图里，底座和空格留给下面的合法检查。
    const inside = origin[0] >= 0 && origin[1] >= 0 && origin[0] < map.width && origin[1] < map.height;
    const cell = explicit ? moves.get(p.key)! : !target.reset && inside && !zone ? origin : null;
    const rank = explicit ? 2 : cell && cell[0] === p.from[0] && cell[1] === p.from[1] ? 0 : 1;
    return { p, origin, cell, explicit, rank, zone };
  });
  for (const e of [0, 1, 2].flatMap((r) => entries.filter((x) => x.rank === r))) {
    if (!e.cell || !ok(e.p, e.cell)) {
      if (e.explicit ? e.cell !== null : !target.reset && !target.nearest) out.set(e.p.key, { cell: e.cell ?? e.origin, state: "bad" });
      continue;
    }
    const cells = footprint(e.p, e.cell);
    if (e.zone && cells.some((c) => !e.zone!.has(c))) {
      out.set(e.p.key, { cell: e.cell, state: "out" });
      continue;
    }
    if (cells.some((c) => taken.has(c))) {
      if (e.explicit || !target.nearest) out.set(e.p.key, { cell: e.cell, state: "taken" });
      continue;
    }
    cells.forEach((c) => taken.add(c));
    out.set(e.p.key, { cell: e.cell, state: "ok" });
  }
  for (const e of entries) {
    if (out.has(e.p.key)) continue;
    if (target.reset || e.explicit) {
      out.set(e.p.key, { cell: null, state: "ok" });
      continue;
    }
    const zone = e.zone;
    const near = nearestCell(map, e.p, e.origin, (c) => ok(e.p, c) && (!zone || footprint(e.p, c).every((k) => zone.has(k))), taken);
    if (!near) {
      out.set(e.p.key, { cell: e.origin, state: "bad" });
      continue;
    }
    footprint(e.p, near).forEach((c) => taken.add(c));
    out.set(e.p.key, { cell: near, state: "near" });
  }
  return out;
}

/** 离场调整写成一句：先受几点伤害、几点疲劳。 */
const adjustText = (a: Adjust) => `先受 ${[a.damage > 0 ? `${a.damage} 伤害` : "", a.strain > 0 ? `${a.strain} 疲劳` : ""].filter(Boolean).join("、")}`;

export function MapSwitchPlan(props: {
  book?: Storybook | null;
  title: StoryText;
  target: MapSwitch;
  view: TableView;
  units: Map<string, UnitDef>;
  tokenDefs: Map<string, TokenDef>;
  onSubmit: (moves: MapMoves | undefined) => Promise<string | null>;
  onClose: () => void;
}) {
  const { book, title, target, view, units, tokenDefs, onSubmit, onClose } = props;
  const map = target.map;
  useEsc(onClose);
  // 玩家改过的落点；没改的按默认（原坐标加偏移，reset 时收起、回备战区，偏移不算）。
  const [moves, setMoves] = useState<Map<string, Cell | null>>(new Map());
  const [picked, setPicked] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  // 落点是按哪一刻的桌面定的：提交时带上，桌面变了后端会拒绝，再按最新桌面重选。
  const [baseSeq, setBaseSeq] = useState(view.seq);
  const liveSeq = useRef(view.seq);
  liveSeq.current = view.seq;
  useEffect(() => {
    if (moves.size === 0) setBaseSeq(view.seq);
  }, [view.seq, moves.size]);

  const pieces = useMemo<Piece[]>(
    () => [
      ...view.figures
        .filter((f) => f.x !== null && f.y !== null)
        .map((f) => {
          // 离场调整：完整占格碰到离场区域就算（和服务器一样看重叠），再按单位阵营或控制座位（#701）查调整数；两项都是 0 不提。
          let touches = false;
          for (let dx = 0; dx < f.w; dx++) for (let dy = 0; dy < f.h; dy++) if (target.departing?.(f.x! + dx, f.y! + dy)) touches = true;
          const key = target.adjustBy === "owner" ? f.owner : units.get(f.unitDefId)?.faction;
          const adjust = touches && key ? (target.adjust?.[key] ?? null) : null;
          // 随区域转向的底座落地后宽高对调（#1144），落点、占格、预览都按对调后的算。
          const turned = target.rotation !== null && f.w !== f.h && shifts(target, [f.x!, f.y!], f.w, f.h);
          return {
            key: `f:${f.id}`,
            id: f.id,
            kind: "figure" as const,
            name: sayFigure(f, units, view),
            label: figureNo(f, units.get(f.unitDefId)),
            unitDefId: f.unitDefId,
            mobile: Boolean(f.mobile),
            seat: f.owner,
            color: null,
            w: turned ? f.h : f.w,
            h: turned ? f.w : f.h,
            from: [f.x!, f.y!] as Cell,
            turned,
            stow: false,
            departing: touches,
            adjust: adjust && (adjust.damage > 0 || adjust.strain > 0) ? adjust : null,
          };
        }),
      ...view.tokens.map((t) => {
        const def = t.defId ? tokenDefs.get(t.defId) : undefined;
        const name = t.label.trim() || (def ? zhName(def) : "标记物");
        const stow = Boolean(target.stowIn?.(t.x, t.y)) && !t.carrierFigureId;
        return { key: `t:${t.id}`, id: t.id, kind: "token" as const, unitDefId: null, mobile: false, name, label: name.slice(0, 1), seat: t.owner, color: t.color ?? def?.color ?? null, w: 1, h: 1, from: [t.x, t.y] as Cell, turned: false, stow, departing: false, adjust: null };
      }),
    ],
    [view.figures, view.tokens, units, tokenDefs, target],
  );
  // 棋子的落点互相影响（#676），整批一起算；没改过的叫“自动落点”，只看玩家改过的别的棋子。
  const figurePieces = useMemo(() => pieces.filter((p) => p.kind === "figure"), [pieces]);
  const landOk = useMemo(() => figureLanding(target, view.trackers), [target, view.trackers]);
  const plan = useMemo(() => planFigures(target, figurePieces, moves, landOk), [target, figurePieces, moves, landOk]);
  const autoPlan = useMemo(() => planFigures(target, figurePieces, new Map(), landOk), [target, figurePieces, landOk]);
  const landing = (p: Piece): Landing => {
    if (p.kind === "figure") return plan.get(p.key)!;
    const cell = moves.has(p.key) ? moves.get(p.key)! : tokenCell(target, p);
    return { cell, state: fits(map, p, cell) ? "ok" : "bad" };
  };
  const destOf = (p: Piece) => landing(p).cell;
  const blocked = (p: Piece) => blockedState(landing(p));
  const bad = pieces.filter(blocked);
  // 被就近挪过的（#619）：平移后放不下，或格子已经被别的棋子占了（#676）。
  const landedNear = (p: Piece) => landing(p).state === "near";
  // 什么都不改时就放不下（或被占）的排最前，就近挪过和离场受伤的其次，玩家一眼看到要看哪些；处理完不挪位置，免得列表在手底下跳。
  const autoBlocked = (p: Piece) => (p.kind === "figure" ? blockedState(autoPlan.get(p.key)!) : !fits(map, p, tokenCell(target, p)));
  const scripted = (p: Piece) => p.kind === "token" && target.tokenLandings.has(p.id);
  const autoNear = (p: Piece) => (p.kind === "figure" ? autoPlan.get(p.key)!.state === "near" : scripted(p));
  const rank = (p: Piece) => (autoBlocked(p) ? 0 : autoNear(p) || p.adjust ? 1 : 2);
  const rows = [0, 1, 2].flatMap((r) => pieces.filter((p) => rank(p) === r));
  const pick = pieces.find((p) => p.key === picked) ?? null;
  const zone = pick?.departing ? target.landIn : null;

  // 不指定时（交给自动落点）这枚会落在哪、能不能落。
  const autoOf = (p: Piece, cur: Map<string, Cell | null>): Landing => {
    if (p.kind === "token") {
      const cell = tokenCell(target, p);
      return { cell, state: fits(map, p, cell) ? "ok" : "bad" };
    }
    const rest = new Map(cur);
    rest.delete(p.key);
    return planFigures(target, figurePieces, rest, landOk).get(p.key)!;
  };
  const setDest = (p: Piece, at: Cell | null) =>
    setMoves((cur) => {
      const next = new Map(cur);
      // 和自动落点一样就不算指定，提交时不带。
      const auto = autoOf(p, cur);
      const def = blockedState(auto) ? undefined : auto.cell;
      if (def !== undefined && (at === def || (at && def && at[0] === def[0] && at[1] === def[1]))) next.delete(p.key);
      else next.set(p.key, at);
      return next;
    });
  const unset = (p: Piece) =>
    setMoves((cur) => {
      const next = new Map(cur);
      next.delete(p.key);
      return next;
    });

  const submit = async () => {
    setBusy(true);
    const figures = [...moves].filter(([k]) => k.startsWith("f:")).map(([k, cell]) => ({ figureId: k.slice(2), cell }));
    const tokens = [...moves].filter(([k]) => k.startsWith("t:")).map(([k, cell]) => ({ tokenId: k.slice(2), cell }));
    const err = await onSubmit(moves.size ? { seq: baseSeq, ...(figures.length ? { figures } : {}), ...(tokens.length ? { tokens } : {}) } : undefined);
    setBusy(false);
    if (!err) return onClose();
    // 落点不合法或桌面已经变了：按最新桌面重新选。
    setError(err);
    setMoves(new Map());
    setPicked(null);
    setBaseSeq(liveSeq.current);
  };

  const w = map.width * CELL;
  const h = map.height * CELL;
  const s = skin(book, "p1", "story-veil ms-veil");
  const status = (p: Piece) => {
    const { cell: d, state } = landing(p);
    if (state === "bad") return "放不下";
    if (state === "taken") return "落点被占";
    if (state === "out") return "超出落点区域";
    if (!moves.has(p.key)) return !d ? (p.kind === "figure" ? "回备战区" : "收起") : landedNear(p) ? "最近落点" : scripted(p) ? "剧本落点" : "";
    if (!d) return p.kind === "figure" ? "回备战区" : "收起";
    return "新位置";
  };
  return toBody(
    <div className={s.className} style={s.style}>
      <article className="ms-plan sk-panel" role="dialog" aria-labelledby="ms-title">
        <header className="ms-head">
          <h2 id="ms-title">{storyZh(title)}</h2>
          <p>切换到地图「{zhName(map)}」</p>
        </header>
        <div className="ms-body">
          <svg className={pick ? "ms-map placing" : "ms-map"} viewBox={`${-CELL / 2} ${-CELL / 2} ${w + CELL} ${h + CELL}`} preserveAspectRatio="xMidYMid meet">
            <MapDefs />
            <TileBase map={map} />
            {map.images?.length ? map.images.map((im, i) => <TileImage key={i} image={im} />) : <Terrain map={map} />}
            <Edges map={map} subtle={false} />
            {pick && (
              <g>
                {Array.from({ length: map.height }, (_, y) =>
                  Array.from({ length: map.width }, (_, x) =>
                    // 离场棋子限定了落点区域（#701）：只亮出区域里的格子，别处点不了。
                    isVoid(map, x, y) || (zone && !zone.has(`${x},${y}`)) ? null : (
                      <rect key={`${x},${y}`} className={zone ? "ms-cell zone" : "ms-cell"} x={x * CELL} y={y * CELL} width={CELL} height={CELL} onClick={() => (setDest(pick, [x, y]), setPicked(null))} />
                    ),
                  ),
                )}
              </g>
            )}
            {pieces.map((p) => {
              const d = destOf(p);
              if (!d || landing(p).state === "bad") return null;
              const clash = landing(p).state === "taken" || landing(p).state === "out";
              const inset = p.kind === "figure" ? 5 : 12;
              const pw = p.w * CELL - inset * 2;
              const ph = p.h * CELL - inset * 2;
              return (
                <g
                  key={p.key}
                  className={["ms-piece", p.kind, p.seat ?? "", p.key === picked ? "picked" : "", moves.has(p.key) ? "moved" : "", clash ? "clash" : ""].join(" ")}
                  // 选中棋子时点到别的棋子上，就是放到那一格，不改选；棋子底座重叠的标“落点被占”，要再挪（#676）。
                  style={pick && pick.key !== p.key ? { pointerEvents: "none" } : undefined}
                  onClick={() => setPicked(p.key === picked ? null : p.key)}
                >
                  <title>{p.name}</title>
                  <rect
                    x={d[0] * CELL + inset}
                    y={d[1] * CELL + inset}
                    width={pw}
                    height={ph}
                    rx={p.kind === "figure" ? Math.min(pw, ph) / 2 : 4}
                    style={p.kind === "token" && p.color ? { fill: p.color } : undefined}
                  />
                  <text x={d[0] * CELL + (p.w * CELL) / 2} y={d[1] * CELL + (p.h * CELL) / 2}>
                    {p.label}
                  </text>
                </g>
              );
            })}
          </svg>
          <ul className="ms-list">
            {rows.map((p) => {
              const st = status(p);
              return (
                <li key={p.key} className={[p.key === picked ? "picked" : "", blocked(p) ? "bad" : ""].join(" ")}>
                  <button className={`ms-row ${p.seat ?? ""}`} onClick={() => setPicked(p.key === picked ? null : p.key)}>
                    <i className={p.kind} style={p.kind === "token" && p.color ? { background: p.color } : undefined} />
                    <span>{p.name}</span>
                    {p.adjust && <em className="ms-hurt">{adjustText(p.adjust)}</em>}
                    {st && <em>{st}</em>}
                  </button>
                  {p.key === picked && (
                    <div className="ms-acts">
                      <span>点地图上的格子放下</span>
                      {(!target.reset || scripted(p)) && moves.has(p.key) && !blockedState(autoOf(p, moves)) && (
                        <button className="story-quiet" onClick={() => (unset(p), setPicked(null))}>
                          {scripted(p) ? "剧本落点" : "原位"}
                        </button>
                      )}
                      <button className="story-quiet" onClick={() => (setDest(p, null), setPicked(null))}>
                        {p.kind === "figure" ? "回备战区" : "收起"}
                      </button>
                    </div>
                  )}
                </li>
              );
            })}
          </ul>
        </div>
        <footer className="ms-foot">
          {error && <p className="error">{error}</p>}
          <span className="spacer" />
          <button className="story-quiet" onClick={onClose}>
            取消
          </button>
          <button className="story-go" disabled={busy || bad.length > 0} onClick={() => void submit()}>
            {bad.length ? `还有 ${bad.length} 个放不下` : "换图"}
          </button>
        </footer>
      </article>
    </div>,
  );
}
