import assert from "node:assert/strict";
import { after, before, test } from "node:test";
import { createElement } from "react";
import { renderToStaticMarkup } from "react-dom/server";
import { createServer } from "vite";

let vite, c, b;
before(async () => {
  vite = await createServer({ configFile: false, appType: "custom", server: { middlewareMode: true, hmr: false, ws: false }, optimizeDeps: { noDiscovery: true } });
  c = await vite.ssrLoadModule("/src/table/checkPlan.ts");
  b = await vite.ssrLoadModule("/src/table/battle.ts");
});
after(() => vite.close());

const t = (more = {}) => ({ ruleId: "x", required: 3, rolled: 2, total: 2, retained: 2, passed: false, priorRetained: 0, ...more });
const roll = (testing, more = {}) => ({ id: "r1", seq: 5, seat: "p2", kind: "test", label: "strength", attackerFigureId: "a", targetFigureId: null, dice: [], tally: null, applied: true, test: testing, ...more });
const said = (x) => c.checkTerms(x).map((s) => `${s.sign ?? ""}${s.n} ${s.text}`);
const sum = (x) => c.checkTerms(x).reduce((n, s) => n + (s.sign === "−" ? -s.n : s.n), 0);

test("成功数的算式每项写明来历，加起来等于总数", () => {
  const cases = [
    [t(), ["2 掷出"]],
    [t({ penalty: 1, priorRetained: 1, successModifier: 1, total: 3 }), ["2 掷出", "−1 被扣掉", "+1 上次留下", "+1 加成"]],
    [t({ rolled: 0, automaticSuccesses: 1, total: 1 }), ["1 固定成功"]],
    [t({ rolled: 0, automaticSuccesses: 0, total: 0 }), ["0 固定成功"]],
    // 扣分扣到零为止，不倒扣上次留下的。
    [t({ rolled: 1, penalty: 2, priorRetained: 1, total: 1 }), ["1 掷出", "−1 要扣 2，扣完为止", "+1 上次留下"]],
    [t({ rolled: 1, successModifier: -3, total: 0 }), ["1 掷出", "−1 效果扣掉"]],
    // 旧记录没分开给，多出来的算上次留下的。
    [{ ruleId: "x", required: 3, rolled: 1, total: 3, retained: 0, passed: true }, ["1 掷出", "+2 上次留下"]],
  ];
  for (const [testing, lines] of cases) {
    assert.deepEqual(said(testing), lines);
    assert.equal(sum(testing), testing.total);
  }
});

test("结论和留到下次的成功", () => {
  assert.equal(c.checkConclusion(roll(t())), "没过，还差 1 个成功");
  assert.equal(c.checkConclusion(roll(t({ total: 3, passed: true }))), "检定通过");
  assert.equal(c.checkConclusion(roll(t(), { applied: false })), null);
  assert.equal(c.keptText(t()), "2 个成功留着，下次接着算");
  assert.equal(c.keptText(t({ retained: 0 })), "这些成功不留到下次");
  assert.equal(c.keptText(t({ total: 0, retained: 0 })), null);
  assert.equal(c.keptText(t({ passed: true })), null);
});

test("后果取战报里紧跟着这次检定的几条，不串到别的步子和下一次检定", () => {
  const line = (seq, text, more = {}) => ({ seq, batchId: `b${seq}`, at: "2026-12-28T00:00:00Z", seat: "p2", text, undone: false, ...more });
  const passed = roll(t({ rolled: 3, total: 3, retained: 0, passed: true }));
  const log = [line(4, "巡逻兵 1 检定「力量」掷出 3 点，累计 3/3，成功"), line(4, "别的门开了"), line(5, "巡逻兵 1 检定「力量」掷出 3 点，累计 3/3，成功"), line(5, "打开闸门"), line(6, "结束激活")];
  assert.deepEqual(c.checkResults(passed, { log }), ["打开闸门"]);
  // 单枚的单位不带编号，名字后面也就没有空格。
  assert.deepEqual(c.checkResults(passed, { log: [log[2], line(5, "突击兵与 闸门 互动"), line(5, "打开闸门")] }), ["打开闸门"]);
  // 重掷过的检定，结算比掷骰晚几步。
  assert.deepEqual(c.checkResults(passed, { log: log.map((l) => (l.seq >= 5 ? { ...l, seq: l.seq + 2 } : l)) }), ["打开闸门"]);
  // 效果检定的措辞；同一步里后面那次检定不算进来。
  const forced = [line(5, "「力量」检定取得 0 点，所需 1 点。"), line(5, "重装兵 1 受到 2 点伤害"), line(5, "「力量」检定取得 1 点，所需 1 点。"), line(5, "突击兵 1 获得专注")];
  const one = (total, id) => roll(t({ required: 1, rolled: total, total, retained: 0, passed: total >= 1 }), { id });
  assert.deepEqual(c.checkResults(one(0, "x"), { log: forced }), ["重装兵 1 受到 2 点伤害"]);
  assert.deepEqual(c.checkResults(one(1, "y"), { log: forced }), ["突击兵 1 获得专注"]);
  // 触发剧情的只写哪一段，后面的变化由剧情自己说。
  assert.deepEqual(c.checkResults(passed, { log: [log[2], line(5, "打开北门"), line(5, "门的状态满足条件，触发剧情「北门开启」。"), line(5, "放置信标")] }), ["打开北门", "触发剧情「北门开启」"]);
  // 有谁倒下的提到最前面，别的照原来的先后。
  assert.deepEqual(c.checkResults(passed, { log: [log[2], line(5, "打开北门"), line(5, "放置信标"), line(5, "重装兵 1 被击败")] }), ["重装兵 1 被击败", "打开北门", "放置信标"]);
  // 没结算完、战报里找不到的不写。
  const many = [log[2], ...["甲", "乙", "丙", "丁", "戊", "己"].map((x) => line(5, `${x}门打开`))];
  assert.deepEqual(c.checkResults(passed, { log: many }), many.slice(1).map((l) => l.text));
  assert.deepEqual(c.checkResults({ ...passed, applied: false }, { log }), []);
  assert.deepEqual(c.checkResults(passed, { log: [] }), []);
});

