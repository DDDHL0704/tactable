// 有剧本的战役任务样例（#/fixture/mission，加 /p2 坐英雄方）：四名英雄各带武器和几张牌，看常驻状态、平铺的牌和指挥官方的剧本。
// 内容全部是原创占位，不对应任何现成游戏。

import type { ActionOption, CardDef, CardInstance, ContentPackage, Figure, Group, LandingTargets, LogChange, MovementCost, ObjectiveInteraction, Op, ReachCell, Roll, Seat, Shortfall, TableView, Token, UnitDef, Zone } from "../api/types";
import { otherSeat } from "../api/types";
import { storybooks, storyPackage, storyView } from "../campaign/storyFixture";
import type { MissionScript } from "../campaign/story";
import type { Purse } from "./purse";

const weapon = (id: string, name: string, type: "melee" | "ranged", dice: string[]): CardDef => ({
  id, name, deck: "item", cost: 0, text: "", weapon: { attack: { type, dice }, surges: [{ cost: 1, damage: 1 }] },
});
const item = (id: string, name: string, text: string): CardDef => ({ id, name, deck: "item", cost: 0, text });

const cards: CardDef[] = [
  weapon("w-carbine", "短管卡宾枪", "ranged", ["atk-precise", "atk-heavy"]),
  weapon("w-staff", "长柄电棍", "melee", ["atk-heavy", "atk-heavy", "atk-precise"]),
  weapon("w-rifle", "加长观测步枪", "ranged", ["atk-precise", "atk-precise", "atk-heavy"]),
  weapon("w-pistol", "随身手枪", "ranged", ["atk-precise"]),
  weapon("w-knife", "折刀", "melee", ["atk-heavy"]),
  item("i-grenade", "震荡手雷", "用掉：3 格内一格和相邻各格的棋子受到红骰的伤害。"),
  item("i-scope", "校准瞄具", "攻击时可以重掷 1 颗骰子。"),
  item("i-vest", "防护背心", "横置：把 1 点伤害换成 1 点疲劳。"),
  item("k-steady", "稳住阵脚", "横置：恢复 1 点疲劳。"),
  item("k-rush", "抢先一步", "激活开始时获得 1 移动点。"),
  item("k-aid", "战地包扎", "用 1 个行动：相邻友方恢复 2 点生命。"),
];

const hero = (id: string, name: string, health: number, strain: number, speed: number, textZh?: string): UnitDef => ({
  id, name, textZh, side: "p2", figures: 1, size: { w: 1, h: 1 }, health, strain, speed,
  defense: ["def-agile"], attack: { type: "melee", dice: ["atk-heavy"] }, surges: [], cost: 0,
});
const crew: [UnitDef, string[], Partial<Figure>][] = [
  [hero("m-scout", "前哨斥候·阿诺", 12, 4, 4, "疾行：【特殊行动】受到 1【疲劳】。移动最多 3 格。\n补枪：攻击时可受到 1【疲劳】，重掷 1 颗攻击骰。\n先看路：激活开始时，可以看 1 张盖着的标记。"), ["w-carbine", "i-grenade", "k-steady", "k-rush"], { x: 3, y: 4, damage: 4, strain: 2, conditions: ["bleed"] }],
  [hero("m-guard", "护卫·老石", 14, 5, 4), ["w-staff", "i-vest"], { x: 2, y: 5, damage: 10, strain: 5 }],
  [hero("m-watch", "观测员·林", 10, 4, 5), ["w-rifle", "w-pistol", "i-scope", "k-aid", "c-medkit"], { x: 1, y: 4, conditions: ["focus", "hidden"] }],
  [hero("m-medic", "随队医生·小满", 11, 5, 4), ["w-knife", "k-aid", "c-flare"], { x: 2, y: 3, damage: 1, flags: { wounded: true } }],
];

export const missionPackage: ContentPackage = structuredClone(storyPackage);
missionPackage.cards.push(...cards);
// 骰子名写短一点，和真实内容包的长度差不多。
for (const [id, name] of [["atk-heavy", "红骰"], ["atk-precise", "蓝骰"], ["def-armor", "黑骰"], ["def-agile", "白骰"]]) missionPackage.dice.find((d) => d.id === id)!.name = name;
missionPackage.units.push(...crew.map(([u]) => u));
const troop = (id: string, name: string, figures: number, health: number, more: Partial<UnitDef> = {}): UnitDef => ({ ...missionPackage.units.find((u) => u.id === "u-assault")!, id, name, figures, health, ...more });
/** 队伍多的那一局才上场，头目排最后。 */
const crowd = [troop("u-sapper", "工兵", 2, 3), troop("u-gunner", "机枪组", 1, 6), troop("u-breacher", "破门手", 3, 3), troop("u-watchman", "哨兵", 2, 4), troop("u-chief", "守备司令", 1, 16, { unique: true })];
const guide = troop("u-guide", "向导", 1, 6, { side: "p2" });
const walker = troop("u-walker", "步行机甲", 1, 10, { size: { w: 2, h: 2 } });
missionPackage.units.push(...crowd, guide, walker);
missionPackage.storybooks = structuredClone(storybooks);
missionPackage.storybooks[0].preparation = { supply: { cardIds: ["c-medkit", "c-flare", "c-intel"], creditsPerCrate: 50 } } as (typeof storybooks)[number]["preparation"];

