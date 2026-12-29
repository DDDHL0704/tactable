// 移动点不够时用疲劳补着走到底：点一格、确认一次，不用先一点点换移动点再走。
import type { Figure, ReachCell, TableView } from "../api/types";
import type { MapCell } from "./MapView";

/** 一次激活最多用两点疲劳换移动点。 */
const LIMIT = 2;

/**
 * 正在行动的英雄还能补几点。还没花移动行动、手里也没有移动点时不算：那时该先点“移动”，
 * 不能让人以为只有花疲劳才走得了。行动用完以后只剩这一条路，照样给。
 */
export function strainRoom(view: TableView, figure: Figure | undefined, endurance: number | null | undefined): number {
  const a = view.action;
  if (!a || !figure || a.figureId !== figure.id || a.choice || view.activation?.seat !== view.you) return 0;
  if (!a.available.some((o) => o.type === "action.strainMove" && o.enabled)) return 0;
  if (!a.movementPoints && a.actionsLeft > 0) return 0;
  // 手里有点却走不了（攻击后不能再动这类）：补了也没用。
  if (a.movementPoints && !a.available.some((o) => o.type === "figure.move" && o.enabled)) return 0;
  return Math.max(0, Math.min(LIMIT - a.strainMoveUses, (endurance ?? 0) - figure.strain));
}

/** 手里的点数走不到、补上疲劳就能停的格子，strain 是要补几点。 */
export const farCells = (all: ReachCell[], mp: number, near: { x: number; y: number }[]): MapCell[] =>
  all.filter((c) => c.canEnd && c.cost > mp && !near.some((n) => n.x === c.x && n.y === c.y)).map((c) => ({ ...c, pick: true, strain: c.cost - mp }));

/** 点到的敌人既打得到、脚下又停得进去（巨型棋子会把它推开）：先问要哪一样，不能一点就走过去。 */
export type HitOrStep = { figureId: string; cell?: { x: number; y: number }; step: { x: number; y: number }; seq: number };

export function HitOrStepAsk({ onHit, onStep }: { onHit: () => void; onStep: () => void }) {
  return (
    <span className="hud-spare" role="alert">
      <button className="primary" onClick={onHit}>
        看攻击
      </button>
      <button className="hud-end" onClick={onStep}>
        走过去，推开它
      </button>
    </span>
  );
}

export type StrainStep = { x: number; y: number; strain: number; seq: number };

export function StrainAsk({ step, onGo, onStay }: { step: StrainStep; onGo: () => void; onStay: () => void }) {
  return (
    <span className="hud-spare" role="alert">
      走到那格要再受 {step.strain} 点疲劳
      <button className="primary" onClick={onGo}>
        走过去
      </button>
      <button className="hud-end" onClick={onStay}>
        算了
      </button>
    </span>
  );
}
