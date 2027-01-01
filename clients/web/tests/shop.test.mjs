// 买卖屏：左边选给谁，点牌只是选中，成交的键上写价钱；没买过、又有东西能卖时头一笔要再点一次。写法同 upgrade.test.mjs。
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
const { Shop, shopOpen } = await vite.ssrLoadModule("/src/campaign/Shop.tsx");
const { shopGoods } = await vite.ssrLoadModule("/src/campaign/shopPrice.ts");
const { prepRound } = await vite.ssrLoadModule("/src/campaign/prepFixture.ts");
const pkg = { dice: [{ id: "atk-heavy", name: "重", color: "#a33" }, { id: "atk-precise", name: "准", color: "#36a" }], conditions: [] };
const page = (props) => renderToStaticMarkup(createElement(Shop, { pkg, ...props, onAside: () => {} }));
const text = (html) => html.replace(/<[^>]+>/g, " ").replace(/\s+/g, " ").trim();
const dock = (html) => text(html.slice(html.indexOf('class="pg-plate"')));
const rack = (html) => text(html.slice(html.indexOf('<ul class="rack goods"'), html.indexOf('class="rack-big')));
const trade = () => prepRound("trade", "p2");
const withPrep = (p, more) => ({ ...p, prep: { ...p.prep, ...more } });

test("一档一页，先摆第一件买得起的；键上写给谁、花多少", () => {
  const html = page(trade());
  assert.match(html, /<strong>轮到你买卖<\/strong>/);
  assert.match(rack(html), /250 信号枪 远程 准 准 远程攻击/);
  assert.ok(!rack(html).includes("撬棍"));
  assert.match(dock(html), /买给码头工 信用点 300 → 50/);
  // 底座里是这个人自己的物品，不是物品的职业牌不混进来。
  assert.ok(dock(html).includes("搬运钩") && !dock(html).includes("扛得动"));
});

test("架上的货：减价留着原价，不够写差多少，服务器不让买的写不能买", () => {
  const cards = trade().cards;
  const goods = shopGoods(["k-flare-gun", "k-raincoat", "k-crowbar"], { cards, wallet: 300, avail: new Set(["k-flare-gun"]), firstOff: 50, itemOff: null });
  assert.deepEqual(goods, [
    { id: "k-flare-gun", cost: 200, was: 250, open: true },
    { id: "k-raincoat", cost: 50, was: 100, gone: true },
    { id: "k-crowbar", cost: 350, was: 400, lack: 50 },
  ]);
  const html = page(withPrep(trade(), { firstShopDiscount: 50 }));
  assert.match(html, /<s>250<\/s>200/);
  assert.match(dock(html), /信用点 300 → 100/);
});

test("比牌：武器和身上的武器比，改装写装得上哪一把，装不上也说清还能买", () => {
  assert.match(text(page(trade())), /码头工身上的武器 搬运钩 近战 重 改装槽 1/);
  const only = (p, id) => withPrep(p, { shopOffers: [{ tier: "一", cardDefIds: [id] }], ...(id === "k-scope" ? { shopModificationTargets: { "k-scope": [{ heroId: "a", weaponOwnedCardIds: [] }] } } : {}) });
  assert.match(text(page(only(trade(), "k-scope"))), /码头工没有能装它的武器，买了先放着/);
  assert.match(dock(page(only(trade(), "k-scope"))), /买给码头工/);
  const fits = withPrep(trade(), { shopOffers: [{ tier: "一", cardDefIds: ["k-scope"] }], shopModificationTargets: { "k-scope": [{ heroId: "a", weaponOwnedCardIds: ["o1"] }] } });
  assert.match(text(page(fits)), /能装在 搬运钩/);
});

test("一件都买不起也没得卖：买的键按不动，完成亮起来", () => {
  const p = trade();
  const html = page({ ...p, side: { ...p.side, values: p.side.values.map((v) => (v.resource === "credits" ? { ...v, value: 0 } : v)) }, sellBlock: "本轮已开始买物品，撤销买的物品后才能卖" });
  // 还能买时顶上只有一句，都买不起才多说一句现状。
  assert.match(html, /信用点不够再买了/);
  assert.match(page(p), /<strong>轮到你买卖<\/strong><\/header>/);
  assert.match(html, /<button(?=[^>]* disabled="")[^>]*up-learn/);
  assert.match(html, /class="pg-key go up-done"/);
});

test("放在团队里的东西单占一格，不能当买的人", () => {
  const p = trade();
  assert.ok(!page(p).includes("团队物品"));
  assert.match(page({ ...p, owned: [...p.owned, { id: "o9", seat: "p2", heroId: null, cardDefId: "k-crowbar", source: "shop", visibility: "all" }] }), /aria-label="团队物品"/);
});

test("指挥官方用同一屏买议程，花影响力，没有给谁、也不卖", () => {
  const html = page(prepRound("trade", "p1"));
  assert.match(html, /<strong>轮到你买议程<\/strong>/);
  assert.match(dock(html), /买下挨家搜查 影响力 2 → 1/);
  assert.match(text(html), /差 1 封锁码头/);
  assert.ok(!html.includes("up-team"));
});

test("升级还没做完时不摆买卖屏", () => {
  assert.equal(shopOpen(trade().prep, "p2"), true);
  assert.equal(shopOpen(trade().prep, "p1"), false);
  assert.equal(shopOpen(prepRound("upgrade", "p2").prep, "p2"), false);
});

test("选中改装件时，有武器能装它的人头像亮着，装不上的压暗", () => {
  const p = withPrep(trade(), { shopOffers: [{ tier: "一", cardDefIds: ["k-scope"] }], shopModificationTargets: { "k-scope": [{ heroId: "b", weaponOwnedCardIds: ["o3"] }] } });
  const heads = [...page(p).matchAll(/<button type="button" data-at="[^"]+" aria-pressed="\w+" aria-label="([^"]+)"( class="can")?>/g)].map((m) => [m[1], Boolean(m[2])]);
  assert.deepEqual(heads, [["码头工", false], ["随船医生", true]]);
  assert.match(page(trade()), /aria-label="随船医生" class="can"/);
});
