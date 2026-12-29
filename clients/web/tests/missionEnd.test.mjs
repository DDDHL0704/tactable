// 简报先写双方怎么赢；任务结束时写明局面。写法同 finishList.test.mjs。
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
const load = (path) => vite.ssrLoadModule(path);
const { missionPackage: pkg, missionView } = await load("/src/table/missionFixture.ts");
const { breakables, endReason, guarded, standing } = await load("/src/table/goals.ts");

const tokenDefs = new Map(pkg.tokens.map((t) => [t.id, t]));
const isHero = (id) => pkg.units.find((u) => u.id === id)?.strain != null;
const terminals = [0, 0, 5].map((damage, i) => ({ id: `t${i}`, defId: "t-terminal", label: "终端", color: null, x: i, y: 0, faceUp: true, owner: null, health: 7, damage }));
const v = { ...missionView("p1"), round: 6, tokens: terminals };
const say = (more) => standing({ ...v, ...more }, tokenDefs, isHero);

test("局面：第几回合、物件还剩几个、负伤了几位英雄", () => {
  assert.equal(say({ phase: "status" }), "第 6 回合结束，终端还剩 3 个，英雄负伤 1/4");
  // 激活到一半分出胜负，这一回合还没打完；都打坏了就不提。
  assert.equal(say({ round: 4, tokens: [] }), "第 4 回合，英雄负伤 1/4");
});

test("服务器给了哪一方的进度就照它写，不再数第二遍", () => {
  const wreck = { seat: "p2", label: { text: "Destroy", textZh: "摧毁四台终端。" }, done: 1, total: 4 };
  const hurt = { seat: "p1", label: { text: "英雄负伤" }, done: 2, total: 4 };
  const at = (progress) => say({ phase: "status", story: { ...v.story, progress } });
  assert.equal(at([wreck, hurt]), "第 6 回合结束，摧毁四台终端 1/4，英雄负伤 2/4");
  assert.equal(at([wreck]), "第 6 回合结束，摧毁四台终端 1/4，英雄负伤 1/4");
  assert.equal(at([hurt]), "第 6 回合结束，英雄负伤 2/4，终端还剩 3 个");
});

test("因为哪一条结束写成一句，局面里不再写第二遍；服务器没说就只写局面", () => {
  const hurt = (done) => ({ seat: "p1", label: { text: "英雄负伤" }, done, total: 4 });
  const over = (reason, progress) => ({ phase: "status", story: { ...v.story, progress, result: { id: "end", winner: "p1", story: { text: "" }, reason } } });
  const both = (reason, progress) => [endReason({ ...v, ...over(reason, progress) }), say(over(reason, progress))];
  assert.deepEqual(both("roundLimit"), ["打到了第 6 回合", "终端还剩 3 个，英雄负伤 1/4"]);
  assert.deepEqual(both("heroesWounded"), ["英雄全部负伤或退出", "第 6 回合结束，终端还剩 3 个"]);
  assert.deepEqual(both("heroesWounded", [hurt(4)]), ["英雄全部负伤或退出", "第 6 回合结束，终端还剩 3 个"]);
  assert.deepEqual(both("objective", [hurt(2)]), ["达成了任务目标", "第 6 回合结束，英雄负伤 2/4，终端还剩 3 个"]);
  assert.deepEqual(both(undefined), [null, "第 6 回合结束，终端还剩 3 个，英雄负伤 1/4"]);
});

test("服务器写明了原因就照它写；负伤和胜负无关时不提几位英雄负伤", () => {
  const story = { ...v.story, hasAllHeroesWoundedEnding: false, progress: [], result: { id: "end", winner: "p1", story: { text: "" }, reason: "objective", reasonText: "补给官 1被击败" } };
  assert.equal(endReason({ ...v, story }), "补给官 1被击败");
  assert.equal(say({ phase: "status", story }), "第 6 回合结束，终端还剩 3 个");
});

test("要保护的那位还剩几点生命；倒下了、没有这么一位就不提", () => {
  const units = new Map(pkg.units.map((u) => [u.id, u]));
  const f = v.figures.find((x) => x.owner === "p2" && v.figures.filter((y) => y.unitDefId === x.unitDefId).length === 1);
  const at = (more) => guarded({ ...v, story: { ...v.story, protectedFigureId: f.id }, figures: v.figures.map((x) => (x.id === f.id ? { ...x, health: 14, damage: 11, ...more } : x)) }, units);
  const { name, now, max } = at();
  assert.deepEqual([now, max], [3, 14]);
  assert.doesNotMatch(name, /\d$/);
  const tail = (guard) => standing({ ...v, phase: "status", tokens: [], story: { ...v.story, hasAllHeroesWoundedEnding: false } }, tokenDefs, isHero, guard);
  assert.equal(tail(at()), `第 6 回合结束，${name}还剩 3 点生命`);
  assert.equal(tail(at({ damage: 14, defeated: true })), "第 6 回合结束");
  assert.equal(guarded(v, units), null);
});

test("盖着的不说，打满伤害留在原地的不算剩下的", () => {
  const tokens = terminals.map((t, i) => (i === 0 ? { ...t, faceUp: false } : i === 1 ? { ...t, damage: 7, incapacitated: true } : t));
  assert.deepEqual(breakables({ ...v, tokens }, tokenDefs), [{ name: "终端", ids: ["t2"], left: 1, hp: [{ now: 2, max: 7, count: 1 }] }]);
});
