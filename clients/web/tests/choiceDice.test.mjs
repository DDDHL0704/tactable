// 待选说的是哪颗骰、选来做什么：先看服务器给的字段，旧待选才认文字。
import assert from "node:assert/strict";
import { after, before, test } from "node:test";
import { createElement as h } from "react";
import { renderToStaticMarkup } from "react-dom/server";
import { createServer } from "vite";

let vite, d, shell, awaitingMe;
before(async () => {
  vite = await createServer({ configFile: false, appType: "custom", server: { middlewareMode: true, hmr: false, ws: false }, optimizeDeps: { noDiscovery: true } });
  d = await vite.ssrLoadModule("/src/table/choiceDice.ts");
  shell = await vite.ssrLoadModule("/src/table/StageShell.tsx");
  ({ awaitingMe } = await vite.ssrLoadModule("/src/table/awaiting.ts"));
});
after(() => vite.close());

const die = (dieId, face = 0, pool = "attack") => ({ dieId, pool, face, rerolled: false });
const roll = (id = "r1", more = {}) => ({ id, kind: "attack", applied: false, dice: [die("red"), die("blue", 1), die("blue", 2)], ...more });
const dice = [
  { id: "red", name: "重击骰", color: "#c00", pool: "attack", faces: [{ damage: 1 }, { damage: 2 }] },
  { id: "blue", name: "精准骰", color: "#00c", pool: "attack", faces: [{ accuracy: 2 }, { accuracy: 3 }, { surge: 1 }] },
];
const keys = (c, r = roll()) => [...d.rerollWays(c, r)].map(([i, ways]) => [i, ways.map((o) => o.id)]);

// 服务器现在发的：同一颗骰照原样重掷、换成别的骰重掷、横置一张牌改成某一面，各是一项。
const swaps = {
  kind: "effect", purpose: "reroll", rollId: "r1", prompt: "请选择要重掷的攻击骰", options: [
    { id: "0", label: "第 1 颗，重击骰", dieIndex: 0 }, { id: "0:blue", label: "第 1 颗，重击骰，换成精准骰重掷", dieIndex: 0, dieId: "blue" },
    { id: "face:0:1:card9", label: "第 1 颗，重击骰，横置「校准器」改为重击骰 第 2 面（伤害 2）", dieIndex: 0, dieId: "red", face: 1 },
    { id: "2", label: "第 3 颗，精准骰", dieIndex: 2 }, { id: "finish", label: "结束重掷" },
  ],
};
const strip = (c) => ({ ...c, purpose: undefined, options: c.options.map(({ dieIndex: _, dieId: __, face: ___, ...o }) => o) });

test("同一颗骰有几种重掷法时归在一起，结束那一项不丢", () => {
  assert.deepEqual(keys(swaps), [[0, ["0", "0:blue", "face:0:1:card9"]], [2, ["2"]]]);
  const ask = shell.asking({ id: "c1", optionCount: 5, ...swaps }, roll(), [], { action: null }, () => "");
  assert.deepEqual(ask.others.map((o) => o.id), ["finish"]);
  const ways = ask.reroll.get(0);
  const said = ["直接重掷", "换成精准骰重掷", "横置「校准器」改成 伤害 2"];
  assert.deepEqual(d.wayList(ways, dice).map((o) => o.text), said);
  // 有字段就不看句子：服务器换了说法，按钮照旧。旧待选从句子里拆，写出来一样。
  assert.deepEqual(d.wayList(ways.map((o) => ({ ...o, label: o.face == null ? "换了说法" : "横置「校准器」，这颗改掉" })), dice).map((o) => o.text), said);
  assert.deepEqual(d.wayList(strip({ options: ways }).options, dice).map((o) => o.text), said);
  // 骰子上有两面一样，改成哪一面都一样，只摆一项；手里有两张不同的牌各摆各的。
  const same = [...ways, { ...ways[2], id: "face:0:4:card9", label: "第 1 颗，重击骰，横置「校准器」改为重击骰 第 5 面（伤害 2）", face: 4 }, { ...ways[2], id: "face:0:1:card7", label: "第 1 颗，重击骰，横置「瞄具」改为重击骰 第 2 面（伤害 2）" }];
  assert.deepEqual(d.wayList(same, [{ ...dice[0], faces: [...dice[0].faces, {}, {}, { damage: 2 }] }, dice[1]]).map((o) => o.id), ["0", "0:blue", "face:0:1:card9", "face:0:1:card7"]);
  // 开头对不上时写全句。
  const odd = [{ id: "a", label: "甲" }, { id: "b", label: "乙" }];
  assert.deepEqual(d.wayList(odd, dice).map((o) => o.text), ["甲", "乙"]);
});

