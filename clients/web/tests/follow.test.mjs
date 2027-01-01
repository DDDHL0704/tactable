// 对方连着走几步时，桌面一步一步放：先后、停多久、什么时候直接到最新。写法同 moments.test.mjs。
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
const { beatOf, Follower } = await vite.ssrLoadModule("/src/table/follow.ts");
const { foeTurn, foeView } = await vite.ssrLoadModule("/src/table/foeFixture.ts");
const { beatLines, actorOf, lastLine } = await vite.ssrLoadModule("/src/table/FoeBeat.tsx");
const { attackPackage } = await vite.ssrLoadModule("/src/table/attackFixture.ts");
const units = new Map(attackPackage.units.map((u) => [u.id, u]));

/** 一场对方连走几步，时间自己拨。 */
function table(t, you = "p2") {
  t.mock.timers.enable({ apis: ["setTimeout"] });
  let at = 1000;
  const first = foeView(you);
  const f = new Follower(first, () => {}, () => at);
  return { f, first, steps: foeTurn(first), wait: (ms) => { for (let i = 0; i < ms; i += 10) { at += 10; t.mock.timers.tick(10); } } };
}
/** 我自己做了一步。 */
const mine = (v) => ({ ...v, seq: v.seq + 1, log: [...v.log, { seq: v.seq + 1, batchId: "me", at: "2026-01-01T00:00:00Z", seat: v.you, text: "游击手 1 移动", undone: false }] });

test("对方一口气来几步：第一步马上放，后面每步看清了再放", (t) => {
  const { f, steps, wait } = table(t);
  steps.forEach((s) => f.push(s));
  assert.equal(f.view.seq, steps[0].seq);
  // 走路、开门、用能力、攻击、再走：最后一步只是结束激活，不算在“还有几步”里。
  assert.equal(f.left, 4);
  assert.equal(f.live, steps.at(-1));
  wait(f.beat.ms - 20);
  assert.equal(f.view.seq, steps[0].seq);
  wait(40);
  assert.equal(f.view.seq, steps[1].seq);
  wait(12000);
  assert.equal(f.view.seq, steps.at(-1).seq);
  assert.equal(f.behind, false);
  // 结束激活不顶掉正在说的那一步。
  assert.match(f.beat.step.summary[0], /突击兵 2 移动/);
});

test("隔一阵才来的下一步不用等", (t) => {
  const { f, steps, wait } = table(t);
  f.push(steps[0]);
  wait(5000);
  f.push(steps[1]);
  assert.equal(f.view, steps[1]);
});

test("正在看打完的结果时停着，看完接着放", (t) => {
  const { f, steps, wait } = table(t);
  steps.slice(0, 4).forEach((s) => f.push(s));
  f.skip();
  f.hold("stage", true);
  f.push(steps[4]);
  wait(5000);
  assert.equal(f.view.seq, steps[3].seq);
  f.hold("stage", false);
  wait(800);
  assert.equal(f.view.seq, steps[3].seq);
  wait(400);
  assert.equal(f.view.seq, steps[4].seq);
});

test("跳过、自己动手、撤销、断线补上来的，直接到最新", (t) => {
  const { f, steps } = table(t);
  steps.forEach((s) => f.push(s));
  f.skip();
  assert.equal(f.view, steps.at(-1));
  assert.equal(f.left, 0);

  const b = new Follower(steps[0], () => {}, () => 0);
  b.push(steps[1]);
  b.push(steps[2]);
  const after = mine(steps[2]);
  b.push(after);
  assert.equal(b.view, after);
  assert.equal(b.beat, null);

  const c = new Follower(steps[0], () => {}, () => 0);
  c.push(steps[3]);
  assert.equal(c.view, steps[3]);

  const d = new Follower(steps[0], () => {}, () => 0);
  d.push(steps[1]);
  d.push(steps[2]);
  const back = { ...steps[1], seq: steps[2].seq + 1, log: [...steps[2].log.map((l) => (l.seq === steps[2].seq ? { ...l, undone: true } : l)), { seq: steps[2].seq + 1, at: "2026-01-01T00:00:00Z", seat: "p1", text: "撤销第 6 步", undone: false }] };
  d.push(back);
  assert.equal(d.view, back);
  [f, b, c, d].forEach((x) => x.stop());
});

test("聊天和在线状态不跟着排队，同一步的更新跟着那一步", (t) => {
  const { f, steps } = table(t);
  f.push(steps[0]);
  f.push(steps[1]);
  const said = { ...steps[1], chat: [{ at: "2026-01-01T00:00:00Z", seat: "p1", nickname: "朋友", text: "等我一下" }] };
  f.push(said);
  assert.equal(f.view.seq, steps[0].seq);
  assert.equal(f.view.chat.length, 1);
  assert.equal(f.left, 1);
  f.stop();
});

