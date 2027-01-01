// 新的演法（默认，?motion=off 退回以前的）：相邻两份桌面之间战报新添了哪些，按发生的先后排成一条时间线，一份推送最多演 1.2 秒，打完一次攻击的 1.7 秒。
// 只看服务器推来的战报和骰卡，不推算规则。

import type { Figure, LogChange, LogEntry, Movement, Roll, Seat, TableView } from "../api/types";
import { isStaged } from "./battle";
import { isKind } from "./logKind";
import { diffMoments, jumped, type Moments, type Told } from "./moments";
import { changed, LAST_MS, onMap } from "./playMap";
import { cratesIn } from "./supply";

/** 一份推送最多演这么久（毫秒）；停下来等人决定的时间另算。 */
export const PLAY_MAX = 1200;
/** 变化一露面就算看见了，淡出、飘字不等：画出一帧的时间。 */
const FRAME_MS = 20;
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
/** 一项变化演多久。没列的不占时间：牌换地方在一边自己演（cards），进账、交接、裁定桌面上还没有画。 */
const CHANGE_MS: Partial<Record<LogChange["kind"], number>> = {
  damage: 320, heal: 320, strain: 320, "condition.add": 320, "condition.remove": 320,
  wound: 300, defeat: 300, deploy: 300, reinforce: 300,
  interact: 240, supply: 320, "door.open": 240, "door.destroy": 240, "token.remove": 240, "token.destroy": 240,
};

const isCard = (c: LogChange) => c.kind === "cardMove" || c.kind === "reveal";

/** 哪张骰卡、哪几颗在滚（下标）；again 是重掷。 */
export type Thrown = { rollId: string; dice: number[]; again: boolean };
/** 演一件事：从第 at 毫秒起演 ms 毫秒。walk 是沿 path 从第 from 步走到第 to 步；cards 是牌换了地方，在一边自己演，不占时间。 */
export type Cue = { at: number; ms: number } & (
  | { kind: "walk"; move: Movement; from: number; to: number }
  | { kind: "put"; move: Movement }
  | { kind: "roll"; thrown: Thrown }
  | { kind: "change"; changes: LogChange[] }
  | { kind: "cards"; changes: [LogChange]; by: Seat | null }
);
/** 一份推送要演的。at 是从哪一刻开始演（performance.now），ms 是一共多久；clear 是演到第几毫秒，决定下一问的结果就都露面了，0 是没有要等的。mine 是我自己走的一步。 */
export type Play = { at: number; ms: number; clear: number; cues: Cue[]; thrown: Thrown[]; moments: Moments | null; told: Map<LogChange, Told>; mine: boolean };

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

/** 开箱的结果补在旧的那一行上（对方答完一问才公开），那一行不算新添的：单把这张牌拿出来翻。自己先看过牌的，只是补上去向，不再翻。 */
function lateCrates(prev: LogEntry[], next: LogEntry[]): LogEntry[] {
  const had = new Set(cratesIn(prev).map((c) => c.key));
  return next.flatMap((l) => {
    const changes = l.undone ? [] : (l.changes ?? []).filter((c) => c.kind === "supply" && c.cardId && !had.has(`${l.seq}:${c.cardId}`));
    return changes.length && prev.some((x) => sameLine(x, l)) ? [{ ...l, movement: undefined, rollId: undefined, changes }] : [];
  });
}

