// 鼠标指着一格时画出会走的路线：服务器给每格记了从哪一格来，从落点倒着连回起点就是它自己挑的那条最省点的路，前端不重算。

/** 每项是 [x, y, 上一步x, 上一步y]，含只能路过的格子，起点没有这一项。 */
export type MoveLink = [number, number, number, number];

/** 从起点到 (x, y) 依次经过的格子；没有连线（起点自己、走不到的、旧服务器）就是 undefined。 */
export function walkRoute(links: MoveLink[], x: number, y: number): [number, number][] | undefined {
  const from = new Map(links.map(([cx, cy, px, py]) => [`${cx},${cy}`, [px, py] as [number, number]]));
  const route: [number, number][] = [[x, y]];
  // 路线再长也不会比连线多：数据有环时到这儿为止。
  for (let at = from.get(`${x},${y}`); at && route.length <= links.length; at = from.get(at.join())) route.unshift(at);
  return route.length > 1 ? route : undefined;
}