test("骰子演到哪一遍：新掷的从头演，问完人接着演，切走错过的直接摆结果", () => {
  const none = { token: null, land: 0, resume: null, still: false, at: 5 };
  const first = shell.nextRun(null, { ...none, token: 1, land: 420 });
  assert.deepEqual(first, { token: 1, from: 0, land: 420, at: 5 });
  assert.equal(shell.nextRun(first, { ...none, token: 1 }), first);
  assert.equal(shell.nextRun(first, none), first);
  assert.equal(shell.nextRun(first, { ...none, token: 2 }).token, 2);
  assert.deepEqual(shell.nextRun(first, { ...none, resume: 2 }), { token: null, from: 2, land: 0, at: 5 });
  for (const more of [{ resume: 2 }, { token: 2 }, {}]) assert.equal(shell.nextRun(first, { ...none, ...more, still: true }), null);
});

test("一种重掷法的骰子点了就交；有几种的点了只是选中，几种都摆出来", () => {
  const ask = shell.asking({ id: "c1", optionCount: 5, ...swaps }, roll(), [], { action: null }, () => "");
  const none = { die: null, ways: [], pick: () => {} };
  const at = { ...none, die: 0, ways: ask.reroll.get(0) };
  const draw = (pick) => renderToStaticMarkup(h(shell.StageDice, { roll: roll(), pool: "attack", dice, rolling: null, reroll: ask.reroll, pick, sending: false, onResolve: () => {}, empty: "" }));
  assert.deepEqual([...draw(none).matchAll(/class="duel-reroll"[^>]*?(aria-pressed="\w+"|aria-label)/g)].map((m) => m[1]), ['aria-pressed="false"', "aria-label"]);
  assert.ok(draw(at).includes('aria-pressed="true"'));
  const row = (pick) => renderToStaticMarkup(h(shell.RerollRow, { dice, ask, options: ask.others, ways: pick.ways, sending: false, onResolve: () => {} })).split("<button").length - 1;
  assert.deepEqual([row(none), row(at)], [1, 4]);
});

test("只认待选指着的那次掷骰，插进来的攻击不会点到外面那次的骰子", () => {
  const outer = roll("r1"), inner = roll("r2");
  assert.equal(d.rerollWays({ ...swaps, rollId: "r2" }, outer).size, 0);
  assert.equal(d.rerollWays({ ...swaps, rollId: "r2" }, inner).size, 2);
  assert.equal(d.choiceRoll({ rollId: "r1" }, [outer, inner]).id, "r1");
  // 旧待选没写是哪次，算还没打完的那次；写了却找不到的不拿别的顶替。
  assert.equal(d.choiceRoll({}, [outer, inner, roll("r3", { applied: true })]).id, "r2");
  assert.equal(d.choiceRoll({ rollId: "r9" }, [outer, inner]), undefined);
});

test("旧待选没有字段：从“第 N 颗”认，分出来的和有字段时一样", () => {
  assert.deepEqual(keys(strip(swaps)), keys(swaps));
  const check = { kind: "interact.checkRerollDie", prompt: "请选择一颗尚未重掷的检定骰，或结束重掷", options: [{ id: "1", label: "重掷第 2 颗骰" }, { id: "finish", label: "结束重掷" }] };
  assert.deepEqual(keys(check), [[1, ["1"]]]);
  assert.equal(d.rerollWays({ kind: "surge", prompt: "剩余 1 点电", options: swaps.options }, roll()).size, 0);
  assert.equal(d.rerollWays({ kind: "effect", prompt: "请选择这颗骰的重掷方式", options: [{ id: "0", label: "自己重掷" }] }, roll()).size, 0);
});

