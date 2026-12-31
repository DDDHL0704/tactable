// 打到一半接回来：简报弹不弹，撤销清单每一步写什么。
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
  optimizeDeps: { noDiscovery: true, include: [] },
});
after(() => vite.close());
const { underway } = await vite.ssrLoadModule("/src/table/activation.ts");
const { undoSteps } = await vite.ssrLoadModule("/src/table/undoCut.tsx");
const { stepsView } = await vite.ssrLoadModule("/src/table/missionFixture.ts");

test("有人激活过才算打起来了，开局前的布置不算", () => {
  const fresh = { mode: "campaign", round: 1, phase: "activation", activation: null, groups: [{ activated: false, activationsUsed: 0 }, { activated: false }] };
  assert.equal(underway(fresh), false);
  assert.equal(underway({ ...fresh, activation: { seat: "p2" } }), true);
  assert.equal(underway({ ...fresh, groups: [{ activated: false, activationsUsed: 1 }] }), true);
  assert.equal(underway({ ...fresh, groups: [{ activated: true }] }), true);
  assert.equal(underway({ ...fresh, round: 4 }), true);
  // 第一轮的状态阶段激活标记已经收回。
  assert.equal(underway({ ...fresh, phase: "status" }), true);
});

test("撤销清单旧的在上、新的在下，看不到的一步没有字", () => {
  const v = stepsView("p2", false);
  const steps = undoSteps(v);
  assert.deepEqual(steps.map((s) => s.id), v.undoPoints.map((p) => p.id).reverse());
  assert.equal(steps.length, 7);
  assert.deepEqual(steps.at(-1).lines, [v.log.at(-1).text]);
  assert.deepEqual(steps.find((s) => s.seat === undefined).lines, []);
});

test("一步引出的剧情算在同一步，撤掉的行不写", () => {
  const v = stepsView("p2", false);
  const last = v.log.at(-1);
  const more = { ...last, batchId: "story", text: "墙上的灯亮了" };
  const undone = { ...last, batchId: "gone", text: "已经撤掉的一步", undone: true };
  assert.deepEqual(undoSteps({ ...v, log: [...v.log, more, undone] }).at(-1).lines, [last.text, more.text]);
});
