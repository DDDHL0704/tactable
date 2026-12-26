// 同一个操作没回话前只发一次；加减一格的按钮每点都发。写法同 shopPrice.test.mjs。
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
const { once } = await vite.ssrLoadModule("/src/api/once.ts");

/** 记下发了哪些操作；finish 让还没完的全部完成，fail 让它们全部出错。 */
function sender() {
  const sent = [];
  let open = [];
  const settle = (i) => () => open.splice(0).forEach((p) => p[i](new Error("断了")));
  return { sent, finish: settle(0), fail: settle(1), send: once((op) => (sent.push(op.type), new Promise((ok, no) => open.push([ok, no])))) };
}

test("没回话前再点同一个操作不发第二次，完成后可以再发", async () => {
  const s = sender();
  const first = s.send({ type: "activation.end" });
  assert.equal(s.send({ type: "activation.end" }), first);
  assert.equal(s.sent.length, 1);
  s.finish();
  await first;
  void s.send({ type: "activation.end" });
  assert.equal(s.sent.length, 2);
});

test("出错也放开", async () => {
  const s = sender();
  const first = s.send({ type: "round.end" });
  s.fail();
  await assert.rejects(first);
  void s.send({ type: "round.end" });
  assert.equal(s.sent.length, 2);
});

test("参数不同是另一个操作；只有 requestId、seq 不同算同一个", () => {
  const s = sender();
  void s.send({ type: "activation.start", groupId: "a" });
  void s.send({ type: "activation.start", groupId: "b" });
  assert.equal(s.sent.length, 2);
  void s.send({ type: "effect.activate", effectId: "e", requestId: "1" });
  void s.send({ type: "effect.activate", effectId: "e", requestId: "2" });
  assert.equal(s.sent.length, 3);
  void s.send({ type: "door.toggle", edgeId: "d", seq: 1 });
  void s.send({ type: "door.toggle", edgeId: "d", seq: 2 });
  assert.equal(s.sent.length, 4);
});

test("计分和掷骰结果的加减每点都发，花涌动不算加减", () => {
  const s = sender();
  for (let i = 0; i < 3; i++) void s.send({ type: "tracker.adjust", trackerId: "t", delta: 1 });
  for (let i = 0; i < 2; i++) void s.send({ type: "roll.modify", damage: 1 });
  assert.equal(s.sent.length, 5);
  for (let i = 0; i < 2; i++) void s.send({ type: "roll.modify", surgeSpent: 1, damage: 1 });
  assert.equal(s.sent.length, 6);
});
