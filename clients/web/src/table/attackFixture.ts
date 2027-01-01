// 攻击确认面板的样例（#/fixture/attack），没有后端时用来看画面。内容全部是原创占位。
// 预览数字是用演示骰子逐面枚举好的固定数据，不在页面里现算。

import type { ActionContext, AttackPreview, AttackPreviewRequest, ContentPackage, Figure, Measure, MeasureTarget, Seat, TableView } from "../api/types";
import type { DiceRule } from "./attackPlan";
import { fixtureCampaignView, fixturePackage } from "./fixture";

export const attackPackage: ContentPackage = {
  ...fixturePackage,
  units: [
    ...fixturePackage.units,
    { id: "u-walker", name: "步行机", side: "p1", figures: 1, size: { w: 2, h: 2 }, health: 12, speed: 3, defense: ["def-armor", "def-armor", "def-armor"], attack: { type: "ranged", dice: ["atk-heavy", "atk-heavy"] }, surges: [], cost: 10 },
    // 宣告攻击时自己挑两颗骰子。
    { id: "u-gunner", name: "多管炮手", side: "p1", figures: 1, size: { w: 1, h: 1 }, health: 6, speed: 4, defense: ["def-armor"],
      attack: { type: "ranged", dice: ["atk-heavy", "atk-precise"], diceChoice: { count: 2, limits: { "atk-heavy": 2, "atk-precise": 2 } } }, surges: [{ cost: 1, damage: 1 }], cost: 7 },
  ],
  cards: [
    ...fixturePackage.cards,
    { id: "c-rifle", name: "长管步枪", deck: "item", text: null, weapon: { attack: { type: "ranged", dice: ["atk-precise", "atk-precise", "atk-heavy"] }, surges: [{ cost: 1, damage: 1 }, { cost: 1, accuracy: 2 }] } },
    { id: "c-spade", name: "工兵铲", deck: "item", text: null, weapon: { attack: { type: "melee", dice: ["atk-heavy", "atk-heavy"] }, surges: [{ cost: 1, pierce: 2 }, { cost: 2, damage: 2 }] } },
    { id: "c-stock", name: "加固枪托", deck: "item", text: null },
  ],
};

