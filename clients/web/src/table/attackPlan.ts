// 攻击确认面板要摆的数据：谁打谁、骰子从哪来、伤害分布怎么画。命中率和期望都用服务器给的，这里不推算规则。

import type { AttackPreview, AttackTarget, ConditionDef, ContentPackage, Figure, Owner, Roll, SourcedDie, SourcedModifier, TableView, TokenDef, UnitDef } from "../api/types";
import { faceOf, figureFace, maxHealth, maxStrain } from "./activation";
import { sayFigure, tokenLook, tokenName, zhName } from "./labels";
import { nextTo, objectHost, objectParts, type DoorObject } from "./objects";
import { heldWeapons } from "./weapons";

type Cell = { x: number; y: number };

/** 桌面上找人、找物件要用的几张表，由 Table 备好传进来。 */
export type Lookup = {
  view: TableView;
  pkg: ContentPackage;
  units: Map<string, UnitDef>;
  tokenDefs: Map<string, TokenDef>;
  doors: DoorObject[];
};

/** 面板上的一方。end 是这一下打满了会怎样：没负伤的英雄是负伤，别的棋子是击败，门和物件是摧毁。 */
export type Combatant = {
  name: string;
  seat: Owner | null;
  image: string | null;
  color: string | null;
  left: number;
  max: number;
  /** 受了几点疲劳、耐力多少；没有耐力的单位没有。 */
  strain?: { now: number; max: number };
  conditions: ConditionDef[];
  end: "负伤" | "击败" | "摧毁";
};

const remaining = (max: number, damage: number | null | undefined) => ({ left: Math.max(0, max - (damage ?? 0)), max });

function figureSide(f: Figure, { view, pkg, units }: Lookup): Combatant {
  const unit = units.get(f.unitDefId);
  const endurance = maxStrain(f, faceOf(unit, f));
  const hero = Boolean(view.groups.find((g) => g.id === f.groupId)?.heroId);
  return {
    name: sayFigure(f, units, view),
    seat: f.owner,
    image: unit?.image ?? null,
    color: null,
    ...remaining(maxHealth(f, faceOf(unit, f)), f.damage),
    ...(endurance !== null && { strain: { now: f.strain, max: endurance } }),
    conditions: f.conditions.flatMap((id) => pkg.conditions.filter((c) => c.id === id)),
    end: hero && !f.flags.wounded ? "负伤" : "击败",
  };
}

/** 攻击目标是谁；目标已经不在桌上时是 null，面板跟着收起。gone 为真时刚被打倒的棋子也算（战斗过程要接着画它）。 */
export function combatant(target: AttackTarget, look: Lookup, gone = false): Combatant | null {
  if (target.kind === "figure") {
    const f = look.view.figures.find((x) => x.id === target.id);
    return f && (gone || (!f.defeated && f.x !== null)) ? figureSide(f, look) : null;
  }
  if (target.kind === "token") {
    const t = look.view.tokens.find((x) => x.id === target.id);
    if (t?.health == null) return null;
    const def = t.defId ? look.tokenDefs.get(t.defId) : undefined;
    const face = tokenLook(t, def);
    return { name: tokenName(t, def), seat: t.owner, image: face.image ?? null, color: face.color, ...remaining(t.health, t.damage), conditions: [], end: "摧毁" };
  }
  const d = look.doors.find((x) => x.id === target.id);
  if (d?.health == null) return null;
  return { name: d.name ?? "门", seat: null, image: null, color: null, ...remaining(d.health, d.damage), conditions: [], end: "摧毁" };
}

/** 桌上找不到、或者自己看不见的那一方，只有名字。 */
export const nobody = (name: string, seat: Combatant["seat"]): Combatant => ({ name, seat, image: null, color: null, left: 0, max: 0, conditions: [], end: "击败" });

/** 掷骰的一方；看不见的（暗面）只写座位颜色。 */
export const roller = (r: Pick<Roll, "attackerFigureId" | "seat">, look: Lookup) =>
  (r.attackerFigureId ? combatant({ kind: "figure", id: r.attackerFigureId }, look, true) : null) ?? nobody("对方", r.seat);

