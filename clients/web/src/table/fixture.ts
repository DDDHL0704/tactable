// 本地样例：没有后端时（#/fixture）用来看桌面界面。内容全部是原创占位，不对应任何现成游戏。
// 本地只模拟少数几个操作，真实规则和日志以后端为准。

import type { AttackTarget, ChoiceView, ContentPackage, DeploymentOption, Figure, LogEntry, Op, Result, Seat, TableView } from "../api/types";
import { otherSeat } from "../api/types";
import { canActivate, faceOf, maxHealth } from "./activation";

export const fixturePackage: ContentPackage = {
  id: "demo",
  name: "演示内容",
  version: 1,
  dice: [
    { id: "atk-heavy", name: "重击", color: "#c4473a", pool: "attack",
      faces: [{ damage: 1 }, { damage: 2 }, { damage: 2, surge: 1 }, { damage: 3 }, { damage: 1, surge: 1 }, { damage: 2 }] },
    { id: "atk-precise", name: "精准", color: "#3d7fd1", pool: "attack",
      faces: [{ accuracy: 2, damage: 1 }, { accuracy: 3 }, { accuracy: 4, surge: 1 }, { accuracy: 5, damage: 1 }, { accuracy: 3, damage: 1 }, { accuracy: 2, surge: 1 }] },
    { id: "def-armor", name: "护甲", color: "#5b6270", pool: "defense",
      faces: [{ block: 1 }, { block: 1 }, { block: 2 }, { evade: 1 }, {}, { block: 1, evade: 1 }] },
    { id: "def-agile", name: "灵巧", color: "#d6d8dc", pool: "defense",
      faces: [{ evade: 1 }, {}, { block: 1 }, { dodge: 1 }, { evade: 1 }, { block: 1 }] },
  ],
  conditions: [
    { id: "stun", name: "眩晕", color: "#8e6bd1" },
    { id: "weak", name: "虚弱", color: "#c98b3a" },
    { id: "bleed", name: "流血", color: "#c4473a" },
    { id: "focus", name: "专注", color: "#3fae7a" },
    { id: "hidden", name: "隐匿", color: "#6b7a90" },
  ],
  units: [
    { id: "u-assault", name: "突击兵", side: "p1", figures: 3, size: { w: 1, h: 1 }, health: 4, speed: 4,
      defense: ["def-armor"], attack: { type: "ranged", dice: ["atk-precise", "atk-heavy"] },
      surges: [{ cost: 1, damage: 1 }, { cost: 1, pierce: 1 }], cost: 6, reinforceCost: 2 },
    { id: "u-heavy", name: "重装兵", side: "p1", figures: 1, size: { w: 1, h: 1 }, health: 9, speed: 3,
      defense: ["def-armor"], attack: { type: "melee", dice: ["atk-heavy", "atk-heavy"] },
      surges: [{ cost: 1, pierce: 2 }, { cost: 1, text: "附加眩晕" }], cost: 8 },
    { id: "u-raider", name: "游击手", side: "p2", figures: 2, size: { w: 1, h: 1 }, health: 5, speed: 5, strain: 4,
      defense: ["def-agile"], attack: { type: "ranged", dice: ["atk-precise", "atk-precise"] },
      surges: [{ cost: 1, damage: 1 }], cost: 7 },
    { id: "u-scout", name: "侦察兵", side: "p2", figures: 2, size: { w: 1, h: 1 }, health: 3, speed: 5,
      defense: ["def-agile"], attack: { type: "ranged", dice: ["atk-precise"] },
      surges: [{ cost: 1, text: "附加专注" }], cost: 4 },
    // 战役样例的英雄：负伤面只改耐力、速度和攻击骰，生命照健康面（省略的字段取健康面）。
    { id: "u-ranger", name: "巡逻兵", side: "p2", figures: 1, size: { w: 1, h: 1 }, health: 10, speed: 4, strain: 4,
      defense: ["def-agile"], attack: { type: "ranged", dice: ["atk-precise", "atk-heavy"] },
      surges: [{ cost: 1, damage: 1 }], cost: 0, textZh: "警戒：相邻友方被攻击时，可受到 1 疲劳，让攻击方重掷 1 颗骰。",
      attributes: { strength: ["atk-heavy"], insight: ["atk-precise", "atk-precise"], tech: ["atk-precise"] },
      wounded: { speed: 3, strain: 3, attack: { type: "ranged", dice: ["atk-precise"] }, surges: [],
        attributes: { strength: ["atk-heavy"], insight: ["atk-precise"], tech: ["atk-precise"] }, textZh: "警戒（负伤）：相邻友方被攻击时，可受到 2 疲劳，让攻击方重掷 1 颗骰。" } },
  ],
  cards: [
    { id: "c-rush", name: "快速推进", deck: "command", cost: 1, text: "一名友方棋子获得 2 点移动。" },
    { id: "c-cover", name: "火力压制", deck: "command", cost: 2, text: "下一次攻击加 1 颗防御骰。" },
    // 补给牌（第 12 节）：领补给箱抽到，只在本任务用。
    { id: "c-medkit", name: "急救包", deck: "supply", cost: 0, text: "恢复 3 点生命，然后弃掉。" },
    { id: "c-flare", name: "信号弹", deck: "supply", cost: 0, text: "本回合一名友方棋子的攻击加 1 颗骰子。" },
    { id: "c-intel", name: "截获的名单", deck: "supply", cost: 0, text: "看指挥官方手里的部署牌，然后弃掉这张牌。" },
    { id: "c-scope", name: "瞄准镜", deck: "item", cost: 0, text: "攻击时可以重掷 1 颗骰子。" },
  ],
  tokens: [
    { id: "t-crate", name: "物资箱", color: "#e8b14a" },
    { id: "t-terminal", name: "终端", color: "#4fc1c9", attackable: { health: 4 } },
  ],
  maps: [],
  scenarios: [],
};

