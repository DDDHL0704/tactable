// 战役里改装牌装在哪件武器上：按存档里的持有编号配对（改装的 attachedToOwnedCardId 对武器的 ownedCardId），
// 不按牌名和房间里的牌编号，带两把同名武器也分得清。只在同一区里找，被弃掉、挪走的不算。

import type { CardDef, CardInstance, ContentPackage, Figure, Roll, SurgeOption, TableView, UnitDef, Zone } from "../api/types";
import { surgeText, zhName } from "./labels";
import { roundTurned } from "./logKind";

/** 英雄手上一件能用的武器。id 是房间里的牌编号，name 带上装着的改装。 */
export type HeldWeapon = { id: string; name: string; attack: UnitDef["attack"]; surges: SurgeOption[] };

/** 棋子现在这一面的数据。手上有能用的武器时带 weapons，攻击骰和电以它为准，不看单位自己的那份。 */
export type Face = UnitDef & { weapons?: HeldWeapon[] };

/**
 * 英雄现在能用哪几件武器：自己公开区里正面朝上、没停用的武器牌，和服务器宣告攻击时的口径一样（横置的也能用）。
 * 不是战役英雄的棋子没有自己的牌区，总是空的。
 */
export function heldWeapons(f: Figure, view: TableView, pkg: ContentPackage): HeldWeapon[] {
  const heroId = view.groups.find((g) => g.id === f.groupId)?.heroId;
  const zone = heroId ? view.zones.find((z) => z.id === `${f.owner}-hero-${heroId}` && !z.disabled) : undefined;
  return (zone?.cards ?? []).flatMap((c) => {
    const def = c.faceUp && !c.disabled && c.ownedCardId ? pkg.cards.find((d) => d.id === c.defId) : undefined;
    if (!def?.weapon) return [];
    // 武器的电多半只有数值，这里就写成字：后面画的地方不用再查状态名。
    const surges = (def.weapon.surges ?? []).map((s) => (s.textZh?.trim() || s.text ? s : { ...s, textZh: surgeText(s, pkg.conditions) }));
    return [{ id: c.id, name: weaponLabel(zhName(def), view.zones, pkg.cards, c.id), attack: def.weapon.attack, surges }];
  });
}

/** 剧情收走装备时这名英雄怎么徒手打：骰子和电照场景写的，没写就是 undefined。只在手上没有能用的武器时问。 */
export function unarmedAttack(f: Figure, view: TableView, pkg: ContentPackage): Pick<UnitDef, "attack" | "surges"> | undefined {
  if (!view.groups.find((g) => g.id === f.groupId)?.heroId) return undefined;
  const rules = pkg.scenarios.find((s) => s.id === view.scenarioId)?.attackOverrides ?? [];
  // 和服务器一样，命中几条时最后一条说了算；它不是徒手的就不归这里管。
  const rule = rules
    .filter((r) => r.unitDefId === f.unitDefId && (!r.seat || r.seat === f.owner))
    .filter((r) => !r.tracker || view.trackers.some((t) => t.id === r.tracker!.id && t.owner === null && t.value === r.tracker!.value))
    .at(-1);
  return rule?.unarmed ? { attack: rule.attack, surges: rule.surges ?? [] } : undefined;
}

/**
 * 这一面能花的电，按来源分组，没有电的组不列。用武器攻击时服务器只认那件武器的电，单位自己的只在没有武器时用。
 * 有两件以上武器才写武器名（from）。usedId 是这次攻击用的武器牌，还在手上就只列它的。
 */
export function surgeSets(face: Face, usedId?: string | null): { id: string; from?: string; surges: SurgeOption[] }[] {
  const all = face.weapons ?? [];
  const used = all.filter((w) => w.id === usedId);
  const weapons = used.length > 0 ? used : all;
  const sets = weapons.length
    ? weapons.map((w) => ({ id: w.id, from: weapons.length > 1 ? w.name : undefined, surges: w.surges }))
    : [{ id: face.id, surges: face.surges ?? [] }];
  return sets.filter((x) => x.surges.length > 0);
}

/**
 * 这次攻击用的什么：武器牌的名字，加上近战还是远程。没用武器牌（单位自带的攻击、旧记录）时 name 是 null。
 * 近战远程先看这次掷骰记下的，旧记录没有就看用的武器、再看攻击方这一面。
 */
export function attackWith(r: Roll, view: TableView, pkg: ContentPackage, face?: UnitDef): { name: string | null; kind: "近战" | "远程" | null } {
  const card = r.weaponCardId ? view.zones.flatMap((z) => z.cards).find((c) => c.id === r.weaponCardId) : undefined;
  const def = card?.defId ? pkg.cards.find((d) => d.id === card.defId) : undefined;
  const type = r.measure ? (r.measure.ranged ? "ranged" : "melee") : (def?.weapon?.attack.type ?? face?.attack.type);
  return { name: def ? zhName(def) : null, kind: type ? (type === "melee" ? "近战" : "远程") : null };
}

/** 正在行动的那枚这次最近一枪用的武器牌，两席都看得到；之后别人掷过骰、换过轮就不算。 */
export function weaponInUse(view: TableView): string | null {
  const r = view.rolls.at(-1);
  return r?.kind === "attack" && r.weaponCardId && r.attackerFigureId === view.activation?.figureId && !roundTurned(r, view.log) ? r.weaponCardId : null;
}

/** 选武器时按钮上的字：武器名后面带上它装着的改装，没装就只有武器名。weaponCardId 是房间里的武器牌编号。 */
export function weaponLabel(label: string, zones: Zone[], cards: CardDef[], weaponCardId: string): string {
  const row = zones.find((z) => z.cards.some((c) => c.id === weaponCardId))?.cards ?? [];
  const owned = row.find((c) => c.id === weaponCardId)?.ownedCardId;
  if (!owned) return label;
  const mods = row.filter((c) => c.attachedToOwnedCardId === owned).flatMap((c) => cards.find((d) => d.id === c.defId) ?? []);
  return mods.length ? `${label}（${mods.map((d) => zhName(d)).join("、")}）` : label;
}

/** 改装牌装在哪件武器上（武器牌名）；不是改装、或者那件武器不在这一排里就是 null。 */
export function weaponOf(row: CardInstance[], defs: Map<string, CardDef>, card: CardInstance): string | null {
  if (!card.attachedToOwnedCardId) return null;
  const def = defs.get(row.find((c) => c.ownedCardId === card.attachedToOwnedCardId)?.defId ?? "");
  return def ? zhName(def) : null;
}
