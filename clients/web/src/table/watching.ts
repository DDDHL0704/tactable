// 两席各看各的演出，一席看完了另一席可能还在看上一段。各自报正在看什么，等着的一方在“等对方”下面看得到。

import type { Roll, TableView, Watching } from "../api/types";
import { isStep, type StoryNews } from "../campaign/storyNews";
import { isBattle, isCheck } from "./battle";
import type { LogBatch } from "./logBatches";
import { isKind } from "./logKind";

/**
 * 这一轮里同一组的第几次攻击。打完最后一枪常在同一步里换轮，先后看战报里谁在前，不看步号。
 * 战报截到了这一轮开头之后，或者有一枪的骰卡已经不在列表里，前面打过几次就说不准，没有。
 */
function nthAttack(view: TableView, r: Roll): number | undefined {
  const log = view.log.filter((l) => !l.undone);
  const before = log.slice(0, log.findIndex((l) => l.rollId === r.id) + 1);
  const start = before.map((l) => isKind(l, "round.start")).lastIndexOf(true);
  const round = before.slice(start + 1);
  if (!round.length || (start < 0 && view.log[0].seq > 1) || round.some((l) => isKind(l, "attack.result") && !l.rollId)) return undefined;
  const ids = new Set(round.map((l) => l.rollId));
  const group = view.groups.find((g) => g.figureIds.includes(r.attackerFigureId ?? ""));
  return view.rolls.filter((x) => ids.has(x.id) && isBattle(x) && group?.figureIds.includes(x.attackerFigureId ?? "")).length || undefined;
}

/** 说得出是战报里哪一批才报；说不出的（旧房间、战报截掉了），服务器也当没在看。 */
const within = (kind: Watching["kind"], batchId: string | undefined, index?: number): Watching | null => (batchId ? { kind, batchId, index } : null);

/**
 * 正在念的剧情，对方也全都看得到才报。有一条只给本席看就整段不报：对方那边什么都没弹，一说“在看剧情”就知道有秘密情报。
 * 只是记账的步骤不算在念的内容。指挥官方看得到全部目标，只给他的才算秘密。
 */
function sharedStory(view: TableView, { fresh, objectives }: Pick<StoryNews, "fresh" | "objectives">): Watching | null {
  const told = fresh.filter((e) => !isStep(e));
  if (!told.length || told.some((e) => e.onlySeat) || objectives.some((o) => (o.audience ?? o.seat) === "p1")) return null;
  return within("story", view.log.find((l) => l.seq === told[0].seq && l.batchId)?.batchId);
}

/** 现在盖着、放着的是哪一段，从最上面一层往下认；都没有就是看完了。story 是正在念的剧情，brief 是开着任务简报。 */
export function watchingNow(view: TableView, on: { story: Pick<StoryNews, "fresh" | "objectives"> | null; brief: boolean; roll: Roll | null; recap: boolean; step: LogBatch | null }): Watching | null {
  const r = on.roll;
  if (r) {
    // 检定停在重掷时结果还没写进战报，等写了再报。
    const batchId = view.log.find((l) => l.rollId === r.id && !l.undone && (!isCheck(r) || isKind(l, "check.result")))?.batchId;
    return isCheck(r) ? within("check", batchId) : within("attack", batchId, nthAttack(view, r));
  }
  if (on.brief) return { kind: "briefing" };
  if (on.story) return sharedStory(view, on.story);
  if (on.recap) return { kind: "round" };
  return on.step?.lines.some((l) => l.movement) ? within("move", on.step.lines[0].batchId) : null;
}

const WHAT = { check: "检定", move: "刚才的移动", story: "剧情", briefing: "任务简报", round: "换轮" };
export const watchingText = (w: Watching) => `对方在看${w.kind === "attack" ? (w.index ? `第 ${w.index} 次攻击` : "攻击") : WHAT[w.kind]}`;
