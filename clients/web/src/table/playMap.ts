// 新的演法里地图那一半：把 play.ts 排好的时间线落到地图上，谁几时走到哪、几时冒什么字、哪里闪一下。

import type { Figure, LogChange, TableView } from "../api/types";
import { doorObjects } from "./objects";
import type { Light, Mark, Moments, Slide } from "./moments";
import type { Cue } from "./play";

type Base = { x: number; y: number; w: number; h: number };
const EMPTY: Omit<Moments, "at"> = { moved: [], placed: [], marks: [], doors: [], roll: false, defeat: false, round: false, after: 0 };
const TURN_MS = 260;
const SHOT_MS = 160;

const WORDS: Partial<Record<LogChange["kind"], (n: number) => Pick<Mark, "kind" | "text">>> = {
  damage: (n) => ({ kind: "hurt", text: `-${n}` }),
  heal: (n) => ({ kind: "heal", text: `+${n}` }),
  strain: (n) => (n < 0 ? { kind: "rest", text: `疲劳 -${-n}` } : { kind: "tired", text: `疲劳 +${n}` }),
  "condition.add": () => ({ kind: "gain" }),
  "condition.remove": () => ({ kind: "lose" }),
  wound: () => ({ kind: "hurt", text: "负伤" }),
  defeat: () => ({ kind: "down", text: "击败" }),
  "token.destroy": () => ({ kind: "down", text: "摧毁" }),
  "door.destroy": () => ({ kind: "down", text: "摧毁" }),
};

/** moments 是前后两份桌面比出来的；战报写了明细的照明细和时间线改，没写到的（手动修正、旧记录）还照比出来的放。 */
export function onMap(prev: TableView, next: TableView, cues: Cue[], moments: Moments | null): Moments | null {
  const doors = doorObjects(prev.map, prev.story?.doors ?? prev.doors, prev.you);
  // 这一步打完的攻击：打在目标身上的那一下，战斗画面里已经演过掉了几点，地图上只闪一下，不再写数。
  const shown = next.rolls.filter((r) => r.applied && !prev.rolls.find((x) => x.id === r.id)?.applied);
  const main = (c: LogChange) => {
    const i = c.kind === "damage" ? shown.findIndex((r) => (c.figureId ? c.figureId === r.targetFigureId : (c.tokenId ?? c.doorId) === r.target?.id) && (!c.sourceFigureId || c.sourceFigureId === r.attackerFigureId)) : -1;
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
  const middle = (b: Base): [number, number] => [b.x + b.w / 2, b.y + b.h / 2];

  const marks: Mark[] = [];
  const lights: Light[] = [];
  const told = new Set<string>();
  const late: Record<string, number> = {};
  const walks = new Map<string, { trail: Slide["trail"]; times: number[] }>();
  const put = new Set<string>();
  const held = new Map<string, number>();
  /** 这一步以后不在图上了：被打倒，或走出去撤离了。 */
  const off = (id: string) => {
    const f = now.get(id);
    return !f || f.x === null || f.y === null || f.defeated;
  };
  let opened = 0;
  const light = (at: number, ms: number, what: Pick<Light, "line" | "box">) => lights.push({ key: `${next.seq}:${next.log.length}:${lights.length}`, at, ms, ...what });
  /** 从谁指向谁闪一下：两头都看得见才画。 */
  const shoot = (at: number, from: Base | null, to: Base | null) => from && to && light(at, SHOT_MS, { line: [middle(from), middle(to)] });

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
      const cell = r.targetCell ? { ...r.targetCell, w: 1, h: 1 } : null;
      const aim = r.target?.kind === "token" ? { tokenId: r.target.id } : r.target?.kind === "door" ? { doorId: r.target.id } : { figureId: r.targetFigureId ?? undefined };
      shoot(cue.at, baseOf({ figureId: r.attackerFigureId }), baseOf(aim) ?? cell);
    } else
      for (const c of cue.changes) {
        const id = c.figureId ?? c.tokenId ?? c.doorId;
        const at = baseOf(c);
        if (!id || !at) continue;
        // 开门、摆弄、收走：框一下那个东西。
        if (/^(interact|door|token)/.test(c.kind)) light(cue.at, cue.ms, { box: at });
        if (c.kind === "door.open" || c.kind === "door.destroy") opened = Math.max(opened, cue.at);
        if (c.kind === "deploy" || c.kind === "reinforce") late[id] = cue.at;
        const word = WORDS[c.kind]?.(c.amount ?? 0);
        if (!word) continue;
        told.add(id);
        // 倒下的留到倒下那一刻，别的在头一下变化时换成新的。
        if (c.figureId && (off(id) || !held.has(id))) held.set(id, cue.at);
        const seen = main(c);
        if (!seen && c.sourceFigureId && c.sourceFigureId !== c.figureId && c.kind === "damage") shoot(Math.max(0, cue.at - SHOT_MS), baseOf({ figureId: c.sourceFigureId }), at);
        marks.push({ ...word, ...(seen ? { text: "" } : {}), id, conditionId: c.conditionId, ...at, delay: cue.at });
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
  const rest = base.marks.filter((m) => m.kind === "come" || !told.has(m.id)).map((m) => ({ ...m, delay: late[m.id] ?? base.after }));
  const keep = prev.figures.flatMap((was): { until: number; figure: Figure }[] => {
    const until = held.get(was.id) ?? 0;
    if (!until || was.x === null) return [];
    if (off(was.id)) return [{ until, figure: { ...was, ...spot.get(was.id) } }];
    const { damage, health, strain, conditions, flags } = was;
    return [{ until, figure: { ...now.get(was.id)!, damage, health, strain, conditions, flags } }];
  });
  const all = { ...base, moved, placed, late, held: keep, marks: [...marks, ...rest], lights, doors: base.doors.map((d) => ({ ...d, at: d.at + opened })) };
  return moments || marks.length || lights.length ? all : null;
}
