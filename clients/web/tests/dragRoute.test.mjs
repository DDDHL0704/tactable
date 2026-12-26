// 拖着棋子走：跨区连接只给归这一方的棋子用（#1273）；页面看得出走不通的路线不画也不交。写法同 shopPrice.test.mjs。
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
const { extendRoute, routeOpen } = await vite.ssrLoadModule("/src/table/MapView.tsx");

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

// 下面按 3×3 的空地图加边、改地形，从中间 (1,1) 出发。
const board = (edges = [], extra = {}) => ({ terrain: ["...", "...", "..."], edges, ...extra });
const open = (map, route, mover = { owner: "p1" }, links, bothRoutes) => routeOpen(map, [1, 1], route, mover, links, bothRoutes);
const up = [[1, 0]];

test("隔着墙、关着的门、不可通行的边直拖就是走不通，开着的门能过", () => {
  for (const kind of ["wall", "blocking", "impassable"]) assert.equal(open(board([{ id: "h:1,1", kind }]), up), false);
  assert.equal(open(board([{ id: "h:1,1", kind: "door", open: false }]), up), false);
  assert.equal(open(board([{ id: "h:1,1", kind: "door", open: true }]), up), true);
  // 左右方向看竖边；往回走跨的是同一条边。
  assert.equal(open(board([{ id: "v:2,1", kind: "wall" }]), [[2, 1]]), false);
  assert.equal(routeOpen(board([{ id: "v:2,1", kind: "wall" }]), [2, 1], [[1, 1]], { owner: "p1" }), false);
});

test("只要有一步走不通，整条都算走不通；退回来又走得通", () => {
  const map = board([{ id: "v:1,0", kind: "wall" }]);
  assert.equal(open(map, [[1, 0], [0, 0], [0, 1]]), false);
  assert.equal(open(map, [[1, 0]]), true);
});

test("跳格补出来的线穿过不可通行边也算走不通，能走这条连接的一方照旧能跳", () => {
  const big = { terrain: Array.from({ length: 13 }, () => "........."), edges: [{ id: "h:6,10", kind: "impassable" }] };
  const gone = [[6, 10], [6, 11], [7, 11]];
  const links = [{ seat: "p2", from: { x: 6, y: 10 }, to: { x: 6, y: 9 } }];
  const filled = (owner) => extendRoute(big, [7, 10], gone, [6, 9], new Set(gone.map(String)), links, owner);
  for (const [owner, ok] of [["p1", false], ["p2", true]]) {
    assert.deepEqual(filled(owner), [[6, 10], [6, 9]]);
    assert.equal(routeOpen(big, [7, 10], filled(owner), { owner }, links), ok);
  }
});

test("带通行例外的边不算走不通，斜着擦过它也一样", () => {
  const map = board([{ id: "h:1,1", kind: "wall", passThrough: [{ seat: "p2" }] }]);
  assert.equal(open(map, up), true);
  assert.equal(open(map, [[2, 0]]), true);
});

test("斜着擦过墙角：默认通一侧就能走，内容包要求两侧都通时一侧有墙就不行", () => {
  // 从 (1,1) 斜到 (2,0)：先上后右那一侧被墙挡住，先右后上那一侧空着。
  const corner = board([{ id: "h:1,1", kind: "wall" }]);
  const both = (map) => open(map, [[2, 0]], undefined, undefined, true);
  assert.equal(open(board(), [[2, 0]]), true);
  assert.equal(both(board()), true);
  assert.equal(open(corner, [[2, 0]]), true);
  assert.equal(both(corner), false);
  // 两侧都堵住就走不通：一侧是墙，另一侧是墙或者阻挡格。
  assert.equal(open(board([{ id: "h:1,1", kind: "wall" }, { id: "v:2,1", kind: "wall" }]), [[2, 0]]), false);
  assert.equal(open(board([{ id: "h:1,1", kind: "wall" }], { terrain: ["...", "..#", "..."] }), [[2, 0]]), false);
});

test("右边有墙、下边通：先斜下再横回来的两步路线原样交出去", () => {
  const map = board([{ id: "v:2,1", kind: "wall" }]);
  const steps = [[2, 2], [1, 2]];
  const drawn = steps.reduce((r, to) => extendRoute(map, [1, 1], r, to, new Set(steps.map(String))), []);
  assert.deepEqual(drawn, steps);
  assert.equal(open(map, drawn), true);
});

test("踩进阻挡格、不可通行格、没有板块的地方走不通；另按能走的地形算的格交给服务器", () => {
  for (const c of ["#", "x", "_"]) assert.equal(open(board([], { terrain: [`.${c}.`, "...", "..."] }), up), false);
  assert.equal(routeOpen(board(), [1, 0], [[1, -1]], { owner: "p1" }), false);
  assert.equal(open(board([], { terrain: [".#.", "...", "..."], terrainOverrides: [{ cells: [[1, 0]], terrain: ".", unitDefIds: ["scout"] }] }), up), true);
});

test("有机动的棋子只有墙、关着的门和没有板块的地方挡得住", () => {
  const mobile = { owner: "p1", mobile: true };
  assert.equal(open(board([{ id: "h:1,1", kind: "impassable" }], { terrain: [".#.", "...", "..."] }), up, mobile), true);
  assert.equal(open(board([{ id: "h:1,1", kind: "wall" }]), up, mobile), false);
  assert.equal(open(board([], { terrain: ["._.", "...", "..."] }), up, mobile), false);
});

test("走得通的路线原样保留", () => {
  const walk = [[0, 1], [0, 0], [1, 0], [2, 1], [2, 2]];
  assert.equal(open(board([{ id: "v:1,2", kind: "wall" }]), walk), true);
});
