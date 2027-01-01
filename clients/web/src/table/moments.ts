import type { Figure, Movement, Roll, Seat, TableView, Token } from "../api/types";
import type { Body, Landed, Opened, Swing } from "./fx";
import { logBatches, type LogBatch } from "./logBatches";
import { isKind, undoneSeq } from "./logKind";
import { doorObjects } from "./objects";

/**
 * 相邻两份桌面差了什么：谁挪了、谁上场了、哪扇门开了、谁掉了血。地图上的短动画和音效都按它播。
 * 结果都是服务器定的，这里只看前后两份，不推算规则。
 */
export type Moments = {
  /** 什么时候算出来的（performance.now）：切换平面和立体时地图重新挂上，过时的不重播。 */
  at: number;
  /** 挪了位置的棋子和标记物，各自走一条路过来。 */
  moved: Slide[];
  /** 刚摆上地图的棋子。 */
  placed: string[];
  /** 棋子、标记物、门身上的变化，按发生的先后；怎么冒见 bursts.ts。 */
  marks: Mark[];
  /** 刚打开（或被打掉）的门边。 */
  doors: { key: string; at: number; edgeId: string }[];
  /** 这一步掷了骰子（含重掷）、有人倒下、进了新回合；after 是要等多少毫秒骰子才落定。 */
  roll: boolean;
  defeat: boolean;
  round: boolean;
  after: number;
  /** 下面两样只有新的演法才有：晚几毫秒才落下的（按编号），和地图上闪一下的。 */
  late?: Record<string, number>;
  lights?: Light[];
  /** 走出地图的：走完这条路才拿掉。until 是第几毫秒。 */
  held?: { until: number; figure: Figure }[];
};

/**
 * 战斗画面盖着地图时，这一笔跟着哪张骰卡。said 是结论以前的，画面自己会说；结论以后的是 false，等收了画面再露。
 * seen 是已经说到了。同一张骰卡的几笔共用一份。
 */
export type Told = { roll: string; said: boolean; seen: boolean };

/** 地图上闪一下：line 是从谁指向谁，box 是框住哪几格。at 是从哪一刻起（和 Moments.at 同一只钟）。fx 是出手的样子（fx.tsx），这时 line 两头让开了底座；lid 是这个箱子打开了。 */
export type Light = { key: string; at: number; ms: number; fx?: Swing | Opened; line?: [[number, number], [number, number]]; box?: { x: number; y: number; w: number; h: number } };

/**
 * 一件变化：在谁身上、什么事。状态只记编号，名字和颜色由画的人查。框是变化前占的格子，新上场的是现在的。
 * come 是上场、摆出来、门开了：平时看得到它落下来，不用写字；被面板盖着错过了的，收起面板再指给人看（bursts.ts）。
 * gone 是东西从桌上拿走了，ground 是地形变了：只有新的演法才有，不写字。
 */
export type Mark = {
  id: string;
  kind: "hurt" | "heal" | "tired" | "rest" | "gain" | "lose" | "down" | "come" | "gone" | "ground";
  text?: string;
  /** 得到、去掉的是哪个状态。 */
  conditionId?: string;
  /** 是哪个状态让他掉的血。 */
  ail?: string;
  x: number;
  y: number;
  w: number;
  h: number;
  /** 新的演法排好的：几毫秒后冒。 */
  delay?: number;
  /** 落在那一格上的形状。 */
  fx?: Landed | Body;
  /** 这一笔以前他是什么样：字冒出来以前照它画。 */
  was?: Figure;
  /** 这一下拿走的东西：到那一刻以前还留在原地。 */
  token?: Token;
  /** 变了地形的是哪几格，terrain 是变以前的整张图。 */
  cells?: [number, number][];
  terrain?: string[];
  told?: Told;
};

/** 相对新位置的偏移，按底座中心，单位是格。 */
type Offset = [number, number];
/** 从旧位置走到新位置：trail 从起点开始，最后一项是 [0, 0]；ms 是全程用时。 */
export type Slide = { id: string; trail: Offset[]; ms: number; /** 新的演法：trail 每一点是第几毫秒走到的，路上触发了什么就在那一格停着。 */ times?: number[] };

