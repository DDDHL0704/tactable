// 攻击确认面板摆的数据：伤害柱、命中那一行、瞄准哪一格、自己挑骰子的上限、加成的来源。写法同 weapons.test.mjs。
import { after, test } from "node:test";
import assert from "node:assert/strict";
import { fileURLToPath } from "node:url";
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
const { aimCells, canPickDie, combatant, damageBars, extras, hitOdds, hitText, leftAfter, mean, nearestCell, percent, printedDice, uncounted, unquoted } = await vite.ssrLoadModule("/src/table/attackPlan.ts");
const { attackPackage, attackPreview, attackView } = await vite.ssrLoadModule("/src/table/attackFixture.ts");

const look = (view) => ({ view, pkg: attackPackage, units: new Map(attackPackage.units.map((u) => [u.id, u])), tokenDefs: new Map(attackPackage.tokens.map((t) => [t.id, t])), doors: [] });

test("百分数不把差一点写成一定", () => {
  assert.deepEqual([0, 0.002, 0.014, 0.5, 0.997, 1].map(percent), ["0%", "不到 1%", "1%", "50%", "99%", "100%"]);
  assert.deepEqual([0, 0.4, 0.999, 1].map(hitOdds), ["打不中", "40%", "99%", "必中"]);
  assert.deepEqual([mean(2), mean(1.62), mean(0)], ["2", "1.6", "0"]);
});

test("伤害柱从 0 起一格一根，够打倒的标出来", () => {
  const bars = damageBars([{ value: 1, p: 0.25 }, { value: 3, p: 0.75 }], 3);
  assert.deepEqual(bars.map((b) => [b.from, b.p, b.kills]), [[0, 0, false], [1, 0.25, false], [2, 0, false], [3, 0.75, true]]);
  // 目标没有生命数据、或者已经打满，就不标。
  assert.ok(damageBars([{ value: 3, p: 1 }], null).every((b) => !b.kills));
  assert.ok(damageBars([{ value: 3, p: 1 }], 0).every((b) => !b.kills));
});

test("伤害太多档时最高的几档并成一根，概率不丢", () => {
  const bars = damageBars(Array.from({ length: 14 }, (_, value) => ({ value, p: 1 / 14 })), 5, 10);
  assert.equal(bars.length, 10);
  assert.deepEqual([bars[9].from, bars[9].more, bars[8].more], [9, true, false]);
  assert.ok(Math.abs(bars.reduce((n, b) => n + b.p, 0) - 1) < 1e-9);
});

test("打过头不算成负生命", () => {
  assert.equal(leftAfter([{ value: 0, p: 0.5 }, { value: 9, p: 0.5 }], 3), 1.5);
});

test("命中那一行：远程写距离，近战不写，门槛提高时两个都写", () => {
  const odds = { accuracyMean: 5.2 };
  const ranged = { weapon: { type: "ranged" }, distance: 3, requiredAccuracy: 3 };
  assert.equal(hitText({ ...ranged, odds }), "相距 3 格，平均掷出距离 5.2");
  assert.equal(hitText({ ...ranged, requiredAccuracy: 5, odds }), "相距 3 格，要掷出距离 5，平均掷出 5.2");
  assert.equal(hitText({ ...ranged, odds: null }), "相距 3 格");
  assert.equal(hitText({ weapon: { type: "melee" }, distance: 1, requiredAccuracy: null, odds }), "近战，不用比距离");
  assert.equal(hitText({ weapon: { type: "melee" }, distance: 1, requiredAccuracy: 1, odds }), "近战，要掷出距离 1，平均掷出 5.2");
});

test("骰子和加成写来源，攻防两边分开；自带的骰子不列", () => {
  const preview = {
    attackDice: [{ dieId: "a" }, { dieId: "b", source: "专注" }, { dieId: "b", source: "专注" }],
    defenseDice: [{ dieId: "d", source: "掩护" }],
    modifiers: [{ field: "damage", amount: 1, source: "枪托" }, { field: "accuracy", amount: -2, source: "隐匿" }, { field: "pierce", amount: 2 }, { field: "block", amount: 1, source: "任务规则" }, { field: "surge", amount: 0 }],
  };
  assert.deepEqual(extras("attack", preview).map((x) => [x.dieId, x.count, x.text]), [["b", 2, "专注"], [undefined, 1, "+1 伤害，枪托"], [undefined, 1, "−2 距离，隐匿"], [undefined, 1, "穿透 2"]]);
  assert.deepEqual(extras("defense", preview).map((x) => x.text), ["掩护", "+1 格挡，任务规则"]);
});

