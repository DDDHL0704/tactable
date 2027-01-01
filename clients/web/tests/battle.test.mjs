import assert from "node:assert/strict";
import { after, before, test } from "node:test";
import { createServer } from "vite";

let vite, b;
before(async () => {
  vite = await createServer({ configFile: false, appType: "custom", server: { middlewareMode: true, hmr: false, ws: false }, optimizeDeps: { noDiscovery: true } });
  b = await vite.ssrLoadModule("/src/table/battle.ts");
});
after(() => vite.close());

const MODS = { damage: 0, surge: 0, accuracy: 0, block: 0, evade: 0, pierce: 0, surgeSpent: 0, notes: [] };
const TALLY = { damage: 4, surge: 2, accuracy: 6, block: 2, evade: 1, dodge: 0, netSurge: 1, netDamage: 2, hit: true };
const roll = (more = {}) => ({
  id: "r1", seq: 5, seat: "p1", kind: "attack", automatic: true, label: null, attackerFigureId: "a", targetFigureId: "t", targetLabel: "哨兵 1", measure: { distance: 4, los: true, ranged: true },
  dice: [{ dieId: "x", pool: "attack", face: 0, rerolled: false }, { dieId: "x", pool: "attack", face: 1, rerolled: false }], modifiers: MODS, tally: TALLY, applied: true, ...more,
});
const steps = (more = {}) => ({
  attackSources: [], modifiers: [], accuracy: { dice: 6, modifiers: 0, surge: 0, total: 6, need: 4 }, surge: { dice: 2, modifiers: 0, evaded: 1, spent: 0, left: 1 }, surgesSpent: [],
  damage: { dice: 4, modifiers: 0, surge: 0, block: 2, pierce: 0, net: 2 }, rerolls: [], target: { before: 6, after: 4, max: 8, defeated: false }, others: [], conditions: [], ...more,
});
const view = (rolls, more = {}) => ({ seq: rolls.at(-1)?.seq ?? 0, rolls, log: [], figures: [], action: null, ...more });

test("命中：写清掷出多少、要多少，没中写为什么", () => {
  assert.deepEqual(b.hitLine(roll({ steps: steps() })), { text: "掷出距离 6，要 4", hit: true, why: undefined });
  const more = steps({ accuracy: { dice: 3, modifiers: -2, surge: 2, total: 3, need: 5 }, modifiers: [{ field: "accuracy", amount: -2, source: "隐匿" }] });
  assert.deepEqual(b.hitLine(roll({ steps: more, tally: { ...TALLY, accuracy: 3, hit: false } })), { text: "掷出距离 3，隐匿 −2，电 +2，共 3，要 5", hit: false, why: "距离差 2，够不到" });
  assert.equal(b.hitLine(roll({ tally: { ...TALLY, dodge: 1, hit: false } })).why, "对方掷出大防御，完全避开");
  assert.equal(b.hitLine(roll({ missReason: "effect", tally: { ...TALLY, hit: false } })).why, "效果让这一下打空了");
  assert.equal(b.hitLine(roll({ measure: { distance: 1, los: true, ranged: false } })).text, "近战，不用比距离");
});

test("等人重掷时合计还没算出来：只写要掷出多少，不写掷出 0", () => {
  const r = roll({ applied: false, tally: { damage: 0, surge: 0, accuracy: 0, block: 0, evade: 0, dodge: 0, netSurge: 0, netDamage: 0, hit: null } });
  assert.equal(b.isCounted(r), false);
  assert.deepEqual(b.hitLine(r), { text: "要掷出距离 4", hit: null });
  assert.deepEqual(b.hitLine({ ...r, steps: steps() }), { text: "掷出距离 6，要 4", hit: null, why: undefined });
  assert.deepEqual(b.hitLine({ ...r, measure: { distance: 1, los: true, ranged: false } }), { text: "近战，不用比距离", hit: null });
});

