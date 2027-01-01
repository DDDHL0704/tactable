// 对方连着走几步的样例（#/fixture/foe，加 /p2 坐英雄方）：走路、开门、用能力、攻击、换一枚再走，一口气全推过来，看桌面一步步放。
// 内容全部是原创占位。

import type { ContentPackage, Figure, LogChange, LogEntry, Movement, Seat, TableView } from "../api/types";
import type { Objective, StoryEvent } from "../campaign/story";
import { storybooks } from "../campaign/storyFixture";
import { attackPackage, attackView } from "./attackFixture";
import { beginBattle } from "./battleFixture";

type Step = (v: TableView) => TableView;

/** 走一步：路上每一格都给，和服务器的移动记录一样。 */
const walk = (id: string, name: string, ...cells: [number, number][]): Step => (v) => {
  const f = v.figures.find((x) => x.id === id)!;
  const path = [[f.x!, f.y!], ...cells].map(([x, y]) => ({ x, y, w: f.w, h: f.h }));
  const [x, y] = cells.at(-1)!;
  const movement: Movement = { figureId: id, mode: "move", path, cost: cells.length, difficultExtra: 0, enemyExtra: 0 };
  return { ...v, figures: v.figures.map((t) => (t === f ? { ...f, x, y } : t)), log: [...v.log, line(v, `${name} 移动到第 ${y + 1} 行第 ${x + 1} 列，花费 ${cells.length} 移动点`, { movement })] };
};
const say = (text: string, change: Partial<TableView> | ((v: TableView) => Partial<TableView>) = {}): Step => (v) => ({ ...v, ...(typeof change === "function" ? change(v) : change), log: [...v.log, line(v, text)] });
const also = (text: string): Step => (v) => ({ ...v, log: [...v.log, line(v, text)] });
const line = (v: TableView, text: string, extra: Partial<LogEntry> = {}): LogEntry => ({ seq: v.seq + 1, batchId: `foe${v.seq + 1}`, at: "2026-12-07T19:03:00+08:00", seat: v.action!.activeSeat, text, undone: false, ...extra });

const heal = (id: string, n: number) => (v: TableView): Partial<TableView> => ({ figures: v.figures.map((f) => (f.id === id ? { ...f, damage: Math.max(0, f.damage - n) } : f)) });
const open = (id: string) => (v: TableView): Partial<TableView> => ({ map: { ...v.map, edges: v.map.edges.map((e) => (e.id === id ? { ...e, open: true, locked: false } : e)) } });
const hit = (attackerFigureId: string, target: Parameters<typeof beginBattle>[1]["target"], weaponCardId?: string): Step => (v) => beginBattle(v, { attackerFigureId, target, weaponCardId });

const TURNS: Record<Seat, Step[][]> = {
  p1: [
    [walk("f1", "突击兵 1", [5, 4], [4, 5], [5, 5])],
    [say("突击兵 1 打开门", open("h:5,6"))],
    [say("突击兵 1 的「急救」生效，恢复 2 点伤害", heal("f2", 2)), also("突击兵 2 剩余生命 3/3")],
    [hit("f1", { kind: "figure", id: "f7" })],
    [walk("f2", "突击兵 2", [2, 2], [2, 3], [3, 4], [4, 4])],
    [say("突击兵 结束激活", { action: undefined, activation: null, activationTurn: "p2" })],
  ],
  p2: [
    [walk("f9", "巡逻兵", [9, 4], [9, 5], [9, 6])],
    [say("巡逻兵 打开门", open("v:10,4"))],
    [say("巡逻兵 的「稳住」生效，恢复 2 点伤害", heal("f9", 2)), also("巡逻兵 剩余生命 8/10")],
    [hit("f9", { kind: "figure", id: "f12" }, "w1")],
    [walk("f7", "侦察兵 1", [11, 3], [11, 4], [10, 4], [9, 4])],
    [say("侦察兵 结束激活", { action: undefined, activation: null, activationTurn: "p1" })],
  ],
};

