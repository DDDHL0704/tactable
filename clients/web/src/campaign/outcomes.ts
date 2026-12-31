// 指挥官方答剧情选择时，每一项会动到哪儿、数字变成多少。服务器只在整项指着同一处时给位置，别的从剧本动作里找。
// 剧本只发给指挥官方，英雄方答的选择这里一律没有；认不出的动作不写，不猜。

import type { ContentPackage, DieDef, TableView } from "../api/types";
import { zhName } from "../table/labels";
import { doorCells, type DoorObject } from "../table/objects";
import { stageRegions, type ScriptAction } from "./story";
import { scriptFor } from "./scriptText";

export type Spot = { x: number; y: number; door?: string; tokenId?: string };
export type Outcome = { spots: Spot[]; says: string };

/** 掷几颗什么骰、固定几点格挡。 */
function defenseText(d: { block?: number | null; dice?: string[] | null } | null | undefined, dice: DieDef[]): string {
  const kinds = [...new Set(d?.dice ?? [])].map((id) => `${d!.dice!.filter((x) => x === id).length} 颗${zhName(dice.find((x) => x.id === id) ?? { name: id })}`);
  return [...kinds, ...(d?.block ? [`${d.block} 格挡`] : [])].join("、");
}

/** 剧本整份发给了指挥官方，里面只给英雄方看的（only:p2）和谁都不给看的（none）照样不能说。 */
const shown = (x: { audience?: string | null }) => x.audience !== "only:p2" && x.audience !== "none";

/** 威胁最多攒到这么多，服务器到顶就不再加。 */
const THREAT_MAX = 20;

/** 原来几点、变成几点；几样东西原来不一样多就只写变成几点。 */
const change = (name: string, was: number[], now: number) => (was.length && was.every((n) => n === was[0]) ? `${name} ${was[0]}→${now}` : `${name} ${now}`);

export function optionOutcomes(view: TableView, pkg: Pick<ContentPackage, "dice">, doors: DoorObject[], options: { id: string }[]): Map<string, Outcome> {
  const script = scriptFor(view);
  if (!script) return new Map();
  const regions = new Map(stageRegions(view.story!).map((r) => [r.id, r]));
  const tracker = (id: string) => view.trackers.find((t) => t.id === id)?.value;
  /** 加减多少；按计数算而那个计数不给看的，不知道就是不知道，不当 0。 */
  const amount = (n: ScriptAction["delta"]) => {
    if (typeof n !== "object" || !n) return n ?? 0;
    const at = tracker(n.trackerId);
    return at === undefined ? null : at * (n.multiplier ?? 1);
  };
  const doorSpot = (id: string | null | undefined): Spot[] => doors.filter((d) => d.id === id).map((d) => ({ ...doorCells(d)[0], door: d.id }));
  const areaSpots = (id: string): Spot[] => (regions.get(id)?.cells ?? []).map(([x, y]) => ({ x, y }));
  /** 剧本编号对不到桌面上的哪一枚，只有同一种标记全都算上时才知道是哪些。 */
  const tokensOf = (refs: string[]) => {
    const kinds = new Set(script.tokens?.filter((t) => refs.includes(t.ref)).map((t) => t.defId));
    return [...kinds].flatMap((k) => (script.tokens!.every((t) => t.defId !== k || refs.includes(t.ref)) ? view.tokens.filter((t) => t.defId === k) : []));
  };

  const read = (acts: ScriptAction[]): { spots: Spot[]; says: string[] } => {
    const spots: Spot[] = [];
    const says: string[] = [];
    const set = acts.filter((a) => a.type === "object.set");
    const tokens = tokensOf(set.flatMap((a) => (a.target?.kind === "token" && a.target.ref ? [a.target.ref] : [])));
    spots.push(...tokens.map((t) => ({ x: t.x, y: t.y, tokenId: t.id })));
    for (const a of set) {
      const door = a.target?.kind === "door" ? doors.find((d) => d.id === a.target!.doorId) : undefined;
      spots.push(...doorSpot(door?.id));
      const was = (door ? [door.health] : tokens.map((t) => t.health)).flatMap((n) => n ?? []);
      const more = a.healthDelta ? amount(a.healthDelta) : null;
      const now = a.attackable?.health ?? (more !== null && was.length ? was[0] + more : null);
      if (now !== null) says.push(change("生命", was, now));
      const defense = defenseText(a.attackable?.defense, pkg.dice);
      if (defense) says.push(`防御 ${defense}`);
    }
    for (const a of acts) {
      const from = a.placement?.origin;
      if (a.type.startsWith("deploy") && from) {
        if (from.kind === "deploymentRegions") spots.push(...(from.regionIds ?? []).flatMap(areaSpots));
        else if (from.kind === "cell" && from.cell) spots.push({ x: from.cell[0], y: from.cell[1] });
        else if (from.kind === "door") spots.push(...doorSpot(from.ref));
      } else if (a.type === "door.set") spots.push(...doorSpot(a.doorId));
      else if (a.type === "region.setActive" && a.regionId && regions.has(a.regionId)) {
        spots.push(...areaSpots(a.regionId));
        says.push(`${a.active ? "启用" : "停用"}${zhName(regions.get(a.regionId)!)}`);
      } else if (a.type === "tracker.adjust" && a.id === "threat" && a.delta) {
        const [was, more] = [tracker("threat"), amount(a.delta)];
        if (was !== undefined && more !== null) says.push(change("威胁", [was], Math.max(0, Math.min(THREAT_MAX, was + more))));
      }
    }
    return { spots, says };
  };

  const key = (s: Spot) => s.tokenId ?? s.door ?? `${s.x},${s.y}`;
  const each = options.map((o) => ({ id: o.id, ...read(script.events!.filter((e) => e.id === o.id && shown(e)).flatMap((e) => (e.actions ?? []).filter(shown))) }));
  // 选哪项都一样的地方不标，标了反而分不出差别。
  const shared = (k: string) => each.length > 1 && each.every((e) => e.spots.some((s) => key(s) === k));
  return new Map(
    each.map((e) => [e.id, { spots: e.spots.filter((s, i) => !shared(key(s)) && e.spots.findIndex((o) => key(o) === key(s)) === i), says: [...new Set(e.says)].join("，") }]),
  );
}
