// “指挥舱”的关前整理和开局组牌：还要少带几件、锁住的说为什么、挑几样怎么换。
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
const { cardIndex, editLoadout } = await vite.ssrLoadModule("/src/campaign/Preparation.tsx");
const { Loadout } = await vite.ssrLoadModule("/src/campaign/Loadout.tsx");
const { togglePick } = await vite.ssrLoadModule("/src/campaign/PickTable.tsx");
const { openingPicks } = await vite.ssrLoadModule("/src/campaign/Opening.tsx");

const heroes = [{ id: "h1", unitDefId: "u1", name: "码头工" }, { id: "h2", unitDefId: "u2", name: "信使" }];
const list = ["a", "b", "c", "d"];
const cards = cardIndex(list.map((id) => ({ id, name: `物品${id}`, deck: "item" })));
const owned = list.map((id) => ({ id: `o-${id}`, cardDefId: id, seat: "p2", heroId: "h1", source: "purchase", visibility: "all" }));
const item = (id, itemCategory = "equipment", more = {}) => ({ ownedCardId: `o-${id}`, itemCategory, transferable: true, ...more });
const edit = (items, draft = null, plan = null) => editLoadout({ items, plan, limits: { armor: 1, weapon: 2, equipment: 2 } }, owned, cards, draft);
const page = (items, { draft = null, plan = null, ...more } = {}) =>
  renderToStaticMarkup(createElement(Loadout, { edit: edit(items, draft, plan), heroes, cards, units: [], pkg: null, busy: false, onChange: () => {}, onSave: () => {}, onDone: () => {}, onAside: () => {}, ...more })).replace(/<[^>]+>/g, " ").replace(/\s+/g, " ");

test("要少带几件：每类超几件加起来，同组只能带一件", () => {
  const over = (items, draft) => edit(items, draft).load("h1").over;
  assert.equal(over([item("a"), item("b")]), 0);
  assert.equal(over([item("a"), item("b"), item("c"), item("d")]), 2);
  assert.equal(over([item("a", "armor"), item("b", "armor"), item("c"), item("d")]), 1);
  assert.equal(over([item("a", "equipment", { itemLimitGroup: "g" }), item("b", "equipment", { itemLimitGroup: "g" })]), 1);
  // 三件里两件同组：去掉同组的一件，两条一起解决，不重复数。
  assert.equal(over([item("a", "equipment", { itemLimitGroup: "g" }), item("b", "equipment", { itemLimitGroup: "g" }), item("c")]), 1);
  assert.equal(over([item("a"), item("b"), item("c")], { to: { "o-c": "h2" }, left: [], attach: {} }), 0);
});

test("主键：超限时写还要少带几件、是谁；合规了能出发就出发，不能就保存；没改动就是整理好了", () => {
  const all = [item("a"), item("b"), item("c")], fixed = { to: {}, left: ["o-c"], attach: {} };
  assert.match(page(all), /还要少带 1 件 码头工/);
  assert.doesNotMatch(page(all, { depart: { name: "雾中货场", go: () => {} } }), /出发/);
  assert.match(page(all, { draft: fixed, depart: { name: "雾中货场", go: () => {} } }), /出发 雾中货场/);
  assert.match(page(all, { draft: fixed }), /保存方案/);
  assert.match(page([item("a")]), /整理好了/);
});

test("沿用上次：只算还能留下的，这一关必带的不算；没有能留的就不给这个键", () => {
  const again = (items, last) => {
    const e = editLoadout({ items, plan: null, limits: { armor: 1, weapon: 2, equipment: 2 }, lastLeftBehindCardIds: last }, owned, cards, null);
    return renderToStaticMarkup(createElement(Loadout, { edit: e, heroes, cards, units: [], pkg: null, busy: false, onChange: () => {}, onSave: () => {}, onDone: () => {}, onAside: () => {} })).replace(/<[^>]+>/g, " ").replace(/\s+/g, " ");
  };
  const must = item("b", "equipment", { requiredForMission: true });
  assert.match(again([item("a"), must], ["o-a", "o-b"]), /沿用上次 留下 1 件/);
  assert.doesNotMatch(again([item("a"), must], ["o-b"]), /沿用上次/);
});

test("没点物品时不出现换人、留下、改装", () => {
  const html = renderToStaticMarkup(createElement(Loadout, { edit: edit([item("a")]), heroes, cards, units: [], pkg: null, busy: false, onChange: () => {}, onSave: () => {}, onDone: () => {}, onAside: () => {} }));
  assert.equal(html.includes("gear-acts"), false);
});

test("挑几样：选上、拿掉；只要一样的换过去；挑满了不再加，同一名盟友的照样能换", () => {
  const step = (need, rival) => ({ need, rival });
  assert.deepEqual(togglePick(step(3), ["a"], "b"), ["a", "b"]);
  assert.deepEqual(togglePick(step(3), ["a", "b"], "a"), ["b"]);
  assert.deepEqual(togglePick(step(1), ["a"], "b"), ["b"]);
  assert.deepEqual(togglePick(step(2), ["a", "b"], "c"), ["a", "b"]);
  assert.deepEqual(togglePick(step(2, (id, picked) => (id === "c" ? picked.find((x) => x === "a") : undefined)), ["a", "b"], "c"), ["c", "b"]);
});

test("没得挑的先替玩家选上", () => {
  assert.deepEqual(openingPicks({ commanderDeckIds: ["x"], agendaSetIds: ["1", "2"] }, 2), { commander: ["x"], agenda: ["1", "2"] });
  assert.deepEqual(openingPicks({ commanderDeckIds: ["x", "y"], agendaSetIds: ["1", "2", "3"] }, 2), { commander: [], agenda: [] });
});