/** 改几枚棋子。 */
const each = (changes: Record<string, (f: Figure) => Partial<Figure>>) => (v: TableView): Partial<TableView> => ({ figures: v.figures.map((f) => (changes[f.id] ? { ...f, ...changes[f.id](f) } : f)) });
/** 头上冒字的几种：挨打带状态、恢复和去掉状态、负伤、击败、门掉生命（#/fixture/foe/hits）。 */
const HITS: Step[][] = [
  [say("突击兵 1 的「闪光弹」生效，巡逻兵 受到 2 点伤害，获得眩晕；重装兵 获得流血", each({ f9: (f) => ({ damage: f.damage + 2, strain: 1, conditions: ["stun"] }), f4: () => ({ conditions: ["stun", "bleed"] }) }))],
  [say("巡逻兵 恢复 3 点伤害和 1 点疲劳", each({ f9: (f) => ({ damage: f.damage - 3, strain: 0, conditions: [] }) }))],
  [say("爆炸波及：重装兵 被击败，巡逻兵 负伤，门受到 2 点伤害", (v) => ({
    ...each({ f4: (f) => ({ damage: f.damage + 6, defeated: true, x: null, y: null, conditions: [] }), f9: (f) => ({ damage: 0, flags: { ...f.flags, wounded: true } }) })(v),
    map: { ...v.map, edges: v.map.edges.map((e) => (e.id === "v:10,4" ? { ...e, damage: (e.damage ?? 0) + 2 } : e)) },
  }))],
];

const tell = (text: string, changes: LogChange[], change: Partial<TableView> | ((v: TableView) => Partial<TableView>) = {}): Step => (v) => ({ ...v, ...(typeof change === "function" ? change(v) : change), log: [...v.log, line(v, text, { changes: changes.map((c, i) => ({ order: i + 1, ...c })) })] });
const without = (id: string) => (v: TableView): Partial<TableView> => ({ tokens: v.tokens.filter((t) => t.id !== id) });
const goal = (...objectives: Objective[]) => (v: TableView): Partial<TableView> => ({ story: { ...v.story!, objectives } });
const HOLD: Objective = { id: "hold", seat: "p1", text: "守住终端，直到第 6 回合结束。" };
/** 掉血的几种来路、地形变了、东西拿走、换目标（#/fixture/foe/hurt）。先后两次改图换目标：一次没有通讯，一次被通讯盖着。 */
const HURT: Step[][] = [
  [tell("巡逻兵 受 3 点疲劳，满了的 1 点变成伤害", [{ kind: "damage", figureId: "f9", amount: 1, reason: "overflow" }, { kind: "strain", figureId: "f9", amount: 2 }], each({ f9: (f) => ({ damage: f.damage + 1, strain: f.strain + 2 }) }))],
  [tell("巡逻兵 流血，疲劳已经满了，受 1 点伤害", [{ kind: "damage", figureId: "f9", amount: 1, reason: "condition", conditionId: "bleed" }], each({ f9: (f) => ({ damage: f.damage + 1 }) }))],
  [tell("喷口烫到 侦察兵 1 和 重装兵，各受 1 点伤害", [{ kind: "damage", figureId: "f7", amount: 1, reason: "terrain" }, { kind: "damage", figureId: "f4", amount: 1, reason: "terrain" }], each({ f7: (f) => ({ damage: f.damage + 1 }), f4: (f) => ({ damage: f.damage + 1 }) }))],
  [say("水漫上来了", (v) => ({ ...count("flood", 1)(v), ...without("k1")(v), ...goal({ id: "take", seat: "p2", text: "带着船期表从东边撤出去。", counts: [{ kind: "token", label: "终端", current: 1, target: 0, op: "lte", direction: "down", missing: 1, tokenIds: ["k2"] }] }, HOLD)(v) }))],
  [
    tell("终端 被收走", [{ kind: "token.remove", tokenId: "k2" }], without("k2")),
    (v) => ({
      ...v,
      ...count("flood", 2)(v),
      story: { ...v.story!, objectives: [{ id: "ship", seat: "p2", text: "第 8 回合以前，让一名英雄登上栈桥尽头的船。" }, HOLD], events: [{ id: "sink", seq: v.seq + 1, title: { text: "沉没" }, text: { text: "脚下一沉，整段栈桥往水里歪了下去。" }, actions: [] }] },
      log: [...v.log, line(v, "终端不在了，触发剧情「沉没」。", { kind: "story.trigger" })],
    }),
  ],
];

