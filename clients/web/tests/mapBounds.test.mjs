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
const { mapBounds } = await vite.ssrLoadModule("/src/table/MapView.tsx");

test("四周的空格不算进取景范围", () => {
  const map = { width: 6, height: 5, terrain: ["______", "___.._", "__.#__", "______", "______"] };
  assert.deepEqual(mapBounds(map), { x: 2, y: 1, w: 3, h: 2 });
});

test("一格板块都没有时按整张图", () => {
  assert.deepEqual(mapBounds({ width: 4, height: 3, terrain: ["____", "____", "____"] }), { x: 0, y: 0, w: 4, h: 3 });
});
