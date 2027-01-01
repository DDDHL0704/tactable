// 新的演法里地图那一半：把 play.ts 排好的时间线落到地图上，谁几时走到哪、几时冒什么字、哪里闪一下。

import type { Figure, LogChange, TableView } from "../api/types";
import { LAND, type Landed } from "./fx";
import { doorObjects, objectHost, objectParts } from "./objects";
import type { Light, Mark, Moments, Slide, Told } from "./moments";
import { terrainNow } from "./terrain";
import type { Cue } from "./play";

type Base = { x: number; y: number; w: number; h: number };
const EMPTY: Omit<Moments, "at"> = { moved: [], placed: [], marks: [], doors: [], roll: false, defeat: false, round: false, after: 0 };
const TURN_MS = 260;
const SHOT_MS = 200;
/** 波及是怎么来的，落在格子上各是什么形状；战斗面板里那几行用的是同一套。 */
export const SIGN = { blast: "arc", cleave: "hook", effect: "tick" } as const satisfies Record<string, Landed>;
/** 掉的血是怎么来的，各是什么形状。能力、任务规则和没写来路的都是短刻。 */
const HURT: { [K in NonNullable<LogChange["reason"]>]?: Landed } = { blast: SIGN.blast, cleave: SIGN.cleave, condition: "ail", terrain: "spike", overflow: "spill" };
/** 没写明细的变化（拿走东西、改地形）排在最后，演这么久。 */
export const LAST_MS = 240;

const WORDS: Partial<Record<LogChange["kind"], (n: number) => Pick<Mark, "kind" | "text" | "fx">>> = {
  damage: (n) => ({ kind: "hurt", text: `-${n}` }),
  heal: (n) => ({ kind: "heal", text: `+${n}` }),
  strain: (n) => (n < 0 ? { kind: "rest", text: `疲劳 -${-n}` } : { kind: "tired", text: `疲劳 +${n}` }),
  "condition.add": () => ({ kind: "gain" }),
  "condition.remove": () => ({ kind: "lose" }),
  wound: () => ({ kind: "hurt", text: "负伤", fx: "wounded" }),
  defeat: () => ({ kind: "down", text: "击败" }),
  "token.destroy": () => ({ kind: "down", text: "摧毁" }),
  "door.destroy": () => ({ kind: "down", text: "摧毁" }),
};

const middle = (b: Base): [number, number] => [b.x + b.w / 2, b.y + b.h / 2];
/** 门只有薄薄一片，不是占一格。 */
const thin = (b: Base): Base => ({ x: b.x + b.w / 2 - 0.06, y: b.y + b.h / 2 - 0.06, w: 0.12, h: 0.12 });
/** 两头各压进底座一点点，看着是从身上出去、打在身上。 */
const TUCK = 0.04;

/** 从 from 的正中朝 aim 去：从它的底座边上出去，到 to 的近边为止。两个底座叠着、挨得没有缝时是 null。 */
export function between(from: Base, aim: [number, number], to: Base): Light["line"] | null {
  const [x, y] = middle(from);
  const [dx, dy] = [aim[0] - x, aim[1] - y];
  const far = Math.hypot(dx, dy);
  if (!far) return null;
  const [ux, uy] = [dx / far, dy / far];
  const out = Math.min(from.w / 2 / Math.abs(ux), from.h / 2 / Math.abs(uy)) - TUCK;
  const near = (u: number, at: number, low: number, size: number) => (u ? ((u > 0 ? low : low + size) - at) / u : -Infinity);
  const hit = Math.max(near(ux, x, to.x, to.w), near(uy, y, to.y, to.h)) + TUCK;
  return hit > out ? [[x + ux * out, y + uy * out], [x + ux * hit, y + uy * hit]] : null;
}

/** 这几笔落在身上（by 是 1）、或者退掉（by 是 -1）以后，血、疲劳、状态是多少。 */
export function changed(f: Figure, list: LogChange[], by: 1 | -1): Figure {
  let { damage, strain, conditions } = f;
  for (const { kind, amount = 0, conditionId } of list) {
    if (kind === "damage") damage += by * amount;
    else if (kind === "heal") damage -= by * amount;
    else if (kind === "strain") strain += by * amount;
    else if (kind === (by > 0 ? "condition.add" : "condition.remove")) conditions = [...conditions, conditionId!];
    else if (kind === "condition.add" || kind === "condition.remove") conditions = conditions.filter((c) => c !== conditionId);
  }
  return list.length ? { ...f, damage, strain, conditions } : f;
}

