// 要看的格子怎么从状态条、骰卡和播报下面让出来，棋子头上的字放不下时往哪摞。写法同 shopPrice.test.mjs。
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
const { clearShift, followShift } = await vite.ssrLoadModule("/src/table/MapView.tsx");
const { linesAbove, linesOver, rowAt } = await vite.ssrLoadModule("/src/table/bursts.ts");

// 1024×640 的笔记本：地图区很矮，状态条、左下角的播报、右下角的掷骰按钮各占一块。
const laptop = { width: 764, height: 320, top: 62 };
const dock = { left: 680, right: Infinity, top: 276 };
const beat = { left: 0, right: 442, top: 215 };
const phone = { width: 390, height: 420, top: 100 };

test("本来就看得见的不动", () => {
  assert.deepEqual(clearShift([500, 534, 100, 134], laptop, [dock, beat]), [0, 0, 1]);
});

test("被右下角盖住：往左或往上，挑挪得少的", () => {
  assert.deepEqual(clearShift([700, 734, 280, 314], laptop, [dock]), [0, -46, 1]);
  assert.deepEqual(clearShift([690, 724, 230, 312], laptop, [dock]), [0, -44, 1]);
  assert.deepEqual(clearShift([660, 694, 150, 312], laptop, [dock]), [-22, 0, 1]);
});

test("压在播报下面：从右边或上面让开，不会让到掷骰按钮下面去", () => {
  assert.deepEqual(clearShift([400, 434, 230, 264], laptop, [dock, beat]), [50, 0, 1]);
  assert.deepEqual(clearShift([200, 234, 230, 264], laptop, [dock, beat]), [0, -57, 1]);
  // 往右让开播报以后，右边那块只剩两样中间的 238 像素。
  const [dx, dy] = clearShift([420, 600, 90, 300], laptop, [dock, beat]);
  assert.deepEqual([dx, dy], [30, 0]);
});

test("手机上播报占满下沿，只能往上让", () => {
  assert.deepEqual(clearShift([300, 334, 350, 384], phone, [{ left: 0, right: 382, top: 330 }]), [0, -62, 1]);
});

test("哪边都放不下时给出要缩到多小", () => {
  const [dx, dy, zoom] = clearShift([100, 500, 80, 300], laptop, [dock, beat]);
  assert.deepEqual([dx, dy], [0, 0]);
  assert.equal(zoom, 306 / 400);
  // 缩到六成也放不下的不缩。
  assert.equal(clearShift([20, 740, 80, 310], laptop, [dock, beat])[2], 1);
});

test("压在角上的小窗：从它下面或旁边让开，放不下时不为它缩图", () => {
  const corner = { left: 0, right: 250, top: 20, bottom: 180 };
  assert.deepEqual(clearShift([200, 234, 140, 174], laptop, [corner]), [0, 48, 1]);
  assert.deepEqual(clearShift([230, 264, 100, 134], laptop, [corner]), [28, 0, 1]);
  assert.deepEqual(clearShift([10, 750, 80, 300], laptop, [corner]), [0, 0, 1]);
});

test("跟着对方看：靠上沿的棋子头上留出冒字的高度", () => {
  // 摞三行，每行 22.4 像素；四周多留 31。
  assert.deepEqual(followShift([420, 454, 75, 109], 8, laptop, [dock, beat], 31), [0, 85, 1]);
  assert.equal(linesAbove(75 + 85, laptop.top, 22.4) >= 3, true);
});

test("跟着对方看：连头上的字一起从播报下面让出来", () => {
  assert.deepEqual(followShift([400, 434, 230, 264], 163, laptop, [dock, beat], 31), [73, 0, 1]);
});

test("地方不够先少留边，再不够只管棋子", () => {
  const low = { width: 390, height: 240, top: 100 };
  assert.deepEqual(followShift([100, 134, 110, 144], 24, low, [], 17), [0, 84, 1]);
  assert.deepEqual(followShift([100, 134, 110, 144], 14, low, [], 17), [0, 0, 1]);
});

test("头上放不下的字接着往脚下摞", () => {
  assert.equal(linesAbove(50, 62, 32), 0);
  assert.deepEqual([0, 1, 2, 3].map((r) => rowAt(r, 2)), [0, 1, -1, -2]);
  assert.deepEqual([0, 1].map((r) => rowAt(r, 0)), [-1, -2]);
});

test("一格头上要摞几行：大型棋子按整个底座，门在两格之间按左边那格", () => {
  const bursts = [{ x: 3, y: 2, w: 2, h: 2, row: 0 }, { x: 3, y: 2, w: 2, h: 2, row: 1 }, { x: 8.5, y: 2, w: 1, h: 1, row: 0 }, { kind: "ground", x: 0, y: 0, w: 9, h: 9, row: 0 }];
  assert.equal(linesOver(bursts, { x: 4, y: 3 }), 2);
  assert.equal(linesOver(bursts, { x: 5, y: 2 }), 0);
  assert.equal(linesOver(bursts, { x: 8, y: 2 }), 1);
});