const groups: Group[] = crew.map(([u], i) => ({
  id: `mg${i}`, owner: "p2", unitDefId: u.id, label: u.name, heroId: u.id, activated: false,
  activationTokens: 2, activationsUsed: i === 1 ? 1 : 0, figureIds: [`mf${i}`],
}));
const figures: Figure[] = crew.map(([u, , at], i) => ({
  id: `mf${i}`, groupId: `mg${i}`, owner: "p2", unitDefId: u.id, label: "1", x: 0, y: 0, w: 1, h: 1,
  damage: 0, strain: 0, conditions: [], flags: {}, defeated: false, ...at,
}));
const zones: Zone[] = crew.map(([u, held], i) => {
  const row: CardInstance[] = held.map((defId, n) => ({
    id: `mc${i}-${n}`, defId, faceUp: true, exhausted: i === 2 && n === 3, heroId: u.id, ownedCardId: `own-${i}-${n}`,
    ...(defId.startsWith("c-") ? { supply: true as const } : {}),
  }));
  return { id: `p2-hero-${u.id}`, owner: "p2", kind: "play", name: u.name, visibility: "all", count: row.length, cards: row };
});
/** 编号照服务器的样子：内容包、效果、来源牌（由棋子来用的后面接棋子编号）。 */
const use = (card: string, label: string, cost?: string, enabled = true): ActionOption => ({
  id: `content:${JSON.stringify(["demo", `use-${label}`, card])}`, type: "effect.activate", label, enabled, cost,
  reason: enabled ? null : "没有剩余的行动",
});

const base: TableView = {
  ...structuredClone(storyView),
  groups: [...storyView.groups.filter((g) => g.owner === "p1"), ...groups],
  figures: [...storyView.figures.filter((f) => f.owner === "p1"), ...figures],
  zones: [...storyView.zones.filter((z) => z.owner === "p1" || z.id === "supply-deck" || z.id === "p2-play"), ...zones],
  activationTurn: "p2",
  phase: "activation",
};

/** 斥候用枪打了一名突击兵，已经结算。 */
const shot: Roll = {
  id: "mr1", seq: 5, seat: "p2", kind: "attack", label: null, attackerFigureId: "mf0", targetFigureId: "f1", targetLabel: "突击兵 1",
  automatic: true, weaponCardId: "mc0-0", measure: { distance: 4, los: true, ranged: true },
  dice: [
    { dieId: "atk-precise", face: 1, pool: "attack", rerolled: false },
    { dieId: "atk-heavy", face: 2, pool: "attack", rerolled: false },
    { dieId: "def-armor", face: 1, pool: "defense", rerolled: false },
  ],
  modifiers: { damage: 0, surge: 0, accuracy: 0, block: 0, evade: 0, pierce: 0, surgeSpent: 0, notes: [] },
  tally: { damage: 4, surge: 1, accuracy: 5, block: 1, evade: 0, dodge: 0, netSurge: 1, netDamage: 3, hit: true },
  damageSuffered: 3, applied: true,
};

/** 六条事件、两种结局，够看触发条件、让人选一项、已触发和结局几种写法。 */
const script: MissionScript = {
  setup: { instructions: { text: "终端标记放在三号仓的四个红点上。" }, groups: [{ ref: "guns", unitDefId: "u-heavy" }, { ref: "troop", unitDefId: "u-assault" }] },
  doors: [{ id: "gate", edgeIds: [], name: "中门" }],
  regions: [{ id: "pier", name: "栈桥", cells: [] }],
  tokens: [1, 2, 3, 4].map((n) => ({ ref: `terminal-${n}`, defId: "t-terminal" })),
  events: [
    { id: "fortify", name: "加固", when: { type: "door", doorId: "gate", state: "opened" }, story: { text: "铁门后面，机枪已经架好了。" }, choice: { seat: "p1", options: ["west", "east"] } },
    { id: "west", name: "西侧机枪", mode: "manual", when: { type: "event", eventId: "fortify", timing: "now" }, hint: { text: "重装兵放到西侧黄点，突击兵放在它旁边。" }, actions: [{ type: "deploy", groupRef: "guns" }, { type: "deploy", groupRef: "troop" }] },
    { id: "east", name: "东侧机枪", mode: "manual", when: { type: "event", eventId: "fortify", timing: "now" }, hint: { text: "重装兵放到东侧黄点，突击兵放在它旁边。" }, actions: [{ type: "deploy", groupRef: "guns" }, { type: "deploy", groupRef: "troop" }] },
    { id: "lockdown", name: "封锁", when: { type: "all", conditions: [{ type: "round", timing: "end" }, { type: "event", eventId: "fortify", timing: "thisRound" }] }, story: { text: "警报响了三声。码头的灯一盏接一盏灭掉。" }, choice: { seat: "p1", options: ["armor", "shut"] } },
    { id: "armor", name: "加固终端：每台终端的生命由 4 点提高到 7 点。", mode: "manual", when: { type: "event", eventId: "lockdown", timing: "now" } },
    { id: "shut", name: "锁上中门：中门关上并锁住，英雄方可以攻击它。", mode: "manual", when: { type: "all", conditions: [{ type: "event", eventId: "lockdown", timing: "now" }, { type: "door", doorId: "gate", state: "open" }] } },
    { id: "relief", name: "换岗", when: { type: "round", timing: "start", rounds: [5] }, story: { text: "换岗的人提前到了。" }, actions: [{ type: "deploy", groupRef: "troop" }] },
  ],
  results: [
    { id: "wrecked", winner: "p2", when: { type: "token", refs: ["terminal-1", "terminal-2", "terminal-3", "terminal-4"], state: "removed", reason: "destroyed", minCount: 4 }, story: { text: "最后一台终端冒着烟倒下，栈桥上只剩雾。" } },
    { id: "held", winner: "p1", when: { type: "any", conditions: [{ type: "round", timing: "end", rounds: [6] }, { type: "figure", state: "wounded", selector: { heroes: true, match: "all" } }] }, story: { text: "天亮了，码头还封着。" } },
  ],
};