/** 多格物件整个占的那一块：选中里侧那一格也是打在它的近边上。 */
function whole(view: TableView, id: string): Base | null {
  const t = view.tokens.find((x) => x.id === id);
  if (!t) return null;
  const parts = objectParts(view.tokens, objectHost(view.tokens, t));
  const [x, y] = [Math.min(...parts.map((p) => p.x)), Math.min(...parts.map((p) => p.y))];
  return { x, y, w: Math.max(...parts.map((p) => p.x)) + 1 - x, h: Math.max(...parts.map((p) => p.y)) + 1 - y };
}

/** 哪几格的地形变了。新翻开的板块（原来是空的）不算，那是整块摆出来的。 */
export function reshaped(was: string[], now: string[]): [number, number][] {
  return now.flatMap((row, y) => [...row].flatMap((c, x): [number, number][] => ((was[y]?.[x] ?? "_") !== "_" && c !== "_" && c !== was[y][x] ? [[x, y]] : [])));
}

/**
 * moments 是前后两份桌面比出来的；战报写了明细的照明细和时间线改，没写到的（手动修正、旧记录）还照比出来的放。
 * 明细里从来没有的（改地形、没写的拿走东西）排在别的都演完以后，再晚不晚过 most。
 */
export function onMap(prev: TableView, next: TableView, cues: Cue[], told: Map<LogChange, Told>, moments: Moments | null, most: number): Moments | null {
  const doors = doorObjects(prev.map, prev.story?.doors ?? prev.doors, prev.you);
  // 这一步打完的攻击：打在目标身上的那一下，战斗画面里已经演过掉了几点，地图上只闪一下，不再写数。
  const ended = next.rolls.filter((r) => r.applied && !prev.rolls.find((x) => x.id === r.id)?.applied);
  const shown = [...ended];
  const main = (c: LogChange) => {
    const i = c.kind === "damage" && (c.reason ?? "attack") === "attack" && told.get(c)?.said ? shown.findIndex((r) => (c.figureId ? c.figureId === r.targetFigureId : (c.tokenId ?? c.doorId) === r.target?.id) && (!c.sourceFigureId || c.sourceFigureId === r.attackerFigureId)) : -1;
    return i >= 0 && shown.splice(i, 1).length > 0;
  };
  const base = moments ?? { ...EMPTY, at: 0 };
  const now = new Map(next.figures.map((f) => [f.id, f]));
  // 各枚棋子演到这一刻站在哪：路上挨的打，字冒在那一格，不冒在终点。
  const spot = new Map<string, Base>();
  for (const f of prev.figures) if (f.x !== null && f.y !== null && !f.defeated) spot.set(f.id, { x: f.x, y: f.y, w: f.w, h: f.h });
  const baseOf = (c: Partial<LogChange>): Base | null => {
    if (c.figureId) {
      const f = now.get(c.figureId);
      return spot.get(c.figureId) ?? (f && f.x !== null && f.y !== null ? { x: f.x, y: f.y, w: f.w, h: f.h } : null);
    }
    const t = c.tokenId && (prev.tokens.find((x) => x.id === c.tokenId) ?? next.tokens.find((x) => x.id === c.tokenId));
    if (t) return { x: t.x, y: t.y, w: 1, h: 1 };
    const d = c.doorId && doors.find((x) => x.id === c.doorId);
    return d ? { x: d.cx - 0.5, y: d.cy - 0.5, w: 1, h: 1 } : null;
  };

  const marks: Mark[] = [];
  const lights: Light[] = [];
  const marked = new Set<string>();
  const late: Record<string, number> = {};
  const walks = new Map<string, { trail: Slide["trail"]; times: number[] }>();
  const put = new Set<string>();
  const held = new Map<string, number>();
  /** 演到这一笔时各人是什么样；rest 是还没演到的几笔。 */
  const body = new Map(prev.figures.map((f) => [f.id, f]));
  const rest = cues.flatMap((c) => (c.kind === "change" ? c.changes : []));
  /** 这一步以后不在图上了：被打倒，或走出去撤离了。 */
  const off = (id: string) => {
    const f = now.get(id);
    return !f || f.x === null || f.y === null || f.defeated;
  };
  let opened = 0;
  // 开了箱子才有翻牌。战报没说是哪个箱子的（旧存档）不猜。
  const crates = cues.some((c) => c.kind === "change" && c.changes.some((x) => x.kind === "supply"));
  /** 各个箱子的盖子在第几毫秒弹开。 */
  const lids = new Map<string, number>();
  const light = (at: number, ms: number, what: Pick<Light, "line" | "box" | "fx">) => lights.push({ key: `${next.seq}:${next.log.length}:${lights.length}`, at, ms, ...what });
  /** 这一步从桌上拿走的。原地换了一枚的不算，那是翻面。 */
  const left = new Map(prev.tokens.filter((t) => !next.tokens.some((x) => x.id === t.id || (x.x === t.x && x.y === t.y))).map((t) => [t.id, t]));
  /** 明细写了的各在第几毫秒拿走；lid 是箱子，盖子弹开就够了，不再收一下。 */
  type Take = { at: number; told?: Told; lid?: true };
  const takes = new Map<string, Take>();
  /** 同一下打坏了的东西，只画破角。 */
  const broken = new Set(cues.flatMap((c) => (c.kind === "change" ? c.changes.filter((x) => /destroy$/.test(x.kind)).map((x) => x.tokenId ?? x.doorId) : [])));

  for (const cue of cues) {
    if (cue.kind === "walk") {
      const id = cue.move.figureId;
      const stops = cue.move.path.slice(cue.from, cue.to + 1);
      if (stops.some((p) => p.x === null || p.y === null)) continue;
      // 走到半路倒下的，停在倒下的那一格。
      const end = middle((off(id) ? cue.move.path.at(-1) : now.get(id)) as Base);
      const walk = walks.get(id) ?? { trail: [], times: [] };
      walks.set(id, walk);
      if (off(id)) held.set(id, cue.at + cue.ms);
      stops.forEach((p, i) => {
        const [x, y] = middle(p as Base);
        walk.trail.push([x - end[0], y - end[1]]);
        walk.times.push(cue.at + (cue.ms * i) / Math.max(1, stops.length - 1));
      });
      spot.set(id, stops.at(-1) as Base);
    } else if (cue.kind === "put") {
      const to = cue.move.path.at(-1);
      if (to && to.x !== null && to.y !== null) spot.set(cue.move.figureId, to as Base);
      put.add(cue.move.figureId);
      late[cue.move.figureId] = cue.at;
    } else if (cue.kind === "roll") {
      const r = next.rolls.find((x) => x.id === cue.thrown.rollId);
      // 重掷、加骰还是同一枪，不再闪。
      if (!r?.attackerFigureId || prev.rolls.some((x) => x.id === r.id)) continue;
      // 打一片区域没有一个准地方；看不见的（隔着墙的效果）不画一枪穿过去。
      if (!r.measure || !r.measure.los || r.target?.kind === "region") continue;
      const cell = r.targetCell ? { ...r.targetCell, w: 1, h: 1 } : null;
      const door = r.target?.kind === "door";
      const from = baseOf({ figureId: r.attackerFigureId });
      const to = baseOf(door ? { doorId: r.target!.id } : { figureId: r.targetFigureId ?? undefined }) ?? (r.target?.kind === "token" ? (whole(prev, r.target.id) ?? whole(next, r.target.id)) : null) ?? cell;
      const line = from && to && between(from, middle(door ? to : (cell ?? to)), door ? thin(to) : to);
      if (line) light(cue.at, Math.min(SHOT_MS, cue.ms), { line, fx: r.measure.ranged ? "bolt" : "slash" });
    } else
      for (const c of cue.changes) {
        rest.shift();
        const id = c.figureId ?? c.tokenId ?? c.doorId;
        const was = body.get(c.figureId!);
        // 负伤换了一面：照新的那一面，把后面才发生的退掉。
        const turned = c.kind === "wound" ? now.get(c.figureId!) : undefined;
        if (was) body.set(was.id, turned ? changed(turned, rest.filter((x) => x.figureId === was.id), -1) : changed(was, [c], 1));
        const at = baseOf(c);
        if (!id || !at) continue;
        // 开门、摆弄、收走：框一下那个东西。
        const lid = crates && c.tokenId && /^(interact|token.remove)$/.test(c.kind) ? c.tokenId : null;
        const taken = c.kind === "token.remove" && left.has(id);
        if (/^(interact|door|token)/.test(c.kind) && !(lid ? lids.has(lid) : taken)) light(cue.at, cue.ms, { box: at, ...(lid && { fx: "lid" }) });
        if (lid && !lids.has(lid)) lids.set(lid, cue.at);
        if (taken) takes.set(id, { at: lid ? Math.max(cue.at, lids.get(lid)! + LAND.lid.ms) : cue.at, told: told.get(c), ...(lid && { lid: true }) });
        if (c.kind === "door.open" || c.kind === "door.destroy") opened = Math.max(opened, cue.at);
        if (c.kind === "deploy" || c.kind === "reinforce") late[id] = cue.at;
        const word = WORDS[c.kind]?.(c.amount ?? 0);
        if (!word) continue;
        marked.add(id);
        const seen = main(c);
        const fx = /destroy$/.test(c.kind) ? "chips" : c.kind === "damage" && !seen && (c.amount ?? 0) > 0 && !broken.has(id) ? (HURT[c.reason!] ?? "tick") : undefined;
        marks.push({ ...word, ...(seen ? { text: "" } : {}), ...(fx && { fx }), ...(fx === "ail" && { ail: c.conditionId }), id, ...(/^condition/.test(c.kind) && { conditionId: c.conditionId }), ...at, delay: cue.at, ...(was && was.x !== null && { was: { ...was, ...spot.get(was.id) } }), ...(told.has(c) && { told: told.get(c) }) });
      }
  }
  // 轮到另一枚棋子行动。换人回答待选时行动的还是原来那枚，不算。
  const [was, act] = [prev.action, next.action];
  if (act?.figureId && (act.activationId !== was?.activationId || act.figureId !== was?.figureId)) {
    const b = baseOf({ figureId: act.figureId });
    if (b) light(0, TURN_MS, { box: b });
  }

  const gone = [...walks].filter(([id, w]) => off(id) && w.trail.length > 1).map(([id, w]): Slide => ({ id, trail: w.trail, ms: w.times.at(-1)! }));
  const moved = [...base.moved, ...gone].flatMap((s): Slide[] => {
    if (put.has(s.id)) return [];
    const walk = walks.get(s.id);
    if (!walk) return [s];
    // 开走以前、走完以后（又被挪了一下）都接得上原来那条的两头。
    const trail = walk.times[0] > 0 ? [walk.trail[0], ...walk.trail] : walk.trail;
    const times = walk.times[0] > 0 ? [0, ...walk.times] : walk.times;
    const last = trail.at(-1)!;
    const slid = Math.abs(last[0]) > 0.01 || Math.abs(last[1]) > 0.01;
    return [{ id: s.id, trail: slid ? [...trail, [0, 0]] : trail, times: slid ? [...times, times.at(-1)! + 200] : times, ms: times.at(-1)! + (slid ? 200 : 0) }];
  });
  const placed = [...base.placed, ...base.moved.filter((s) => put.has(s.id)).map((s) => s.id)];
  const others = base.marks.filter((m) => m.kind === "come" || !marked.has(m.id)).map((m) => ({ ...m, delay: late[m.id] ?? base.after }));
  const keep = prev.figures.flatMap((was): { until: number; figure: Figure }[] => {
    const until = held.get(was.id);
    return until && was.x !== null ? [{ until, figure: { ...was, ...spot.get(was.id) } }] : [];
  });
  const all = [...marks, ...others];
  const end = Math.max(0, ...moved.map((s) => s.ms), ...cues.filter((c) => c.kind !== "cards").map((c) => c.at + c.ms));
  const last = Math.max(0, Math.min(end, most - LAST_MS));
  // 拿走的东西留在原地，到它那一拍才收：打坏的跟着破角，占好几格的几格一起，只收一下。带着它的人走开了，原地早就没有它了。
  for (const t of left.values()) {
    const by = t.carrierFigureId;
    if (by && (walks.has(by) || put.has(by) || off(by))) continue;
    const host = objectHost(prev.tokens, t);
    const lead = left.has(host.id) ? host : t;
    const down = all.find((m) => m.id === lead.id && m.kind === "down");
    if (down && lead === t) {
      down.token = t;
      continue;
    }
    const take: Take = down ? { at: down.delay!, told: down.told } : (takes.get(lead.id) ?? { at: last });
    const shut = lead === t && !down && !take.lid;
    all.push({ id: t.id, kind: "gone", text: "", ...(shut ? { ...whole(prev, t.id)!, fx: "shut" } : { x: t.x, y: t.y, w: 1, h: 1 }), delay: take.at, token: t, ...(take.told && { told: take.told }) });
  }
  const [terrain, after] = [prev, next].map((v) => terrainNow(v.map, v.trackers).terrain);
  const cells = reshaped(terrain, after);
  if (cells.length) {
    const [xs, ys] = [cells.map(([x]) => x), cells.map(([, y]) => y)];
    const [x, y] = [Math.min(...xs), Math.min(...ys)];
    all.push({ id: "ground", kind: "ground", text: "", x, y, w: Math.max(...xs) + 1 - x, h: Math.max(...ys) + 1 - y, delay: last, cells, terrain });
  }
  if (!moments && !all.length && !lights.length) return null;
  return { ...base, moved, placed, late, held: keep, marks: all, lights, doors: base.doors.map((d) => ({ ...d, at: d.at + opened })) };
}
