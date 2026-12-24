// 日志折叠的用例：攻击结算行只留结论一句，主目标那行“受到 N 点攻击伤害”藏进明细。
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
const { logBatches } = await vite.ssrLoadModule("/src/table/logBatches.ts");

const at = "2026-12-23T00:00:00Z";
const batch = (...texts) => logBatches(texts.map((text, i) => ({ seq: i + 1, batchId: "b1", at, seat: "p2", text, undone: false })))[0];

test("用武器的攻击：结论一句，受到伤害那行藏起来", () => {
  const b = batch(
    "步兵 1 受到 3 点攻击伤害",
    "重装兵 1 用「长杖」攻击 步兵 1，命中，造成 4 点伤害。涌动 2，抵消 1，使用 1，剩余 0。 伤害 3（骰面） + 1（涌动能力）。结算 4 点伤害。",
  );
  assert.deepEqual(b.summary, ["重装兵 1 用「长杖」攻击 步兵 1，命中，造成 4 点伤害。"]);
  assert.equal(b.folded, true);
});

test("不带武器名的攻击照旧折叠", () => {
  const b = batch("步兵 2 受到 2 点攻击伤害", "重装兵 2 攻击 步兵 2，命中，造成 2 点伤害。伤害 2（骰面）。");
  assert.deepEqual(b.summary, ["重装兵 2 攻击 步兵 2，命中，造成 2 点伤害。"]);
});

test("未命中也认", () => {
  const b = batch("重装兵 1 用「长杖」攻击 步兵 1，未命中。攻击骰涌动 0。");
  assert.deepEqual(b.summary, ["重装兵 1 用「长杖」攻击 步兵 1，未命中。"]);
});
