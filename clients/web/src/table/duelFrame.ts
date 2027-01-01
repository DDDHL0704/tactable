// 战斗画面开着时地图摆哪一块：只有骰子窗上面那一条露得出来，手机上还要去掉顶上两张牌，打完的大字又压在这一条的正中。平面和立体共用。

type Cell = { x: number; y: number };
export type View = { k: number; tx: number; ty: number };

/** 两个人占的那一块。 */
export function spanOf(pair: Cell[]) {
  const [x0, x1] = [Math.min(...pair.map((p) => p.x)), Math.max(...pair.map((p) => p.x + 1))];
  const [y0, y1] = [Math.min(...pair.map((p) => p.y)), Math.max(...pair.map((p) => p.y + 1))];
  return { x0, x1, y0, y1 };
}

/**
 * 摆在屏幕的哪里，都按几成算：lid 是头顶不能越过的，floor 是脚下不能低过的，x 是两个人的正中。
 * 大字在手机上占这一条的下半截，两个人就靠上。电脑上横着隔开两格以上的正好分在大字两边；挨得近、前后站着的会被它盖住，整对往左让。
 */
export function duelSpot(pair: Cell[], width: number) {
  const { x0, x1 } = spanOf(pair);
  return width <= 640 ? { lid: 0.25, floor: 0.4, x: 0.5 } : { lid: 0.02, floor: 0.44, x: x1 - x0 > 3 ? 0.5 : 0.27 };
}

/** 平面图推近到这两个人：横着占六成宽，竖着装进那一条，一格最大 most 像素。cell 是放大一倍时一格多少像素。 */
export function duelView(pair: Cell[], width: number, height: number, cell: number, most: number): View {
  const { x0, x1, y0, y1 } = spanOf(pair);
  const { lid, floor, x } = duelSpot(pair, width);
  // 头顶还有血条，上下各多留半格。
  const size = Math.min(most, (width * 0.6) / (x1 - x0), ((floor - lid) * height) / (y1 - y0 + 1));
  return { k: size / cell, tx: width * x - ((x0 + x1) / 2) * size, ty: ((lid + floor) / 2) * height - ((y0 + y1) / 2) * size };
}
