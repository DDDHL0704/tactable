// 随计数器变的地形（塌方、涨水这类）：现在算什么地形，就按什么地形画。只管画图，移动和视线全按服务器算。

import type { MapDef, TerrainOverride, Tracker } from "../api/types";

/** 对所有棋子都算数、而且现在就生效的地形覆盖（塌方、涨水这类）：它就是地形，不是谁的例外。 */
export const isTerrainNow = (o: TerrainOverride, trackers: Tracker[]) =>
  !o.seat && !o.unitDefIds?.length && !o.movementOnly && (!o.trackerId || (trackers.find((t) => t.id === o.trackerId)?.value ?? 0) >= (o.minValue ?? 0));

/** 画图用的地图：把现在生效的地形覆盖画进 terrain，和印在板上的困难、阻挡地形一个样子。没有这种覆盖时原样返回。 */
export function terrainNow(map: MapDef, trackers: Tracker[]): MapDef {
  const now = (map.terrainOverrides ?? []).filter((o) => isTerrainNow(o, trackers));
  if (!now.length) return map;
  const rows = map.terrain.map((row) => [...row]);
  // 写在后面的盖住前面的，和服务器一致。
  for (const o of now) for (const [x, y] of o.cells) if (rows[y]?.[x]) rows[y][x] = o.terrain;
  return { ...map, terrain: rows.map((r) => r.join("")) };
}
