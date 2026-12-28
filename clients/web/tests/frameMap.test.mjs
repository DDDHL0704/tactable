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
const { frameMap, TILT } = await vite.ssrLoadModule("/src/table/frameMap.ts");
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
