// 能完成任务目标的互动（契约 action.objectiveInteractions）：现在能做的叫什么、对谁做，做不了的还差什么。
// 能不能做、做了是不是就赢，都照服务器说的，这里不判断。

import type { ObjectiveInteraction, Op, Seat, Shortfall, TableView } from "../api/types";
import { option } from "./activation";

type DeedTarget = ObjectiveInteraction["target"];
export type Deed = {
  figureId: string;
  /** 要做的事（“登上飞行器”），费用另写在 cost 里。 */
  label: string;
  cost: string | null;
  /** 做了就赢。 */
  wins: boolean;
  /** 占一个行动；花移动点、不花行动的不占。 */
  spends: boolean;
  targets: DeedTarget[];
};

/** 互动名末尾的“（1 移动点）”“（不花行动）”是费用，这样写的都不占行动。 */
const COST = /（(\d+ 移动点|不花行动)）$/;
/** 没起名的互动只写了对象（“互动：终端”），补成一句做的事。 */
const parts = (label: string) => ({ name: label.replace(COST, "").replace(/^互动[：\s]+(.+)$/, "和$1互动"), cost: COST.exec(label)?.[1] ?? null });

/** 正在行动的那枚这会儿就能做的。 */
const ready = (view: TableView) => (view.action?.objectiveInteractions ?? []).filter((r) => r.enabled && r.figureId === view.action!.figureId);

/** 自己这会儿能做的目标互动；有能赢的就只说能赢的。提交的仍是普通互动，所以还要在互动项的名单里。 */
export function goalDeed(view: TableView): Deed | null {
  const o = option(view, "interact");
  if (!o?.enabled || !o.objective || view.you === null || view.activation?.seat !== view.you) return null;
  const ids = (o.wins && o.winningTargetIds) || o.objectiveTargetIds || [];
  const rows = ready(view).filter((r) => ids.includes(r.target.id) && (!o.wins || r.wins));
  if (!rows.length) return null;
  const targets = [...new Map(rows.map((r) => [r.target.id, r.target])).values()];
  const names = [...new Set(rows.map((r) => r.label))].map(parts);
  return {
    figureId: rows[0].figureId,
    label: names.length === 1 ? names[0].name : "完成目标",
    cost: names.length === 1 ? names[0].cost : null,
    wins: Boolean(o.wins),
    spends: names.some((n) => !n.cost),
    targets,
  };
}

/** 做了就赢的那件事，两席都写在顶上。 */
export function winLine(view: TableView): string | null {
  const row = ready(view).find((r) => r.wins);
  return row ? `${parts(row.label).name}就能赢` : null;
}

/** 地图上要亮的：自己能做的都亮，对方的只亮做了就赢的那处。 */
export const litDeeds = (view: TableView) =>
  ready(view).filter((r) => r.wins || goalDeed(view)?.figureId === r.figureId).map((r) => ({ target: r.target, wins: Boolean(r.wins) }));

/** 这一步会不会把能赢的机会花掉：就此结束，或者把最后一个行动用在别处。 */
export function losesWin(view: TableView, deed: Deed | null, op: Op, ending: boolean): boolean {
  if (!deed?.wins) return false;
  if (ending) return true;
  if (!deed.spends || view.action?.actionsLeft !== 1) return false;
  if (["action.move", "attack.declare", "figure.rest", "figure.conditionDiscard"].includes(op.type)) return true;
  if (op.type === "interact") {
    const id = (op.target as DeedTarget).id;
    return !deed.targets.some((t) => t.id === id) && !COST.test(option(view, "interact")?.targetLabels?.[id] ?? "");
  }
  return op.type === "effect.activate" && /行动/.test(view.action.available.find((o) => o.id === op.effectId)?.cost ?? "");
}

/** 到了跟前才用得上的：别的都齐了才说。 */
const LAST = ["action", "movement"];
const said = (list: Shortfall[]) => list.filter((s) => !LAST.includes(s.kind) || list.every((x) => LAST.includes(x.kind)));

/** 还差的一样写成半句；流程没走到这类说了也没用的不写。 */
function lack(s: Shortfall, seatName: (s: Seat) => string, who: string): string | null {
  const people = `${s.seat ? seatName(s.seat) : ""} ${s.current} 名`.trim();
  switch (s.kind) {
    case "distance":
      return `还差 ${s.missing} 格`;
    case "movement":
      return `还差 ${s.missing} 点移动`;
    case "count":
      // 现在比要求的多，是得赶走几个；少，是还得来几个。
      return (s.current ?? 0) > (s.limit ?? 0) ? `${s.regionLabel ?? "场上"}：${people}，最多 ${s.limit} 名` : `${s.regionLabel ?? "场上"}还差 ${s.missing} 名`;
    case "nearby":
      return `${s.limit} 格内还有${people}`;
    case "adjacentEnemy":
      return `旁边还有${people}`;
    case "adjacent":
      return "要站到旁边";
    case "action":
      return "要 1 个行动";
    case "activate":
      return `要等${who}行动`;
    case "activationSpent":
      return `${who}这一轮动过了`;
    case "unreachable":
      return "现在没有路能过去";
    case "blocked":
      return "现在做不了";
    default:
      return null;
  }
}

export type GoalLine = { key: string; seat: Seat; label: string; lacks: string[]; ready: boolean; wins: boolean; target: DeedTarget };

/** 常驻目标下面各写一行：同一个目标有好几处能做时只说最近、差得最少的那处。 */
export function goalLines(view: TableView, seatName: (s: Seat) => string, figureName: (id: string) => string): GoalLine[] {
  const acting = view.action?.figureId;
  const rank = (r: ObjectiveInteraction) => [r.wins ? 0 : 1, r.enabled ? 0 : 1, r.figureId === acting ? 0 : 1, r.shortfalls.length, r.distance ?? 99];
  const best = new Map<string, ObjectiveInteraction>();
  for (const r of view.action?.objectiveInteractions ?? []) {
    const was = best.get(r.objectiveId);
    const at = was ? rank(was).findIndex((n, i) => n !== rank(r)[i]) : 0;
    if (!was || (at >= 0 && rank(r)[at] < rank(was)[at])) best.set(r.objectiveId, r);
  }
  return [...best.values()].map((r) => ({
    key: r.objectiveId,
    seat: r.seat,
    label: parts(r.label).name,
    // 人数已经写在目标那一行的，不再说一遍。
    lacks: r.enabled ? [] : said(r.shortfalls).filter((s) => s.kind !== "count" || !view.story?.objectives.find((o) => o.id === r.objectiveId)?.counts?.some((c) => c.current === s.current && c.target === s.limit)).flatMap((s) => lack(s, seatName, figureName(r.figureId)) ?? []),
    ready: r.enabled,
    wins: Boolean(r.wins),
    target: r.target,
  }));
}
