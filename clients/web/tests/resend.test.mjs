// 断线后没回音的操作按原请求号重发：做过的不再做，没做过的只接在原来的桌面上做。写法同 shopPrice.test.mjs。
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
const { resend, withRequestId } = await vite.ssrLoadModule("/src/api/resend.ts");

const CHANGED = "断线时这步没有生效，桌面已经有变化，看一眼再重做";

/** 桌面的替身，规矩照契约第 7 节：同一个号只算一次，带的序号对不上就拒绝，做成一步序号加一。done 是真正做过的操作。 */
function desk() {
  const replies = new Map();
  const d = {
    seq: 10,
    done: [],
    do(op) {
      if (!replies.has(op.requestId)) replies.set(op.requestId, d.run(op));
      return replies.get(op.requestId);
    },
    run(op) {
      if (op.seq !== undefined && op.seq !== d.seq) return { ok: false, code: "staleSeq", error: "桌面已更新，请重新操作" };
      if (op.illegal) return { ok: false, error: "现在不能这样做" };
      d.done.push(op.type);
      return { ok: true, seq: ++d.seq };
    },
  };
  return d;
}

/** 发出去没等到回话的一步。reply 是最后回给页面的结果。 */
function lost(op, base = 10) {
  const u = { op: withRequestId(op), base };
  u.reply = new Promise((resolve, reject) => Object.assign(u, { resolve, reject }));
  return u;
}
const settle = (d, list, known = -1) => resend(list, known, async (op) => d.do(op), () => true);
const replies = (list) => Promise.all(list.map((u) => u.reply));

test("第一步被拒、第二步做成了：各自拿回当时的结果，第二步不再做一次", async () => {
  const d = desk();
  // 对方先动了一步，带着旧序号的第一步被拒；加分不带序号，照做。
  d.seq = 11;
  const list = [lost({ type: "round.end", seq: 10 }), lost({ type: "tracker.adjust", delta: 1 })];
  list.forEach((u) => d.do(u.op));
  assert.deepEqual(await settle(d, list), []);
  const [first, second] = await replies(list);
  assert.equal(first.ok, false);
  assert.deepEqual(second, { ok: true, seq: 12 });
  assert.deepEqual(d.done, ["tracker.adjust"]);
});

test("因为规则被拒的，拿回原来那句原因", async () => {
  const d = desk();
  const list = [lost({ type: "figure.move", illegal: true }), lost({ type: "tracker.adjust", delta: 1 })];
  list.forEach((u) => d.do(u.op));
  await settle(d, list);
  assert.deepEqual(await replies(list), [{ ok: false, error: "现在不能这样做" }, { ok: true, seq: 11 }]);
  assert.deepEqual(d.done, ["tracker.adjust"]);
});

test("两步都做成了：不再做，后来对方动过也照样算成功", async () => {
  const d = desk();
  const list = [lost({ type: "tracker.adjust", delta: 1 }), lost({ type: "tracker.adjust", delta: 1 })];
  list.forEach((u) => d.do(u.op));
  d.seq++;
  await settle(d, list);
  assert.deepEqual(await replies(list), [{ ok: true, seq: 11 }, { ok: true, seq: 12 }]);
  assert.equal(d.done.length, 2);
});

test("都没到服务器、桌面没变：按原顺序补做，每步一次", async () => {
  const d = desk();
  const list = [lost({ type: "activation.start" }), lost({ type: "figure.move" })];
  await settle(d, list);
  assert.deepEqual(await replies(list), [{ ok: true, seq: 11 }, { ok: true, seq: 12 }]);
  assert.deepEqual(d.done, ["activation.start", "figure.move"]);
});

test("都没到服务器、对方动过：都不做，请玩家看一眼", async () => {
  const d = desk();
  d.seq = 11;
  // 第二步是看到对方那一步之后才点的，但第一步没做成，也不接着做。
  const list = [lost({ type: "activation.start" }), lost({ type: "figure.move" }, 11)];
  await settle(d, list);
  for (const r of await replies(list)) assert.deepEqual([r.ok, r.error], [false, CHANGED]);
  assert.deepEqual(d.done, []);
});

test("第一步做成了、第二步没到：桌面没再变就补做，对方动过就不做", async () => {
  for (const foe of [false, true]) {
    const d = desk();
    const list = [lost({ type: "activation.start" }), lost({ type: "figure.move" })];
    d.do(list[0].op);
    if (foe) d.seq++;
    await settle(d, list);
    const [first, second] = await replies(list);
    assert.deepEqual(first, { ok: true, seq: 11 });
    assert.equal(second.ok, !foe);
    assert.equal(d.done.length, foe ? 1 : 2);
  }
});

test("断线前已确认的步子算进去，不当成桌面有变化", async () => {
  const d = desk();
  d.seq = 12;
  const list = [lost({ type: "figure.move" })];
  await settle(d, list, 12);
  assert.equal((await list[0].reply).ok, true);
});

test("重发途中又断线：剩下的下次接着发，断线前做了的不重做", async () => {
  const d = desk();
  const list = [lost({ type: "a" }), lost({ type: "b" }), lost({ type: "c" })];
  // 第二步到了服务器，回话没回来。
  let sent = 0;
  const drop = async (op) => {
    const r = d.do(op);
    if (++sent === 2) throw new Error("断了");
    return r;
  };
  const left = await resend(list, -1, drop, () => false);
  assert.equal(left.length, 2);
  assert.deepEqual(await settle(d, left), []);
  assert.deepEqual((await replies(list)).map((r) => r.seq), [11, 12, 13]);
  assert.deepEqual(d.done, ["a", "b", "c"]);
});

test("没断线时发送出错，只有这一步失败，后面的照常", async () => {
  const d = desk();
  const list = [lost({ type: "a" }), lost({ type: "b" })];
  const send = async (op) => {
    if (op.type === "a") throw new Error("服务器出错");
    return d.do(op);
  };
  const failed = assert.rejects(list[0].reply, /服务器出错/);
  assert.deepEqual(await resend(list, -1, send, () => true), []);
  await failed;
  assert.equal((await list[1].reply).ok, true);
});

test("连点加减每一下各有各的号；已经有号的不换", () => {
  const op = { type: "tracker.adjust", trackerId: "t", delta: 1 };
  const ids = [withRequestId(op), withRequestId(op), withRequestId(op)].map((o) => o.requestId);
  assert.equal(new Set(ids).size, 3);
  assert.ok(ids.every(Boolean));
  assert.equal(op.requestId, undefined);
  assert.equal(withRequestId({ type: "choice.resolve", requestId: "r1" }).requestId, "r1");
});
