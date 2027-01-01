// 攻击确认面板摆的数据：伤害柱、命中那一行、瞄准哪一格、自己挑骰子的上限、加成的来源。写法同 weapons.test.mjs。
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
const { nextTo } = await vite.ssrLoadModule("/src/table/objects.ts");
const { aimCells, assumedText, attackIds, blockParts, canPickDie, combatant, damageBars, defenseIds, diceRule, extras, hitOdds, hitText, keptPicks, leftAfter, mean, nearestCell, percent, printedDice, reachText, removedDice, spelled, surgeHurts, uncounted, unquoted } = await vite.ssrLoadModule("/src/table/attackPlan.ts");
const { attackPackage, attackPreview, attackView } = await vite.ssrLoadModule("/src/table/attackFixture.ts");
const { Extras } = await vite.ssrLoadModule("/src/table/stageParts.tsx");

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

test("伤害柱排得下就一格一根；排不下只并打过头的，刚好击败那一根不并", () => {
  const flat = (top) => Array.from({ length: top + 1 }, (_, value) => ({ value, p: 1 / (top + 1) }));
  const last = (bars) => [bars.length, bars.at(-1).from, bars.at(-1).more];
  // 能打到 10 点以上，每个值都单独一根。
  assert.deepEqual(last(damageBars(flat(12), 5)), [13, 12, false]);
  assert.deepEqual(last(damageBars(flat(15), 5)), [16, 15, false]);
  assert.deepEqual(last(damageBars(flat(20), 5)), [16, 15, true]);
  // 目标生命很多：击败那一格仍旧自己一根，更高的才并。
  const tough = damageBars(flat(22), 18);
  assert.deepEqual(tough.slice(-2).map((b) => [b.from, b.more, b.kills]), [[18, false, true], [19, true, true]]);
  // 没有生命数据，一样照实列到排满。
  assert.deepEqual(last(damageBars(flat(12), null)), [13, 12, false]);
  assert.deepEqual(last(damageBars(flat(20), null)), [16, 15, true]);
  for (const bars of [damageBars(flat(20), 5), tough]) assert.ok(Math.abs(bars.reduce((n, b) => n + b.p, 0) - 1) < 1e-9);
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

test("服务器拒绝时只有原因，不当成“近战、没有骰子”摆出来；等着挑骰子的那份照用", () => {
  const no = { canSubmit: false, reason: "看不见", weapon: { cardId: null, type: "melee" }, attackDice: [] };
  assert.equal(spelled(no), null);
  assert.equal(spelled(null), null);
  for (const more of [{ needsDiceChoice: { count: 2, options: ["a"], limits: { a: 2 } } }, { canSubmit: true }, { attackDice: [{ dieId: "a" }] }]) assert.ok(spelled({ ...no, ...more }));
});

test("自己的骰子没挑够时服务器给的骰子是空的：先照牌面印的摆，挑够了照服务器的", () => {
  const printed = { attack: ["a"], defense: ["d", "d"] };
  const needs = { needsDiceChoice: { count: 2, options: ["a"], limits: { a: 2 } }, attackDice: [], defenseDice: [] };
  assert.deepEqual([attackIds(needs, printed), attackIds(null, printed), attackIds(needs, null)], [["a"], ["a"], []]);
  assert.deepEqual(attackIds({ attackDice: [{ dieId: "b" }] }, printed), ["b"]);
  assert.deepEqual(defenseIds(needs, printed), ["d", "d"]);
  assert.deepEqual(defenseIds(null, printed), ["d", "d"]);
  // 挑够以后，被拿掉几颗、一颗不剩都照服务器说的。
  assert.deepEqual(defenseIds({ defenseDice: [{ dieId: "d" }] }, printed), ["d"]);
  assert.deepEqual(defenseIds({ defenseDice: [] }, printed), []);
  assert.deepEqual(defenseIds(needs, null), []);
  // 能打、但开火后局面会变，服务器算不出骰池：也照印的摆。
  const unsure = { odds: null, attackDice: [], defenseDice: [] };
  assert.deepEqual([attackIds(unsure, printed), defenseIds(unsure, printed)], [["a"], ["d", "d"]]);
});

test("被拿掉的骰子：攻防分开，同一来源的并在一起，写少几颗；不知道来源就只有骰子", () => {
  const removed = { removedAttackDice: [{ dieId: "a" }], removedDefenseDice: [{ dieId: "d", source: "任务规则" }, { dieId: "d", source: "任务规则" }, { dieId: "d" }] };
  assert.deepEqual(removedDice("defense", removed).map((x) => [x.dieId, x.count, x.text, x.gone]), [["d", 2, "任务规则", true], ["d", 1, "", true]]);
  assert.deepEqual(removedDice("attack", removed).map((x) => [x.dieId, x.count, x.text]), [["a", 1, ""]]);
  // 没给这两个字段，和以前一样。
  assert.deepEqual(removedDice("attack", {}), []);
  // 预览里排在多给的骰子后面、加成前面；多给一颗又拿掉一颗，两样都写。
  const preview = { attackDice: [], defenseDice: [{ dieId: "d", source: "任务规则" }], removedDefenseDice: [{ dieId: "d", source: "任务规则" }], modifiers: [{ field: "block", amount: 1 }] };
  const items = extras("defense", preview);
  assert.deepEqual(items.map((x) => [x.text, x.gone ?? false]), [["任务规则", false], ["任务规则", true], ["+1 格挡", false]]);
  assert.equal(new Set(items.map((x) => x.key)).size, 3);

  const dice = [{ id: "d", name: "Black", nameZh: "黑骰", color: "#222222", pool: "defense", faces: [] }];
  const html = renderToStaticMarkup(createElement(Extras, { items: removedDice("defense", removed), dice }));
  const rows = html.split("<li>").slice(1);
  assert.deepEqual(rows.map((r) => r.replace(/<[^>]*>/g, "")), ["−2黑骰任务规则", "−1黑骰"]);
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
  // 规则里没有的那种不能挑。
  assert.equal(canPickDie("d", [], rule, pkg), false);
});

// 多管炮手在样例里的三种局面。asked 是没带骰子问来的那份预览，printed 是牌面印的规则。
const gunner = (id) => {
  const view = attackView("dice", "p1");
  const target = { kind: id === "k2" ? "token" : "figure", id };
  const printed = printedDice(view.figures.find((f) => f.id === "f11"), target, null, look(view));
  const ask = (attackDice) => attackPreview(view, { attackerFigureId: "f11", target, ...(attackDice ? { attackDice } : {}) });
  const rule = diceRule(ask(), printed.diceChoice);
  return { printed, ask, rule, can: (picked) => ["atk-heavy", "atk-precise"].map((id) => canPickDie(id, picked, rule, attackPackage)) };
};

test("挑骰规则是单位自己印的：照着挑，挑满才有命中率", () => {
  const { printed, ask, rule, can } = gunner("f9");
  assert.deepEqual([rule.count, rule.limits], [printed.diceChoice.count, printed.diceChoice.limits]);
  assert.deepEqual([can([]), can(["atk-heavy"]), can(["atk-heavy", "atk-precise"])], [[true, true], [true, true], [false, false]]);
  assert.equal(ask().odds, null);
  assert.ok(ask(["atk-heavy", "atk-precise"]).odds);
});

test("效果临时另给挑骰规则：听服务器的，不听牌面印的；挑到上限那种就不能点", () => {
  const { printed, ask, rule, can } = gunner("f7");
  assert.deepEqual([printed.diceChoice.count, rule.count, rule.maxPerColor], [2, 3, 2]);
  // 两颗重击以后只剩精准能点，挑不出三颗一样的。
  assert.deepEqual([can([]), can(["atk-heavy"]), can(["atk-heavy", "atk-heavy"])], [[true, true], [true, true], [false, true]]);
  assert.ok(ask(["atk-heavy", "atk-heavy", "atk-precise"]).odds);
  // 牌面上没印规则的单位，一样按服务器说的挑。
  assert.equal(diceRule(ask(), null).count, 3);
});

test("同一颜色的上限管着不同的骰子，颜色大小写不同也算一种", () => {
  const pkg = { dice: [{ id: "a", color: "#F00" }, { id: "b", color: "#f00" }, { id: "c", color: "#00f" }] };
  const rule = diceRule({ canSubmit: true, needsDiceChoice: { count: 3, options: ["a", "b", "c"], limits: { a: 2, b: 2, c: 2 }, maxPerColor: 2 } }, null);
  assert.deepEqual(["a", "b", "c"].map((id) => canPickDie(id, ["a", "b"], rule, pkg)), [false, false, true]);
});

test("效果换成固定骰子：单位印着挑骰规则也不用挑，直接摆服务器给的那几颗", () => {
  const { printed, ask, rule } = gunner("k2");
  assert.ok(printed.diceChoice);
  assert.equal(rule, null);
  assert.deepEqual(attackIds(ask(), printed), ["atk-heavy", "atk-heavy", "atk-precise"]);
  assert.ok(ask().odds);
});

test("第一份预览没回来、问不到、打不了时，先按牌面印的规则摆", () => {
  const printed = { count: 2, limits: { a: 2 } };
  assert.equal(diceRule(null, printed), printed);
  assert.equal(diceRule({ canSubmit: false, reason: "看不见" }, printed), printed);
  assert.equal(diceRule(null, null), null);
});

test("规则变紧了，挑过的只留下还合规的", () => {
  const { rule } = gunner("f7");
  assert.deepEqual(keptPicks(["atk-heavy", "atk-heavy", "atk-heavy", "atk-precise"], rule, attackPackage), ["atk-heavy", "atk-heavy", "atk-precise"]);
  assert.deepEqual(keptPicks(["atk-heavy", "atk-precise"], { count: 2, limits: { "atk-precise": 2 } }, attackPackage), ["atk-precise"]);
});

test("打满了会怎样：没负伤的英雄是负伤，其他棋子是击败，物件是摧毁", () => {
  const view = attackView("attack", "p1");
  const hero = combatant({ kind: "figure", id: "f9" }, look(view));
  // 有耐力的带上疲劳，别的单位、物件没有。
  assert.deepEqual([hero.strain, combatant({ kind: "figure", id: "f7" }, look(view)).strain, combatant({ kind: "token", id: "k2" }, look(view)).strain], [{ now: 2, max: 4 }, undefined, undefined]);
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

test("电能加伤害时才提一句，只能加距离、一点都掷不出来就不提", () => {
  const can = (label, mean = 0.5) => surgeHurts([{ cost: 1, label }], mean);
  assert.deepEqual([can("+1【伤害】"), can("+2 伤害"), can("穿透 1"), can("+1【距离】"), can("恢复 1 点伤害"), can("+1 伤害", 0)], [true, true, true, false, false, false]);
});

test("服务器的规则文字：去掉【】，没算进去的不写两遍", () => {
  assert.equal(unquoted("+1【伤害】"), "+1伤害");
  assert.equal(uncounted(["未计入可选重掷和双方可选的响应。", "巡逻兵可以重掷 1 颗骰"]), "可选重掷和双方可选的响应；巡逻兵可以重掷 1 颗骰");
  assert.equal(uncounted(["指挥官方可花费 1 威胁减少 1 个成功，概率未计入。", "可承受 1 点疲劳重掷，概率未计入。"]), "指挥官方可花费 1 威胁减少 1 个成功；可承受 1 点疲劳重掷");
});

test("开火后还要选一项的：写清由谁选、数字先按哪一项算", () => {
  const both = [{ source: "讲价", option: "+2【伤害】", seat: "p2" }, { source: "备战", option: null, seat: "p1" }];
  assert.equal(assumedText(both, "p1"), "「讲价」由对方选，先按“+2伤害”算；「备战」开火后再选，数字可能会变");
  assert.equal(assumedText(undefined, "p1"), "");
});

test("键上面那一句：隔多远、够不够得着，大防御不算在“够得着”里", () => {
  const odds = (hit, fullDodge = 0) => ({ hit, fullDodge });
  const far = (hit, dodge) => reachText({ weapon: { type: "ranged" }, distance: 4, requiredAccuracy: 4, odds: odds(hit, dodge) });
  assert.deepEqual([far(1), far(0.9, 0.1), far(0.6), far(0)], ["相距 4 格，够得着", "相距 4 格，够得着", "相距 4 格，不一定够得着", "相距 4 格，够不着"]);
  assert.equal(reachText({ weapon: { type: "ranged" }, distance: 4, requiredAccuracy: 6, odds: odds(0.5) }), "相距 4 格，要掷出距离 6，不一定够得着");
  assert.equal(reachText({ weapon: { type: "melee" }, distance: 1, requiredAccuracy: null, odds: odds(1) }), "近战");
  assert.equal(reachText({ weapon: { type: "ranged" }, distance: 4, requiredAccuracy: 4, odds: null }), "相距 4 格");
});

test("物件的固定格挡拆成自带的和挨着的守卫给的，对不上就照服务器的写", () => {
  const view = attackView("p2");
  const guard = view.figures.find((f) => f.owner === "p1" && f.x !== null && f.w === 1 && f.h === 1);
  const spot = { x: guard.x + 1, y: guard.y + 1 };
  const box = { id: "box", defId: "terminal", ...spot, faceUp: true };
  const rule = (defense) => ({ ...attackPackage, scenarios: [{ id: view.scenarioId, name: "x", mapId: "x", tokens: [{ defId: "terminal", ...spot, attackable: { health: 4, defense } }] }] });
  // 只留这一枚守卫，免得样例里别的棋子也挨着。
  const plain = { ...view.map, terrain: view.map.terrain.map((row) => ".".repeat(row.length)), edges: [] };
  const seen = { ...view, map: plain, tokens: [box], figures: [guard] };
  const at = (defense, amount, figures = [guard]) => blockParts([{ field: "block", amount, source: "目标防御" }, { field: "damage", amount: 1 }], { kind: "token", id: "box" }, { ...look({ ...seen, figures }), pkg: rule(defense) });
  const both = { block: 1, adjacentBlock: { seat: "p1", block: 1 } };
  const [own, near] = at(both, 2);
  assert.deepEqual(own, { amount: 1, text: "自带", figures: [] });
  assert.equal(near.amount, 1);
  assert.deepEqual(near.figures, [guard.id]);
  assert.match(near.text, / 挨着$/);
  // 别的加成碰巧也是 2 点，不当成目标自己的。
  assert.deepEqual(blockParts([{ field: "block", amount: 2, source: "掩护" }], { kind: "token", id: "box" }, { ...look(seen), pkg: rule(both) }), [{ amount: 2, text: "掩护", figures: [] }]);
  // 另一枚隔着阻挡边，不算挨着：只点亮真正给了格挡的那一枚。
  const other = { ...guard, id: "other", x: spot.x, y: spot.y - 1 };
  const walled = { ...seen, map: { ...plain, edges: [{ id: `h:${spot.x},${spot.y}`, kind: "blocking" }] }, figures: [guard, other] };
  assert.deepEqual(blockParts([{ field: "block", amount: 2, source: "目标防御" }], { kind: "token", id: "box" }, { ...look(walled), pkg: rule(both) })[1].figures, [guard.id]);
  // 守卫走开了，只剩自带的。
  assert.deepEqual(at(both, 1, [{ ...guard, x: guard.x - 3 }]), [own]);
  // 同一格的守卫，规则写明才算；和服务器的数对不上就不拆。
  assert.deepEqual(at(both, 2, [{ ...guard, ...spot }]), [{ amount: 2, text: "目标防御", figures: [] }]);
  assert.equal(at({ block: 1, adjacentBlock: { seat: "p1", block: 1, includeSameSpace: true } }, 2, [{ ...guard, ...spot }]).length, 2);
  assert.deepEqual(extras("defense", { ...attackPreview, removedAttackDice: [], removedDefenseDice: [], attackDice: [], defenseDice: [], modifiers: [{ field: "block", amount: 2, source: "目标防御" }] }, [own]).map((x) => x.text), ["+1 格挡，自带"]);
});

test("挨不挨着和服务器一样看：墙、关着的门、阻挡边隔开，开着的门和不可通行的边不隔", () => {
  const map = (edges = [], terrain = ["...", "..."]) => ({ width: 3, height: 2, terrain, edges });
  const [a, right, down] = [{ x: 0, y: 0 }, { x: 1, y: 0 }, { x: 1, y: 1 }];
  assert.equal(nextTo(map(), a, right, false), true);
  assert.equal(nextTo(map(), a, { x: 2, y: 0 }, false), false);
  for (const kind of ["wall", "blocking", "door"]) assert.equal(nextTo(map([{ id: "v:1,0", kind }]), a, right, false), false);
  assert.equal(nextTo(map([{ id: "v:1,0", kind: "door", open: true }]), a, right, false), true);
  assert.equal(nextTo(map([{ id: "v:1,0", kind: "impassable" }]), a, right, false), true);
  // 斜着：一边堵了还能从另一边绕，要求两边都通时就不算。
  assert.equal(nextTo(map([{ id: "v:1,0", kind: "wall" }]), a, down, false), true);
  assert.equal(nextTo(map([{ id: "v:1,0", kind: "wall" }]), a, down, true), false);
  assert.equal(nextTo(map([], [".#.", "#.."]), a, down, false), false);
});
