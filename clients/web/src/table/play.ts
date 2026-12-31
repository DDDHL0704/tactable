// 新的演法（?motion=on）：相邻两份桌面之间战报新添了哪些，按发生的先后排成一条时间线，一份推送最多演 1.2 秒，打完一次攻击的 1.7 秒。
// 只看服务器推来的战报和骰卡，不推算规则。

import type { LogChange, LogEntry, Movement, Roll, TableView } from "../api/types";
import { diffMoments, type Moments } from "./moments";
import { onMap } from "./playMap";

/** 一份推送最多演这么久（毫秒）；停下来等人决定的时间另算。 */
export const PLAY_MAX = 1200;
/** 里面有打完的攻击或检定时放宽：抗电、格挡、结论一拍一拍来，看得清谁抵了谁。 */
const BATTLE_MAX = 1700;
/** 沿路走：每格这么久，再远也在 WALK_MAX 里走完。直接放置只在终点淡入。 */
const WALK_STEP = 130;
export const WALK_MAX = 650;
const PUT_MS = 160;
/** 初掷、重掷从开滚到全部落定。 */
export const THROW_MS = 420;
export const AGAIN_MS = 280;
/** 骰子落定后，距离、抵掉的电、挡掉的伤害、减血依次隔这么久。 */
export const BEAT_MS = 260;
/** 换轮那一道亮出来要这么久，之后它自己淡掉，不挡后面的。 */
const ROUND_MS = 500;
/** 一项变化演多久。 */
const CHANGE_MS: Record<LogChange["kind"], number> = {
  damage: 320, heal: 320, strain: 320, "condition.add": 320, "condition.remove": 320,
  wound: 300, defeat: 300, deploy: 300, reinforce: 300,
  interact: 240, "door.open": 240, "door.destroy": 240, "token.remove": 240, "token.destroy": 240,
};

/** 哪张骰卡、哪几颗在滚（下标）；again 是重掷。 */
export type Thrown = { rollId: string; dice: number[]; again: boolean };
/** 演一件事：从第 at 毫秒起演 ms 毫秒。walk 是沿 path 从第 from 步走到第 to 步。 */
export type Cue = { at: number; ms: number } & (
  | { kind: "walk"; move: Movement; from: number; to: number }
  | { kind: "put"; move: Movement }
  | { kind: "roll"; thrown: Thrown }
  | { kind: "change"; changes: LogChange[] }
);
/** 一份推送要演的。at 是从哪一刻开始演（performance.now），ms 是一共多久。 */
export type Play = { at: number; ms: number; cues: Cue[]; thrown: Thrown[]; moments: Moments | null };

const sameLine = (a: LogEntry, b: LogEntry) =>
  a.seq === b.seq && a.batchId === b.batchId && a.at === b.at && a.kind === b.kind && a.text === b.text && a.rollId === b.rollId && a.movement?.figureId === b.movement?.figureId;

/**
 * 新添的战报。服务器只往后加、从头上掉（留最近 200 条），所以拿旧的尾巴和新的开头对，取最长的一段。
 * 不比 order：每份推送都从 1 重排；也不看步数：回答待选添的行还是原来那一步的。接不上（隔了太多、换了座位）时是 null。
 */
export function newLines(prev: LogEntry[], next: LogEntry[]): LogEntry[] | null {
  for (let from = Math.max(0, prev.length - next.length); from <= prev.length; from++) {
    if (from === prev.length && prev.length) return null;
    if (prev.slice(from).every((l, i) => sameLine(l, next[i]))) return next.slice(prev.length - from).filter((l) => !l.undone);
  }
  return null;
}

const dieKey = (d: Roll["dice"][number]) => `${d.dieId}:${d.face}:${d.rerolled}:${d.rerollCount ?? 0}`;

/** 刚掷出来的骰子：新的骰卡、多加的几颗、重掷的几颗。重掷出同一面也算。 */
export function thrownIn(prev: Roll[], next: Roll[]): Thrown[] {
  const was = new Map(prev.map((r) => [r.id, r]));
  return next.flatMap((r): Thrown[] => {
    const old = was.get(r.id);
    const from = old?.dice.length ?? 0;
    const added = r.dice.flatMap((_, i) => (i >= from ? [i] : []));
    if (added.length) return [{ rollId: r.id, dice: added, again: false }];
    if (!old) return [];
    const listed = r.steps?.rerolls.slice(old.steps?.rerolls.length ?? 0).map((x) => x.dieIndex);
    // 检定没有逐步明细，看骰子自己记的重掷。
    const dice = listed ?? r.dice.flatMap((d, i) => (d.rerolled && dieKey(d) !== dieKey(old.dice[i]) ? [i] : []));
    return dice.length ? [{ rollId: r.id, dice: [...new Set(dice)], again: true }] : [];
  });
}

/** 这几颗各在第几毫秒落定：依次晚一点，最后一颗正好在上限。 */
export function landings(t: Thrown): Map<number, number> {
  const last = t.again ? AGAIN_MS : THROW_MS;
  const step = t.dice.length > 1 ? Math.min(40, 120 / (t.dice.length - 1)) : 0;
  return new Map(t.dice.map((d, i) => [d, Math.round(last - (t.dice.length - 1 - i) * step)]));
}

