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
const { maxStrain } = await vite.ssrLoadModule("/src/table/activation.ts");
const { extraTags } = await vite.ssrLoadModule("/src/table/moveCost.ts");

const view = walkView(5);
const me = (v) => v.figures.find((f) => f.id === v.action.figureId);
const room = (more = {}) => strainRoom({ ...view, action: { ...view.action, ...more } });

test("能补几点听服务器的，旧服务器没说就不给", () => {
  assert.equal(room(), 2);
  assert.equal(room({ strainMoveRemaining: 1 }), 1);
  assert.equal(room({ strainMoveRemaining: 0 }), 0);
  assert.equal(room({ strainMoveRemaining: undefined }), 0);
  assert.equal(strainRoom({ ...view, action: null }), 0);
});

test("还没花移动行动时不给，行动用完了才给", () => {
  assert.equal(room({ movementPoints: 0 }), 0);
  assert.equal(room({ movementPoints: 0, actionsLeft: 0 }), 2);
});

test("手里有点却一格都走不到，补上能走的照样标出来", () => {
  const boxed = { available: view.action.available.map((o) => (o.type === "figure.move" ? { ...o, enabled: false } : o)), movementPoints: 1 };
  assert.equal(room(boxed), 2);
  assert.deepEqual(farCells([{ x: 4, y: 2, cost: 2, canEnd: true }], 1, []).map((c) => [c.x, c.y, c.strain]), [[4, 2, 1]]);
});

test("耐力用服务器算过加成的，没给才看牌面", () => {
  assert.equal(maxStrain({ endurance: 4 }, { strain: 3 }), 4);
  assert.equal(maxStrain({}, { strain: 3 }), 3);
  assert.equal(maxStrain({}, {}), null);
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
  assert.equal(next.action.strainMoveRemaining, 1);
  assert.equal(me(next).strain, me(view).strain + 1);
  assert.equal(next.action.available.find((o) => o.type === "figure.move").cellOptions.length, 6);
});

test("一次补两点", () => {
  const next = payStrain(view, 2);
  assert.equal(next.action.movementPoints, 7);
  assert.equal(next.action.strainMoveUses, 2);
  assert.equal(me(next).strain, me(view).strain + 2);
});