export const missionPurse: Purse = { credits: 400, xp: { "m-scout": 2, "m-guard": 1, "m-watch": 0, "m-medic": 3 } };

/** 三台还没摧毁的终端，其中一台挨过打。 */
const terminals: Token[] = [[8, 0, 0], [12, 1, 4], [6, 7, 0]].map(([x, y, damage], i) => ({
  id: `term${i}`, defId: "t-terminal", label: "终端", color: "#4fc1c9", x, y, faceUp: true, owner: null, health: 7, damage,
}));

/** 斥候正在激活；轮到英雄方，所以能用的牌只有英雄方看得到。进度和回合上限只给英雄方这份，指挥官方那份看服务器没发时的样子。 */
export function missionView(you: "p1" | "p2"): TableView {
  return {
    ...base,
    you,
    activation: { groupId: "mg0", figureId: "mf0", seat: "p2", actionsLeft: 2 } as TableView["activation"],
    action: {
      phase: "activation", activeSeat: "p2", activationId: "a1", groupId: "mg0", figureId: "mf0", actionIndex: 0,
      actionsLeft: 2, movementPoints: 0, strainMoveUses: 0, waitingFor: null,
      available: you === "p2" ? [{ id: "move", type: "move", label: "移动", enabled: true }, use("mc0-1:mf0", "投出震荡手雷", "1 个行动"), use("mc0-2", "恢复疲劳")] : [],
    },
    rolls: [shot],
    tokens: [...base.tokens.filter((t) => t.id !== "k1"), ...terminals],
    story: {
      ...storyView.story!, storybookId: "grey-harbor", missionId: "night-dock", missionNo: 1, briefing: { text: "" }, doors: [],
      objectives: [
        { id: "wreck", seat: "p2", text: "摧毁四台终端。" },
        { id: "hold", seat: "p1", text: "守到第 6 回合结束，或者让所有英雄负伤。" },
      ],
      ...(you === "p2" ? { roundLimit: 6, progress: [{ seat: "p2" as const, label: { text: "摧毁终端" }, done: 1, total: 4, tokenIds: ["term0", "term1", "term2"] }, { seat: "p1" as const, label: { text: "英雄负伤" }, done: 1, total: 4 }] } : {}),
      events: [{ id: "fortify", seq: 4, title: { text: "加固" }, actions: [] }, { id: "east", seq: 4, title: { text: "东侧机枪" }, actions: [] }],
      supplyCrates: { total: 3, byHero: { "m-scout": 2, "m-watch": 1 }, opened: [{ heroId: "m-scout", cardId: "c-medkit", used: false }, { heroId: "m-watch", cardId: "c-flare", used: false }, { heroId: "m-scout", cardId: "c-intel", used: true }] },
      // 和服务器一样，剧本只发给指挥官方。
      script: you === "p1" ? script : null, pending: [], result: null,
    },
  };
}

/** 斥候从 (3,4) 出发能走到的几格：路线、花费都写死，只为看画面。最后一格是终点。 */
const walks: { path: [number, number][]; spent: MovementCost }[] = [
  { path: [[4, 4]], spent: { cost: 1, difficultExtra: 0, enemyExtra: 0 } },
  { path: [[4, 4], [4, 5]], spent: { cost: 2, difficultExtra: 0, enemyExtra: 0 } },
  { path: [[4, 4], [4, 5], [3, 6]], spent: { cost: 3, difficultExtra: 0, enemyExtra: 0 } },
  { path: [[4, 4], [5, 5], [5, 6]], spent: { cost: 4, difficultExtra: 0, enemyExtra: 1 } },
  { path: [[4, 4], [4, 5], [4, 6], [4, 7]], spent: { cost: 4, difficultExtra: 0, enemyExtra: 0 } },
  { path: [[4, 4], [4, 5], [4, 6], [4, 7], [4, 8]], spent: { cost: 6, difficultExtra: 1, enemyExtra: 0 } },
  { path: [[4, 4], [5, 5], [5, 6], [5, 7], [5, 8]], spent: { cost: 7, difficultExtra: 1, enemyExtra: 1 } },
];