/** 固定的几种结果，键是“谁打谁”。 */
const ODDS = {
  hero: {hit: 0.8333, fullDodge: 0.1667, accuracyMean: 6.3333, surgeMean: 0.7654, damageRolledMean: 2.8333, blockMean: 0.3333, damageMean: 2.5525, damage: [{value: 0, p: 0.1682}, {value: 1, p: 0.0301}, {value: 2, p: 0.186}, {value: 3, p: 0.3495}, {value: 4, p: 0.2292}, {value: 5, p: 0.037}], defeat: 0.0},
  far: {hit: 0.0694, fullDodge: 0.1667, accuracyMean: 4.3333, surgeMean: 0.7654, damageRolledMean: 2.8333, blockMean: 0.3333, damageMean: 0.2369, damage: [{value: 0, p: 0.9306}, {value: 2, p: 0.0077}, {value: 3, p: 0.0301}, {value: 4, p: 0.027}, {value: 5, p: 0.0046}], defeat: 0.0617},
  terminal: {hit: 1.0, fullDodge: 0.0, accuracyMean: 6.3333, surgeMean: 1.0, damageRolledMean: 2.8333, blockMean: 1.0, damageMean: 2.7963, damage: [{value: 0, p: 0.0046}, {value: 1, p: 0.0602}, {value: 2, p: 0.2824}, {value: 3, p: 0.4398}, {value: 4, p: 0.213}], defeat: 0.6528},
  rifleHeavy: {hit: 1.0, fullDodge: 0.0, accuracyMean: 6.3333, surgeMean: 0.7654, damageRolledMean: 3.8333, blockMean: 0.8333, damageMean: 3.5556, damage: [{value: 0, p: 0.0008}, {value: 1, p: 0.0255}, {value: 2, p: 0.1397}, {value: 3, p: 0.3102}, {value: 4, p: 0.3295}, {value: 5, p: 0.1644}, {value: 6, p: 0.0301}], defeat: 0.0301},
  bladeHeavy: {hit: 1.0, fullDodge: 0.0, accuracyMean: 0.0, surgeMean: 0.4815, damageRolledMean: 3.6667, blockMean: 0.8333, damageMean: 3.2963, damage: [{value: 0, p: 0.0046}, {value: 1, p: 0.0417}, {value: 2, p: 0.1806}, {value: 3, p: 0.3426}, {value: 4, p: 0.3009}, {value: 5, p: 0.1157}, {value: 6, p: 0.0139}], defeat: 0.0139},
  walker4: {hit: 1.0, fullDodge: 0.0, accuracyMean: 6.3333, surgeMean: 0.5802, damageRolledMean: 3.8333, blockMean: 1.6667, damageMean: 2.6043, damage: [{value: 0, p: 0.0475}, {value: 1, p: 0.1466}, {value: 2, p: 0.2731}, {value: 3, p: 0.2913}, {value: 4, p: 0.1773}, {value: 5, p: 0.0568}, {value: 6, p: 0.0073}], defeat: 0.0},
  walker5: {hit: 0.9516, fullDodge: 0.0, accuracyMean: 6.3333, surgeMean: 0.5802, damageRolledMean: 3.8333, blockMean: 1.6667, damageMean: 2.4263, damage: [{value: 0, p: 0.0986}, {value: 1, p: 0.1476}, {value: 2, p: 0.2639}, {value: 3, p: 0.2719}, {value: 4, p: 0.161}, {value: 5, p: 0.0505}, {value: 6, p: 0.0064}], defeat: 0.0},
  door: {hit: 1.0, fullDodge: 0.0, accuracyMean: 6.3333, surgeMean: 1.0, damageRolledMean: 3.8333, blockMean: 0.0, damageMean: 4.537, damage: [{value: 2, p: 0.0046}, {value: 3, p: 0.1157}, {value: 4, p: 0.3565}, {value: 5, p: 0.3843}, {value: 6, p: 0.1389}], defeat: 0.8796},
  crate: {hit: 0.7407, fullDodge: 0.0, accuracyMean: 6.3333, surgeMean: 1.0, damageRolledMean: 13.8333, blockMean: 0.0, damageMean: 10.6111, damage: [{value: 0, p: 0.2593}, {value: 12, p: 0.0139}, {value: 13, p: 0.125}, {value: 14, p: 0.2824}, {value: 15, p: 0.2454}, {value: 16, p: 0.0741}], defeat: 0.6019},
  pickHH: {hit: 0.0, fullDodge: 0.1667, accuracyMean: 0.0, surgeMean: 0.4815, damageRolledMean: 3.6667, blockMean: 0.3333, damageMean: 0.0, damage: [{value: 0, p: 1.0}], defeat: 0.0},
  pickHP: {hit: 0.5556, fullDodge: 0.1667, accuracyMean: 3.1667, surgeMean: 0.4815, damageRolledMean: 2.3333, blockMean: 0.3333, damageMean: 1.2593, damage: [{value: 0, p: 0.4537}, {value: 1, p: 0.0972}, {value: 2, p: 0.2269}, {value: 3, p: 0.1806}, {value: 4, p: 0.0417}], defeat: 0.0},
  pickPP: {hit: 0.8333, fullDodge: 0.1667, accuracyMean: 6.3333, surgeMean: 0.4815, damageRolledMean: 1.0, blockMean: 0.3333, damageMean: 0.8241, damage: [{value: 0, p: 0.3565}, {value: 1, p: 0.463}, {value: 2, p: 0.1806}], defeat: 0.0},
  threeHHP: {hit: 0.0, fullDodge: 0.1667, accuracyMean: 1.1667, surgeMean: 0.7654, damageRolledMean: 4.1667, blockMean: 0.3333, damageMean: 0.0, damage: [{value: 0, p: 1.0}], defeat: 0.0},
  threeHPP: {hit: 0.5556, fullDodge: 0.1667, accuracyMean: 4.3333, surgeMean: 0.7654, damageRolledMean: 2.8333, blockMean: 0.3333, damageMean: 1.642, damage: [{value: 0, p: 0.446}, {value: 1, p: 0.0332}, {value: 2, p: 0.1397}, {value: 3, p: 0.2199}, {value: 4, p: 0.1366}, {value: 5, p: 0.0247}], defeat: 0.3812},
  fixed: {hit: 1.0, fullDodge: 0.0, accuracyMean: 3.1667, surgeMean: 1.0, damageRolledMean: 4.1667, blockMean: 1.0, damageMean: 3.8704, damage: [{value: 1, p: 0.0046}, {value: 2, p: 0.0833}, {value: 3, p: 0.2731}, {value: 4, p: 0.3657}, {value: 5, p: 0.2222}, {value: 6, p: 0.0509}], defeat: 0.912},
} satisfies Record<string, NonNullable<AttackPreview["odds"]>>;

