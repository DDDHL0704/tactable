import type { ChoiceView, TableView } from "../api/types";
import { inStatusPhase, option, storyDeploySeat, whoseTurn } from "./activation";
import { rosterAwaiting, rosterStage } from "./roster";

/** 待选在等什么：说得出是选目标、改骰、防御的写明，别的一律“等你选择”。 */
function choiceText(c: ChoiceView) {
  if (c.kind === "attack.target") return "等你选目标";
  if (c.kind === "attack.reroll" || c.prompt?.includes("重掷")) return "等你改骰";
  if (c.prompt?.includes("防御")) return "等你选防御";
  return "等你选择";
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