const map = {
  id: "demo-map-1",
  name: "演示地图",
  width: 16,
  height: 11,
  terrain: [
    "..........______",
    "..........______",
    "...##.....______",
    "...##..~~.......",
    "......~~~.......",
    "x.............##",
    "x.......##....##",
    "........##......",
    ".....~~.........",
    "______.....~~...",
    "______..........",
  ],
  edges: [
    { id: "v:10,3", kind: "wall" as const },
    // 锁着、能攻击的门（第 12 节），另一扇是普通门。
    { id: "v:10,4", kind: "door" as const, open: false, locked: true, attackable: { health: 6 }, health: 6, damage: 2 },
    { id: "v:10,5", kind: "wall" as const },
    { id: "v:10,6", kind: "wall" as const },
    { id: "h:2,6", kind: "wall" as const },
    { id: "h:3,6", kind: "wall" as const },
    { id: "h:4,6", kind: "wall" as const },
    { id: "h:5,6", kind: "door" as const, open: false },
    { id: "h:12,8", kind: "blocking" as const },
    { id: "h:13,8", kind: "blocking" as const },
    // 只挡移动的不可通行边（#329），画成虚线。
    { id: "h:6,2", kind: "impassable" as const },
    { id: "h:7,2", kind: "impassable" as const },
  ],
};
fixturePackage.maps.push(map);
fixturePackage.scenarios.push({ id: "s1", name: "演示场景", mapId: map.id });

const fig = (id: string, groupId: string, owner: "p1" | "p2", unitDefId: string, label: string, x: number | null, y: number | null, damage = 0) => ({
  id, groupId, owner, unitDefId, label, x, y, w: 1, h: 1, damage, strain: 0, conditions: [] as string[], flags: {}, defeated: false,
});

export const fixtureView: TableView = {
  roomId: "fixture",
  code: "DEMO",
  name: "本地样例",
  mode: "skirmish",
  packageId: "demo",
  scenarioId: "s1",
  seq: 3,
  round: 2,
  initiative: "p1",
  // 轮到谁（#104）：红方刚激活完重装兵，交给蓝方。
  activationTurn: "p2",
  you: "p1",
  seats: {
    p1: { label: "红方", playerId: "me", nickname: "我", connected: true },
    p2: { label: "蓝方", playerId: "friend", nickname: "朋友", connected: true },
  },
  map,
  groups: [
    // 激活标记照契约第 8 节：游击手有 2 个标记（像两名英雄的战役），其余 1 个。
    { id: "g1", owner: "p1", unitDefId: "u-assault", label: "突击兵", activated: false, activationTokens: 2, activationsUsed: 0, figureIds: ["f1", "f2", "f3"] },
    { id: "g2", owner: "p1", unitDefId: "u-heavy", label: "重装兵", activated: true, activationTokens: 1, activationsUsed: 1, figureIds: ["f4"] },
    // 游击手当作已登记的英雄组（heroId），用来看领补给箱和英雄区里的补给牌。
    { id: "g3", owner: "p2", unitDefId: "u-raider", label: "游击手", activated: false, activationTokens: 2, activationsUsed: 1, figureIds: ["f5", "f6"], heroId: "h1" },
    { id: "g4", owner: "p2", unitDefId: "u-scout", label: "侦察兵", activated: false, activationTokens: 1, activationsUsed: 0, figureIds: ["f7", "f8"] },
  ],
  figures: [
    fig("f1", "g1", "p1", "u-assault", "1", 1, 1),
    fig("f2", "g1", "p1", "u-assault", "2", 2, 1, 2),
    fig("f3", "g1", "p1", "u-assault", "3", null, null),
    fig("f4", "g2", "p1", "u-heavy", "1", 3, 8, 3),
    fig("f5", "g3", "p2", "u-raider", "1", 13, 8),
    fig("f6", "g3", "p2", "u-raider", "2", 14, 9, 1),
    fig("f7", "g4", "p2", "u-scout", "1", 12, 3),
    fig("f8", "g4", "p2", "u-scout", "2", 14, 4),
  ],
  tokens: [
    { id: "k1", defId: "t-crate", label: "物资箱", color: "#e8b14a", x: 7, y: 5, faceUp: true, owner: null, kind: "crate" },
    // 终端和游击手 1 同格，两个都要能点到。
    { id: "k2", defId: "t-terminal", label: "终端", color: "#4fc1c9", x: 13, y: 8, faceUp: true, owner: null, health: 4, damage: 1 },
  ],
  zones: [
    { id: "z-p1-deck", owner: "p1", kind: "deck", name: "牌库", visibility: "none", count: 11, cards: [] },
    { id: "z-p1-hand", owner: "p1", kind: "hand", name: "手牌", visibility: "owner", count: 2,
      cards: [{ id: "c1", defId: "c-rush", faceUp: true, exhausted: false }, { id: "c2", defId: "c-cover", faceUp: true, exhausted: false }] },
    { id: "z-p2-deck", owner: "p2", kind: "deck", name: "牌库", visibility: "none", count: 12, cards: [] },
    { id: "p2-play", owner: "p2", kind: "play", name: "场上", visibility: "all", count: 0, cards: [] },
    { id: "supply-deck", owner: null, kind: "deck", name: "补给牌", visibility: "none", count: 5, cards: [] },
    { id: "p2-hero-h1", owner: "p2", kind: "play", name: "游击手", visibility: "all", count: 1,
      cards: [{ id: "c6", defId: "c-medkit", faceUp: true, exhausted: false, supply: true }] },
    { id: "z-p2-discard", owner: "p2", kind: "discard", name: "弃牌堆", visibility: "all", count: 0, cards: [] },
    { id: "z-p2-hand", owner: "p2", kind: "hand", name: "手牌", visibility: "owner", count: 3,
      cards: [{ id: "c3", defId: null, faceUp: false, exhausted: false }, { id: "c4", defId: null, faceUp: false, exhausted: false }, { id: "c5", defId: null, faceUp: false, exhausted: false }] },
  ],
  trackers: [
    { id: "vp-p1", name: "胜利分", owner: "p1", value: 7 },
    { id: "vp-p2", name: "胜利分", owner: "p2", value: 4 },
  ],
  rolls: [],
  log: [
    { seq: 1, at: "2026-12-07T19:00:00+08:00", seat: "p1", text: "红方 移动 突击兵 1 到 (1,1)，花费 3 点", undone: false },
    { seq: 2, at: "2026-12-07T19:01:00+08:00", seat: "p2", text: "蓝方 对 重装兵 1 造成 3 点伤害", undone: false },
    { seq: 3, at: "2026-12-07T19:02:00+08:00", seat: "p1", text: "红方 标记 重装兵 已激活", undone: false },
  ],
  chat: [],
};

