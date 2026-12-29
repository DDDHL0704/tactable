// 移动点不够用疲劳补：能补几点、哪些格子算外圈、什么时候不给。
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
const { farCells, strainRoom } = await vite.ssrLoadModule("/src/table/strainWalk.tsx");
const { payStrain, walkReach, walkView } = await vite.ssrLoadModule("/src/table/missionFixture.ts");
const { extraTags } = await vite.ssrLoadModule("/src/table/moveCost.ts");

const view = walkView(5);
const me = (v) => v.figures.find((f) => f.id === v.action.figureId);
const room = (v, more = {}, endurance = 4) => strainRoom({ ...v, action: { ...v.action, ...more } }, { ...me(v), strain: 0 }, endurance);

test("一次激活最多补两点，也不超过剩下的耐力", () => {
  assert.equal(room(view), 2);
  assert.equal(room(view, { strainMoveUses: 1 }), 1);
  assert.equal(room(view, {}, 1), 1);
  assert.equal(room(view, {}, 0), 0);
  assert.equal(strainRoom(view, undefined, 4), 0);
});

test("还没花移动行动时不给，行动用完了才给；对方激活、停下来选东西、走不动时都不给", () => {
  assert.equal(room(view, { movementPoints: 0 }), 0);
  assert.equal(room(view, { movementPoints: 0, actionsLeft: 0 }), 2);
  assert.equal(room({ ...view, you: "p1" }), 0);
  assert.equal(room(view, { choice: { id: "c", optionCount: 1 } }), 0);
  const shut = (type) => ({ available: view.action.available.map((o) => (o.type === type ? { ...o, enabled: false } : o)) });
  assert.equal(room(view, shut("action.strainMove")), 0);
  assert.equal(room(view, shut("figure.move")), 0);
});

test("外圈只算手里点数走不到、又能停的格子，写明补几点", () => {
  const near = view.action.available.find((o) => o.type === "figure.move").cellOptions.map(([x, y]) => ({ x, y }));
  const far = farCells(walkReach(7), 5, near);
  assert.deepEqual(far.map((c) => [c.x, c.y, c.strain]), [[4, 8, 1], [5, 8, 2]]);
  assert.deepEqual(farCells([{ x: 1, y: 1, cost: 6, canEnd: false }], 5, []), []);
  assert.deepEqual(extraTags(far[1]), ["疲劳 2"]);
});

test("补一点以后近处多出一格", () => {
  const next = payStrain(view);
  assert.equal(next.action.movementPoints, 6);
  assert.equal(next.action.strainMoveUses, 1);
  assert.equal(me(next).strain, me(view).strain + 1);
  assert.equal(next.action.available.find((o) => o.type === "figure.move").cellOptions.length, 6);
});

test("一次补两点", () => {
  const next = payStrain(view, 2);
  assert.equal(next.action.movementPoints, 7);
  assert.equal(next.action.strainMoveUses, 2);
  assert.equal(me(next).strain, me(view).strain + 2);
});
