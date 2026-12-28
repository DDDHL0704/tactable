// 对方这次激活留在地图上的痕迹：谁从哪走到哪，打了谁。只看推来的桌面，记住当场见过的。

import { otherSeat, type TableView } from "../api/types";
import type { LogBatch } from "./logBatches";
import { centerOf, jumped, walkedTo, type FoeTrail, type Moments } from "./moments";
import type { DoorObject } from "./objects";

/** 记到上一份桌面为止。换图、换轮、换了激活、换了组都从头记。 */
export type FoeWalk = {
  view: TableView;
  /** 上一次算进来的那份变化。 */
  at: number;
  activation: string | null;
  group: string | null;
  /** 每枚棋子走过的每一格的中心，从出发的那格开始。 */
  paths: Map<string, [number, number][]>;
  /** 这次激活里见过的那次攻击。只凭组号认不出来：同一组上一轮打过，骰卡还留在桌上。 */
  rollId: string | null;
};

/** 拿新的一份桌面接着记。step 是对方刚做的最后一步，没有（自己动过手了）就清掉。 */
export function followFoe(was: FoeWalk | null, view: TableView, step: LogBatch | null, moments: Moments | null): FoeWalk | null {
  const foe = view.you && otherSeat(view.you);
  if (!foe || !step) return null;
  const at = moments?.at ?? 0;
  if (was && was.view === view && (!moments || was.at === at)) return was;

  const now: FoeWalk = { view, at: was?.at ?? 0, activation: view.action?.activationId ?? was?.activation ?? null, group: null, paths: new Map(), rollId: null };
  const goesOn = was && was.view.map.id === view.map.id && was.view.round === view.round && (was.activation === null || was.activation === now.activation);
  // 撤销后路还在，画的时候只留到棋子现在站的地方；攻击不留，退回来的骰卡可能是更早的。
  if (goesOn) Object.assign(now, { group: was.group, paths: new Map(was.paths), rollId: jumped(was.view, view) ? null : was.rollId });

  const roll = view.rolls.at(-1);
  const attacker = roll?.kind === "attack" && roll.seat === foe ? view.figures.find((f) => f.id === roll.attackerFigureId) : undefined;
  const struck = roll && attacker && roll.seq >= step.lines[0].seq ? { rollId: roll.id, group: attacker.groupId } : null;
  if (struck && struck.rollId !== now.rollId) {
    if (struck.group !== now.group) now.paths.clear();
    Object.assign(now, struck);
  }
  if (moments && moments.at !== now.at) {
    now.at = moments.at;
    for (const m of moments.moved) {
      const f = view.figures.find((x) => x.id === m.id && x.owner === foe);
      const to = centerOf(f);
      if (!f || !to) continue;
      if (f.groupId !== now.group) {
        now.group = f.groupId;
        now.paths.clear();
        // 攻击的效果带着别的组走了一段，还是这一步的事。
        if (!struck) now.rollId = null;
      }
      const stops = m.trail.map(([dx, dy]): [number, number] => [to[0] + dx, to[1] + dy]);
      const before = now.paths.get(f.id);
      now.paths.set(f.id, before ? [...walkedTo(before, stops[0]), ...stops.slice(1)] : stops);
    }
  }
  return now;
}

/** 记下来的画成线。攻击线从攻击者现在站的地方指向目标，骰卡换了就不画。 */
export function trailOf(walk: FoeWalk | null, doors: DoorObject[]): FoeTrail | null {
  if (!walk) return null;
  const { view } = walk;
  const moves = [...walk.paths].flatMap(([id, path]) => {
    const f = view.figures.find((x) => x.id === id && !x.defeated);
    const to = centerOf(f);
    return f && to ? [{ from: path[0], via: walkedTo(path, to).slice(1, -1), to, r: Math.min(f.w, f.h) * 0.38 }] : [];
  });
  const roll = view.rolls.at(-1);
  const from = roll && roll.id === walk.rollId ? centerOf(view.figures.find((f) => f.id === roll.attackerFigureId)) : null;
  let shot: FoeTrail["shot"] = null;
  if (roll && from) {
    const target = view.figures.find((f) => f.id === roll.targetFigureId);
    const token = roll.target?.kind === "token" ? view.tokens.find((t) => t.id === roll.target!.id) : undefined;
    const door = roll.target?.kind === "door" ? doors.find((d) => d.id === roll.target!.id) : undefined;
    const cell = roll.targetCell ?? token;
    const to: [number, number] | null = centerOf(target) ?? (door ? [door.cx, door.cy] : cell ? [cell.x + 0.5, cell.y + 0.5] : null);
    if (to) shot = { from, to, r: target ? Math.min(target.w, target.h) * 0.42 : 0.35 };
  }
  return moves.length || shot ? { seat: otherSeat(view.you!), moves, shot } : null;
}
