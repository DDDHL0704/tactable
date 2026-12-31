// 任务之间走到哪一步：能去哪几关、轮到谁选、这一席能按什么。星图和选关屏同一份判断，只差怎么摆。

import type { Seat } from "../api/types";
import type { CampaignStory, PreparationState, StoryMissionKind, Storybook } from "./story";

/** 放弃任务的后果，旧页面的确认框和选关屏写同一句。 */
export const DROPPED = "房间会归档，战役资源和牌退回任务开始时，带理由的手动修正保留";

export type OrderStep = { seat: Seat | null; text: string; state: "finished" | "inProgress" | "waiting" };

/** 开第一关之前双方各做一次的事，按先后排。没有这几步、或都做完了就没有。 */
export function openingOrder(prep: PreparationState | null | undefined): OrderStep[] | null {
  const picking = Boolean(prep?.sideDeck?.needsChoice && !prep.sideDeck.built);
  if (!prep || (prep.setupComplete && !picking)) return null;
  const steps: [Seat | null, string][] = [["p1", "选职业和议程"], ...(picking ? [["p2", "挑支线"] as [Seat, string]] : []), [null, "开始任务"]];
  const at = prep.setupComplete ? 1 : 0;
  return steps.map(([seat, text], i) => ({ seat, text, state: i < at ? "finished" : i === at ? "inProgress" : "waiting" }));
}

export type NextStep = {
  kind: (missionId: string) => StoryMissionKind;
  /** 议程加进来的支线：不是翻出来的牌，不登记，只有英雄方能开。 */
  agendas: ReadonlySet<string>;
  /** 选关时由哪一方选；固定的下一关没有。 */
  chooser: Seat | null;
  /** 登记过的支线；登记了 next 就只剩这几个，都打不了时是空的，和没登记不一样。 */
  registered: string[] | null;
  /** 能去的几关，主线在前。有任务在打时没有。 */
  candidates: string[];
  /** 下一步是空的，但还没打完：终局的奖励没领完，或者有人在当场定下一关。 */
  claiming: boolean;
  finished: boolean;
  /** 轮到这一席开任务（议程支线另算，见 opens）。 */
  mayStart: boolean;
  opens: (missionId: string) => boolean;
  /** 这一关归哪一方出发；谁都能开时是空的。 */
  opener: (missionId: string) => Seat | null;
  /** 选关这一步一关能打的都没有，也没登记过：只能跳过。 */
  stuck: boolean;
  canRegister: boolean;
  canWiden: boolean;
  skipId: string | null;
};

/** hold 是暂时不能开任务的原因（整备没做完之类）；sideDeck 是配了支线牌堆的存档，候选由牌堆定，不登记。 */
export function nextStep(book: Storybook, progress: CampaignStory, at: { activeRoomId?: string | null; hold?: string | true | null; sideDeck?: boolean }): NextStep {
  const { you, next } = progress;
  const kind = (id: string) => book.missions.find((m) => m.id === id)?.kind ?? "story";
  const idle = !at.activeRoomId;
  const agendas = new Set(progress.agendaSideMissionIds ?? []);
  const chooser = progress.choicesBy ?? null;
  const registered = progress.sideChoices ?? null;
  // 选关这一步可打的都没了（登记的打不了、或者能跳过的可选任务没有候选）也还没打完：还有人要选或跳过。
  // 终局还有延后的奖励没领（#905）：服务器领完才公布胜方和尾声，这期间不算打完，等的一方在星图上面写在等谁。
  // 打完一关当场定下一关时也是这个样子，只是等的是对方选关。
  const claiming = idle && !chooser && next.length === 0 && Boolean(progress.waitingFor || progress.choice);
  const mayStart = (!chooser || chooser === you) && !at.hold;
  return {
    kind,
    agendas,
    chooser,
    registered,
    candidates: idle ? [...next].sort((a, b) => Number(kind(a) === "side") - Number(kind(b) === "side")) : [],
    claiming,
    finished: idle && !chooser && !claiming && next.length === 0 && progress.played.some((p) => p.status === "settled"),
    mayStart,
    opens: (id) => (agendas.has(id) ? you === "p2" && !at.hold : mayStart),
    opener: (id) => (agendas.has(id) ? "p2" : chooser),
    stuck: idle && Boolean(chooser) && next.length === 0 && !registered,
    // 登记和放宽都是选关这一步、没有进行中的任务时，任一方都能做。
    // 登记只用于支线选关；主线选关的候选全是主线，书上没有翻牌这一步。
    canRegister: idle && Boolean(chooser) && !at.sideDeck && !registered && next.every((id) => book.missions.find((m) => m.id === id)?.kind === "side") && next.filter((id) => !agendas.has(id)).length > 1,
    canWiden: idle && Boolean(chooser) && Boolean(registered),
    skipId: idle && !at.hold ? (progress.skippableStepId ?? null) : null,
  };
}
