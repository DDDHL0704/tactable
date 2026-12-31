// 撤销要对方同意：两边各看到哪一句，结果什么时候说、什么时候不说。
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
const { undoTalk } = await vite.ssrLoadModule("/src/table/UndoAsk.tsx");
const { undoOp, undoView, stepsView } = await vite.ssrLoadModule("/src/table/missionFixture.ts");

const asked = undoView("p1");

test("对方发起时等自己答复，自己发起时等对方，旁观者看不到", () => {
  assert.deepEqual(undoTalk(asked, null), { kind: "answer", id: "ask1", what: asked.undoRequest.summary });
  assert.equal(undoTalk({ ...asked, you: "p2" }, null).kind, "wait");
  assert.equal(undoTalk({ ...asked, you: null }, null), null);
  assert.equal(undoTalk({ ...asked, undoRequest: undefined }, null), null);
});

test("本席日志里找得到那一步就用日志的说法", () => {
  assert.equal(undoTalk(asked, ["移动 4 格", "拾取物资箱"]).what, "移动 4 格；拾取物资箱");
  assert.equal(undoTalk(asked, []).what, asked.undoRequest.summary);
  // 服务器那句多写了退回什么，就用它的；别的几句照旧。
  const back = { ...asked, undoRequest: { ...asked.undoRequest, summary: "移动 4 格，退回 2 点疲劳" } };
  assert.equal(undoTalk(back, ["支付 2 点疲劳", "移动 4 格"]).what, "支付 2 点疲劳；移动 4 格，退回 2 点疲劳");
});

test("没同意要说，同意了和自己收回的不用说", () => {
  const mine = undoOp({ ...asked, undoRequest: undefined }, { type: "undo" });
  assert.equal(undoTalk(mine, null).kind, "wait");
  assert.equal(undoTalk(undoOp(mine, { type: "undo.answer", accept: false }), null).kind, "declined");
  assert.equal(undoTalk(undoOp(mine, { type: "undo.answer", accept: true }), null), null);
  assert.equal(undoTalk(undoOp(mine, { type: "undo.cancel" }), null), null);
});

test("对方接着走了一步，请求作废要说；自己接着走的不用说", () => {
  const over = (seat) => ({ ...asked, undoRequest: undefined, undoResult: { requestId: "ask1", status: "expired" }, log: [...asked.log, { ...asked.log.at(-1), seq: 99, seat }] });
  assert.equal(undoTalk(over("p2"), null).kind, "expired");
  assert.equal(undoTalk(over("p1"), null), null);
});

test("一次撤好几步：说共几步、回到哪一步之前，看不到那一步就写步号", () => {
  const four = stepsView("p1", true);
  assert.deepEqual(undoTalk(four, ["移动 4 格"]), { kind: "answer", id: "ask4", steps: 4, what: "回到“移动 4 格”之前" });
  assert.equal(undoTalk(four, null).what, `回到第 ${four.undoRequest.seq} 步之前`);
  const asked = undoOp(stepsView("p1", false), { type: "undo", undoTargetId: four.undoPoints[2].id });
  assert.equal(asked.undoRequest.steps, 3);
});