/** 上面几条路里每格的上一步，和服务器给的 moveLinks 一个写法。 */
const walkLinks = [...new Map(walks.flatMap((w) => w.path.map(([x, y], i) => [`${x},${y}`, [x, y, ...(w.path[i - 1] ?? [3, 4])] as [number, number, number, number]]))).values()];

/** 还没花移动行动时先看能走到哪：照着 mp 点数给上面那几格。 */
export const walkReach = (mp: number): ReachCell[] =>
  walks.filter((w) => w.spent.cost <= mp).map(({ path, spent }) => {
    const [x, y] = path.at(-1)!;
    const [, , px, py] = walkLinks.find((l) => l[0] === x && l[1] === y)!;
    return { x, y, canEnd: true, ...spent, previous: { x: px, y: py } };
  });

/** 斥候手里有 7 点移动，一名重装兵堵在半路：看可走格上的花费、困难地形的描边，点一格看它沿路走过去。 */
export function walkView(mp = 7): TableView {
  const v = missionView("p2");
  const near = walks.filter((w) => w.spent.cost <= mp);
  const move: ActionOption = { id: "walk", type: "figure.move", label: "花费移动点", enabled: true, cellOptions: near.map((w) => w.path.at(-1)!), moveCosts: near.map((w) => w.spent), moveLinks: walkLinks };
  return {
    ...v,
    rolls: [],
    figures: v.figures.map((f) => (f.id === "f4" ? { ...f, x: 5, y: 5 } : f)),
    action: { ...v.action!, movementPoints: mp, strainMoveRemaining: mp < 7 ? 2 : 0, available: [...v.action!.available, move, ...(mp < 7 ? [{ id: "strain", type: "action.strainMove", label: "疲劳换移动点", enabled: true }] : [])] },
  };
}

/** 能力一个个多起来：费用长的、名字长的、费用写在名字里的都有，看底座上那排键放不放得下。 */
export function costsView(count: number): TableView {
  const v = missionView("p2");
  const skills = [
    use("mc0-1", "突进", "1 个行动、2 疲劳"),
    use("mc0-2", "重击", "1 个行动"),
    use("mc0-3", "走蓝色暗道（1 移动点，受 1 疲劳）"),
    use("mc0-4", "遥控器 · 让随队机器人插入一次移动、攻击或特殊行动", "1 个行动"),
    use("mc0-5", "投出震荡手雷", "2 移动点"),
    use("mc0-6", "恢复疲劳"),
  ];
  const own = v.action!.available.filter((o) => o.type !== "effect.activate");
  return { ...v, rolls: [], action: { ...v.action!, strainMoveRemaining: 2, available: [...own, { id: "strain", type: "action.strainMove", label: "疲劳换移动点", enabled: true }, ...skills.slice(0, count)] } };
}

/** 队伍多的一局：指挥官方有 count 组，头目最后上场；英雄方多带一名盟友。刚挨打的是头目前面那一组。 */
export function crowdView(you: Seat, count: number): TableView {
  const v = missionView(you);
  const extra = crowd.slice(-(count - 2));
  const mates = [...extra.map((u, i) => ({ u, owner: "p1" as const, id: `cg${i}`, x: 6 + i * 2, y: 8 })), { u: guide, owner: "p2" as const, id: "cg-guide", x: 1, y: 7 }];
  return {
    ...v,
    rolls: v.rolls.map((r) => ({ ...r, targetFigureId: extra.length > 1 ? `cg${extra.length - 2}-0` : "f1" })),
    groups: [...v.groups, ...mates.map(({ u, owner, id }) => ({ id, owner, unitDefId: u.id, label: u.name, activated: id === "cg0", activationTokens: 1, activationsUsed: id === "cg0" ? 1 : 0, figureIds: Array.from({ length: u.figures }, (_, n) => `${id}-${n}`) }))],
    figures: [...v.figures, ...mates.flatMap(({ u, owner, id, x, y }) => Array.from({ length: u.figures }, (_, n): Figure => ({
      id: `${id}-${n}`, groupId: id, owner, unitDefId: u.id, label: String(n + 1), x, y: y + n, w: 1, h: 1, damage: n, strain: 0, conditions: [], flags: {}, defeated: false,
    })))],
  };
}

/** 受几点疲劳换几点移动，远一格的跟着能走。 */
export function payStrain(v: TableView, points = 1): TableView {
  const mp = v.action!.movementPoints + points;
  const next = walkView(mp).action!;
  // 记录要写上是自己做的，页面才当成自己这一步、不排队播放，紧跟着的移动才发得出去。
  const line = { seq: v.seq + 1, batchId: `b${v.seq + 1}`, at: "2026-12-07T19:00:00+08:00", seat: v.you, text: `受 ${points} 点疲劳，多 ${points} 点移动`, undone: false };
  return {
    ...v,
    seq: v.seq + 1,
    log: [...v.log, line],
    figures: v.figures.map((f) => (f.id === v.action!.figureId ? { ...f, strain: f.strain + points } : f)),
    action: { ...next, strainMoveUses: v.action!.strainMoveUses + points, strainMoveRemaining: (v.action!.strainMoveRemaining ?? 0) - points },
  };
}