test("选来做什么：专用待选自己说明，通用的看用途，旧的才看提示", () => {
  const one = { id: "0", label: "第 1 颗，重击骰", dieIndex: 0 };
  const use = (c) => d.diceUse({ options: [], ...c });
  assert.equal(use({ kind: "attack.reroll", prompt: "还可重掷 1 次" }), "reroll");
  assert.equal(use({ kind: "interact.checkStrainReroll", prompt: "是否承受 1 点疲劳并重掷任意数量的骰？" }), "askReroll");
  assert.equal(use({ kind: "effect", purpose: "defense", prompt: "选择要移除结果的防御骰", options: [one] }), "defense");
  // 去掉重掷过的那颗的结果：提示里有“重掷”，但不是让人重掷。
  assert.equal(use({ kind: "effect", prompt: "选择要移除结果的重掷骰", options: [one] }), null);
  assert.equal(use({ kind: "effect", prompt: "请选择要设置骰面的攻击骰" }), "setFace");
  // 掷骰前移走、换掉一颗：不是重掷，也不算改骰面。
  for (const purpose of ["removeDie", "replaceFrom", "replaceTo"]) assert.equal(d.rerollWays({ kind: "effect", purpose, options: [one] }, roll()).size, 0, purpose);
  assert.equal(use({ kind: "effect", prompt: "是否重掷一颗骰" }), "askReroll");
  const text = (choice) => awaitingMe({ you: "p1", action: { choice: { id: "c", optionCount: 1, options: [one], ...choice } } });
  assert.equal(text({ kind: "effect", purpose: "setFace", prompt: "请选择新的结果" }), "等你改骰");
  assert.equal(text({ kind: "effect", purpose: "defense", prompt: "选一颗" }), "等你选防御");
  assert.equal(text({ kind: "effect", prompt: "选择要移除结果的重掷骰" }), "等你选择");
  assert.equal(text({ kind: "effect", purpose: "replaceTo", prompt: "换成哪种骰？" }), "等你选骰子");
});

test("按钮前画哪颗骰：掷出的画现在这一面，选骰面画那一面，还没掷的只有颜色", () => {
  const face = { kind: "effect", purpose: "setFace", prompt: "请选择这颗骰的新结果", options: [{ id: "2", label: "精准骰 第 3 面（1 电）", dieId: "blue", face: 2 }, { id: "@skip", label: "跳过" }] };
  for (const c of [face, strip(face)]) {
    assert.deepEqual(c.options.map((o) => d.optionDie(c, o, dice)?.face), [2, undefined]);
    assert.deepEqual(c.options.map((o) => d.dieIndexOf(c, o)), [null, null]);
  }
  // 移骰的编号是骰池里的先后，不能拿去查已经掷出的骰子。
  const drop = { kind: "effect", prompt: "请选择要移除的攻击骰", options: [{ id: "1", label: "第 2 颗，精准骰", dieId: "blue" }] };
  for (const c of [drop, strip(drop)]) {
    assert.equal(d.dieIndexOf(c, c.options[0]), null);
    assert.equal(d.optionDie(c, c.options[0], dice), undefined);
    assert.equal(d.optionDieKind(c, c.options[0], dice).id, "blue");
  }
  const pick = { kind: "attack.dice", options: [{ id: "red", label: "重击骰", dieId: "red" }] };
  for (const c of [pick, strip(pick)]) assert.equal(d.optionDieKind(c, c.options[0], dice).id, "red");
});

test("挑好的攻击骰：问第几颗答第几颗；换了一次攻击、隔了一问、认不出第几颗的都不答", () => {
  const ask = (n, ids = ["red", "blue"]) => ({ kind: "attack.dice", prompt: `第${n}/2颗攻击骰选哪种？`, options: ids.map((id) => ({ id, label: id })) });
  const picked = { seq: 8, next: 1, dice: ["red", "blue"] };
  assert.equal(d.pickedDie(picked, ask(1), 8), "red");
  assert.equal(d.pickedDie({ ...picked, next: 2 }, ask(2), 8), "blue");
  // 同一席在另一页答了第一颗：这一页只看到第二问，不能从头拿。
  assert.equal(d.pickedDie(picked, ask(2), 8), null);
  assert.equal(d.pickedDie(picked, ask(1), 9), null);
  assert.equal(d.pickedDie(picked, ask(1, ["blue", "green"]), 8), null);
  assert.equal(d.pickedDie(picked, { ...ask(1), prompt: "选一颗攻击骰" }, 8), null);
  assert.equal(d.pickedDie(null, ask(1), 8), null);
});
