// 还剩行动就结束了激活：不拦着再问一遍，原处留一句，马上能撤回来。

import { useEffect, useState } from "react";
import type { TableView } from "../api/types";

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
  return [spare?.step ? spare : null, setSpare] as const;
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