test("重掷、花电前照服务器的预计写打不打得中、有几点；没给预计就不写，不自己算", () => {
  const r = roll({ applied: false, tally: null, steps: steps(), estimate: { ...TALLY, netDamage: 1 } });
  assert.deepEqual([b.hitLine(r).hit, b.hitLine(r).why, b.damageTerms(r).net], [true, undefined, 1]);
  assert.equal(b.outlook(r), "现在打得中，伤害 1 点");
  // 花电那一步 tally 已经有了，后面还会减的照预计写。
  assert.equal(b.damageTerms({ ...r, tally: TALLY }).net, 1);
  const miss = (more) => ({ ...r, estimate: { ...TALLY, hit: false, netDamage: 0, ...more } });
  assert.equal(b.outlook(miss({ accuracy: 2 })), "距离还差 2，现在打不中");
  assert.equal(b.outlook(miss({ dodge: 1 })), "对方掷出大防御，现在打不中");
  assert.equal(b.outlook(miss({})), "现在打不中");
  assert.deepEqual(b.damageTerms(miss({})), { terms: [], net: 0 });
  // 旧待选没有预计：距离明明不够也不断言打不中，伤害只列算式、不写得数。
  const old = { ...r, estimate: undefined, steps: steps({ accuracy: { dice: 2, modifiers: 0, surge: 0, total: 2, need: 4 } }) };
  assert.deepEqual([b.hitLine(old).hit, b.hitLine(old).why, b.outlook(old), b.damageTerms(old).net], [null, undefined, null, null]);
  // 打完了只看结果。
  assert.equal(b.outlook({ ...r, applied: true, tally: TALLY }), null);
  assert.equal(b.damageTerms({ ...r, applied: true, tally: TALLY }).net, 2);
});

test("电：掷出、抵掉、花掉、剩下", () => {
  assert.deepEqual(b.surgeLine(roll()), { text: "掷出 2，被抗电抵掉 1", left: 1, spent: [] });
  const s = steps({ surge: { dice: 2, modifiers: 1, evaded: 1, spent: 2, left: 0 }, surgesSpent: [{ label: "+1 伤害", cost: 1 }, { label: "穿透 1", cost: 1 }] });
  const line = b.surgeLine(roll({ steps: s }));
  assert.equal(line.text, "掷出 2，加成 +1，被抗电抵掉 1，花掉 2");
  assert.equal(line.spent.length, 2);
});

test("伤害算式：每一项带来源，加起来等于净伤害", () => {
  const s = steps({ modifiers: [{ field: "damage", amount: 1, source: "加固枪托" }], damage: { dice: 4, modifiers: 2, surge: 1, block: 3, pierce: 1, net: 5 } });
  const { terms, net } = b.damageTerms(roll({ steps: s }));
  assert.deepEqual(terms.map((t) => `${t.sign ?? ""}${t.n} ${t.text}`), ["4 掷出", "+1 加固枪托", "+1 加成", "+1 电", "−2 格挡 3，被穿透 1"]);
  assert.equal(terms.reduce((n, t) => n + (t.sign === "−" ? -t.n : t.n), 0), net);
  assert.deepEqual(b.damageTerms(roll({ tally: { ...TALLY, hit: false } })), { terms: [], net: 0 });
  assert.deepEqual(b.damageTerms(roll()).terms.map((t) => t.text), ["掷出和加成", "格挡"]);
  // 没有明细时，花电买的穿透要补出来，算式才对得上。
  const bought = b.damageTerms(roll({ tally: { ...TALLY, damage: 4, block: 2, netDamage: 3 } }));
  assert.deepEqual(bought.terms.map((t) => `${t.sign ?? ""}${t.n} ${t.text}`), ["4 掷出和加成", "−1 格挡 2，被穿透 1"]);
  // 格挡被减到 0 以下，不倒加伤害。
  assert.deepEqual(b.damageTerms(roll({ tally: { ...TALLY, block: -1, netDamage: 4 } })).terms.map((t) => t.text), ["掷出和加成"]);
});

test("生命：有明细按明细，没有就从开打前往下减", () => {
  assert.deepEqual(b.lifeChange(roll({ steps: steps() }), null), { before: 6, after: 4, max: 8, top: 8 });
  // 负伤换了一面：打完的上限是新一面的。
  assert.deepEqual(b.lifeChange(roll({ steps: steps() }), null, 7), { before: 6, after: 4, max: 8, top: 7 });
  assert.deepEqual(b.lifeChange(roll({ damageSuffered: 3 }), { left: 5, max: 8 }), { before: 5, after: 2, max: 8, top: 8 });
  assert.deepEqual(b.lifeChange(roll({ applied: false }), { left: 5, max: 8 }), { before: 5, after: 5, max: 8, top: 8 });
  assert.equal(b.lifeChange(roll(), null), null);
  // 旧记录没写实际扣了多少，不拿算出来的 2 点去减。
  assert.equal(b.lifeChange(roll(), { left: 5, max: 8 }), null);
});