/**
 * 战役版样例（#/fixture/campaign）：英雄方先手、有威胁值，一轮分激活阶段和状态阶段；游击手当英雄（有耐力），用来看疲劳和休息。
 */
export const fixtureCampaignView: TableView = {
  ...fixtureView,
  mode: "campaign",
  initiative: "p2",
  phase: "activation",
  activationTurn: "p2",
  trackers: [
    { id: "threat", name: "威胁值", owner: "p1", value: 3 },
    { id: "threat-level", name: "威胁等级", owner: "p1", value: 2 },
  ],
  // 巡逻兵是英雄（heroId），伤害 8/10，再挨一下就要确认负伤；负伤后再满伤就退出，个人牌停用。
  // 状态阶段的部署和增援（#106）：重装兵 2 组整组在备战区，可部署；突击兵 3 号被击败，可增援。
  groups: [
    ...fixtureView.groups,
    { id: "g5", owner: "p2", unitDefId: "u-ranger", label: "巡逻兵", activated: false, activationTokens: 2, activationsUsed: 0, figureIds: ["f9"], heroId: "h2" },
    { id: "g6", owner: "p1", unitDefId: "u-heavy", label: "重装兵", activated: false, activationTokens: 1, activationsUsed: 0, figureIds: ["f10"] },
  ],
  figures: [
    ...fixtureView.figures.map((f) => (f.id === "f3" ? { ...f, defeated: true } : f)),
    fig("f9", "g5", "p2", "u-ranger", "1", 12, 8, 8),
    fig("f10", "g6", "p1", "u-heavy", "2", null, null),
  ],
  zones: [
    ...fixtureView.zones,
    { id: "p2-hero-h2", owner: "p2", kind: "play", name: "巡逻兵", visibility: "all", count: 1, cards: [{ id: "c7", defId: "c-scope", faceUp: true, exhausted: false, heroId: "h2" }] },
  ],
};

/** 状态阶段的部署栏（#/fixture/campaign/deploy）：减到 0、减了一半、怎么付还要选、原价各一组，另有一组能增援。减费只管头一次，部署过一组后都回到原价。 */
const reserve: [string, string, string, DeploymentOption][] = [
  ["g6", "u-heavy", "重装兵", { groupId: "g6", kind: "deploy", cost: 8, actualCost: 0 }],
  ["g7", "u-assault", "突击兵 2 组", { groupId: "g7", kind: "deploy", cost: 6, actualCost: 3 }],
  ["g8", "u-heavy", "重装兵 2 组", { groupId: "g8", kind: "deploy", cost: 8, costPending: true }],
  ["g9", "u-assault", "突击兵 3 组", { groupId: "g9", kind: "deploy", cost: 6, actualCost: 6 }],
];
export const fixtureDeployView: TableView = {
  ...fixtureCampaignView,
  phase: "status",
  activationTurn: null,
  trackers: fixtureCampaignView.trackers.map((t) => (t.id === "threat" ? { ...t, value: 12 } : t)),
  groups: [
    ...fixtureCampaignView.groups.filter((g) => g.id !== "g6"),
    ...reserve.map(([id, unitDefId, label]) => ({ id, owner: "p1" as const, unitDefId, label, activated: false, activationTokens: 1, activationsUsed: 0, figureIds: [`${id}-1`] })),
  ],
  figures: [...fixtureCampaignView.figures.filter((f) => f.groupId !== "g6"), ...reserve.map(([id, unitDefId]) => fig(`${id}-1`, id, "p1", unitDefId, "1", null, null))],
  statusDeployment: { candidates: [...reserve.map((r) => r[3]), { groupId: "g1", kind: "reinforce", cost: 2, actualCost: 2 }] },
};

/**
 * 插入行动样例（#/fixture/inserted，#323 的 moveThenAttack）：红方重装兵 1 可以先移动再近战攻击。
 * 选项照服务器的样子给：原地攻击（旁边有敌人才有）、每个可停的格子（cell:x:y）、跳过。
 * 移动后按新位置找相邻的敌人：两个以上给攻击目标待选，一个就直接掷骰，没有就结束。
 * 只为看界面：移动按格数算，不算地形代价和墙。蓝方侦察兵 2 在重装兵旁边，侦察兵 1 隔两格。
 */
const INSERTED = { figureId: "f4", points: 3 };