/** 落下、掉血、开门这些单个动画的时长（毫秒），都不超过半秒。 */
export const SLIDE_MS = 300;
export const BURST_MS = 500;
/** 沿路走时每格的用时。再远的路也在 TRAVEL_MAX 里走完，不让人等。 */
export const STEP_MS = 170;
const TRAVEL_MAX = 1700;
const TRAVEL_MIN = 240;

export const reducedMotion = () => window.matchMedia?.("(prefers-reduced-motion: reduce)").matches ?? false;

/** 单颗骰子从开滚到落定的时长（毫秒）。几颗一起掷时依次晚一点落定，最后一颗不晚于 ROLL_LAST。 */
const ROLL_FIRST = 650;
const ROLL_LAST = 1050;
/** 战斗过程里，骰子落定后每隔多久多出一行。骰子加四行一共三秒左右。 */
export const STAGE_STEP = 600;
/** n 颗骰子各在第几毫秒落定。 */
export function landTimes(n: number): number[] {
  const step = n > 1 ? Math.min(90, (ROLL_LAST - ROLL_FIRST) / (n - 1)) : 0;
  return Array.from({ length: n }, (_, i) => Math.round(ROLL_FIRST + i * step));
}

const dice = (r: Roll) => r.dice.map((d) => `${d.dieId}:${d.face}`).join();

/** 最后一步是撤销。 */
export function undid(v: TableView): boolean {
  const last = v.log.at(-1);
  return Boolean(last && isKind(last, "undo"));
}

/** 新的演法里说好了直接摆出来的桌面：重连、切回来、跳过积压的，只差一步也不演（follow.ts 记）。 */
export const stills = new WeakSet<TableView>();

/** 隔了不止一步（重连后补上来的）、换了地图或是在撤销：直接显示新的样子，还在播的动画也停下。 */
export function jumped(prev: TableView, next: TableView): boolean {
  const steps = next.seq - prev.seq;
  return stills.has(next) || steps < 0 || steps > 1 || prev.map.id !== next.map.id || undid(next);
}

function lastIndexWhere<T>(list: T[], ok: (v: T) => boolean): number {
  let i = list.length - 1;
  while (i >= 0 && !ok(list[i])) i--;
  return i;
}

/** 这一步新添的位移记录，按发生先后。接不上上一份的最后一行时当作没有，免得把旧记录又走一遍。 */
function newMovements(prev: TableView, next: TableView): Movement[] {
  const last = prev.log.at(-1);
  const from = last ? lastIndexWhere(next.log, (l) => l.seq === last.seq && l.at === last.at && l.text === last.text) : -1;
  if (last && from < 0) return [];
  return next.log.slice(from + 1).flatMap((l) => (l.movement && !l.undone ? [l.movement] : []));
}

type Base = { x: number; y: number; w: number; h: number };
const same = (a: Base, b: { x: number | null; y: number | null; w: number; h: number }) => a.x === b.x && a.y === b.y && a.w === b.w && a.h === b.h;

/**
 * 从 was 走到 now 的路。服务器给了路线就一格一格接起来，接不上的一段（没给路线、直接放置）走直线。
 * 中途停下来选过东西的移动，走完时给的是整条路，前面已经播过的那段跳过。
 */
export function slideOf(id: string, was: Base, now: Base, movements: Movement[] = [], pace: Pick<Tempo, "walk" | "step"> = { walk: TRAVEL_MAX, step: STEP_MS }): Slide {
  const stops: Base[] = [was];
  let walked = 0;
  for (const m of movements) {
    const i = m.figureId === id && m.mode !== "place" ? lastIndexWhere(m.path, (p) => same(stops.at(-1)!, p)) : -1;
    if (i < 0) continue;
    const rest = m.path.slice(i + 1).flatMap((p) => (p.x === null || p.y === null ? [] : [{ x: p.x, y: p.y, w: p.w, h: p.h }]));
    stops.push(...rest);
    walked += rest.length;
  }
  if (!same(now, stops.at(-1)!)) stops.push(now);
  const trail = stops.map((p): Offset => [p.x + p.w / 2 - now.x - now.w / 2, p.y + p.h / 2 - now.y - now.h / 2]);
  // 直线那种按跨过的格数算，快一点。
  const cells = walked || Math.max(Math.abs(trail[0][0]), Math.abs(trail[0][1])) * 0.6;
  return { id, trail, ms: Math.round(Math.min(pace.walk, Math.max(TRAVEL_MIN, cells * pace.step))) };
}

