// 少点一下的几种样张：给谁移动点、付费后走到哪各一次答完；插进来走一步再打，先看从哪儿打得到谁；点了打不了的说为什么。
import type { ActionOption, ChoiceView, Figure, LandingTargets, Op, TableView, TargetAsk, TargetReply } from "../api/types";
import { bigView, landingOf, missionView } from "./missionFixture";

export type AskScene = "gift" | "dash" | "strike" | "why";
type Cell = [number, number];
type Options = NonNullable<ChoiceView["options"]>;

/** 从 at 出发、不穿人的近处几格，花费按斜走也算一点。 */
function around(v: TableView, f: Figure, points: number): { cell: Cell; cost: number }[] {
  const full = new Set(v.figures.filter((x) => x.x !== null && x.id !== f.id).map((x) => `${x.x},${x.y}`));
  const out: { cell: Cell; cost: number }[] = [];
  for (let y = f.y! - points; y <= f.y! + points; y++)
    for (let x = f.x! - points; x <= f.x! + points; x++) {
      const cost = Math.max(Math.abs(x - f.x!), Math.abs(y - f.y!));
      const under = Array.from({ length: f.w * f.h }, (_, i) => [x + (i % f.w), y + Math.floor(i / f.w)]);
      if (cost && under.every(([a, b]) => a >= 0 && b >= 2 && a < 14 && b < 9 && !full.has(`${a},${b}`) && !"#x".includes(v.map.terrain[b][a]))) out.push({ cell: [x, y], cost });
    }
  return out;
}
const walkTo = (list: { cell: Cell; cost: number }[]): Options =>
  list.map(({ cell: [x, y], cost }) => ({ id: `cell:${x}:${y}`, label: `移动到第 ${y + 1} 行第 ${x + 1} 列`, cell: { x, y }, moveCost: { cost, difficultExtra: 0, enemyExtra: 0 } }));

const pay: Options = [{ id: "activate", label: "发动" }, { id: "skip", label: "跳过" }];

export function askView(scene: AskScene): TableView {
  const v = missionView("p2");
  const [scout, , watch, medic] = v.figures.filter((f) => f.owner === "p2");
  if (scene === "strike") {
    const big = bigView();
    const f = big.figures.at(-1)!;
    const options: Options = [{ id: "attack", label: "原地攻击" }, ...walkTo(around(big, f, 2)), { id: "pass", label: "跳过" }];
    return { ...big, action: { ...big.action!, movementPoints: 0, available: [], waitingFor: "p1", choice: { id: "strike", kind: "action.inserted", prompt: "步行机甲可以插入行动，要怎么做？", figureId: f.id, optionCount: options.length, options } } };
  }
  if (scene === "gift") {
    const options: Options = [scout, watch, medic].map((f) => ({ id: f.id, label: v.groups.find((g) => g.id === f.groupId)!.label, target: { kind: "figure" as const, id: f.id } }));
    return {
      ...v,
      rolls: [],
      action: {
        ...v.action!, available: [], waitingFor: "p2",
        choice: { id: "gift", kind: "effect", prompt: "要发动吗？", figureId: watch.id, optionCount: 2, options: pay, combined: { kind: "giveMovement", prompt: "横置此牌，给谁 2 移动点？", figureId: watch.id, options: [...options, { id: "skip", label: "跳过" }] } },
      },
    };
  }
  if (scene === "dash") {
    const options: Options = [...walkTo(around(v, medic, 2)), { id: "stay", label: "付费不走" }, { id: "skip", label: "跳过" }];
    return {
      ...v,
      rolls: [],
      activation: { groupId: "g1", figureId: "f1", seat: "p1", actionsLeft: 1 } as TableView["activation"],
      action: {
        ...v.action!, activeSeat: "p1", groupId: "g1", figureId: "f1", available: [], waitingFor: "p2",
        choice: { id: "dash", kind: "effect", prompt: "要发动吗？", figureId: medic.id, optionCount: 2, options: pay, combined: { kind: "moveNow", prompt: "横置并花 1 疲劳，得 2 移动点，去哪？", figureId: medic.id, options } },
      },
    };
  }
  // f1 打得到，头顶写着生命，身后那格能走；其余几个各有各的打不了。
  const at: Record<string, Cell> = { f1: [6, 4], f2: [12, 4], f3: [9, 2], f4: [8, 5], f5: [7, 3] };
  const twin = v.figures.find((f) => f.id === "f1")!;
  const figures = [...v.figures, { ...twin, id: "f5" }].map((f) => (at[f.id] ? { ...f, x: at[f.id][0], y: at[f.id][1] } : f.owner === "p1" ? { ...f, x: null, y: null } : f));
  const cells = around({ ...v, figures }, scout, 3);
  const heal = v.action!.available.find((o) => o.label === "恢复疲劳")!;
  const available: ActionOption[] = [
    { id: "move", type: "move", label: "移动", enabled: true },
    { id: "attack", type: "attack", label: "攻击", enabled: true, targetIds: ["f1"] },
    { id: "interact", type: "interact", label: "互动", enabled: true, targetIds: ["k9"], targetLabels: { k9: "领取物资箱" } },
    { id: "walk", type: "figure.move", label: "花费移动点", enabled: true, cellOptions: cells.map((c) => c.cell), moveCosts: cells.map((c) => ({ cost: c.cost, difficultExtra: 0, enemyExtra: 0 })) },
    { ...heal, description: "恢复 2 点疲劳 现在没有可恢复的" },
    { id: "end", type: "endActivation", label: "结束激活", enabled: true },
  ];
  const crate = v.tokens.find((t) => t.defId === "t-terminal")!;
  return {
    ...v,
    rolls: [],
    figures,
    groups: v.groups.map((g) => (g.id === twin.groupId ? { ...g, figureIds: [...g.figureIds, "f5"] } : g)),
    tokens: [
      { ...crate, id: "k9", defId: "t-crate", label: "物资箱", color: "#e8b14a", x: 3, y: 5, health: null, damage: 0 },
      { ...crate, id: "k2", defId: "t-crate", label: "物资箱", color: "#e8b14a", x: 4, y: 7, health: null, damage: 0 },
    ],
    action: { ...v.action!, movementPoints: 3, available },
  };
}