test("后果按骰卡编号对，同名同点数的两次检定各归各的", () => {
  const line = (text, more = {}) => ({ seq: 5, batchId: "b5", at: "2026-12-28T00:00:00Z", seat: "p2", text, undone: false, ...more });
  const done = (rollId) => line("巡逻兵 1 检定「力量」掷出 3 点，累计 3/3，成功", { kind: "check.result", rollId });
  const passed = (id) => roll(t({ rolled: 3, total: 3, retained: 0, passed: true }), { id });
  const log = [done("a"), line("打开闸门"), done("b"), line("门的状态满足条件，触发剧情「北门开启」。", { kind: "story.trigger" }), line("放置信标")];
  assert.deepEqual(c.checkResults(passed("a"), { log }), ["打开闸门"]);
  assert.deepEqual(c.checkResults(passed("b"), { log }), ["触发剧情「北门开启」"]);
  // 标着别的骰卡，点数一样也不认。
  assert.deepEqual(c.checkResults(passed("c"), { log }), []);
  // 撤销过的不算。
  assert.deepEqual(c.checkResults(passed("a"), { log: log.map((l) => ({ ...l, undone: true })) }), []);
});

test("互动选项去掉属性后缀，柱子补齐空档", () => {
  assert.equal(c.deedOf({ label: "撬开闸门（力量检定）" }), "撬开闸门");
  assert.equal(c.deedOf({ label: "撬开闸门，1 移动点（力量）", actionLabel: "撬开闸门" }), "撬开闸门");
  assert.equal(c.deedOf({ label: "打开货柜（可能检定：力量）" }), "打开货柜");
  assert.equal(c.deedOf({ label: "互动：终端（近）" }), "终端（近）");
  const bars = c.successBars([{ value: 1, p: 0.5 }, { value: 9, p: 0.5 }], 2);
  assert.equal(bars.length, 8);
  assert.deepEqual(bars.map((x) => x.p), [0, 0.5, 0, 0, 0, 0, 0, 0.5]);
  assert.deepEqual(bars.filter((x) => x.pass).map((x) => x.from), [2, 3, 4, 5, 6, 7]);
  assert.equal(bars[7].more, true);
});