const insertedBase: TableView = {
  ...fixtureView,
  activationTurn: "p1",
  figures: fixtureView.figures.map((f) => (f.id === "f7" ? { ...f, x: 6, y: 7 } : f.id === "f8" ? { ...f, x: 4, y: 7 } : f)),
};

export const fixtureInsertedView: TableView = {
  ...insertedBase,
  action: {
    phase: "activation", activeSeat: "p1", activationId: null, groupId: null, figureId: null, actionIndex: 0,
    actionsLeft: 0, movementPoints: 0, strainMoveUses: 0, available: [], waitingFor: "p1", choice: insertedChoice(insertedBase),
  },
};

function figureLabel(v: TableView, f: Figure) {
  return `${v.groups.find((g) => g.id === f.groupId)?.label ?? ""} ${f.label}`.trim();
}

function adjacentFoes(v: TableView, f: Figure) {
  return v.figures.filter((o) => o.owner !== f.owner && !o.defeated && o.x !== null && o.y !== null && Math.max(Math.abs(o.x - f.x!), Math.abs(o.y - f.y!)) === 1);
}

function insertedChoice(v: TableView): ChoiceView {
  const f = v.figures.find((x) => x.id === INSERTED.figureId)!;
  const cells: { id: string; label: string }[] = [];
  for (let y = f.y! - INSERTED.points; y <= f.y! + INSERTED.points; y++)
    for (let x = f.x! - INSERTED.points; x <= f.x! + INSERTED.points; x++) {
      const free = v.map.terrain[y]?.[x] === "." && !v.figures.some((o) => o.x === x && o.y === y && !o.defeated);
      if (free) cells.push({ id: `cell:${x}:${y}`, label: `移动到第 ${y + 1} 行第 ${x + 1} 列` });
    }
  const options = [...(adjacentFoes(v, f).length ? [{ id: "attack", label: "原地攻击" }] : []), ...cells, { id: "pass", label: "跳过" }];
  return { id: "fx-inserted", kind: "action.inserted", prompt: `${figureLabel(v, f)} 可以插入行动`, optionCount: options.length, options };
}

/** 本地样例的攻击掷骰：伤害减格挡算净伤害，有大防御就未命中；不看距离。 */
function attackRoll(v: TableView, attackerFigureId: string, target: AttackTarget, attackDice: string[], defenseDice: string[]) {
  const pool = [...attackDice.map((d) => ["attack", d] as const), ...defenseDice.map((d) => ["defense", d] as const)];
  const dice = pool.map(([p, dieId]) => ({ dieId, pool: p, face: Math.floor(Math.random() * 6), rerolled: false }));
  // 照契约分池求和：攻击骰算伤害和电，防御骰算格挡、抗电和大防御。
  const sum = (pool: "attack" | "defense", k: "damage" | "surge" | "block" | "evade" | "dodge") =>
    dice.filter((d) => d.pool === pool).reduce((n, d) => n + (fixturePackage.dice.find((x) => x.id === d.dieId)?.faces[d.face]?.[k] ?? 0), 0);
  const [damage, surge] = [sum("attack", "damage"), sum("attack", "surge")];
  const [block, evade, dodge] = [sum("defense", "block"), sum("defense", "evade"), sum("defense", "dodge")];
  v.rolls = [
    ...v.rolls,
    {
      id: `r${v.seq + 1}`, seq: v.seq + 1, seat: v.you ?? "p1", kind: "attack", label: null,
      attackerFigureId, targetFigureId: target.kind === "figure" ? target.id : null, target,
      measure: null, dice,
      modifiers: { damage: 0, surge: 0, accuracy: 0, block: 0, evade: 0, pierce: 0, surgeSpent: 0, notes: [] },
      tally: { damage, surge, accuracy: 0, block, evade, dodge, netSurge: Math.max(0, surge - evade), netDamage: Math.max(0, damage - block), hit: dodge === 0 },
      applied: false,
    },
  ];
}

/** 插入行动接着攻击：按当前位置找相邻敌人，返回下一个待选（没有就是 null）。 */
function insertedAttack(v: TableView, f: Figure, log: (text: string) => void): ChoiceView | null {
  const foes = adjacentFoes(v, f);
  if (foes.length === 0) {
    log(`${figureLabel(v, f)} 旁边没有能攻击的目标，插入行动结束`);
    return null;
  }
  if (foes.length === 1) {
    rollInserted(v, f, foes[0], log);
    return null;
  }
  // 服务器的攻击目标待选：选项编号是候选序号，标签带零基坐标，界面按坐标在地图上画准星。
  const options = foes.map((o, i) => ({ id: String(i), label: `${figureLabel(v, o)}（${o.x}，${o.y}）` }));
  return { id: "fx-attack-target", kind: "attack.target", prompt: "请选择攻击目标", optionCount: options.length, options };
}

function rollInserted(v: TableView, f: Figure, foe: Figure, log: (text: string) => void) {
  const unit = (x: Figure) => fixturePackage.units.find((u) => u.id === x.unitDefId);
  attackRoll(v, f.id, { kind: "figure", id: foe.id }, unit(f)?.attack.dice ?? [], unit(foe)?.defense ?? []);
  log(`${figureLabel(v, f)} 攻击 ${figureLabel(v, foe)}`);
}

/** 本地样例：伤害到了生命上限、还没确认击败的第一个棋子（服务器的 pendingDefeat）。 */
function pendingOf(v: TableView): TableView["pendingDefeat"] {
  const f = v.figures.find((x) => !x.defeated && x.x !== null && x.damage >= maxHealth(x, faceOf(fixturePackage.units.find((u) => u.id === x.unitDefId), x)));
  return f ? { figureId: f.id } : null;
}

