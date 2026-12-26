// 3D 里和棋子同格的标记摆在哪、画多大（走查 01），点哪里算点中它。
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
  // 只转用到的文件，不用扫依赖做预打包（扫到一半关服务会报错）。
  optimizeDeps: { noDiscovery: true, include: [] },
});
after(() => vite.close());
const { cornerMark, inHexagon, tokenLayout } = await vite.ssrLoadModule("/src/table/MapView.tsx");

const figure = { id: "f1", x: 5, y: 5, w: 1, h: 1, defeated: false, owner: "p2" };
const crate = { id: "k1", x: 5, y: 5 };

test("镜头转到哪边，标记都在屏幕上的右下角", () => {
  const { dx, dy, top } = tokenLayout([crate], [figure]).get("k1");
  assert.equal(top, true);
  assert.ok(dx > 0 && dy > 0);
  for (let i = 0; i < 8; i++) {
    const turn = (i * Math.PI) / 4;
    const { x, z } = cornerMark(dx, dy, turn, 45);
    // 镜头在 (sin, cos) 方向：屏幕向右是 (cos, -sin)，朝镜头这边（屏幕向下）是 (sin, cos)。
    assert.ok(Math.abs(x * Math.cos(turn) - z * Math.sin(turn) - dx) < 1e-9);
    assert.ok(Math.abs(x * Math.sin(turn) + z * Math.cos(turn) - dy) < 1e-9);
  }
});

test("默认镜头下够大，又留出棋子正中能点", () => {
  const { dx, dy } = tokenLayout([crate], [figure]).get("k1");
  // 走查那张图一格约 45 像素；大地图、手机上约 25 像素。
  assert.ok(cornerMark(dx, dy, 0, 45).px >= 19);
  assert.equal(cornerMark(dx, dy, 0, 25).px, 14);
  for (const cell of [25, 28, 45, 120]) assert.ok(dx * cell - cornerMark(dx, dy, 0, cell).px / 2 > 0, `一格 ${cell} 像素`);
});

test("点在六边形里才算点中标记，四个透明角让给下面的棋子", () => {
  for (const [u, v] of [[0.5, 0.5], [0.5, 0.99], [0.5, 0.01], [0.08, 0.5], [0.92, 0.5], [0.1, 0.7], [0.9, 0.3]]) assert.equal(inHexagon(u, v), true, `${u},${v}`);
  // 四个角、斜边外一点、左右两侧的窄边。
  for (const [u, v] of [[0.02, 0.02], [0.98, 0.02], [0.02, 0.98], [0.98, 0.98], [0.2, 0.9], [0.8, 0.1], [0.03, 0.5], [0.97, 0.5]]) assert.equal(inHexagon(u, v), false, `${u},${v}`);
});