test("结论一句话", () => {
  assert.equal(b.conclusion(roll({ applied: false }), "哨兵 1", null), null);
  assert.equal(b.conclusion(roll({ damageSuffered: 2 }), "哨兵 1", "击败"), "哨兵 1 受到 2 点伤害，被击败");
  assert.equal(b.conclusion(roll({ damageSuffered: 1 }), "哨兵 1", null), "哨兵 1 受到 1 点伤害（算出来 2）");
  // 生命不够扣：把剩多少和挨了多少都说出来，和上面伤害那行对得上。
  const last = steps({ target: { before: 1, after: 0, max: 8, defeated: true } });
  assert.equal(b.conclusion(roll({ damageSuffered: 1, steps: last }), "哨兵 1", "击败"), "哨兵 1 只剩 1 点生命，挨了 2 点，被击败");
  assert.equal(b.conclusion(roll({ damageSuffered: 1, steps: last }), "巡逻兵", "负伤"), "巡逻兵只剩 1 点生命，挨了 2 点，负伤");
  assert.equal(b.conclusion(roll({ damageSuffered: 1 }), "哨兵 1", "击败"), "哨兵 1 受到 1 点伤害（算出来 2），被击败");
  assert.equal(b.conclusion(roll({ damageSuffered: 0 }), "哨兵 1", null), "命中，目标没掉生命");
  assert.equal(b.conclusion(roll(), "哨兵 1", null), "命中，算出 2 点伤害");
  assert.equal(b.conclusion(roll({ tally: { ...TALLY, netDamage: 0 } }), "哨兵 1", null), "命中，但没打出伤害");
  assert.equal(b.conclusion(roll({ tally: { ...TALLY, accuracy: 3, hit: false } }), "哨兵 1", null), "未命中，距离差 1，够不到");
});

test("指挥舱的结论：大数写打出多少，生命不够扣也不改口；下面写目标怎么样了", () => {
  const say = (more, end = null, foe = "巡逻兵") => b.verdict(roll({ damageSuffered: 2, steps: steps(), ...more }), foe, end);
  assert.equal(b.verdict(roll({ applied: false }), "巡逻兵", null), null);
  assert.deepEqual(say({}), { big: 2, miss: false, line: "巡逻兵受到 2 点伤害" });
  assert.equal(say({}, null, "哨兵 1").line, "哨兵 1 受到 2 点伤害");
  const last = steps({ target: { before: 1, after: 0, max: 8, defeated: true } });
  assert.deepEqual(say({ damageSuffered: 1, steps: last }, "负伤"), { big: 2, miss: false, line: "巡逻兵倒下，翻到负伤面" });
  assert.deepEqual(["击败", "退出", "摧毁"].map((end) => say({ damageSuffered: 1, steps: last }, end).line), ["巡逻兵被击败", "巡逻兵倒下，退出任务", "巡逻兵被摧毁"]);
  // 旧记录没有明细：没写原来几点，倒下了就当是不够扣。
  assert.deepEqual(say({ damageSuffered: 1, steps: undefined }, "击败"), { big: 2, miss: false, line: "巡逻兵被击败" });
  assert.deepEqual(say({ damageSuffered: undefined, steps: undefined }), { big: 2, miss: false, line: "巡逻兵受到 2 点伤害" });
  assert.deepEqual(say({ steps: undefined, tally: { ...TALLY, accuracy: 3, hit: false } }), { big: "没打中", miss: true, line: "距离差 1，够不到" });
});

test("指挥舱的结论：效果减掉、免掉的写减完的数，说清减了几点；挡光的和没打出来的分开写", () => {
  const say = (more, end = null) => b.verdict(roll({ steps: steps(), ...more }), "巡逻兵", end);
  assert.deepEqual(say({ damageSuffered: 1 }), { big: 1, miss: false, line: "效果减掉 1 点，巡逻兵受到 1 点伤害" });
  assert.deepEqual(say({ damageSuffered: 0 }), { big: 0, miss: false, line: "2 点伤害被效果免掉了" });
  assert.equal(say({ damageSuffered: 0, attackDetails: ["主目标的 2 点攻击伤害改为 0。"] }).line, "2 点伤害被效果免掉了");
  assert.deepEqual(say({ damageSuffered: 0, attackDetails: ["主目标的 2 点攻击伤害改为疲劳。"] }), { big: 0, miss: false, line: "2 点伤害改成了疲劳" });
  assert.deepEqual(say({ damageSuffered: 0, tally: { ...TALLY, netDamage: 0 } }), { big: 0, miss: false, line: "打中了，伤害全被挡住" });
  assert.equal(say({ damageSuffered: 0, steps: undefined, tally: { ...TALLY, damage: 0, block: 0, netDamage: 0 } }).line, "打中了，没打出伤害");
});