/** 触发剧情的一步：两段有正文的，中间夹一条只改计数的流程步骤；带来部署、威胁、状态、新目标（#/fixture/foe/story）。 */
const alarm = (v: TableView): TableView => {
  const seq = v.seq + 1;
  const guard = (id: string, label: string, x: number, y: number): Figure => ({ ...v.figures.find((f) => f.id === "f1")!, id, label, x, y, damage: 0, conditions: [] });
  const events: StoryEvent[] = [
    { id: "alarm", seq, title: { text: "警报" }, text: { text: "三号仓的门被撬开，探照灯一盏接一盏转了过来。哨塔上有人在喊：东边，东边有人！" }, actions: ["启用部署区 北侧哨塔", "部署 突击兵 ×2 到 北侧哨塔"] },
    { id: "count", seq, title: { text: "记下警报" }, actions: ["威胁值 +2（3 → 5）"] },
    { id: "lock", seq, title: { text: "封港" }, text: { text: "栈桥那头传来绞盘的声音。船要提前走了。" }, actions: ["重装兵 获得 专注", "锁上 栈桥闸门"] },
  ];
  return {
    ...v,
    figures: [...v.figures.map((f) => (f.id === "f4" ? { ...f, conditions: [...f.conditions, "focus"] } : f)), guard("s1", "4", 2, 1), guard("s2", "5", 3, 1)],
    trackers: v.trackers.map((t) => (t.id === "threat" ? { ...t, value: t.value + 2 } : t)),
    story: { ...v.story!, events, objectives: [...v.story!.objectives, { id: "ship", seat: "p2", text: "第 4 回合结束前，让一名英雄登上栈桥尽头的船。" }] },
    log: [...v.log, ...["门的状态满足条件，触发剧情「警报」。", ...events.flatMap((e) => e.actions)].map((text, i) => line(v, text, i ? {} : { kind: "story.trigger" }))],
  };
};
const story = (steps: Step[][]): Step[][] => [steps[0], [...steps[1], alarm], steps[4]];

/** 横置或翻回来几张牌。 */
const turnCards = (exhausted: boolean, ...ids: string[]) => (v: TableView): Partial<TableView> => ({ zones: v.zones.map((z) => ({ ...z, cards: z.cards.map((c) => (ids.includes(c.id) ? { ...c, exhausted } : c)) })) });
const count = (id: string, value: number) => (v: TableView): Partial<TableView> => ({ trackers: v.trackers.map((t) => (t.id === id ? { ...t, value } : t)) });
const nobody = (v: TableView, activeSeat: Seat) => ({ activation: null, action: { ...v.action!, activeSeat, activationId: null, groupId: null, figureId: null, actionsLeft: 0 } });
const reserve = (id: string, unit: string, label: string, x: number, y: number) => (v: TableView): Figure => ({ ...v.figures.find((f) => f.id === unit)!, id, label, x, y, damage: 0, conditions: [] });

