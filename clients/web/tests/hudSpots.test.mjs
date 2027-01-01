// 3D 里生命条挡住后面标记时换到哪（RE-028）。按默认镜头的倾角算屏幕位置，数字和 MapView3D 里的一样。写法同 cornerMark.test.mjs。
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
const { barSpots, lifeZoom, pickSpots, plateRow, roomFor } = await vite.ssrLoadModule("/src/table/hudSpots.ts");

const TILT = 0.87;
const TAG = [18, 18];
const BAR = [50, 14];
/** 一格 cell 像素宽时，桌面上一点在屏幕上的位置：z 朝镜头，h 是离桌面多高（都以格为单位）。 */
const at = (cell, x, z, h) => ({ x: x * cell, y: (z * Math.cos(TILT) - h * Math.sin(TILT)) * cell });
const scene = (cell) => ({
  /** 没有模型的棋子：编号挂在 0.28 格高，底座前沿离中心 0.36 格。 */
  figure(x, z) {
    const zoom = Math.min(1, Math.max(0.4, (cell * 0.95) / BAR[0]));
    const head = at(cell, x, z, 0.28);
    const tag = { x: head.x, y: head.y - (TAG[1] * zoom) / 2, w: TAG[0] * zoom, h: TAG[1] * zoom };
    return { tag, spots: barSpots(head, at(cell, x, z + 0.36, 0.06), TAG, BAR, zoom, 3) };
  },
  /** 标记图案正中三成。 */
  face(x, z) {
    const size = 0.66 * cell * 0.3;
    return { ...at(cell, x, z, 0.07), w: size, h: size * Math.cos(TILT) };
  },
  /** 标记头上写剩余生命的小牌。 */
  badge(x, z) {
    const p = at(cell, x, z, 0.3);
    return { x: p.x, y: p.y - 10, w: 25, h: 20 };
  },
});
const UP = 0;
const RIM = 1;
const RIGHT = 2;
const LEFT = 3;
const { figure, face, badge } = scene(43);

test("后面一格有标记才换到底座前沿；旁边、前面、隔一格的都不动", () => {
  assert.deepEqual(pickSpots([figure(0, 0)], [face(0, -1)], []), [RIM]);
  for (const [x, z] of [[1, 0], [-1, 0], [0, 1], [0, -2], [1, 1], [1, -1]]) assert.deepEqual(pickSpots([figure(0, 0)], [face(x, z)], []), [UP], `${x},${z}`);
});

test("大小地图都一样；拉近到不挡了就回到头顶", () => {
  for (const cell of [25, 34, 60]) assert.deepEqual(pickSpots([scene(cell).figure(0, 0)], [scene(cell).face(0, -1)], []), [RIM], `一格 ${cell} 像素`);
  assert.deepEqual(pickSpots([scene(90).figure(0, 0)], [scene(90).face(0, -1)], []), [UP]);
});

test("前面一格有棋子、有带生命的标记，或自己底边有角标：换到编号右边，右边也占了换左边", () => {
  const behind = [face(0, -1)];
  const mark = { ...at(43, 0.33, 0.3, 0.07), w: 19, h: 19 };
  assert.equal(pickSpots([figure(0, 0), figure(0, 1)], behind, [])[0], RIGHT);
  assert.equal(pickSpots([figure(0, 0)], [...behind, face(0, 1)], [badge(0, 1)])[0], RIGHT);
  assert.equal(pickSpots([figure(0, 0)], behind, [mark])[0], RIGHT);
  assert.equal(pickSpots([figure(0, 0), figure(0, 1), figure(1, 0)], behind, [])[0], LEFT);
  assert.equal(pickSpots([figure(0, 0), figure(0, 1)], [...behind, face(1, 0)], [badge(1, 0)])[0], LEFT);
});

test("四面都占了就留在头顶，不去压别人的编号", () => {
  assert.deepEqual(pickSpots([figure(0, 0), figure(0, 1), figure(1, 0), figure(-1, 0)], [face(0, -1)], []), [UP, UP, UP, UP]);
});

test("两条生命条不换到同一处", () => {
  // 隔一格的两枚都要让，中间那格只放得下一条。
  const bars = [figure(0, 0), figure(2, 0), figure(0, 1), figure(2, 1), figure(3, 0)];
  assert.deepEqual(pickSpots(bars, [face(0, -1), face(2, -1)], []), [RIGHT, UP, UP, UP, UP]);
});

test("锚点和算出来的屏幕位置对得上", () => {
  const head = { x: 100, y: 200 };
  const rim = { x: 100, y: 220 };
  for (const s of barSpots(head, rim, [42, 18], BAR, 0.8, 3)) {
    const from = s.rim ? rim : head;
    // three 的精灵按 (0.5 - center) × 宽高偏移，向上为正。
    assert.ok(Math.abs(s.box.x - (from.x + (0.5 - s.cx) * s.box.w)) < 1e-9);
    assert.ok(Math.abs(s.box.y - (from.y - (0.5 - s.cy) * s.box.h)) < 1e-9);
  }
});

test("40 枚棋子全被挡、60 枚标记，算一次远不到一帧", (t) => {
  const bars = [];
  const faces = [];
  const badges = [];
  for (let i = 0; i < 40; i++) {
    const [x, z] = [i % 10, Math.floor(i / 10) * 2];
    bars.push(figure(x, z));
    faces.push(face(x, z - 1));
    badges.push(badge(x, z - 1));
  }
  for (let i = 0; i < 20; i++) faces.push(face(i, -9));
  const start = performance.now();
  for (let i = 0; i < 200; i++) pickSpots(bars, faces, badges);
  const ms = (performance.now() - start) / 200;
  t.diagnostic(`一次 ${ms.toFixed(3)} 毫秒`);
  assert.ok(ms < 5);
});

test("编号在屏幕上不小于 12 像素，连同血条不宽过棋子", () => {
  for (let cell = 20; cell <= 120; cell++)
    for (const hot of [false, true]) {
      const zoom = hot ? Math.max(0.85, lifeZoom(cell)) : lifeZoom(cell);
      const { font, tag, life } = plateRow("3", true, roomFor(cell), hot);
      assert.ok((font * zoom) / 2 >= 12, `${cell} ${hot}：编号 ${(font * zoom) / 2}`);
      assert.ok((life * zoom) / 2 >= 7, `${cell} ${hot}：血条 ${(life * zoom) / 2}`);
      // 写着点数的是放大过的，允许宽出去；平时一格再小也小不过最低那档。
      if (!hot && cell >= 30) assert.ok(((tag + life) * zoom) / 2 <= cell, `${cell}：一共 ${((tag + life) * zoom) / 2}`);
    }
  assert.deepEqual(plateRow("", true, 0.5, false), { font: 0, box: 0, tag: 0, life: 100 });
});
