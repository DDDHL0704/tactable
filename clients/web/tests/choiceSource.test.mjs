// 待选的来源写哪枚棋子的哪个能力，提示里写过的不再写。写法同 weapons.test.mjs。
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
const { sourceBefore, sourceName } = await vite.ssrLoadModule("/src/table/choiceSource.ts");
const { attackHints } = await vite.ssrLoadModule("/src/table/choiceText.ts");
const { asking, RerollRow } = await vite.ssrLoadModule("/src/table/StageShell.tsx");

const scope = { kind: "unit", id: "u1", label: "突击兵 2", ability: "瞄准镜" };
const unnamed = { kind: "unit", id: "u1", label: "突击兵 2" };
const card = { kind: "card", id: "c1", label: "急救包" };

test("来源有能力名就带上，没有的照旧", () => {
  assert.equal(sourceName(scope), "突击兵 2「瞄准镜」");
  assert.equal(sourceName(unnamed), "突击兵 2");
  assert.equal(sourceName(card), "急救包");
});

test("后面那句已经写了的那一半不重复", () => {
  assert.equal(sourceBefore(scope, "请选择要重掷的攻击骰"), "突击兵 2「瞄准镜」");
  assert.equal(sourceBefore(scope, "瞄准镜：可以重掷一颗"), "突击兵 2");
  assert.equal(sourceBefore(scope, "突击兵 2 · 重掷一颗"), "「瞄准镜」");
  assert.equal(sourceBefore(scope, "突击兵 2 · 瞄准镜"), null);
  assert.equal(sourceBefore(unnamed, "突击兵 2 · 重掷一颗"), null);
  assert.equal(sourceBefore(card, "是否打出"), "急救包");
  assert.equal(sourceBefore(null, "请选择"), null);
});

const roll = { id: "r1", dice: [{ dieId: "red", pool: "attack", face: 0 }, { dieId: "red", pool: "attack", face: 1 }] };
const names = ["突击兵 2", "重装兵 1"];
const name = (seat) => (seat === "p1" ? "红方" : "蓝方");
const view = { action: { waitingFor: "p1" } };
const waiting = (source, more) => asking({ optionCount: 2, source, ...more }, roll, names, view, name).waiting;

test("等对方选时写明在等哪枚棋子的哪个能力", () => {
  assert.equal(waiting(scope), "等红方选择：突击兵 2「瞄准镜」");
  assert.equal(waiting({ ...scope, label: "哨兵 1" }, { waitText: "重掷骰子" }), "等红方重掷骰子：哨兵 1「瞄准镜」");
  // 攻守双方的名字面板上已经有了，没有能力名时不重复。
  assert.equal(waiting(unnamed), "等红方选择");
  assert.equal(waiting({ ...unnamed, label: "哨兵 1" }), "等红方选择：哨兵 1");
  // 对方的来源看不见时，服务器整个不给。
  assert.equal(waiting(undefined), "等红方选择");
});

test("重掷那一行先写来源，再写请选择", () => {
  const options = [{ id: "0", label: "第 1 颗，红骰" }, { id: "1", label: "第 2 颗，红骰" }, { id: "finish", label: "结束重掷" }];
  const row = (source) => {
    const ask = asking({ id: "c", kind: "effect", prompt: "请选择要重掷的攻击骰", optionCount: 3, options, source }, roll, names, view, name);
    assert.deepEqual([...ask.reroll.keys()], [0, 1]);
    return renderToStaticMarkup(h(RerollRow, { ask, options: ask.others, sending: false, onResolve() {} })).replace(/<[^>]+>/g, " ").replace(/\s+/g, " ").trim();
  };
  assert.equal(row(scope), "重掷 突击兵 2「瞄准镜」：请选择要重掷的攻击骰 不重掷了");
  assert.equal(row(unnamed), "重掷 突击兵 2：请选择要重掷的攻击骰 不重掷了");
  assert.equal(row(undefined), "重掷 请选择要重掷的攻击骰 不重掷了");
});

test("问要不要用能力时写最多几点伤害、会波及谁；没给就不写", () => {
  const name = (t) => ({ f1: "突击兵 1", f2: "突击兵 2" })[t.id] ?? null;
  const at = (id) => ({ kind: "figure", id });
  const yes = { id: "activate", label: "发动" };
  const no = { id: "skip", label: "跳过" };
  assert.deepEqual(attackHints([yes, no], name), []);
  assert.deepEqual(attackHints([{ ...yes, maxDamage: 0 }, no], name), ["照现在的骰面，花完电也打不出伤害"]);
  assert.deepEqual(attackHints([{ ...yes, blastTargets: [at("f1"), at("f2")] }, no], name), ["爆炸会波及突击兵 1、突击兵 2"]);
  assert.deepEqual(attackHints([{ ...yes, cleaveTargets: [] }, no], name), ["没有能顺劈到的"]);
  // 几颗骰子说的一样只写一句；几个能力一起问，各写各的。
  assert.deepEqual(attackHints([{ id: "0", label: "第 1 颗", maxDamage: 3 }, { id: "1", label: "第 2 颗", maxDamage: 3 }], name), ["照现在的骰面，花完电最多造成 3 点伤害"]);
  assert.deepEqual(attackHints([{ id: "a", label: "碎片弹", blastTargets: [at("f1")] }, { id: "b", label: "横扫", cleaveTargets: [at("f9")] }], name), ["碎片弹：爆炸会波及突击兵 1", "横扫：能顺劈到目标"]);
});
