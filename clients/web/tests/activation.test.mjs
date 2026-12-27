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
const { canActivate, inStatusPhase, phaseName } = await vite.ssrLoadModule("/src/table/activation.ts");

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
