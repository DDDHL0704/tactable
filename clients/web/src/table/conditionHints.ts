import type { ConditionDef, ContentPackage, Figure } from "../api/types";
import type { Body } from "./fx";
import type { Mark } from "./moments";

/**
 * 常见状态到点该做的事，只提醒、不改数值，处理交给玩家。
 * 按内容包里状态的编号认（conditions[].id），认不出再按中文名；名字取内容包的；表里没有的状态不提醒。
 * 时机依据规则参考手册第 9 页的状态通则和各状态牌：
 * - action：自己激活里每结算一个行动后；
 * - activationEnd：自己的激活结束时；
 * - attack / defend：宣告攻击、掷骰时，攻击方 / 防御方身上的状态；
 * - afterAttack：自己的攻击结算后；
 * - declare：宣告攻击或移动前（棋子详情里看）。
 */
export type HintMoment = "action" | "activationEnd" | "attack" | "defend" | "afterAttack" | "declare";

const HINTS: Record<string, Partial<Record<HintMoment, string>>> = {
  bleeding: { action: "这个行动结算后受 1 点疲劳（用特殊行动弃置流血的那次不算）" },
  weakened: { attack: "攻击结果 −1 电", defend: "防御结果 −1 抗电", activationEnd: "激活结束，弃置" },
  focused: { attack: "攻击骰池要加 1 颗绿骰", afterAttack: "这次攻击用过了，弃置" },
  hidden: { attack: "攻击结果 +1 电", defend: "来袭攻击的结果 −2 距离", afterAttack: "攻击结算完，弃置" },
  stunned: { attack: "眩晕时不能攻击", declare: "不能攻击，也不能主动离开所在格；花特殊行动弃置" },
};

// 别的内容包可能用别的编号，按中文名再认一次。
const BY_NAME: Record<string, string> = { 眩晕: "stunned", 流血: "bleeding", 虚弱: "weakened", 专注: "focused", 隐匿: "hidden" };

const knownAs = (c: ConditionDef) => (HINTS[c.id] ? c.id : BY_NAME[(c.nameZh ?? c.name).trim()]);

/** 这个状态在棋子脚下画哪一种；别的状态只有小牌，没有。 */
export function bodyOf(c: ConditionDef | undefined): Body | undefined {
  const key = c && knownAs(c);
  return key === "focused" || key === "hidden" ? key : undefined;
}
/** 这枚棋子脚下要画的。 */
export const bodiesOf = (f: Figure, conditions: Map<string, ConditionDef>): Body[] => [
  ...(f.flags.wounded ? (["wounded"] as const) : []),
  ...f.conditions.flatMap((id) => bodyOf(conditions.get(id)) ?? []),
];

/** 这一步得到了哪几种，每种只算头一个：几枚一起得到也只响一声。 */
export function bodiesGained(marks: Mark[], conditions: Map<string, ConditionDef>): { body: Body; delay?: number }[] {
  const all = marks.flatMap((m) => {
    const body = m.fx === "wounded" ? m.fx : m.kind === "gain" ? bodyOf(conditions.get(m.conditionId!)) : undefined;
    return body ? [{ body, delay: m.delay }] : [];
  });
  return all.filter((x, i) => all.findIndex((y) => y.body === x.body) === i);
}

export type ConditionHint = { condition: ConditionDef; text: string };

/** 这个棋子身上、在这个时机该提醒的状态。 */
export function hintsFor(f: Figure | undefined, moment: HintMoment, pkg: ContentPackage): ConditionHint[] {
  if (!f) return [];
  const out: ConditionHint[] = [];
  for (const id of f.conditions) {
    const condition = pkg.conditions.find((c) => c.id === id);
    if (!condition) continue;
    const key = knownAs(condition);
    const text = key ? HINTS[key]?.[moment] : undefined;
    if (text) out.push({ condition, text });
  }
  return out;
}