/** 每走进一格是第几毫秒。没排时间的（直接滑过去）只有停下那一下。 */
export function footfalls({ trail, times, ms }: Slide): number[] {
  return times ? times.filter((_, i) => i > 0 && (trail[i][0] !== trail[i - 1][0] || trail[i][1] !== trail[i - 1][1])) : [ms];
}

/** 上一段还没走完又挪了：从现在看到的位置（offset，相对上一段的终点）接着走，不跳一下。 */
export function resumed(s: Slide, offset: Offset | null): Slide {
  if (!offset || (Math.abs(offset[0]) < 0.01 && Math.abs(offset[1]) < 0.01)) return s;
  const [x, y] = s.trail[0];
  if (s.times) return { ...s, trail: [[x + offset[0], y + offset[1]], ...s.trail], times: [0, ...s.times.map((t) => t + 80)], ms: s.ms + 80 };
  return { ...s, trail: [[x + offset[0], y + offset[1]], ...s.trail], ms: Math.min(TRAVEL_MAX, s.ms + STEP_MS) };
}

/** 第 ms 毫秒走到第几点（带小数）。 */
function reached(times: number[], ms: number): number {
  const i = times.findIndex((t) => t > ms);
  return i < 0 ? times.length - 1 : i === 0 ? 0 : i - 1 + (ms - times[i - 1]) / (times[i] - times[i - 1]);
}

/** 走到全程的 k（0 到 1）时的偏移：每格用时一样，起步和停下放缓；排了时间的照时间走。 */
export function along({ trail, times, ms }: Pick<Slide, "trail" | "times" | "ms">, k: number): Offset {
  const t = times ? reached(times, k * ms) : k * k * (3 - 2 * k) * (trail.length - 1);
  const i = Math.min(Math.floor(t), trail.length - 2);
  if (i < 0) return [0, 0];
  const [a, b] = [trail[i], trail[i + 1]];
  return [a[0] + (b[0] - a[0]) * (t - i), a[1] + (b[1] - a[1]) * (t - i)];
}

/** 新的演法（play.ts）的快慢：最远走多久、每格多久、骰子几毫秒后落定（没掷就是 0）。 */
export type Tempo = { walk: number; step: number; after: number };

