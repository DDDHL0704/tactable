// 牌上的“使用”按钮：服务器把可以主动用的能力列在 action.available 里，这里按来源牌分开。

import type { ActionOption, TableView } from "../api/types";

/**
 * 每张牌现在能用的能力，来源牌看 cardId。旧服务器不发 cardId，从能力编号里认：编号是 `content:["内容包","效果","来源"]`，来源是牌编号，由某枚棋子来用的后面再接“:棋子编号”。
 * 单位自己的能力、任务效果不在牌上，不列。
 */
export function usesByCard(view: TableView): Map<string, ActionOption[]> {
  const cards = new Set(view.zones.flatMap((z) => z.cards.map((c) => c.id)));
  const uses = new Map<string, ActionOption[]>();
  for (const o of view.action?.available ?? []) {
    const id = o.type === "effect.activate" ? (o.cardId ?? sourceCard(o.id, cards)) : null;
    if (id) uses.set(id, [...(uses.get(id) ?? []), o]);
  }
  return uses;
}

function sourceCard(effectId: string, cards: Set<string>): string | null {
  const source = /^content:(\[.*\])$/s.exec(effectId);
  if (!source) return null;
  const at: unknown = JSON.parse(source[1])[2];
  if (typeof at !== "string") return null;
  if (cards.has(at)) return at;
  const card = at.slice(0, at.lastIndexOf(":"));
  return cards.has(card) ? card : null;
}
