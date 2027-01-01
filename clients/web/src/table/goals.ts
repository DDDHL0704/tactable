// 离赢还差什么：从桌面上数得出来的几样，右栏的任务目标和任务结束时那句局面共用一套数法。

import type { Seat, TableView, TokenDef, UnitDef } from "../api/types";
import { storyZh, type Objective, type ObjectiveCount } from "../campaign/story";
import { maxHealth } from "./activation";
import { sayFigure, tokenName } from "./labels";

/** 地图上有生命的标记按名字归在一起；生命一样的合写一次，受伤的排前面。 */
export function breakables(view: TableView, tokenDefs: Map<string, TokenDef>): { name: string; ids: string[]; left: number; hp: { now: number; max: number; count: number }[] }[] {
  type Group = { ids: string[]; hp: Map<string, { now: number; max: number; count: number }> };
  const groups = new Map<string, Group>();
  for (const t of view.tokens) {
    // 盖着的不说是什么；打满伤害还留在原地的不算剩下的。
    if (t.health == null || !t.faceUp || t.incapacitated) continue;
    const now = Math.max(0, t.health - (t.damage ?? 0));
    const name = tokenName(t, t.defId ? tokenDefs.get(t.defId) : undefined);
    const group: Group = groups.get(name) ?? { ids: [], hp: new Map() };
    const key = `${now}/${t.health}`;
    group.hp.set(key, { now, max: t.health, count: (group.hp.get(key)?.count ?? 0) + 1 });
    group.ids.push(t.id);
    groups.set(name, group);
  }
  return [...groups].map(([name, { ids, hp }]) => {
    const list = [...hp.values()].sort((a, b) => a.now / a.max - b.now / b.max);
    return { name, ids, left: ids.length, hp: list };
  });
}

/** 英雄方的进度说的就是这种东西、也写了还差几个。写明了数的是哪几个标记就照它认；没写的名字和个数都对得上才算，别的进度碰巧差一样多的不算。 */
export const countedBy = (view: TableView, thing: { name: string; ids: string[]; left: number }) =>
  (view.story?.progress ?? []).some(
    (p) => p.seat === "p2" && p.total - p.done === thing.left && (p.tokenIds ? thing.ids.every((id) => p.tokenIds!.includes(id)) : storyZh(p.label).includes(thing.name)),
  );

/** 英雄里已经负伤（或退出）的有几位；不是战役、或者这一关负伤几位和胜负无关就没有。 */
export function woundedHeroes(view: TableView, isHero: (unitDefId: string) => boolean): { down: number; all: number } | null {
  const heroes = view.mode === "campaign" && view.story?.hasAllHeroesWoundedEnding !== false ? view.figures.filter((f) => f.owner === "p2" && isHero(f.unitDefId)) : [];
  if (!heroes.length) return null;
  return { down: heroes.filter((f) => f.flags.wounded || f.flags.withdrawn || f.defeated).length, all: heroes.length };
}

type Progress = NonNullable<NonNullable<TableView["story"]>["progress"]>[number];
const sameIds = (a: string[], b: string[]) => a.length === b.length && a.every((id) => b.includes(id));
/** 进度里已经写着的就是这一样：数的是同一个计数器，或者两个数都对得上、说的也是同一批标记。进度从不数一块地方里有几个人。 */
const told = (c: ObjectiveCount, o: Objective, p: Progress) =>
  p.seat === o.seat &&
  (!p.objectiveId || p.objectiveId === o.id) &&
  !c.regionLabel &&
  (c.trackerId || p.trackerId ? c.trackerId === p.trackerId : p.done === c.current && p.total === c.target && (!p.tokenIds || (c.tokenIds !== undefined && sameIds(c.tokenIds, p.tokenIds))));

/** 目标里数得出来、进度没写的几样。 */
export const goalCounts = (o: Objective, progress: Progress[]): ObjectiveCount[] => (o.counts ?? []).filter((c) => !progress.some((p) => told(c, o, p)));

/** 数的是什么：哪块地方、哪一方的，如“机库守军单位”“撤离区英雄”。unitOf 是这一方的单位怎么叫。 */
export const countName = (c: ObjectiveCount, unitOf: (s: Seat) => string): string => {
  const what = c.seat ? c.label.replace("单位", unitOf(c.seat)) : c.label;
  // 有的区域是专为数人画的，名字就叫“某某人数”。
  return c.regionLabel ? c.regionLabel.replace(/人数$/, "") + what.replace(/^区(域外|内)/, "") : what;
};

