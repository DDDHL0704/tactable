// 对方的动作一步一步放：连着来几步时，每一步停够看清的时间再放下一步，不会一眨眼就跳到最后。
// 只管先后和快慢，桌面内容全是服务器给的。自己动手、撤销、重连补上来的，直接到最新，不排队。

import type { LogEntry, Seat, TableView } from "../api/types";
import { isStaged } from "./battle";
import type { LogBatch } from "./logBatches";
import { carryOver, diffMoments, jumped, lastFoeStep, stills } from "./moments";
import { AGAIN_MS, BEAT_MS, newLines, partsOf, PLAY_MAX, playOf, stepsIn, THROW_MS, thrownIn, type Play } from "./play";

type Cell = { x: number; y: number };
/** 对方的一步：看清它要多久，地图上看哪几格。 */
export type Beat = { step: LogBatch; ms: number; cells: Cell[] };

const undoneNow = (prev: LogEntry[], next: LogEntry[]) => next.filter((l) => l.undone).length > prev.filter((l) => l.undone).length;

/** 新的演法：每一步演完再留这么久看清左下角那句话，最短、最长各多久。 */
const READ = 350;
const BRIEF = 700;

/**
 * prev 到 next 是不是对方走的一步；自己走的、看不出动静的、不止一步的都是 null。me 是空就是旁观，也不排。
 * fresh 是新的演法里找出来的新战报和要演的：回答待选步数不变，只能看战报有没有添。
 */