/** 本地样例：状态阶段 p1 能部署的组（整组在备战区）和能增援的组（有增援费、还有棋子在场、有被击败的），都按原价，付不起的不列。 */
function statusDeploymentOf(v: TableView): TableView["statusDeployment"] {
  if (v.mode !== "campaign" || v.phase !== "status" || v.you !== "p1") return undefined;
  const figs = (g: TableView["groups"][number]) => g.figureIds.map((id) => v.figures.find((f) => f.id === id)!).filter(Boolean);
  const unit = (g: TableView["groups"][number]) => fixturePackage.units.find((u) => u.id === g.unitDefId);
  const mine = v.groups.filter((g) => g.owner === "p1" && !g.heroId);
  const threat = v.trackers.find((t) => t.id === "threat")?.value ?? 0;
  const candidates = mine.flatMap((g): DeploymentOption[] => {
    const [on, off] = [figs(g).some((f) => f.x !== null && !f.defeated), figs(g).some((f) => f.defeated)];
    const cost = on ? (off ? unit(g)?.reinforceCost : null) : off ? null : unit(g)?.cost;
    return cost != null && cost <= threat ? [{ groupId: g.id, kind: on ? "reinforce" : "deploy", cost, actualCost: cost }] : [];
  });
  return { candidates };
}

/** 本地样例的自动摆放：从左上角起找空地面格（不按部署区，只为看界面）。 */
function freeCells(v: TableView, n: number): { x: number; y: number }[] {
  const out: { x: number; y: number }[] = [];
  for (let y = 0; y < v.map.height && out.length < n; y++)
    for (let x = 0; x < v.map.width && out.length < n; x++)
      if (v.map.terrain[y]?.[x] === "." && !v.figures.some((f) => f.x === x && f.y === y && !f.defeated)) out.push({ x, y });
  return out;
}

/** 本地样例里的操作，做完顺带更新满伤提示和状态阶段的部署候选。 */
export function applyFixtureOp(view: TableView, op: Op): { view: TableView; result: Result } {
  const r = applyOp(view, op);
  if (r.result.ok) {
    r.view.pendingDefeat = pendingOf(r.view);
    r.view.statusDeployment = statusDeploymentOf(r.view);
  }
  return r;
}

/** 本地样例的交棒（#104）：优先给 prefer，它没有能激活的组就给对方，双方都没有就是 null。 */
function turnFor(v: TableView, prefer: Seat): Seat | null {
  const has = (s: Seat) => v.groups.some((g) => g.owner === s && canActivate(v, g));
  return has(prefer) ? prefer : has(otherSeat(prefer)) ? otherSeat(prefer) : null;
}

