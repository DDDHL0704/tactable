// 塌方这类随计数器变的地形：到了阈值就画进地图，没到的和只对某几种棋子的仍是提示。写法同 shopPrice.test.mjs。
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
const { mapHints } = await vite.ssrLoadModule("/src/table/hints.ts");
const { terrainNow } = await vite.ssrLoadModule("/src/table/terrain.ts");

const map = {
  id: "m", width: 4, height: 2, edges: [], terrain: ["....", "..#."],
  terrainOverrides: [
    { cells: [[0, 0]], terrain: "~", trackerId: "caved", minValue: 1 },
    { cells: [[1, 0]], terrain: "~", trackerId: "caved", minValue: 2 },
    { cells: [[2, 1]], terrain: ".", unitDefIds: ["scout"] },
  ],
};
const caved = (value) => [{ id: "caved", name: "塌方", value }];
const names = (trackers) => ({ units: new Map(), trackers, seatName: (s) => s });

test("没到阈值时地图原样，三条都是提示", () => {
  assert.equal(terrainNow(map, caved(0)), map);
  assert.equal(mapHints(map, [], new Map(), names(caved(0))).length, 3);
});

test("到了阈值的格子画成地形，不再另给提示；原来的地图不动", () => {
  assert.deepEqual(terrainNow(map, caved(1)).terrain, ["~...", "..#."]);
  assert.deepEqual(terrainNow(map, caved(2)).terrain, ["~~..", "..#."]);
  assert.deepEqual(map.terrain, ["....", "..#."]);
  assert.deepEqual(mapHints(map, [], new Map(), names(caved(2))).map((h) => h.key), ["t2"]);
});

test("标记占的格子另有例外时，标记的说明跟着写出来", () => {
  const tokens = [{ id: "b1", defId: "block", x: 2, y: 1, faceUp: true, label: "路障" }, { id: "b2", defId: "block", x: 3, y: 0, faceUp: true, label: "路障" }];
  const defs = new Map([["block", { id: "block", name: "路障", terrain: "x" }]]);
  const text = Object.fromEntries(mapHints(map, tokens, defs, names(caved(0))).map((h) => [h.key, h.text]));
  assert.equal(text.kb1, "路障：不可通行；scout在这里按普通地形算");
  assert.equal(text.kb2, "路障：不可通行");
  assert.equal(text.t2, undefined);
});