/** 这一步的变化；没有变化，或者 jumped（见上）时返回 null。 */
export function diffMoments(prev: TableView, next: TableView, at: number, tempo?: Tempo): Moments | null {
  if (jumped(prev, next)) return null;
  const before = new Map(prev.figures.map((f) => [f.id, f]));
  const tokens = new Map(prev.tokens.map((t) => [t.id, t]));
  const rolls = new Map(prev.rolls.map((r) => [r.id, dice(r)]));
  const thrown = next.rolls.filter((r) => r.dice.length > 0 && (!rolls.has(r.id) || (rolls.get(r.id) !== dice(r) && r.dice.some((d) => d.rerolled))));
  const after = tempo ? tempo.after : thrown.length ? landTimes(thrown[thrown.length - 1].dice.length).at(-1)! : 0;
  const roll = tempo ? tempo.after > 0 : thrown.length > 0;

  const movements = newMovements(prev, next);
  const moved: Slide[] = [];
  const placed: string[] = [];
  const marks: Mark[] = [];
  const mark = (id: string, kind: Mark["kind"], text: string, p: { x: number; y: number; w?: number; h?: number }) => marks.push({ id, kind, text, x: p.x, y: p.y, w: p.w ?? 1, h: p.h ?? 1 });
  /** 伤害、疲劳的差：多了少了各是一种。 */
  const changed = (id: string, more: Mark["kind"], by: number, name: string, p: Parameters<typeof mark>[3]) => {
    if (by) mark(id, by > 0 ? more : name ? "rest" : "heal", name ? `${name} ${by > 0 ? "+" : "-"}${Math.abs(by)}` : `${by > 0 ? "-" : "+"}${Math.abs(by)}`, p);
  };
  let defeat = false;
  for (const f of next.figures) {
    const p = before.get(f.id);
    const was = p && p.x !== null && p.y !== null && !p.defeated ? { ...p, x: p.x, y: p.y } : null;
    if (was) {
      // 负伤是翻面，伤害清零：没有差值可写，直接写“负伤”。
      if (f.flags.wounded && !was.flags.wounded) marks.push({ id: f.id, kind: "hurt", text: "负伤", fx: "wounded", x: was.x, y: was.y, w: was.w, h: was.h });
      else {
        changed(f.id, "hurt", f.damage - was.damage, "", was);
        changed(f.id, "tired", f.strain - was.strain, "疲劳", was);
      }
      if ((f.defeated && !was.defeated) || (f.flags.incapacitated && !was.flags.incapacitated)) {
        defeat = true;
        mark(f.id, "down", "击败", was);
      } else {
        const place = { id: f.id, x: was.x, y: was.y, w: was.w, h: was.h };
        for (const conditionId of f.conditions.filter((c) => !was.conditions.includes(c))) marks.push({ ...place, kind: "gain", conditionId });
        for (const conditionId of was.conditions.filter((c) => !f.conditions.includes(c))) marks.push({ ...place, kind: "lose", conditionId });
      }
    }
    if (f.x === null || f.y === null || f.defeated) continue;
    if (!was) {
      placed.push(f.id);
      mark(f.id, "come", "上场", { x: f.x, y: f.y, w: f.w, h: f.h });
    }
    else if (!same(was, f)) moved.push(slideOf(f.id, was, { x: f.x, y: f.y, w: f.w, h: f.h }, movements, tempo));
  }
  for (const t of next.tokens) {
    const p = tokens.get(t.id);
    if (!p) mark(t.id, "come", "出现", t);
    if (!p) continue;
    changed(t.id, "hurt", (t.damage ?? 0) - (p.damage ?? 0), "", p);
    // 打满伤害后留在原地的（终端、箱子）。
    if (t.incapacitated && !p.incapacitated) mark(t.id, "down", "摧毁", p);
    if (t.x !== p.x || t.y !== p.y) moved.push(slideOf(t.id, { x: p.x, y: p.y, w: 1, h: 1 }, { x: t.x, y: t.y, w: 1, h: 1 }, [], tempo));
  }
  // 被打掉的标记物直接从桌上拿走，只有打它的那次攻击知道；别的拿走（捡起、剧情收掉）不算。
  const landed = (id: string) => next.rolls.some((r) => r.applied && r.target?.id === id && !prev.rolls.find((x) => x.id === r.id)?.applied);
  for (const p of prev.tokens) if (landed(p.id) && !next.tokens.some((t) => t.id === p.id)) mark(p.id, "down", "摧毁", p);
  const now = new Map(next.map.edges.map((e) => [e.id, e]));
  // 门：掉的血写在门上；打坏的这一步就开了或不再列出，看是不是这次攻击打的。自己开的门不算。
  const doorsOf = (v: TableView) => doorObjects(v.map, v.story?.doors ?? v.doors, v.you);
  const doorsNow = new Map(doorsOf(next).map((d) => [d.id, d]));
  for (const p of doorsOf(prev)) {
    if (p.open) continue;
    const d = doorsNow.get(p.id);
    const at = { x: p.cx - 0.5, y: p.cy - 0.5 };
    if (!landed(p.id) && d?.open) mark(p.id, "come", "打开", at);
    if (p.health === null) continue;
    if (d && !d.open) changed(p.id, "hurt", d.damage - p.damage, "", at);
    if (d && !d.open ? d.incapacitated && !p.incapacitated : landed(p.id)) mark(p.id, "down", "摧毁", at);
  }
  const doors = prev.map.edges
    .filter((e) => e.kind === "door" && !e.open && now.get(e.id)?.open !== false)
    .map((e) => ({ key: `${e.id}:${next.seq}`, at, edgeId: e.id }));
  const round = next.round > prev.round;
  if (!moved.length && !placed.length && !marks.length && !doors.length && !roll && !defeat && !round) return null;
  return { at, moved, placed, marks, doors, roll, defeat, round, after };
}

/** 紧跟着又来一步时，上一步还没播完的门接着播，不被新的一步冲掉。 */
export function carryOver(prev: Moments | null, next: Moments): Moments {
  if (!prev) return next;
  return { ...next, doors: [...prev.doors.filter((d) => next.at - d.at < BURST_MS), ...next.doors] };
}

