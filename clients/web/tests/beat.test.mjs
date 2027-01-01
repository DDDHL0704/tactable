// 看清了结果，下一问才能点：几时放行、最晚多久、什么时候不等。写法同 play.test.mjs。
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
const { flipOf, newLines, PLAY_MAX, playOf } = await vite.ssrLoadModule("/src/table/play.ts");
const { Follower } = await vite.ssrLoadModule("/src/table/follow.ts");
const { caughtUp } = await vite.ssrLoadModule("/src/table/useFollow.ts");
const { cratesIn, nextCrate } = await vite.ssrLoadModule("/src/table/supply.ts");
const { undoTalk } = await vite.ssrLoadModule("/src/table/UndoAsk.tsx");
const { awaitingMe } = await vite.ssrLoadModule("/src/table/awaiting.ts");
const { missionView } = await vite.ssrLoadModule("/src/table/missionFixture.ts");
const { foeTurn, foeView } = await vite.ssrLoadModule("/src/table/foeFixture.ts");

/** 英雄方正在行动的那一桌；you 是哪一席在看。 */
const base = (you = "p2") => ({ ...missionView(you), rolls: [] });
const step = (v, seat, more = {}, batchId) => ({ ...v, seq: v.seq + 1, log: [...v.log, { seq: v.seq + 1, batchId: batchId ?? `b${v.seq + 1}`, at: "2026-12-31T00:00:00Z", seat, text: "一步", undone: false, ...more }] });
const crate = (cardId = "c-medkit") => ({ changes: [{ kind: "interact", figureId: "mf0", order: 1 }, { kind: "supply", figureId: "mf0", cardId, used: false, order: 2 }] });
const walk = (v, n) => {
  const f = v.figures.find((x) => x.id === "mf0");
  const path = Array.from({ length: n + 1 }, (_, i) => ({ x: f.x + i, y: f.y, w: f.w, h: f.h }));
  return { movement: { figureId: f.id, mode: "move", path, cost: n, difficultExtra: 0, enemyExtra: 0 } };
};
const moved = (v, n) => ({ ...step(v, "p2", walk(v, n)), figures: v.figures.map((f) => (f.id === "mf0" ? { ...f, x: f.x + n } : f)) });
const lines = (prev, next) => next.log.slice(prev.log.length);

function desk(t, first) {
  t.mock.timers.reset();
  t.mock.timers.enable({ apis: ["setTimeout"] });
  let now = 5000;
  const f = new Follower(first, () => {}, () => now, true);
  return { f, now: () => now, wait: (ms) => { for (let i = 0; i < ms; i += 10) { now += 10; t.mock.timers.tick(10); } } };
}
/** 从现在起过多久能点（毫秒）。 */
const until = ({ f, wait }) => { let n = 0; for (; !f.clear() && n < 5000; n += 10) wait(10); return n; };

test("牌翻完才算看见，掉血一露面就算；自己走的路不等，对方走到哪儿要看完", () => {
  const v = base(), foe = base("p1");
  const opened = step(v, "p2", crate());
  const play = playOf(v, opened, lines(v, opened));
  assert.deepEqual([play.clear, play.ms, flipOf(play, "c-medkit")], [560, 560, { at: 240, ms: 320 }]);
  assert.equal(flipOf(play, "c-flare"), null);
  // 真对局里箱子还要从地图上收走：和翻牌同一拍，先记哪个都不多等。
  for (const [remove, supply] of [[2, 3], [3, 2]]) {
    const taken = step(v, "p2", { changes: [{ kind: "interact", figureId: "mf0", order: 1 }, { kind: "token.remove", tokenId: "t1", order: remove }, { kind: "supply", figureId: "mf0", cardId: "c-medkit", order: supply }] });
    const both = playOf(v, taken, lines(v, taken));
    assert.deepEqual([both.clear, both.ms, flipOf(both, "c-medkit")], [560, 560, { at: 240, ms: 320 }]);
  }
  const hurt = step(v, "p1", { changes: [{ kind: "damage", figureId: "mf0", amount: 1, order: 1 }] });
  assert.equal(playOf(v, hurt, lines(v, hurt)).clear, 20);
  const mine = moved(v, 3), theirs = moved(foe, 3);
  assert.equal(playOf(v, mine, lines(v, mine)).clear, 0);
  assert.equal(playOf(foe, theirs, lines(foe, theirs)).clear, 390);
});

