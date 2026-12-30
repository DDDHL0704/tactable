// 升级屏：一次看一个人，点牌只是选中，键上写花多少、差什么；没轮到时只看不买。写法同 prepCards.test.mjs。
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
const { Upgrade, upgradeOpen } = await vite.ssrLoadModule("/src/campaign/Upgrade.tsx");
const { classCards } = await vite.ssrLoadModule("/src/campaign/classCards.ts");
const { prepRound } = await vite.ssrLoadModule("/src/campaign/prepFixture.ts");
const page = (props) => renderToStaticMarkup(createElement(Upgrade, { ...props, onAside: () => {} }));
const text = (html) => html.replace(/<[^>]+>/g, " ").replace(/\s+/g, " ").trim();
const dock = (html) => text(html.slice(html.indexOf('class="pg-plate"')));
const rack = (html) => text(html.slice(html.indexOf('<ul class="rack"'), html.indexOf('class="rack-big')));

test("先看第一个还有牌能学的人；学过的牌在底座里，不占牌架", () => {
  const html = page(prepRound("upgrade", "p2"));
  assert.match(html, /<strong>轮到你升级<\/strong>/);
  assert.match(html, /<strong>码头工<\/strong>/);
  assert.ok(!rack(html).includes("扛得动"));
  assert.ok(dock(html).includes("搬运钩") && dock(html).includes("扛得动"));
  // 选中的是最便宜的那张能学的，键上写花多少。
  assert.match(dock(html), /学会推开 经验 3 → 2/);
  // 架上写价钱、名字和中文效果；买不起的在价钱那里写差多少。
  assert.match(rack(html), /1 经验 推开 使用：把一枚相邻的敌人推开 1 格/);
  assert.match(rack(html), /差 1 经验 人墙/);
});

test("钱都不够：学的键按不动，完成亮起来", () => {
  const p = prepRound("upgrade", "p2");
  const html = page({ ...p, side: { ...p.side, values: p.side.values.map((v) => (v.resource === "xp" ? { ...v, value: 0 } : v)) } });
  // 还能学时顶上只有一句，都学不起才多说一句现状。
  assert.match(html, /经验不够再学了/);
  assert.match(page(p), /<strong>轮到你升级<\/strong><\/header>/);
  assert.match(html, /<button(?=[^>]* disabled="")[^>]*up-learn/);
  assert.match(html, /class="pg-key go up-done"/);
});

test("没轮到：看得到牌，没有学、撤销和完成", () => {
  const html = page(prepRound("upgrade", "p1"));
  assert.match(html, /<header class="pg-line wait"/);
  assert.ok(rack(html).includes("探照灯"));
  assert.ok(!/up-learn|up-undo|up-done/.test(html));
  // 指挥官方的牌写在左边，底座里没东西就不摆。
  assert.match(html, /<ul class="up-list"/);
  assert.ok(!html.includes("pg-dock"));
});

test("什么时候摆出来：轮到自己升级，或者对方在整备自己先看", () => {
  const at = (p1, p2, classUpgradePending) => ({ setupComplete: true, status: { p1, p2 }, classUpgradePending });
  assert.equal(upgradeOpen(at("waiting", "inProgress", true), "p2"), true);
  assert.equal(upgradeOpen(at("waiting", "inProgress", false), "p2"), false);
  assert.equal(upgradeOpen(at("waiting", "inProgress", false), "p1"), true);
  // 英雄方做完、指挥官方还没开始：在等英雄方回应。
  assert.equal(upgradeOpen(at("waiting", "finished", false), "p1"), false);
  assert.equal(upgradeOpen(at("inProgress", "finished", true), "p2"), false);
  assert.equal(upgradeOpen(null, "p1"), false);
});

test("两人各算各的：缺前置先于经验不够", () => {
  const { book, cards, owned } = prepRound("upgrade", "p2");
  const deck = { ...book.preparation.decks[0], prerequisites: { "k-wall": ["k-brace"] } };
  const at = (heroId, xp) => classCards(deck, heroId, xp, { you: "p2", owned, cards, avail: new Set(deck.cardIds), acting: true });
  assert.deepEqual(at("a", 0).find((c) => c.id === "k-wall").lack, { cards: ["站稳"] });
  assert.deepEqual(at("b", 0).find((c) => c.id === "k-brace").lack, { xp: 2 });
  assert.equal(at("a", 0).find((c) => c.id === "k-lift").owned, true);
  // 同一张牌在另一个人名下没有。
  assert.equal(at("b", 1).find((c) => c.id === "k-lift").open, true);
});
