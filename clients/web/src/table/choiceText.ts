// 待选和选目标的按钮上写什么、画哪张牌。

import type { AttackTarget, CardDef, MapDef, UnitDef } from "../api/types";
import type { ChoiceOption } from "./choiceDice";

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
 * 两截分开画，前面那截宽度固定，换字时按钮不变宽，第二下还点在原处。旧待选没分开给，从文字里拆。
 */
export function optionParts(o: Pick<ChoiceOption, "label" | "surgeCost" | "surgeLabel">, armed: boolean): [lead: string, gain: string] {
  const [lead = "", gain = o.label] = o.surgeLabel ? [`花 ${o.surgeCost} 点：`, o.surgeLabel] : (/^(花 \d+ 点：)([\s\S]+)$/.exec(o.label)?.slice(1) ?? []);
  return [armed ? "再点确认" : lead, gain];
}

/** 花电待选里这一项要几点，0 是免费的；结束花费是 null。旧待选没给费用，从“花 N 点：”里认。 */
export function surgeCostOf(o: Pick<ChoiceOption, "id" | "label" | "surgeCost">): number | null {
  if (o.id === SURGE_END) return null;
  const old = /^花 (\d+) 点：/.exec(o.label);
  return o.surgeCost ?? (old ? Number(old[1]) : null);
}
export const SURGE_END = "finish";

/** 结束花费时写明会放弃几点。left 是这张骰卡还剩的电，没有骰卡明细时照服务器的原话。 */
export const surgeEnd = (label: string, left: number | null | undefined): string => (left ? `放弃剩余 ${left} 点` : label);

/**
 * 攻击里问要不要用能力时，先说清用得上用不上：照现在的骰面最多打几点，会波及谁。
 * 几项说的一样就只写一句；不一样的（几个能力一起问）各写各的，前面带上是哪一项。
 */
export function attackHints(options: ChoiceOption[], nameOf: (t: AttackTarget) => string | null): string[] {
  const names = (list: AttackTarget[]) => list.map((t) => nameOf(t) ?? "目标").join("、");
  const lines = options.flatMap((o) => {
    const text = [
      o.maxDamage != null && (o.maxDamage ? `照现在的骰面，花完电最多造成 ${o.maxDamage} 点伤害` : "照现在的骰面，花完电也打不出伤害"),
      o.blastTargets && (o.blastTargets.length ? `爆炸会波及${names(o.blastTargets)}` : "爆炸波及不到别人"),
      o.cleaveTargets && (o.cleaveTargets.length ? `能顺劈到${names(o.cleaveTargets)}` : "没有能顺劈到的"),
    ].filter(Boolean).join("；");
    return text ? [{ text, label: o.label }] : [];
  });
  return new Set(lines.map((l) => l.text)).size > 1 ? lines.map((l) => `${l.label}：${l.text}`) : lines.slice(0, 1).map((l) => l.text);
}

/** 重名的几项（三个“终端”）光看名字分不清：只给重名的补上行列，写法和日志一样（审计 TAU-068）。 */
export function placed<T extends { label: string; at: { x: number; y: number } | null }>(items: T[]): T[] {
  return items.map((n) => (n.at && items.some((m) => m !== n && m.label === n.label) ? { ...n, label: `${n.label}（第 ${n.at.y + 1} 行第 ${n.at.x + 1} 列）` } : n));
}

/** 花电的预览只留结果。掷出几点、抵掉几点、还剩几点，过程面板同一行已经写着。没打完的旧局里还写作“涌动”。 */
export const surgeResult = (preview: string): string =>
  preview.split("。").filter((s) => s && !/^(?:涌动|电) \d+，抵消 /.test(s)).join("。").replace(/^命中，/, "");

/** 区域互动的一项：几点移动没写进名字的补上，0 点写明不花。服务器没给费用的照原文，不当成免费。 */
export function regionLabel(o: Pick<ChoiceOption, "label" | "region">): string {
  const { actionLabel: name, movementPointCost: cost } = o.region ?? {};
  if (!name || cost == null || /\d+ ?点?移动|不花/.test(o.label)) return o.label;
  const rest = o.label.startsWith(name) ? o.label.slice(name.length) : "";
  return `${name}（${cost > 0 ? `${cost} 移动点` : "不花移动点"}）${rest}`;
}

const TILE = "tile:";
type Region = { id: string; cells: [number, number][] };
/**
 * 待选项对应的地图板块格子，不是板块就是空的。
 * #1018 的选项编号就是地图 tileCells 的键；#1019 写成 "tile:编号"，编号先按剧本区域找（服务器同名时只用剧本的），再找 tileCells。
 */
export function tileCellsOf(optionId: string, map: MapDef, regions: Region[]): [number, number][] {
  const id = optionId.startsWith(TILE) ? optionId.slice(TILE.length) : optionId;
  return (id !== optionId && regions.find((r) => r.id === id)?.cells) || (map.tileCells?.[id] ?? []);
}
/** 底图板块的按钮只写板块名，不带行列；剧本自己起了名字的区域不算，照服务器写的。 */
export function tileName(optionId: string, map: MapDef, regions: Region[]): string | null {
  const id = optionId.startsWith(TILE) ? optionId.slice(TILE.length) : optionId;
  return map.tileCells?.[id] && !(id !== optionId && regions.some((r) => r.id === id)) ? id : null;
}
