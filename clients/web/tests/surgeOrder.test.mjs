// 花电一次排好一组：哪些能排、余电够不够、重问时怎么还原。写法同 counters.test.mjs。
import assert from "node:assert/strict";
import { after, before, test } from "node:test";
import { createElement } from "react";
import { renderToStaticMarkup } from "react-dom/server";
import { createServer } from "vite";

let vite, s;
before(async () => {
  vite = await createServer({ configFile: false, appType: "custom", server: { middlewareMode: true, hmr: false, ws: false }, optimizeDeps: { noDiscovery: true } });
  s = await vite.ssrLoadModule("/src/table/surgeOrder.tsx");
});
after(() => vite.close());

const buy = (id, surgeCost, surgeUsesLeft = 1, surgeLabel = `效果 ${id}`) => ({ id, label: `花 ${surgeCost} 点：${surgeLabel}`, surgeCost, surgeUsesLeft, surgeLabel });
const END = { id: "finish", label: "跳过" };

test("能再加哪项：看余电，也看这一项还能买几次；免费的不占电", () => {
  const list = [buy("0", 1), buy("1", 2), buy("2", 1, 2), buy("3", 0), END];
  const why = (left, ids) => list.slice(0, 4).map((o) => s.surgeBlock(list, left, ids, o));
  assert.deepEqual(why(2, []), [null, null, null, null]);
  assert.deepEqual(why(2, ["0"]), ["已经排上", "电不够", null, null]);
  assert.deepEqual(why(3, ["2", "2"]), [null, "电不够", "次数用完了", null]);
  assert.deepEqual(why(1, ["0", "3"]), ["已经排上", "电不够", "电不够", "已经排上"]);
});

test("只买得了一样时不排，点了就交；旧待选没写还能买几次，也一项一项问", () => {
  const [a, b, two] = [buy("0", 1), buy("1", 1), buy("2", 2)];
  assert.equal(s.canStack([a, b, END], 2), true);
  // 一点电，两样挑一样。
  assert.equal(s.canStack([a, b, END], 1), false);
  // 只剩一样能花。
  assert.equal(s.canStack([buy("0", 1, 3), END], 3), false);
  assert.equal(s.canStack([a, two, END], 2), false);
  assert.equal(s.canStack([buy("0", 1, 2), two, END], 2), true);
  // 免费的一样和要花电的一样，两样都能要。
  assert.equal(s.canStack([buy("0", 0), a, END].map((o, i) => ({ ...o, id: o.id === "finish" ? o.id : String(i) })), 1), true);
  assert.equal(s.canStack([{ ...a, surgeUsesLeft: undefined }, b, END], 2), false);
});

test("买到一半重问：没买成的照原来的先后留着，不能再买的去掉", () => {
  const list = [buy("0", 1), buy("2", 1, 2), END];
  // 头一项（1 号）这次的选项里已经没有了。
  assert.deepEqual(s.restored(list, 3, ["1", "2", "0", "2"]), ["2", "0", "2"]);
  assert.deepEqual(s.restored(list, 1, ["1", "2", "0"]), ["2"]);
  assert.deepEqual(s.restored(list, 2, []), []);
});

test("单子上写着第几项、花几点、得到什么；头一项前面没有对调键", () => {
  const picked = [buy("0", 1, 1, "【伤害】+1"), buy("1", 2, 1, "穿透 2")];
  const html = renderToStaticMarkup(createElement(s.SurgeList, { order: { picked, left: 0, add: () => {}, drop: () => {}, swap: () => {}, blocked: () => null }, sending: false }));
  assert.deepEqual([...html.matchAll(/aria-label="([^"]+)"/g)].map((m) => m[1]), ["按这个先后花", "拿掉第 1 项：伤害+1", "穿透 2换到前一项前面", "拿掉第 2 项：穿透 2"]);
  assert.equal(html.match(/class="glyph"/g).length, 3);
});
