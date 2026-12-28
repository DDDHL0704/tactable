// 手机上花涌动的按钮文字、骰卡结论滚多少。写法同 weapons.test.mjs。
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
const { optionLabel, optionParts, surgeResult } = await vite.ssrLoadModule("/src/table/choiceText.ts");
const { scrollOffset } = await vite.ssrLoadModule("/src/table/scroll.ts");
const { LayerMenu } = await vite.ssrLoadModule("/src/table/LayerMenu.tsx");

test("点过一次的涌动写“再点确认”，得到什么不变", () => {
  assert.deepEqual(optionParts("花 1 点：+1 伤害", false), ["花 1 点：", "+1 伤害"]);
  assert.deepEqual(optionParts("花 1 点：+1 伤害", true), ["再点确认", "+1 伤害"]);
  // 说明里自己带冒号、换行的只切最前面那一处。
  assert.deepEqual(optionParts("花 2 点：选一项：\n推开", true), ["再点确认", "选一项：\n推开"]);
  assert.deepEqual(optionParts("重掷第 1 颗骰", false), ["", "重掷第 1 颗骰"]);
  assert.deepEqual(optionParts("重掷第 1 颗骰", true), ["再点确认", "重掷第 1 颗骰"]);
});

test("过程面板里花涌动的按钮只写结果，不重复掷出、抵掉、剩下几点", () => {
  assert.equal(surgeResult("命中，造成 2 点伤害。涌动 2，抵消 0，使用 1，剩余 1。"), "造成 2 点伤害");
  assert.equal(surgeResult("命中，造成 2 点伤害。涌动 2，抵消 0，使用 1，剩余 1。攻击者恢复 1 点疲劳。"), "造成 2 点伤害。攻击者恢复 1 点疲劳");
  assert.equal(surgeResult("未命中（掷出距离 3，需要 4）。涌动 1，抵消 0，使用 1，剩余 0。"), "未命中（掷出距离 3，需要 4）");
});

test("还有涌动没花，结束按钮写明放弃几点", () => {
  assert.equal(optionLabel("结束花费", "剩余 2 点涌动，请选择花法"), "放弃剩余 2 点");
  assert.equal(optionLabel("结束花费", "剩余 0 点涌动，请选择花法"), "结束花费");
  assert.equal(optionLabel("结束花费", undefined), "结束花费");
  assert.equal(optionLabel("不使用", "剩余 2 点涌动，请选择花法"), "不使用");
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
