// 拖着棋子走：跨区连接只给归这一方的棋子用（#1273）。写法同 shopPrice.test.mjs。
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
const { extendRoute } = await vite.ssrLoadModule("/src/table/MapView.tsx");

const map = { terrain: ["......", "......", "......"], edges: [] };
// 从 (0,0) 往右绕下来走到 (3,2)，鼠标再快速跳到 (1,2)；(1,0) 和 (1,2) 之间有一条连接。
const route = [[1, 0], [2, 0], [3, 0], [3, 1], [3, 2]];
const firm = new Set(route.map(String));
const link = (seat) => [{ ...(seat ? { seat } : {}), from: { x: 1, y: 0 }, to: { x: 1, y: 2 } }];
const drag = (links, owner) => extendRoute(map, [0, 0], route, [1, 2], firm, links, owner);
const jumped = [[1, 0], [1, 2]];
const walked = [...route, [2, 2], [1, 2]];

test("双方通用的连接谁的棋子都能跳", () => {
  assert.deepEqual(drag(link(), "p1"), jumped);
  assert.deepEqual(drag(link(), "p2"), jumped);
});

test("限定一方的连接只给这一方的棋子跳，别的棋子照走过的格子接下去", () => {
  assert.deepEqual(drag(link("p2"), "p2"), jumped);
  assert.deepEqual(drag(link("p2"), "p1"), walked);
  assert.deepEqual(drag(link("p2"), "neutral"), walked);
});
