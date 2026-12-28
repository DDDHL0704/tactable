// 小卡上的快捷按钮只在鼠标指着时才有（走查 11）：平时页面里根本没有这些按钮，触屏轻点不会点中“弃掉”。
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
const { CardRow } = await vite.ssrLoadModule("/src/table/CardArea.tsx");

const defs = new Map([
  ["order", { id: "order", name: "指令", nameZh: "集火" }],
  ["plan", { id: "plan", name: "议程", nameZh: "增援", preparation: { agendaKind: "secret" } }],
]);
const card = (id, defId, more = {}) => ({ id, defId, faceUp: false, exhausted: false, ...more });
const noop = () => {};
const row = (kind, cards, more = {}) =>
  renderToStaticMarkup(createElement(CardRow, { kind, cards, defs, seat: "p1", mine: true, onMove: noop, onExhaust: noop, onRemove: noop, ...more }));

test("手牌、议程、场上的牌、英雄的物品：没有鼠标指着就不画按钮", () => {
  const rows = [
    row("hand", [card("a", "order"), card("b", "order")]),
    row("hand", [card("c", "plan", { ownedCardId: "own" })], { onAgenda: noop }),
    row("play", [card("d", "order", { faceUp: true })]),
    row("play", [card("e", "order", { faceUp: true })], { hero: true }),
    row("discard", [card("f", "order", { faceUp: true })]),
  ];
  for (const html of rows) {
    assert.match(html, /data-card=/);
    assert.doesNotMatch(html, /<button|card-tools/);
  }
});

test("只有服务器标了人工处理的牌才写“手动”，补给牌不再一律算", () => {
  const supply = { faceUp: true, supply: true };
  assert.doesNotMatch(row("play", [card("g", "order", supply)], { hero: true }), /手动/);
  assert.match(row("play", [card("h", "order", { ...supply, fallback: "manual" })], { hero: true }), /手动/);
});

test("对方看英雄区里的补给牌：有牌面、点得开，没有按钮", () => {
  const html = row("play", [card("i", "order", { faceUp: true, supply: true })], { hero: true, mine: false, seat: "p2" });
  assert.match(html, /集火/);
  assert.match(html, /tabindex="0"/);
  assert.doesNotMatch(html, /<button|card-tools/);
});

test("剧情扣下的牌盖“暂扣”，英雄退出时整区停用的不盖", () => {
  const held = row("play", [card("j", "order", { disabled: true })], { hero: true });
  assert.match(held, /card-stamp">暂扣</);
  assert.doesNotMatch(held, /mini-card[^"]* disabled/);
  const out = row("play", [card("k", "order", { faceUp: true, disabled: true })], { hero: true, disabled: true });
  assert.doesNotMatch(out, /暂扣/);
  assert.match(out, /mini-card[^"]* disabled/);
});
