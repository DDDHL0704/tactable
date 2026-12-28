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
const { breakables, standing } = await load("/src/table/goals.ts");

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

test("盖着的不说，打满伤害留在原地的不算剩下的", () => {
  const tokens = terminals.map((t, i) => (i === 0 ? { ...t, faceUp: false } : i === 1 ? { ...t, damage: 7, incapacitated: true } : t));
  assert.deepEqual(breakables({ ...v, tokens }, tokenDefs), [{ name: "终端", left: 1, hp: [{ now: 2, max: 7, count: 1 }] }]);
});