const at = (f: Figure, x: number, y: number): Figure => ({ ...f, x, y });

/** 进攻方按座位定：红方突击兵 1 打人，蓝方巡逻兵（英雄）带两件武器打人。 */
function board(seat: Seat, gunner: boolean): TableView {
  const v = fixtureCampaignView;
  const walker: Figure = { ...v.figures[0], id: "f12", groupId: "g8", unitDefId: "u-walker", label: "1", x: 4, y: 4, w: 2, h: 2, damage: 0 };
  const shooter: Figure = { ...v.figures[0], id: "f11", groupId: "g7", unitDefId: "u-gunner", label: "1", x: 6, y: 3, damage: 1 };
  return {
    ...v,
    activationTurn: seat,
    groups: [
      ...v.groups,
      { id: "g7", owner: "p1", unitDefId: "u-gunner", label: "多管炮手", activated: false, activationTokens: 1, activationsUsed: 0, figureIds: gunner ? ["f11"] : [] },
      { id: "g8", owner: "p1", unitDefId: "u-walker", label: "步行机", activated: false, activationTokens: 1, activationsUsed: 0, figureIds: seat === "p2" ? ["f12"] : [] },
    ],
    figures: [
      ...v.figures.map((f) =>
        f.id === "f1" ? { ...at(f, 5, 3), conditions: ["focus"] }
        : f.id === "f4" ? { ...at(f, 8, 4), conditions: ["stun"] }
        : f.id === "f7" ? { ...f, conditions: ["hidden"] }
        : f.id === "f9" ? { ...at(f, 9, 3), damage: 4, strain: 2 }
        : f),
      ...(seat === "p2" ? [walker] : []),
      ...(gunner ? [shooter] : []),
    ],
    tokens: v.tokens.map((t) => (t.id === "k2" ? { ...t, x: 7, y: 5 } : t.id === "k1" ? { ...t, x: 2, y: 5, ...(seat === "p2" && { health: 14 }) } : t)),
    zones: v.zones.map((z) =>
      z.id === "p2-hero-h2"
        ? { ...z, count: 3, cards: [
            { id: "w1", defId: "c-rifle", faceUp: true, exhausted: false, ownedCardId: "o1", heroId: "h2" },
            { id: "w3", defId: "c-stock", faceUp: true, exhausted: false, ownedCardId: "o3", attachedToOwnedCardId: "o1", heroId: "h2" },
            { id: "w2", defId: "c-spade", faceUp: true, exhausted: false, ownedCardId: "o2", heroId: "h2" },
          ] }
        : z),
  };
}

export type AttackScene = "attack" | "dice" | "confirm" | "old" | "watch" | "wound" | "push";

/** old 是服务器还没有攻击预览和逐步明细的样子。confirm 是效果引出的攻击停在掷骰前。watch 是坐在红方看蓝方打过来。wound 是英雄再挨一下就负伤。push 是还能走，打得到的敌人脚下也停得进去。 */
export function attackView(scene: AttackScene, you: Seat): TableView {
  const seat = scene === "watch" ? "p2" : you;
  const gunner = scene === "dice";
  const who = seat === "p2" ? { group: "g5", figure: "f9" } : gunner ? { group: "g7", figure: "f11" } : { group: "g1", figure: "f1" };
  const targetIds = seat === "p2" ? ["f4", "f12", "v:10,4", "k1"] : ["f7", "f9", "k2"];
  const action: ActionContext = {
    phase: "activation", activeSeat: seat, activationId: "a1", groupId: who.group, figureId: who.figure, actionIndex: 0, baseActions: 2, actionsLeft: 2, movementPoints: 0, strainMoveUses: 0, waitingFor: null,
    available: [{
      id: "attack", type: "attack", label: "攻击", enabled: true, targetIds,
      weapons: seat === "p2" ? [{ cardId: "w1", label: "长管步枪", targetIds }, { cardId: "w2", label: "工兵铲", targetIds: ["f4"] }] : null,
    }],
  };
  const view: TableView = { ...board(seat, gunner), you, activation: { groupId: who.group, seat, actionsLeft: 2, figureId: who.figure, doneFigureIds: [] }, action };
  // 看着挨打的这一场打得死人。
  if (scene === "watch") return { ...view, figures: view.figures.map((f) => (f.id === "f4" ? { ...f, damage: 6 } : f)) };
  if (scene === "wound") return { ...view, figures: view.figures.map((f) => (f.id === "f9" ? { ...f, damage: 9 } : f)) };
  if (scene === "push") {
    const cells = [[6, 3], [7, 3], [8, 3], [9, 3]] as [number, number][];
    const move = { id: "move", type: "figure.move", label: "花费移动点", enabled: true, cellOptions: cells, moveCosts: cells.map((_, i) => ({ cost: i + 1, difficultExtra: 0, enemyExtra: 0 })) };
    return { ...view, action: { ...action, movementPoints: 4, available: [...action.available, move] } };
  }
  if (scene !== "confirm") return view;
  return {
    ...view,
    action: {
      ...action, available: [], waitingFor: seat,
      choice: {
        id: "fx-confirm", kind: "attack.confirm", prompt: "是否攻击", optionCount: 2, options: [{ id: "attack", label: "攻击" }, { id: "back", label: "换个目标" }],
        attack: { attackerFigureId: who.figure, target: { kind: "figure", id: seat === "p2" ? "f4" : "f9" }, weaponCardId: seat === "p2" ? "w1" : null },
      },
    },
  };
}

