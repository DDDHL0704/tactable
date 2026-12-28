// 待选和选目标的按钮上写什么、画哪张牌。

import type { CardDef, UnitDef } from "../api/types";

/**
 * 选项没带牌的实例时按编号找牌面：选附属牌（比如变形者换形态牌）的编号直接是牌定义，
 * 选带哪组盟友的编号是单位（unit:编号），画它的部署卡，多强、多少费用都在牌上。
 */
export function optionFace(id: string, cards: CardDef[], units: Map<string, UnitDef>): CardDef | undefined {
  const cardId = units.get(id.replace(/^unit:/, ""))?.cardId ?? id;
  return cards.find((c) => c.id === cardId);
}

/**
 * 带估算的选项拆成两截：前面是花费，后面是得到什么。触屏第一下只摆出估算（armed），前面那截换成“再点确认”。
 * 两截分开画，前面那截宽度固定，换字时按钮不变宽，第二下还点在原处。
 */
export function optionParts(label: string, armed: boolean): [lead: string, gain: string] {
  const [, lead = "", gain = label] = /^(花 \d+ 点：)([\s\S]+)$/.exec(label) ?? [];
  return [armed ? "再点确认" : lead, gain];
}

/** “结束花费”时手里还有没花的涌动，就写明会放弃几点；剩几点服务器写在待选的提示里。 */
export function optionLabel(label: string, prompt: string | null | undefined): string {
  const left = label === "结束花费" ? Number(/^剩余 (\d+) 点涌动/.exec(prompt ?? "")?.[1] ?? 0) : 0;
  return left > 0 ? `放弃剩余 ${left} 点` : label;
}

/** 重名的几项（三个“终端”）光看名字分不清：只给重名的补上行列，写法和日志一样（审计 TAU-068）。 */
export function placed<T extends { label: string; at: { x: number; y: number } | null }>(items: T[]): T[] {
  return items.map((n) => (n.at && items.some((m) => m !== n && m.label === n.label) ? { ...n, label: `${n.label}（第 ${n.at.y + 1} 行第 ${n.at.x + 1} 列）` } : n));
}

/** 花涌动的预览只留结果。掷出几点、抵掉几点、还剩几点，过程面板同一行已经写着。 */
export const surgeResult = (preview: string): string =>
  preview.split("。").filter((s) => s && !/^涌动 \d+，抵消 /.test(s)).join("。").replace(/^命中，/, "");
