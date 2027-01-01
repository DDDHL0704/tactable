// 战斗画面开着时地图摆哪一块：只有骰子窗上面那一条露得出来，手机上还要去掉顶上两张牌，打完的大字又压在这一条的正中。平面和立体共用。

type Cell = { x: number; y: number };
export type View = { k: number; tx: number; ty: number };

/** 手机上顶上两张牌平常高到哪里，像素。 */
const CARDS = 212;

/** 顶上两张牌这会儿的下沿离地图框顶多少：确认时要挑武器、挑骰子的牌高一截。从确认到结论只摆一次，按开头量到的算。 */
export const cardsBottom = (box: DOMRect) => Math.max(CARDS, ...[...document.querySelectorAll(".bt-card")].map((c) => c.getBoundingClientRect().bottom - box.top + 12));

/** 两个人占的那一块。 */
export function spanOf(pair: Cell[]) {
  const [x0, x1] = [Math.min(...pair.map((p) => p.x)), Math.max(...pair.map((p) => p.x + 1))];
  const [y0, y1] = [Math.min(...pair.map((p) => p.y)), Math.max(...pair.map((p) => p.y + 1))];
  return { x0, x1, y0, y1 };
}

/**
 * 摆在屏幕的哪里，都按几成算：lid 是头顶不能越过的，floor 是脚下不能低过的，x 是两个人的正中。
 * 横着隔开两格以上的正好分在大字两边；挨得近、前后站着的会被它盖住，整对往左让。手机上大字只占这一条的下半截，隔开的靠上就行；人一律从顶上两张牌的下沿 cards 往下摆。
 */
export function duelSpot(pair: Cell[], width: number, height: number, cards = CARDS) {
  const { x0, x1 } = spanOf(pair);
  if (width > 640) return { lid: 0.02, floor: 0.44, x: x1 - x0 > 3 ? 0.5 : 0.27 };
  const lid = cards / height;
  return { lid, floor: lid + 0.15, x: x1 - x0 > 2 ? 0.5 : 0.18 };
}

/** 平面图推近到这两个人：横着占六成宽，竖着装进那一条，一格最大 most 像素。cell 是放大一倍时一格多少像素。 */
export function duelView(pair: Cell[], width: number, height: number, cell: number, most: number, cards?: number): View {
  const { x0, x1, y0, y1 } = spanOf(pair);
  const { lid, floor, x } = duelSpot(pair, width, height, cards);
  // 头顶还有血条，上下各多留半格；往左让的，左边不出屏幕、右边不碰大字。
  const size = Math.min(most, (width * 0.6) / (x1 - x0), (width * x * 2 - 42) / (x1 - x0), ((floor - lid) * height) / (y1 - y0 + 1));
  return { k: size / cell, tx: width * x - ((x0 + x1) / 2) * size, ty: ((lid + floor) / 2) * height - ((y0 + y1) / 2) * size };
}