export function beatOf(prev: TableView, next: TableView, me: Seat | null, fresh?: { lines: LogEntry[]; play: Play }): Beat | null {
  if (!me || (!fresh && next.seq === prev.seq) || jumped(prev, next)) return null;
  const step = lastFoeStep({ log: fresh?.lines ?? next.log.filter((l) => l.seq > prev.seq), rolls: next.rolls }, me);
  if (!step) return null;
  const m = fresh ? fresh.play.moments : diffMoments(prev, next, 0);
  // 攻击和检定有过程面板慢慢演，这里不再等。
  const staged = next.rolls.some((r) => isStaged(r) && r.seq >= step.lines[0].seq) || next.rolls.some((r) => isStaged(r) && !r.applied);
  if (fresh) {
    const { ms, thrown } = fresh.play;
    // 骰子落定、摆出电和伤害之前，下一份不顶掉它；打完的有面板停着。
    const rolling = thrown.length ? (thrown.at(-1)!.again ? AGAIN_MS : THROW_MS) + 2 * BEAT_MS : 0;
    return { step, ms: staged ? rolling : Math.min(PLAY_MAX, Math.max(BRIEF, ms + READ)), cells: cellsOf(prev, next, m) };
  }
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
/** 新的演法：收起面板后留多久看头上的字；攒了超过几步就不一步步演了。 */
const AFTER_QUICK = 500;
const BACKLOG = 5;
const LEAD_MAX = 200;

/** 等着放的一份桌面。play 是它比前一份多出来的要怎么演；ended 是里面有刚打完的攻击或检定，结果不能跳过去。 */
type Step = { view: TableView; beat: Beat | null; play: Play | null; ended: boolean };

const still = (view: TableView): Step => ({ view, beat: null, play: null, ended: false });

/**
 * 推来的桌面先进这里，Table 只看 view。live 是最新的一份，提示音、聊天和在线状态按它。
 * 正在看攻击或检定的结果时 hold 住，看完了再往下放。
 */
export class Follower {
  private shown: TableView;
  private queue: Step[] = [];
  private until = 0;
  private put = 0;
  private held = new Set<string>();
  private timer: ReturnType<typeof setTimeout> | undefined;
  live: TableView;
  /** 桌面上现在这一步；自己走了、撤销了就没有。 */
  beat: Beat | null = null;
  /** 新的演法里现在这份桌面怎么演；直接摆出来的没有。 */
  play: Play | null = null;
  /** 人不在这一页（away）、断线（offline）。 */
  private lost = new Set<string>();

  constructor(first: TableView, private changed: () => void, private now: () => number = () => performance.now(), readonly motion = false, /** 起步晚多少毫秒，见 drew。 */ private lead = 0) {
    this.shown = this.live = first;
  }

  /** 该画的桌面。聊天和在线状态不跟着排队。 */
  get view(): TableView {
    const { shown, live } = this;
    if (shown === live) return live;
    if (this.mixed?.of !== shown || this.mixed.with !== live) this.mixed = { of: shown, with: live, view: { ...shown, chat: live.chat, seats: live.seats } };
    if (stills.has(shown)) stills.add(this.mixed.view);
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

  /** 已经在桌面上的和排着的里，最后那一份。 */
  private get tail(): TableView {
    return this.queue.at(-1)?.view ?? this.shown;
  }

  push(next: TableView) {
    const [first, ...rest] = this.motion && !this.lost.size ? partsOf(this.tail, next) : [next];
    this.take(first);
    if (!rest.length) return;
    // 后半截不管是谁走的都排在后面，不顶掉前半截。
    for (const view of rest) {
      const prev = this.tail;
      const lines = newLines(prev.log, view.log)!;
      const play = playOf(prev, view, lines)!;
      this.queue.push({ view, beat: beatOf(prev, view, view.you, { lines, play }), play, ended: false });
    }
    this.live = next;
    this.changed();
    this.plan();
  }

  private take(next: TableView) {
    const last = this.queue.at(-1);
    const prev = this.tail;
    this.live = next;
    if (this.lost.has("away")) return this.changed();
    const lines = this.motion ? newLines(prev.log, next.log) : [];
    const cut = this.motion && (!lines || this.lost.has("offline") || prev.you !== next.you);
    // 回答待选（重掷、花电）步数不变，但战报添了，不能当成聊天并进去。
    // 半路上接着走了几格，也是一步。
    const walked = this.motion && stepsIn(next) > stepsIn(prev);
    if (next.seq === prev.seq && !cut && !lines!.length && !walked && !(this.motion && thrownIn(prev.rolls, next.rolls).length)) {
      // 同一步里的小变化（聊天、入座、换了待选）：跟着那一步走。
      if (last) last.view = next;
      else this.shown = next;
      return this.changed();
    }
    if (cut || jumped(prev, next) || undoneNow(prev.log, next.log)) return this.show(still(next), true);
    const play = this.motion ? playOf(prev, next, lines) : null;
    const beat = beatOf(prev, next, next.you, play ? { lines: lines!, play } : undefined);
    const mine = play ? lines!.some((l) => l.seat === next.you) : next.log.some((l) => l.seq > prev.seq && l.seat === next.you && !l.undone);
    const over = new Set(prev.rolls.filter((r) => r.applied).map((r) => r.id));
    const step: Step = { view: next, beat, play, ended: next.rolls.some((r) => isStaged(r) && r.applied && !over.has(r.id)) };
    if (!beat && mine) return this.show(step, true, this.queue.length > 0);
    // 刚才停下来等我选，选完马上接着来，不用等。
    const answered = Boolean(prev.action?.choice?.id);
    if (!last && !this.held.size && (answered || this.now() >= this.until)) return this.show(step);
    this.queue.push(step);
    if (this.motion && this.left > BACKLOG) {
      // 前面的直接摆出来；有打完的攻击就停在它前面，它的结果照样演。
      const stop = this.queue.findIndex((q) => q.ended);
      const passed = this.queue.splice(0, stop < 0 ? this.queue.length : stop).at(-1);
      if (passed) return this.show(passed, false, true);
    }
    if (!this.motion && this.queue.length > MOST) {
      const from = this.queue.splice(0, this.queue.length - MOST).at(-1)!;
      return this.show(from);
    }
    this.changed();
    this.plan();
  }

  /** 不看了，直接到最新。 */
  skip() {
    if (this.queue.length) this.show({ ...this.queue.at(-1)!, view: this.live }, true, true);
  }

  /** 先停在这一步：正在看结果（stage）、念剧情（story）、说换轮变了什么（round）、人不在这一页（away）。 */
  hold(why: string, on: boolean) {
    if (this.motion && why === "away") return this.lose(why, on);
    if (on) this.held.add(why);
    else if (this.held.delete(why) && why !== "away") this.until = Math.max(this.until, this.now() + (this.motion ? AFTER_QUICK : AFTER_PANEL));
    this.plan();
  }

  /** 新的演法：断线或人不在这一页时不演也不攒，回来直接摆最新的。 */
  lose(why: "away" | "offline", on: boolean) {
    if (!this.motion) return;
    if (!on) this.lost.delete(why);
    else {
      this.lost.add(why);
      this.queue = [];
      clearTimeout(this.timer);
    }
    if (!this.lost.has("away") && this.live !== this.shown) this.show(still(this.live), true);
  }

  stop() {
    clearTimeout(this.timer);
  }

  /** all 是后面排着的都不要了；cut 是跳过了几步，不演，直接摆出来。 */
  private show({ view, beat, play }: Step, all = false, cut = false) {
    if (all) this.queue = [];
    this.shown = view;
    if (this.motion) {
      if (cut || !play) {
        stills.add(view);
        this.play = null;
      } else if (play.moments || play.thrown.length) {
        // 这一步没有动静（开始激活、确认）就让上一步接着演完。
        const at = (play.at = this.now() + this.lead);
        // 排队时门和闪光的时刻是从这一步开头数的，放出来才知道是几点。
        const later = <T extends { at: number }>(list: T[]) => list.map((x) => ({ ...x, at: at + x.at }));
        play.moments &&= carryOver(this.play?.moments ?? null, { ...play.moments, at, doors: later(play.moments.doors), lights: later(play.moments.lights ?? []) });
        this.play = play;
      }
    }
    // 中间那些没动静的步（开始激活、确认）不顶掉正在说的这一句；自己动手和撤销才收起。
    if (beat || all) this.beat = beat;
    const ms = cut ? 0 : this.motion ? (beat?.ms ?? play?.ms ?? 0) : (beat?.ms ?? 0) * (this.queue.length > 4 ? 0.5 : 1);
    this.put = this.now();
    this.until = this.put + Math.max(GAP, ms) + (this.motion && ms ? this.lead : 0);
    this.changed();
    this.plan();
  }

  /**
   * 这一份真画到屏幕上了。重画整张桌面的那一帧最慢，棋子要是一放出来就起步，开头几格就被这一帧吃掉了：
   * 记下最近几份最久隔了多少，下一份晚这么久再起步。
   */
  drew(play: Play) {
    if (play === this.play) this.lead = Math.min(LEAD_MAX, Math.max(this.now() - this.put, this.lead * 0.7));
  }

  private plan() {
    clearTimeout(this.timer);
    if (!this.queue.length || this.held.size) return;
    this.timer = setTimeout(() => {
      const next = this.queue.shift();
      if (next) this.show(next);
    }, Math.max(0, this.until - this.now()));
  }
}