/** 我打了一下，打完 after 里的事才发生。 */
const shoot = (v, after = []) => {
  const b = v.figures.find((f) => f.id !== "mf0" && f.x !== null && !f.defeated);
  const roll = { id: "shot", seq: v.seq + 1, seat: "p2", kind: "attack", automatic: true, applied: true, attackerFigureId: "mf0", targetFigureId: b.id, target: { kind: "figure", id: b.id }, dice: [{ dieId: "red", pool: "attack", face: 1, rerolled: false }] };
  const row = (text, more) => ({ seq: v.seq + 1, batchId: "shot", at: "2026-12-31T00:00:00Z", seat: "p2", text, undone: false, ...more });
  const log = [row("掷骰", { rollId: "shot", order: 1 }), row("伤害", { changes: [{ kind: "damage", figureId: b.id, amount: 1, sourceFigureId: "mf0", order: 2 }] }), row("打完", { kind: "attack.result", rollId: "shot", order: 3 }), ...(after.length ? [row("之后", { changes: after })] : [])];
  return { ...v, seq: v.seq + 1, log: [...v.log, ...log], rolls: [...v.rolls, roll] };
};

test("跳过战斗画面：说过的那一下不再等，打完才发生的照旧等到自己那一刻", (t) => {
  const plain = desk(t, base());
  plain.f.push(shoot(plain.f.view));
  plain.wait(300);
  assert.equal(plain.f.clear(), false);
  plain.f.settle("别的骰卡");
  assert.equal(plain.f.clear(), false);
  plain.f.settle("shot");
  assert.equal(plain.f.clear(), true);
  plain.f.stop();
  for (const after of [[{ kind: "damage", figureId: "mf0", amount: 1, order: 4 }], [{ kind: "supply", figureId: "mf0", cardId: "c-medkit", used: false, order: 4 }]]) {
    const d = desk(t, base());
    d.f.push(shoot(d.f.view, after));
    const all = d.f.clearAt;
    d.wait(300);
    d.f.settle("shot");
    assert.deepEqual([d.f.clear(), d.f.clearAt], [false, all]);
    d.f.stop();
  }
});

test("开箱后还要选：开箱的一席先翻牌，答完不再翻；对方等答完才翻这一次", () => {
  const at = (v, used, more) => step(v, "p2", { changes: [{ kind: "interact", figureId: "mf0", order: 1 }, ...(used === null ? [] : [{ kind: "supply", figureId: "mf0", cardId: "c-medkit", used, order: 2 }])], ...more });
  const mine = base(), foe = base("p1");
  const asked = at(mine, undefined), told = at(mine, true);
  assert.deepEqual(flipOf(playOf(mine, asked, newLines(mine.log, asked.log)), "c-medkit"), { at: 240, ms: 320 });
  const after = playOf(asked, told, newLines(asked.log, told.log));
  assert.deepEqual([flipOf(after, "c-medkit"), after.clear], [null, 0]);
  const hidden = at(foe, null), shown = at(foe, true);
  assert.deepEqual(flipOf(playOf(hidden, shown, newLines(hidden.log, shown.log)), "c-medkit"), { at: 0, ms: 320 });
  // 后来的推送不再翻一次。
  const next = step(shown, "p2");
  assert.equal(flipOf(playOf(shown, next, newLines(shown.log, next.log)), "c-medkit"), null);
});