/** 服务器会在移动的记录里带上走过的路线，样例照着补一份。 */
export function withRoute(before: TableView, after: TableView, op: Op): TableView {
  const from = before.figures.find((f) => f.id === op.figureId);
  const walk = op.type === "figure.move" && from ? walks.find((w) => w.path.at(-1)!.join() === `${op.x},${op.y}`) : undefined;
  if (!from || !walk) return after;
  const path = [[from.x, from.y], ...walk.path].map(([x, y]) => ({ x, y, w: from.w, h: from.h }));
  return {
    ...after,
    pendingDefeat: before.pendingDefeat,
    log: after.log.map((l, i) => (i === after.log.length - 1 ? { ...l, movement: { figureId: from.id, mode: "move" as const, path, ...walk.spent } } : l)),
    action: { ...after.action!, movementPoints: after.action!.movementPoints - walk.spent.cost, available: after.action!.available.filter((o) => o.type !== "figure.move") },
  };
}

/** 对方想撤掉刚走的一步，等自己答复。 */
export function undoView(you: Seat): TableView {
  const v = missionView(you), foe = otherSeat(you);
  const step = { seq: v.seq, batchId: "b1", at: "2026-12-07T19:00:00+08:00", seat: foe, text: "随队医生·小满 移动到第 5 行第 3 列，花费 2 点移动", undone: false };
  return { ...v, log: [step], undoTarget: { id: "u1", seat: foe, batchId: "b1", seq: v.seq }, undoPoints: [{ id: "u1", seat: foe, seq: v.seq }], undoRequest: { requestId: "ask1", requester: foe, targetId: "u1", summary: step.text } };
}

/** 走了六步，哪一步都能撤到，中间还夹着对方不给看的一步（只有步号）。asking 是对方已经发来请求，一次要撤四步。 */
export function stepsView(you: Seat, asking: boolean): TableView {
  const v = { ...missionView(you), seq: 126 }, foe = otherSeat(you);
  const said = ["斥候·阿黎 开始激活", "斥候·阿黎 花 1 个行动移动，移动点增加 4", "斥候·阿黎 移动到第 5 行第 3 列，花费 3 点移动", "斥候·阿黎 移动到第 6 行第 4 列，花费 1 点移动", "斥候·阿黎 领取物资箱，获得「急救包」", "斥候·阿黎 恢复 2 点疲劳"];
  const log = said.map((text, i) => ({ seq: i ? v.seq - 5 + i : v.seq - 6, batchId: `s${i}`, at: `2026-12-07T19:0${i}:00+08:00`, seat: "p2" as const, text, undone: false }));
  const undoPoints: NonNullable<TableView["undoPoints"]> = [...log].reverse().map((l) => ({ id: `u${l.seq}`, seq: l.seq, seat: l.seat }));
  undoPoints.splice(5, 0, { id: `u${v.seq - 5}`, seq: v.seq - 5 });
  return {
    ...v, rolls: [], log, undoPoints, undoTarget: { ...undoPoints[0], batchId: "s5" },
    ...(asking ? { undoRequest: { requestId: "ask4", requester: foe, targetId: undoPoints[3].id, summary: "撤销 4 步", steps: 4, seq: undoPoints[3].seq } } : {}),
  };
}

/** 英雄方开了一箱：used 是当场用掉、亮出对方手里部署牌的那种，不然收进手里。变化和服务器写的一样：互动、收走箱子、开出什么。 */
export function openCrate(v: TableView, used: boolean): TableView {
  const hand = ["u-heavy", "u-assault", "u-assault", "u-chief", "u-gunner"];
  const crate = v.tokens.find((t) => t.defId === "t-crate")!;
  const by = { tokenId: crate.id, sourceFigureId: "mf0" };
  const changes = [
    { kind: "interact" as const, ...by },
    { kind: "token.remove" as const, ...by },
    { kind: "supply" as const, figureId: "mf0", cardId: used ? "c-intel" : "c-medkit", used, ...(used ? { revealed: hand } : {}) },
  ];
  return { ...v, seq: v.seq + 1, tokens: v.tokens.filter((t) => t !== crate), log: [...v.log, { seq: v.seq + 1, batchId: "crate", at: "2026-12-07T19:09:00+08:00", seat: "p2", text: "斥候·阿黎 领取物资箱", undone: false, changes }] };
}

