// 占好几格的棋子走位：指哪格算走到哪，从落点打得到谁、扑得到谁。
// 跑法：cd clients/web && npm test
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
  // 只转用到的文件，不用扫依赖做预打包（扫到一半关服务会报错）。
  optimizeDeps: { noDiscovery: true, include: [] },
});
after(() => vite.close());
const { spotAt, spread, strikesFrom, walkSpots } = await vite.ssrLoadModule("/src/table/strikes.ts");
const { bigView, landingOf } = await vite.ssrLoadModule("/src/table/missionFixture.ts");

const cell = (x, y, cost) => ({ x, y, cost, canEnd: true });
const none = () => false;

test("盖得到的格子都算走到那一处，左上格优先", () => {
  const spots = walkSpots([cell(2, 2, 1), cell(3, 2, 2)], { w: 2, h: 2 });
  assert.equal(spotAt(spots, { x: 3, y: 2 }, none).x, 3);
  assert.equal(spotAt(spots, { x: 2, y: 3 }, none).x, 2);
  assert.equal(spotAt(spots, { x: 4, y: 3 }, none).x, 3);
  assert.equal(spotAt(spots, { x: 6, y: 3 }, none), undefined);
});

test("站着人的格子不顺带算进去：点旁边的人不会走过去", () => {
  const spots = walkSpots([cell(2, 2, 1)], { w: 2, h: 2 });
  const taken = (c) => c.x === 3 && c.y === 3;
  assert.equal(spotAt(spots, { x: 3, y: 3 }, taken), undefined);
  assert.equal(spread(spots, taken).length, 3);
});

test("直接打得到的画实线，要靠特殊行动的写上是哪个，不重复", () => {
  const v = bigView();
  const [a, b] = v.figures.filter((f) => f.owner === "p2" && f.x !== null);
  const lines = strikesFrom({ x: 8, y: 4, w: 2, h: 2 }, { viewOrder: 1, attackTargetIds: [a.id], effects: [{ id: "e", label: "践踏", targetIds: [a.id, b.id] }] }, v.figures, v.tokens);
  assert.deepEqual(lines.map((l) => [l.id, l.by]), [[a.id, undefined], [b.id, "践踏"]]);
  assert.deepEqual(lines[0].from, [9, 5]);
});

test("一个行动打得到好几个人，名字只写在最长的那条线上", () => {
  const v = bigView();
  const foes = v.figures.filter((f) => f.owner === "p2" && f.x !== null).slice(0, 3);
  const base = { x: 8, y: 4, w: 2, h: 2 };
  const lines = strikesFrom(base, { viewOrder: 1, attackTargetIds: [], effects: [{ id: "e", label: "践踏", targetIds: foes.map((f) => f.id) }] }, v.figures, v.tokens);
  assert.equal(lines.length, 3);
  const long = (l) => Math.hypot(l.to[0] - l.from[0], l.to[1] - l.from[1]);
  const named = lines.filter((l) => l.named);
  assert.equal(named.length, 1);
  assert.equal(long(named[0]), Math.max(...lines.map(long)));
});

test("看不见的目标不画", () => {
  const v = bigView();
  assert.deepEqual(strikesFrom({ x: 8, y: 4, w: 2, h: 2 }, { viewOrder: 1, attackTargetIds: ["没有这枚"], effects: [] }, v.figures, v.tokens), []);
  assert.ok(landingOf(v, 6, 5).attackTargetIds.length >= landingOf(v, 11, 2).attackTargetIds.length);
});

test("打得破的门也连过去，连到整扇门中间", () => {
  const v = bigView();
  const base = { x: 8, y: 4, w: 2, h: 2 };
  const reply = { viewOrder: 1, attackTargetIds: ["gate"], effects: [] };
  assert.deepEqual(strikesFrom(base, reply, v.figures, v.tokens, [{ id: "gate", cx: 8, cy: 3 }]).map((l) => l.to), [[8, 3]]);
  assert.deepEqual(strikesFrom(base, reply, v.figures, v.tokens), []);
});