// 光说开始、结束激活和轮次的记录：看不出动了谁、打了谁，不当“最后一步”。
const IDLE = /开始激活|开始移动$|请求确认|结束激活|^让过|^结束回合|完成规则选择$|宣告(自动)?攻击$|^轮到/;

/**
 * 对方刚做的最后一步：从最近的日志往回找对方有内容的一批，碰到自己动过手就停。
 * 一批里可能夹着双方的行（对方攻击、我选防御），按发起的一方算（LogBatch.seat）。
 */
export function lastFoeStep({ log, rolls }: Pick<TableView, "log" | "rolls">, me: Seat | null): LogBatch | null {
  if (!me) return null;
  const batches = logBatches(log.filter((l) => !l.undone), rolls);
  for (let i = batches.length - 1; i >= 0; i--) {
    const b = batches[i];
    if (b.seat === me) return null;
    // 骰面旁边的骰卡上有，这里只说谁打了谁。
    const short = (s: string) => s.replace(/，攻击骰 .*/, "");
    const said = b.summary.flatMap((s, k) => (IDLE.test(s) || isKind(b.from[k], "round.status") ? [] : [{ line: b.from[k], text: short(s) }]));
    if (!b.seat || !said.length) continue;
    // 撤销的日志只写第几步，换成撤掉的那一句。那一步的日志自己看不到，或者太早没带回来，就照原样写。
    const seq = undoneSeq(said[0].line);
    const undone = seq === null ? undefined : logBatches(log.filter((l) => l.undone && l.seq === seq), rolls)[0]?.summary[0];
    // 一次撤了好几步的，说回到哪一步之前。
    const back = said[0].line.undoneToSeq;
    const first = back === undefined ? undefined : logBatches(log.filter((l) => l.undone && l.seq === back), rolls)[0]?.summary[0];
    if (first) return { ...b, summary: [said[0].text.replace(/回到第 \d+ 步之前/, `回到“${short(first)}”之前`)], from: [said[0].line] };
    if (undone && back === undefined) return { ...b, summary: [`撤销了：${short(undone)}`], from: [said[0].line] };
    return { ...b, summary: said.map((s) => s.text), from: said.map((s) => s.line) };
  }
  return null;
}

/** 棋子底座的中心，单位是格；不在图上就没有。 */
export const centerOf = (f: Figure | undefined): [number, number] | null => (f && f.x !== null && f.y !== null ? [f.x + f.w / 2, f.y + f.h / 2] : null);

/** 对方这次激活留在地图上的痕迹：谁从哪走到哪，最后一次攻击从谁打到谁。坐标是格，r 是终点那一方底座的半径。 */
export type Line = { from: [number, number]; to: [number, number]; r: number };
/** moves 的 via 是中间拐过的格子中心，没有就是直线。 */
export type FoeTrail = { seat: Seat; moves: (Line & { via?: Offset[] })[]; shot: Line | null };

/** 从 from 指向 to、停在终点底座外沿的线段；两头挨得太近画不出来时返回 null。 */
export function trimmed({ from, to, r }: Line): { x1: number; y1: number; x2: number; y2: number; angle: number } | null {
  const [dx, dy] = [to[0] - from[0], to[1] - from[1]];
  const len = Math.hypot(dx, dy);
  if (len <= r) return null;
  const k = (len - r) / len;
  return { x1: from[0], y1: from[1], x2: from[0] + dx * k, y2: from[1] + dy * k, angle: Math.atan2(dy, dx) };
}

/** 走过的路只留到棋子现在站的地方：撤销后退回去的那几格不算。路上没有这个位置（被手动挪走）时，从起点直接连过去。 */
export function walkedTo(path: Offset[], at: Offset): Offset[] {
  const i = lastIndexWhere(path, ([x, y]) => Math.hypot(x - at[0], y - at[1]) < 0.01);
  return i < 0 ? [path[0], at] : path.slice(0, i + 1);
}

/** 一段一段接起来的路线，最后一段停在终点底座外沿（trimmed）。 */
export function legs({ from, via = [], to, r }: Line & { via?: Offset[] }): { x1: number; y1: number; x2: number; y2: number; angle: number }[] {
  const stops = [from, ...via, to];
  return stops.slice(1).flatMap((p, i) => trimmed({ from: stops[i], to: p, r: i === stops.length - 2 ? r : 0 }) ?? []);
}
