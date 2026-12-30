// 默认取景：小地图放整张，大地图只取看得清的一块（2D、3D 共用）；3D 镜头离多远、往上挪多少，正好落在状态条下面那块里。

/** 默认镜头从正上方往南倒多少（弧度，约 50°）。 */
export const TILT = 0.87;
/** 图上下留的边（屏幕像素）：北边要放得下棋子头顶的生命条。 */
const NORTH_PAD = 26;
const SOUTH_PAD = 10;

/** 有棋子站在顶排时，最多让地图缩到原来的几成。 */
const SMALLEST = 0.7;

/**
 * 一枚棋子的头顶。z 是它在图中心往南几格，y 是离桌面几格高；label 是头顶的编号和生命条在屏幕上多高（像素），
 * 随一格在屏幕上多大（cell，像素）变。
 */
export type Head = { z: number; y: number; label: (cell: number) => number };
export type Placed = { distance: number; raise: number };

/**
 * 顶上要露出来的几个点：图的北边，和每枚棋子的头顶。up 是它在屏幕上比图中心高多少，near 是比图中心离镜头近多少，
 * edge 是它最高能到哪（换成正切）。distance 是镜头多远，头顶的字多大跟着它变。
 */
function peaks(h: number, tan: number, top: number, height: number, heads: Head[], distance: number) {
  const point = (z: number, y: number, px: (near: number) => number) => {
    const near = y * Math.cos(TILT) + z * Math.sin(TILT);
    // 屏幕上的位置换成正切：最上面是 -tan，最下面是 tan。
    return { up: y * Math.sin(TILT) - z * Math.cos(TILT), near, edge: ((2 * (top + px(near))) / height - 1) * tan };
  };
  return [point(-h / 2, 0, () => NORTH_PAD), ...heads.map((p) => point(p.z, p.y, (near) => p.label(height / (2 * tan * (distance - near)))))];
}
type Peak = ReturnType<typeof peaks>[number];
/** 镜头这么远时，至少往上挪多少这个点才露得出来。 */
const lift = (p: Peak, distance: number) => p.edge * (distance - p.near) + p.up;

/**
 * w、h 是地图几格宽几格高，tan 是纵向半视角的正切，aspect 是地图区宽高比，top 是顶上被状态条占掉的像素，height 是地图区总高，
 * heads 是站在图上的棋子：模型有一格多高，头顶还有字，站在顶排的比图的北边高出一截，得给它多让。
 * bottom 是底下被底座常占的像素，图的南边落在它上面。
 * 斜着看时近处的南边比远处的北边大，对准中心会上面空一截、下面贴边，所以南北两条边分别算：
 * 边在屏幕上的高低 = (往上挪的距离 - 比中心高多少) ÷ 这条边的深度。两条边各贴住一头，解出距离和挪多少。
 */
export function frameMap(w: number, h: number, tan: number, aspect: number, top: number, height: number, heads: Head[] = [], bottom = 0): Placed {
  const across = (h / 2) * Math.cos(TILT);
  const deep = (h / 2) * Math.sin(TILT);
  const south = ((2 * (height - bottom - SOUTH_PAD)) / height - 1) * tan;
  // 从这个点到南边正好放满要多远；宽度按最近、也最宽的南边算。取最远的那个。
  const full = (p: Peak) => (p.edge < south ? (across + p.up + deep * south - p.near * p.edge) / (south - p.edge) : Infinity);
  const wide = ((w / 2) * 1.04) / (tan * aspect) + deep;
  const bare = Math.max(full(peaks(h, tan, top, height, [], 0)[0]), wide);
  if (bare === Infinity) return { distance: Infinity, raise: 0 };
  let distance = bare;
  // 镜头远了头顶的字也小了，要留的跟着变：算三遍就稳了。
  for (let i = 0; i < 3 && heads.length; i++) distance = Math.min(bare / SMALLEST, Math.max(bare, ...peaks(h, tan, top, height, heads, distance).map(full)));
  // 按最高的那个点和南边挪到上下居中。留不够时南边先顾住。
  const high = peaks(h, tan, top, height, heads, distance).reduce((a, b) => (lift(b, distance) > lift(a, distance) ? b : a));
  const [near, far] = [distance - deep, distance - high.near];
  const raise = Math.min((high.edge + south - across / near + high.up / far) / (1 / near + 1 / far), south * near - across);
  return { distance, raise };
}

/** 镜头照 placed 摆着时，顶上的都露得出来（差不到一个像素也算）。参数同 frameMap。 */
export const clears = ({ distance, raise }: Placed, h: number, tan: number, top: number, height: number, heads: Head[]) =>
  peaks(h, tan, top, height, heads, distance).every((p) => lift(p, distance) <= raise + (2 * tan * distance) / height);

