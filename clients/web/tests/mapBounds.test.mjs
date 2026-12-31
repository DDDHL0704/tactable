// 取景按有板块的格子算：换图后只露出一部分的地图，四周的空格不算进去。写法同 shopPrice.test.mjs。
import { after, test } from "node:test";
import assert from "node:assert/strict";
import { fileURLToPath } from "node:url";
import { createServer } from "vite";

const vite = await createServer({
  configFile: false,
  root: fileURLToPath(new URL("..", import.meta.url)),
  logLevel: "error",
  appType: "custom",
  server: { middlewareMode: true, ws: false },
  optimizeDeps: { noDiscovery: true, include: [] },
});
after(() => vite.close());
const { fitTop, landOf, mapBounds, strayed } = await vite.ssrLoadModule("/src/table/MapView.tsx");

test("四周的空格不算进取景范围", () => {
  const map = { width: 6, height: 5, terrain: ["______", "___.._", "__.#__", "______", "______"] };
  assert.deepEqual(mapBounds(map), { x: 2, y: 1, w: 3, h: 2 });
});

test("一格板块都没有时按整张图", () => {
  assert.deepEqual(mapBounds({ width: 4, height: 3, terrain: ["____", "____", "____"] }), { x: 0, y: 0, w: 4, h: 3 });
});

test("待选条盖住图顶时整张图让到它下面，图会缩太多就不让", () => {
  // 1280×720 的地图区高 352：两行待选（121）让得开，占掉大半的（240）让开后图只剩不到四成。
  const byHeight = (top) => (352 - top) / 9;
  assert.equal(fitTop(66, 121, byHeight), 121);
  assert.equal(fitTop(66, 240, byHeight), 66);
  // 手机上图的大小由宽度定，待选条占了一半也让得开。
  assert.equal(fitTop(66, 226, (top) => Math.min(390 / 14, (424 - top) / 7)), 226);
  // 待选条没比状态条低就不动；比地图区还高时也不动。
  assert.equal(fitTop(66, 60, byHeight), 66);
  assert.equal(fitTop(66, 400, byHeight), 66);
});

test("挪过头的拉回来：画面正中不出地图四周缩进一成的框，挪到角上也剩三分之一多", () => {
  const b = landOf({ width: 22, height: 10, terrain: Array(10).fill(`__${".".repeat(20)}`) });
  const whole = [14, 8];
  assert.deepEqual(strayed(12, 5, b, whole), [0, 0]);
  assert.deepEqual(strayed(0, 5, b, whole), [4, 0]);
  assert.deepEqual(strayed(30, -3, b, whole), [-10, 4]);
  // 整张图刚好铺满画面时，最角上还看得见六成乘六成。
  assert.ok(0.6 * 0.6 > 1 / 3);
});

test("放大以后不许整屏没板块：缺角的地方拉回来，角上的板块仍挪得到眼前", () => {
  // 右上角缺一大块的地图，画面只装得下横两格、竖四格。
  const land = landOf({ width: 20, height: 20, terrain: Array.from({ length: 20 }, (_, y) => (y < 14 ? "......______________" : ".".repeat(20))) });
  const half = [1.02, 2.2];
  const [dx, dy] = strayed(13, 3, land, half);
  assert.ok(dx || dy);
  const [x, y] = [13 + dx, 3 + dy];
  assert.ok(land.cells.some(([cx, cy]) => cx < x + half[0] && cx + 1 > x - half[0] && cy < y + half[1] && cy + 1 > y - half[1]));
  // 拉过一次就到位，不来回跳。
  assert.ok(strayed(x, y, land, half).every((d) => Math.abs(d) < 1e-9));
  assert.deepEqual(strayed(0.5, 0.8, land, half), [0, 0]);
  // 整张图都看得见时，正中落在缺角里不算挪过头。
  assert.deepEqual(strayed(12, 8, land, [14, 11]), [0, 0]);
});