test("旁观的、自己走的不算对方一步；地图上看走过的两头和开的门", () => {
  const first = foeView("p2");
  const steps = foeTurn(first);
  assert.equal(beatOf(first, steps[0], null), null);
  assert.equal(beatOf(first, mine(first), "p2"), null);
  assert.deepEqual(beatOf(first, steps[0], "p2").cells, [{ x: 5, y: 3 }, { x: 5, y: 5 }]);
  assert.deepEqual(beatOf(steps[0], steps[1], "p2").cells, [{ x: 5, y: 6 }]);
  // 攻击有过程面板慢慢演，不另外占时间。
  assert.equal(beatOf(steps[2], steps[3], "p2").ms, 0);
});

test("触发了剧情的一步，播报只说引出它的那一句", () => {
  const first = foeView("p1", "story");
  const steps = foeTurn(first, "story");
  const { step } = beatOf(steps[0], steps[1], "p1");
  assert.ok(step.summary.length > 3);
  assert.deepEqual(beatLines(step, { view: steps[1], units }), ["巡逻兵 打开门"]);
});

test("一步里有谁倒下、什么被毁，提到最前面；只留一句时也先说它", () => {
  const view = foeView("p1");
  const step = (...rows) => ({ key: "s", at: 0, seat: "p2", lines: rows, from: rows, summary: rows.map((r) => r.text), folded: false, undone: false });
  const row = (text, kind) => ({ seq: 9, at: "2026-12-31T00:00:00Z", seat: "p2", text, undone: false, ...(kind && { changes: [{ kind }] }) });
  const hit = step(row("巡逻兵攻击终端"), row("巡逻兵获得专注"), row("终端：生命 1→0", "token.destroy"), row("北门打开"));
  assert.deepEqual(beatLines(hit, { view, units }), ["终端：生命 1→0", "巡逻兵攻击终端", "巡逻兵获得专注", "北门打开"]);
  assert.equal(lastLine(hit, { view, units }), "终端：生命 1→0");
  // 带着变化的行照变化说话，字面上有“击败”也不算；没有倒下的，说最后那句。
  const kept = step(row("巡逻兵攻击步兵，差一点击败", "damage"), row("北门打开"));
  assert.deepEqual(beatLines(kept, { view, units }), ["巡逻兵攻击步兵，差一点击败", "北门打开"]);
  assert.equal(lastLine(kept, { view, units }), "北门打开");
});

test("枪以外又掉的血紧跟着那一枪说，来源带着，不用展开", () => {
  const view = foeView("p1");
  const row = (text, extra) => ({ seq: 9, at: "2026-12-31T00:00:00Z", seat: "p2", text, undone: false, ...extra });
  const rows = [
    row("巡逻兵横置 步枪"),
    row("巡逻兵获得专注"),
    row("巡逻兵 攻击 步兵，命中，造成 3 点伤害", { kind: "attack.result", changes: [{ kind: "damage", figureId: "f1", amount: 3 }] }),
    row("北门打开"),
    row("「步兵」的「流血」，受到 1 点伤害", { changes: [{ kind: "damage", figureId: "f1", amount: 1 }] }),
  ];
  const step = { key: "s", at: 0, seat: "p2", lines: rows, from: rows, summary: rows.map((r) => r.text), folded: false, undone: false };
  assert.deepEqual(beatLines(step, { view, units }).slice(0, 2), ["巡逻兵 攻击 步兵，命中，造成 3 点伤害", "「步兵」的「流血」，受到 1 点伤害"]);
});

test("走路说走了几格，不写坐标；说得出是谁", () => {
  const first = foeView("p1");
  const steps = foeTurn(first);
  const { step } = beatOf(first, steps[0], "p1");
  assert.deepEqual(beatLines(step, { view: steps[0], units }), ["巡逻兵 移动 3 格"]);
  assert.equal(actorOf(step, { view: steps[0], units }).id, "f9");
  const scout = beatOf(steps[3], steps[4], "p1").step;
  assert.equal(actorOf(scout, { view: steps[4], units }).id, "f7");
  // 开门的战报只有字：认开头的名字；没写棋子的就没有头像。
  assert.equal(actorOf(beatOf(steps[0], steps[1], "p1").step, { view: steps[1], units }).id, "f9");
  assert.equal(actorOf({ ...step, lines: [{ ...step.lines[0], movement: undefined }], from: [{ text: "部署 重装兵 ×1 到北门" }] }, { view: steps[0], units }), undefined);
});