test("开箱：问话先到，牌翻完键才亮；两席各算各的，都不等谁关窗", (t) => {
  for (const you of ["p1", "p2"]) {
    const d = desk(t, base(you));
    if (you === "p2") d.f.tap();
    d.wait(100);
    const opened = step(d.f.view, "p2", crate());
    d.f.push(opened);
    assert.equal(d.f.view, opened);
    assert.equal(d.f.clear(), false);
    assert.equal(until(d), 560);
    // 没人关过窗，下一步照样往下放。
    d.wait(700);
    const next = step(opened, "p2");
    d.f.push(next);
    assert.equal(d.f.view, next);
    d.f.stop();
  }
});

test("从点下去算起，往返慢了就缩短，回包已经晚了就直接摆出来", (t) => {
  for (const [away, most] of [[100, 1200], [800, 1200], [1500, 1700]]) {
    const d = desk(t, base());
    d.f.tap();
    d.wait(away);
    d.f.push(step(d.f.view, "p2", crate()));
    const all = away + until(d);
    assert.ok(all <= most, `往返 ${away}，${all} 毫秒才能点`);
    d.f.stop();
  }
});

test("没做成的那一下不算在下一步头上；服务器补推的不重新计时", (t) => {
  const d = desk(t, base());
  d.f.tap();
  d.f.tap(false);
  d.wait(3000);
  d.f.push(step(d.f.view, "p1", crate()));
  assert.equal(until(d), 560);
  const e = desk(t, base("p1"));
  const one = step(e.f.view, "p2", {}, "same");
  e.f.push(one);
  e.wait(1000);
  // 同一批里晚一秒才补来的翻牌：剩下的一口气演完。
  e.f.push({ ...one, log: [...one.log, { ...one.log.at(-1), text: "补推", ...crate() }] });
  assert.ok(until(e) <= 120);
});

test("撤销、断线回来：键马上能点；断线时错过的那几箱记着不补", (t) => {
  const d = desk(t, base());
  const opened = step(d.f.view, "p2", crate());
  d.f.push(opened);
  assert.equal(d.f.clear(), false);
  const last = opened.log.length - 1;
  d.f.push({ ...opened, seq: opened.seq + 1, log: [...opened.log.map((l, i) => (i === last ? { ...l, undone: true } : l)), { ...opened.log[last], seq: opened.seq + 1, batchId: "undo", kind: "undo", text: "撤销", changes: undefined }] });
  assert.equal(d.f.clear(), true);
  assert.equal(d.f.landed, null);

  d.f.lose("offline", true);
  const back = step(d.f.live, "p1", crate("c-flare"));
  d.f.push(back);
  d.f.lose("offline", false);
  assert.deepEqual([d.f.clear(), d.f.landed, d.f.play], [true, back, null]);
});

test("对方攒到三步：旧的直接到位，只演最新一步，键跟着最新一步亮", (t) => {
  const d = desk(t, base("p1"));
  let v = d.f.view;
  for (let i = 0; i < 4; i++) d.f.push((v = moved(v, 1)));
  // 第一步在演，后面排了三步：跳到倒数第二步。
  assert.deepEqual([d.f.view.seq, d.f.left, d.f.rushed], [v.seq - 1, 1, v.seq - 1]);
  assert.equal(d.f.clear(), false);
  d.wait(40);
  assert.equal(d.f.view, v);
  assert.equal(d.f.play.moments.moved.length, 1);
});

test("跳过去的那几步里换过手的牌，跟着下一步一起演", (t) => {
  const d = desk(t, base("p1"));
  let v = d.f.view;
  const card = (cardId) => step(v, "p2", { changes: [{ kind: "cardMove", cardId, amount: 1, fromZoneId: "p2-deck", toZoneId: "p2-hand", order: 1 }] });
  d.f.push((v = moved(v, 1)));
  d.f.push((v = card("c-rush")));
  d.f.push((v = moved(v, 1)));
  d.f.push((v = card("c-cover")));
  assert.deepEqual([d.f.play, d.f.rushed], [null, v.seq - 1]);
  d.wait(40);
  assert.deepEqual(d.f.play.cues.filter((c) => c.kind === "cards").map((c) => [c.changes[0].cardId, c.at]), [["c-rush", 0], ["c-cover", 0]]);
});