test("标记还盖着：可能的几项都列出来、写各有几成，不给选，提交也不带", async () => {
  const { checkPreview, checkView } = await vite.ssrLoadModule("/src/table/checkFixture.ts");
  const { attackPackage: pkg } = await vite.ssrLoadModule("/src/table/attackFixture.ts");
  const { CheckConfirm } = await vite.ssrLoadModule("/src/table/CheckConfirm.tsx");
  const view = checkView(undefined, "p2");
  const look = { view, pkg, units: new Map(pkg.units.map((u) => [u.id, u])), tokenDefs: new Map(pkg.tokens.map((x) => [x.id, x])), doors: [] };
  const panel = (id) => {
    const target = { kind: "token", id };
    const first = checkPreview(view, { figureId: "f9", target });
    const html = renderToStaticMarkup(createElement(CheckConfirm, { look, figureId: "f9", target, targetName: null, first, queryPreview: async () => null, error: null, onCheck: async () => true, onBack: () => {} }));
    return { first, html, rows: html.split('class="duel-row"').slice(1).map((r) => r.slice(1).replace(/<[^>]*(>|$)/g, "")) };
  };
  const hidden = panel("k3");
  assert.equal(c.possibleChecks(hidden.first).length, 2);
  assert.equal(c.answerOf(hidden.first, hidden.first.options[0]), null);
  assert.equal(hidden.html.includes("aria-pressed"), false);
  assert.ok(hidden.html.includes("由正面决定"));
  assert.match(hidden.rows[0], /^力量.*要 2 个成功.*11%$/);
  assert.match(hidden.rows[1], /^洞察.*要 1 个成功.*56%$/);
  // 自己能挑做法的照旧是按钮，提交带上选中的那一项。
  const open = panel("k2");
  assert.deepEqual(c.possibleChecks(open.first), []);
  assert.deepEqual(c.answerOf(open.first, open.first.options[1]), { viewOrder: view.seq, label: open.first.options[1].label, optionId: "1", optionIds: ["0", "1"] });
  assert.equal(open.html.split("aria-pressed").length - 1, 2);
  assert.equal(open.html.includes("由正面决定"), false);
});

test("同一步来了几次检定，按先后一次次看；停下来等人选的按待选点名的那次", () => {
  const first = roll(t(), { id: "a" });
  const second = roll(t(), { id: "b" });
  const view = { rolls: [first, second], action: null, seq: 5 };
  const seen = b.trackSeen(new Set(), { rolls: [], seq: 4 }, view);
  assert.equal(b.currentBattle(view, seen).id, "a");
  assert.equal(b.currentBattle(view, new Set(["a"])).id, "b");
  assert.equal(b.currentBattle(view, new Set(["a", "b"])), null);
  const open = [roll(t(), { id: "a", applied: false }), roll(t(), { id: "b", applied: false })];
  assert.equal(b.currentBattle({ rolls: open, action: { choice: { rollId: "a" } } }, new Set()).id, "a");
  assert.equal(b.currentBattle({ rolls: open, action: { choice: {} } }, new Set()).id, "b");
  // 检定前问花不花威胁：编号有了、骰子还没掷，不能摆成外面没打完的那次。
  assert.equal(b.currentBattle({ rolls: open, action: { choice: { rollId: "c" } } }, new Set()), null);
});

test("挑好的做法只对同一批候选代答，对不上就留给玩家点", () => {
  const options = [{ id: "0", label: "接入终端" }, { id: "1", label: "接入终端" }];
  const choice = { kind: "interact.choose", optionCount: 2, options };
  const preview = { viewOrder: 40, canSubmit: true, notes: [], options: [{ label: "接入终端", optionId: "0" }, { label: "接入终端", optionId: "1" }] };
  const deed = c.answerOf(preview, preview.options[1]);
  const sent = c.sentDeed(deed, { viewOrder: 40, seq: 7 });
  // 两项文字一样也认得出挑的是第二项。
  assert.equal(c.deedAnswer(sent, choice, 8), "1");
  // 提交时桌面已经变了，编号作废。
  assert.equal(c.sentDeed(deed, { viewOrder: 41, seq: 8 }), null);
  // 先问了别的，或者中间又走了一步。
  assert.equal(c.deedAnswer(sent, { ...choice, kind: "effect" }, 8), null);
  assert.equal(c.deedAnswer(sent, choice, 9), null);
  // 候选少了、多了、换了先后。
  assert.equal(c.deedAnswer(sent, { ...choice, options: options.slice(0, 1) }, 8), null);
  assert.equal(c.deedAnswer(sent, { ...choice, options: [...options, { id: "2", label: "拆掉终端" }] }, 8), null);
  assert.equal(c.deedAnswer(sent, { ...choice, options: [options[1], options[0]] }, 8), null);
});

test("旧服务器的预览没有编号：照旧按文字对，重名的不猜", () => {
  const preview = { viewOrder: 40, canSubmit: true, notes: [], options: [{ label: "接入终端" }, { label: "拆掉终端" }] };
  const sent = c.sentDeed(c.answerOf(preview, preview.options[1]), { viewOrder: 41, seq: 7 });
  const ask = (labels) => ({ kind: "interact.choose", optionCount: labels.length, options: labels.map((label, i) => ({ id: String(i), label })) });
  assert.equal(c.deedAnswer(sent, ask(["接入终端", "拆掉终端"]), 8), "1");
  assert.equal(c.deedAnswer(sent, ask(["拆掉终端", "拆掉终端"]), 8), null);
  assert.equal(c.deedAnswer(sent, ask(["接入终端"]), 8), null);
});
