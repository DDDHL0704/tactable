// 走之前就写明花几点、多花在哪，画出会走的路线；困难地形连成一片描一圈。写法同 moments.test.mjs。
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
const { costText, extraTags } = await vite.ssrLoadModule("/src/table/moveCost.ts");
const { roughHints } = await vite.ssrLoadModule("/src/table/hints.ts");
const { walkRoute } = await vite.ssrLoadModule("/src/table/walkRoute.ts");
const { CellHints, Reach } = await vite.ssrLoadModule("/src/table/MapView.tsx");

const svg = (el) => renderToStaticMarkup(createElement("svg", null, el));

test("花费写总数，多花的分开写", () => {
  assert.equal(costText({ cost: 5, difficultExtra: 1, enemyExtra: 2 }), "花 5 点移动：穿过敌方 +2，困难地形 +1");
  assert.equal(costText({ cost: 1, difficultExtra: 0, enemyExtra: 0 }), "花 1 点移动");
  assert.equal(costText({ cost: 0, difficultExtra: 0, enemyExtra: 0 }), "不花移动点");
  assert.deepEqual(extraTags({}), []);
});

test("可走的格子上写花费；服务器没给花费时不写数字", () => {
  const html = svg(createElement(Reach, { cells: [{ x: 1, y: 1, cost: 4, canEnd: true, pick: true, difficultExtra: 1, enemyExtra: 1 }] }));
  assert.match(html, /class="reach pick"/);
  assert.match(html, />4</);
  assert.match(html, /困难 \+1/);
  assert.match(html, /敌方 \+1/);
  assert.doesNotMatch(svg(createElement(Reach, { cells: [{ x: 1, y: 1, cost: -1, canEnd: true, pick: true }] })), /<text/);
});

test("困难地形连成一片的只标一处，隔开的各标各的", () => {
  const hints = roughHints({ terrain: ["~~..", ".~..", "...~"], edges: [] });
  assert.deepEqual(hints.map((h) => h.cells.length), [3, 1]);
  assert.match(svg(createElement(CellHints, { hints, tags: true })), /困难 \+1/);
  // 标着可走格的时候，多花几点写在每一格上，这里只留描边。
  assert.doesNotMatch(svg(createElement(CellHints, { hints, tags: false })), /<text/);
  assert.deepEqual(roughHints({ terrain: ["..", ".."], edges: [] }), []);
});

// 从 (0,0) 走：绕过 (1,0) 上的敌人，中间那格只能路过。
const walkLinks = [
  [0, 1, 0, 0],
  [1, 1, 0, 0],
  [2, 0, 1, 1],
  [3, 0, 2, 0],
];

test("路线：从落点倒着连回起点，经过的格子按走的顺序给", () => {
  assert.deepEqual(walkRoute(walkLinks, 3, 0), [[0, 0], [1, 1], [2, 0], [3, 0]]);
  assert.deepEqual(walkRoute(walkLinks, 0, 1), [[0, 0], [0, 1]]);
});

test("路线：起点、走不到的格子、旧服务器没给连线，都没有路线", () => {
  assert.equal(walkRoute(walkLinks, 0, 0), undefined);
  assert.equal(walkRoute(walkLinks, 9, 9), undefined);
  assert.equal(walkRoute([], 3, 0), undefined);
});

test("路线：连线有环也停得下来", () => {
  assert.ok(walkRoute([[0, 0, 1, 0], [1, 0, 0, 0]], 1, 0).length <= 4);
});
