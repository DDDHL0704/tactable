// 待选说的是哪颗骰、选来做什么。服务器给了字段就照字段；旧存档里停着的待选没有这些字段，才从文字里认。

import type { ChoiceView, DieDef, Roll, RollDie } from "../api/types";
import { faceText } from "./DicePanel";
import { zhName } from "./labels";

export type ChoiceOption = NonNullable<ChoiceView["options"]>[number];
type Choice = Pick<ChoiceView, "kind" | "prompt" | "purpose" | "options">;

/** reroll 是挑哪颗、怎么重掷，askReroll 是先问要不要重掷。removeDie、replaceFrom、replaceTo 是掷骰前移走一颗、换掉哪颗、换成什么。 */
export type DiceUse = "askReroll" | NonNullable<ChoiceView["purpose"]>;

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

/** 攻击确认面板里挑好的骰子。seq 是问到它们时桌面该在第几步，next 是下一问该是第几颗，从 1 数。 */
export type PickedDice = { seq: number; next: number; dice: string[] };
const ASKED = /^第(\d+)\/\d+颗/;

/** 问第几颗就答挑好的第几颗。不是这次攻击、中间隔了一问（同一席在别处答过）、认不出第几颗的是 null，由玩家自己点。 */
export function pickedDie(picked: PickedDice | null, c: Choice, seq: number): string | null {
  if (picked?.seq !== seq || Number(ASKED.exec(c.prompt ?? "")?.[1]) !== picked.next) return null;
  return c.options?.find((o) => o.id === picked.dice[picked.next - 1])?.id ?? null;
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

/** 设置骰面的第二步，选项就是骰子的一面。旧待选没写第几面，编号就是，从 0 数。 */
export function optionDie(c: Choice, o: ChoiceOption, dice: DieDef[]): RollDie | undefined {
  const face = o.face ?? Number(o.id);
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
 * 同一颗骰的几种重掷法。骰子已经选中，不写是第几颗；直接改骰面的只写改成什么结果，不写是第几面。
 * 旧待选没写换成哪种骰、改成哪一面，从文字里拆：去掉各项开头一样的“第几颗，什么骰”，开头对不上就写全句。
 */
function wayText(o: ChoiceOption, ways: ChoiceOption[], dice: DieDef[]): string {
  const def = dice.find((d) => d.id === o.dieId);
  // 横置的是哪张牌没有单独的字段，牌名还从文字里取，取不到就只写结果。
  if (def && o.face != null) return `${/横置「[^」]+」/.exec(o.label)?.[0] ?? ""}改成 ${faceText(def.faces[o.face])}`;
  if (def) return `换成${zhName(def)}重掷`;
  if (ways.some((w) => w.dieId != null)) return "直接重掷";
  const plain = ways.find((w) => ways.every((x) => x === w || x.label.startsWith(`${w.label}，`)));
  if (!plain) return o.label;
  if (o === plain) return "直接重掷";
  return o.label.slice(plain.label.length + 1).replace(/改为\S+ 第 \d+ 面（(.+)）$/, "改成 $1");
}

/** 摆出来的几种重掷法。骰子上有两面一样时改成哪一面都是同一个结果，只摆一项。 */
export function wayList(ways: ChoiceOption[], dice: DieDef[]): { id: string; text: string }[] {
  const list = ways.map((o) => ({ id: o.id, text: wayText(o, ways, dice) }));
  return list.filter((x, i) => list.findIndex((y) => y.text === x.text) === i);
}
