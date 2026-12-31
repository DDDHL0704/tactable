// 恢复码：凑够八个字才让交、坐回来去哪一页、坐不回去怎么说。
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
const { codeFailure, codeReady, seatHash } = await vite.ssrLoadModule("/src/campaign/recovery.ts");
const { ApiError } = await vite.ssrLoadModule("/src/api/rest.ts");

test("横线和空格不算字数，凑够八个才让交", () => {
  for (const text of ["ABCD-EFGH", "abcdefgh", " abcd efgh "]) assert.equal(codeReady(text), true, text);
  for (const text of ["", "ABCD-", "ABCD-EFG", "ABCD-EFGHJ"]) assert.equal(codeReady(text), false, text);
});

test("任务开着就进房接着打，没有就到战役页", () => {
  assert.equal(seatHash({ campaignId: "c1", seat: "p1", activeRoomId: "r1" }), "#/room/r1");
  assert.equal(seatHash({ campaignId: "c1", seat: "p1", activeRoomId: null }), "#/campaign/c1");
});

test("坐不回去的三种原因一起列，试多了写还要等几分钟", () => {
  const failed = codeFailure(new ApiError("无法恢复席位", 403, { code: "recovery_failed" }));
  for (const why of ["码不对", "换过", "对面"]) assert.ok(failed.includes(why), why);
  const limited = { code: "recovery_limited" };
  assert.equal(codeFailure(new ApiError("", 429, limited, 241)), "试得太多了，5 分钟后再试");
  assert.equal(codeFailure(new ApiError("", 429, limited)), "试得太多了，过几分钟再试");
  assert.equal(codeFailure(new TypeError("Failed to fetch")), "没连上服务器，再试一次");
});
