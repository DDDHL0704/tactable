// 对方的动作一步一步放：连着来几步时，每一步停够看清的时间再放下一步，不会一眨眼就跳到最后。
// 只管先后和快慢，桌面内容全是服务器给的。自己动手、撤销、重连补上来的，直接到最新，不排队。

import type { LogEntry, Seat, TableView } from "../api/types";
import { isStaged } from "./battle";
import type { LogBatch } from "./logBatches";
import { diffMoments, jumped, lastFoeStep } from "./moments";

type Cell = { x: number; y: number };
/** 对方的一步：看清它要多久，地图上看哪几格。 */
export type Beat = { step: LogBatch; ms: number; cells: Cell[] };

const undoneNow = (prev: LogEntry[], next: LogEntry[]) => next.filter((l) => l.undone).length > prev.filter((l) => l.undone).length;

/** prev 到 next 是不是对方走的一步；自己走的、看不出动静的、不止一步的都是 null。me 是空就是旁观，也不排。 */
export function beatOf(prev: TableView, next: TableView, me: Seat | null): Beat | null {
  if (!me || next.seq === prev.seq || jumped(prev, next)) return null;
  const step = lastFoeStep({ log: next.log.filter((l) => l.seq > prev.seq), rolls: next.rolls }, me);
  if (!step) return null;
  const m = diffMoments(prev, next, 0);
  // 攻击和检定有过程面板慢慢演，这里不再等。
  const staged = next.rolls.some((r) => isStaged(r) && r.seq >= step.lines[0].seq) || next.rolls.some((r) => isStaged(r) && !r.applied);
  const words = step.summary.join("").length;
  const walk = Math.max(0, ...(m?.moved ?? []).map((x) => x.ms));
  return { step, ms: staged ? 0 : walk + Math.min(2600, 900 + words * 45), cells: cellsOf(prev, next, m) };
}

/** 这一步动到的地方：走过的起点和终点、上场的、受伤的、开的门。都没有就看正在行动的那枚。 */
function cellsOf(prev: TableView, next: TableView, m: ReturnType<typeof diffMoments>): Cell[] {
  const out: Cell[] = [];
  const add = (p: { x: number | null; y: number | null; w?: number; h?: number } | undefined) => {
    if (!p || p.x === null || p.y === null) return;
    out.push({ x: p.x, y: p.y });
    if ((p.w ?? 1) > 1 || (p.h ?? 1) > 1) out.push({ x: p.x + (p.w ?? 1) - 1, y: p.y + (p.h ?? 1) - 1 });
  };
  const thing = (v: TableView, id: string) => v.figures.find((f) => f.id === id) ?? v.tokens.find((t) => t.id === id);
  for (const s of m?.moved ?? []) [prev, next].forEach((v) => add(thing(v, s.id)));
  for (const id of m?.placed ?? []) add(thing(next, id));
  for (const k of m?.marks ?? []) if (k.kind !== "come") add({ ...k, x: Math.max(0, Math.floor(k.x)), y: Math.max(0, Math.floor(k.y)) });
  for (const d of m?.doors ?? []) {
    const at = /^[vh]:(\d+),(\d+)$/.exec(d.edgeId);
    if (at) add({ x: Math.min(next.map.width - 1, Number(at[1])), y: Math.min(next.map.height - 1, Number(at[2])) });
  }
  if (!out.length) add(next.figures.find((f) => f.id === next.action?.figureId));
  return out;
}

/** 两步之间至少隔这么久：每一步都要真的画出来过，走路的动画才接得上。 */
const GAP = 30;
/** 收起过程面板、剧情后先留这么久，看清谁头上掉了多少、谁上场了，再放下一步。 */
const AFTER_PANEL = 1100;
/** 排得太长时只留最后这些，前面的直接到位。 */
const MOST = 10;

/**
 * 推来的桌面先进这里，Table 只看 view。live 是最新的一份，提示音、聊天和在线状态按它。
 * 正在看攻击或检定的结果时 hold 住，看完了再往下放。
 */
export class Follower {
  private shown: TableView;
  private queue: { view: TableView; beat: Beat | null }[] = [];
  private until = 0;
  private held = new Set<string>();
  private timer: ReturnType<typeof setTimeout> | undefined;
  live: TableView;
  /** 桌面上现在这一步；自己走了、撤销了就没有。 */
  beat: Beat | null = null;

  constructor(first: TableView, private changed: () => void, private now: () => number = () => performance.now()) {
    this.shown = this.live = first;
  }

  /** 该画的桌面。聊天和在线状态不跟着排队。 */
  get view(): TableView {
    const { shown, live } = this;
    if (shown === live) return live;
    if (this.mixed?.of !== shown || this.mixed.with !== live) this.mixed = { of: shown, with: live, view: { ...shown, chat: live.chat, seats: live.seats } };
    return this.mixed.view;
  }
  private mixed: { of: TableView; with: TableView; view: TableView } | null = null;

  /** 后面还排着几步。 */
  get left(): number {
    return this.queue.filter((q) => q.beat).length;
  }

  /** 画着的还不是最新的一步。 */
  get behind(): boolean {
    return this.queue.length > 0;
  }

  push(next: TableView) {
    const last = this.queue.at(-1);
    const prev = last?.view ?? this.shown;
    this.live = next;
    if (next.seq === prev.seq) {
      // 同一步里的小变化（聊天、入座、换了待选）：跟着那一步走。
      if (last) last.view = next;
      else this.shown = next;
      return this.changed();
    }
    const beat = beatOf(prev, next, next.you);
    const mine = next.log.some((l) => l.seq > prev.seq && l.seat === next.you && !l.undone);
    if (jumped(prev, next) || undoneNow(prev.log, next.log) || (!beat && mine)) return this.show(next, null, true);
    // 刚才停下来等我选，选完马上接着来，不用等。
    const answered = Boolean(prev.action?.choice?.id);
    if (!last && !this.held.size && (answered || this.now() >= this.until)) return this.show(next, beat);
    this.queue.push({ view: next, beat });
    if (this.queue.length > MOST) {
      const from = this.queue.splice(0, this.queue.length - MOST).at(-1)!;
      return this.show(from.view, from.beat);
    }
    this.changed();
    this.plan();
  }

  /** 不看了，直接到最新。 */
  skip() {
    if (this.queue.length) this.show(this.live, this.queue.at(-1)!.beat, true);
  }

  /** 先停在这一步：正在看结果（stage）、念剧情（story）、说换轮变了什么（round）、人不在这一页（away）。 */
  hold(why: string, on: boolean) {
    if (on) this.held.add(why);
    else if (this.held.delete(why) && why !== "away") this.until = Math.max(this.until, this.now() + AFTER_PANEL);
    this.plan();
  }

  stop() {
    clearTimeout(this.timer);
  }

  private show(view: TableView, beat: Beat | null, all = false) {
    if (all) this.queue = [];
    this.shown = view;
    // 中间那些没动静的步（开始激活、确认）不顶掉正在说的这一句；自己动手和撤销才收起。
    if (beat || all) this.beat = beat;
    this.until = this.now() + Math.max(GAP, (beat?.ms ?? 0) * (this.queue.length > 4 ? 0.5 : 1));
    this.changed();
    this.plan();
  }

  private plan() {
    clearTimeout(this.timer);
    if (!this.queue.length || this.held.size) return;
    this.timer = setTimeout(() => {
      const next = this.queue.shift();
      if (next) this.show(next.view, next.beat);
    }, Math.max(0, this.until - this.now()));
  }
}
