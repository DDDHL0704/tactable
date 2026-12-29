// 换轮时说清变了什么：哪一步该说、说的数对不对。写法同 moments.test.mjs。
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
const { firstLook, isPlain, nextRecap } = await vite.ssrLoadModule("/src/table/recap.ts");
const { foeTurn, foeView } = await vite.ssrLoadModule("/src/table/foeFixture.ts");

/** 一步步放过去，每一步说了什么。 */
const play = (first, steps) => {
  let was = { view: first, base: first, recap: null };
  return steps.map((v) => {
    was = nextRecap({ ...was, recap: null }, v);
    return was.recap;
  });
};

test("战役换轮说两次：打完说加了多少威胁、谁的牌就绪，开始说谁先手、增援了谁", () => {
  const first = foeView("p2", "round");
  const [end, deploy, start] = play(first, foeTurn(first, "round"));
  assert.deepEqual([end.at, end.round, end.first], ["end", 2, null]);
  assert.deepEqual(end.threat, { from: 3, to: 5 });
  assert.deepEqual(end.ready, [{ seat: "p1", defIds: ["c-cover"] }]);
  assert.deepEqual(end.arrivals, []);
  // 部署那一步有自己的播报，不在这里说。
  assert.equal(deploy, null);
  assert.deepEqual([start.at, start.round, start.first], ["start", 3, "p2"]);
  // 部署花掉的威胁不当成换轮的变化；打完那次说过的牌不再说一遍。
  assert.equal(start.threat, null);
  assert.deepEqual(start.arrivals.map((a) => [a.owner, a.n]), [["p1", 2], ["p1", 1]]);
  assert.deepEqual(start.ready.map((r) => [r.seat, r.defIds.length]), [["p2", 2]]);
});

test("轮末要先选几件事时，中间那几步不算新的起点", () => {
  const first = foeView("p2", "round");
  const [end] = foeTurn(first, "round");
  // 先停下来问，再加威胁进状态阶段。
  const asking = { ...first, seq: first.seq + 1, statusStarting: true, zones: end.zones };
  const [none, said] = play(first, [asking, { ...end, seq: first.seq + 2, statusStarting: false }]);
  assert.equal(none, null);
  assert.deepEqual(said.ready, [{ seat: "p1", defIds: ["c-cover"] }]);
});

test("遭遇战换轮说新的先手和双方的牌；上一步已经记的分不重复算", () => {
  const first = foeView("p1", "score");
  const [score, start] = play(first, foeTurn(first, "score"));
  assert.equal(score, null);
  assert.deepEqual([start.at, start.round, start.first, start.threat], ["start", 3, "p2", null]);
  assert.deepEqual(start.scores, []);
  assert.deepEqual(start.ready.map((r) => r.seat), ["p1", "p2"]);
  // 记分和换轮在同一步里推过来，就写在换轮这一次。
  const both = foeTurn(first, "score").at(-1);
  const [one] = play(first, [{ ...both, seq: first.seq + 1 }]);
  assert.deepEqual(one.scores, [{ seat: "p1", from: 7, to: 10 }, { seat: "p2", from: 4, to: 9 }]);
});

test("轮末正说着就撤销：不再说，桌面退回去重新记；再打完一次照样说得对", () => {
  const first = foeView("p2", "round");
  const [end] = foeTurn(first, "round");
  const undo = (v, back) => ({ ...back, seq: v.seq + 1, log: [...back.log, { seq: v.seq + 1, batchId: "undo", at: "2026-01-01T00:00:00Z", seat: "p1", text: `红方 撤销第 ${v.seq} 步`, undone: false }] });
  const saying = nextRecap({ view: first, base: first, recap: null }, end);
  assert.equal(saying.recap.at, "end");
  const back = undo(end, first);
  const cleared = nextRecap(saying, back);
  assert.equal(cleared.recap, null);
  assert.equal(cleared.base, back);
  // 撤销之后又打完：还是从 3 加到 5，不是从 5 开始。
  const again = nextRecap(cleared, { ...end, seq: back.seq + 1, log: [...back.log, { ...end.log.at(-1), seq: back.seq + 1 }] });
  assert.deepEqual([again.recap.at, again.recap.threat], ["end", { from: 3, to: 5 }]);
  // 断线时撤的，回来只看到隔了几步、桌面还在激活。
  assert.equal(nextRecap(saying, { ...first, seq: end.seq + 5 }).recap, null);
  // 断线跳到了更高的回合，照旧补一句第几回合。
  const later = nextRecap(saying, { ...first, round: 3, seq: end.seq + 5 }).recap;
  assert.deepEqual([later.at, later.round], ["start", 3]);
  // 只报第几回合的，被攻击打断就算说完；写着威胁加了多少的，等面板收起再说。
  assert.deepEqual([isPlain(later), isPlain(saying.recap)], [true, false]);
  // 只是断线补上来，还在这一轮末尾，没说完的接着说。
  assert.equal(nextRecap(saying, { ...end, seq: end.seq + 3 }).recap, saying.recap);
});

test("撤销换轮不说；断线补上来的只报第几回合，不把几轮的变化算成一次", () => {
  const first = foeView("p2", "round");
  const steps = foeTurn(first, "round");
  const last = steps.at(-1);
  assert.equal(play(last, [{ ...steps[1], seq: last.seq - 1 }])[0], null);
  const [caught] = play(first, [{ ...last, seq: first.seq + 9 }]);
  assert.deepEqual([caught.round, caught.first, caught.threat, caught.arrivals, caught.ready], [3, "p2", null, [], []]);
});

test("开局还没摆完就关了简报：摆完才报第几回合，只报一次", () => {
  const first = foeView("p2", "round");
  const asking = (n, choice) => ({ ...first, seq: first.seq + n, action: { ...first.action, choice } });
  const start = { view: asking(0, { kind: "x" }), base: first, recap: null, due: true };
  const still = nextRecap(start, asking(1, { kind: "y" }));
  assert.deepEqual([still.recap, still.due], [null, true]);
  const done = nextRecap(still, asking(2, null));
  assert.deepEqual([done.recap.at, done.recap.round, Boolean(done.due)], ["start", first.round, false]);
  assert.equal(nextRecap({ ...done, recap: null }, asking(3, null)).recap, null);
});

test("开局没摆完时刷新：摆完照样报一次；有人激活过、换过轮再进来就不报", () => {
  const first = { ...foeView("p2", "round"), mode: "campaign", round: 1, activation: null };
  const fresh = { ...first, groups: first.groups.map((g) => ({ ...g, activated: false, activationsUsed: 0 })) };
  const asking = (v, choice) => ({ ...v, action: { ...v.action, choice } });
  const start = firstLook(asking(fresh, { kind: "x" }));
  assert.deepEqual([start.recap, start.due], [null, true]);
  assert.equal(nextRecap(start, { ...asking(fresh, null), seq: fresh.seq + 1 }).recap.round, 1);
  const used = { ...fresh, groups: fresh.groups.map((g, i) => (i ? g : { ...g, activationsUsed: 1 })) };
  for (const v of [asking(fresh, null), asking(used, { kind: "x" }), asking({ ...fresh, round: 2 }, { kind: "x" })]) assert.equal(firstLook(v).due, false);
});
