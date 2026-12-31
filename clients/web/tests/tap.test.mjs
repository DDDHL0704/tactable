// 手机上点亮格不被旁边的门、标记抢走；能选的门照旧先认门。元素用替身，只看 data-*。写法同 cardRow.test.mjs。
import { after, test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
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
const { DOOR_GRIP, givesWay, onLitCell, pressedOn } = await vite.ssrLoadModule("/src/table/tap.ts");
const { CELL } = await vite.ssrLoadModule("/src/table/MapView.tsx");

const el = (attrs) => ({ getAttribute: (name) => attrs[name] ?? null });
const door = el({ "data-door": "h:9,14" });
const token = el({ "data-token": "t1" });
const figure = el({ "data-figure": "f1" });
const aim = (more = {}) => ({ any: false, cells: [{ x: 9, y: 14 }], edges: [], ...more });

test("只有要点的亮格才按坐标认，别处照旧好点中门", () => {
  assert.equal(onLitCell(aim(), [9, 14]), true);
  assert.equal(onLitCell(aim(), [9, 13]), false);
  assert.equal(onLitCell(aim({ cells: [] }), [9, 14]), false);
  assert.equal(onLitCell(aim(), null), false);
  assert.equal(onLitCell(undefined, [9, 14]), false);
  // 给标记挑新位置时哪一格都能点。
  assert.equal(onLitCell(aim({ any: true, cells: [] }), [0, 0]), true);
});

test("指尖底下是空的亮格：旁边的门、标记、棋子、转向钮都抢不走", () => {
  for (const near of [door, token, figure, el({ "data-rotate": "r1" }), el({ "data-slot": "h:9,14" }), null]) assert.equal(pressedOn(near, null, aim()), null);
});

test("真压在东西上就认压着的那个", () => {
  assert.equal(pressedOn(door, door, aim()), door);
  assert.equal(pressedOn(door, token, aim()), token);
  // 选攻击目标时门和棋子都能打，点在棋子身上不能变成打门。
  assert.equal(pressedOn(door, figure, aim({ edges: ["h:9,14"] })), figure);
});

test("这次能选的门还是先认门，别的门不让", () => {
  assert.equal(pressedOn(door, null, aim({ edges: ["h:9,14"] })), door);
  assert.equal(pressedOn(door, null, aim({ edges: ["h:3,3"] })), null);
});

test("挡在亮格前面的棋子让开；要点的、站在那一格上的不让", () => {
  assert.equal(givesWay(aim(), [9, 14], "f1", { x: 9, y: 15 }), true);
  assert.equal(givesWay(aim(), [9, 13], "f1", { x: 9, y: 15 }), false);
  assert.equal(givesWay(aim({ take: ["f1"] }), [9, 14], "f1", { x: 9, y: 15 }), false);
  assert.equal(givesWay(aim(), [9, 14], "f1", { x: 8, y: 13, w: 2, h: 2 }), false);
  assert.equal(givesWay(undefined, [9, 14], "f1"), false);
});

test("3D 认门线的宽度和 2D 门的点击线一样", () => {
  const css = readFileSync(new URL("../src/styles.css", import.meta.url), "utf8");
  const width = Number(/\.door-hit \{[^}]*stroke-width: (\d+);/.exec(css)[1]);
  assert.equal(DOOR_GRIP, width / 2 / CELL);
});

test("只有棋盘不能选字，战报、聊天、牌面说明照旧能选", () => {
  const css = readFileSync(new URL("../src/styles.css", import.meta.url), "utf8").replace(/\/\*[\s\S]*?\*\//g, "");
  const rules = [...css.matchAll(/([^{}]+)\{([^{}]*)\}/g)].filter(([, , body]) => /user-select/.test(body));
  assert.deepEqual(rules.map(([, selector]) => selector.trim()), [".map"]);
  // Safari 只认带前缀的，两种写法都要有。
  assert.match(rules[0][2], /-webkit-user-select: none/);
  assert.match(rules[0][2], /\n\s*user-select: none/);
});
