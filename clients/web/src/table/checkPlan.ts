// 检定面板写的字：成功数怎么加出来的，差几个，过了带来什么。数字都来自服务器，这里只组织文字，不推算规则。

import type { ChoiceView, InteractionOptionPreview, InteractionPreview, LogEntry, Roll, RollTest, TableView } from "../api/types";
import type { Term } from "./battle";
import { attributeName } from "./labels";
import { logBatches } from "./logBatches";
import { isKind } from "./logKind";

/** 检定停在第几步：骰子、成功数、够不够、带来什么。 */
export const CHECK_STEPS = 3;

/**
 * 成功数的算式，加起来等于服务器给的 total。
 * 掷出的加固定的，扣分最低扣到零，再加上次留下的和效果修正（契约第 8 节）。旧记录没分开给后两项，多出来的都当成上次留下的。
 */
export function checkTerms(t: RollTest): Term[] {
  const fixed = t.automaticSuccesses ?? 0;
  const own = t.rolled + fixed;
  const penalty = t.penalty ?? 0;
  const left = Math.max(0, own - penalty);
  const split = t.priorRetained !== undefined || t.successModifier !== undefined;
  const prior = split ? (t.priorRetained ?? 0) : t.total - left;
  const modifier = split ? (t.successModifier ?? 0) : 0;
  const terms: Term[] = [t.automaticSuccesses !== undefined && t.rolled === 0 ? { n: fixed, text: "固定成功" } : { n: own, text: "掷出" }];
  if (penalty > 0) terms.push({ sign: "−", n: Math.min(own, penalty), text: penalty > own ? `要扣 ${penalty}，扣完为止` : "被扣掉" });
  if (prior > 0) terms.push({ sign: "+", n: prior, text: "上次留下" });
  if (modifier > 0) terms.push({ sign: "+", n: modifier, text: "加成" });
  if (modifier < 0) terms.push({ sign: "−", n: left + prior - t.total, text: "效果扣掉" });
  return terms;
}

/** 结论，一句话。没结算完是 null。 */
export const checkConclusion = (r: Roll): string | null => (!r.applied || !r.test ? null : r.test.passed ? "检定通过" : `没过，还差 ${r.test.required - r.test.total} 个成功`);

/** 没过时，掷出的成功留不留到下次。一个都没有就不用提。 */
export const keptText = (t: RollTest): string | null => (t.passed || t.total === 0 ? null : t.retained > 0 ? `${t.retained} 个成功留着，下次接着算` : "这些成功不留到下次");

/** 最多列几条后果，再多就去看战报。 */
const MOST = 4;

/**
 * 检定带来了什么：服务器在同一步里，紧跟着检定那一句写进战报的几条（门开了、标记翻面、受到伤害）。
 * 找不到检定那一句（不是发给自己的、旧记录已经被挤掉）就不写。同一步里再掷一次检定，算下一次的。
 * 旧记录没写是哪张骰卡，按属性和点数对。
 */
export function checkResults(r: Roll, view: TableView): { lines: string[]; more: number } {
  const t = r.test;
  const none = { lines: [], more: 0 };
  if (!t || !r.applied) return none;
  const log = view.log.filter((l) => !l.undone);
  const old = ({ kind, seq, text }: LogEntry) =>
    !kind && seq >= r.seq && text.includes(`「${attributeName(r.label)}」`) && (text.includes(` ${t.total}/${t.required}`) || text.includes(`取得 ${t.total} 点，所需 ${t.required} 点`));
  const at = log.findIndex((l) => isKind(l, "check.result") && (l.rollId === r.id || old(l)));
  if (at < 0) return none;
  const after = log.slice(at + 1);
  const end = after.findIndex((l) => l.seq !== log[at].seq || isKind(l, "check.result"));
  const mine = end < 0 ? after : after.slice(0, end);
  // 触发了剧情就写到这一句为止：剧情带来的变化由接着弹出的剧情自己说。
  const story = mine.findIndex((l) => isKind(l, "story.trigger"));
  // 为什么触发（“门的状态满足条件，”）是给战报看的，这里只写触发了哪一段。
  const all = logBatches(story < 0 ? mine : mine.slice(0, story + 1), view.rolls).flatMap((b) => b.summary.map((text, i) => (isKind(b.from[i], "story.trigger") ? text.replace(/^.+，(触发剧情「.+」)。?$/, "$1") : text)));
  // “某某与某某互动”面板顶上已经写着了，只有它一条时才留。旧战报里前后各有一个空格，两种都认。
  const told = all.filter((text) => !/^.+与.+互动$/.test(text));
  const lines = told.length ? told : all;
  // 只多一条时直接写出来，“还有 1 条”占的地方一样大。
  return lines.length <= MOST + 1 ? { lines, more: 0 } : { lines: lines.slice(0, MOST), more: lines.length - MOST };
}

