// 两问并成一问：给谁移动点、付费后走到哪。服务器把紧跟着的那一问的选项一起带来，点一次就答完。
import type { ChoiceView, TableView } from "../api/types";

/** 后一问的答案直接当这一问的答案。攻击那两种（反击、插入攻击）另有确认面板，不在这里换。 */
export const answersBoth = (c: ChoiceView | null | undefined) => c?.combined?.kind === "giveMovement" || c?.combined?.kind === "moveNow";

/** 换成并好的那一问来摆：问话、选项和替谁选都用后一问的，地图和待选区照平常画。 */
export function oneAsk(v: TableView): TableView {
  const c = v.action?.choice;
  if (!c || !answersBoth(c)) return v;
  const both = c.combined!;
  return { ...v, action: { ...v.action!, choice: { ...c, prompt: both.prompt, options: both.options, optionCount: both.options.length, figureId: both.figureId ?? c.figureId } } };
}
