// 3D 默认镜头：整张图落在状态条下面，上下左右都不出画面。
// 跑法：cd clients/web && npm test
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
const { around, closeUp, doorSides, frameMap, READ_CELL, roomAt, shortTop, spreads, TILT, within } = await vite.ssrLoadModule("/src/table/frameMap.ts");
const THREE = await import("three");

/** 用真的镜头投一遍，返回整张图在屏幕上的框（像素）。 */
function onScreen(w, h, width, height, top) {
  const camera = new THREE.PerspectiveCamera(40, width / height, 0.1, 500);
  const { distance, raise } = frameMap(w, h, Math.tan(THREE.MathUtils.degToRad(20)), width / height, top, height);
  const up = new THREE.Vector3(0, Math.sin(TILT), -Math.cos(TILT)).multiplyScalar(raise);
  camera.position.set(0, Math.cos(TILT) * distance, Math.sin(TILT) * distance).add(up);
  camera.lookAt(up);
  camera.updateMatrixWorld();
  const pts = [[-1, -1], [1, -1], [-1, 1], [1, 1]].map(([x, z]) => new THREE.Vector3((x * w) / 2, 0, (z * h) / 2).project(camera));
  const xs = pts.map((p) => ((p.x + 1) / 2) * width);
  const ys = pts.map((p) => ((1 - p.y) / 2) * height);
  return { left: Math.min(...xs), right: Math.max(...xs), top: Math.min(...ys), bottom: Math.max(...ys) };
}

for (const [name, width, height, top] of [["矮屏", 1020, 351, 68], ["宽屏", 1620, 700, 74], ["手机", 390, 422, 239]])
  test(`${name}上整张图在状态条下面，不出画面`, () => {
    const r = onScreen(11, 8, width, height, top);
    assert.ok(r.top >= top + 25.9, `北边 ${r.top}`);
    assert.ok(r.bottom <= height - 9.9, `南边 ${r.bottom}`);
    assert.ok(r.left >= 0 && r.right <= width, `左右 ${r.left} ${r.right}`);
    // 高度或宽度总有一头放满，不白白缩小。
    assert.ok(r.top < top + 27 || r.right - r.left > width * 0.95, "放得更大才对");
  });

test("状态条占满地图区时说放不下", () => {
  assert.equal(frameMap(11, 8, 0.36, 2, 340, 351).distance, Infinity);
});

// 14×20 的大图，1280 宽的矮屏上一块只装得下 30×9 格。
const big = { x: 0, y: 0, w: 14, h: 20 };

test("大地图只取一块：装得下就把棋子都框进来，不超出地图", () => {
  const near = [{ x: 0, y: 17 }, { x: 1, y: 18 }, { x: 2, y: 19 }];
  const b = closeUp(big, 30, 9, near);
  assert.deepEqual(b, { x: 0, y: 11, w: 14, h: 9 });
  assert.ok(near.every((c) => within(b, c)));
});

test("棋子散在两头：框住多的那一边，不停在中间谁也看不到", () => {
  const b = closeUp(big, 30, 9, [{ x: 3, y: 0 }, { x: 4, y: 18 }, { x: 5, y: 19 }]);
  assert.ok(within(b, { x: 4, y: 18 }) && within(b, { x: 5, y: 19 }));
  // 装下的几枚摆在正中，不贴边。
  const mid = closeUp(big, 11, 6, [{ x: 4, y: 7 }, { x: 5, y: 8 }, { x: 3, y: 18 }]);
  assert.equal(mid.y + mid.h / 2, 8);
});

test("正在行动的棋子连同周围三格；地方不够就少留，棋子还在中间", () => {
  const at = [{ x: 6, y: 10 }];
  assert.deepEqual(around(at, 3, big, 30, 9), [{ x: 3, y: 7 }, { x: 3, y: 13 }, { x: 9, y: 7 }, { x: 9, y: 13 }]);
  // 手机上只有六行高。
  const b = closeUp(big, 11, 6, around(at, 3, big, 11, 6));
  assert.equal(b.y + b.h / 2, 10.5);
  // 贴着地图边的不往外留。
  assert.deepEqual(around([{ x: 0, y: 19 }], 3, big, 30, 9), [{ x: 0, y: 16 }, { x: 0, y: 19 }, { x: 3, y: 16 }, { x: 3, y: 19 }]);
});

test("还没有棋子时看地图中间", () => {
  assert.deepEqual(closeUp(big, 30, 10, []), { x: 0, y: 5, w: 14, h: 10 });
});

test("要选的格子散得一块装不下", () => {
  assert.equal(spreads([{ x: 0, y: 2 }, { x: 5, y: 10 }], 30, 9), false);
  assert.equal(spreads([{ x: 0, y: 2 }, { x: 5, y: 11 }], 30, 9), true);
  assert.equal(spreads([], 30, 9), false);
});

test("3D 只取一块时，一格正好 READ_CELL 像素宽，整块都在状态条下面", () => {
  const [width, height, top] = [1020, 351, 68];
  const tan = Math.tan(THREE.MathUtils.degToRad(20));
  const room = roomAt(height / (2 * tan * READ_CELL), tan, width / height, top, height);
  const r = onScreen(8, room.h, width, height, top);
  assert.ok(r.top >= top + 25.9 && r.bottom <= height - 9.9, `${r.top} ${r.bottom}`);
  const { distance } = frameMap(room.w, room.h, tan, width / height, top, height);
  assert.ok(Math.abs(height / (2 * tan * distance) - READ_CELL) < 0.1);
});

test("状态条收短后，只取一块的地图短出一格半才往上挪，整张图不动", () => {
  assert.equal(shortTop(225, 168, false, true), 168);
  assert.equal(shortTop(128, 98, false, true), undefined);
  assert.equal(shortTop(225, 88, false, false), undefined);
  assert.equal(shortTop(225, 215, true, false), 215);
  assert.equal(shortTop(225, 260, true, false), undefined);
});

test("门取两边的格子，不管横竖和长短", () => {
  assert.deepEqual(doorSides({ cx: 5, cy: 3.5 }), [{ x: 4, y: 3 }, { x: 5, y: 3 }]);
  assert.deepEqual(doorSides({ cx: 5.5, cy: 3 }), [{ x: 5, y: 2 }, { x: 5, y: 3 }]);
  assert.equal(doorSides({ cx: 5, cy: 4 }).length, 4);
});
