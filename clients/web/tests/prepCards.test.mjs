// 整备页和开局设置：牌能点开看、买了剩多少写清是什么、几步的入口。写法同 cardRow.test.mjs。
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
const { EffectChoice, PrepRound, PrepSetup } = await vite.ssrLoadModule("/src/campaign/Preparation.tsx");
const { prepRound, prepSetup } = await vite.ssrLoadModule("/src/campaign/prepFixture.ts");
const page = (step, you) => renderToStaticMarkup(createElement(PrepRound, prepRound(step, you)));
/** 标题下面那一行：名字和点不点得动。 */
const steps = (html) => [...(html.match(/<nav class="prep-steps">(.*?)<\/nav>/)?.[1] ?? "").matchAll(/<button( disabled="")?>(.*?)<\/button>/g)].map((m) => (m[1] ? `(${m[2]})` : m[2]));

test("几步的入口：没到的、过了的灰着", () => {
  assert.deepEqual(steps(page("upgrade", "p2")), ["升级", "(出售)", "(商店)"]);
  assert.deepEqual(steps(page("trade", "p2")), ["(升级)", "出售", "商店"]);
  // 指挥官方等着时能先看职业牌和对方的商店；轮到自己买议程只有一行，不用入口。
  assert.deepEqual(steps(page("trade", "p1")), []);
  assert.deepEqual(steps(renderToStaticMarkup(createElement(PrepRound, { ...prepRound("trade", "p1"), agenda: null, prep: { ...prepRound("trade", "p1").prep, status: { p2: "inProgress", p1: "waiting" } } }))), ["职业", "(议程)", "商店"]);
});

test("买完剩多少，写清剩的是什么", () => {
  assert.match(page("upgrade", "p2"), /买后剩 1 <span>经验值<\/span>/);
  assert.match(page("trade", "p1"), /买后剩 0 <span>影响力<\/span>/);
});

test("还没选给谁时，那一行说清先做什么", () => {
  assert.match(page("trade", "p2"), /class="prep-to ask">先选给谁，再买<button class="prep-hero"/);
});

test("整备的每张牌都能点开看，买不起的、已有的也能", () => {
  const html = page("upgrade", "p2");
  const art = html.match(/class="prep-zoom"[^>]*data-pin=""/g) ?? [];
  assert.equal(art.length, (html.match(/<figure/g) ?? []).length);
  assert.ok(art.length >= 8);
});

test("开局设置：点牌名是看牌，不是选；每一套另有选的按钮", () => {
  const html = renderToStaticMarkup(createElement(PrepSetup, prepSetup()));
  assert.equal((html.match(/class="prep-pick"/g) ?? []).length, 4);
  assert.equal((html.match(/class="prep-look" data-pin=""/g) ?? []).length, 10);
  // 按钮不能套按钮。
  assert.doesNotMatch(html, /<button class="prep-pick"[^>]*>(?:(?!<\/button>).)*<button/);
  assert.match(html, />巡夜<\/button>/);
  assert.match(html, />选这套<\/button>/);
});

test("议程超过上限要弃牌时，按钮写弃掉，不写使用", () => {
  const card = (id) => ({ id, name: id, nameZh: id });
  const show = (options) =>
    renderToStaticMarkup(
      createElement(EffectChoice, {
        effect: { prompt: "", options, order: [] },
        owned: [{ id: "own-1", cardDefId: "a" }, { id: "own-2", cardDefId: "b" }],
        cards: new Map([["a", card("a")], ["b", card("b")]]),
        units: [], you: "p1", busy: false, onPick() {},
      }),
    );
  const held = [{ id: "own-1", label: "甲" }, { id: "own-2", label: "乙" }];
  assert.equal(show(held).match(/>弃掉</g)?.length, 2);
  assert.doesNotMatch(show(held), />使用</);
  assert.equal(show([...held, { id: "skip", label: "本轮跳过" }]).match(/>使用</g)?.length, 2);
});
