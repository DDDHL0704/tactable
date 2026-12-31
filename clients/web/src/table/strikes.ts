// 走之前先看清落在那儿会怎样：占哪几格、花几点，从那里打得到谁。
// 打得到谁由服务器按落点算（QueryLanding），这里只把落点理好、把回话变成地图上的线。
import type { Figure, LandingTargets, Token } from "../api/types";
import { coveredBy, landingAt, type Landing } from "./landing";
import type { MapCell } from "./MapView";
import { centerOf, type Line } from "./moments";

/** 从落点连到一个打得到的目标。by 是要再用哪个特殊行动才够得着，画虚线；直接能打的没有。named：行动名写在这条线上，mid 是写在线的几分之几处，没给就写在正中。 */
export type Strike = Line & { id: string; by?: string; named?: boolean; mid?: number };
export type WalkSpot = Landing & { cell: MapCell };
type At = { x: number; y: number };

/** 能停的每一处，连同占的整个底座。手里的点数就走得到的排在前面，盖着同一格时先认它。 */
export const walkSpots = (cells: MapCell[], size: { w: number; h: number }): WalkSpot[] =>
  cells.filter((c) => c.canEnd).map((c) => ({ key: `${c.x},${c.y}`, x: c.x, y: c.y, w: size.w, h: size.h, cell: c }));

/**
 * 点（指着）这一格是走到哪儿。先当它是底座左上格；不是的话，占好几格的棋子认一处盖得到它的。
 * 站着棋子的格子只认左上格：不然点一下旁边的人、点一下自己，就走过去了。
 */
export const spotAt = (spots: WalkSpot[], at: At, taken: (c: At) => boolean): WalkSpot | undefined =>
  taken(at) ? spots.find((s) => s.x === at.x && s.y === at.y) : (landingAt(spots, at.x, at.y) as WalkSpot | undefined);

/** 占好几格的棋子，停得下的每一处盖到的格子都标出来，点哪格都行。几点写在底座上，格子里不写。 */
export const spread = (spots: WalkSpot[], taken: (c: At) => boolean): MapCell[] =>
  coveredBy(spots).flatMap((c) => {
    const spot = spotAt(spots, c, taken);
    return spot ? [{ ...spot.cell, x: c.x, y: c.y, cost: -1, difficultExtra: 0, enemyExtra: 0 }] : [];
  });

/** 从落点到每个目标的线。直接能打到的就不再说还能靠什么行动打到。 */
export function strikesFrom(base: { x: number; y: number; w: number; h: number }, reply: LandingTargets, figures: Figure[], tokens: Token[], doors: { id: string; cx: number; cy: number }[] = []): Strike[] {
  const from: [number, number] = [base.x + base.w / 2, base.y + base.h / 2];
  const line = (id: string, by?: string): Strike[] => {
    const f = figures.find((x) => x.id === id);
    const t = f ? undefined : tokens.find((x) => x.id === id);
    // 打得破的门：连到整扇门中间。
    const d = f || t ? undefined : doors.find((x) => x.id === id);
    const to = centerOf(f) ?? (t && ([t.x + 0.5, t.y + 0.5] as [number, number])) ?? (d && ([d.cx, d.cy] as [number, number]));
    return to ? [{ id, from, to, r: f ? Math.min(f.w, f.h) / 2 : 0.42, ...(by ? { by } : {}) }] : [];
  };
  const seen = new Set(reply.attackTargetIds);
  return [
    ...reply.attackTargetIds.flatMap((id) => line(id)),
    ...reply.effects.flatMap((e) =>
      nameOnce(
        e.targetIds.flatMap((id) => {
          if (seen.has(id)) return [];
          seen.add(id);
          return line(id, e.label);
        }),
      ),
    ),
  ];
}

/** 一个行动只写一次名字，写在最长的那条线上：目标挤在一起时，每条都写就叠成一团。 */
function nameOnce(lines: Strike[]): Strike[] {
  const far = (s: Strike) => Math.hypot(s.to[0] - s.from[0], s.to[1] - s.from[1]);
  const longest = lines.reduce<Strike | null>((a, b) => (a && far(a) >= far(b) ? a : b), null);
  return lines.map((s) => (s === longest ? { ...s, named: true } : s));
}