/** 检定对着谁：门、标记物有没有生命都算，不画生命。 */
export function checkTarget(target: AttackTarget, look: Lookup): Combatant | null {
  if (target.kind === "figure") return combatant(target, look, true);
  const plain = { left: 0, max: 0, conditions: [], end: "摧毁" as const };
  const t = target.kind === "token" ? look.view.tokens.find((x) => x.id === target.id) : undefined;
  if (t) {
    const def = t.defId ? look.tokenDefs.get(t.defId) : undefined;
    const face = tokenLook(t, def);
    return { name: tokenName(t, def), seat: t.owner, image: face.image ?? null, color: face.color, ...plain };
  }
  const d = look.doors.find((x) => x.id === target.id);
  return d ? { name: d.name ?? "门", seat: null, image: null, color: null, ...plain } : null;
}

/** 大型棋子和多格物件要定瞄准哪一格：给出它占的格。只占一格的、门都不用选，是空的。 */
export function aimCells(target: AttackTarget, view: TableView): Cell[] {
  if (target.kind === "figure") {
    const f = view.figures.find((x) => x.id === target.id);
    if (!f || f.x === null || f.y === null || f.w * f.h < 2) return [];
    return Array.from({ length: f.w * f.h }, (_, i) => ({ x: f.x! + (i % f.w), y: f.y! + Math.floor(i / f.w) }));
  }
  if (target.kind !== "token") return [];
  const t = view.tokens.find((x) => x.id === target.id);
  const parts = t ? objectParts(view.tokens, objectHost(view.tokens, t)) : [];
  return parts.length < 2 ? [] : parts.map(({ x, y }) => ({ x, y }));
}

export const cellKey = (c: Cell) => `${c.x},${c.y}`;

/**
 * 默认瞄准哪一格：看得见的里面最近的，远程少一格距离就好打一格。几格一样近时用玩家点中的那一格。
 * 还没量出来、或者一格都看不见，就按点中的那一格，能不能打由服务器说。
 */
export function nearestCell(cells: Cell[], measured: Map<string, { distance: number | null; los: boolean }>, clicked?: Cell): Cell | undefined {
  const seen = cells.flatMap((c) => {
    const m = measured.get(cellKey(c));
    return m?.los && m.distance !== null ? [{ c, d: m.distance }] : [];
  });
  if (!seen.length) return clicked ?? cells[0];
  const near = Math.min(...seen.map((s) => s.d));
  const best = seen.filter((s) => s.d === near).map((s) => s.c);
  return best.find((c) => c.x === clicked?.x && c.y === clicked?.y) ?? best[0];
}

/**
 * 服务器还没给预览时先摆什么：只有单位和武器上印着的骰子，不算命中和期望。
 * 手动掷骰（出手的不是正在行动的棋子）交的也是这一份。
 */
export function printedDice(attacker: Figure, target: AttackTarget, weaponId: string | null, { view, pkg, units }: Lookup) {
  const hand = heldWeapons(attacker, view, pkg);
  const used = hand.find((w) => w.id === weaponId) ?? hand[0];
  const attack = (used ?? figureFace(units.get(attacker.unitDefId), attacker, view, pkg))?.attack;
  const foe = target.kind === "figure" ? view.figures.find((f) => f.id === target.id) : undefined;
  return {
    weaponCardId: used?.id,
    type: attack?.type ?? ("ranged" as const),
    diceChoice: attack?.diceChoice ?? null,
    attack: attack?.dice ?? [],
    // 标记物和门没有防御骰，任务规则给的防御由玩家自己加骰或改修正。
    defense: foe ? (faceOf(units.get(foe.unitDefId), foe)?.defense ?? []) : [],
  };
}

/** 骰池算出来了没有。能打但算不出概率时（开火后局面会变），服务器给的骰池是空的。 */
const pooled = (p: AttackPreview) => !p.needsDiceChoice && (p.odds !== null || p.attackDice.length > 0);

/** 对方掷哪几颗防御骰。骰池还没算出来时照牌面印的摆，别写成没有防御骰。 */
export const defenseIds = (preview: AttackPreview | null, printed: Pick<UnitDef, "defense"> | null): string[] =>
  preview && pooled(preview) ? preview.defenseDice.map((d) => d.dieId) : (printed?.defense ?? []);

/** 不用自己挑时掷哪几颗攻击骰，同上。 */
export const attackIds = (preview: AttackPreview | null, printed: { attack: string[] } | null): string[] =>
  preview && pooled(preview) ? preview.attackDice.map((d) => d.dieId) : (printed?.attack ?? []);

