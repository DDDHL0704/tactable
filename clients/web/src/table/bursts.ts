// 棋子头上冒出来的字：受伤、恢复、疲劳、得到和去掉状态、倒下。变化从 moments.ts 来，这里只管什么时候冒。

import { useRef } from "react";
import type { ConditionDef, TableView } from "../api/types";
import { bodyOf } from "./conditionHints";
import type { Ail } from "./fx";
import { zhName } from "./labels";
import { jumped, type Mark, type Moments } from "./moments";

/** start 是从哪一刻算起（performance.now），delay 是再等多少毫秒；row 是摞在第几行，一枚棋子有几件事时一件接一件往上摞。 */
export type Burst = Omit<Mark, "conditionId" | "ail" | "delay"> & { ail?: Ail; key: string; text: string; color: string | null; start: number; delay: number; row: number };

/** 一件冒多久（毫秒），倒下的红叉留得久一点；同一枚的下一件隔多久跟上。 */
export const lifeOf = (b: Pick<Burst, "kind">) => (b.kind === "down" ? 2700 : 1500);
const NEXT = 380;
/** 摞着的两行隔多少像素（平面图上是没缩放时的）。 */
export const LINE = 32;
/** 往脚下摞时第一行离棋子下沿多远：让开被击败的写在那里的名字。 */
export const BELOW = 36;

/** 头上还放得下几行：y 是棋子上沿、top 是状态条下沿，line 是一行多高，都是屏幕像素。 */
export const linesAbove = (y: number, top: number, line: number) => Math.max(0, Math.floor((y - top) / line));

/** 第 row 行画在哪里：头上放得下 room 行，0、1、2 是头上从下往上数；放不下的接着往脚下摞，-1、-2 从上往下数。 */
export const rowAt = (row: number, room: number) => (row < room ? row : room - 1 - row);

/** 这一格的棋子头上要摞几行字。 */
export const linesOver = (bursts: Pick<Burst, "kind" | "x" | "y" | "w" | "h" | "row">[], c: { x: number; y: number }) =>
  Math.max(0, ...bursts.filter((b) => b.kind !== "ground" && b.kind !== "gone" && c.x >= Math.floor(b.x) && c.x < b.x + b.w && c.y >= Math.floor(b.y) && c.y < b.y + b.h).map((b) => b.row + 1));

/**
 * 这一笔还没露面，他的血、疲劳、状态照这一笔以前的画：等战斗画面说到，或者等字冒出来。拿走的东西、变了的地形也照旧画着。
 * held 是画面盖着、攒着没冒的：结论以后的那几笔要等画面收起来，和字一起出。
 */
export const unseen = (b: Burst, held: boolean, now: number) =>
  Boolean(b.was ?? b.token ?? b.terrain) && !b.told?.seen && (b.start + b.delay > now || (held && (b.told !== undefined || b.kind === "gone" || b.kind === "ground")));

/** 排过几批了。同一个 seq 会来两批（先用牌得到状态，打完又去掉），键按批数编才不重；键重了后一批在地图上冒不出来。 */
let batch = 0;

/** 一步里的变化排成先后，新的演法已经排好了就照它的。认不出的状态、内容包拿来记账的状态（分了好坏的包里没写好坏的那些）不冒。 */
export function layBursts(marks: Mark[], conditions: Map<string, ConditionDef>, start: number, after: number): Burst[] {
  batch++;
  const sorted = [...conditions.values()].some((c) => c.category);
  const nth = new Map<string, number>();
  const known = (id: string | undefined) => {
    const def = id ? conditions.get(id) : undefined;
    return def && (!sorted || def.category) ? def : undefined;
  };
  return marks.flatMap(({ conditionId, ail, delay, ...m }) => {
    const def = known(conditionId);
    if (conditionId && !def) return [];
    // 血照样掉，只是说不出是哪个状态的，落普通的短刻。
    const by = known(ail);
    const n = nth.get(m.id) ?? 0;
    nth.set(m.id, n + 1);
    // 一下掉几次血时，光看两个“-1”分不清哪一下是状态扣的。
    const text = def ? (m.kind === "gain" ? zhName(def) : `${zhName(def)}解除`) : by ? `${zhName(by)} ${m.text}` : m.text!;
    const body = m.kind === "gain" ? bodyOf(def) : undefined;
    return [{ ...m, ...(body && { fx: body }), ...(m.fx === "ail" && (by ? { ail: { color: by.color, text: zhName(by).slice(0, 1) } } : { fx: "tick" as const })), text, key: `${m.id}:${batch}:${n}`, color: m.kind === "gain" ? (def?.color ?? null) : null, start, delay: delay ?? after + n * NEXT, row: 0 }];
  });
}

