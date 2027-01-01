// 常驻的任务目标和“现在等谁”。
// 跑法：cd clients/web && npm test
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
  // 只转用到的文件，不用扫依赖做预打包（扫到一半关服务会报错）。
  optimizeDeps: { noDiscovery: true, include: [] },
});
after(() => vite.close());
const load = (path) => vite.ssrLoadModule(path);
const { missionPackage: pkg, missionView, landView, goalView } = await load("/src/table/missionFixture.ts");
const { GoalBoard } = await load("/src/table/GoalBoard.tsx");
const { breakables, goalsGone, tallyOf, woundedHeroes } = await load("/src/table/goals.ts");
const { leadOf, setupSeat } = await load("/src/table/awaiting.ts");

const tokenDefs = new Map(pkg.tokens.map((t) => [t.id, t]));
const isHero = (id) => pkg.units.find((u) => u.id === id)?.strain != null;
const name = (s) => (s === "p1" ? "指挥官方" : "英雄方");
const board = (view) =>
  renderToStaticMarkup(createElement(GoalBoard, { view, me: view.you ?? "p1", name, tokenDefs, isHero }))
    .replace(/<[^>]+>/g, " ").replace(/\s+/g, " ").trim();

test("双方目标都写出来，自己一方在前；服务器给了进度就写做到几分之几", () => {
  const text = board(missionView("p2"));
  assert.match(text, /^英雄方 摧毁四台终端。 摧毁终端 1\/4 指挥官方 守到第 6 回合结束.* 英雄负伤 1\/4/);
  // 1/4 已经说了还差三台，下面只写它们的生命。
  assert.match(text, /终端 生命 3\/7 7\/7 ×2/);
  // 进度里已经有负伤人数，不再写第二遍。
  assert.equal(text.match(/负伤/g).length, 2);
});

test("别的进度碰巧差一样多时，还剩几个照样写", () => {
  const v = missionView("p2");
  const progress = v.story.progress.map((p) => (p.seat === "p2" ? { ...p, label: { text: "撤离的人数", textZh: "撤离的人数" }, tokenIds: undefined } : p));
  assert.match(board({ ...v, story: { ...v.story, progress } }), /撤离的人数 1\/4 .*终端 ?还剩 3 个/);
});

test("进度写明数的是哪几个标记，就能点着找；一个都不在了只是一行字", () => {
  const v = missionView("p2");
  const html = (tokenIds) => renderToStaticMarkup(createElement(GoalBoard, { view: { ...v, story: { ...v.story, progress: v.story.progress.map((p) => (p.seat === "p2" ? { ...p, tokenIds } : p)) } }, me: "p2", name, tokenDefs, isHero }));
  assert.match(html(["term0", "term1", "term2"]), /<button class="goal-seek goal-count"><span>摧毁终端/);
  assert.match(html([]), /<p class="goal-count"><span>摧毁终端/);
  assert.match(html(undefined), /<p class="goal-count"><span>摧毁终端/);
});

test("进度的名字就是目标原文时只写一遍，数字跟在后面", () => {
  const v = missionView("p2");
  const goal = v.story.objectives.find((o) => o.seat === "p2");
  const progress = v.story.progress.map((p) => (p.seat === "p2" ? { ...p, label: { text: goal.text, textZh: goal.textZh } } : p));
  assert.match(board({ ...v, story: { ...v.story, progress } }), /^英雄方 摧毁四台终端。 1\/4 指挥官方/);
});

test("目标里数得出来的：现有和上限写在目标那一行；好几样的各写一行，进度已经写了的不重复", () => {
  assert.match(board(goalView("p2", "far")), / 3 最多 2 机库里的敌人不超过 2 名时，登上运输艇撤离。/);
  const v = missionView("p2");
  const count = (kind, label, current, target, extra) => ({ kind, label, current, target, op: "gte", direction: "up", missing: target - current, ...extra });
  const [wreck, hold] = v.story.objectives;
  const objectives = [
    { ...wreck, counts: [count("removed", "已摧毁", 1, 4, { tokenIds: ["term0", "term1", "term2"] }), count("inside", "区内英雄", 2, 4, { regionLabel: "出口人数" }), { ...count("deployed", "在场单位", 3, 0, { seat: "p1" }), op: "eq", direction: "down", missing: 3 }] },
    { ...hold, counts: [count("wounded", "英雄负伤", 1, 4)] },
  ];
  const text = board({ ...v, story: { ...v.story, objectives } });
  assert.match(text, /摧毁四台终端。 2 \/4 出口英雄 3 在场指挥官方单位 摧毁终端 1\/4/);
  // 一处是目标原文，一处是进度；目标里的计数不再写第三遍。
  assert.equal(text.match(/英雄负伤/g).length, 2);
});