type Item = { order?: number; line: LogEntry; change?: LogChange };

/** 按发生的先后：一批一批来，批里照 order 排；旧记录缺号就照战报的顺序。 */
function inOrder(lines: LogEntry[]): Item[] {
  const batches = new Map<string, Item[]>();
  for (const line of lines) {
    const key = line.batchId ?? `${line.seq}`;
    const items = batches.get(key) ?? [];
    batches.set(key, items);
    if (line.movement || line.rollId) items.push({ order: line.order, line });
    for (const change of line.changes ?? []) items.push({ order: change.order, line, change });
  }
  return [...batches.values()].flatMap((items) => (items.every((x) => x.order !== undefined) ? items.sort((a, b) => a.order! - b.order!) : items));
}

const target = (c: LogChange) => c.figureId ?? c.tokenId ?? c.doorId;

/** 走到哪了：路上最后一次经过这枚棋子原来站的地方。中途停下来选过的，前一段已经走过，不再走一遍。 */
function startOf(m: Movement, prev: TableView): number {
  const f = prev.figures.find((x) => x.id === m.figureId);
  for (let i = m.path.length - 1; f && i > 0; i--) {
    const p = m.path[i];
    if (p.x === f.x && p.y === f.y && p.w === f.w && p.h === f.h) return i;
  }
  return 0;
}

/** 排时间线。ended 是这一步打完的骰卡：面板里抗电、格挡、结论一拍一拍出，结果排在这三拍后面。路上触发的（pathIndex）先停下来演完再接着走；同一种变化落在不同的人身上就一起演。加起来超过上限时整条一起加快。 */
export function cuesOf(lines: LogEntry[], thrown: Thrown[], prev: TableView, ended: ReadonlySet<string> = new Set()): Cue[] {
  const cues: Cue[] = [];
  let at = 0;
  // 分开写每一种，不然联合类型去掉 at 以后只剩公共的几项。
  type Bare = Cue extends infer C ? (C extends Cue ? Omit<C, "at"> : never) : never;
  const add = (cue: Bare) => {
    cues.push({ ...cue, at } as Cue);
    at += cue.ms;
  };
  const items = inOrder(lines);
  const rolls = new Set<string>();
  for (let i = 0; i < items.length; i++) {
    const { line, change } = items[i];
    if (change) {
      const last = cues.at(-1);
      if (last?.kind === "change" && last.changes[0].kind === change.kind && !last.changes.some((c) => target(c) === target(change))) last.changes.push(change);
      else add({ kind: "change", changes: [change], ms: CHANGE_MS[change.kind] ?? 240 });
      continue;
    }
    if (line.rollId && !rolls.has(line.rollId)) {
      rolls.add(line.rollId);
      const t = thrown.find((x) => x.rollId === line.rollId);
      if (t) add({ kind: "roll", thrown: t, ms: t.again ? AGAIN_MS : THROW_MS });
      if (ended.has(line.rollId)) at += 3 * BEAT_MS;
    }
    const move = line.movement;
    if (!move) continue;
    if (move.mode === "place") {
      add({ kind: "put", move, ms: PUT_MS });
      continue;
    }
    const end = move.path.length - 1;
    let pos = startOf(move, prev);
    const each = Math.min(WALK_STEP, WALK_MAX / Math.max(1, end - pos));
    const walk = (to: number) => {
      if (to > pos) add({ kind: "walk", move, from: pos, to, ms: Math.round((to - pos) * each) });
      pos = Math.max(pos, to);
    };
    for (; items[i + 1]?.change?.pathIndex !== undefined; i++) {
      const met = items[i + 1].change!;
      walk(Math.min(end, met.pathIndex!));
      add({ kind: "change", changes: [met], ms: CHANGE_MS[met.kind] ?? 240 });
    }
    walk(end);
  }
  const k = Math.min(1, (ended.size ? BATTLE_MAX : PLAY_MAX) / Math.max(1, at));
  return k < 1 ? cues.map((c) => ({ ...c, at: Math.round(c.at * k), ms: Math.round(c.ms * k) })) : cues;
}

/** prev 到 next 演什么；接不上时是 null，直接摆新的样子。 */
export function playOf(prev: TableView, next: TableView, lines: LogEntry[] | null): Play | null {
  if (!lines) return null;
  const thrown = thrownIn(prev.rolls, next.rolls);
  const was = new Set(prev.rolls.filter((r) => r.applied).map((r) => r.id));
  const cues = cuesOf(lines, thrown, prev, new Set(next.rolls.filter((r) => r.applied && !was.has(r.id)).map((r) => r.id)));
  const land = thrown.length ? (thrown.at(-1)!.again ? AGAIN_MS : THROW_MS) : 0;
  const moments = onMap(prev, next, cues, diffMoments(prev, next, 0, { walk: WALK_MAX, step: WALK_STEP, after: land }));
  // 旧记录没有明细时，至少把看得出的走动演完。
  const walked = Math.max(0, ...(moments?.moved ?? []).map((m) => m.ms));
  return { at: 0, ms: Math.max(walked, next.round > prev.round ? ROUND_MS : 0, ...cues.map((c) => c.at + c.ms)), cues, thrown, moments };
}