/** 整张图放进来一格不到 TINY_CELL 像素时，棋子和标记已经看不清，改成一格 READ_CELL 像素、只取一块。中间留一截，免得差一点点就裁掉一行。 */
export const TINY_CELL = 26;
export const READ_CELL = 30;

type Box = { x: number; y: number; w: number; h: number };
type Cell = { x: number; y: number };
/** 这一格整格都在框里。 */
export const within = (b: Box, c: Cell) => c.x >= b.x && c.x + 1 <= b.x + b.w && c.y >= b.y && c.y + 1 <= b.y + b.h;

/** 该看的棋子连同周围 ring 格的四个角；w 格宽 h 格高的一块装不下就少留几格，棋子总在中间。 */
export function around(cells: Cell[], ring: number, map: Box, w: number, h: number): Cell[] {
  if (!ring || !cells.length) return cells;
  const span = (at: number[], from: number, size: number, room: number) => {
    const [low, high] = [Math.min(...at), Math.max(...at)];
    const pad = Math.max(0, Math.floor(Math.min(ring, (room - (high - low + 1)) / 2)));
    return [Math.max(from, low - pad), Math.min(from + size - 1, high + pad)];
  };
  const xs = span(cells.map((c) => c.x), map.x, map.w, w);
  const ys = span(cells.map((c) => c.y), map.y, map.h, h);
  return xs.flatMap((x) => ys.map((y) => ({ x, y })));
}

/**
 * 大地图上取 w 格宽、h 格高的一块，不超出地图。挑装下最多枚棋子的位置，装下的那些摆在正中。
 */
export function closeUp(map: Box, w: number, h: number, pieces: Cell[]): Box {
  const [bw, bh] = [Math.min(w, map.w), Math.min(h, map.h)];
  const at = (c: Cell) => ({
    x: Math.max(map.x, Math.min(map.x + map.w - bw, c.x + 0.5 - bw / 2)),
    y: Math.max(map.y, Math.min(map.y + map.h - bh, c.y + 0.5 - bh / 2)),
    w: bw,
    h: bh,
  });
  if (!pieces.length) return at({ x: map.x + map.w / 2 - 0.5, y: map.y + map.h / 2 - 0.5 });
  const middle = (cells: Cell[]) => {
    const [xs, ys] = [cells.map((c) => c.x), cells.map((c) => c.y)];
    return { x: (Math.min(...xs) + Math.max(...xs)) / 2, y: (Math.min(...ys) + Math.max(...ys)) / 2 };
  };
  const inside = (b: Box) => pieces.filter((c) => within(b, c));
  const best = [middle(pieces), ...pieces].map(at).reduce((a, b) => (inside(b).length > inside(a).length ? b : a));
  return inside(best).length ? at(middle(inside(best))) : best;
}

/**
 * 状态条这时比最高时（base）短，地图就从 below 往下摆：为了露候选看整张的，短一点也算；只取一块的，短出一格半以上才算，免得每次激活都上下挪。
 * 不该这样摆时是 undefined。
 */
export const shortTop = (base: number, below: number, spread: boolean, close: boolean) =>
  below < base - (spread ? 0 : close ? READ_CELL * 1.5 : Infinity) ? below : undefined;

/**
 * 为了露候选看整张图时从 below 往下摆，一格都不压在待选区底下；待选区高得下面剩不到 120 像素时不让，图会小得看不清。
 * 不是在露候选时是 undefined。
 */
export const spreadTop = (below: number, height: number, spread: boolean) => (spread && height - below >= 120 ? below : undefined);

/** 一扇门两边的格子；cx、cy 是门的中点，落在格线上。 */
export const doorSides = ({ cx, cy }: { cx: number; cy: number }): Cell[] =>
  [...new Set([Math.ceil(cx) - 1, Math.floor(cx)])].flatMap((x) => [...new Set([Math.ceil(cy) - 1, Math.floor(cy)])].map((y) => ({ x, y })));

/** 这批格子横着或竖着占得比一块还大。 */
export const spreads = (cells: Cell[], w: number, h: number) =>
  cells.length > 0 && (Math.max(...cells.map((c) => c.x)) - Math.min(...cells.map((c) => c.x)) + 1 > w || Math.max(...cells.map((c) => c.y)) - Math.min(...cells.map((c) => c.y)) + 1 > h);

/** 3D 镜头停在 far 这么远时，状态条下面装得下几格宽几格高；参数同 frameMap。高度和距离成正比，宽度按最近的南边算。 */
export function roomAt(far: number, tan: number, aspect: number, top: number, height: number, bottom = 0) {
  const h = far / frameMap(0, 1, tan, aspect, top, height, [], bottom).distance;
  return { w: Math.max(1, ((far - (h / 2) * Math.sin(TILT)) * tan * aspect * 2) / 1.04), h: Math.max(1, h) };
}