/** 打不了的时候服务器只说原因，别的都是空的，武器还固定写“近战”：不能照着摆，当作没有预览，只用那句原因。 */
export const spelled = (p: AttackPreview | null): AttackPreview | null => (p && (p.canSubmit || p.needsDiceChoice || p.attackDice.length > 0) ? p : null);

/** 自己挑骰子的规则：挑几颗、每种最多几颗、同一颜色最多几颗。 */
export type DiceRule = NonNullable<UnitDef["attack"]["diceChoice"]>;

/**
 * 这一下按什么规则挑骰子，不用挑就是 null。first 是没带骰子时问来的预览，听它的：效果会临时换规则，也会换成固定的骰子。
 * 还没问到、问不到，或者这样打不了时，先按单位和武器上印的摆。
 */
export const diceRule = (first: AttackPreview | null, printed: DiceRule | null): DiceRule | null =>
  first?.needsDiceChoice ?? (first?.canSubmit ? null : printed);

/** 挑过的里面照这份规则还留得下的。预览回来之前先按印的挑了几颗，服务器给的上限可能更紧。 */
export const keptPicks = (picked: string[], rule: DiceRule, pkg: Pick<ContentPackage, "dice">): string[] =>
  picked.reduce<string[]>((kept, id) => (canPickDie(id, kept, rule, pkg) ? [...kept, id] : kept), []);

/** 挑骰子时这一种还能不能再加一颗：总数、每种骰的上限、同一颜色的上限都算上。规则里没有的那种不能挑。 */
export function canPickDie(id: string, picked: string[], rule: DiceRule, pkg: Pick<ContentPackage, "dice">): boolean {
  if (picked.length >= rule.count) return false;
  if (picked.filter((x) => x === id).length >= (rule.limits[id] ?? 0)) return false;
  const color = (x: string) => pkg.dice.find((d) => d.id === x)?.color.toLowerCase();
  return rule.maxPerColor == null || picked.filter((x) => color(x) === color(id)).length < rule.maxPerColor;
}

/** 概率写成百分数。四舍五入到 0 或 100 的不照写，免得把“差一点”看成“一定”。 */
export function percent(p: number): string {
  if (p >= 1 - 1e-9) return "100%";
  if (p <= 1e-9) return "0%";
  const n = Math.round(p * 100);
  return n < 1 ? "不到 1%" : `${Math.min(n, 99)}%`;
}

/** 平均数写一位小数，正好是整数就不带小数点。 */
export const mean = (n: number) => n.toFixed(1).replace(/\.0$/, "");

/** 伤害分布的一根柱子。from 到更大的都并进来时 more 为真；kills 是打到这么多目标就倒下。 */
export type DamageBar = { from: number; more: boolean; p: number; kills: boolean };

/** 一张图排几根，手机上也认得出每一根是几点。 */
const BARS = 16;

/**
 * 伤害分布画成柱子：0 点起一格一根，中间掷不出来的也留位置。排不下时只并打过头的：
 * 刚好打倒目标的那一格和更低的始终各占一根，目标生命特别多时宁可多排几根。
 */
export function damageBars(damage: { value: number; p: number }[], left: number | null): DamageBar[] {
  const real = damage.filter((d) => d.p > 1e-9);
  const top = Math.max(0, ...real.map((d) => d.value));
  const last = Math.min(top, Math.max(BARS - 1, (left ?? 0) + 1));
  return Array.from({ length: last + 1 }, (_, from) => {
    const more = from === last && top > last;
    const p = real.filter((d) => (more ? d.value >= from : d.value === from)).reduce((n, d) => n + d.p, 0);
    return { from, more, p, kills: left !== null && left > 0 && from >= left };
  });
}

/** 打完平均还剩多少生命：打过头的不算成负数。 */
export const leftAfter = (damage: { value: number; p: number }[], left: number) => damage.reduce((n, d) => n + d.p * Math.max(0, left - d.value), 0);

export const FIELD: Record<SourcedModifier["field"], string> = { damage: "伤害", surge: "电", accuracy: "距离", pierce: "穿透", block: "格挡", evade: "抗电", dodge: "大防御" };
const DEFENSE = new Set<SourcedModifier["field"]>(["block", "evade", "dodge"]);

export function modifierText(m: Pick<SourcedModifier, "field" | "amount">): string {
  if (m.field === "dodge") return m.amount > 0 ? "大防御" : "去掉大防御";
  if (m.field === "pierce" && m.amount > 0) return `穿透 ${m.amount}`;
  return `${m.amount > 0 ? "+" : "−"}${Math.abs(m.amount)} ${FIELD[m.field]}`;
}

