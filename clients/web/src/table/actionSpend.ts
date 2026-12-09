import { useRef } from "react";
import type { Op, TableView } from "../api/types";

type Run = (op: Op) => Promise<boolean>;

/**
 * 过渡做法：服务器还不会自动扣行动，前端在“移动”“攻击”之后替玩家扣一个（activation.setActions）。
 * 后端的激活状态机接手后，删掉这个文件和 Table 里的两处调用即可。
 *
 * - 只管自己正在行动的那枚棋子；别的棋子、对方的棋子、备战区里的落子都不扣。
 * - 移动：第一次落子扣一个。同一个移动行动里分几段走（接着拖）不再扣；
 *   做了别的事让剩余行动又变少了（攻击、点圆点），或者换了棋子，下一次落子算新的移动。
 * - 攻击：攻击掷骰发出去就扣一个，没打中也算用掉了行动。
 * - 扣错了可以在状态条上点圆点退回。
 */
export function useActionSpend(view: TableView, run: Run) {
  // 上一次因为移动扣过行动的棋子，和扣完后应剩的行动数。
  const moving = useRef<{ key: string; left: number } | null>(null);

  const mine = () => {
    const a = view.activation;
    return a && a.figureId && view.you === a.seat ? a : null;
  };
  const spend = (left: number) => run({ type: "activation.setActions", actionsLeft: left });

  return {
    /** 棋子落子成功后调用。 */
    afterMove(figureId: string) {
      const a = mine();
      if (!a || a.figureId !== figureId || a.actionsLeft <= 0) return;
      const key = `${a.groupId}:${figureId}`;
      // 剩余行动没再变少（包括扣行动的请求还在路上）：还是同一个移动行动。
      const m = moving.current;
      if (m && m.key === key && a.actionsLeft >= m.left) return;
      moving.current = { key, left: a.actionsLeft - 1 };
      void spend(a.actionsLeft - 1);
    },
    /** 攻击掷骰发出成功后调用。 */
    afterAttack(attackerId: string) {
      const a = mine();
      moving.current = null;
      if (!a || a.figureId !== attackerId || a.actionsLeft <= 0) return;
      void spend(a.actionsLeft - 1);
    },
  };
}
