// 对方连着走几步的样例（#/fixture/foe，加 /p2 坐英雄方）：走路、开门、用能力、攻击、换一枚再走，一口气全推过来，看桌面一步步放。
// 内容全部是原创占位。

import type { Figure, LogEntry, Movement, Seat, TableView } from "../api/types";
import { attackView } from "./attackFixture";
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
    [walk("f9", "巡逻兵 1", [9, 4], [9, 5], [9, 6])],
    [say("巡逻兵 1 打开门", open("v:10,4"))],
    [say("巡逻兵 1 的「稳住」生效，恢复 2 点伤害", heal("f9", 2)), also("巡逻兵 1 剩余生命 8/10")],
    [hit("f9", { kind: "figure", id: "f12" }, "w1")],
    [walk("f7", "侦察兵 1", [11, 3], [11, 4], [10, 4], [9, 4])],
    [say("侦察兵 结束激活", { action: undefined, activation: null, activationTurn: "p1" })],
  ],
};

/** 改几枚棋子。 */
const each = (changes: Record<string, (f: Figure) => Partial<Figure>>) => (v: TableView): Partial<TableView> => ({ figures: v.figures.map((f) => (changes[f.id] ? { ...f, ...changes[f.id](f) } : f)) });
/** 头上冒字的几种：挨打带状态、恢复和去掉状态、负伤、击败、门掉生命（#/fixture/foe/hits）。 */
const HITS: Step[][] = [
  [say("突击兵 1 的「闪光弹」生效，巡逻兵 1 受到 2 点伤害，获得眩晕；重装兵 1 获得流血", each({ f9: (f) => ({ damage: f.damage + 2, strain: 1, conditions: ["stun"] }), f4: () => ({ conditions: ["stun", "bleed"] }) }))],
  [say("巡逻兵 1 恢复 3 点伤害和 1 点疲劳", each({ f9: (f) => ({ damage: f.damage - 3, strain: 0, conditions: [] }) }))],
  [say("爆炸波及：重装兵 1 被击败，巡逻兵 1 负伤，门受到 2 点伤害", (v) => ({
    ...each({ f4: (f) => ({ damage: f.damage + 6, defeated: true, x: null, y: null, conditions: [] }), f9: (f) => ({ damage: 0, flags: { ...f.flags, wounded: true } }) })(v),
    map: { ...v.map, edges: v.map.edges.map((e) => (e.id === "v:10,4" ? { ...e, damage: (e.damage ?? 0) + 2 } : e)) },
  }))],
];

/** 坐在 you 的位置，对方正要行动。 */
export const foeView = (you: Seat): TableView => ({ ...attackView("attack", you === "p1" ? "p2" : "p1"), you });

/** 对方接着做的几步，每步一份桌面，序号挨着。 */
export function foeTurn(first: TableView, hits = false): TableView[] {
  const out: TableView[] = [];
  for (const parts of hits ? HITS : TURNS[first.action!.activeSeat!]) {
    const prev = out.at(-1) ?? first;
    const next = parts.reduce((v, f) => f(v), prev);
    out.push({ ...next, seq: prev.seq + 1 });
  }
  return out;
}