/** 牌换地方的几种，一步一种。对方的暗牌只有张数。 */
export function cardSteps(first: TableView): TableView[] {
  const mine = first.you === "p1";
  const deck = "z-p1-deck", hand = "z-p1-hand", discard = "z-p1-discard", scout = "p2-hero-m-scout", watch = "p2-hero-m-watch";
  const move = (fromZoneId: string, toZoneId: string, cardId?: string, amount = 1): LogChange => ({ kind: "cardMove", fromZoneId, toZoneId, amount, ...(cardId ? { cardId } : {}) });
  const steps: [Seat, string, LogChange[]][] = [
    ["p1", "抽了 2 张牌", mine ? [move(deck, hand, "c-rush"), move(deck, hand, "c-cover")] : [move(deck, hand, undefined, 2)]],
    ["p1", "打出「突进」，用完弃掉", [move(hand, "z-p1-play", "c-rush"), { kind: "strain", figureId: "mf0", amount: 1 }, move("z-p1-play", discard, "c-rush")]],
    ["p1", "洗了牌库", [{ kind: "cardMove", event: "shuffle", fromZoneId: deck, toZoneId: deck }]],
    ["p2", "斥候把信号弹交给观测员", [move(scout, watch, "c-flare")]],
    ["p2", "用掉急救包", [move(watch, "removed", "c-medkit")]],
    ["p1", "亮出牌库顶一张，压到牌库底", [{ kind: "reveal", cardId: "c-cover", fromZoneId: deck, destination: "bottom" }]],
    ["p1", "3 张手牌不知去向", [move(hand, "owned", undefined, 3)]],
  ];
  const zone = (id: string, kind: Zone["kind"]): Zone => ({ id, owner: "p1", kind, name: "", visibility: "all", count: 0, cards: [] });
  const log = steps.map(([seat, text, changes], i) => ({ seq: first.seq + i + 1, batchId: `card${i}`, at: "2026-12-07T19:09:00+08:00", seat, text, undone: false, changes: changes.map((c, n) => ({ ...c, order: n + 1 })) }));
  return steps.map((_, i) => ({ ...first, seq: first.seq + i + 1, zones: [...first.zones, zone(discard, "discard"), zone("z-p1-play", "play")], log: [...first.log, ...log.slice(0, i + 1)] }));
}

/** 刚选了斥候，什么都没做：另外几名英雄点一下就换过去。 */
export function swapView(): TableView {
  const v = missionView("p2");
  return pickHero({ ...v, rolls: [] }, "mg0");
}

/** 手里两把武器的观测员：used 是刚用第二把打过一枪，不然还没开火。 */
export function armsView(you: Seat, used: boolean): TableView {
  const v = pickHero(missionView(you), "mg2");
  return { ...v, rolls: used ? [{ ...shot, id: "mr2", attackerFigureId: "mf2", weaponCardId: "mc2-1" }] : [], action: { ...v.action!, available: you === "p2" ? missionView(you).action!.available : [] } };
}

export function pickHero(v: TableView, groupId: string): TableView {
  const others = v.groups.filter((g) => g.heroId && g.id !== groupId && !g.activated).map((g) => g.id);
  const figureId = v.groups.find((g) => g.id === groupId)!.figureIds[0];
  return {
    ...v,
    seq: v.seq + 1,
    activation: { ...v.activation!, groupId, figureId },
    action: { ...v.action!, groupId, figureId, available: [{ id: "move", type: "move", label: "移动", enabled: true }, { id: "activationStart", type: "activation.start", label: "换人", enabled: true, reselect: true, targetIds: others }] },
  };
}

/** 指挥官方占四格的机甲正要走：看落地后占哪四格、从那里打得到谁、扑得到谁。turn 换成横着占两格的，原地能转向。 */
export function bigView(turn = false): TableView {
  const v = missionView("p1");
  const g: Group = { id: "bg0", owner: "p1", unitDefId: "u-walker", label: "步行机甲", activated: false, activationTokens: 1, activationsUsed: 0, figureIds: ["bf0"] };
  const f: Figure = { id: "bf0", groupId: "bg0", owner: "p1", unitDefId: "u-walker", label: "步行机甲", x: 9, y: 4, w: 2, h: turn ? 1 : 2, damage: 0, strain: 0, conditions: [], flags: {}, defeated: false };
  const full = new Set(v.figures.filter((x) => x.x !== null).map((x) => `${x.x},${x.y}`));
  const spots = Array.from({ length: 30 }, (_, i): [number, number] => [6 + (i % 6), 2 + Math.floor(i / 6)])
    .filter(([x, y]) => (x !== 9 || y !== 4) && [[0, 0], [1, 0], [0, 1], [1, 1]].every(([a, b]) => !full.has(`${x + a},${y + b}`)));
  const cost = ([x, y]: [number, number]) => Math.max(Math.abs(x - 9), Math.abs(y - 4));
  return {
    ...v,
    rolls: [],
    groups: [...v.groups, g],
    figures: [...v.figures, f],
    activation: { groupId: "bg0", figureId: "bf0", seat: "p1", actionsLeft: 1 } as TableView["activation"],
    action: {
      ...v.action!, activeSeat: "p1", groupId: "bg0", figureId: "bf0", actionsLeft: 1, movementPoints: 4, waitingFor: null,
      available: [{ id: "walk", type: "figure.move", label: "花费移动点", enabled: true, cellOptions: spots, moveCosts: spots.map((s) => ({ cost: cost(s), difficultExtra: 0, enemyExtra: 0 })), ...(turn ? { rotationOptions: [[9, 4]] as [number, number][], rotationCosts: [1] } : {}) }],
    },
  };
}

