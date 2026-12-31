// 开箱：从战报里认出刚开的那一箱开出了什么。只看服务器写的，不推算牌的效果。

import { useState } from "react";
import type { LogEntry, Seat, TableView } from "../api/types";

export type Crate = {
  key: string;
  /** 哪一席开的。 */
  seat: Seat | null;
  figureId?: string;
  cardId: string;
  /** 当场生效用掉了；不然就是进了手里。 */
  used: boolean;
  /** 这张牌让对方亮出来的部署牌；没有亮牌的牌不带，亮了但一张也没有是空的。 */
  revealed?: string[];
};

/** after 之后开的箱，按先后。撤掉的不算。同一张牌在一步里先抽到、再生效，写成两行的并成一次。 */
export function cratesAfter(log: LogEntry[], after: number): Crate[] {
  const found = new Map<string, Crate>();
  for (const l of log) {
    if (l.seq <= after || l.undone) continue;
    for (const c of l.changes ?? []) {
      if (c.kind !== "supply" || !c.cardId) continue;
      const key = `${l.seq}:${c.cardId}`;
      const was = found.get(key);
      found.set(key, { key, seat: l.seat, figureId: c.figureId ?? was?.figureId, cardId: c.cardId, used: Boolean(c.used || was?.used), revealed: c.revealed ?? was?.revealed });
    }
  }
  return [...found.values()];
}

/** 还没看的那一箱。进房间、刷新时已经开过的不补放；几箱连着来就一箱一箱看。 */
export function useCrate(view: TableView): [Crate | null, () => void] {
  const [since] = useState(() => view.log.at(-1)?.seq ?? view.seq);
  const [seen, setSeen] = useState<string[]>([]);
  const crate = cratesAfter(view.log, since).find((c) => !seen.includes(c.key)) ?? null;
  return [crate, () => crate && setSeen((s) => [...s, crate.key])];
}