/** 字大约多宽：伤害、恢复、倒下的字大，状态和疲劳是小牌。 */
const widthOf = (b: Pick<Burst, "kind" | "text">) => {
  const [side, zh, other] = ["hurt", "heal", "down"].includes(b.kind) ? [14, 18, 9] : [8, 11, 6];
  return [...b.text].reduce((n, c) => n + (c < "\u0100" ? other : zh), side);
};

/**
 * b 放在第 row 行，会不会压着 a。同一枚只看行号；旁边那枚的按大概的像素比：一格宽 44、高 40，镜头远近差不了太多。
 * 斜着挨在一起的两枚，下面那枚的第二行正好和上面那枚的第一行一样高。
 */
function clash(a: Burst, b: Burst, row: number): boolean {
  // 只闪一下、不写字的不占行。
  if (!a.text || !b.text) return false;
  if (a.id === b.id) return a.row === row;
  const dx = Math.abs(a.x + a.w / 2 - b.x - b.w / 2) * 44;
  const dy = Math.abs((a.y - b.y) * 40 - (a.row - row) * LINE);
  return dx < (widthOf(a) + widthOf(b)) / 2 + 2 && dy < 26;
}

/** 摞上去：放在自己头上最低的、不压着别的字的一行，冒出来时还没散的字占着自己那一行；快散完的不算，免得新来的被顶得离棋子老远。 */
export function stack(shown: Burst[], fresh: Burst[]): Burst[] {
  const out = [...shown];
  for (const b of fresh) {
    const there = out.filter((x) => x.start + x.delay + lifeOf(x) * 0.87 > b.start + b.delay);
    let row = 0;
    while (there.some((x) => clash(x, b, row))) row++;
    out.push({ ...b, row });
  }
  return out;
}

/** 面板收起后，攒着的几下隔多久冒一下。 */
const HELD_MS = 260;

/**
 * 地图上现在该冒的字。covered 是过程面板、剧情正盖着地图：先攒着，收起来再冒，不然什么都没看到。
 * cells 是盖着时上场的、打开的、变了地形的在哪几格：镜头要带过去看一眼，下一步就不管了。at 是最近一批从哪一刻开始冒。
 * 撤销、断线补上来的都不冒，攒着的也不要了。held 是攒着的。
 */
export function useBursts(view: TableView, moments: Moments | null, covered: boolean, conditions: Map<string, ConditionDef>): { list: Burst[]; held: Burst[]; cells: { x: number; y: number }[]; at: number } {
  const ref = useRef({ view, from: moments, list: [] as Burst[], held: [] as Burst[], cells: [] as { x: number; y: number }[], at: 0, beats: false });
  const r = ref.current;
  const now = performance.now();
  const alive = (list: Burst[]) => list.filter((b) => now <= b.start + b.delay + lifeOf(b));
  if (r.view !== view) {
    if (jumped(r.view, view)) Object.assign(r, { list: [], held: [] });
    if (r.view.seq !== view.seq && r.cells.length) r.cells = [];
    r.view = view;
  }
  if (moments && moments !== r.from) {
    r.from = moments;
    // 新的演法里起步的那一刻可能还没到，差的这点算进晚多久里：平面图和头像的动画是从画出来那一刻数的。
    const wait = moments.lights ? Math.max(0, moments.at - now) : 0;
    const fresh = layBursts(moments.marks, conditions, moments.at, moments.after).map((b) => ({ ...b, start: b.start - wait, delay: b.delay + wait }));
    r.beats = Boolean(moments.lights);
    if (fresh.length && covered) r.held = [...r.held, ...fresh];
    else if (fresh.some((b) => b.kind !== "come")) Object.assign(r, { list: stack(alive(r.list), fresh.filter((b) => b.kind !== "come")), at: moments.at });
  }
  if (!covered && r.held.length) {
    const first = Math.min(...r.held.map((b) => b.delay));
    // 新的演法：盖着的时候已经过了的时刻、战斗画面说过的不再等，先后不变，一拍接一拍冒；还没到的照旧等到那一刻。
    const beats = [...new Set(r.held.map((b) => b.delay))].sort((a, b) => a - b);
    const due = (b: Burst) => Math.max(beats.indexOf(b.delay) * HELD_MS, b.told?.seen ? 0 : b.start + b.delay - now);
    r.list = stack(alive(r.list), r.held.map((b) => ({ ...b, start: now, delay: r.beats ? due(b) : b.delay - first })));
    r.cells = r.held
      .flatMap((b) => (b.kind === "come" ? [[b.x, b.y]] : b.kind === "ground" ? [[b.x, b.y], [b.x + b.w - 1, b.y + b.h - 1]] : []))
      .map(([x, y]) => ({ x: Math.max(0, Math.floor(x)), y: Math.max(0, Math.floor(y)) }));
    r.held = [];
    r.at = now;
  }
  if (alive(r.list).length < r.list.length) r.list = alive(r.list);
  return r;
}