test("进度的名字就是目标原文：那句话和同一项的数只写一遍，别的数照写", () => {
  const v = missionView("p2");
  const count = (kind, label, current, target, extra) => ({ kind, label, current, target, op: "gte", direction: "up", missing: target - current, ...extra });
  const [wreck, hold] = v.story.objectives;
  const tokenIds = ["term0", "term1", "term2"];
  const told = (heroes, total) => {
    const counts = [count("removed", "已摧毁", 0, 3, { tokenIds }), count("inside", "区内英雄", heroes, total, { regionLabel: "露台", figureIds: [] })];
    const progress = [{ seat: wreck.seat, objectiveId: wreck.id, label: { text: wreck.text, textZh: wreck.textZh }, done: 0, total: 3, tokenIds }];
    return board({ ...v, story: { ...v.story, objectives: [{ ...wreck, counts }, hold], progress } });
  };
  assert.match(told(1, 2), /摧毁四台终端。 0\/3 1 \/2 露台英雄/);
  // 两样的数碰巧一样，也不是同一项。
  assert.match(told(0, 3), /摧毁四台终端。 0\/3 0 \/3 露台英雄/);
  assert.equal(told(1, 2).match(/摧毁四台终端/g).length, 1);
});

test("目标收成一行：数字前带着短名字；长的占任务名的位置", () => {
  const v = missionView("p2");
  assert.deepEqual(tallyOf(v, "p2"), { name: "摧毁终端", long: true, now: 1, limit: "/4" });
  assert.deepEqual(tallyOf(v, "p1"), { name: "负伤", long: false, now: 1, limit: "/4" });
  const progress = [{ seat: "p2", label: { text: "从仓库里找出全部四台终端。" }, done: 1, total: 4 }];
  assert.deepEqual(tallyOf({ ...v, story: { ...v.story, progress } }, "p2"), { name: "从仓库里找出全部四台终端", long: true, now: 1, limit: "/4" });
  // 同一样另有短名的用短名。
  const objectives = v.story.objectives.map((o) => (o.seat === "p2" ? { ...o, counts: [{ kind: "removed", label: "已找出", current: 1, target: 4, op: "gte", direction: "up", missing: 3 }] } : o));
  assert.deepEqual(tallyOf({ ...v, story: { ...v.story, progress, objectives } }, "p2"), { name: "已找出", long: false, now: 1, limit: "/4" });
  assert.deepEqual(tallyOf(goalView("p2", "far"), "p2"), { name: "机库敌人", long: true, now: 3, limit: "最多 2" });
  assert.equal(tallyOf({ ...v, story: null }, "p2"), null);
});

test("开打前正等谁布置：待选在谁手里就是谁，都布置完了没有", () => {
  const v = { ...missionView("p2"), activation: null };
  const at = (action) => setupSeat({ ...v, action: { ...v.action, ...action } });
  assert.equal(at({ choice: { optionCount: 3 }, waitingFor: "p1" }), "p1");
  assert.equal(at({ choice: null }), null);
});

test("服务器没给进度时，还是看得到剩几台、几位英雄负伤", () => {
  const text = board(missionView("p1"));
  assert.match(text, /^指挥官方 .* 英雄方 摧毁四台终端。 终端还剩 3 个 .* 英雄负伤 1\/4$/);
  assert.equal(board({ ...missionView("p1"), story: null }), "");
  // 只给了英雄方的进度时，几位英雄负伤照样写。
  const v = missionView("p2");
  assert.match(board({ ...v, story: { ...v.story, progress: v.story.progress.filter((p) => p.seat === "p2") } }), /摧毁终端 1\/4 .* 英雄负伤 1\/4$/);
});

test("负伤几位和胜负无关时不写，改写要保护的那位还剩几点生命，点一下能找到", () => {
  const v = missionView("p1");
  const view = { ...v, story: { ...v.story, hasAllHeroesWoundedEnding: false, progress: [] } };
  const html = (guard) => renderToStaticMarkup(createElement(GoalBoard, { view, me: "p1", name, tokenDefs, isHero, guard }));
  assert.doesNotMatch(html(null), /英雄负伤 <b/);
  assert.match(html({ id: "f9", name: "补给官", now: 3, max: 14 }), /<button class="goal-seek"><span>补给官<\/span><span class="goal-hp">生命<b class="hurt">3\/14<\/b>/);
});

test("换掉的目标在原来那一行划掉；沿用编号换了内容的也算换，只是多了一条的不算", () => {
  const v = missionView("p2");
  const [wreck, hold] = v.story.objectives;
  const now = (objectives) => ({ ...v, story: { ...v.story, objectives } });
  const gone = goalsGone(v, now([{ ...wreck, text: "带着名单撤出去。" }, hold]));
  assert.equal(gone.length, 1);
  assert.deepEqual([goalsGone(v, now([wreck, hold, { ...wreck, id: "more" }])), goalsGone(v, v), goalsGone(v, { ...v, story: null })], [[], [], []]);
  const html = renderToStaticMarkup(createElement(GoalBoard, { view: v, crossed: new Set(gone), me: "p2", name, tokenDefs, isHero }));
  assert.match(html, /<s class="goal-out">摧毁四台终端。<\/s>/);
  assert.equal(html.match(/goal-out/g).length, 1);
});

