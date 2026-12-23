// 可攻击的标记物和门（CONTRACT 第 12 节）：桌面上怎么认门、怎么给攻击目标起名字。

import type { AttackTarget, MapDef, MapEdge, Roll, Seat, TableView, Token, TokenDef, UnitDef } from "../api/types";
import { stageRegions, type StoryDoor } from "../campaign/story";
import { figureName, tokenName } from "./labels";
import { edgeSegment } from "./MapView";

/**
 * 桌面上的一扇门：剧本编成一扇的几条门边算一扇（id 用门组 ID），其余门边各算一扇（id 用边 ID），
 * 和 attack.roll、object.adjust、door.destroy 的门目标一致。拆掉的门边不在地图里，自然不出现。
 * health 为 null 是不能攻击；incapacitated 是打满伤害后按设定留在原地（#404），也不能再攻击；cx、cy 是整扇门的中点（格子单位），画锁和生命用。
 */
export type DoorObject = {
  id: string;
  /** 剧本门组（开关用 doorId），否则是单条门边（开关用 edgeId）。 */
  grouped: boolean;
  edgeIds: string[];
  name: string | null;
  open: boolean;
  locked: boolean;
  /** 能用互动开门的几方（#179）；null 是没限定，双方都能开（仍看 locked）。限定了就以它为准，锁不挡这几方（服务器同样这么判）。 */
  openSeats: Seat[] | null;
  /** 看的这一方开不了：限定了开门的几方而这一方不在里面，或者没限定、门锁着。地图上画锁。 */
  shut: boolean;
  health: number | null;
  damage: number;
  incapacitated: boolean;
  cx: number;
  cy: number;
};

function center(edges: MapEdge[]) {
  const segs = edges.map((e) => edgeSegment(e.id)).filter((s) => s !== null);
  const avg = (f: (s: [number, number, number, number]) => number) => segs.reduce((n, s) => n + f(s), 0) / Math.max(1, segs.length);
  return { cx: avg((s) => (s[0] + s[2]) / 2), cy: avg((s) => (s[1] + s[3]) / 2) };
}

export function doorObjects(map: MapDef, storyDoors: StoryDoor[] | null | undefined, you: Seat | null): DoorObject[] {
  const shut = (locked: boolean, seats: Seat[] | null) => (seats !== null ? !(you && seats.includes(you)) : locked);
  const edges = new Map(map.edges.filter((e) => e.kind === "door").map((e) => [e.id, e]));
  const grouped = new Set<string>();
  const out: DoorObject[] = [];
  for (const d of storyDoors ?? []) {
    const list = d.edgeIds.map((id) => edges.get(id)).filter((e) => e !== undefined);
    if (!list.length) continue;
    list.forEach((e) => grouped.add(e.id));
    out.push({
      id: d.id,
      grouped: true,
      edgeIds: list.map((e) => e.id),
      name: d.nameZh?.trim() || d.name?.trim() || null,
      // 门组全部边打开才算开着（第 11 节）。
      open: list.every((e) => e.open),
      locked: d.locked ?? list.some((e) => e.locked),
      openSeats: d.openSeats ?? null,
      shut: shut(d.locked ?? list.some((e) => e.locked), d.openSeats ?? null),
      health: d.health ?? null,
      damage: d.damage ?? 0,
      incapacitated: Boolean(d.incapacitated),
      ...center(list),
    });
  }
  for (const e of edges.values()) {
    if (grouped.has(e.id)) continue;
    const openSeats = e.openSeats ?? null;
    out.push({
      id: e.id,
      grouped: false,
      edgeIds: [e.id],
      name: null,
      open: Boolean(e.open),
      locked: Boolean(e.locked),
      openSeats,
      shut: shut(Boolean(e.locked), openSeats),
      health: e.health ?? null,
      damage: e.damage ?? 0,
      incapacitated: Boolean(e.incapacitated),
      ...center([e]),
    });
  }
  return out;
}

/** 多格物件（#1078）：附加格指向的主标记，攻击和读生命都用它；不是附加格就是自己。 */
export const objectHost = (tokens: Token[], t: Token) => (t.attackTargetId && tokens.find((x) => x.id === t.attackTargetId)) || t;

/** 主标记连同指向它的附加格：选目标时几格一起画准星。 */
export const objectParts = (tokens: Token[], host: Token) => tokens.filter((x) => x.id === host.id || (x.attackTargetId === host.id && !x.carrierFigureId));

/** 附加格画生命时借主标记的生命、伤害和失能，几格显示同一个数，一起更新。 */
export function withObjectHealth(tokens: Token[], t: Token): Token {
  const host = objectHost(tokens, t);
  return host === t ? t : { ...t, health: host.health, damage: host.damage, incapacitated: host.incapacitated };
}

/** 开着的门、失能的门不能攻击；拆掉的已经不在列表里。 */
export const canAttackDoor = (d: DoorObject) => d.health !== null && !d.open && !d.incapacitated;

/**
 * 攻击记录的目标名字。桌上还找得到目标就按界面的叫法写（英雄带单位名，和攻击方一致）；
 * 找不到（标记物打掉后被移走）再用记录自带的出手时名字 targetLabel，旧记录没有才退回笼统的叫法。
 */
export function targetName(r: Roll, view: TableView, units: Map<string, UnitDef>, tokenDefs: Map<string, TokenDef>) {
  const target: AttackTarget | null = r.target ?? (r.targetFigureId ? { kind: "figure", id: r.targetFigureId } : null);
  if (!target || target.kind === "figure") {
    const f = view.figures.find((x) => x.id === target?.id);
    return f || !r.targetLabel ? figureName(f, units) : r.targetLabel;
  }
  if (target.kind === "token") {
    const t = view.tokens.find((x) => x.id === target.id);
    return t ? tokenName(t, t.defId ? tokenDefs.get(t.defId) : undefined) : r.targetLabel || "标记物";
  }
  // 区域互动：先用记录自带的 targetLabel（#1152，检定当时公开的区域名，两方一样）；
  // 旧记录没有，再按指挥官方剧本里的区域名（#1147），英雄方看不到剧本，都没有就叫“区域”。
  if (target.kind === "region") {
    if (r.targetLabel) return r.targetLabel;
    const region = view.story ? stageRegions(view.story).find((x) => x.id === target.id) : undefined;
    return region?.nameZh?.trim() || region?.name?.trim() || "区域";
  }
  // 门的名字只在门组上有（剧本的，或遭遇战场景配的 #1093）；拆掉后门边不在地图里了，门组还在，名字照样找得到。
  const door = (view.doors ?? view.story?.doors)?.find((d) => d.id === target.id);
  return door?.nameZh?.trim() || door?.name?.trim() || r.targetLabel || "门";
}
