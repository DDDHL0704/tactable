import type { Figure, LogEntry, Roll, Seat, TableView } from "../api/types";
import { logBatches, type LogBatch } from "./logBatches";

/**
 * 相邻两份桌面差了什么：谁挪了、谁上场了、哪扇门开了、谁掉了血。地图上的短动画和音效都按它播。
 * 结果都是服务器定的，这里只看前后两份，不推算规则。
 */
export type Moments = {
  /** 什么时候算出来的（performance.now）：切换平面和立体时地图重新挂上，过时的不重播。 */
  at: number;
  /** 棋子和标记物从哪滑过来：旧位置减新位置，按底座中心，单位是格。 */
  moved: { id: string; dx: number; dy: number }[];
  /** 刚摆上地图的棋子。 */
  placed: string[];
  /** 掉血的数字。after 是晚多少毫秒冒：同一步里掷了骰子，要等骰子落定。 */
  hurt: { key: string; at: number; after: number; text: string; x: number; y: number; w: number }[];
  /** 刚打开（或被打掉）的门边。 */
  doors: { key: string; at: number; edgeId: string }[];
  /** 这一步掷了骰子（含重掷）、有人倒下、进了新回合；after 同上。 */
  roll: boolean;
  defeat: boolean;
  round: boolean;
  after: number;
};

/** 单个动画的时长（毫秒），都不超过半秒。 */
export const SLIDE_MS = 300;
export const BURST_MS = 500;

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

/** 这一步的变化；没有变化、隔了不止一步（重连后补上来的）、换了地图或是在撤销，都返回 null。 */
export function diffMoments(prev: TableView, next: TableView, at: number): Moments | null {
  const steps = next.seq - prev.seq;
  if (steps < 0 || steps > 1 || prev.map.id !== next.map.id || /^撤销第 \d+ 步/.test(next.log.at(-1)?.text ?? "")) return null;
  const before = new Map(prev.figures.map((f) => [f.id, f]));
  const tokens = new Map(prev.tokens.map((t) => [t.id, t]));
  const rolls = new Map(prev.rolls.map((r) => [r.id, dice(r)]));
  const thrown = next.rolls.filter((r) => r.dice.length > 0 && (!rolls.has(r.id) || (rolls.get(r.id) !== dice(r) && r.dice.some((d) => d.rerolled))));
  const after = thrown.length ? landTimes(thrown[thrown.length - 1].dice.length).at(-1)! : 0;

  const moved: Moments["moved"] = [];
  const placed: string[] = [];
  const hurt: Moments["hurt"] = [];
  const wound = (id: string, text: string, p: { x: number; y: number; w?: number }) => hurt.push({ key: `${id}:${next.seq}`, at, after, text, x: p.x, y: p.y, w: p.w ?? 1 });
  let defeat = false;
  for (const f of next.figures) {
    const p = before.get(f.id);
    const was = p && p.x !== null && p.y !== null && !p.defeated ? { ...p, x: p.x, y: p.y } : null;
    if (was) {
      // 负伤是翻面，伤害清零：没有差值可写，直接写“负伤”。
      if (f.flags.wounded && !was.flags.wounded) wound(f.id, "负伤", was);
      else if (f.damage > was.damage) wound(f.id, `-${f.damage - was.damage}`, was);
      if ((f.defeated && !was.defeated) || (f.flags.incapacitated && !was.flags.incapacitated)) defeat = true;
    }
    if (f.x === null || f.y === null || f.defeated) continue;
    if (!was) placed.push(f.id);
    else if (f.x !== was.x || f.y !== was.y) moved.push({ id: f.id, dx: was.x + was.w / 2 - f.x - f.w / 2, dy: was.y + was.h / 2 - f.y - f.h / 2 });
  }
  for (const t of next.tokens) {
    const p = tokens.get(t.id);
    if (!p) continue;
    if ((t.damage ?? 0) > (p.damage ?? 0)) wound(t.id, `-${(t.damage ?? 0) - (p.damage ?? 0)}`, p);
    if (t.x !== p.x || t.y !== p.y) moved.push({ id: t.id, dx: p.x - t.x, dy: p.y - t.y });
  }
  const now = new Map(next.map.edges.map((e) => [e.id, e]));
  const doors = prev.map.edges
    .filter((e) => e.kind === "door" && !e.open && now.get(e.id)?.open !== false)
    .map((e) => ({ key: `${e.id}:${next.seq}`, at, edgeId: e.id }));
  const round = next.round > prev.round;
  if (!moved.length && !placed.length && !hurt.length && !doors.length && !thrown.length && !defeat && !round) return null;
  return { at, moved, placed, hurt, doors, roll: thrown.length > 0, defeat, round, after };
}