test("大型目标默认瞄准看得见的最近一格，一样近时用点中的", () => {
  const cells = [{ x: 4, y: 4 }, { x: 5, y: 4 }, { x: 4, y: 5 }, { x: 5, y: 5 }];
  const measured = new Map([["4,4", { distance: 5, los: true }], ["5,4", { distance: 4, los: false }], ["4,5", { distance: 5, los: true }], ["5,5", { distance: 6, los: true }]]);
  assert.deepEqual(nearestCell(cells, measured, { x: 5, y: 5 }), { x: 4, y: 4 });
  assert.deepEqual(nearestCell(cells, measured, { x: 4, y: 5 }), { x: 4, y: 5 });
  // 还没量出来，先按点中的。
  assert.deepEqual(nearestCell(cells, new Map(), { x: 5, y: 5 }), { x: 5, y: 5 });
});

test("只有占多格的目标才要选瞄准哪一格", () => {
  const view = attackView("attack", "p2");
  assert.equal(aimCells({ kind: "figure", id: "f12" }, view).length, 4);
  assert.equal(aimCells({ kind: "figure", id: "f4" }, view).length, 0);
  assert.equal(aimCells({ kind: "door", id: "v:10,4" }, view).length, 0);
});

test("自己挑骰子：总数、每种、同一颜色的上限都不能超", () => {
  const pkg = { dice: [{ id: "a", color: "#F00" }, { id: "b", color: "#f00" }, { id: "c", color: "#00f" }] };
  const rule = { count: 3, limits: { a: 2, b: 2, c: 1 }, maxPerColor: 2 };
  assert.equal(canPickDie("b", ["a"], rule, pkg), true);
  assert.equal(canPickDie("b", ["a", "a"], rule, pkg), false);
  assert.equal(canPickDie("c", ["c"], rule, pkg), false);
  assert.equal(canPickDie("c", ["a", "a"], rule, pkg), true);
  assert.equal(canPickDie("a", ["a", "b", "c"], rule, pkg), false);
});

test("打满了会怎样：没负伤的英雄是负伤，其他棋子是击败，物件是摧毁", () => {
  const view = attackView("attack", "p1");
  const hero = combatant({ kind: "figure", id: "f9" }, look(view));
  assert.deepEqual([hero.end, hero.left, hero.max], ["负伤", 6, 10]);
  assert.equal(combatant({ kind: "figure", id: "f7" }, look(view)).end, "击败");
  assert.deepEqual([combatant({ kind: "token", id: "k2" }, look(view)).end, combatant({ kind: "token", id: "k2" }, look(view)).left], ["摧毁", 3]);
  // 目标不在了，面板跟着收起。
  assert.equal(combatant({ kind: "figure", id: "没有" }, look(view)), null);
});

test("手动掷骰用选中那件武器的骰子，没选就用第一件", () => {
  const view = attackView("attack", "p2");
  const hero = view.figures.find((f) => f.id === "f9");
  const foe = { kind: "figure", id: "f4" };
  assert.deepEqual(printedDice(hero, foe, "w2", look(view)), { weaponCardId: "w2", type: "melee", diceChoice: null, attack: ["atk-heavy", "atk-heavy"], defense: ["def-armor"] });
  assert.equal(printedDice(hero, foe, null, look(view)).weaponCardId, "w1");
  assert.deepEqual(printedDice(hero, { kind: "door", id: "v:10,4" }, null, look(view)).defense, []);
});

test("样例里每个能打的目标都有预览", () => {
  for (const seat of ["p1", "p2"]) {
    const view = attackView("attack", seat);
    const option = view.action.available[0];
    for (const id of option.targetIds) assert.ok(attackPreview(view, { attackerFigureId: view.action.figureId, target: { kind: "figure", id } }).odds, `${seat} ${id}`);
  }
});

test("服务器的规则文字：去掉【】，没算进去的不写两遍", () => {
  assert.equal(unquoted("+1【伤害】"), "+1伤害");
  assert.equal(uncounted(["未计入可选重掷和双方可选的响应。", "巡逻兵可以重掷 1 颗骰"]), "可选重掷和双方可选的响应；巡逻兵可以重掷 1 颗骰");
  assert.equal(uncounted(["指挥官方可花费 1 威胁减少 1 个成功，概率未计入。", "可承受 1 点疲劳重掷，概率未计入。"]), "指挥官方可花费 1 威胁减少 1 个成功；可承受 1 点疲劳重掷");
});