/** 一轮打完：加威胁、部署、换轮（#/fixture/foe/round）；遭遇战是记分、换先手（#/fixture/foe/score）。 */
const ROUND: Step[][] = [
  [say("这一轮双方都激活完了。威胁 +2（3 → 5）", (v) => ({ ...nobody(v, "p1"), phase: "status", ...count("threat", 5)(v), ...turnCards(false, "w9")(v) }))],
  [say("红方 增援 突击兵 ×2，花费 4 点威胁", (v) => ({ ...count("threat", 1)(v), figures: [...v.figures, reserve("s1", "f1", "4", 2, 1)(v), reserve("s2", "f1", "5", 3, 1)(v), reserve("s3", "f4", "2", 1, 3)(v)] }))],
  [say("第 3 回合开始", (v) => ({ round: 3, phase: "activation", activationTurn: "p2", ...nobody(v, "p2"), ...turnCards(false, "c6", "w3")(v) }))],
];
const SCORE: Step[][] = [
  [say("红方 得 3 分，蓝方 得 5 分", (v) => ({ ...count("vp-p1", 10)(v), trackers: count("vp-p2", 9)({ ...v, ...count("vp-p1", 10)(v) }).trackers! }))],
  [say("第 3 回合开始，蓝方先手", (v) => ({ ...nobody(v, "p2"), round: 3, initiative: "p2", activationTurn: "p2", ...turnCards(false, "c6", "w3", "w9")(v) }))],
];

/** 坐在 you 的位置，对方正要行动。 */
export function foeView(you: Seat, kind = ""): TableView {
  const v = { ...attackView("attack", you === "p1" ? "p2" : "p1"), you };
  if (kind === "round" || kind === "score") {
    const zones = [...v.zones, { id: "p1-play", owner: "p1" as const, kind: "play" as const, name: "场上", visibility: "all" as const, count: 1, cards: [{ id: "w9", defId: "c-cover", faceUp: true, exhausted: true }] }];
    const spent = { ...v, zones, ...turnCards(true, "c6", "w3")({ ...v, zones }) };
    if (kind === "round") return spent;
    return { ...spent, mode: "skirmish", initiative: "p1", trackers: [{ id: "vp-p1", name: "胜利分", owner: "p1", value: 7 }, { id: "vp-p2", name: "胜利分", owner: "p2", value: 4 }] };
  }
  if (kind !== "story" && kind !== "hurt") return v;
  // 读过的剧情记在本机，每次打开换一个任务编号，不然只弹得出一次。
  const goals = [{ id: "take", seat: "p2" as const, text: "拿到终端里的船期表，带着它撤出地图。" }, { id: "hold", seat: "p1" as const, text: "第 6 回合结束时对方还没撤出。" }];
  const view: TableView = { ...v, story: { storybookId: "grey-harbor", missionId: `demo-${Date.now()}`, missionNo: 1, briefing: { text: "码头已经封了，天亮前得有人摸进去。" }, objectives: goals, events: [], doors: [] } };
  if (kind === "story") return view;
  const flood = (minValue: number, cells: [number, number][], terrain: "~" | "#") => ({ trackerId: "flood", minValue, cells, terrain });
  const pool: [number, number][] = [[2, 7], [3, 7], [4, 7], [3, 8], [4, 8]];
  return {
    ...view,
    figures: view.figures.map((f) => (f.id === "f9" ? { ...f, conditions: ["bleed"] } : f)),
    map: { ...view.map, terrainOverrides: [flood(1, pool, "~"), flood(2, [[11, 3], [12, 2], [11, 2]], "#")] },
    trackers: [...view.trackers, { id: "flood", name: "水位", owner: null, value: 0 }],
  };
}
export const foePackage: ContentPackage = { ...attackPackage, storybooks };

/** 对方接着做的几步，每步一份桌面，序号挨着。 */
export function foeTurn(first: TableView, kind = ""): TableView[] {
  const out: TableView[] = [];
  const turn = TURNS[first.action!.activeSeat!];
  const steps = { hits: HITS, hurt: HURT, round: ROUND, score: SCORE, story: story(turn) }[kind] ?? turn;
  for (const parts of steps) {
    const prev = out.at(-1) ?? first;
    const next = parts.reduce((v, f) => f(v), prev);
    out.push({ ...next, seq: prev.seq + 1 });
  }
  return out;
}
