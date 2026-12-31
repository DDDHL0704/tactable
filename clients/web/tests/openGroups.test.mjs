// 开局选开放组：名额怎么算、什么时候能再带、共用的几份摆一起；对方只看到在等。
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
const { canAdd, OpenGroups, sharedText, slotsUsed, trayOf } = await vite.ssrLoadModule("/src/table/OpenGroups.tsx");
const { missionPackage: pkg, openGroupsView } = await vite.ssrLoadModule("/src/table/missionFixture.ts");

const c = (unitDefId, remaining = 1, shared = false) => ({ unitDefId, cost: 3, remaining, shared });
const ask = { count: 2, candidates: [c("a", 2), c("b"), c("s1", 1, true), c("s2", 2, true)] };

test("共用的几份合起来占一个名额，其余一份一个", () => {
  assert.equal(slotsUsed([], ask.candidates), 0);
  assert.equal(slotsUsed(["a", "a"], ask.candidates), 2);
  assert.equal(slotsUsed(["s1", "s2", "s2"], ask.candidates), 1);
  assert.equal(slotsUsed(["a", "s1", "s2"], ask.candidates), 2);
});

test("牌还有剩、名额也够才能再带；名额满了，共用的还能接着加", () => {
  assert.equal(canAdd("a", ["a"], ask), true);
  assert.equal(canAdd("b", ["b"], ask), false);
  assert.equal(canAdd("b", ["a", "a"], ask), false);
  assert.equal(canAdd("s1", ["a", "a"], ask), false);
  assert.equal(canAdd("s2", ["a", "s1"], ask), true);
  assert.equal(canAdd("s2", ["a", "s2", "s2"], ask), false);
  assert.equal(canAdd("没有这种", [], ask), false);
});

test("底下的空位跟着名额走，共用的摆在同一个位子", () => {
  assert.deepEqual(trayOf([], ask), [null, null]);
  assert.deepEqual(trayOf(["s1", "a", "s2"], ask), [["s1", "s2"], ["a"]]);
});

test("合占一个名额的在牌上写明：能带几份的说几份都算一组，只有一份的说和谁合占", () => {
  const say = (i, list = ask.candidates) => sharedText({ ...list[i] }, list, (id) => `【${id}】`);
  assert.equal(say(0), null);
  assert.equal(say(3), "带几份都只占 1 组");
  assert.equal(say(2), "和【s2】合占 1 组");
  // 同伴都用完了，只剩自己一份，跟普通的没有区别。
  assert.equal(say(0, [c("s1", 1, true)]), null);
});

test("一张候选一张牌，写费用和枚数；没挑齐不能确认", () => {
  const { openGroups } = openGroupsView().action.choice;
  const html = renderToStaticMarkup(createElement(OpenGroups, { ask: openGroups, units: new Map(pkg.units.map((u) => [u.id, u])), pkg, sending: false, onConfirm() {} }));
  assert.equal(html.match(/og-card/g).length, 60);
  // 牌用完的也列出来，写原因，点不了；剩几张写清楚，只有一张的不写。
  assert.match(html, /<div class="og-card gone">(?:(?!<\/li>).)*本关已用完 2 张/);
  assert.equal(html.match(/剩 1 张，共 2 张/g).length, 1);
  assert.equal(html.match(/>共 2 张/g).length, 1);
  assert.equal(html.match(/带几份都只占 1 组/g).length, 1);
  assert.equal(html.match(/>和[^、<]+合占 1 组</g).length, 1);
  // 用鼠标的点牌就带上，牌角没有键。
  assert.doesNotMatch(html, /og-more/);
  assert.equal(html.match(/og-seat empty/g).length, 3);
  assert.match(html, /disabled=""[^>]*>还差 3 组/);
  assert.match(html, /暗中带上 3 组/);
  // 看地图和确认挨着，都在底下那一排。
  assert.match(html, /<footer>.*先看地图<\/button><button class="primary"/s);
});

test("触屏上能带的牌，牌角各有一个“＋”；用完的没有", (t) => {
  globalThis.matchMedia = () => ({ matches: true });
  t.after(() => delete globalThis.matchMedia);
  const { openGroups } = openGroupsView().action.choice;
  const html = renderToStaticMarkup(createElement(OpenGroups, { ask: openGroups, units: new Map(pkg.units.map((u) => [u.id, u])), pkg, sending: false, onConfirm() {} }));
  assert.equal(html.match(/<button class="og-more" aria-label="带上[^"]+">\+<\/button>/g).length, openGroups.candidates.length);
});