/** 亮出来还在等人选的牌，答完才在原来那一项上补了去向：只演它收到哪儿，不再亮一次。 */
function lateReveals(prev: LogEntry[], next: LogEntry[]): LogEntry[] {
  const shown = new Set(prev.flatMap((l) => (l.changes ?? []).flatMap((c) => (c.kind === "reveal" && c.revealId && !c.destination ? [c.revealId] : []))));
  return next.flatMap((l) => {
    const changes = l.undone ? [] : (l.changes ?? []).filter((c) => c.kind === "reveal" && c.destination && shown.has(c.revealId!)).map((c): LogChange => ({ ...c, kind: "cardMove" }));
    return changes.length ? [{ ...l, movement: undefined, rollId: undefined, changes }] : [];
  });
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

/** 疲劳涨满了多出来的才掉血；服务器同一笔里先记掉血，调过来：先看它满，再看多出来的变成伤害。 */
function fillFirst(items: Item[]): Item[] {
  const out = [...items];
  for (let i = 0; i + 1 < out.length; i++) {
    const [a, b] = [out[i].change, out[i + 1].change];
    if (a?.kind === "damage" && (a.reason === "overflow" || a.reason === "condition") && b?.kind === "strain" && b.figureId === a.figureId && (b.amount ?? 0) > 0) [out[i], out[i + 1]] = [out[i + 1], out[i]];
  }
  return out;
}

/** 按发生的先后：一批一批来，批里照 order 排；旧记录缺号就照战报的顺序。 */
function inOrder(lines: LogEntry[]): Item[] {
  const batches = new Map<string, Item[]>();
  for (const line of lines) {
    const key = line.batchId ?? `${line.seq}`;
    const items = batches.get(key) ?? [];
    batches.set(key, items);
    if (line.movement || line.rollId) items.push({ order: line.order, line });
    for (const change of line.changes ?? []) if (CHANGE_MS[change.kind] || isCard(change)) items.push({ order: change.order, line, change });
  }
  return [...batches.values()].flatMap((items) => fillFirst(items.every((x) => x.order !== undefined) ? items.sort((a, b) => a.order! - b.order!) : items));
}

const target = (c: LogChange) => c.figureId ?? c.tokenId ?? c.doorId;

/** 这条路已经走过几步：上一份桌面停在半路时记着走到哪了，那一段不再走一遍。 */
function walkedIn(prev: TableView, { seq, movement: m }: LogEntry): number {
  const was = prev.action?.pendingMovement;
  if (!m || !was || seq !== prev.seq || was.figureId !== m.figureId || was.mode !== m.mode) return 0;
  const goesOn = was.path.every((p, i) => (["x", "y", "w", "h"] as const).every((k) => p[k] === m.path[i]?.[k]));
  return goesOn ? was.path.length - 1 : 0;
}

/** 走到一半停下来等人选：路线还没进战报，在 action 里。当成这一批的头一条，路上触发的照样接在它后面。 */
function withPending({ action, seq }: TableView, lines: LogEntry[]): LogEntry[] {
  const movement = action?.pendingMovement;
  return movement ? [{ seq, batchId: lines.at(-1)?.batchId, at: "", seat: null, text: "", undone: false, order: 0, movement }, ...lines] : lines;
}

/** 这一步最多演多久。有骰子的按面板自己的快慢，不跟着往返多久压缩。 */
const mostOf = (ended: number, thrown: number, room = PLAY_MAX) => (ended ? BATTLE_MAX : thrown ? PLAY_MAX : Math.min(PLAY_MAX, room));

/** 排时间线。ended 是这一步打完的骰卡：面板里抗电、格挡、结论一拍一拍出，结果排在这三拍后面。路上触发的（pathIndex）先停下来演完再接着走；同一种变化落在不同的人身上就一起演。加起来超过上限时整条一起加快。 */
export function cuesOf(lines: LogEntry[], thrown: Thrown[], prev: TableView, ended: ReadonlySet<string> = new Set(), room?: number): Cue[] {
  const cues: Cue[] = [];
  let at = 0;
  let done = 0;
  // 分开写每一种，不然联合类型去掉 at 以后只剩公共的几项。
  type Bare = Cue extends infer C ? (C extends Cue ? Omit<C, "at"> : never) : never;
  const add = (cue: Bare) => {
    cues.push({ ...cue, at } as Cue);
    at += cue.ms;
  };
  // 牌不占时间，单独记着跟在谁后面：夹在两下伤害、走路和路上触发的中间，也不把它们拆开。
  const items: Item[] = [];
  const dealt = new Map<Item | undefined, Item[]>();
  for (const x of inOrder(lines)) {
    if (x.change && isCard(x.change)) dealt.set(items.at(-1), [...(dealt.get(items.at(-1)) ?? []), x]);
    else items.push(x);
  }
  const cards: Cue[] = [];
  const deal = (after?: Item) => dealt.get(after)?.forEach((x) => cards.push({ kind: "cards", changes: [x.change!], by: x.line.seat, at, ms: 0 }));
  const rolls = new Set<string>();
  const happen = (item: Item) => {
    const { line, change } = item;
    if (change) {
      const last = cues.at(-1);
      if (last?.kind === "change" && last.changes[0].kind === change.kind && !last.changes.some((c) => target(c) === target(change))) last.changes.push(change);
      else {
        // 箱子收走和牌翻出来是一回事，一起演，不分两拍多等一会；服务器先记哪个都行。
        const end = at;
        if (last?.kind === "change" && [last.changes[0].kind, change.kind].sort().join() === "supply,token.remove") at = last.at;
        add({ kind: "change", changes: [change], ms: CHANGE_MS[change.kind]! });
        at = Math.max(at, end);
      }
    } else if (line.rollId && !rolls.has(line.rollId)) {
      rolls.add(line.rollId);
      const t = thrown.find((x) => x.rollId === line.rollId);
      if (t) add({ kind: "roll", thrown: t, ms: t.again ? AGAIN_MS : THROW_MS });
      // 停下来问完人接着结算的，没有骰子要滚，面板从抵伤害那一步接着演，少一拍。
      if (ended.has(line.rollId)) done = at += (t ? 3 : 2) * BEAT_MS;
    }
    if (change || !line.movement) deal(item);
  };
  deal();
  for (let i = 0; i < items.length; i++) {
    const item = items[i];
    const { line, change } = item;
    happen(item);
    const move = change ? undefined : line.movement;
    if (!move) continue;
    const end = move.path.length - 1;
    let pos = walkedIn(prev, line);
    if (move.mode === "place") {
      if (pos < end) add({ kind: "put", move, ms: PUT_MS });
      deal(item);
      continue;
    }
    const each = Math.min(WALK_STEP, WALK_MAX / Math.max(1, end - pos));
    const walk = (to: number) => {
      if (to > pos) add({ kind: "walk", move, from: pos, to, ms: Math.round((to - pos) * each) });
      pos = Math.max(pos, to);
    };
    // 路上触发的先演完再接着走。掷骰自己没写在第几步，看它带来的变化。
    const step = (x?: Item) => x?.change?.pathIndex;
    for (let to; (to = step(items[i + 1]) ?? (items[i + 1]?.line.rollId ? step(items[i + 2]) : undefined)) !== undefined; i++) {
      walk(Math.min(end, to));
      happen(items[i + 1]);
    }
    walk(end);
    deal(item);
  }
  // 只挤结论以后的那一截：结论那一刻面板和地图一起掉血，挤早了地图就抢在前头。结论自己都排不进的（走了很远才打）才整条一起挤。
  const most = mostOf(ended.size, thrown.length, room);
  const from = done < most ? done : 0;
  const k = Math.min(1, (most - from) / Math.max(1, at - from));
  const squeeze = (x: number) => (x <= from ? x : from + (x - from) * k);
  const all = [...cues, ...cards];
  return k < 1 ? all.map((c) => ({ ...c, at: Math.round(squeeze(c.at)), ms: Math.round(squeeze(c.at + c.ms) - squeeze(c.at)) })) : all;
}

/** 停在半路的那次移动走了几格。 */
export const stepsIn = (v: TableView) => v.action?.pendingMovement?.path.length ?? 0;

/** next 里有没有刚打完的攻击或检定。 */
export const endedIn = (prev: TableView, next: TableView) => next.rolls.some((r) => isStaged(r) && r.applied && !prev.rolls.find((x) => x.id === r.id)?.applied);

/** 战报只留到 line 之前。 */
const upTo = ({ log }: TableView, line: LogEntry | undefined) => (line ? log.slice(0, log.indexOf(line)) : log);

/** 后面才发生的几样先退掉，血条、状态照那一刻的画；后面才负伤、倒下的照 was 画。 */
function undo(f: Figure, later: LogChange[], was: Figure | undefined): Figure {
  const mine = later.filter((c) => c.figureId === f.id);
  if (was && mine.some((c) => c.kind === "wound" || c.kind === "defeat")) return was;
  return changed(f, mine, -1);
}

/** 路上掷了检定、攻击，又没停下来问人：补一份走到那一格的，先走到再掷。检定没带来变化时服务器不说在第几格，走完再掷。 */
function haltAt(prev: TableView, next: TableView, lines: LogEntry[]): TableView | null {
  const { cues } = playOf(prev, next, lines)!;
  const roll = cues.findIndex((c) => c.kind === "roll" && next.rolls.some((r) => r.id === c.thrown.rollId && isStaged(r)) && !prev.rolls.some((r) => r.id === c.thrown.rollId));
  const walks = cues.slice(0, Math.max(0, roll)).filter((c) => c.kind === "walk");
  const last = walks.at(-1);
  const to = last?.move.path[last.to];
  if (!last || !to || to.x === null || walks.some((w) => w.move !== last.move)) return null;
  return {
    ...prev,
    seq: next.seq,
    log: upTo(next, lines.find((l) => l.rollId || l.movement || l.changes?.length)),
    figures: prev.figures.map((f) => (f.id === last.move.figureId ? { ...f, ...to } : f)),
    action: { ...(prev.action ?? next.action!), available: [], choice: null, pendingMovement: { ...last.move, path: last.move.path.slice(0, last.to + 1) } },
  };
}

/** 停在半路的那次攻击、检定打完了，后面还有路：补一份只到结论的，棋子留在原地。 */
function resultOf(prev: TableView, next: TableView, lines: LogEntry[]): TableView | null {
  const was = next.seq === prev.seq ? prev.action?.pendingMovement : undefined;
  const [old, now] = [prev, next].map((v) => v.figures.find((f) => f.id === was?.figureId));
  if (!was || !old || !now || (now.x === old.x && now.y === old.y) || !endedIn(prev, next)) return null;
  // 接着走的那一段：从后面几格上发生的事，或者那条路线起；又停下来了的从结论后面起。
  const at = lines.findIndex((l) => l.movement?.figureId === was.figureId || l.changes?.some((c) => (c.pathIndex ?? 0) >= was.path.length));
  const cut = at < 0 ? lines.map((l) => Boolean(l.rollId)).lastIndexOf(true) + 1 : at;
  const later = lines.slice(cut).flatMap((l) => l.changes ?? []);
  // 就是这一下打倒的，没有后半截。
  if (now.x === null && !later.some((c) => c.figureId === now.id && c.kind === "defeat")) return null;
  return {
    ...next,
    log: upTo(next, lines[cut]),
    figures: next.figures.map((f) => {
      const then = undo(f, later, prev.figures.find((x) => x.id === f.id));
      return f === now ? { ...then, x: old.x, y: old.y, w: old.w, h: old.h } : then;
    }),
    action: { ...next.action!, available: [], choice: null, pendingMovement: was },
  };
}

/**
 * 带走路的一份推送拆成几份，一份一份放，不然走路全被面板挡住：
 * 走到掷骰的那一格，看结果，收起结果再接着走；走到了要停下来问人的，走完再问。
 */
export function partsOf(prev: TableView, next: TableView): TableView[] {
  const lines = newLines(prev.log, next.log);
  if (!next.action || !lines || jumped(prev, next)) return [next];
  const out: TableView[] = [];
  let from = prev;
  const add = (v: TableView | null) => v !== null && out.push((from = v)) > 0;
  if (!add(resultOf(prev, next, lines)) && add(haltAt(prev, next, lines))) add(resultOf(from, next, newLines(from.log, next.log)!));
  if (next.action.choice && playOf(from, next, newLines(from.log, next.log))?.cues.some((c) => c.kind === "walk")) out.push({ ...next, action: { ...next.action, choice: null } });
  return [...out, next];
}

/**
 * 哪几笔由战斗画面说。攻击是从掷骰到 attack.result 那一行，检定是结果后面的几句，剧情带来的不算（checkPlan.ts）；
 * 之后的也记着，等收了画面再露。掷骰以前的、走路上的不在里面；补给牌在地图边上自己翻，牌换地方等收了画面再演，都不在。
 */
function toldIn(prev: TableView, lines: LogEntry[], ended: Roll[]): Map<LogChange, Told> {
  const items = inOrder(lines);
  const of = new Map(ended.filter(isStaged).map((r) => [r.id, [true, false].map((said): Told => ({ roll: r.id, said, seen: false }))]));
  // 停下来问完接着打的，骰子早就掷了，从头算起。
  const since = (id: string) => (prev.rolls.some((r) => r.id === id) ? 0 : items.findIndex((x) => x.line.rollId === id));
  const out = new Map<LogChange, Told>();
  items.forEach(({ line, change }, i) => {
    if (!change || change.kind === "supply" || isCard(change)) return;
    // 自己付的、自己恢复的疲劳当场就到账：按下去那一拍就换，不等结论。别人让他受的照旧和结论一起。
    const own = change.kind === "strain" && (change.sourceFigureId ?? change.figureId) === change.figureId;
    const end = items.slice(i).find((x) => isKind(x.line, "attack.result") && of.has(x.line.rollId!) && since(x.line.rollId!) <= i)?.line;
    if (end) return void out.set(change, own ? { roll: end.rollId!, said: true, seen: true } : of.get(end.rollId!)![0]);
    const last = items.slice(0, i).filter((x) => !x.change && of.has(x.line.rollId!)).at(-1)?.line;
    if (!last) return;
    // 旧记录没写结论是哪一行，都当是画面会说的。
    const over = isKind(last, "attack.result") || lines.slice(lines.indexOf(last), lines.indexOf(line)).some((l) => isKind(l, "story.trigger"));
    out.set(change, of.get(last.rollId!)![over ? 1 : 0]);
  });
  return out;
}

/** 牌、骰子、对方走到哪儿，要停稳了才看得清；别的变化一露面就看见了。自己走的路自己知道去哪儿，不等。 */
function clearOf(cues: Cue[], mine: boolean): number {
  const seen = cues.map((c) => {
    if (c.kind === "cards") return 0;
    if (c.kind === "change") return c.at + (c.changes[0].kind === "supply" ? c.ms : FRAME_MS);
    return c.kind === "roll" || !mine ? c.at + c.ms : 0;
  });
  return Math.max(0, ...seen);
}

/** 战斗画面说到结论了：骰子和它说过的几笔都看见了，拿掉不再等；剩下的伤害、翻牌、移动照旧各等各的。 */
export function settled(play: Play, rollId: string) {
  for (const t of play.told.values()) if (t.roll === rollId && t.said) t.seen = true;
  play.cues = play.cues.filter((c) => (c.kind === "roll" ? c.thrown.rollId !== rollId : c.kind !== "change" || !c.changes.every((x) => play.told.get(x)?.seen)));
  play.clear = clearOf(play.cues, play.mine);
  play.ms = Math.min(play.ms, Math.max(0, ...play.cues.map((c) => c.at + c.ms)));
}

/** 这一箱从哪一刻起翻、翻多久（performance.now）；这一步里没有它就是 null。 */
export function flipOf(play: Play | null | undefined, cardId: string): { at: number; ms: number } | null {
  const cue = play?.cues.find((c) => c.kind === "change" && c.changes.some((x) => x.kind === "supply" && x.cardId === cardId));
  return cue ? { at: play!.at + cue.at, ms: cue.ms } : null;
}

/** prev 到 next 演什么；接不上时是 null，直接摆新的样子。room 是还剩多久可以演，超了就按比例缩短。 */
export function playOf(prev: TableView, next: TableView, lines: LogEntry[] | null, room?: number): Play | null {
  if (!lines) return null;
  const thrown = thrownIn(prev.rolls, next.rolls);
  const was = new Set(prev.rolls.filter((r) => r.applied).map((r) => r.id));
  const ended = next.rolls.filter((r) => r.applied && !was.has(r.id));
  const cues = cuesOf(withPending(next, [...lateCrates(prev.log, next.log), ...lateReveals(prev.log, next.log), ...lines]), thrown, prev, new Set(ended.map((r) => r.id)), room);
  const told = toldIn(prev, lines, ended);
  const land = thrown.length ? (thrown.at(-1)!.again ? AGAIN_MS : THROW_MS) : 0;
  const moments = onMap(prev, next, cues, told, diffMoments(prev, next, 0, { walk: WALK_MAX, step: WALK_STEP, after: land }), mostOf(ended.length, thrown.length, room));
  // 旧记录没有明细时，至少把看得出的走动演完。
  const walked = Math.max(0, ...(moments?.moved ?? []).map((m) => m.ms));
  const mine = lines.some((l) => l.seat === next.you);
  // 拿走的东西、变了的地形：露过一面就能点。
  const last = (moments?.marks ?? []).flatMap((m) => (m.kind === "gone" || m.kind === "ground" ? [m.delay!] : []));
  return { at: 0, ms: Math.max(walked, next.round > prev.round ? ROUND_MS : 0, ...cues.map((c) => c.at + c.ms), ...last.map((t) => t + LAST_MS)), clear: Math.max(clearOf(cues, mine), ...last.map((t) => t + FRAME_MS)), cues, thrown, moments, told, mine };
}