/** 紧跟着又来一步时，上一步还没播完的数字和门接着播，不被新的一步冲掉。 */
export function carryOver(prev: Moments | null, next: Moments): Moments {
  if (!prev) return next;
  const live = <T extends { at: number; after?: number }>(list: T[]) => list.filter((m) => next.at - m.at < (m.after ?? 0) + BURST_MS);
  return { ...next, hurt: [...live(prev.hurt), ...next.hurt], doors: [...live(prev.doors), ...next.doors] };
}

// 光说开始、结束激活和轮次的记录：看不出动了谁、打了谁，不当“最后一步”。
const IDLE = /开始激活|开始移动$|请求确认|结束激活|^让过|^结束回合|进入状态阶段|完成规则选择$|宣告(自动)?攻击$|^轮到/;

/**
 * 对方刚做的最后一步：从最近的日志往回找对方有内容的一批，碰到自己动过手就停。
 * 一批里可能夹着双方的行（对方攻击、我选防御），按发起的一方算（LogBatch.seat）。
 */
export function lastFoeStep(log: LogEntry[], me: Seat | null): LogBatch | null {
  if (!me) return null;
  const batches = logBatches(log.filter((l) => !l.undone));
  for (let i = batches.length - 1; i >= 0; i--) {
    const b = batches[i];
    if (b.seat === me) return null;
    // 骰面旁边的骰卡上有，这里只说谁打了谁。
    const short = (lines: string[]) => lines.map((s) => s.replace(/，攻击骰 .*/, ""));
    const summary = short(b.summary.filter((s) => !IDLE.test(s)));
    if (!b.seat || !summary.length) continue;
    // 撤销的日志只写第几步，换成撤掉的那一句。
    const seq = summary[0].match(/撤销第 (\d+) 步/)?.[1];
    const undone = seq && short(logBatches(log.filter((l) => l.undone && l.seq === Number(seq))).flatMap((u) => u.summary))[0];
    return { ...b, summary: undone ? [`撤销了：${undone}`] : summary };
  }
  return null;
}

/** 棋子底座的中心，单位是格；不在图上就没有。 */
export const centerOf = (f: Figure | undefined): [number, number] | null => (f && f.x !== null && f.y !== null ? [f.x + f.w / 2, f.y + f.h / 2] : null);

/** 对方这次激活留在地图上的痕迹：谁从哪走到哪，最后一次攻击从谁打到谁。坐标是格，r 是终点那一方底座的半径。 */
type Line = { from: [number, number]; to: [number, number]; r: number };
export type FoeTrail = { seat: Seat; moves: Line[]; shot: Line | null };

/** 从 from 指向 to、停在终点底座外沿的线段；两头挨得太近画不出来时返回 null。 */
export function trimmed({ from, to, r }: Line): { x1: number; y1: number; x2: number; y2: number; angle: number } | null {
  const [dx, dy] = [to[0] - from[0], to[1] - from[1]];
  const len = Math.hypot(dx, dy);
  if (len <= r) return null;
  const k = (len - r) / len;
  return { x1: from[0], y1: from[1], x2: from[0] + dx * k, y2: from[1] + dy * k, angle: Math.atan2(dy, dx) };
}
