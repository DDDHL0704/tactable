// 离赢还差什么：从桌面上数得出来的几样，右栏的任务目标和任务结束时那句局面共用一套数法。

import type { TableView, TokenDef, UnitDef } from "../api/types";
import { storyZh } from "../campaign/story";
import { maxHealth } from "./activation";
import { figureName, tokenName, zhName } from "./labels";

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

/** 倒下就输的那枚棋子还有几点生命。同名的只有它一枚时不带编号。 */
export function guarded(view: TableView, units: Map<string, UnitDef>): { id: string; name: string; now: number; max: number } | null {
  const f = view.figures.find((x) => x.id === view.story?.protectedFigureId);
  if (!f) return null;
  const unit = units.get(f.unitDefId);
  const alone = unit && view.figures.every((x) => x === f || x.unitDefId !== f.unitDefId);
  const max = maxHealth(f, unit);
  return { id: f.id, name: alone ? zhName(unit) : figureName(f, units), now: f.defeated ? 0 : Math.max(0, max - f.damage), max };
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
