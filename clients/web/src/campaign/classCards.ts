// 职业牌：一位英雄（或指挥官方）的牌怎么排、哪张能学、差什么。整备台和升级屏同一份。

import type { CardDef, Seat } from "../api/types";
import { zhName } from "../table/labels";
import type { OwnedCard, PreparationDeck } from "./story";

/** 差什么：先要学的牌名，或者还差几点经验；两样都没有就是不再提供。 */
export type Lack = { cards?: string[]; xp?: number };

/** 能学的 open 为真；学过的 owned；别的写差什么，没轮到自己时不写。 */
export type ClassCard = { id: string; cost: number; owned?: boolean; open?: boolean; lack?: Lack };

export type ClassContext = {
  you: Seat;
  owned: OwnedCard[];
  cards: Map<string, CardDef>;
  /** 服务器这会儿让本席买的牌。 */
  avail: ReadonlySet<string>;
  /** 轮到自己，又没有必须先处理的待选。 */
  acting: boolean;
};

/** 便宜的在前，买得起的一眼就在最左边。起始牌不算升级；已有的标出来，缺前置、经验不够的写原因。 */
export function classCards(deck: PreparationDeck | undefined, heroId: string | null, wallet: number, { you, owned, cards, avail, acting }: ClassContext): ClassCard[] {
  const costOf = (id: string) => cards.get(id)?.cost ?? 0;
  const nameOf = (id: string) => (cards.has(id) ? zhName(cards.get(id)!) : id);
  const mine = new Set(owned.filter((o) => o.seat === you && (o.heroId ?? null) === heroId).map((o) => o.cardDefId));
  return (deck?.cardIds ?? [])
    .filter((id) => !deck?.startingCardIds?.includes(id))
    .sort((a, b) => costOf(a) - costOf(b))
    .map((id) => {
      const cost = costOf(id);
      if (mine.has(id)) return { id, cost, owned: true };
      if (!acting) return { id, cost };
      const missing = (deck?.prerequisites?.[id] ?? []).filter((req) => !mine.has(req));
      if (missing.length) return { id, cost, lack: { cards: missing.map(nameOf) } };
      if (cost > wallet) return { id, cost, lack: { xp: cost - wallet } };
      // 别的原因都排除了还不在候选里：是职业物品，卖掉了或者转给了别的英雄。
      if (!avail.has(id)) return { id, cost, lack: {} };
      return { id, cost, open: true };
    });
}