test("负伤要写后果，击败、退出不用", () => {
  assert.equal(b.fateNote("负伤"), "换成负伤面，再被击败就退出任务");
  assert.deepEqual(["击败", "退出", "摧毁", null].map(b.fateNote), [null, null, null, null]);
});

test("打倒了没有，认结算那一步的日志，不认同一步里别人的", () => {
  const v = view([roll()], { log: [{ seq: 5, text: "别人 负伤" }, { seq: 7, text: "掷骰，命中 主目标实际受到 2 点伤害。" }, { seq: 7, text: "哨兵 1 负伤" }] });
  assert.equal(b.fallOf(roll(), v), "负伤");
  assert.equal(b.fallOf(roll({ targetLabel: "哨兵 2" }), v), null);
});

test("打倒了没有，骰卡上写着就照骰卡，不认名字相同的别人", () => {
  const outcome = (targetOutcome, more) => roll({ steps: steps({ targetOutcome }), ...more });
  const none = view([], { log: [] });
  assert.deepEqual(["wounded", "withdrawn", "defeated"].map((x) => b.fallOf(outcome(x), none)), ["负伤", "退出", "击败"]);
  assert.equal(b.fallOf(outcome("defeated", { targetFigureId: null, target: { kind: "door", id: "d1" } }), none), "摧毁");
  // 同一步里连打两个同名的：第一次打倒了，第二次没有；放在一旁的也没有值。
  const log = [
    { seq: 7, text: "哨兵 1 负伤" }, { seq: 7, text: "甲 攻击 哨兵 1，命中。主目标实际受到 2 点伤害。", kind: "attack.result", rollId: "r1" },
    { seq: 7, text: "甲 攻击 哨兵 1，命中。主目标实际受到 2 点伤害。", kind: "attack.result", rollId: "r2" },
  ];
  assert.equal(b.fallOf(outcome("wounded"), view([], { log })), "负伤");
  assert.equal(b.fallOf(roll({ id: "r2", steps: steps() }), view([], { log })), null);
  // 旧记录没标的，不去认别的攻击标过的结论。
  assert.equal(b.fallOf(roll({ id: "r0" }), view([], { log })), null);
});

test("该摆哪一次：打完没看过的、停着等人选的；中断的旧记录不摆", () => {
  const none = new Set();
  const open = roll({ applied: false });
  assert.equal(b.currentBattle(view([roll()]), none)?.id, "r1");
  assert.equal(b.currentBattle(view([roll()]), new Set(["r1"])), null);
  assert.equal(b.currentBattle(view([open]), none), null);
  assert.equal(b.currentBattle(view([open], { action: { choice: { optionCount: 2 } } }), none)?.id, "r1");
  assert.equal(b.currentBattle(view([roll({ automatic: undefined })]), none), null);
});

test("看过没有：新的一次来了，之前打完的不再排队；被插进来打断的那次还要看", () => {
  const first = roll();
  const second = roll({ id: "r2", seq: 6 });
  assert.deepEqual([...b.trackSeen(new Set(), view([first]), view([first, second]))], ["r1"]);
  // 外面那次没打完时插进来一次，两次在同一步里都打完：先看里面的，再看外面的。
  const seen = b.trackSeen(new Set(), view([roll({ applied: false })]), view([first, second]));
  assert.deepEqual([...seen], []);
  assert.equal(b.currentBattle(view([first, second]), seen).id, "r2");
  assert.equal(b.currentBattle(view([first, second]), new Set(["r2"])).id, "r1");
  // 撤销后又没打完：重新算没看过。
  assert.deepEqual([...b.trackSeen(new Set(["r1"]), view([first]), view([roll({ applied: false })]))], []);
});

test("断线期间打完的不补弹，断线前正看着的那次留着", () => {
  const before = view([roll({ applied: false })], { seq: 5 });
  const after = view([roll(), roll({ id: "r2", seq: 9 })], { seq: 9 });
  assert.deepEqual([...b.trackSeen(new Set(), before, after)], ["r2"]);
});
