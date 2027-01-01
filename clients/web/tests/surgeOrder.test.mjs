// 花电一次排好一组：再加哪项会怎样、没问到时怎么办、重问时怎么还原。写法同 counters.test.mjs。
import assert from "node:assert/strict";
import { after, before, test } from "node:test";
import { createElement } from "react";
import { renderToStaticMarkup } from "react-dom/server";
import { createServer } from "vite";

let vite, s, b;
before(async () => {
  vite = await createServer({ configFile: false, appType: "custom", server: { middlewareMode: true, hmr: false, ws: false }, optimizeDeps: { noDiscovery: true } });
  s = await vite.ssrLoadModule("/src/table/surgeOrder.tsx");
  b = await vite.ssrLoadModule("/src/table/battle.ts");
});
after(() => vite.close());

const buy = (id, surgeCost, surgeUsesLeft = 1, surgeLabel = `效果 ${id}`) => ({ id, label: `花 ${surgeCost} 点：${surgeLabel}`, surgeCost, surgeUsesLeft, surgeLabel });
const END = { id: "finish", label: "跳过" };

test("再加一项会怎样照服务器说的：能加的给总结果，不能加的给原因", () => {
  const e = (netDamage) => ({ hit: true, netDamage });
  const answer = {
    viewOrder: 5, ok: true, estimate: e(3), possible: false,
    options: [
      { id: "0", canSelect: false, reason: "本次攻击已使用这项能力", estimate: null, possible: false },
      { id: "1", canSelect: true, reason: null, estimate: e(5), possible: false },
    ],
  };
  assert.deepEqual(s.nextOf(answer, "0", true), { off: true, why: "本次攻击已使用这项能力", estimate: null });
  assert.deepEqual(s.nextOf(answer, "1", true), { off: false, why: null, estimate: e(5) });
  // 上一份回话说能加，这会儿已经排上了：先按下不让点，旧数字等新的来换。
  assert.deepEqual(s.nextOf(answer, "1", false), { off: true, why: null, estimate: e(5) });
  // 还要再选的才算说不准；排除不了暗牌的每次都有，不写。
  for (const [possibleReason, open] of [["pendingChoice", true], ["response", undefined], ["hidden", undefined]]) {
    const said = { ...answer, options: [{ ...answer.options[1], possible: true, possibleReason }] };
    assert.equal(s.nextOf(said, "1", true).estimate.open, open);
  }
  // 没问到、待选过期：不写数，买得起的照样能点。
  for (const none of [null, { ...answer, ok: false, estimate: null, options: null }]) assert.deepEqual(s.nextOf(none, "1", true), { off: false, why: null, estimate: null });
});

test("键上写打出去会怎样：打得中写总伤害，够不到写还差几点距离", () => {
  const r = { dice: [], steps: { accuracy: { need: 5 } } };
  assert.equal(b.foretold(r, { hit: true, netDamage: 4, accuracy: 6, dodge: 0 }), "造成 4 点伤害");
  assert.equal(b.foretold(r, { hit: true, netDamage: 0, accuracy: 6, dodge: 0 }), "造成 0 点伤害");
  assert.equal(b.foretold(r, { hit: false, netDamage: 0, accuracy: 3, dodge: 0 }), "距离还差 2");
  assert.equal(b.foretold(r, { hit: false, netDamage: 0, accuracy: 3, dodge: 1 }), "打不中");
  // 买了还要再选、再掷的，只说可能。
  assert.equal(b.foretold(r, { hit: true, netDamage: 4, accuracy: 6, dodge: 0, open: true }), "可能造成 4 点伤害");
  assert.equal(b.foretold(r, { hit: false, netDamage: 0, accuracy: 3, dodge: 0, open: true }), "距离可能还差 2");
});

test("余下几点电：标价 1 点、实际还要补交的照服务器算的，没回来先按标价", () => {
  const answer = (netSurge) => ({ viewOrder: 5, ok: true, estimate: { hit: true, netDamage: 1, netSurge }, possible: false, options: [] });
  assert.deepEqual([s.leftOf(answer(1), 2), s.leftOf(answer(2), 2), s.leftOf(null, 2), s.leftOf({ ...answer(1), ok: false, estimate: null }, 2)], [1, 2, 2, 2]);
});

test("还没问到时照样能排、能交，键上不写数", () => {
  const choice = { id: "c", kind: "surge", options: [buy("0", 1), buy("1", 1), END], nextSurgeIds: ["1", "0"] };
  let order;
  const Probe = () => ((order = s.useSurgeOrder(choice, 2, async () => null, 5)), null);
  renderToStaticMarkup(createElement(Probe));
  assert.deepEqual([order.picked.map((o) => o.id), order.left, order.total], [["1", "0"], 0, null]);
  assert.deepEqual(order.next(choice.options[0]), { off: true, why: null, estimate: null });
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
  const html = renderToStaticMarkup(createElement(s.SurgeList, { order: { picked, left: 0, add: () => {}, drop: () => {}, swap: () => {} }, sending: false }));
  assert.deepEqual([...html.matchAll(/aria-label="([^"]+)"/g)].map((m) => m[1]), ["按这个先后花", "拿掉第 1 项：伤害+1", "穿透 2换到前一项前面", "拿掉第 2 项：穿透 2"]);
  assert.equal(html.match(/class="glyph"/g).length, 3);
});
