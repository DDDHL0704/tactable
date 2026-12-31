// 话里认得的词能点开看解释：每个词只标头一次，状态照内容包的牌面说。写法同 weapons.test.mjs。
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
const { Statuses, Words } = await vite.ssrLoadModule("/src/table/Words.tsx");
const { conditionTip } = await vite.ssrLoadModule("/src/table/labels.ts");

const focus = { id: "focus", name: "Focus", nameZh: "专注", color: "#0f0", category: "beneficial", textZh: "有益状态。\n攻击时加 1 颗【绿骰】。\n\n“集中注意。”" };
const html = (text, list = [focus]) => renderToStaticMarkup(createElement(Statuses.Provider, { value: list }, createElement(Words, null, text)));
const marked = (text, list) => [...html(text, list).matchAll(/<button[^>]*>([^<]+)<\/button>/g)].map((m) => m[1]);

test("认得的词标出来，一个词只标头一次，原话一个字不少", () => {
  const text = "可以横置此牌，受 1 点疲劳，进入专注状态；再受疲劳时弃置专注";
  assert.deepEqual(marked(text), ["横置", "疲劳", "专注"]);
  assert.equal(html(text).replace(/<[^>]+>/g, ""), text);
});

test("“距离”“电”常是别的意思，不自动标；没给状态表时只认自己写的几个", () => {
  assert.deepEqual(marked("距离 3 格以内，抗电 +1"), []);
  assert.deepEqual(marked("疲劳后进入专注", []), ["疲劳"]);
  // 卡牌效果记账用的状态不带好坏，不当名词。
  assert.deepEqual(marked("进入专注", [{ ...focus, category: null }]), []);
});

test("状态名带标点也认得，不会把整段话弄坏", () => {
  const shield = { ...focus, id: "shield", nameZh: "护盾++" };
  const cover = { ...focus, id: "cover", nameZh: "掩护(左" };
  assert.deepEqual(marked("得到护盾++，再得到掩护(左", [shield, cover]), ["护盾++", "掩护(左"]);
});

test("状态的解释只留效果，不带括号和牌上那句台词", () => {
  assert.equal(conditionTip(focus, true), "有益状态。 攻击时加 1 颗绿骰。");
});