type Case = Partial<AttackPreview> & { odds: AttackPreview["odds"]; need?: number };
const precise = { dieId: "atk-precise" };
const heavy = { dieId: "atk-heavy" };
const armor = { dieId: "def-armor" };
const agile = { dieId: "def-agile" };

const FOCUSED = [precise, heavy, { ...precise, source: "专注" }];
const RIFLE = { attackDice: [precise, precise, heavy], modifiers: [{ field: "damage" as const, amount: 1, source: "加固枪托" }], surges: [{ cost: 1, label: "+1 伤害" }, { cost: 1, label: "+2 距离" }] };
const ASSAULT = { attackDice: FOCUSED, surges: [{ cost: 1, label: "+1 伤害" }, { cost: 1, label: "穿透 1" }] };

/** 红方：打英雄（专注多一颗骰，对方可能完全避开）、打远处隐匿的（要掷出的比平均的多）、打终端。 */
const BY_P1: Record<string, Case> = {
  f9: { ...ASSAULT, distance: 4, defenseDice: [agile], odds: ODDS.hero, notes: ["巡逻兵可以受 1 点疲劳，让你重掷 1 颗攻击骰"] },
  f7: { ...ASSAULT, distance: 7, defenseDice: [agile], modifiers: [{ field: "accuracy", amount: -2, source: "隐匿" }], odds: ODDS.far },
  k2: { ...ASSAULT, distance: 2, modifiers: [{ field: "block", amount: 1, source: "任务规则" }], odds: ODDS.terminal },
  f8: { canSubmit: false, reason: "视线被墙挡住，打不到侦察兵 2", odds: null },
};
const EXPOSED = [{ ...armor, source: "任务规则" }];
/** 蓝方：步枪打、铲子打、打步行机的近格和远格（任务规则拿掉它一颗防御骰）、打门、炸箱子（伤害高、柱子多，看不到是谁拿掉了防御骰）。 */
const BY_P2: Record<string, Case> = {
  "f4 w1": { ...RIFLE, distance: 1, defenseDice: [armor], odds: ODDS.rifleHeavy },
  "f4 w2": { weapon: { cardId: "w2", type: "melee", reach: 1 }, attackDice: [heavy, heavy], surges: [{ cost: 1, label: "穿透 2" }, { cost: 2, label: "+2 伤害" }], distance: 1, requiredAccuracy: null, defenseDice: [armor], odds: ODDS.bladeHeavy },
  "f12 near": { ...RIFLE, distance: 4, defenseDice: [armor, armor], removedDefenseDice: EXPOSED, odds: ODDS.walker4 },
  "f12 far": { ...RIFLE, distance: 5, defenseDice: [armor, armor], removedDefenseDice: EXPOSED, odds: ODDS.walker5 },
  "f12 hidden": { canSubmit: false, reason: "墙挡住了这一格，换一格瞄准", odds: null },
  "v:10,4 w1": { ...RIFLE, distance: 2, defenseDice: [], odds: ODDS.door },
  "k1 w1": { ...RIFLE, distance: 7, defenseDice: [], removedDefenseDice: [armor], modifiers: [...RIFLE.modifiers, { field: "damage", amount: 10, source: "爆破标记" }], odds: ODDS.crate },
};
/**
 * 自己挑骰子的多管炮手：打巡逻兵按牌面印的挑两颗；打侦察兵时效果改成挑三颗，每种、每色最多两颗；打终端时效果换成固定的三颗，不用挑。
 * hit 是挑满以后的样子，odds 的键是挑的那几颗。
 */
