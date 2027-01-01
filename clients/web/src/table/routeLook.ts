// 走之前看清这条路：服务器把一条路逐步试走给出来（QueryRoute），这里只理成地图上的线、每步的花费和沿途的短牌。
import type { RouteEvent, RouteStep } from "../api/types";

/** 按格为单位，整数是格线。和别处的路线一样，画的时候不用再挪半格。 */
type At = { x: number; y: number };
/** 走这一步花几点，写在走到的那一格的左边中间：右边中间是步数，上沿是血条，都让开。x 是底座左沿，y 是底座正中。why 是为什么多花。 */
export type RouteCost = At & { cost: number; why?: string };
type Side = "up" | "right" | "left" | "down";
/** 挂在格子旁边的短牌，x、y 是格子正中。sure：一定会发生；sides：不压着路线的几边。 */
export type RouteFlag = At & { text: string; sure: boolean; sides: Side[] };
/** line 是要走的路，rest 是走到一半停下以后到不了的那截。 */
export type RouteLook = { line: [number, number][]; rest: [number, number][]; costs: RouteCost[]; flags: RouteFlag[] };
type Base = { x: number; y: number; w: number; h: number };

const OUTCOME = { wounded: "负伤", withdrawn: "退出", defeated: "倒下" } as const;

/** 一件事写成几个字。服务器只说可能的，一律带“可能”。name：受伤的是别人时写出是谁。 */
export function flagText(e: RouteEvent, name?: string): string {
  const may = e.possible ? "可能" : "";
  switch (e.kind) {
    case "push":
      return `${may}推开 ${e.count ?? 1} 个，不能再走`;
    case "stop":
      return `${may}停在这里`;
    case "damage": {
      const end = e.outcome ? OUTCOME[e.outcome] : "";
      const hurt = e.amount ? `${may}受 ${e.amount} 伤害` : may && !end ? "可能受伤" : "";
      return [name, [hurt, end && (hurt ? end : `${may}${end}`)].filter(Boolean).join("，")].filter(Boolean).join(" ");
    }
    default:
      return `可能触发${e.sourceLabel ? `「${e.sourceLabel}」` : ""}`;
  }
}

/** 第一下先看、第二下才走：这条路上有多花的点，或者会触发什么。 */
export const worthLook = (steps: RouteStep[]) => steps.some((s) => s.difficultExtra > 0 || s.enemyExtra > 0 || s.events.length > 0);

/** name 给看得见的棋子叫什么。 */
export function routeLook(mover: Base & { id: string }, steps: RouteStep[], name: (figureId: string) => string | undefined): RouteLook {
  let size = { w: mover.w, h: mover.h };
  const points: [number, number][] = [[mover.x + size.w / 2, mover.y + size.h / 2]];
  for (const s of steps) {
    if (s.rotate) size = { w: size.h, h: size.w };
    points.push([s.x + size.w / 2, s.y + size.h / 2]);
  }
  const cut = steps.findIndex((s) => s.skipped);
  const end = cut < 0 ? points.length : cut + 1;
  const costs = steps.slice(0, end - 1).map((s, i): RouteCost => {
    const why = [s.difficultExtra ? "困难" : "", s.enemyExtra ? "敌方" : ""].filter(Boolean).join(" ");
    return { x: s.x, y: points[i + 1][1], cost: s.cost, ...(why ? { why } : {}) };
  });
  // 同一格上的几件事并成一块牌；已经写明退出、倒下的，不再说停在这里。
  const spots = new Map<string, { at: At; step: number; events: RouteEvent[] }>();
  steps.forEach((s, i) =>
    s.events.forEach((e) => {
      const key = `${e.at.x},${e.at.y}`;
      const spot = spots.get(key) ?? { at: e.at, step: i, events: [] };
      spot.events.push(e);
      spots.set(key, spot);
    }),
  );
  const flags = [...spots.values()].map(({ at, step, events }): RouteFlag => {
    const gone = events.some((e) => !e.possible && e.outcome && e.targetId === mover.id);
    // 一条能力里有几个操作服务器就报几次，写几份要按来源数，不按条数。
    const said = new Map<string, Set<unknown>>();
    for (const e of addUp(events.filter((e) => !(gone && e.kind === "stop")))) {
      const text = flagText(e, e.targetId && e.targetId !== mover.id ? name(e.targetId) : undefined);
      said.set(text, (said.get(text) ?? new Set()).add(e.kind === "reaction" ? e.sourceId : undefined));
    }
    return { x: at.x + 0.5, y: at.y + 0.5, text: [...said].map(([text, from]) => (from.size > 1 ? `${text} ×${from.size}` : text)).join("，"), sure: events.some((e) => !e.possible), sides: freeSides(points, step) };
  });
  return { line: points.slice(0, end), rest: cut < 0 ? [] : points.slice(cut), costs, flags };
}

/** 好几个来源在同一格打同一枚棋，服务器一份一份报，这里加起来写：三份 2 是受 6，不是受 2。 */
function addUp(events: RouteEvent[]): RouteEvent[] {
  const out: RouteEvent[] = [];
  for (const e of events) {
    const i = out.findIndex((o) => o.kind === "damage" && e.kind === "damage" && o.amount && e.amount && o.possible === e.possible && o.targetId === e.targetId);
    if (i < 0) out.push(e);
    else out[i] = { ...e, amount: out[i].amount! + e.amount! };
  }
  return out;
}

const SIDES: Record<Side, [number, number]> = { up: [0, -1], right: [1, 0], left: [-1, 0], down: [0, 1] };

/** 这一步进来和出去的两个方向都不占的那几边：牌子不压在线上。 */
function freeSides(points: [number, number][], step: number): Side[] {
  const here = points[step + 1];
  const used = [points[step], points[step + 2]].flatMap((p) => {
    if (!p) return [];
    const [dx, dy] = [p[0] - here[0], p[1] - here[1]];
    return Math.abs(dx) > Math.abs(dy) ? [dx > 0 ? "right" : "left"] : Math.abs(dy) > Math.abs(dx) ? [dy > 0 ? "down" : "up"] : [dx > 0 ? "right" : "left", dy > 0 ? "down" : "up"];
  });
  const sides = Object.keys(SIDES) as Side[];
  return sides.some((s) => !used.includes(s)) ? sides.filter((s) => !used.includes(s)) : sides;
}

/** 图上已经占着的一块，按格算。n 是盖住它有多要紧。 */
export type Taken = { x: number; y: number; w: number; h: number; n: number };

/**
 * 短牌的中心摆在哪，按格算。让得开线的几边里，挑盖住东西最少的；上下摆的左右不出图，左右摆会出图的不挑。
 * w、h 是牌子多大，land 是图的左沿和宽。
 */
export function placeFlag(f: RouteFlag, w: number, h: number, taken: Taken[], land: { x: number; w: number }): At {
  const spots = f.sides.map((side) => {
    const [dx, dy] = SIDES[side];
    const want = f.x + dx * (0.54 + w / 2);
    const x = Math.max(land.x + w / 2, Math.min(land.x + land.w - w / 2, want));
    const y = f.y + dy * (0.54 + h / 2);
    const over = taken.reduce((n, t) => n + (Math.abs(t.x + t.w / 2 - x) < (t.w + w) / 2 && Math.abs(t.y + t.h / 2 - y) < (t.h + h) / 2 ? t.n : 0), dx && x !== want ? 99 : 0);
    return { x, y, over };
  });
  const { x, y } = spots.reduce((a, b) => (b.over < a.over ? b : a));
  return { x, y };
}
