// 哪些部署组算“还能激活”（同伴没有自己的激活），状态条写哪个阶段。写法同 shopPrice.test.mjs。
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
const { canActivate, inStatusPhase, phaseName, statusText } = await vite.ssrLoadModule("/src/table/activation.ts");

const group = (extra) => ({ id: "g1", owner: "p1", unitDefId: "u-raider", label: "游击手", activated: false, activationTokens: 1, activationsUsed: 0, figureIds: ["f1"], ...extra });
const view = { figures: [{ id: "f1", groupId: "g1", x: 0, y: 0, defeated: false }] };

test("普通部署组有没用的标记就能激活", () => {
  assert.equal(canActivate(view, group({})), true);
  assert.equal(canActivate(view, group({ activationsUsed: 1 })), false);
});

test("同伴没有自己的激活，标记没用掉也不算能激活", () => {
  assert.equal(canActivate(view, group({ seatCompanion: true })), false);
  assert.equal(canActivate(view, group({ sharedActivationWith: ["u-assault"] })), false);
});

test("正在进状态阶段时阶段名先写对，部署和增援还不放开", () => {
  const starting = { mode: "campaign", phase: "activation", statusStarting: true };
  assert.equal(phaseName(starting), "状态阶段");
  assert.equal(inStatusPhase(starting), false);
  assert.equal(phaseName({ mode: "campaign", phase: "activation" }), "激活阶段");
  assert.equal(phaseName({ mode: "campaign", phase: "status" }), "状态阶段");
});

test("部署和增援没做完时，指挥官方的状态条写部署和增援，对方写在等", () => {
  const status = { mode: "campaign", phase: "status" };
  assert.equal(statusText({ ...status, you: "p1" }, "指挥官方"), "状态阶段：指挥官方部署和增援");
  assert.equal(statusText({ ...status, you: "p2" }, "指挥官方"), "状态阶段：等指挥官方部署和增援");
  // 还能回去部署的那一问、部署途中自己的待选。
  for (const kind of ["status.confirmFinish", "effect"]) {
    const action = { choice: { optionCount: 2, id: "c1", kind } };
    assert.equal(statusText({ ...status, you: "p1", action }, "指挥官方"), "状态阶段：指挥官方部署和增援");
  }
  assert.equal(statusText({ ...status, you: "p2", action: { choice: { optionCount: 2 } } }, "指挥官方"), "状态阶段");
});

test("确认完成以后的轮末待选期间，和分出胜负以后，都只写阶段名", () => {
  const status = { mode: "campaign", phase: "status" };
  for (const you of ["p1", "p2", null])
    for (const choice of [{ optionCount: 2, id: "c1", kind: "effect" }, { optionCount: 2 }]) {
      assert.equal(statusText({ ...status, you, statusEnding: true, action: { choice } }, "指挥官方"), "状态阶段");
      assert.equal(statusText({ ...status, you, story: { result: { id: "r1" } } }, "指挥官方"), "状态阶段");
    }
});
