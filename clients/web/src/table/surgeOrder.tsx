// 花电一次排好一组再交（#1598）：排上了哪几项、还剩几点、还能再加哪项。
// 能不能买照服务器给的 surgeCost、surgeUsesLeft 和余电数，命中、伤害不在这里算。

import { useState } from "react";
import type { ChoiceView } from "../api/types";
import { unquoted } from "./attackPlan";
import type { ChoiceOption } from "./choiceDice";
import { optionParts, surgeCostOf } from "./choiceText";
import { Glyph } from "./glyphs";

const costOf = (o: ChoiceOption) => surgeCostOf(o) ?? 0;
const buys = (options: ChoiceOption[]) => options.filter((o) => surgeCostOf(o) !== null);
const totalOf = (options: ChoiceOption[], ids: string[]) => ids.reduce((n, id) => n + costOf(options.find((o) => o.id === id)!), 0);

/** 已经排了 ids，这一项为什么不能再加；能加是 null。left 是还没排的时候有几点电。 */
export function surgeBlock(options: ChoiceOption[], left: number, ids: string[], o: ChoiceOption): string | null {
  const uses = o.surgeUsesLeft ?? 1;
  if (ids.filter((id) => id === o.id).length >= uses) return uses > 1 ? "次数用完了" : "已经排上";
  return costOf(o) > left - totalOf(options, ids) ? "电不够" : null;
}

/** 值不值得排：有两样以上可挑，买了一样还买得起另一样。不然点哪个就是哪个，不多一步确认。旧待选没写还能买几次，也一项一项问。 */
export function canStack(options: ChoiceOption[], left: number): boolean {
  const list = buys(options);
  return list.length > 1 && list.every((o) => o.surgeUsesLeft != null) && list.some((a) => list.some((b) => !surgeBlock(list, left, [a.id], b)));
}

/** 买到一半重问时，服务器带回没买成的几项：还能买的照原来的先后留着，不能买的去掉。 */
export const restored = (options: ChoiceOption[], left: number, ids: string[]): string[] =>
  ids.reduce<string[]>((kept, id) => {
    const o = buys(options).find((x) => x.id === id);
    return o && !surgeBlock(options, left, kept, o) ? [...kept, id] : kept;
  }, []);

export type SurgeOrder = {
  /** 排好的几项，按先后；没排、或者不用排时是空的。 */
  picked: ChoiceOption[];
  /** 排完还剩几点。 */
  left: number;
  /** 点一项：该排队的排到最后，不用排的是 null，直接交。 */
  add: ((id: string) => void) | null;
  drop: (at: number) => void;
  /** 和前一项对调。 */
  swap: (at: number) => void;
  blocked: (o: ChoiceOption) => string | null;
};

/** 排好的单子跟着这一问走，换了待选就重来。没交成功时留着，不用重排。 */
export function useSurgeOrder(choice: ChoiceView | null, left: number): SurgeOrder {
  const [mine, setMine] = useState<{ choice?: string; ids: string[] } | null>(null);
  const options = (choice?.kind === "surge" && choice.options) || [];
  const stack = canStack(options, left);
  const ids = !stack ? [] : mine && mine.choice === choice!.id ? mine.ids : restored(options, left, choice!.nextSurgeIds ?? []);
  const set = (next: string[]) => setMine({ choice: choice?.id, ids: next });
  return {
    picked: ids.map((id) => options.find((o) => o.id === id)!),
    left: left - totalOf(options, ids),
    add: stack ? (id) => set([...ids, id]) : null,
    drop: (at) => set(ids.filter((_, i) => i !== at)),
    swap: (at) => set(ids.map((id, i) => (i === at ? ids[at - 1] : i === at - 1 ? ids[at] : id))),
    blocked: (o) => (stack ? surgeBlock(options, left, ids, o) : null),
  };
}

/** 排好的单子：先后写着号，点一项就拿掉，两项中间的键把它们对调。 */
export function SurgeList({ order, sending }: { order: SurgeOrder; sending: boolean }) {
  return (
    <ol className="duel-order" aria-label="按这个先后花">
      {order.picked.map((o, i) => {
        const [cost, name] = [costOf(o), unquoted(optionParts(o, false)[1])];
        return (
          <li key={`${o.id} ${order.picked.slice(0, i).filter((x) => x === o).length}`}>
            {i > 0 && (
              <button type="button" className="swap" disabled={sending} aria-label={`${name}换到前一项前面`} title="换个先后" onClick={() => order.swap(i)}>
                <svg viewBox="0 0 20 20" aria-hidden>
                  <path d="M3 7h12l-3.5-3.5M17 13H5l3.5 3.5" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" />
                </svg>
              </button>
            )}
            <button type="button" className="slot" disabled={sending} aria-label={`拿掉第 ${i + 1} 项：${name}`} title="拿掉" onClick={() => order.drop(i)}>
              <b>{i + 1}</b>
              {cost > 0 && (
                <i>
                  {Array.from({ length: cost }, (_, n) => (
                    <Glyph key={n} kind="surge" />
                  ))}
                </i>
              )}
              <span>{name}</span>
              <svg viewBox="0 0 20 20" aria-hidden>
                <path d="M5.5 5.5l9 9M14.5 5.5l-9 9" stroke="currentColor" strokeWidth="2.2" strokeLinecap="round" />
              </svg>
            </button>
          </li>
        );
      })}
    </ol>
  );
}
