// 剧本部署窗口：等待的一方只看到“等对方选择”，不提部署。写法同 shopPrice.test.mjs。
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
const { storyWindowWait } = await vite.ssrLoadModule("/src/table/activation.ts");

const name = (s) => (s === "p1" ? "指挥官方" : "英雄方");
const view = (you, action) => ({ you, activation: null, action: { phase: "activation", activeSeat: "p1", available: [], choice: null, ...action } });
const done = { type: "status.deployDone", enabled: true };

test("窗口开着时英雄方和旁观者只看到中性的话，激活途中开的也一样", () => {
  assert.equal(storyWindowWait(view("p2", { deploymentWindowSeat: "p1" }), name), "等指挥官方选择");
  assert.equal(storyWindowWait(view(null, { deploymentWindowSeat: "p1" }), name), "等指挥官方选择");
  assert.equal(storyWindowWait({ ...view("p2", { deploymentWindowSeat: "p1" }), activation: { seat: "p2" } }, name), "等指挥官方选择");
});

test("开窗前、关窗后和部署方自己都没有这句话", () => {
  assert.equal(storyWindowWait(view("p2", { deploymentWindowSeat: null }), name), null);
  assert.equal(storyWindowWait(view("p1", { deploymentWindowSeat: "p1", available: [done] }), name), null);
});

test("旧服务器不发窗口字段，靠推断认出来的也不提部署", () => {
  assert.equal(storyWindowWait(view("p2", {}), name), "等指挥官方选择");
});