test("盖着的标记不说有几点生命，打满伤害留在原地的不算剩下的", () => {
  const v = missionView("p2");
  const tokens = v.tokens.map((t) => (t.id === "term0" ? { ...t, faceUp: false } : t.id === "term1" ? { ...t, damage: 7, incapacitated: true } : t));
  assert.deepEqual(breakables({ ...v, tokens }, tokenDefs), [{ name: "终端", ids: ["term2"], left: 1, hp: [{ now: 7, max: 7, count: 1 }] }]);
  assert.equal(woundedHeroes({ ...v, mode: "skirmish" }, isHero), null);
});

test("状态条打头写现在等谁：我、对方在行动、对方在选什么", () => {
  assert.deepEqual(leadOf(missionView("p2"), name), { who: "p2", mine: true, text: "轮到你" });
  assert.deepEqual(leadOf(missionView("p1"), name), { who: "p2", mine: false, text: "等英雄方行动" });
  const pick = landView();
  assert.equal(leadOf(pick, name).text, "轮到你选");
  assert.equal(leadOf({ ...pick, you: "p2" }, name).text, "等指挥官方选重装兵的落点");
  // 牵涉暗牌时服务器不给说明，只写在选。
  const secret = { ...pick, you: "p2", action: { ...pick.action, choice: { optionCount: 0 } } };
  assert.equal(leadOf(secret, name).text, "等指挥官方选择");
  assert.equal(leadOf({ ...pick, you: null }, name).mine, false);
});

test("轮末部署和增援时双方都看得出在等指挥官方；确认完成、开始结算后不写", () => {
  const v = missionView("p2");
  const status = { ...v, activation: null, phase: "status", action: { ...v.action, activationId: null, figureId: null, activeSeat: "p1", available: [] } };
  // 这里不是剧本给的部署窗口：新服务器会明说没开。
  status.action.deploymentWindowSeat = null;
  assert.deepEqual(leadOf(status, name), { who: "p1", mine: false, text: "等指挥官方部署和增援" });
  assert.deepEqual(leadOf({ ...status, you: "p1" }, name), { who: "p1", mine: true, text: "轮到你部署和增援" });
  assert.equal(leadOf({ ...status, statusEnding: true }, name), null);
  // 遭遇战由先手方确认进入下一回合。
  const skirmish = { ...status, mode: "skirmish", action: { ...status.action, phase: "status" } };
  assert.equal(leadOf(skirmish, name).text, "等指挥官方进入下一回合");
});

test("剧本部署窗口开着时，等的一方和旁观者只看到在选，不提部署", () => {
  const v = missionView("p2");
  const open = (you, action) => ({ ...v, you, activation: null, action: { phase: "activation", activeSeat: "p1", available: [], choice: null, ...action } });
  assert.equal(leadOf(open("p2", { deploymentWindowSeat: "p1" }), name).text, "等指挥官方选择");
  assert.equal(leadOf(open(null, { deploymentWindowSeat: "p1" }), name).text, "等指挥官方选择");
  // 激活途中开的也一样；旧服务器不发窗口字段，靠推断认出来的也不提部署。
  assert.equal(leadOf({ ...open("p2", { deploymentWindowSeat: "p1" }), activation: v.activation }, name).text, "等指挥官方选择");
  assert.equal(leadOf(open("p2", {}), name).text, "等指挥官方选择");
  // 自己这边按能选的写，没有候选时也说得通。
  const mine = (...kinds) => leadOf({ ...open("p1", { deploymentWindowSeat: "p1" }), statusDeployment: { candidates: kinds.map((kind) => ({ kind, groupId: "g" })) } }, name).text;
  assert.equal(mine("deploy"), "轮到你部署");
  assert.equal(mine("reinforce"), "轮到你增援");
  assert.equal(mine("deploy", "reinforce"), "轮到你部署和增援");
  assert.equal(mine(), "轮到你部署");
  assert.equal(leadOf(open("p1", { deploymentWindowSeat: "p1" }), name).text, "轮到你部署");
});

test("还没轮到激活、任务已有结局时不写", () => {
  const v = missionView("p2");
  assert.equal(leadOf({ ...v, story: { ...v.story, result: { id: "r", winner: "p2" } } }, name), null);
  const idle = { ...v, activation: null, action: { ...v.action, activationId: null, figureId: null, activeSeat: "p1" } };
  assert.equal(leadOf(idle, name).text, "等指挥官方激活");
  assert.equal(leadOf({ ...idle, you: "p1" }, name).text, "轮到你激活");
});