/** 现在几个、要到几个。要多的写成分数；要少的上限写在后面，清空的只写还剩几个。 */
export const countLimit = (c: ObjectiveCount): string => (c.direction === "up" ? `/${c.target}` : c.target === 0 ? "" : c.op === "eq" ? `要 ${c.target}` : `最多 ${c.target}`);

/** 认一条目标：剧本常沿用原编号换内容，连文字一起比。 */
export const goalKey = (o: Objective) => `${o.id}\t${storyZh(o)}`;
/** 原来有、现在没有了的目标。 */
export function goalsGone(was: TableView, now: TableView): string[] {
  const here = new Set((now.story?.objectives ?? []).map(goalKey));
  return now.story ? (was.story?.objectives ?? []).map(goalKey).filter((k) => !here.has(k)) : [];
}

/** 目标收成一行时写哪个数：自己这边头一样。name 是这个数叫什么；和任务名一起放不下的 long 是 true，由它占任务名的位置。 */
export function tallyOf(view: TableView, seat: Seat): { name: string; long: boolean; now: number; limit: string } | null {
  const progress = (view.story?.progress ?? []).filter((p) => p.seat === seat);
  const goals = (view.story?.objectives ?? []).filter((o) => o.seat === seat);
  const [p] = progress;
  const counted = goals.flatMap((o) => (o.counts ?? []).map((c) => ({ o, c })));
  // 进度的名字可能就是整句目标；同一样在 counts 里另有短名，用短的。
  const c = p ? counted.find((x) => told(x.c, x.o, p))?.c : counted[0]?.c;
  if (!p && !c) return null;
  const name = (c ? countName(c, (s) => (s === seat ? "己方单位" : "敌人")) : storyZh(p!.label).replace(/[。.]$/, "")).replace(/^英雄(?=负伤$)/, "");
  return { name, long: name.length > 3, now: p?.done ?? c!.current, limit: p ? `/${p.total}` : countLimit(c!) };
}

/** 倒下就输的那枚棋子还有几点生命。 */
export function guarded(view: TableView, units: Map<string, UnitDef>): { id: string; name: string; now: number; max: number } | null {
  const f = view.figures.find((x) => x.id === view.story?.protectedFigureId);
  if (!f) return null;
  const unit = units.get(f.unitDefId);
  const max = maxHealth(f, unit);
  return { id: f.id, name: sayFigure(f, units, view), now: f.defeated ? 0 : Math.max(0, max - f.damage), max };
}

/** 因为哪一条结束的，一句话。服务器写明了就照它写；分不清、不能说时没有。 */
export function endReason(view: TableView): string | null {
  const result = view.story?.result;
  if (result?.reasonText) return result.reasonText;
  switch (result?.reason) {
    case "roundLimit":
      return `打到了第 ${view.round} 回合`;
    case "heroesWounded":
      return "英雄全部负伤或退出";
    case "objective":
      return "达成了任务目标";
    default:
      return null;
  }
}

/**
 * 任务结束时的局面，一句话：第几回合、打得坏的物件还剩几个、负伤了几位英雄、要保护的那位还剩几点生命。
 * 哪一方的进度服务器给了就照它写，没给的写桌面上数得出来的。上面 endReason 写过的不再写。
 */
export function standing(view: TableView, tokenDefs: Map<string, TokenDef>, isHero: (unitDefId: string) => boolean, guard?: ReturnType<typeof guarded>): string {
  const progress = view.story?.progress ?? [];
  const reason = view.story?.result?.reason;
  const has = (seat: "p1" | "p2") => progress.some((p) => p.seat === seat);
  const wounded = has("p1") || reason === "heroesWounded" ? null : woundedHeroes(view, isHero);
  // 英雄全倒下就是指挥官方数满的那一条。
  const left = reason === "heroesWounded" ? progress.filter((p) => p.seat !== "p1" || p.done < p.total) : progress;
  return [
    // 轮末结算的那一轮已经打完，激活到一半分出胜负的还没有。
    ...(reason === "roundLimit" ? [] : [`第 ${view.round} 回合${view.phase === "status" || view.statusStarting || view.statusEnding ? "结束" : ""}`]),
    ...left.map((p) => `${storyZh(p.label).replace(/[。.]$/, "")} ${p.done}/${p.total}`),
    ...(has("p2") ? [] : breakables(view, tokenDefs).map((g) => `${g.name}还剩 ${g.left} 个`)),
    ...(wounded ? [`英雄负伤 ${wounded.down}/${wounded.all}`] : []),
    // 倒下了就是上面那句原因。
    ...(guard?.now ? [`${guard.name}还剩 ${guard.now} 点生命`] : []),
  ].join("，");
}
