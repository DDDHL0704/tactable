// 3D 默认镜头怎么摆：离地图中心多远、往上挪多少，整张图正好落在状态条下面那块里。

/** 默认镜头从正上方往南倒多少（弧度，约 50°）。 */
export const TILT = 0.87;
/** 图上下留的边（屏幕像素）：北边要放得下棋子头顶的生命条。 */
const NORTH_PAD = 26;
const SOUTH_PAD = 10;

/**
 * w、h 是地图几格宽几格高，tan 是纵向半视角的正切，aspect 是地图区宽高比，top 是顶上被状态条占掉的像素，height 是地图区总高。
 * 斜着看时近处的南边比远处的北边大，对准中心会上面空一截、下面贴边，所以南北两条边分别算：
 * 边在屏幕上的高低 = (离中心多远 × cos + 往上挪的距离) ÷ 这条边的深度。两条边各贴住一头，解出距离和挪多少。
 */
export function frameMap(w: number, h: number, tan: number, aspect: number, top: number, height: number) {
  const across = (h / 2) * Math.cos(TILT);
  const deep = (h / 2) * Math.sin(TILT);
  // 屏幕上的位置换成正切：最上面是 -tan，最下面是 tan。
  const at = (px: number) => ((2 * px) / height - 1) * tan;
  const [north, south] = [at(top + NORTH_PAD), at(height - SOUTH_PAD)];
  if (south <= north) return { distance: Infinity, raise: 0 };
  // 高度正好放满要多远；宽度按最近、也最宽的南边算。取远的那个。
  const distance = Math.max((2 * across + deep * (north + south)) / (south - north), ((w / 2) * 1.04) / (tan * aspect) + deep);
  // 挪到上下居中。
  const raise = ((north + south) * (distance ** 2 - deep ** 2) - 2 * across * deep) / (2 * distance);
  return { distance, raise };
}
