// 整备流水、结算战报里新添的换牌，变成页面上看得见的几趟：从哪张牌的位置起，到谁那里落。

import type { LogChange, Seat } from "../api/types";

/** 整备流水和房间战报共用的那几项。 */
export type TripLine = { at: string; seat: Seat | null; text: string; undone?: boolean; changes?: LogChange[] | null; transaction?: { ownedCardId: string } | null };
/** from、to 是页面上的记号（data-at），前面的先认。to 空着是离开了：卖掉、移出、放回。 */
export type Trip = { cardId: string; from: string[]; to: string[] };

const key = (l: TripLine) => `${l.at} ${l.text}`;

/** prev 以后新添的几行。第一次读到的、接不上的都不算，重连不补演。 */
function added(prev: TripLine[], next: TripLine[]): TripLine[] {
  const last = prev.at(-1);
  return last ? next.slice(next.map(key).lastIndexOf(key(last)) + 1 || next.length) : next;
}

/**
 * 新添的换牌各走一趟。看不见牌面的、没离手的（装上、拆下、换人拿）不走。
 * 买卖写着是哪一件持有的牌，同名的两张靠它分清。
 */
export function tripsOf(prev: TripLine[], next: TripLine[]): Trip[] {
  return added(prev, next)
    .filter((l) => !l.undone)
    .flatMap((l) =>
      (l.changes ?? [])
        .filter((c) => c.kind === "cardMove" && c.cardId && c.fromZoneId !== c.toZoneId)
        .sort((a, b) => (a.order ?? 0) - (b.order ?? 0))
        .map((c) => {
          const own = [...(l.transaction ? [`own:${l.transaction.ownedCardId}`] : []), `own:${c.cardId}`];
          // 结算那几行是确认的人写的，牌归谁看这一项自己的 seat。
          const who = c.groupId ?? c.seat ?? l.seat;
          return { cardId: c.cardId!, from: c.fromZoneId === "owned" ? own : [`shelf:${c.cardId}`], to: c.toZoneId === "owned" ? [...own, ...(who ? [`who:${who}`] : [])] : [] };
        }),
    );
}
