// 两席各看各的演出，一席看完了另一席可能还在看上一段。各自报正在看什么，等着的一方在“等对方”下面看得到。

import type { Roll, TableView, Watching } from "../api/types";
import { isBattle, isCheck } from "./battle";
import type { LogBatch } from "./logBatches";
import { isKind } from "./logKind";

/** 这一轮里同一组的第几次攻击；和战报对不上时没有。 */
function nthAttack(view: TableView, r: Roll): number {
  const since = view.log.filter((l) => isKind(l, "round.start")).at(-1)?.seq ?? 0;
  const group = view.groups.find((g) => g.figureIds.includes(r.attackerFigureId ?? ""));
  return view.rolls.filter((x) => isBattle(x) && x.seq >= since && x.seq <= r.seq && group?.figureIds.includes(x.attackerFigureId ?? "")).length;
}

/** 现在盖着、放着的是哪一段，从最上面一层往下认；都没有就是看完了。 */
export function watchingNow(view: TableView, on: { story: boolean; roll: Roll | null; recap: boolean; step: LogBatch | null }): Watching | null {
  const r = on.roll;
  if (r) {
    const batchId = view.log.find((l) => l.rollId === r.id)?.batchId;
    if (isCheck(r)) return { kind: "check", batchId };
    return { kind: "attack", batchId, index: nthAttack(view, r) || undefined };
  }
  if (on.story) return { kind: "story" };
  if (on.recap) return { kind: "round" };
  return on.step?.lines.some((l) => l.movement) ? { kind: "move", batchId: on.step.lines[0].batchId } : null;
}

const WHAT = { check: "检定", move: "刚才的移动", story: "剧情", round: "换轮" };
export const watchingText = (w: Watching) => `对方在看${w.kind === "attack" ? (w.index ? `第 ${w.index} 次攻击` : "攻击") : WHAT[w.kind]}`;