/**
 * 骰子和固定加成里要写明来源的：dieId 有值是多给的骰子（count 颗），没有就是一项加成。单位和武器自带的骰子不列。
 * gone 是被拿掉、这次不掷的骰子，不知道是谁拿的时 text 是空的。
 */
export type Extra = { key: string; dieId?: string; count: number; text: string; gone?: boolean };

/** 固定加的一条格挡：几点、从哪来；figures 是给出它的棋子，指着时地图上亮起来。 */
export type BlockPart = { amount: number; text: string; figures: string[] };

/**
 * 物件的固定格挡服务器合成一条，照内容包拆成自带的和挨着的守卫给的。
 * 只有开场就摆着的物件拆得开（剧本后来放的，内容包不发给玩家）；拆出来和服务器的数对不上就不拆。
 */
function objectBlock(amount: number, target: AttackTarget, { view, pkg, units }: Pick<Lookup, "view" | "pkg" | "units">): BlockPart[] | null {
  const host = target.kind === "token" ? view.tokens.find((t) => t.id === target.id) : undefined;
  const rule = host && pkg.scenarios.find((s) => s.id === view.scenarioId)?.tokens?.find((t) => t.defId === host.defId && t.x === host.x && t.y === host.y)?.attackable?.defense;
  if (!rule) return null;
  const [own, bonus] = [rule.block ?? 0, rule.adjacentBlock];
  const both = pkg.settings?.geometry?.diagonal === "bothRoutes";
  const beside = (f: Figure) => {
    const cells = Array.from({ length: f.w * f.h }, (_, i) => ({ x: f.x! + (i % f.w), y: f.y! + Math.floor(i / f.w) }));
    return objectParts(view.tokens, host).some((c) => {
      if (cells.some((p) => p.x === c.x && p.y === c.y)) return bonus?.includeSameSpace;
      return cells.some((p) => nextTo(view.map, c, p, both));
    });
  };
  const guards = bonus ? view.figures.filter((f) => f.owner === bonus.seat && f.x !== null && !f.defeated && !f.flags.withdrawn && beside(f)) : [];
  const extra = (bonus?.block ?? 0) * (bonus?.perFigure ? guards.length : Math.min(1, guards.length));
  if (own + extra !== amount) return null;
  return [
    ...(own ? [{ amount: own, text: "自带", figures: [] }] : []),
    ...(extra ? [{ amount: extra, text: `${guards.map((f) => sayFigure(f, units, view)).join("、")} 挨着`, figures: guards.map((f) => f.id) }] : []),
  ];
}

/** 服务器给目标自己那条固定格挡写的来源。别的加成有自己的名字，数目碰巧一样也不拆。 */
const OWN_BLOCK = "目标防御";
/** 固定加的格挡一条一条说从哪来。 */
export const blockParts = (mods: { field: string; amount: number; source?: string | null }[], target: AttackTarget | null | undefined, look: Pick<Lookup, "view" | "pkg" | "units">): BlockPart[] =>
  mods.flatMap((m) => (m.field !== "block" || !m.amount ? [] : ((target && m.source === OWN_BLOCK && objectBlock(m.amount, target, look)) || [{ amount: m.amount, text: m.source ?? "加成", figures: [] }])));

/** 同一种骰子、同一个来源的并成一项。 */
function bySource(dice: SourcedDie[], gone = false): Extra[] {
  const out = new Map<string, Extra>();
  for (const d of dice) {
    const key = `${gone ? "-" : ""}${d.dieId}|${d.source ?? ""}`;
    out.set(key, { key, dieId: d.dieId, count: (out.get(key)?.count ?? 0) + 1, text: d.source ?? "", ...(gone && { gone }) });
  }
  return [...out.values()];
}

/** 这一方被拿掉的骰子。确认面板给预览，战斗过程给逐步明细，字段一样。 */
export const removedDice = (side: "attack" | "defense", from: Pick<AttackPreview, "removedAttackDice" | "removedDefenseDice">): Extra[] =>
  bySource((side === "attack" ? from.removedAttackDice : from.removedDefenseDice) ?? [], true);

