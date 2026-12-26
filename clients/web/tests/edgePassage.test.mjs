// 墙和门的通行提示：靠标记才能过的没凑齐就不画，只限移动、整扇门相邻要写出来。写法同 shopPrice.test.mjs。
import { after, test } from "node:test";
import assert from "node:assert/strict";
import { fileURLToPath } from "node:url";
import { createElement } from "react";
import { renderToStaticMarkup } from "react-dom/server";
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
const { DoorHits } = await vite.ssrLoadModule("/src/table/MapView.tsx");

const defs = new Map(["rubble", "crate"].map((id, i) => [id, { id, name: id, nameZh: ["碎石", "木箱"][i] }]));
const token = (x, y, extra) => ({ id: `${x},${y}`, defId: "rubble", label: "碎石", x, y, faceUp: true, ...extra });
const names = { units: new Map(), trackers: [], seatName: (s) => (s === "p1" ? "指挥官方" : "英雄方") };
const texts = (edge, tokens = []) => mapHints({ terrain: ["...", "...", "..."], edges: [edge] }, tokens, defs, names).map((h) => h.text);
const wall = (id) => ({ id, kind: "wall", passThrough: [{ tokenDefIds: ["rubble", "crate"], movementOnly: true }] });

test("两侧标记没凑齐时不画成能走", () => {
  assert.deepEqual(texts(wall("h:1,1")), []);
  assert.deepEqual(texts(wall("h:1,1"), [token(1, 1)]), []);
  assert.deepEqual(texts(wall("h:1,1"), [token(1, 1), token(1, 0, { faceUp: false })]), []);
  assert.deepEqual(texts(wall("h:1,1"), [token(1, 1), token(1, 0, { defId: "crate" })]), []);
  // 竖墙的两侧是左右两格，上下摆的不算。
  assert.deepEqual(texts(wall("v:1,1"), [token(1, 1), token(1, 0)]), []);
});

test("凑齐了写清要哪种标记、只限移动和推动", () => {
  const text = ["所有棋子可以穿过（两侧各要一枚碎石，只限移动和推动）"];
  assert.deepEqual(texts(wall("h:1,1"), [token(1, 1), token(1, 0)]), text);
  assert.deepEqual(texts(wall("v:1,1"), [token(1, 1), token(0, 1)]), text);
});

test("同一条边上别的例外照常写", () => {
  const edge = { id: "h:1,1", kind: "wall", passThrough: [{ tokenDefIds: ["rubble"] }, { seat: "p1" }] };
  assert.deepEqual(texts(edge), ["指挥官方可以穿过"]);
});

test("同组的门段贴着任一段就行，单独的边要贴着它自己", () => {
  const door = (rule) => ({ id: "h:1,1", kind: "door", passThrough: [{ adjacent: true, ...rule }] });
  assert.deepEqual(texts(door({ adjacentGroup: "gate" })), ["所有棋子可以穿过（要贴着这扇门任一段）"]);
  assert.deepEqual(texts(door({})), ["所有棋子可以穿过（要贴着这条边）"]);
});

test("2D 里指着门的点击区能看到通行说明，没有例外的门和关了标注时不带", () => {
  const passThrough = [{ seat: "p2", adjacent: true, adjacentGroup: "gate" }];
  const map = { terrain: ["...", "...", "..."], edges: [{ id: "h:1,1", kind: "door", passThrough }, { id: "h:2,1", kind: "door", passThrough }, { id: "v:1,2", kind: "door" }] };
  const titles = (hints) =>
    [...renderToStaticMarkup(createElement("svg", null, createElement(DoorHits, { map, hints }))).matchAll(/data-door="([^"]+)"[^>]*>(?:<title>([^<]*)<\/title>)?/g)].map((m) => [m[1], m[2] ?? null]);
  const text = "英雄方可以穿过（要贴着这扇门任一段）";
  assert.deepEqual(titles(mapHints(map, [], defs, names)), [["h:1,1", text], ["h:2,1", text], ["v:1,2", null]]);
  assert.deepEqual(titles(undefined), [["h:1,1", null], ["h:2,1", null], ["v:1,2", null]]);
});