/** 站到 (x, y) 打得到四格内的英雄，扑得到两格内的。 */
export function landingOf(v: TableView, x: number, y: number): LandingTargets {
  const near = (n: number) => v.figures.filter((f) => f.owner === "p2" && f.x !== null && !f.defeated && Math.max(x - f.x, f.x - x - 1, y - f.y!, f.y! - y - 1) <= n).map((f) => f.id);
  return { viewOrder: v.viewOrder ?? 0, attackTargetIds: near(3), effects: [{ id: "pounce", label: "扑击", targetIds: near(5) }] };
}

/**
 * 飞船停在斥候旁边，占四格，登上去就赢。far 是还没走到、仓里人也太多；near 是现在就能做、但不是一步就赢；win 是再做一步就赢，只剩一个行动。
 * 护卫站在能走的格子前面：立体地图上他身后那格也要点得到。
 */
export type GoalStage = "far" | "near" | "win";
export function goalView(you: Seat, stage: GoalStage): TableView {
  const v = missionView(you);
  const target = { kind: "token" as const, id: "ship" };
  const lacks: Shortfall[] = [
    { kind: "count", current: 3, limit: 2, missing: 1, regionId: "bay", regionLabel: "机库", seat: "p1" },
    { kind: "distance", current: 5, limit: 1, missing: 4 },
  ];
  const row: ObjectiveInteraction = {
    objective: true, objectiveId: "leave", seat: "p2", figureId: "mf0", label: "登上运输艇", target,
    enabled: stage !== "far", distance: stage === "far" ? 5 : 1, shortfalls: stage === "far" ? lacks : [], ...(stage === "win" ? { wins: true as const } : {}),
  };
  const interact: ActionOption = stage === "far"
    ? { id: "interact", type: "interact", label: "互动", enabled: false, reason: "附近没有能互动的目标", reasonKind: "range" }
    : {
        id: "interact", type: "interact", label: "互动", enabled: true, objective: true, objectiveTargetIds: ["ship"],
        targetIds: stage === "near" ? ["ship", "box"] : ["ship"], targetLabels: { ship: "登上运输艇", box: "领取物资箱" },
        ...(stage === "win" ? { wins: true as const, winningTargetIds: ["ship"] } : {}),
      };
  const [x, y] = stage === "far" ? [8, 2] : [4, 2];
  const hull = [[0, 0], [1, 0], [0, 1], [1, 1]].map(([a, b], i): Token => ({
    id: i ? `ship-${i}` : "ship", ...(i ? { attackTargetId: "ship" } : {}), defId: null, label: "运输艇", color: "#d8a13a", x: x + a, y: y + b, faceUp: true, owner: null,
  }));
  const box: Token = { id: "box", defId: "t-crate", label: "物资箱", color: "#e8b14a", x: 2, y: 4, faceUp: true, owner: null, kind: "crate" };
  const walk = walkView(4).action!.available.find((o) => o.type === "figure.move")!;
  const rest: ActionOption = { id: "rest", type: "rest", label: "休息", enabled: true };
  return {
    ...v,
    rolls: [],
    tokens: [...hull, ...(stage === "near" ? [box] : [])],
    figures: v.figures.map((f) => (f.id === "mf1" ? { ...f, x: 4, y: 6 } : f)),
    activation: { ...v.activation!, actionsLeft: stage === "win" ? 1 : 2 },
    action: {
      ...v.action!, actionIndex: stage === "win" ? 1 : 0, actionsLeft: stage === "win" ? 1 : 2, movementPoints: stage === "near" ? 0 : 4,
      objectiveInteractions: [row], targetDistances: { ship: row.distance! },
      available: you === "p2" ? [{ id: "move", type: "move", label: "移动", enabled: true }, interact, rest, ...(stage === "near" ? [] : [walk]), { id: "end", type: "endActivation", label: "结束激活", enabled: true }] : [],
    },
    // 顺带看清单：far 手上五箱、只记了三箱，near 三箱都花掉了。
    story: { ...v.story!, ...(stage === "win" ? {} : { supplyCrates: { ...v.story!.supplyCrates!, total: stage === "far" ? 5 : 0 } }), progress: undefined, objectives: [{ id: "leave", seat: "p2", text: "机库里的敌人不超过 2 名时，登上运输艇撤离。", counts: [{ kind: "inside", label: "区内单位", seat: "p1", regionLabel: "机库", current: stage === "far" ? 3 : 2, target: 2, op: "lte", direction: "down", missing: stage === "far" ? 1 : 0 }] }, v.story!.objectives.find((o) => o.seat === "p1")!] },
  };
}

/** 登上去就结束；换移动点就少一个行动，那件事也做不成了。 */
export function goalOp(v: TableView, op: Op): TableView | null {
  const text = op.type === "interact" ? "斥候·阿诺 登上运输艇" : op.type === "action.move" ? "斥候·阿诺 获得 4 点移动" : null;
  if (!text) return null;
  const left = v.action!.actionsLeft - 1;
  const log = [...v.log, { seq: v.seq + 1, batchId: `b${v.seq + 1}`, at: "2026-12-31T19:00:00+08:00", seat: v.you, text, undone: false }];
  return {
    ...v, seq: v.seq + 1, log, activation: { ...v.activation!, actionsLeft: left },
    action: { ...v.action!, actionsLeft: left, objectiveInteractions: [], movementPoints: v.action!.movementPoints + (op.type === "action.move" ? 4 : 0), available: v.action!.available.filter((o) => ["figure.move", "endActivation"].includes(o.type)) },
  };
}

