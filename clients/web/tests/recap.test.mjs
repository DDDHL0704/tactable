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
const { nextRecap } = await vite.ssrLoadModule("/src/table/recap.ts");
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

test("撤销换轮不说；断线补上来的只报第几回合，不把几轮的变化算成一次", () => {
  const first = foeView("p2", "round");
  const steps = foeTurn(first, "round");
  const last = steps.at(-1);
  assert.equal(play(last, [{ ...steps[1], seq: last.seq - 1 }])[0], null);
  const [caught] = play(first, [{ ...last, seq: first.seq + 9 }]);
  assert.deepEqual([caught.round, caught.first, caught.threat, caught.arrivals, caught.ready], [3, "p2", null, [], []]);
});
