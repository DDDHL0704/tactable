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
const { logBatches, sentences } = await vite.ssrLoadModule("/src/table/logBatches.ts");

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

// 服务器写的整行：结论里是结算量，主目标实际扣了多少在最后一句。
const hit = (said, net, real) =>
  `重装兵 1 用「长杖」攻击 步兵 1，命中，造成 ${said} 点伤害。涌动 0，抵消 0，使用 0，剩余 0。 伤害 4（骰面） + 0（修正） + 0（涌动能力）。结算 ${net} 点伤害。 主目标实际受到 ${real} 点伤害。`;

test("实际扣的和结算的不一样：两个数都写，展开后第一句也一样", () => {
  const said = "重装兵 1 用「长杖」攻击 步兵 1，命中，结算 3，实际扣 2。";
  assert.deepEqual(batch(hit(3, 3, 2)).summary, [said]);
  const lines = sentences(hit(3, 3, 2));
  assert.equal(lines[0], said);
  // 明细照服务器原文，不改。
  assert.deepEqual(lines.slice(-2), ["结算 3 点伤害。", "主目标实际受到 2 点伤害。"]);
});

test("伤害被效果改成 0：结论里已经是 0，结算量从明细里取", () => {
  assert.deepEqual(batch(hit(0, 3, 0)).summary, ["重装兵 1 用「长杖」攻击 步兵 1，命中，结算 3，实际扣 0。"]);
});

test("两个数相同照旧只写一个", () => {
  assert.deepEqual(batch(hit(3, 3, 3)).summary, ["重装兵 1 用「长杖」攻击 步兵 1，命中，造成 3 点伤害。"]);
  assert.deepEqual(batch(hit(0, 0, 0)).summary, ["重装兵 1 用「长杖」攻击 步兵 1，命中，造成 0 点伤害。"]);
});
