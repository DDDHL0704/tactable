// 激活圆点、比分、场景计数器、桌上的标记和门只展示：哪些能随手点、哪些收进“手动修正”、写理由时接着点怎么算。写法同 cardRow.test.mjs。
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
const { actionsFix, fixableTrackers, fixKey, freelyCounted, freeObjects, settledByRules, trackerFix, withReason } = await vite.ssrLoadModule("/src/table/manual.ts");

const tracker = (id, owner = null, more = {}) => ({ id, name: id, owner, value: 0, ...more });
const scenario = {
  trackers: [
    { id: "alarm", perSeat: false },
    { id: "supply", perSeat: true },
    { id: "held", perSeat: true, controlledTokenDefIds: ["t-crate"] },
    { id: "lead", perSeat: true, bonus: { per: {} } },
    { id: "favor", perSeat: true, bonus: {} },
  ],
};
const trackers = [
  tracker("vp-p1", "p1"), tracker("vp-p2", "p2"), tracker("control-p1", "p1"), tracker("alarm"),
  tracker("supply-p1", "p1"), tracker("supply-p2", "p2"), tracker("held-p1", "p1"),
  tracker("lead-p1", "p1", { bonus: true }), tracker("favor-p1", "p1", { bonus: true }), tracker("9f3c", "p1"),
];
const room = (more = {}) => ({ mode: "skirmish", you: "p1", trackers, ...more });
const ids = (view) => fixableTrackers(view, scenario).map((t) => t.id);
const free = (view) => trackers.filter((t) => freelyCounted(view, t, scenario)).map((t) => t.id);

test("主界面上能随手加减的只剩自己建的计数器", () => {
  assert.deepEqual(free(room()), ["9f3c"]);
  assert.deepEqual(free(room({ you: null })), []);
});

test("自己的胜利分、额外分和场景计数器在“手动修正”里改，随时重算的不给改", () => {
  assert.deepEqual(ids(room()), ["vp-p1", "alarm", "supply-p1", "favor-p1"]);
  assert.deepEqual(ids(room({ you: "p2" })), ["vp-p2", "alarm", "supply-p2"]);
  assert.deepEqual(ids(room({ you: null })), []);
});

test("自由桌面照旧点了就生效，“手动修正”里不重复列", () => {
  assert.deepEqual(free(room({ freeSetup: true })), ["vp-p1", "supply-p1", "favor-p1", "9f3c"]);
  assert.deepEqual(ids(room({ freeSetup: true })), ["alarm", "favor-p1"]);
});

test("战役的威胁值和等级只有指挥官方能改", () => {
  const campaign = (you) => ({ mode: "campaign", you, trackers: [tracker("threat", "p1"), tracker("threat-level", "p1"), tracker("signal")] });
  assert.deepEqual(fixableTrackers(campaign("p1"), undefined).map((t) => t.id), ["threat", "threat-level", "signal"]);
  assert.deepEqual(fixableTrackers(campaign("p2"), undefined).map((t) => t.id), ["signal"]);
});

test("场景计数器不能删，自己建的能删", () => {
  assert.equal(settledByRules(tracker("supply-p1", "p1"), scenario), true);
  assert.equal(settledByRules(tracker("9f3c", "p1"), scenario), false);
});

test("写理由时接着点同一个计数器就累加，抵消了就不用改", () => {
  const vp = { ...tracker("vp-p1", "p1"), name: "胜利分" };
  const one = trackerFix(vp, 1);
  assert.equal(one.label, "胜利分加 1");
  const two = trackerFix(vp, 1, one.op);
  assert.deepEqual(two, { label: "胜利分加 2", op: { type: "tracker.adjust", trackerId: "vp-p1", delta: 2 } });
  assert.equal(trackerFix(vp, -1, one.op), null);
  assert.equal(trackerFix(vp, -1, trackerFix(tracker("alarm"), 1).op).label, "胜利分减 1");
});

test("剩余行动只能改成 0 到 2，改回原数就不用改", () => {
  assert.deepEqual(actionsFix(1, 1), { label: "剩余行动改成 2", op: { type: "activation.setActions", actionsLeft: 2 } });
  assert.equal(actionsFix(0, -1), null);
  assert.equal(actionsFix(1, -1, actionsFix(1, 1).op), null);
  assert.equal(actionsFix(0, 1, actionsFix(0, 1).op).op.actionsLeft, 2);
});

test("标记和门只有自由桌面和没有剧本的战役能随手改", () => {
  assert.equal(freeObjects({ mode: "skirmish", freeSetup: true }), true);
  assert.equal(freeObjects({ mode: "campaign", story: null }), true);
  assert.equal(freeObjects({ mode: "skirmish" }), false);
  assert.equal(freeObjects({ mode: "campaign", story: {} }), false);
});

test("标记和门的修正理由写在 correction，剧本里标记怎么没的照旧写在 reason", () => {
  const remove = { type: "token.remove", tokenId: "t1", reason: "claimed" };
  assert.deepEqual(withReason({ label: "", op: remove }, "点错了"), { ...remove, correction: "点错了" });
  const flip = { type: "token.flip", tokenId: "t1", seq: 7 };
  assert.deepEqual(withReason({ label: "", op: flip }, "点错了"), { ...flip, correction: "点错了" });
  const move = { type: "token.move", tokenId: "t1", x: 2, y: 3 };
  assert.deepEqual(withReason({ label: "", op: move }, "放错了"), { ...move, correction: "放错了" });
  for (const op of [{ type: "door.toggle", doorId: "d1", seq: 7 }, { type: "door.destroy", target: { kind: "door", id: "d1" } }])
    assert.deepEqual(withReason({ label: "", op }, "点错了"), { ...op, correction: "点错了" });
  const score = { type: "tracker.adjust", trackerId: "vp-p1", delta: 1 };
  assert.deepEqual(withReason({ label: "", op: score }, "记漏了"), { ...score, reason: "记漏了" });
});

test("接着调同一项，写了一半的理由留着；换一项就清掉", () => {
  const adjust = (trackerId, delta) => fixKey({ type: "tracker.adjust", trackerId, delta });
  assert.equal(adjust("threat", -1), adjust("threat", -2));
  assert.notEqual(adjust("threat", -1), adjust("threat-level", -1));
  assert.equal(fixKey({ type: "activation.setActions", actionsLeft: 0 }), fixKey({ type: "activation.setActions", actionsLeft: 2 }));
  assert.notEqual(fixKey({ type: "activation.setActions", actionsLeft: 0 }), adjust("threat", -1));
  // 换个落点还是挪同一枚；桌面序号变了也不算换。
  assert.equal(fixKey({ type: "token.move", tokenId: "t1", x: 1, y: 1, seq: 3 }), fixKey({ type: "token.move", tokenId: "t1", x: 2, y: 5, seq: 4 }));
  assert.notEqual(fixKey({ type: "token.remove", tokenId: "t1", reason: "claimed" }), fixKey({ type: "token.remove", tokenId: "t1", reason: "destroyed" }));
});