const PICKS: Record<string, { rule: DiceRule; hit: Omit<Case, "odds">; odds: Record<string, AttackPreview["odds"]> }> = {
  f9: {
    rule: { count: 2, limits: { "atk-heavy": 2, "atk-precise": 2 } },
    hit: { distance: 3, defenseDice: [agile], surges: [{ cost: 1, label: "+1 伤害" }] },
    odds: { "atk-heavy,atk-heavy": ODDS.pickHH, "atk-heavy,atk-precise": ODDS.pickHP, "atk-precise,atk-precise": ODDS.pickPP },
  },
  f7: {
    rule: { count: 3, limits: { "atk-heavy": 2, "atk-precise": 2 }, maxPerColor: 2 },
    hit: { distance: 4, defenseDice: [agile], modifiers: [{ field: "accuracy", amount: -2, source: "隐匿" }], surges: [{ cost: 1, label: "+1 伤害" }] },
    odds: { "atk-heavy,atk-heavy,atk-precise": ODDS.threeHHP, "atk-heavy,atk-precise,atk-precise": ODDS.threeHPP },
  },
};
const FIXED: Case = { distance: 2, attackDice: [heavy, heavy, precise], modifiers: [{ field: "block", amount: 1, source: "任务规则" }], surges: [{ cost: 1, label: "+1 伤害" }], odds: ODDS.fixed };

function byGunner(targetId: string, dice: string[]): Case | undefined {
  if (targetId === "k2") return FIXED;
  const pick = PICKS[targetId];
  if (!pick) return undefined;
  const { count, limits, maxPerColor } = pick.rule;
  // 没挑够时服务器只给距离，防御骰是空的。
  if (dice.length < count) return { distance: pick.hit.distance, odds: null, needsDiceChoice: { count, options: Object.keys(limits), limits, ...(maxPerColor ? { maxPerColor } : {}) } };
  return { ...pick.hit, attackDice: dice.map((dieId) => ({ dieId })), odds: pick.odds[[...dice].sort().join()] ?? null };
}

export function attackPreview(v: TableView, r: AttackPreviewRequest): AttackPreview {
  const seat = v.figures.find((f) => f.id === r.attackerFigureId)?.owner;
  const found: Case | undefined =
    r.attackerFigureId === "f11"
      ? byGunner(r.target.id, r.attackDice ?? [])
      : seat === "p1"
        ? BY_P1[r.target.id]
        : BY_P2[r.target.id === "f12" ? `f12 ${r.cell?.x === 5 ? "near" : r.cell?.y === 5 ? "hidden" : "far"}` : `${r.target.id} ${r.weaponCardId ?? "w1"}`];
  const base: AttackPreview = { viewOrder: v.viewOrder ?? 0, canSubmit: true, weapon: { cardId: r.weaponCardId, type: "ranged" }, distance: null, requiredAccuracy: null, attackDice: [], defenseDice: [], modifiers: [], surges: [], targetHealth: null, odds: null, notes: [] };
  if (!found) return { ...base, canSubmit: false, reason: "样例没有准备这一种攻击" };
  // 打不了时服务器只给原因，别的是空的，武器固定写近战。
  if (found.canSubmit === false) return { ...base, canSubmit: false, reason: found.reason, weapon: { cardId: null, type: "melee" } };
  // 巡逻兵有满血和只剩 1 点两种样子，打不打得倒按还剩多少现算。
  const left = r.target.id === "f9" ? 10 - v.figures.find((f) => f.id === "f9")!.damage : null;
  const odds = found.odds && left !== null ? { ...found.odds, defeat: found.odds.damage.reduce((n, d) => n + (d.value >= left ? d.p : 0), 0) } : found.odds;
  return { ...base, requiredAccuracy: found.distance ?? null, ...found, odds };
}

/** 样例的量距离：按格数算，不看墙；步行机左下那格当作看不见。 */
export function attackMeasure(v: TableView, from: MeasureTarget, to: MeasureTarget): Measure {
  const spot = (t: MeasureTarget) => ("figureId" in t ? v.figures.find((f) => f.id === t.figureId) : t);
  const [a, b] = [spot(from), spot(to)];
  if (!a || !b || a.x === null || a.y === null || b.x === null || b.y === null) return { distance: null, adjacent: false, los: false, losLines: null };
  const distance = Math.max(Math.abs(a.x - b.x), Math.abs(a.y - b.y));
  return { distance, adjacent: distance === 1, los: !(b.x === 4 && b.y === 5), losLines: null };
}
