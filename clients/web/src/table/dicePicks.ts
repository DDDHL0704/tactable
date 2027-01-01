// 攻击确认面板里挑好的攻击骰：服务器宣告后逐颗问，照挑好的替人答。宁可让人多点一下，不能替人选错。

import type { ChoiceView, PendingAttack, Roll } from "../api/types";

/** next 是下一问该是第几颗，从 1 数，0 是攻击还没宣告成；busy 是正等着一份回执；met 是桌面走到过这次攻击那一步。 */
type Held = { seq: number; dice: string[]; rolled: ReadonlySet<string>; next: number; busy: boolean; met: boolean };
type Attack = { attackerFigureId: string | null; target?: PendingAttack["target"] | null };

const ASKED = /^第(\d+)\/\d+颗/;
const keyOf = (a: Attack | null | undefined) => (a?.attackerFigureId && a.target ? `${a.attackerFigureId} ${a.target.kind} ${a.target.id}` : null);
const rollKey = (r: Roll) => keyOf({ attackerFigureId: r.attackerFigureId, target: r.target ?? (r.targetFigureId ? { kind: "figure", id: r.targetFigureId } : null) });

/**
 * 一次攻击一份，谁打谁分开存：中途插进来的反击不动原来那份。
 * 每收到一份成功的回执才往下走一颗；被拒、断线没成、颗数对不上，整份作废，余下的由玩家自己点。
 */
export class DicePicks {
  private kept = new Map<string, Held>();

  /** changed：回执到了，可以答下一颗。 */
  constructor(private changed: () => void) {}

  /** 点了“攻击”。seq 是这次攻击落在第几步，rolls 是这时已经有的骰卡，sent 是宣告成没成。 */
  hold(attack: Attack, dice: string[] | undefined, seq: number, rolls: Roll[], sent: Promise<boolean>): Promise<void> {
    const key = keyOf(attack);
    if (!key) return Promise.resolve();
    this.kept.delete(key);
    if (!dice?.length) return Promise.resolve();
    const pick = { seq, dice, rolled: new Set(rolls.map((r) => r.id)), next: 0, busy: true, met: false };
    this.kept.set(key, pick);
    return this.settle(key, pick, sent);
  }

  /** 问到一颗攻击骰：轮得到就照着答。 */
  answer(c: ChoiceView, seq: number, send: (die: string) => Promise<boolean>): Promise<void> {
    const key = keyOf(c.attack);
    const pick = key ? this.kept.get(key) : undefined;
    const nth = Number(ASKED.exec(c.prompt ?? "")?.[1]);
    // 回执比桌面先到：这一问已经答过了，等新的一问。
    if (!key || !pick || pick.busy || nth < pick.next) return Promise.resolve();
    const die = pick.seq === seq && nth === pick.next ? c.options?.find((o) => o.id === pick.dice[nth - 1])?.id : undefined;
    if (!die) {
      this.kept.delete(key);
      return Promise.resolve();
    }
    pick.busy = true;
    return this.settle(key, pick, send(die));
  }

  /** 桌面变了：这次攻击掷了骰，或者打完、取消、撤销了（不在那一步了），那一份就没用了。 */
  prune({ seq, rolls }: { seq: number; rolls: Roll[] }) {
    for (const [key, p] of this.kept) {
      p.met ||= seq === p.seq;
      if (seq > p.seq || (p.met && seq < p.seq) || rolls.some((r) => !p.rolled.has(r.id) && rollKey(r) === key)) this.kept.delete(key);
    }
  }

  private async settle(key: string, pick: Held, sent: Promise<boolean>) {
    const ok = await sent.catch(() => false);
    if (this.kept.get(key) !== pick) return;
    if (!ok) return void this.kept.delete(key);
    pick.next++;
    pick.busy = false;
    this.changed();
  }
}
