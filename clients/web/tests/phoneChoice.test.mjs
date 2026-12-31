// 手机上花电的按钮文字、骰卡结论滚多少。写法同 weapons.test.mjs。
import { after, test } from "node:test";
import assert from "node:assert/strict";
import { fileURLToPath } from "node:url";
import { createElement as h } from "react";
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
const { optionParts, surgeCostOf, surgeEnd, surgeResult } = await vite.ssrLoadModule("/src/table/choiceText.ts");
const { scrollOffset } = await vite.ssrLoadModule("/src/table/scroll.ts");
const { LayerMenu } = await vite.ssrLoadModule("/src/table/LayerMenu.tsx");

test("点过一次的电写“再点确认”，得到什么不变", () => {
  assert.deepEqual(optionParts({ label: "花 1 点：+1 伤害" }, false), ["花 1 点：", "+1 伤害"]);
  assert.deepEqual(optionParts({ label: "花 1 点：+1 伤害" }, true), ["再点确认", "+1 伤害"]);
  // 说明里自己带冒号、换行的只切最前面那一处。
  assert.deepEqual(optionParts({ label: "花 2 点：选一项：\n推开" }, true), ["再点确认", "选一项：\n推开"]);
  assert.deepEqual(optionParts({ label: "重掷第 1 颗骰" }, false), ["", "重掷第 1 颗骰"]);
  assert.deepEqual(optionParts({ label: "重掷第 1 颗骰" }, true), ["再点确认", "重掷第 1 颗骰"]);
  // 服务器分开给了就照它。
  assert.deepEqual(optionParts({ label: "两点电：流血", surgeCost: 2, surgeLabel: "流血" }, false), ["花 2 点：", "流血"]);
});

test("过程面板里花电的按钮只写结果，不重复掷出、抵掉、剩下几点", () => {
  assert.equal(surgeResult("命中，造成 2 点伤害。电 2，抵消 0，使用 1，剩余 1。"), "造成 2 点伤害");
  assert.equal(surgeResult("命中，造成 2 点伤害。涌动 2，抵消 0，使用 1，剩余 1。"), "造成 2 点伤害");
  assert.equal(surgeResult("命中，造成 2 点伤害。电 2，抵消 0，使用 1，剩余 1。攻击者恢复 1 点疲劳。"), "造成 2 点伤害。攻击者恢复 1 点疲劳");
  assert.equal(surgeResult("未命中（掷出距离 3，需要 4）。电 1，抵消 0，使用 1，剩余 0。"), "未命中（掷出距离 3，需要 4）");
});

test("还有电没花，结束按钮写明放弃几点", () => {
  assert.equal(surgeEnd("结束花费", 2), "放弃剩余 2 点");
  assert.equal(surgeEnd("结束花费", 0), "结束花费");
  // 旧骰卡没有逐步明细：不知道剩几点，不当成没有剩。
  assert.equal(surgeEnd("结束花费", undefined), "结束花费");
});

test("花几点电看服务器给的数，免费的和结束那一项分得开", () => {
  assert.equal(surgeCostOf({ id: "0", label: "花 2 点：流血", surgeCost: 2 }), 2);
  assert.equal(surgeCostOf({ id: "1", label: "花 0 点：穿透 1", surgeCost: 0 }), 0);
  assert.equal(surgeCostOf({ id: "finish", label: "结束花费" }), null);
  // 旧待选没带费用，从文字里认。
  assert.equal(surgeCostOf({ id: "0", label: "花 2 点：流血" }), 2);
  assert.equal(surgeCostOf({ id: "1", label: "花 0 点：穿透 1" }), 0);
});

test("结论在骰卡外面才滚，滚到刚好露全", () => {
  const box = { top: 100, bottom: 300 };
  assert.equal(scrollOffset({ top: 150, bottom: 200 }, box), 0);
  assert.equal(scrollOffset({ top: 280, bottom: 340 }, box), 40);
  // 点历史前往下滑过：结论在上面，往回滚。
  assert.equal(scrollOffset({ top: 40, bottom: 90 }, box), -60);
  // 比骰卡还高：对齐上沿。
  assert.equal(scrollOffset({ top: 150, bottom: 450 }, box), 50);
});

test("图层菜单平时只有一个按钮", () => {
  const html = renderToStaticMarkup(h(LayerMenu, { canThreeD: true, threeD: true, artMode: true, overlay: true, onThreeD() {}, onOverlay() {} }));
  assert.equal(html.match(/<button/g).length, 1);
  assert.match(html, /aria-expanded="false"/);
});
