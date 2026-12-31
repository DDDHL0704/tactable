// 还剩行动就结束了激活：不拦着再问一遍，原处留一句，马上能撤回来。只有什么都还没做就结束，才先问一句。

import { useEffect, useState } from "react";
import type { TableView } from "../api/types";
import { inStatusPhase } from "./activation";

/** left 是剩下没用的行动；before 是结束之前能撤的那一步，step 是“结束激活”自己那一步。 */
export type Spare = { left: number; before?: string; step?: string };

/** 点“结束激活”那一刻记下的；行动用完了、组里还没有棋子在行动，就没有可说的。 */
export function leftBehind(view: TableView): Spare | null {
  const left = view.activation?.figureId ? (view.action?.actionsLeft ?? view.activation.actionsLeft) : 0;
  return left > 0 ? { left, before: view.undoTarget?.id } : null;
}

/** 最新一步变了：头一次变的就是“结束激活”，再变就是又走了一步（谁走的都算），提示收起。 */
export function onStep(spare: Spare | null, top: string | undefined): Spare | null {
  if (!spare || top === (spare.step ?? spare.before)) return spare;
  return spare.step === undefined && top ? { ...spare, step: top } : null;
}

export function useSpare(view: TableView) {
  const [spare, setSpare] = useState<Spare | null>(null);
  const top = view.undoTarget?.id;
  useEffect(() => setSpare((s) => onStep(s, top)), [top]);
  // 本轮最后一次激活接着就进状态阶段，中间没有新的一步；那时该做的是部署，这句不再说，撤销在右上角。
  return [spare?.step && !inStatusPhase(view) ? spare : null, setSpare] as const;
}

/**
 * 刚轮到这枚棋子、什么都没做就点了“结束激活”，多半是点错了：返回这一刻的标识，先问一句。
 * 带上 seq：问完又做了别的，这次确认就作废。旧服务器没有 action，不问。
 */
export function untouched(view: TableView): string | null {
  const id = view.activation?.figureId, a = view.action;
  return id && a && a.actionsLeft > 0 && a.actionIndex === 0 && !a.movementPoints && !a.strainMoveUses ? `${id}@${view.seq}` : null;
}

export function EndAsk({ onEnd, onStay }: { onEnd: () => void; onStay: () => void }) {
  return (
    <span className="hud-spare" role="alert">
      一个行动都没用
      <button className="primary" onClick={onStay}>
        接着行动
      </button>
      <button className="hud-end" onClick={onEnd}>
        就到这里
      </button>
    </span>
  );
}

/** 快赢时被问住的是哪一步，键上就写哪一步。从“结束”进来只写“做别的”，会读成回去另选，一点剩下的行动全没了。 */
export const winOther = (op: string, ending: boolean) => (!ending ? "做别的" : op === "activation.end" ? "仍要结束" : "仍要换人");

/** 做一步就赢，却要就此结束、或者把最后一个行动花在别处：问一句，同一次激活只问一次。 */
export function WinAsk({ label, other, onWin, onOther }: { label: string; other: string; onWin: () => void; onOther: () => void }) {
  return (
    <span className="hud-spare win" role="alert">
      {label}就能赢
      <button className="primary" onClick={onWin}>
        {label}
      </button>
      <button className="hud-end" onClick={onOther}>
        {other}
      </button>
    </span>
  );
}

export function SpareNote({ spare, onUndo }: { spare: Spare; onUndo: () => void }) {
  return (
    <span className="hud-spare" role="status">
      还有 {spare.left} 个行动没用
      <button className="hud-end" onClick={onUndo}>
        撤销
      </button>
    </span>
  );
}
