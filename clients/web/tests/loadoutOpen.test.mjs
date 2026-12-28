// 关前整理物品：有人带多了时自己展开，写明是谁；没超、没存过方案时照旧收着。
// 跑法：cd clients/web && npm test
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
  // 只转用到的文件，不用扫依赖做预打包（扫到一半关服务会报错）。
  optimizeDeps: { noDiscovery: true, include: [] },
});
after(() => vite.close());
const { cardIndex, editLoadout, LoadoutPanel } = await vite.ssrLoadModule("/src/campaign/Preparation.tsx");

const heroes = [{ id: "h1", unitDefId: "u1", name: "码头工" }, { id: "h2", unitDefId: "u2", name: "信使" }];
const cards = cardIndex(["a", "b", "c"].map((id) => ({ id, name: `物品${id}`, deck: "item" })));
const owned = ["a", "b", "c"].map((id) => ({ id: `o-${id}`, cardDefId: id, seat: "p2", heroId: "h1", source: "purchase", visibility: "all" }));
const item = (id, more = {}) => ({ ownedCardId: `o-${id}`, itemCategory: "equipment", transferable: true, ...more });
const page = (items, { plan = null, draft = null } = {}) =>
  renderToStaticMarkup(createElement(LoadoutPanel, { edit: editLoadout({ items, plan, limits: { armor: 1, weapon: 2, equipment: 2 } }, owned, cards, draft), heroes, cards, busy: false, onChange: () => {}, onSave: () => {} }));
const open = (html) => /^<details[^>]* open/.test(html);

test("没超、没存过方案就收着", () => {
  const html = page([item("a"), item("b")]);
  assert.equal(open(html), false);
  assert.equal(html.includes("带多了"), false);
});

test("同一类超了上限：展开，写明是谁；留下一件或交给别人就不写了", () => {
  const all = [item("a"), item("b"), item("c")];
  assert.equal(open(page(all)), true);
  assert.ok(page(all).includes("码头工带多了"));
  assert.equal(page(all, { draft: { to: {}, left: ["o-c"], attach: {} } }).includes("带多了"), false);
  assert.equal(page(all, { draft: { to: { "o-c": "h2" }, left: [], attach: {} } }).includes("带多了"), false);
});

test("同一限制组带了两件也算超", () => {
  const pair = [item("a", { itemLimitGroup: "g" }), item("b", { itemLimitGroup: "g" })];
  assert.equal(open(page(pair)), true);
  assert.ok(page(pair).includes("码头工带多了"));
});

test("存过方案的照旧展开", () => {
  assert.equal(open(page([item("a")], { plan: { transfers: [], leftBehindCardIds: [] } })), true);
});
