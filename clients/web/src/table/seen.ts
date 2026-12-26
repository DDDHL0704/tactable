import { stepping } from "../api/once";
import type { Op, TableView } from "../api/types";

/**
 * 两人都能点、多做一遍结果就不对的操作：来回切换的，和往前推一步的。发的时候带上玩家看到的桌面序号，
 * 对方抢先动过桌面，服务器就回 staleSeq 不执行（契约第 7 节）。
 * 不列的：做两遍结果一样的（摆棋子、挂状态）、第二次服务器本来就不收的（拾取、摧毁、移除）、只有一方能点的（激活、部署、出牌），
 * 还有加减一格的按钮：连点几下就是要加几，带了序号会漏掉后面几下。
 */
const GUARDED = new Set([
  "round.end",
  "door.toggle",
  "activation.passTurn",
  "activationTurn.set",
  "initiative.set",
  "token.flip",
  // 满伤的英雄第一次是翻到负伤面，再来一次就被拿下地图。
  "figure.defeat",
  "roll.reroll",
  "roll.removeDie",
  "roll.addDice",
  "roll.modify",
]);

/** 已经带了序号的不改：写理由的带的是点开那一刻的，两步确认的带的是点确认那一刻的。 */
export const pinned = (op: Op, seq: number): Op => (op.seq === undefined && GUARDED.has(op.type) && !stepping(op) ? { ...op, seq } : op);

export type Seen = { seq: number; before: number; at: number };

/** 对方的更新刚到这么久以内，玩家来不及看清，点下去仍算照着旧桌面点的。 */
const GLANCE = 300;

/** 换了新桌面就记一笔：什么时候到的、之前是第几步。自己刚做的那一步不算，自己知道结果。 */
export function watch(last: Seen | null, view: Pick<TableView, "seq" | "log" | "you">, now: number): Seen {
  if (last?.seq === view.seq) return last;
  const mine = !last || view.log.some((l) => l.seq === view.seq && l.seat === view.you);
  return { seq: view.seq, before: mine ? view.seq : last.seq, at: now };
}

export const seenSeq = (s: Seen, now: number) => (now - s.at < GLANCE ? s.before : s.seq);
