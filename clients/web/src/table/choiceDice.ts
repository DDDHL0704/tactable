// 待选说的是哪颗骰、选来做什么。服务器给了字段就照字段；旧存档里停着的待选没有这些字段，才从文字里认。

import type { ChoiceView, DieDef, Roll, RollDie } from "../api/types";
import { zhName } from "./labels";

export type ChoiceOption = NonNullable<ChoiceView["options"]>[number];
type Choice = Pick<ChoiceView, "kind" | "prompt" | "purpose" | "options">;

/** reroll 是挑哪颗、怎么重掷，askReroll 是先问要不要重掷。 */
export type DiceUse = "reroll" | "askReroll" | "setFace" | "defense";

const NTH = /^(?:重掷)?第 (\d+) 颗[，骰]/;

export function diceUse(c: Choice): DiceUse | null {
  if (c.kind === "attack.reroll" || c.kind === "interact.checkRerollDie") return "reroll";
  if (c.kind === "interact.checkStrainReroll") return "askReroll";
  if (c.purpose) return c.purpose;
  const options = c.options ?? [];
  // 选项写明了是哪颗骰、待选却没给用途：挑来做别的事（移骰、去掉重掷的结果），提示里有“重掷”两个字也不算。
  if (options.some((o) => o.dieIndex != null || o.dieId != null)) return null;
  if (c.prompt?.includes("重掷")) return options.some((o) => NTH.test(o.label)) ? "reroll" : "askReroll";
  if (c.prompt?.includes("骰面")) return "setFace";
  if (c.prompt?.includes("防御")) return "defense";
  return null;
}

/** 选项指着已经掷出的第几颗，从 0 数。付款、跳过、结束和还没掷的骰子是 null。 */
export function dieIndexOf(c: Choice, o: ChoiceOption): number | null {
  if (o.dieIndex != null) return o.dieIndex;
  if (o.dieId != null) return null;
  const use = diceUse(c);
  const nth = use === "reroll" || use === "setFace" ? NTH.exec(o.label) : null;
  return nth ? Number(nth[1]) - 1 : null;
}

/** 待选说的是哪一次掷骰。带了编号只认那一张，插进来的攻击不会认错；旧待选没带，算还没打完的那次攻击。 */
export const choiceRoll = (c: Pick<ChoiceView, "rollId">, rolls: Roll[]): Roll | undefined =>
  c.rollId ? rolls.find((r) => r.id === c.rollId) : [...rolls].reverse().find((r) => r.kind === "attack" && !r.applied);

/** 设置骰面的第二步，选项就是骰子的一面，编号是第几面，从 0 数。 */
export function optionDie(c: Choice, o: ChoiceOption, dice: DieDef[]): RollDie | undefined {
  const face = Number(o.id);
  const old = o.dieId == null && o.dieIndex == null ? /^(.+) 第 (\d+) 面（/.exec(o.label) : null;
  const def =
    o.dieId != null
      ? c.purpose === "setFace" ? dice.find((d) => d.id === o.dieId) : undefined
      : old && Number(old[2]) === face + 1 ? dice.find((d) => zhName(d) === old[1] || d.name === old[1]) : undefined;
  return def?.faces[face] && { dieId: def.id, pool: def.pool, face, rerolled: false };
}

/** 还没掷的骰子只画颜色：挑攻击骰，掷骰前移走一颗。 */
export function optionDieKind(c: Choice, o: ChoiceOption, dice: DieDef[]): DieDef | undefined {
  if (o.dieIndex != null) return undefined;
  if (o.dieId != null) return dice.find((d) => d.id === o.dieId);
  if (c.kind === "attack.dice") return dice.find((d) => d.id === o.id);
  return c.prompt?.includes("移除") && NTH.test(o.label) ? dice.find((d) => o.label.endsWith(`，${zhName(d)}`)) : undefined;
}

/** 能直接点着骰子重掷的：第几颗，有哪几种重掷法。说的是别的掷骰时是空的。 */
export function rerollWays(c: ChoiceView | null | undefined, r: Roll): Map<number, ChoiceOption[]> {
  const at = new Map<number, ChoiceOption[]>();
  if (!c || diceUse(c) !== "reroll" || (c.rollId && c.rollId !== r.id)) return at;
  for (const o of c.options ?? []) {
    const i = dieIndexOf(c, o);
    if (i !== null && r.dice[i]) at.set(i, [...(at.get(i) ?? []), o]);
  }
  return at;
}

/**
 * 同一颗骰的几种重掷法，去掉各项开头一样的“第几颗，什么骰”。开头对不上就写全句。
 * 骰子已经选中，直接改骰面的只写改成什么结果，不写是第几面。
 */
function wayText(o: ChoiceOption, ways: ChoiceOption[]): string {
  const plain = ways.find((w) => ways.every((x) => x === w || x.label.startsWith(`${w.label}，`)));
  if (!plain) return o.label;
  if (o === plain) return "直接重掷";
  return o.label.slice(plain.label.length + 1).replace(/改为\S+ 第 \d+ 面（(.+)）$/, "改成 $1");
}

/** 摆出来的几种重掷法。骰子上有两面一样时改成哪一面都是同一个结果，只摆一项。 */
export function wayList(ways: ChoiceOption[]): { id: string; text: string }[] {
  const list = ways.map((o) => ({ id: o.id, text: wayText(o, ways) }));
  return list.filter((x, i) => list.findIndex((y) => y.text === x.text) === i);
}