export function extras(side: "attack" | "defense", preview: Pick<AttackPreview, "attackDice" | "defenseDice" | "removedAttackDice" | "removedDefenseDice" | "modifiers">, blocks?: BlockPart[]): Extra[] {
  const mine = side === "attack" ? preview.attackDice : preview.defenseDice;
  return [
    ...bySource(mine.filter((d) => d.source)),
    ...removedDice(side, preview),
    ...preview.modifiers.flatMap((m, i) =>
      m.amount === 0 || DEFENSE.has(m.field) !== (side === "defense") || (blocks && m.field === "block") ? [] : [{ key: `m${i}`, count: 1, text: [modifierText(m), m.source].filter(Boolean).join("，") }]),
    ...(blocks ?? []).map((b, i) => ({ key: `b${i}`, count: 1, text: `${modifierText({ field: "block", amount: b.amount })}，${b.text}` })),
  ];
}

/** 电能不能让伤害变多：能的话要写一句，不然掷出的减去挡掉的，和右边的期望对不上。 */
export const surgeHurts = (surges: AttackPreview["surges"], mean: number) => mean > 1e-9 && surges.some((s) => /^\+\d+ ?伤害|穿透/.test(unquoted(s.label)));

/** 命中那一行怎么写。近战没有门槛就不提距离；要掷出的和相距的不一样（效果提高了门槛）时两个都写。 */
export function hitText(p: Pick<AttackPreview, "weapon" | "distance" | "requiredAccuracy" | "odds">): string {
  const near = p.weapon.type === "melee" ? "近战" : p.distance === null ? "" : `相距 ${p.distance} 格`;
  if (p.requiredAccuracy === null) return near === "近战" ? "近战，不用比距离" : near;
  const need = p.weapon.type === "melee" || p.requiredAccuracy !== p.distance ? `要掷出距离 ${p.requiredAccuracy}` : "";
  return [near, need, p.odds ? `平均掷出${need ? "" : "距离"} ${mean(p.odds.accuracyMean)}` : ""].filter(Boolean).join("，");
}

/** 确认时键上面那一句：隔多远，够不够得着。大防御能把打得着的也挡空，不算在“够得着”里。 */
export function reachText(p: Pick<AttackPreview, "weapon" | "distance" | "requiredAccuracy" | "odds">): string {
  const melee = p.weapon.type === "melee";
  const far = melee ? "近战" : p.distance === null ? "" : `相距 ${p.distance} 格`;
  if (p.requiredAccuracy === null) return far;
  const need = melee || p.requiredAccuracy !== p.distance ? `要掷出距离 ${p.requiredAccuracy}` : "";
  const open = p.odds ? 1 - p.odds.fullDodge : 0;
  const reach = p.odds && open > 1e-9 ? p.odds.hit / open : null;
  return [far, need, reach === null ? "" : reach >= 1 - 1e-6 ? "够得着" : reach <= 1e-6 ? "够不着" : "不一定够得着"].filter(Boolean).join("，");
}

/** 命中率那一格：一定中、一定不中用字，其余写百分数。 */
export const hitOdds = (hit: number) => (hit >= 1 - 1e-9 ? "必中" : hit <= 1e-9 ? "打不中" : percent(hit));

/** 骰子的短名：内容包里叫“蓝骰”，方块里只写“蓝”。 */
export const dieShort = (def: { name: string; nameZh?: string | null } | undefined) => (def ? zhName(def).replace(/骰$/, "") || zhName(def) : "?");

/** 服务器的规则文字给关键字套了【】，面板里旁边就有图标，不用再套。 */
export const unquoted = (text: string) => text.replace(/[【】]/g, "");

/** 开火后还要选一项的能力，说清上面的数字是按哪一项算的。对方有哪些选项不公开时，只提醒数字会变。mine 是出手的一方。 */
export const assumedText = (assumed: AttackPreview["assumed"], mine: Combatant["seat"]): string =>
  (assumed ?? [])
    .map((a) => `「${a.source}」${a.seat === mine ? "开火后再选" : "由对方选"}${a.option ? `，先按“${unquoted(a.option)}”算` : "，数字可能会变"}`)
    .join("；");

/** 没算进预览的那几句。前面已经写了“没算进去”，服务器句子开头的“未计入”、末尾的“概率未计入”就不重复。 */
export const uncounted = (notes: string[]) => notes.map((n) => n.replace(/^未计入/, "").replace(/(，概率未计入)?。$/, "")).join("；");
