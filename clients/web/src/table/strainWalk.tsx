// 移动点不够时用疲劳补着走到底：点一格、确认一次，不用先一点点换移动点再走。
import type { AttackTarget, ReachCell, TableView } from "../api/types";
import type { MapCell } from "./MapView";

/**
 * 正在行动的英雄还能补几点，数目由服务器算。还没花移动行动、手里也没有移动点时不算：那时该先点“移动”，
 * 不能让人以为只有花疲劳才走得了。行动用完以后只剩这一条路，照样给。
 * 手里有点却一格都走不到（旁边是困难地形）时也给，补上就走得动了。
 */
export function strainRoom(view: TableView): number {
  const a = view.action;
  if (!a || (!a.movementPoints && a.actionsLeft > 0)) return 0;
  return a.strainMoveRemaining ?? 0;
}

/** 手里的点数走不到、补上疲劳就能停的格子，strain 是要补几点。 */
export const farCells = (all: ReachCell[], mp: number, near: { x: number; y: number }[]): MapCell[] =>
  all.filter((c) => c.canEnd && c.cost > mp && !near.some((n) => n.x === c.x && n.y === c.y)).map((c) => ({ ...c, pick: true, strain: c.cost - mp }));

/** 点到的敌人既打得到、脚下又停得进去（巨型棋子会把它推开），或者踩得上去的物件也打得到：先问要哪一样，不能一点就走过去。 */
export type HitOrStep = { target: AttackTarget; /** 不是打它，是对它做这件目标里的事。 */ deed?: string; cell?: { x: number; y: number }; step: { x: number; y: number }; seq: number };

export function HitOrStepAsk({ on, deed, onHit, onStep }: { on: AttackTarget["kind"]; deed?: string; onHit: () => void; onStep: () => void }) {
  return (
    <span className="hud-spare" role="alert">
      <button className="primary" onClick={onHit}>
        {deed ?? "看攻击"}
      </button>
      <button className="hud-end" onClick={onStep}>
        {on === "figure" ? "走过去，推开它" : "走过去"}
      </button>
    </span>
  );
}

/** strain 是 0：花手里的点数就走得到，只是先看看落在哪儿。 */
export type StrainStep = { x: number; y: number; strain: number; seq: number };

/** 走之前先问一句：要补疲劳的，或者手机上占好几格的棋子（没有悬停，先看清占哪几格）。 */
export function StrainAsk({ step, onGo, onStay }: { step: StrainStep; onGo: () => void; onStay: () => void }) {
  return (
    <span className="hud-spare" role="alert">
      {step.strain > 0 && `走到那格要再受 ${step.strain} 点疲劳`}
      <button className="primary" onClick={onGo}>
        走过去
      </button>
      <button className="hud-end" onClick={onStay}>
        算了
      </button>
    </span>
  );
}