/** 撤销请求的来回：只改请求和结果，桌面不动。 */
export function undoOp(v: TableView, op: Op): TableView | null {
  const ask = v.undoRequest;
  const next = { ...v, viewOrder: (v.viewOrder ?? v.seq) + 1, undoResult: undefined };
  if (op.type === "undo") {
    const at = v.undoPoints?.findIndex((t) => t.id === op.undoTargetId) ?? -1;
    if (at > 0) return { ...next, undoRequest: { requestId: `ask${next.viewOrder}`, requester: v.you!, targetId: v.undoPoints![at].id, summary: `撤销 ${at + 1} 步`, steps: at + 1, seq: v.undoPoints![at].seq } };
    return { ...next, undoRequest: { requestId: `ask${next.viewOrder}`, requester: v.you!, targetId: v.undoTarget?.id ?? "", summary: v.log.at(-1)?.text ?? "上一步操作" } };
  }
  if (!ask || (op.type !== "undo.answer" && op.type !== "undo.cancel")) return null;
  const status = op.type === "undo.cancel" ? ("cancelled" as const) : op.accept ? ("accepted" as const) : ("declined" as const);
  return { ...next, undoRequest: undefined, ...(ask.requester === v.you ? { undoResult: { requestId: ask.requestId, status } } : {}) };
}

/** 指挥官方正要放一架占两格的机枪：同一格可能横竖都放得下，看整个底座的预览和换朝向。 */
export function landView(): TableView {
  const v = missionView("p1");
  const full = new Set([...v.figures.map((f) => `${f.x},${f.y}`), "12,6", "13,6"]);
  const fits = ([w, h]: [number, number]) =>
    Array.from({ length: 24 }, (_, i) => ({ x: 8 + (i % 6), y: 4 + Math.floor(i / 6), w, h })).filter((b) =>
      Array.from({ length: w * h }, (_, i) => [b.x + (i % w), b.y + Math.floor(i / w)]).every(([x, y]) => x < 14 && y < 7 && !full.has(`${x},${y}`)),
    );
  const options = [...fits([2, 1]), ...fits([1, 2])].map((b) => ({ id: `${b.x},${b.y}${b.h > b.w ? ":turn" : ""}`, label: `第 ${b.y + 1} 行第 ${b.x + 1} 列`, cell: { x: b.x, y: b.y }, w: b.w, h: b.h }));
  return {
    ...v,
    activation: null,
    rolls: [],
    action: {
      ...v.action!, figureId: null, groupId: null, activationId: null, waitingFor: "p1", available: [],
      choice: { id: "land", kind: "story.placeCell", prompt: "选择重装兵的落点", waitText: "选重装兵的落点", optionCount: options.length, options, placement: { figureId: "f4", figureLabel: "重装兵 1", index: 1, total: 1, selectedCells: [] } },
    },
  };
}

/** 开局选开放组：六十来张，头两种共两张（一种已经用掉一张），有一种用完了，另有两种共用一个名额。 */
export function openGroupsView(): TableView {
  const v = missionView("p1");
  const names = ["巡逻兵", "重装兵", "侦察机", "机枪组", "破门手", "工兵", "督战官", "狙击手", "猎犬", "火炮车"];
  const units = Array.from({ length: 60 }, (_, i): UnitDef => ({
    id: `og${i}`, name: `${names[i % 10]}${i >= 10 ? `·${"甲乙丙丁戊"[Math.floor(i / 10) - 1]}` : ""}`, side: "p1", figures: 1 + (i % 3), size: { w: 1, h: 1 }, health: 3 + (i % 9), speed: 3 + (i % 3),
    defense: ["def-armor"], attack: { type: i % 4 ? "ranged" : "melee", dice: i % 2 ? ["atk-heavy", "atk-precise"] : ["atk-precise"] }, surges: [], cost: 2 + (i % 11),
  }));
  for (const u of units) if (!missionPackage.units.some((x) => x.id === u.id)) missionPackage.units.push(u);
  // 最前面两种本关用掉过：一种还剩一张，一种用完了。第五、六种合占一个名额，前一种能带 3 份。
  const candidates = units.filter((_, i) => i !== 11).map((u, i) => ({ unitDefId: u.id, cost: u.cost, remaining: i === 1 ? 2 : i === 4 ? 3 : 1, total: i < 2 ? 2 : i === 4 ? 3 : 1, shared: i === 4 || i === 5 }));
  const unavailable = [{ unitDefId: "og11", cost: units[11].cost, total: 2, reason: "本关已用完 2 张" }];
  return {
    ...v,
    activation: null,
    rolls: [],
    action: {
      ...v.action!, figureId: null, groupId: null, activationId: null, waitingFor: "p1", available: [],
      choice: { id: "groups", kind: "story.openGroups", prompt: "选择开放组", waitText: "选开放组", optionCount: 1, options: [{ id: "confirm", label: "确认开放组" }], openGroups: { count: 3, candidates, unavailable } },
    },
  };
}
