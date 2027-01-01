// 开箱：从战报里认出刚开的那一箱开出了什么。只看服务器写的，不推算牌的效果。

import { useState } from "react";
import type { LogEntry, Seat, TableView } from "../api/types";

export type Crate = {
  key: string;
  /** 哪一席开的。 */
  seat: Seat | null;
  figureId?: string;
  cardId: string;
  /** 当场生效用掉了；不然就是进了手里。还要先答一问的没有，答完补上。 */
  used?: boolean;
  /** 这张牌让对方亮出来的部署牌；没有亮牌的牌不带，亮了但一张也没有是空的。 */
  revealed?: string[];
};

/** 战报里开过的箱，按先后。撤掉的不算。同一张牌在一步里先抽到、再生效，写成两行的并成一次；先露牌、答完才补上去向的也是这一次。 */
export function cratesIn(log: LogEntry[]): Crate[] {
  const found = new Map<string, Crate>();
  for (const l of log) {
    if (l.undone) continue;
    for (const c of l.changes ?? []) {
      if (c.kind !== "supply" || !c.cardId) continue;
      const key = `${l.seq}:${c.cardId}`;
      const was = found.get(key);
      found.set(key, { key, seat: l.seat, figureId: c.figureId ?? was?.figureId, cardId: c.cardId, used: was?.used || (c.used ?? was?.used), revealed: c.revealed ?? was?.revealed });
    }
  }
  return [...found.values()];
}

/** 头一箱没看过、也不是断线时错过的。 */
export const nextCrate = (log: LogEntry[], seen: string[], missed: ReadonlySet<string>) => cratesIn(log).find((c) => !seen.includes(c.key) && !missed.has(c.key)) ?? null;

/**
 * 还没看的那一箱。进房间、刷新时已经开过的和断线时错过的不补放；几箱连着来就一箱一箱看。
 * 抽到的牌要先答题的，结果补写在前面那条战报上，步号比现在小，所以记的是看过哪几箱，不比步号。
 */
export function useCrate(view: TableView, missed: ReadonlySet<string>): [Crate | null, () => void] {
  const [seen, setSeen] = useState(() => cratesIn(view.log).map((c) => c.key));
  const crate = nextCrate(view.log, seen, missed);
  return [crate, () => crate && setSeen((s) => [...s, crate.key])];
}