/** 本地样例里的极简操作，只为看界面反馈；不校验规则。 */
function applyOp(view: TableView, op: Op): { view: TableView; result: Result } {
  const v: TableView = structuredClone(view);
  const seatLabel = v.you ? v.seats[v.you].label : "旁观";
  const log = (text: string, kind?: LogEntry["kind"], changes?: LogEntry["changes"]) => {
    v.seq += 1;
    v.log = [...v.log, { seq: v.seq, at: new Date().toISOString(), seat: v.you, text: `${seatLabel} ${text}`, undone: false, ...(kind ? { kind } : {}), ...(changes ? { changes } : {}) }];
  };
  const figure = (id: unknown) => v.figures.find((f) => f.id === id);
  const object = (t: AttackTarget) => (t.kind === "token" ? v.tokens.find((x) => x.id === t.id) : t.kind === "door" ? v.map.edges.find((x) => x.id === t.id) : undefined);
  switch (op.type) {
    case "figure.move": {
      const f = figure(op.figureId);
      if (!f) break;
      f.x = op.x as number | null;
      f.y = op.y as number | null;
      if ((op.path as { rotate?: boolean }[] | undefined)?.at(-1)?.rotate) [f.w, f.h] = [f.h, f.w];
      log(f.x === null ? `把 ${f.label} 放回备战区` : `移动 ${f.label} 到 (${f.x},${f.y})`);
      return { view: v, result: { ok: true, seq: v.seq } };
    }
    case "figure.adjust": {
      const f = figure(op.figureId);
      if (!f) break;
      f.damage = Math.max(0, f.damage + ((op.damage as number) ?? 0));
      f.strain = Math.max(0, f.strain + ((op.strain as number) ?? 0));
      const add = (op.conditionsAdd as string[] | undefined) ?? [];
      const remove = (op.conditionsRemove as string[] | undefined) ?? [];
      f.conditions = [...f.conditions.filter((c) => !remove.includes(c)), ...add.filter((c) => !f.conditions.includes(c))];
      log(`调整 ${f.label}`);
      return { view: v, result: { ok: true, seq: v.seq } };
    }
    case "figure.defeat": {
      const f = figure(op.figureId);
      if (!f) break;
      f.defeated = true;
      f.x = null;
      f.y = null;
      log(`击败 ${f.label}`);
      return { view: v, result: { ok: true, seq: v.seq } };
    }
    case "group.setActivated": {
      const g = v.groups.find((x) => x.id === op.groupId);
      if (!g) break;
      const tokens = g.activationTokens ?? 1;
      g.activationsUsed = Math.max(0, Math.min(tokens, (g.activationsUsed ?? 0) + (op.activated ? 1 : -1)));
      g.activated = g.activationsUsed >= tokens;
      if (g.activated && v.activation?.groupId === g.id) v.activation = null;
      log(`标记 ${g.label} 已用 ${g.activationsUsed}/${tokens}`);
      return { view: v, result: { ok: true, seq: v.seq } };
    }
    case "group.setActivationTokens": {
      const g = v.groups.find((x) => x.id === op.groupId);
      if (!g) break;
      g.activationTokens = Math.max(1, Math.min(3, op.tokens as number));
      g.activationsUsed = Math.min(g.activationsUsed ?? 0, g.activationTokens);
      g.activated = g.activationsUsed >= g.activationTokens;
      log(`${g.label} 激活标记改为 ${g.activationTokens}`);
      return { view: v, result: { ok: true, seq: v.seq } };
    }
    case "activation.start": {
      const g = v.groups.find((x) => x.id === op.groupId);
      if (!g || g.owner === "neutral" || v.activation || g.activated || v.phase === "status") return { view, result: { ok: false, error: "现在不能开始激活这一组" } };
      if (v.activationTurn !== undefined && v.activationTurn !== g.owner) return { view, result: { ok: false, error: "还没轮到这一方激活" } };
      // 按棋子记行动（#100）：指定的棋子先行动，没指定就取组里第一个在地图上、没被击败的。
      const ready = g.figureIds.filter((id) => {
        const f = figure(id);
        return f && !f.defeated && f.x !== null;
      });
      const first = typeof op.figureId === "string" && ready.includes(op.figureId) ? op.figureId : (ready[0] ?? null);
      v.activation = { groupId: g.id, seat: g.owner, figureId: first, actionsLeft: 2, doneFigureIds: [] };
      log(`${g.label} 开始激活`);
      return { view: v, result: { ok: true, seq: v.seq } };
    }
    case "activation.figure": {
      const a = v.activation;
      if (!a) break;
      if (a.figureId) a.doneFigureIds = [...(a.doneFigureIds ?? []), a.figureId];
      a.figureId = op.figureId as string;
      a.actionsLeft = 2;
      log(`换 ${figure(op.figureId)?.label ?? "?"} 行动`);
      return { view: v, result: { ok: true, seq: v.seq } };
    }
    case "activation.setActions": {
      if (!v.activation) break;
      v.activation.actionsLeft = Math.max(0, Math.min(2, op.actionsLeft as number));
      return { view: v, result: { ok: true, seq: v.seq } };
    }
    case "activation.end": {
      const g = v.groups.find((x) => x.id === v.activation?.groupId);
      if (!g || g.owner === "neutral") break;
      g.activationsUsed = Math.min(g.activationTokens ?? 1, (g.activationsUsed ?? 0) + 1);
      g.activated = g.activationsUsed >= (g.activationTokens ?? 1);
      v.activation = null;
      v.activationTurn = turnFor(v, otherSeat(g.owner));
      log(`${g.label} 结束激活`);
      return { view: v, result: { ok: true, seq: v.seq } };
    }
    case "tracker.adjust": {
      const t = v.trackers.find((x) => x.id === op.trackerId);
      if (!t) break;
      t.value += op.delta as number;
      log(`${t.name} ${(op.delta as number) > 0 ? "+" : ""}${op.delta}`);
      return { view: v, result: { ok: true, seq: v.seq } };
    }
    case "door.toggle": {
      const e = v.map.edges.find((x) => x.id === op.edgeId);
      if (!e) break;
      if (e.locked && !e.open) return { view, result: { ok: false, error: "门已锁" } };
      e.open = !e.open;
      log(`${e.open ? "打开" : "关上"}门`);
      return { view: v, result: { ok: true, seq: v.seq } };
    }
    case "object.adjust": {
      const o = object(op.target as AttackTarget);
      if (!o || o.health == null) break;
      o.damage = Math.max(0, (o.damage ?? 0) + (op.damage as number));
      log(`调整 ${"label" in o ? o.label : "门"} 的伤害`);
      return { view: v, result: { ok: true, seq: v.seq } };
    }
    case "door.destroy": {
      const id = (op.target as AttackTarget).id;
      v.map = { ...v.map, edges: v.map.edges.filter((e) => e.id !== id) };
      log("摧毁门");
      return { view: v, result: { ok: true, seq: v.seq } };
    }
    case "token.claimSupply": {
      // 拿走箱子，补给牌堆顶一张正面放进这位英雄的区；本地样例轮流抽三种，情报牌当场用掉，亮出对方的部署牌。
      const t = v.tokens.find((x) => x.id === op.tokenId);
      const f = figure(op.figureId as string);
      const heroId = v.groups.find((g) => g.id === f?.groupId)?.heroId;
      const deck = v.zones.find((z) => z.id === "supply-deck");
      if (!t || !heroId || !deck || deck.count === 0) return { view, result: { ok: false, error: "领不了这个物资箱" } };
      v.tokens = v.tokens.filter((x) => x !== t);
      deck.count -= 1;
      const defId = ["c-flare", "c-medkit", "c-intel"][deck.count % 3];
      const used = defId === "c-intel";
      const crates = v.story?.supplyCrates;
      if (crates) v.story = { ...v.story!, supplyCrates: { ...crates, total: crates.total + 1, opened: [...(crates.opened ?? []), { heroId, cardId: defId, used }] } };
      const by = { tokenId: t.id, sourceFigureId: f!.id };
      const changes = [
        { kind: "interact" as const, ...by },
        { kind: "token.remove" as const, ...by },
        { kind: "supply" as const, figureId: f!.id, cardId: defId, used, ...(used ? { revealed: v.groups.filter((g) => g.owner === "p1").map((g) => g.unitDefId) } : {}) },
      ];
      if (used) {
        log(`${f!.label} 领取物资箱`, undefined, changes);
        return { view: v, result: { ok: true, seq: v.seq } };
      }
      let zone = v.zones.find((z) => z.id === `p2-hero-${heroId}`);
      if (!zone) v.zones.push((zone = { id: `p2-hero-${heroId}`, owner: "p2", kind: "play", name: f!.label, visibility: "all", count: 0, cards: [] }));
      zone.cards.push({ id: `s${v.seq}`, defId, faceUp: true, exhausted: false, supply: true });
      zone.count = zone.cards.length;
      log(`${f!.label} 领取物资箱`, undefined, changes);
      return { view: v, result: { ok: true, seq: v.seq } };
    }
    case "token.remove": {
      const t = v.tokens.find((x) => x.id === op.tokenId);
      if (!t) break;
      v.tokens = v.tokens.filter((x) => x !== t);
      log(`${op.reason === "destroyed" ? "摧毁" : "移除"} ${t.label}`);
      return { view: v, result: { ok: true, seq: v.seq } };
    }
    case "attack.roll": {
      const target = (op.target as AttackTarget | undefined) ?? { kind: "figure" as const, id: op.targetFigureId as string };
      attackRoll(v, op.attackerFigureId as string, target, op.attackDice as string[], op.defenseDice as string[]);
      log("发起攻击");
      return { view: v, result: { ok: true, seq: v.seq } };
    }
    case "roll.modify": {
      // 手动修正：各项都是增减量，加到修正和汇总上，再重算净值；有大防御就未命中。
      const r = v.rolls.find((x) => x.id === op.rollId);
      if (!r) break;
      const delta = (k: string) => (op[k] as number | undefined) ?? 0;
      r.modifiers.pierce += delta("pierce");
      r.modifiers.dodge = (r.modifiers.dodge ?? 0) + delta("dodge");
      for (const k of ["damage", "surge", "accuracy", "block", "evade"] as const) r.modifiers[k] += delta(k);
      const t = r.tally;
      if (t) {
        for (const k of ["damage", "surge", "accuracy", "block", "evade", "dodge"] as const) t[k] += delta(k);
        t.netSurge = Math.max(0, t.surge - t.evade);
        t.netDamage = Math.max(0, t.damage - Math.max(0, t.block - r.modifiers.pierce));
        t.hit = t.dodge <= 0;
      }
      log("手动修正掷骰");
      return { view: v, result: { ok: true, seq: v.seq } };
    }
    case "choice.resolve": {
      // 只有插入行动样例有待选（#323）：插入行动选格子、原地攻击或跳过，再选攻击目标。
      const c = v.action?.choice;
      const f = figure(INSERTED.figureId);
      if (!v.action || !c?.id || c.id !== op.choiceId || !f) return { view, result: { ok: false, error: "这个待选已经过期" } };
      const id = op.optionId as string;
      let next: ChoiceView | null = null;
      if (c.kind === "action.inserted") {
        const cell = /^cell:(\d+):(\d+)$/.exec(id);
        if (id === "pass") log(`跳过 ${figureLabel(v, f)} 的插入行动`);
        else if (id === "attack") next = insertedAttack(v, f, log);
        else if (cell) {
          f.x = Number(cell[1]);
          f.y = Number(cell[2]);
          log(`移动 ${figureLabel(v, f)} 到第 ${f.y + 1} 行第 ${f.x + 1} 列`);
          next = insertedAttack(v, f, log);
        } else break;
      } else if (c.kind === "attack.target") {
        const foe = adjacentFoes(v, f)[Number(id)];
        if (!foe) break;
        rollInserted(v, f, foe, log);
      } else break;
      v.action = { ...v.action, choice: next, waitingFor: next ? "p1" : null };
      return { view: v, result: { ok: true, seq: v.seq } };
    }
    case "attack.apply": {
      const r = v.rolls.find((x) => x.id === op.rollId);
      if (!r?.tally || !r.target) break;
      const o = r.target.kind === "figure" ? figure(r.target.id) : object(r.target);
      if (!o) return { view, result: { ok: false, error: "目标已经不在场" } };
      o.damage = (o.damage ?? 0) + r.tally.netDamage;
      r.applied = true;
      log(`结算攻击，造成 ${r.tally.netDamage} 点伤害`);
      return { view: v, result: { ok: true, seq: v.seq } };
    }
    case "figure.defeatConfirm": {
      // 照契约第 8 节：英雄第一次满伤负伤翻面，负伤后再满伤退出（个人卡区停用），其他棋子移出地图。
      const f = figure(op.figureId);
      const g = v.groups.find((x) => x.id === f?.groupId);
      if (!f || !g) break;
      if (g.heroId && !f.flags.wounded) {
        f.damage = 0;
        f.flags = { ...f.flags, wounded: true };
        f.strain = Math.min(f.strain, faceOf(fixturePackage.units.find((u) => u.id === f.unitDefId), f)?.strain ?? f.strain);
        if (v.activation?.figureId === f.id) {
          g.activationsUsed = Math.min(g.activationTokens ?? 1, (g.activationsUsed ?? 0) + 1);
          v.activation = null;
        }
        log(`${g.label} 负伤`);
      } else if (g.heroId) {
        f.defeated = true;
        f.x = f.y = null;
        f.flags = { ...f.flags, withdrawn: true };
        g.activationTokens = 0;
        g.activationsUsed = 0;
        g.activated = true;
        const z = v.zones.find((x) => x.id === `p2-hero-${g.heroId}`);
        if (z) z.disabled = true;
        log(`${g.label} 退出任务`);
      } else {
        f.defeated = true;
        f.x = f.y = null;
        f.damage = 0;
        f.conditions = [];
        log(`击败 ${g.label} ${f.label}`);
      }
      return { view: v, result: { ok: true, seq: v.seq } };
    }
    case "figure.strain": {
      // 照契约第 7 节：支付不超过耐力；承受时超出耐力的转成伤害（没耐力的全转）；恢复先清疲劳，余量治伤。
      const f = figure(op.figureId);
      if (!f) break;
      const endurance = v.mode === "campaign" && f.owner === "p2" ? (faceOf(fixturePackage.units.find((u) => u.id === f.unitDefId), f)?.strain ?? null) : null;
      const n = op.amount as number;
      if (op.mode === "pay") {
        if (endurance === null || n > endurance - f.strain) return { view, result: { ok: false, error: "无法支付疲劳，剩余耐力不足" } };
        f.strain += n;
      } else if (op.mode === "suffer") {
        const took = Math.min(n, Math.max(0, (endurance ?? 0) - f.strain));
        f.strain += took;
        f.damage += n - took;
      } else {
        if (endurance === null) return { view, result: { ok: false, error: "只有战役英雄可以恢复疲劳" } };
        const cleared = Math.min(f.strain, n);
        f.strain -= cleared;
        f.damage = Math.max(0, f.damage - (n - cleared));
      }
      log(`${f.label} ${op.mode === "pay" ? "支付" : op.mode === "suffer" ? "承受" : "恢复"} ${n} 点疲劳`);
      return { view: v, result: { ok: true, seq: v.seq } };
    }
    case "figure.rest": {
      const f = figure(op.figureId);
      const a = v.activation;
      const endurance = faceOf(fixturePackage.units.find((u) => u.id === f?.unitDefId), f)?.strain ?? null;
      if (!f || !a || a.figureId !== f.id || a.actionsLeft === 0 || endurance === null) return { view, result: { ok: false, error: "英雄须在自己的激活中花 1 个行动休息" } };
      a.actionsLeft -= 1;
      const cleared = Math.min(f.strain, endurance);
      f.strain -= cleared;
      f.damage = Math.max(0, f.damage - (endurance - cleared));
      log(`${f.label} 休息（花费 1 个行动）`);
      return { view: v, result: { ok: true, seq: v.seq } };
    }
    case "status.deploy":
    case "status.reinforce": {
      const g = v.groups.find((x) => x.id === op.groupId);
      const unit = g && fixturePackage.units.find((u) => u.id === g.unitDefId);
      const threat = v.trackers.find((t) => t.id === "threat");
      if (!g || !unit || !threat || v.phase !== "status" || v.you !== "p1") return { view, result: { ok: false, error: "现在不能部署或增援" } };
      const deploy = op.type === "status.deploy";
      const offer = v.statusDeployment?.candidates.find((c) => c.groupId === g.id && c.kind === (deploy ? "deploy" : "reinforce"));
      if (!offer) return { view, result: { ok: false, error: "这组现在不能上场" } };
      const cost = offer.actualCost ?? offer.cost!;
      const targets = deploy ? g.figureIds.map((id) => figure(id)!) : [g.figureIds.map((id) => figure(id)!).find((f) => f.defeated)!];
      const given = deploy ? (op.cells as { x: number; y: number }[] | undefined) : op.cell ? [op.cell as { x: number; y: number }] : undefined;
      const cells = given ?? freeCells(v, targets.length);
      targets.forEach((f, i) => {
        f.x = cells[i]?.x ?? null;
        f.y = cells[i]?.y ?? null;
        f.defeated = false;
        f.damage = 0;
        f.conditions = [];
      });
      threat.value -= cost;
      log(`${deploy ? "部署" : "增援"} ${g.label}，花 ${cost} 威胁`);
      return { view: v, result: { ok: true, seq: v.seq } };
    }
    case "activationTurn.set": {
      const seat = op.seat as Seat;
      if (v.activation || v.phase === "status" || !v.groups.some((g) => g.owner === seat && canActivate(v, g))) return { view, result: { ok: false, error: "现在不能交给这一方" } };
      v.activationTurn = seat;
      log(`交给${v.seats[seat].label}激活`);
      return { view: v, result: { ok: true, seq: v.seq } };
    }
    case "round.statusDone": {
      if (v.mode !== "campaign" || v.phase !== "status" || v.you !== "p1") return { view, result: { ok: false, error: "现在不能确认部署和增援" } };
      v.round += 1;
      v.phase = "activation";
      v.activationTurn = turnFor(v, v.initiative);
      log(`部署和增援完成，进入第 ${v.round} 轮`, "round.start");
      return { view: v, result: { ok: true, seq: v.seq } };
    }
    case "round.end": {
      // 战役：停在状态阶段（加威胁、复位各组），等指挥官方确认部署和增援后才换轮。
      if (v.mode === "campaign") {
        if (v.phase === "status") return { view, result: { ok: false, error: "已经在状态阶段" } };
        const threat = v.trackers.find((t) => t.id === "threat");
        const level = v.trackers.find((t) => t.id === "threat-level");
        if (threat && level) threat.value += level.value;
        v.groups.forEach((g) => {
          g.activated = false;
          g.activationsUsed = 0;
        });
        v.activation = null;
        v.activationTurn = null;
        v.phase = "status";
        log("进入状态阶段", "round.status");
        return { view: v, result: { ok: true, seq: v.seq } };
      }
      v.groups.forEach((g) => {
        g.activated = false;
        g.activationsUsed = 0;
      });
      v.activation = null;
      v.round += 1;
      v.initiative = v.initiative === "p1" ? "p2" : "p1";
      v.activationTurn = turnFor(v, v.initiative);
      log(`结束回合，进入第 ${v.round} 回合`, "round.start");
      return { view: v, result: { ok: true, seq: v.seq } };
    }
  }
  return { view, result: { ok: false, error: "本地样例不支持这个操作" } };
}