/** 照服务器的说法答：每个目标各占一种原因。 */
export function whyOf(v: TableView, ask: TargetAsk): TargetReply {
  const viewOrder = v.viewOrder ?? 0;
  const path = (...cells: Cell[]) => cells.map(([x, y]) => ({ x, y, rotate: false }));
  const reasons: Record<string, TargetReply["reason"]> = {
    f2: { code: "distance", current: 9, limit: 5, missing: 4, positionRelated: true, nearest: { x: 7, y: 4, cost: 4, usesMoveAction: true, path: path([4, 4], [5, 3], [6, 3], [7, 4]) } },
    f3: { code: "doorClosed", positionRelated: true, blocker: { kind: "door", id: "v:8,2", edgeId: "v:8,2" } },
    f4: { code: "sight", positionRelated: true, blocker: { kind: "figure", id: "f1", x: 6, y: 4 }, nearest: { x: 5, y: 5, cost: 2, usesMoveAction: false, path: path([4, 5], [5, 5]) } },
    f5: { code: "protected", protectorId: "f1", positionRelated: false },
    k2: { code: "distance", current: 3, limit: 1, missing: 2, positionRelated: true, nearest: { x: 4, y: 6, cost: 2, usesMoveAction: false, path: path([4, 5], [4, 6]) } },
  };
  const own = v.figures.find((f) => f.id === ask.target.id)?.owner === v.you;
  const reason = own ? { code: "ineligible" as const, positionRelated: false } : reasons[ask.target.id];
  return reason ? { viewOrder, ok: false, reason } : { viewOrder, ok: true };
}

/** 门也打得破：离得近就连过去。 */
export function strikeLanding(v: TableView, x: number, y: number): LandingTargets {
  const r = landingOf(v, x, y);
  return { ...r, effects: [], attackTargetIds: [...r.attackTargetIds, ...(x <= 10 && y <= 4 ? ["v:8,2"] : [])] };
}

/** 答完就照着动：少一次来回，答案里没带 combined 的按原来的问法只算答了第一问。 */
export function askOp(v: TableView, op: Op): TableView | null {
  const seq = v.seq + 1;
  const step = (text: string, more: Partial<TableView>): TableView => ({
    ...v, ...more, seq, viewOrder: (v.viewOrder ?? 0) + 1, log: [...v.log, { seq, batchId: `b${seq}`, at: "2026-12-31T22:00:00+08:00", seat: v.you, text, undone: false }],
  });
  const move = (id: string, x: number, y: number) => v.figures.map((f) => (f.id === id ? { ...f, x, y } : f));
  if (op.type === "action.move") return step("前哨斥候·阿诺 获得 4 点移动", { activation: { ...v.activation!, actionsLeft: 1 }, action: { ...v.action!, actionsLeft: 1, movementPoints: 7 } });
  if (op.type === "figure.move") return step(`移动 前哨斥候·阿诺 到第 ${(op.y as number) + 1} 行第 ${(op.x as number) + 1} 列`, { figures: move(op.figureId as string, op.x as number, op.y as number), action: { ...v.action!, movementPoints: 0, available: v.action!.available.filter((o) => o.type !== "figure.move") } });
  const c = v.action?.choice;
  if (op.type !== "choice.resolve" || !c) return null;
  const none = { action: { ...v.action!, waitingFor: null, choice: undefined } };
  const spot = /^cell:(\d+):(\d+)$/.exec(op.optionId as string);
  if (c.combined && !op.combined) return step("只答了第一问", none);
  if (spot) return step(`移动到第 ${Number(spot[2]) + 1} 行第 ${Number(spot[1]) + 1} 列`, { ...none, figures: move(c.figureId!, Number(spot[1]), Number(spot[2])) });
  return step(`选了 ${(c.combined?.options ?? c.options!).find((o) => o.id === op.optionId)?.label}`, none);
}
