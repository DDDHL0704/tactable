import type { Op, ScenarioDef, TableView, Tracker } from "../api/types";

/**
 * 手动修正（需求：只用于补救，要填理由）：激活圆点、行动数、胜利分、场景自带的计数器、桌上的标记和门都由规则结算，
 * 主界面上只展示，记错了从“手动修正”里改。自由桌面没有自动结算兜着，照旧点了就生效。
 */

/** 模式预设的计数器，显示在状态条上；其余的显示在各自座位面板里。 */
export const PRESET_TRACKERS = new Set(["vp-p1", "vp-p2", "threat", "threat-level"]);
/** 遭遇战控制标记的余量（#949）：服务器计分时扣，不收玩家的加减。 */
const CONTROL_TRACKERS = new Set(["control-p1", "control-p2"]);

type SceneTracker = NonNullable<ScenarioDef["trackers"]>[number];

/** 场景声明的计数器。每方一份的，桌上编号是“编号-座位”；找不到就是玩家自己建的。 */
function sceneTracker(t: Tracker, scenario: ScenarioDef | undefined): SceneTracker | undefined {
  return scenario?.trackers?.find((s) => t.id === (s.perSeat ? `${s.id}-${t.owner}` : s.id));
}

/** 由规则加减、服务器也不让删的：预设、控制标记余量和场景声明的。玩家自己建的只是记个数，随手加减。 */
export const settledByRules = (t: Tracker, scenario: ScenarioDef | undefined) =>
  PRESET_TRACKERS.has(t.id) || CONTROL_TRACKERS.has(t.id) || Boolean(sceneTracker(t, scenario));

/** 按当前局面随时重算的（控制了几个标记、按局面给的额外分）：手动改了，下一步就被算回去，不给改。 */
function recomputed(t: Tracker, scenario: ScenarioDef | undefined) {
  const scene = sceneTracker(t, scenario);
  return CONTROL_TRACKERS.has(t.id) || Boolean(scene?.controlledTokenDefIds || scene?.bonus?.per);
}

/** 座位面板里这个计数器能不能直接加减。 */
export const freelyCounted = (view: TableView, t: Tracker, scenario: ScenarioDef | undefined) =>
  t.owner === view.you && !recomputed(t, scenario) && (Boolean(view.freeSetup) || !settledByRules(t, scenario));

/** “手动修正”里能改的计数器：没有归属的和自己这一方的。自由桌面里主界面已经能点的不重复列。 */
export function fixableTrackers(view: TableView, scenario: ScenarioDef | undefined): Tracker[] {
  if (!view.you) return [];
  return view.trackers.filter((t) => {
    if (recomputed(t, scenario)) return false;
    if (t.owner === null) return true;
    return t.owner === view.you && (t.bonus || (!view.freeSetup && settledByRules(t, scenario)));
  });
}

/** 一笔待写理由的修正：问理由那条上写的话，和写完理由要发的操作。 */
export type Fix = { label: string; op: Op };

/** 理由写进操作。标记和门写在 correction：移除标记的 reason 已经用来说明怎么没的（拿取、拆除、摧毁），剧情条件要看它。 */
export const withReason = ({ op }: Fix, text: string): Op => ({ ...op, [/^(token|door)\./.test(op.type) ? "correction" : "reason"]: text });

/** 这一笔改的是哪一项：接着调同一项（只有增减多少、放哪一格不同）时，写了一半的理由留着；换了一项就从头写。 */
export function fixKey(op: Op): string {
  const { delta, actionsLeft, x, y, seq, ...item } = op;
  return JSON.stringify(item);
}

/** 桌上的标记和门能不能随手改：自由桌面和没有剧本的战役可以；标准遭遇战和有剧本的战役里它们牵着比分和剧情，收在“手动修正”里。 */
export const freeObjects = (view: TableView) => Boolean(view.freeSetup) || (view.mode !== "skirmish" && !view.story);

/** 计数器加减。正在给同一个计数器写理由时接着点，就累加到这一笔上；加减抵消了就不用改了。 */
export function trackerFix(t: Tracker, delta: number, open?: Op): Fix | null {
  const total = delta + (open?.type === "tracker.adjust" && open.trackerId === t.id ? (open.delta as number) : 0);
  if (total === 0) return null;
  return { label: `${t.name}${total > 0 ? "加" : "减"} ${Math.abs(total)}`, op: { type: "tracker.adjust", trackerId: t.id, delta: total } };
}

/** 手动改剩余行动，服务器只收 0～2。 */
export const MAX_ACTIONS = 2;
export function actionsFix(now: number, delta: number, open?: Op): Fix | null {
  const from = open?.type === "activation.setActions" ? (open.actionsLeft as number) : now;
  const actionsLeft = Math.max(0, Math.min(MAX_ACTIONS, from + delta));
  if (actionsLeft === now) return null;
  return { label: `剩余行动改成 ${actionsLeft}`, op: { type: "activation.setActions", actionsLeft } };
}
