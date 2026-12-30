import type { CardDef } from "../api/types";

/**
 * 商店物品现价，和后端买牌时同一口径（#333、#1158）：原价减去只给这张牌的减价，再减首笔物品减免，最低 0。
 * firstOff 由调用方按“英雄方轮到自己、还是本轮第一笔”给，服务器只在这时给 firstShopDiscount，买过一笔就不给。
 * item 就是服务器给的 itemDiscount：买下这张后服务器不再给，撤销又回来，所以这里不看流水，跟着快照走就行。
 */
export function shopPrice(cardDefId: string, full: number, firstOff: number, item?: { cardDefId: string; amount: number } | null): number {
  const itemOff = item?.cardDefId === cardDefId ? item.amount : 0;
  return Math.max(0, full - itemOff - firstOff);
}

/** 架上的一件货：was 是减价前的原价，没减就没有；lack 是还差多少钱，gone 是服务器这会儿不让买。 */
export type Good = { id: string; cost: number; was?: number; lack?: number; gone?: boolean; open?: boolean };

/** 一档货各多少钱、买不买得起。整备台和商店屏同一份。 */
export function shopGoods(ids: string[], ctx: { cards: Map<string, CardDef>; wallet: number; avail: ReadonlySet<string>; firstOff: number; itemOff?: { cardDefId: string; amount: number } | null }): Good[] {
  return ids.map((id) => {
    const full = ctx.cards.get(id)?.cost ?? 0;
    const cost = shopPrice(id, full, ctx.firstOff, ctx.itemOff);
    const good = { id, cost, was: cost < full ? full : undefined };
    if (cost > ctx.wallet) return { ...good, lack: cost - ctx.wallet };
    return ctx.avail.has(id) ? { ...good, open: true } : { ...good, gone: true };
  });
}