test("该我动手了，再等就过点：前面没演完的不演了", (t) => {
  const d = desk(t, foeView("p2"));
  const [first, ...rest] = foeTurn(d.f.view);
  const done = rest.at(-1);
  d.f.push(first);
  d.wait(50);
  const mine = { ...first, action: done.action, activation: null, activationTurn: "p2" };
  assert.notEqual(awaitingMe(mine), null);
  const ask = { ...step(mine, "p1", { changes: [{ kind: "interact", figureId: "f1", order: 1 }, { kind: "supply", figureId: "f1", cardId: "x", order: 2 }] }) };
  d.f.push(ask);
  assert.ok(until(d) <= PLAY_MAX - 100);
  assert.equal(d.f.view, ask);
});

test("看完结果关掉面板，排着的下一步马上接上", (t) => {
  const d = desk(t, base("p1"));
  d.f.push(moved(d.f.view, 1));
  d.f.hold("stage", true);
  const next = moved(d.f.view, 1);
  d.f.push(next);
  d.wait(3000);
  assert.notEqual(d.f.view, next);
  d.f.hold("stage", false);
  d.wait(20);
  assert.equal(d.f.view, next);
});

test("在后台断线又连回来：错过的那几箱一样记着，切回来直接是最新的", (t) => {
  const d = desk(t, base());
  d.f.hold("away", true);
  d.f.lose("offline", true);
  const two = step(step(d.f.view, "p1", crate()), "p1", crate("c-flare"));
  d.f.push(two);
  d.f.lose("offline", false);
  d.f.hold("away", false);
  assert.deepEqual([d.f.view, d.f.landed, d.f.clear()], [two, two, true]);
  assert.equal(nextCrate(d.f.view.log, [], new Set(cratesIn(d.f.landed.log).map((c) => c.key))), null);
});

test("停在打完的结果上，对方又走一步再要撤销：请求马上看得到，答复照发，不先跳到最新", async (t) => {
  const d = desk(t, base("p1"));
  d.f.hold("stage", true);
  const next = moved(d.f.view, 1);
  d.f.push(next);
  d.f.push({ ...next, undoRequest: { requestId: "ask1", requester: "p2", targetId: "t1", summary: "回到第 9 步之前", steps: 1, seq: next.seq } });
  assert.equal(undoTalk(d.f.view, null), null);
  const ask = undoTalk(d.f.live, null);
  assert.deepEqual([ask.kind, ask.id], ["answer", "ask1"]);

  const sent = [];
  const send = caughtUp(d.f, async (op) => (sent.push(op.type), { ok: true }));
  await send({ type: "undo.answer", undoRequestId: ask.id, accept: true });
  assert.deepEqual([sent, d.f.behind], [["undo.answer"], true]);
  // 别的操作点的是旧样子，照旧先跳到最新，不发。
  assert.equal((await send({ type: "round.end" })).ok, false);
  assert.deepEqual([sent, d.f.behind], [["undo.answer"], false]);
});

test("减少动态：对方开箱的播报不占时间，跟着交给我的那一步马上到", (t) => {
  globalThis.window = { matchMedia: () => ({ matches: true }) };
  t.after(() => delete globalThis.window);
  const d = desk(t, base("p1"));
  const opened = step(d.f.view, "p2", crate());
  d.f.push(opened);
  const next = step(opened, "p2");
  d.f.push(next);
  d.wait(40);
  assert.deepEqual([d.f.view, d.f.clear()], [next, true]);
  d.f.stop();
});
