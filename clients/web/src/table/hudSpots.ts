// 3D 里棋子的生命条摆哪（RE-028）。默认镜头斜着看，一格在屏幕上只有三十来像素高，头顶的编号加生命条比它还高，
// 正好压住后面一格标记的图案，翻没翻面看不出来。挡住时换个位置，不挡就留在头顶。

/** 屏幕上的一块：中心和宽高，单位是像素，y 向下。 */
export type Box = { x: number; y: number; w: number; h: number };
type Point = { x: number; y: number };

/** 生命条的一个位置。cx、cy 是精灵的锚点（THREE.Sprite.center）；rim 为 1 时挂在底座前沿，为 0 时挂在头顶。 */
export type BarSpot = { box: Box; cx: number; cy: number; rim: 0 | 1 };

/**
 * 生命条能放的位置，按先后：头顶（编号上面）、底座前沿、编号右边、编号左边。
 * head 是编号底边正中，rim 是底座前沿；tag、bar 是没缩放时的宽高，zoom 是两块牌一起缩小的倍数。
 */
export function barSpots(head: Point, rim: Point, tag: readonly [number, number], bar: readonly [number, number], zoom: number, gap: number): BarSpot[] {
  // 从挂的那一点往右 dx、往上 dy（没缩放的像素）。
  const spot = (at: Point, dx: number, dy: number, onRim: 0 | 1): BarSpot => ({
    box: { x: at.x + dx * zoom, y: at.y - dy * zoom, w: bar[0] * zoom, h: bar[1] * zoom },
    cx: 0.5 - dx / bar[0],
    cy: 0.5 - dy / bar[1],
    rim: onRim,
  });
  const side = tag[0] / 2 + gap + bar[0] / 2;
  return [spot(head, 0, tag[1] + gap + bar[1] / 2, 0), spot(rim, 0, 0, 1), spot(head, side, tag[1] / 2, 0), spot(head, -side, tag[1] / 2, 0)];
}

/** 两块叠上了；只蹭到一个像素不算。 */
const overlaps = (a: Box, b: Box) => Math.abs(a.x - b.x) < (a.w + b.w) / 2 - 1 && Math.abs(a.y - b.y) < (a.h + b.h) / 2 - 1;

/**
 * 每条生命条用第几个位置。faces 是标记图案正中的一块，others 是别的不能压的小牌（标记的剩余生命、同格的角标）。
 * 头顶没压住标记就不动。压住了才往后找，找到的位置不能再压住标记、小牌、别人的编号和生命条；都没空就留在头顶。
 */
export function pickSpots(bars: { tag: Box; spots: BarSpot[] }[], faces: Box[], others: Box[]): number[] {
  const boxes = bars.map((b) => b.spots[0].box);
  return bars.map((b, i) => {
    if (!faces.some((f) => overlaps(boxes[i], f))) return 0;
    const free = ({ box }: BarSpot) =>
      !faces.some((f) => overlaps(box, f)) && !others.some((o) => overlaps(box, o)) && !bars.some((o, j) => j !== i && (overlaps(box, o.tag) || overlaps(box, boxes[j])));
    const n = b.spots.findIndex((s, k) => k > 0 && free(s));
    if (n < 0) return 0;
    boxes[i] = b.spots[n].box;
    return n;
  });
}

/** 生命条平时在屏幕上宽这么多像素；画布按两倍画。 */
const LIFE_PX = 50;
/** 棋子（或格子）在屏幕上的宽度放得下几倍的生命条，两边各留一点。 */
const fits = (widthPx: number) => Math.max(0.4, (widthPx * 0.95) / LIFE_PX);
/** 生命条按所在的棋子（或格子）在屏幕上的宽度缩小：不宽过它；拉得很远时最小四成。 */
export const lifeZoom = (widthPx: number) => Math.min(1, fits(widthPx));
/** 带编号的小牌有多宽的地方，往小里取整成一档一档：镜头远近变一点不用重画。 */
export const roomFor = (widthPx: number) => Math.floor(Math.min(1.3, fits(widthPx)) * 10) / 10;

/**
 * 带编号的小牌下面那一行怎么分（画布上的尺寸，屏幕像素的两倍，画出来还要乘 lifeZoom）：编号牌在左，剩下的给血条，
 * 一共不宽过棋子，挨着站的才不互相压。编号在屏幕上不小于 12 像素，整块缩小了它就画得大些。
 * tag 连着右边 4 的空；hot 是写着点数的，最小只缩到 0.85（见 plateZoom）。
 */
export function plateRow(no: string, alive: boolean, room: number, hot: boolean) {
  const whole = LIFE_PX * 2;
  if (!no) return { font: 0, box: 0, tag: 0, life: alive ? whole : 0 };
  const font = Math.ceil(24 / Math.min(1, hot ? Math.max(0.85, room) : room));
  const box = font + 5;
  const tag = box + Math.round((no.length - 1) * font * 0.55) + 4;
  return { font, box, tag, life: alive ? Math.max(whole * 0.4, Math.round(whole * Math.max(1, room)) - tag) : 0 };
}
