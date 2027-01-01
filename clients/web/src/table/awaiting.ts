import type { ChoiceView, Seat, TableView } from "../api/types";
import { inStatusPhase, option, storyDeploySeat, whoseTurn } from "./activation";
import { diceUse } from "./choiceDice";
import { rosterAwaiting, rosterStage } from "./roster";

/** 待选在等什么：说得出是选目标、改骰、防御的写明，别的一律“等你选择”。 */
function choiceText(c: ChoiceView) {
  if (c.kind === "attack.target") return "等你选目标";
  const use = diceUse(c);
  if (!use) return "等你选择";
  if (use === "defense") return "等你选防御";
  return use === "removeDie" || use === "replaceFrom" || use === "replaceTo" ? "等你选骰子" : "等你改骰";
}

/**
 * 桌面现在等我做什么，一句短话；不用我动就是 null。标签页标题和提示音都按它，状态条另有自己的写法。
 * 双方都能做的事只算在通常去做的那一方头上（战役结束回合算指挥官方的），免得对方顺手做了，这边白响一声。
 */
export function awaitingMe(view: TableView): string | null {
  const me = view.you;
  if (!me || view.campaignTaskStatus === "settled") return null;
  // 结局页里的奖励待选也是 choice。待选的编号只发给选择方。
  const choice = view.action?.choice;
  if (choice) return choice.id ? choiceText(choice) : null;
  if (view.story?.result || view.skirmishResult) return "打完了";
  const deploying = storyDeploySeat(view);
  if (deploying) return deploying === me ? "等你部署" : null;
  if (inStatusPhase(view)) return me === "p1" ? "等你部署和增援" : null;
  if (view.action?.phase === "status") return option(view, "statusDone")?.enabled ? "等你进下一回合" : null;
  if (view.activation) return view.activation.seat === me ? "轮到你" : null;
  const roster = rosterStage(view);
  if (roster) return rosterAwaiting(view, roster);
  // 升级前开的旧房间没有组军期，双方组好军后照旧由任一方开场。
  if (option(view, "skirmish.prepare")?.enabled) return "等你开局";
  if (!view.figures.some((f) => f.x !== null && !f.defeated)) return view.mode === "skirmish" && !view.groups.some((g) => g.owner === me) ? "等你组军" : null;
  const turn = whoseTurn(view);
  if (turn) return turn === me ? "轮到你" : null;
  return view.mode === "campaign" && me === "p1" ? "等你结束回合" : null;
}

/** 还没轮到谁行动，正等哪一方布置：摆英雄、放开场单位、剧本部署窗口。 */
export const setupSeat = (view: TableView): Seat | null => (view.activation ? null : view.action?.choice ? (view.action.waitingFor ?? view.action.activeSeat ?? null) : storyDeploySeat(view));

/**
 * 状态条打头的一句：现在等谁、等他做什么。开场状态条自己写，轮末结算时谁都不用动，返回 null。
 * mine 是等我。旁观者两边都按“等某方”写。
 */
export function leadOf(view: TableView, name: (s: Seat) => string): { who: Seat; mine: boolean; text: string; /** 还没人行动，等这一方挑一组。 */ start?: boolean } | null {
  if (view.campaignTaskStatus === "settled" || view.story?.result || view.skirmishResult) return null;
  const choice = view.action?.choice;
  const lead = (who: Seat | null | undefined, mine: string, theirs: string) => (who ? { who, mine: who === view.you, text: who === view.you ? mine : `等${name(who)}${theirs}` } : null);
  if (choice) return lead(view.action!.waitingFor ?? view.action!.activeSeat, "轮到你选", choice.waitText ?? "选择");
  // 剧本部署窗口可能是几选一（部署、增援或者拿威胁），快照不告诉等待方是哪种，所以对方只写在选，不说破。
  const deploying = storyDeploySeat(view);
  if (deploying) {
    // 候选只发给部署的一方。只剩补人可选时写增援，两样都有就都写；一组也放不下时仍写部署，底下只剩“完成”可点。
    const kinds = new Set(view.statusDeployment?.candidates.map((c) => c.kind));
    return lead(deploying, `轮到你${kinds.has("reinforce") ? (kinds.has("deploy") ? "部署和增援" : "增援") : "部署"}`, "选择");
  }
  if (inStatusPhase(view)) return view.statusEnding ? null : lead("p1", "轮到你部署和增援", "部署和增援");
  if (view.action?.phase === "status") return lead(view.action.activeSeat, "轮到你", "进入下一回合");
  if (view.activation) return lead(view.activation.seat, "轮到你", "行动");
  if (!view.figures.some((f) => f.x !== null && !f.defeated)) return null;
  const start = lead(whoseTurn(view), "轮到你激活", "激活");
  return start && { ...start, start: true };
}