/** 这一项做什么，不带“（力量检定）”“（可能检定：力量）”：属性另外写在骰子上面。旧服务器没分开给，从末尾去掉。 */
export const deedOf = (o: Pick<InteractionOptionPreview, "label" | "actionLabel">) => (o.actionLabel ?? o.label).replace(/（([^（）]*检定|可能检定：[^（）]*)）$/, "").replace(/^互动[：\s]/, "");

/** 标记还盖着时可能考的几项，只作说明。能定下来的是空的。 */
export const possibleChecks = (p: InteractionPreview) => (p.undecided ? p.options.flatMap((o) => o.check ?? []) : []);

/** 确认面板里挑好的做法。编号是候选的先后，只对 viewOrder 那一份桌面作数，所以全部候选的编号也记着。旧服务器没有编号，只有文字。 */
export type PickedDeed = { viewOrder: number; label: string; optionId: string | null; optionIds: string[] };

/** 提交时带上挑好的那一项；只有一种做法，或者由正面决定的，不带。 */
export const answerOf = (p: InteractionPreview, picked: InteractionOptionPreview): PickedDeed | null =>
  p.options.length > 1 && !p.undecided
    ? { viewOrder: p.viewOrder, label: picked.label, optionId: picked.optionId ?? null, optionIds: p.options.map((o) => o.optionId ?? "") }
    : null;

/** 提交时桌面已经不是预览的那一份，编号可能指到别的做法，作废；seq 记下提交时在第几步。 */
export const sentDeed = (d: PickedDeed | null, view: Pick<TableView, "viewOrder" | "seq">): (PickedDeed & { seq: number }) | null =>
  d && (d.optionId === null || d.viewOrder === (view.viewOrder ?? view.seq)) ? { ...d, seq: view.seq } : null;

/**
 * 服务器接着问选哪种做法时，照挑好的答哪一项；不能确定是同一批候选就是 null，由玩家自己点。
 * 编号要正好是提交后的那一步、候选一项不差才认；没有编号的旧服务器按文字对，重名的不猜。
 */
export function deedAnswer(d: PickedDeed & { seq: number }, c: ChoiceView, seq: number): string | null {
  if (c.kind !== "interact.choose") return null;
  const options = c.options ?? [];
  if (d.optionId !== null) return seq === d.seq + 1 && options.length === d.optionIds.length && options.every((o, i) => o.id === d.optionIds[i]) ? d.optionId : null;
  const same = options.filter((o) => o.label === d.label);
  return same.length === 1 ? same[0].id : null;
}

/** 成功数的分布，补齐中间没有的点数；太长时后面并成一根。 */
export function successBars(list: { value: number; p: number }[], need: number): { from: number; p: number; more: boolean; pass: boolean }[] {
  const top = Math.max(need, ...list.map((x) => x.value));
  const last = Math.min(top, Math.max(need, 7));
  return Array.from({ length: last + 1 }, (_, n) => ({
    from: n, pass: n >= need, more: n === last && top > last,
    p: list.reduce((sum, x) => sum + (n === last ? (x.value >= n ? x.p : 0) : x.value === n ? x.p : 0), 0),
  }));
}
