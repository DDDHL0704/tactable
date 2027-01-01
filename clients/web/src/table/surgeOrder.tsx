// 花电一次排好一组再交（#1598）：排上了哪几项、还剩几点、还能再加哪项。
// 再加哪项会怎样、为什么不能加、整组打出去多少伤害都问服务器，这里不算。

import { useState } from "react";
import type { ChoiceView, Roll, SurgePreview, SurgePreviewRequest } from "../api/types";
import { unquoted } from "./attackPlan";
import type { ChoiceOption } from "./choiceDice";
import { optionParts, surgeCostOf } from "./choiceText";
import { Glyph } from "./glyphs";
import { useAsked } from "./useAsked";

const costOf = (o: ChoiceOption) => surgeCostOf(o) ?? 0;
const buys = (options: ChoiceOption[]) => options.filter((o) => surgeCostOf(o) !== null);
const totalOf = (options: ChoiceOption[], ids: string[]) => ids.reduce((n, id) => n + costOf(options.find((o) => o.id === id)!), 0);

/** 这几项照选项上写的费用和次数买不买得起。left 是还没排的时候有几点电。 */
const fits = (options: ChoiceOption[], left: number, ids: string[]) =>
  totalOf(options, ids) <= left && ids.every((id) => ids.filter((x) => x === id).length <= (options.find((o) => o.id === id)!.surgeUsesLeft ?? 1));

/** 值不值得排：有两样以上可挑，买了一样还买得起另一样。不然点哪个就是哪个，不多一步确认。旧待选没写还能买几次，也一项一项问。 */
export function canStack(options: ChoiceOption[], left: number): boolean {
  const list = buys(options);
  return list.length > 1 && list.every((o) => o.surgeUsesLeft != null) && list.some((a) => list.some((b) => fits(list, left, [a.id, b.id])));
}

/** 买到一半重问时，服务器带回没买成的几项：还能买的照原来的先后留着，不能买的去掉。 */
export const restored = (options: ChoiceOption[], left: number, ids: string[]): string[] =>
  ids.reduce<string[]>((kept, id) => (buys(options).some((o) => o.id === id) && fits(options, left, [...kept, id]) ? [...kept, id] : kept), []);

/** open：买了还要再选、再掷，数还不算准。 */
type Guess = (NonNullable<Roll["estimate"]> & { open?: boolean }) | null;
/** 再加这一项会怎样：off 是不能加，why 是服务器说的原因，estimate 是加上以后整组的总结果。 */
type Next = { off: boolean; why: string | null; estimate: Guess };

const guessOf = (said: Pick<SurgePreview, "estimate" | "possibleReason"> | null | undefined): Guess => (said?.estimate ? (said.possibleReason === "pendingChoice" ? { ...said.estimate, open: true } : said.estimate) : null);

/** 照服务器回的说。没回时 answer 是 null，只看费用和次数买不买得起：同一项连点两下，不排进两份。 */
export function nextOf(answer: SurgePreview | null, id: string, affordable: boolean): Next {
  const said = answer?.options?.find((x) => x.id === id);
  return { off: !affordable || said?.canSelect === false, why: said?.reason ?? null, estimate: guessOf(said) };
}

/** 排完还剩几点：有的项标着 1 点，实际还要按挑的那一组补交，所以服务器算过就照它的；没回来时先按标价。 */
export const leftOf = (answer: SurgePreview | null, listed: number): number => Math.min(listed, answer?.estimate?.netSurge ?? listed);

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
  /** 这一组花完打出去会怎样，服务器没回就是 null。 */
  total: Guess;
  next: (o: ChoiceOption) => Next;
  /** 上面三样还是改单子以前的，新的没回来。 */
  stale: boolean;
};

/**
 * 排好的单子跟着这一问走，换了待选就重来。没交成功时留着，不用重排。
 * 每加一项、拿掉一项、换个先后都问一次服务器；问不到就没有预计，照样能交。version 是桌面的版本。
 */
export function useSurgeOrder(choice: ChoiceView | null, left: number, query: (request: SurgePreviewRequest) => Promise<SurgePreview | null>, version: number): SurgeOrder {
  const [mine, setMine] = useState<{ choice?: string; ids: string[] } | null>(null);
  const options = (choice?.kind === "surge" && choice.options) || [];
  const stack = canStack(options, left);
  const ids = !stack ? [] : mine && mine.choice === choice!.id ? mine.ids : restored(options, left, choice!.nextSurgeIds ?? []);
  const set = (next: string[]) => setMine({ choice: choice?.id, ids: next });
  const choiceId = choice?.id ?? "";
  const { answer, stale } = useAsked(query, options.length ? { choiceId, surgeIds: ids } : null, choiceId, version, "花电预计");
  return {
    picked: ids.map((id) => options.find((o) => o.id === id)!),
    left: ids.length ? leftOf(stale ? null : answer, left - totalOf(options, ids)) : left,
    add: stack ? (id) => set([...ids, id]) : null,
    drop: (at) => set(ids.filter((_, i) => i !== at)),
    swap: (at) => set(ids.map((id, i) => (i === at ? ids[at - 1] : i === at - 1 ? ids[at] : id))),
    total: guessOf(answer),
    next: (o) => nextOf(answer, o.id, !stack || fits(options, left, [...ids, o.id])),
    stale,
  };
}

/** 排好的单子：先后写着号，点一项就拿掉，两项中间的键把它们对调。按位置认，不按是哪一项认：对调只换里面的字，键还是原来那个，连着按不会丢。 */
export function SurgeList({ order, sending }: { order: SurgeOrder; sending: boolean }) {
  return (
    <ol className="duel-order" aria-label="按这个先后花">
      {order.picked.map((o, i) => {
        const [cost, name] = [costOf(o), unquoted(optionParts(o, false)[1])];
        return (
          <li key={i}>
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
