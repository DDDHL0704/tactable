// 新的演法：一份推送里新添了哪些战报、按什么先后演、演多久。写法同 moments.test.mjs。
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
const { cuesOf, landings, newLines, partsOf, PLAY_MAX, playOf, settled, thrownIn, WALK_MAX } = await vite.ssrLoadModule("/src/table/play.ts");
const { between, reshaped } = await vite.ssrLoadModule("/src/table/playMap.ts");
const { Follower } = await vite.ssrLoadModule("/src/table/follow.ts");
const { along, diffMoments, jumped } = await vite.ssrLoadModule("/src/table/moments.ts");
const { layBursts, unseen } = await vite.ssrLoadModule("/src/table/bursts.ts");
const { Throws } = await vite.ssrLoadModule("/src/table/throws.ts");
const { nextRecap } = await vite.ssrLoadModule("/src/table/recap.ts");
const { foeTurn, foeView } = await vite.ssrLoadModule("/src/table/foeFixture.ts");

const line = (seq, text, extra) => ({ seq, batchId: `b${seq}`, at: "2026-01-01T00:00:00Z", seat: "p1", text, undone: false, ...extra });
const cell = (x, y) => ({ x, y, w: 1, h: 1 });
const move = (path, extra) => ({ figureId: "f1", mode: "move", path: path.map(([x, y]) => cell(x, y)), cost: path.length - 1, difficultExtra: 0, enemyExtra: 0, ...extra });
const at = (x, y) => ({ figures: [{ id: "f1", ...cell(x, y) }] });
const brief = (cues) => cues.map((c) => (c.kind === "walk" ? `${c.from}-${c.to}` : c.kind === "change" ? c.changes.map((x) => `${x.kind} ${x.figureId ?? x.tokenId ?? x.doorId}`).join("+") : c.kind));

test("新战报：接在旧的后面，从头上掉了也对得上；重排的编号和撤销标记不影响", () => {
  const a = line(1, "甲", { order: 1 }), b = line(2, "乙"), c = line(3, "丙");
  assert.deepEqual(newLines([a, b], [a, b, c]), [c]);
  assert.deepEqual(newLines([a, b], [{ ...b, order: 1, undone: true }, c]), [c]);
  assert.deepEqual(newLines([], [a]), [a]);
  assert.deepEqual(newLines([a], [a]), []);
  // 两行一模一样时按最长的一段对。
  assert.deepEqual(newLines([a, b, b], [a, b, b, b]), [b]);
  // 一行都接不上：不猜，直接摆新的。
  assert.equal(newLines([a], [c]), null);
  assert.deepEqual(newLines([a], [a, { ...b, undone: true }]), []);
});

test("骰子：新骰卡、加骰、重掷才滚，重掷出同一面也滚；花电、结算不滚", () => {
  const die = (face, extra) => ({ dieId: "red", pool: "attack", face, rerolled: false, ...extra });
  const roll = (dice, rerolls = []) => ({ id: "r1", dice, steps: { rerolls } });
  assert.deepEqual(thrownIn([], [roll([die(1), die(2)])]), [{ rollId: "r1", dice: [0, 1], again: false }]);
  assert.deepEqual(thrownIn([roll([die(1)])], [roll([die(1), die(2)])]), [{ rollId: "r1", dice: [1], again: false }]);
  const again = { dieIndex: 1, fromFace: 2, toFace: 2 };
  assert.deepEqual(thrownIn([roll([die(1), die(2)])], [roll([die(1), die(2, { rerolled: true })], [again])]), [{ rollId: "r1", dice: [1], again: true }]);
  assert.deepEqual(thrownIn([roll([die(1), die(2)], [again])], [{ ...roll([die(1), die(2)], [again]), applied: true }]), []);
  // 检定没有逐步明细，看骰子自己记的。
  assert.deepEqual(thrownIn([{ id: "t", dice: [die(1)] }], [{ id: "t", dice: [die(1, { rerolled: true, rerollCount: 1 })] }]), [{ rollId: "t", dice: [0], again: true }]);
  // 几颗依次落，最后一颗正好在上限。
  assert.deepEqual([...landings({ rollId: "r1", dice: [0, 1, 2], again: false }).values()], [340, 380, 420]);
  assert.deepEqual([...landings({ rollId: "r1", dice: [2], again: true })], [[2, 280]]);
});

test("走到一半触发的先演，再接着走完；同一种变化落在几个人身上一起演", () => {
  const walk = line(2, "移动", { order: 1, movement: move([[1, 1], [2, 1], [3, 1], [4, 1]]) });
  const hit = line(2, "埋伏", { batchId: "b2", changes: [{ kind: "damage", figureId: "f1", amount: 1, pathIndex: 2, order: 2 }, { kind: "damage", figureId: "f2", amount: 1, order: 3 }, { kind: "damage", figureId: "f3", amount: 1, order: 4 }] });
  assert.deepEqual(brief(cuesOf([hit, walk], [], at(1, 1))), ["0-2", "damage f1", "2-3", "damage f2+damage f3"]);
  assert.deepEqual(brief(cuesOf([line(2, "放到", { order: 1, movement: move([[1, 1], [5, 5]], { mode: "place" }) })], [], at(1, 1))), ["put"]);
});

test("进账、交接、裁定还没画；翻牌在一边演。都不占时间，也不让走路停下来", () => {
  const extra = ["balance", "reveal", "actionTurn", "ruling"].map((kind, i) => ({ kind, order: 2 + i, pathIndex: 1 }));
  const walk = line(2, "移动", { order: 1, movement: move([[1, 1], [2, 1], [3, 1]]) });
  const hit = { kind: "damage", figureId: "f1", amount: 1, order: 9 };
  const cues = cuesOf([walk, line(2, "一串", { changes: [...extra, hit] })], [], at(1, 1));
  assert.deepEqual(brief(cues), ["0-2", "damage f1", "cards"]);
  assert.equal(cues[1].at, cues[0].ms);
  assert.deepEqual(cuesOf([line(2, "只有进账", { changes: extra })], [], at(1, 1)).map((c) => [c.kind, c.at, c.ms]), [["cards", 0, 0]]);
});

test("走到一半停下来等人选：先走到停的那一格，选完接着走，走过的不再走", (t) => {
  const f = base.figures.find((x) => x.x !== null && !x.defeated);
  const route = (n) => ({ figureId: f.id, mode: "move", path: Array.from({ length: n + 1 }, (_, i) => ({ x: f.x + i, y: f.y, w: f.w, h: f.h })), cost: n, difficultExtra: 0, enemyExtra: 0 });
  const seq = base.seq + 1;
  const go = (prev, x, movement, lines, extra) => ({ ...prev, seq, log: [...prev.log, ...lines], action: { ...base.action, choice: null, pendingMovement: movement }, figures: prev.figures.map((g) => (g.id === f.id ? { ...g, x: f.x + x } : g)), ...extra });
  const cues = (prev, next) => brief(playOf(prev, next, next.log.slice(prev.log.length)).cues);
  const hit = (n, order) => ({ changes: [{ kind: "damage", figureId: f.id, amount: 1, pathIndex: n, order }] });

  const first = go(base, 1, route(1), [line(seq, "开始移动"), line(seq, "埋伏", hit(1, 2))]);
  assert.deepEqual(cues(base, first), ["0-1", `damage ${f.id}`]);
  // 选完又走了两格，战报没添也照样演。
  const second = go(first, 3, route(3), []);
  assert.deepEqual(cues(first, second), ["1-3"]);
  const { f: q } = quick(t, first);
  q.push(second);
  assert.deepEqual(brief(q.play.cues), ["1-3"]);
  // 走完时战报给的是整条路；停在原地又问了一次的不走。
  const last = go(second, 4, undefined, [line(seq, "移动", { order: 1, movement: route(4) })]);
  assert.deepEqual(cues(second, last), ["3-4"]);
  assert.deepEqual(cues(second, go(second, 3, route(3), [line(seq, "跳过")])), []);
  // 半路上那一枪，先看打的结果再接着走。
  const shot = { id: "r9", kind: "attack", automatic: true, seq, seat: "p1", dice: [], applied: false };
  const aimed = { ...second, rolls: [...second.rolls, shot] };
  const done = go(aimed, 4, undefined, [line(seq, "没打中", { order: 5, rollId: "r9" }), line(seq, "移动", { order: 1, movement: route(4) })], { rolls: [...second.rolls, { ...shot, applied: true }] });
  const [result, ...rest] = partsOf(aimed, done);
  assert.deepEqual([result.figures.find((g) => g.id === f.id).x, result.log.at(-1).text, rest], [f.x + 3, "没打中", [done]]);
  assert.deepEqual([cues(aimed, result), cues(result, done)], [[], ["3-4"]]);
  // 一开始就没见过前半段（刚打开、断线回来）：从现在站的地方接着走。
  assert.deepEqual(playOf(second, last, last.log.slice(second.log.length)).moments.moved[0].trail[0], [-1, 0]);
});

test("走到了再问人：先放走路那一份，演完才摆出待选；收起结果才接着走", (t) => {
  const f = base.figures.find((x) => x.x !== null && !x.defeated);
  const path = [0, 1].map((i) => ({ x: f.x + i, y: f.y, w: f.w, h: f.h }));
  const pending = { figureId: f.id, mode: "move", path, cost: 1, difficultExtra: 0, enemyExtra: 0 };
  const calm = { ...base, action: { ...base.action, choice: null } };
  const stop = step(calm, "p1", "开始移动", { figures: calm.figures.map((g) => (g.id === f.id ? { ...g, x: f.x + 1 } : g)), action: { ...calm.action, choice: { id: "c1", kind: "attack.confirm" }, pendingMovement: pending } });
  const { f: q, wait } = quick(t, calm);
  q.push(stop);
  assert.deepEqual([brief(q.play.cues), q.view.action.choice, q.behind], [["0-1"], null, true]);
  const { play } = q;
  wait(1200);
  // 摆出待选不算新的一步：走路那一份的动画接着演完，不从头来。
  assert.deepEqual([q.view.action.choice.id, q.behind, q.play === play], ["c1", false, true]);
  // 打完接着走：面板还开着就不走。
  const shot = { id: "r9", kind: "attack", automatic: true, seq: stop.seq, seat: "p2", dice: [], applied: true };
  const last = { ...stop, rolls: [...stop.rolls, shot], log: [...stop.log, line(stop.seq, "没打中", { rollId: "r9" }), line(stop.seq, "移动", { movement: { ...pending, path: [...path, { ...path[1], x: f.x + 2 }] } })], figures: stop.figures.map((g) => (g.id === f.id ? { ...g, x: f.x + 2 } : g)), action: calm.action };
  const x = () => q.view.figures.find((g) => g.id === f.id).x;
  q.push(last);
  q.hold("stage", true);
  wait(3000);
  assert.equal(x(), f.x + 1);
  q.hold("stage", false);
  wait(600);
  assert.deepEqual([x(), brief(q.play.cues)], [f.x + 2, ["1-2"]]);
});

test("路上自动掷的检定：先走到那一格，再掷，看完再接着走；后面才受的伤不提前算", (t) => {
  const f = base.figures.find((x) => x.x !== null && !x.defeated);
  const calm = { ...base, action: { ...base.action, choice: null } };
  const move = { figureId: f.id, mode: "move", path: [0, 1, 2, 3].map((i) => ({ x: f.x + i, y: f.y, w: f.w, h: f.h })), cost: 3, difficultExtra: 0, enemyExtra: 0 };
  const seq = calm.seq + 1;
  const check = { id: "c9", kind: "test", test: { figureId: f.id }, automatic: true, seq, seat: "p1", dice: [{ dieId: "red", pool: "test", face: 1, rerolled: false }], applied: true };
  const hurt = (amount, pathIndex, order) => ({ changes: [{ kind: "damage", figureId: f.id, amount, pathIndex, order }] });
  const end = step(calm, "p1", "开始移动", {
    rolls: [...calm.rolls, check],
    figures: calm.figures.map((g) => (g.id === f.id ? { ...g, x: f.x + 3, damage: f.damage + 3 } : g)),
  });
  end.log.push(line(seq, "没通过", { order: 2, rollId: "c9" }), line(seq, "踩空", hurt(1, 1, 3)), line(seq, "埋伏", hurt(2, 2, 4)), line(seq, "移动", { order: 1, movement: move }));
  const parts = partsOf(calm, end);
  const mover = (v) => v.figures.find((g) => g.id === f.id);
  assert.deepEqual(parts.map((v) => [mover(v).x - f.x, mover(v).damage - f.damage, v.rolls.some((r) => r.id === "c9")]), [[1, 0, false], [1, 1, true], [3, 3, true]]);
  const cues = (a, b) => brief(playOf(a, b, b.log.slice(a.log.length)).cues);
  assert.deepEqual(cues(calm, parts[0]), ["0-1"]);
  assert.deepEqual(cues(parts[1], parts[2]), ["1-2", `damage ${f.id}`, "2-3"]);
  // 排着队也不跳过结果；没有路要走的检定还是一份。
  const { f: q, wait } = quick(t, calm);
  q.push(end);
  assert.deepEqual([mover(q.view).x, q.view.action.available, q.behind], [f.x + 1, [], true]);
  wait(1200);
  assert.ok(q.view.rolls.some((r) => r.id === "c9"));
  assert.equal(partsOf(calm, { ...end, log: [...calm.log, line(seq, "没通过", { rollId: "c9" })], figures: calm.figures }).length, 1);
  // 走到最后一格倒下：结果那一份里还站着。
  const dead = { ...end, figures: end.figures.map((g) => (g.id === f.id ? { ...g, x: null, y: null, defeated: true } : g)) };
  dead.log = end.log.map((l) => (l.text === "埋伏" ? { ...l, changes: [...l.changes, { kind: "defeat", figureId: f.id, pathIndex: 2, order: 5 }] } : l));
  assert.deepEqual(partsOf(calm, dead).map((v) => mover(v).x), [f.x + 1, f.x + 1, null]);
});

test("先受伤再治疗分两下；缺编号的旧记录照战报的顺序", () => {
  const changes = [{ kind: "heal", figureId: "f1", amount: 1, order: 2 }, { kind: "damage", figureId: "f1", amount: 3, order: 1 }];
  assert.deepEqual(brief(cuesOf([line(2, "", { changes })], [], at(1, 1))), ["damage f1", "heal f1"]);
  assert.deepEqual(brief(cuesOf([line(2, "", { changes: changes.map(({ order, ...c }) => c) })], [], at(1, 1))), ["heal f1", "damage f1"]);
});

test("再远的路、再多的事，一份推送也在 1.2 秒里演完", () => {
  const far = Array.from({ length: 12 }, (_, i) => [i, 1]);
  const [walk] = cuesOf([line(2, "", { order: 1, movement: move(far) })], [], at(0, 1));
  assert.ok(walk.ms <= WALK_MAX + 1);
  const changes = ["damage", "strain", "condition.add", "defeat", "deploy", "interact"].map((kind, i) => ({ kind, figureId: "f1", order: i + 2 }));
  const cues = cuesOf([line(2, "", { order: 1, movement: move(far) }), line(2, "", { changes })], [], at(0, 1));
  assert.equal(cues.length, 7);
  assert.ok(cues.at(-1).at + cues.at(-1).ms <= PLAY_MAX + 2);
  cues.slice(1).forEach((c, i) => assert.ok(Math.abs(c.at - cues[i].at - cues[i].ms) <= 2));
});

const base = foeView("p2");
/** 前后两份桌面、新添的战报，落到地图上是什么样。 */
const played = (lines, next, prev = base) => playOf(prev, { ...prev, seq: prev.seq + 1, log: [...prev.log, ...lines], ...next }, lines).moments;
const swap = (id, change) => ({ figures: base.figures.map((f) => (f.id === id ? { ...f, ...change } : f)) });

test("路上挨了打：走到那一格停住，字冒在那一格，再接着走", () => {
  const f = base.figures.find((x) => x.x !== null && !x.defeated);
  const path = [0, 1, 2, 3].map((i) => ({ x: f.x + i, y: f.y, w: f.w, h: f.h }));
  const lines = [line(base.seq + 1, "移动", { order: 1, movement: { figureId: f.id, mode: "move", path, cost: 3 } }), line(base.seq + 1, "埋伏", { changes: [{ kind: "damage", figureId: f.id, amount: 1, pathIndex: 2, order: 2 }] })];
  const m = played(lines, swap(f.id, { x: f.x + 3, damage: f.damage + 1 }));
  const [slide] = m.moved;
  assert.deepEqual(slide.trail.map(([x]) => x), [-3, -2, -1, -1, 0]);
  assert.equal(slide.times[3] - slide.times[2], 320);
  // 停着的那一段一直在那一格上。
  assert.deepEqual(along(slide, (slide.times[2] + 160) / slide.ms), [-1, 0]);
  assert.deepEqual(along(slide, 1), [0, 0]);
  const [hurt] = m.marks;
  assert.deepEqual([hurt.kind, hurt.text, hurt.x, hurt.delay], ["hurt", "-1", f.x + 2, slide.times[2]]);
});

test("走到半路被打倒：走到倒下的那一格，倒下那一刻才从图上拿掉", () => {
  const f = base.figures.find((x) => x.x !== null && !x.defeated);
  const path = [0, 1, 2].map((i) => ({ x: f.x + i, y: f.y, w: f.w, h: f.h }));
  const lines = [line(base.seq + 1, "移动", { order: 1, movement: { figureId: f.id, mode: "move", path, cost: 2 } }), line(base.seq + 1, "埋伏", { changes: [{ kind: "damage", figureId: f.id, amount: 9, pathIndex: 2, order: 2 }, { kind: "defeat", figureId: f.id, pathIndex: 2, order: 3 }] })];
  const m = played(lines, swap(f.id, { x: null, y: null, defeated: true }));
  assert.deepEqual(m.moved.map((s) => s.trail.map(([x]) => x)), [[-2, -1, 0]]);
  const { was } = m.marks.find((x) => x.kind === "down");
  assert.deepEqual([was.x, was.defeated, was.damage], [f.x + 2, false, f.damage + 9]);
});

test("先伤后治写两下；没写明细的（手动修正）还照前后的差写", () => {
  const [a, b] = base.figures.filter((x) => x.x !== null && !x.defeated);
  const lines = [line(base.seq + 1, "", { changes: [{ kind: "damage", figureId: a.id, amount: 3, sourceFigureId: b.id, order: 1 }, { kind: "heal", figureId: a.id, amount: 2, order: 2 }] })];
  const m = played(lines, { figures: base.figures.map((f) => (f.id === a.id ? { ...f, damage: f.damage + 1 } : f.id === b.id ? { ...f, strain: f.strain + 1 } : f)) });
  assert.deepEqual(m.marks.map((x) => `${x.id === a.id ? "a" : "b"} ${x.text}`), ["a -3", "a +2", "b 疲劳 +1"]);
  assert.ok(m.marks[1].delay >= m.marks[0].delay + 320);
  // 不是一次攻击打的：不画从谁飞过来的线，只在那一格落两边短刻。
  assert.equal(m.lights.filter((l) => l.line).length, 0);
  assert.deepEqual(m.marks.map((x) => x.fx), ["tick", undefined, undefined]);
});

test("开枪从开火的指向目标闪一道；面板里演过的那一下伤害只闪不写，重掷不再闪", () => {
  const [a, b] = base.figures.filter((x) => x.x !== null && !x.defeated);
  const die = { dieId: "red", pool: "attack", face: 1, rerolled: false };
  const roll = { id: "shot", seq: base.seq + 1, seat: "p1", kind: "attack", automatic: true, applied: true, attackerFigureId: a.id, targetFigureId: b.id, target: { kind: "figure", id: b.id }, measure: { distance: 3, los: true, ranged: true }, dice: [die] };
  const lines = [line(base.seq + 1, "攻击", { rollId: "shot", order: 1 }), line(base.seq + 1, "伤害", { changes: [{ kind: "damage", figureId: b.id, amount: 2, sourceFigureId: a.id, order: 2 }] })];
  const hurt = { figures: base.figures.map((f) => (f.id === b.id ? { ...f, damage: f.damage + 2 } : f)) };
  const m = played(lines, { ...hurt, rolls: [...base.rolls, roll] });
  assert.deepEqual(m.marks.map((x) => x.text), [""]);
  // 面板里落骰、抗电、格挡、结论一拍一拍出，地图上的血条等到结论那一刻才变。
  assert.deepEqual(m.marks.map((x) => [x.delay, x.was.id, x.was.damage, x.told.said]), [[1200, b.id, b.damage, true]]);
  const shot = m.lights.find((l) => l.line);
  assert.equal(shot.fx, "bolt");
  const melee = played(lines, { ...hurt, rolls: [...base.rolls, { ...roll, measure: { distance: 1, los: true, ranged: false } }] });
  assert.equal(melee.lights.find((l) => l.line).fx, "slash");
  // 没量过距离的、隔着墙的不画。
  for (const measure of [null, { distance: 3, los: false, ranged: true }]) assert.equal(played(lines, { ...hurt, rolls: [...base.rolls, { ...roll, measure }] }).lights.length, 0);
  const before = { ...base, rolls: [...base.rolls, { ...roll, applied: false }] };
  const again = played([line(base.seq + 1, "重掷", { rollId: "shot", order: 1 })], { rolls: [...base.rolls, { ...roll, applied: false, dice: [{ ...die, rerolled: true, rerollCount: 1 }] }] }, before);
  assert.equal(again.lights.length, 0);
});

test("打到一半自己付的、自己恢复的疲劳当拍就到账；别人让他受的和结论一起", () => {
  const [a, b] = base.figures.filter((x) => x.x !== null && !x.defeated);
  const roll = { id: "shot", seq: base.seq + 1, seat: "p1", kind: "attack", automatic: true, applied: true, attackerFigureId: a.id, targetFigureId: b.id, target: { kind: "figure", id: b.id }, dice: [{ dieId: "red", pool: "attack", face: 1, rerolled: false }] };
  const tired = (id, amount, order, sourceFigureId) => line(base.seq + 1, "疲劳", { changes: [{ kind: "strain", figureId: id, amount, order, sourceFigureId }] });
  const m = played([line(base.seq + 1, "攻击", { rollId: "shot", order: 1 }), tired(a.id, 1, 2, a.id), tired(b.id, 1, 3, a.id), line(base.seq + 1, "结论", { kind: "attack.result", rollId: "shot", order: 4 })], { rolls: [...base.rolls, roll] });
  assert.deepEqual(m.marks.map((x) => [x.id, x.told.said, x.told.seen]), [[a.id, true, true], [b.id, true, false]]);
});

test("出手从底座边上出去、到目标的近边为止；朝选中的那一格打，门只有薄薄一片", () => {
  const cell = (x, y, w = 1, h = 1) => ({ x, y, w, h });
  const near = (line, want) => line.flat().forEach((n, i) => assert.ok(Math.abs(n - want[i]) < 0.001, `${line} ≠ ${want}`));
  near(between(cell(0, 0), [4.5, 0.5], cell(4, 0)), [0.96, 0.5, 4.04, 0.5]);
  // 两格宽的目标，选的是远的那一格：还是停在它的近边。
  near(between(cell(0, 0), [5.5, 0.5], cell(4, 0, 2, 2)), [0.96, 0.5, 4.04, 0.5]);
  near(between(cell(2, 3), [2.5, 1], cell(2.44, 0.94, 0.12, 0.12)), [2.5, 3.04, 2.5, 1.02]);
  // 贴着打的还剩一点缝，叠着的没有。
  near(between(cell(0, 0), [1.5, 0.5], cell(1, 0)), [0.96, 0.5, 1.04, 0.5]);
  assert.equal(between(cell(0, 0), [1, 1], cell(0, 0, 2, 2)), null);
});

test("掉的血照来路画：爆炸、顺劈、状态、地形、疲劳溢出各有形状，别的和没写的是短刻；打坏的只画破角", () => {
  const [a, b, c] = base.figures.filter((x) => x.x !== null && !x.defeated);
  const roll = { id: "shot", seq: base.seq + 1, seat: "p1", kind: "attack", automatic: true, applied: true, attackerFigureId: a.id, targetFigureId: b.id, target: { kind: "figure", id: b.id }, measure: { distance: 3, los: true, ranged: true }, dice: [{ dieId: "red", pool: "attack", face: 1, rerolled: false }] };
  const hit = (id, order, more = {}) => line(base.seq + 1, "伤害", { changes: [{ kind: "damage", figureId: id, amount: 1, sourceFigureId: a.id, order, ...more }] });
  const marks = (more, id = c.id) => played([line(base.seq + 1, "攻击", { rollId: "shot", order: 1 }), hit(b.id, 2, { reason: "attack" }), hit(id, 3, more)], { rolls: [...base.rolls, { ...roll, steps: { rerolls: [], others: [{ figureId: c.id, label: "旁边的", damage: 1, reason: "blast" }] } }], figures: base.figures.map((f) => ({ ...f, damage: f.damage + Number(f.id === b.id) + Number(f.id === id) })) }).marks;
  const fx = (reason) => marks({ reason })[1].fx;
  assert.deepEqual(["blast", "cleave", "terrain", "overflow"].map(fx), ["arc", "hook", "spike", "spill"]);
  // 骰卡上写着爆炸，这一笔自己没写的也不猜。
  assert.deepEqual(["attack", "ability", "rule", undefined].map(fx), ["tick", "tick", "tick", "tick"]);
  // 挨了打的人同一步又被地形烫了一下：那一下不归战斗画面，照样写数。
  assert.deepEqual(marks({ reason: "terrain" }, b.id).map((x) => [x.text, x.fx]), [["", undefined], ["-1", "spike"]]);
  const [, sick] = marks({ reason: "condition", conditionId: "bleed" });
  assert.deepEqual([sick.fx, sick.ail, sick.conditionId, sick.text], ["ail", "bleed", undefined, "-1"]);
  const t = base.tokens[0];
  const smash = played([line(base.seq + 1, "砸坏", { changes: [{ kind: "damage", tokenId: t.id, amount: 2, order: 1 }, { kind: "token.destroy", tokenId: t.id, order: 2 }] })], { tokens: base.tokens.filter((x) => x !== t) });
  assert.deepEqual(smash.marks.map((x) => x.fx), [undefined, "chips"]);
  // 破角出来以前，东西还在原地。
  assert.equal(smash.marks[1].token, t);
});

test("状态掉的血写出是哪个状态、掉了几点，旁边是那个状态的小牌；认不出是哪个状态就落短刻，只写数", () => {
  const mark = { id: "a", kind: "hurt", text: "-1", fx: "ail", ail: "bleed", x: 0, y: 0, w: 1, h: 1, delay: 0 };
  const laid = (list) => layBursts([mark], new Map(list.map((c) => [c.id, c])), 0, 0).map((b) => [b.text, b.fx, b.ail]);
  assert.deepEqual(laid([{ id: "bleed", name: "流血", color: "#c00" }]), [["流血 -1", "ail", { color: "#c00", text: "流" }]]);
  assert.deepEqual(laid([]), [["-1", "tick", undefined]]);
});

test("疲劳涨满了才溢出来：服务器先记的掉血排到后面；没有涨的照旧", () => {
  const of = (...changes) => brief(cuesOf([line(1, "", { changes: changes.map((c, i) => ({ figureId: "f1", order: i + 1, ...c })) })], [], at(1, 1)));
  const hurt = (reason) => ({ kind: "damage", amount: 1, reason });
  const tired = { kind: "strain", amount: 2 };
  assert.deepEqual(of(hurt("overflow"), tired), ["strain f1", "damage f1"]);
  assert.deepEqual(of(hurt("condition"), tired), ["strain f1", "damage f1"]);
  assert.deepEqual([of(hurt("ability"), tired), of(hurt("overflow"), { ...tired, amount: -1 }), of(hurt("overflow"), { ...tired, figureId: "f2" })], [["damage f1", "strain f1"], ["damage f1", "strain f1"], ["damage f1", "strain f2"]]);
});

test("拿走的东西留到它那一拍，在原来那格收；没写明细的排在最后，露一面就能点", () => {
  const t = base.tokens[0];
  const gone = { tokens: base.tokens.filter((x) => x !== t) };
  const play = (changes, extra) => playOf(base, { ...base, seq: base.seq + 1, log: [...base.log, line(base.seq + 1, "拿走", { changes })], ...extra }, [line(base.seq + 1, "拿走", { changes })]);
  const f = base.figures.find((x) => x.x !== null && !x.defeated);
  const heal = { kind: "heal", figureId: f.id, amount: 1, order: 1 };
  const told = play([heal, { kind: "token.remove", tokenId: t.id, order: 2 }], gone);
  const pick = (p) => p.moments.marks.filter((m) => m.kind === "gone").map((m) => [m.token.id, m.fx, m.x, m.y, m.delay]);
  assert.deepEqual(pick(told), [[t.id, "shut", t.x, t.y, 320]]);
  // 有了自己的形状，不再另外框一下。
  assert.equal(told.moments.lights.length, 0);
  const quiet = play([heal], gone);
  assert.deepEqual(pick(quiet), [[t.id, "shut", t.x, t.y, 320]]);
  assert.deepEqual([quiet.ms, quiet.clear], [560, 340]);
  const [b] = layBursts(quiet.moments.marks.filter((m) => m.kind === "gone"), new Map(), 0, 0);
  // 被剧情盖着的，收起来才收。
  assert.deepEqual([unseen(b, false, 319), unseen(b, false, 320), unseen(b, true, 999)], [true, false, true]);
  // 原地换了一枚，是翻面，不是拿走。
  assert.deepEqual(pick(play([heal], { tokens: [...gone.tokens, { ...t, id: "other" }] })), []);
  // 占两格的一起收，只收一下。
  const two = { ...base, tokens: [...base.tokens, { ...t, id: "part", x: t.x + 1, attackTargetId: t.id }] };
  const both = playOf(two, { ...two, seq: two.seq + 1, ...gone, log: [...two.log, line(two.seq + 1, "拿走")] }, [line(two.seq + 1, "拿走")]);
  assert.deepEqual(both.moments.marks.map((m) => [m.token.id, m.fx, m.w]), [[t.id, "shut", 2], ["part", undefined, 1]]);
});

test("地形变了：排在别的后面，描变了的那几格，到那一刻以前照旧画；新翻开的板块不算", () => {
  assert.deepEqual(reshaped(["..~", "._#"], [".~~", "..x"]), [[1, 0], [2, 1]]);
  const flood = { ...base, map: { ...base.map, terrainOverrides: [{ trackerId: "w", minValue: 1, terrain: "x", cells: [[0, 0], [1, 0]] }] }, trackers: [...base.trackers, { id: "w", name: "水位", owner: null, value: 0 }] };
  const next = { ...flood, seq: flood.seq + 1, trackers: flood.trackers.map((t) => (t.id === "w" ? { ...t, value: 1 } : t)), log: [...flood.log, line(flood.seq + 1, "水漫上来了")] };
  const { moments, clear } = playOf(flood, next, [line(flood.seq + 1, "水漫上来了")]);
  const [m] = moments.marks;
  assert.deepEqual([m.kind, m.cells, m.terrain, m.delay, clear], ["ground", [[0, 0], [1, 0]], flood.map.terrain, 0, 20]);
});

test("地图和面板同一刻掉血：当场掷的等三拍，答完接着结算的等两拍；事情再多也只挤后半截", () => {
  const changes = (list) => list.map((kind, i) => ({ kind, figureId: `f${i}`, amount: 1, order: i + 2 }));
  const thrown = [{ rollId: "r", dice: [0], again: false }];
  const at0 = (kinds, dice) => cuesOf([line(2, "攻击", { rollId: "r", order: 1 }), line(2, "", { changes: changes(kinds) })], dice, at(1, 1), new Set(["r"])).filter((c) => c.kind === "change");
  assert.equal(at0(["damage"], thrown)[0].at, 1200);
  assert.equal(at0(["damage"], [])[0].at, 520);
  const many = at0(["damage", "strain", "condition.add", "defeat", "wound"], thrown);
  assert.equal(many[0].at, 1200);
  assert.ok(many.at(-1).at + many.at(-1).ms <= 1702);
});

test("血一笔一笔换：战斗画面说到结论，它说过的才换；打完又挨的那一下等自己的数字", () => {
  const [a, b] = base.figures.filter((x) => x.x !== null && !x.defeated);
  const roll = { id: "shot", seq: base.seq + 1, seat: "p1", kind: "attack", automatic: true, applied: true, attackerFigureId: a.id, targetFigureId: b.id, target: { kind: "figure", id: b.id }, dice: [{ dieId: "red", pool: "attack", face: 1, rerolled: false }], steps: { rerolls: [], others: [{ figureId: a.id, label: "自己", damage: 1, reason: "blast" }] } };
  const hit = (id, amount, order) => line(base.seq + 1, "伤害", { changes: [{ kind: "damage", figureId: id, amount, sourceFigureId: a.id, order }] });
  const lines = [line(base.seq + 1, "攻击", { rollId: "shot", order: 1 }), hit(b.id, 2, 2), hit(a.id, 1, 3), line(base.seq + 1, "打完", { kind: "attack.result", rollId: "shot", order: 4 }), hit(a.id, 2, 5)];
  const next = { ...base, seq: base.seq + 1, log: [...base.log, ...lines], rolls: [...base.rolls, roll], figures: base.figures.map((f) => (f.id === a.id ? { ...f, damage: f.damage + 3 } : f.id === b.id ? { ...f, damage: f.damage + 2 } : f)) };
  const play = playOf(base, next, lines);
  const { marks } = play.moments;
  assert.deepEqual(marks.map((x) => [x.was.id, x.was.damage, x.told.said]), [[b.id, b.damage, true], [a.id, a.damage, true], [a.id, a.damage + 1, false]]);
  const hurts = layBursts(marks, new Map(), 0, 0);
  const hidden = (held, now) => hurts.map((x) => unseen(x, held, now));
  // 画面还盖着：时刻过了也不先露。
  assert.deepEqual(hidden(true, 9999), [true, true, true]);
  settled(play, "shot");
  assert.deepEqual(hidden(true, 0), [false, false, true]);
  // 收起来以后，打完才挨的那一下等它的数字冒出来。
  assert.deepEqual([hidden(false, marks[2].delay - 1), hidden(false, marks[2].delay)], [[false, false, true], [false, false, false]]);
});

test("攻击带来的牌不归战斗画面说：说完结论它还在，也不让键多等", () => {
  const [a, b] = base.figures.filter((x) => x.x !== null && !x.defeated);
  const roll = { id: "shot", seq: base.seq + 1, seat: "p1", kind: "attack", automatic: true, applied: true, attackerFigureId: a.id, targetFigureId: b.id, target: { kind: "figure", id: b.id }, dice: [{ dieId: "red", pool: "attack", face: 1, rerolled: false }], modifiers: {} };
  const card = (order) => line(base.seq + 1, "牌", { changes: [{ kind: "cardMove", amount: 1, fromZoneId: "p1-deck", toZoneId: "p1-hand", order }] });
  const lines = [line(base.seq + 1, "攻击", { rollId: "shot", order: 1 }), card(2), line(base.seq + 1, "打完", { kind: "attack.result", rollId: "shot", order: 3 }), card(4)];
  const play = playOf(base, { ...base, seq: base.seq + 1, log: [...base.log, ...lines], rolls: [...base.rolls, roll] }, lines);
  assert.equal(play.told.size, 0);
  settled(play, "shot");
  assert.deepEqual([play.cues.map((c) => c.kind), play.clear], [["cards", "cards"], 0]);
});

test("检定没过掉的血归检定说，剧情接着带来的不归它说；路上挨的不归谁说", () => {
  const [a] = base.figures.filter((x) => x.x !== null && !x.defeated);
  const roll = { id: "c", seq: base.seq + 1, seat: "p1", kind: "test", automatic: true, applied: true, attackerFigureId: a.id, test: { required: 1, total: 0, passed: false }, dice: [{ dieId: "red", pool: "test", face: 0, rerolled: false }] };
  const hit = (order, more) => line(base.seq + 1, "伤害", { changes: [{ kind: "damage", figureId: a.id, amount: 1, order, ...more }] });
  const lines = [hit(1), line(base.seq + 1, "检定", { kind: "check.result", rollId: "c", order: 2 }), hit(3), line(base.seq + 1, "触发", { kind: "story.trigger", order: 4 }), hit(5)];
  const m = played(lines, { ...swap(a.id, { damage: a.damage + 3 }), rolls: [...base.rolls, roll] });
  assert.deepEqual(m.marks.map((x) => x.told?.said), [undefined, true, false]);
});

test("一把骰只滚一遍：滚完的、滚到一半收起的、掉出桌面的，再摆出来直接是结果", () => {
  const thrown = (...ids) => ({ at: 0, thrown: ids.map((rollId) => ({ rollId, dice: [0], again: false })) });
  const list = new Throws(), play = thrown("a", "b");
  const rolls = [{ id: "a" }, { id: "b" }];
  const a = list.show(play, "a", rolls);
  assert.equal(a.rollId, "a");
  assert.equal(list.show(play, "a", rolls), a);
  // 收起，再展开；接着轮到下一把。
  assert.deepEqual([list.show(play, null, rolls), list.show(play, "a", rolls)], [null, null]);
  const b = list.show(play, "b", rolls);
  list.done(b);
  assert.equal(list.show(play, "b", rolls), null);
  // 同一张骰卡又重掷了才再滚。
  const again = thrown("a", "free");
  assert.notEqual(list.show(again, "a", rolls).token, a.token);
  assert.equal(list.show(thrown(), "free", rolls), null);
  list.show(thrown("b"), null, rolls);
  assert.equal(list.show(null, "b", rolls), null);
});

test("直接放过去的在终点落下，不滑；换了行动的棋子框一下，换人回答不算", () => {
  const [a] = base.figures.filter((x) => x.x !== null && !x.defeated);
  const to = { x: a.x + 5, y: a.y, w: a.w, h: a.h };
  const m = played([line(base.seq + 1, "放到", { order: 1, movement: { figureId: a.id, mode: "place", path: [{ x: a.x, y: a.y, w: a.w, h: a.h }, to], cost: 0 } })], swap(a.id, { x: to.x }));
  assert.deepEqual([m.moved.length, m.placed], [0, [a.id]]);
  const action = { ...base.action, activationId: "n1", figureId: a.id };
  assert.equal(played([line(base.seq + 1, "开始激活")], { action }).lights.filter((l) => l.box).length, 1);
  assert.equal(played([line(base.seq + 1, "请求")], { action: { ...action, waitingFor: "p2" } }, { ...base, action }), null);
});

/** 新的演法的队列，时间自己拨。 */
function quick(t, first) {
  t.mock.timers.enable({ apis: ["setTimeout"] });
  let now = 1000;
  const f = new Follower(first, () => {}, () => now, true);
  return { f, wait: (ms) => { for (let i = 0; i < ms; i += 10) { now += 10; t.mock.timers.tick(10); } } };
}
/** 接在 v 后面的一步。 */
const step = (v, seat, text, extra) => ({ ...v, seq: v.seq + 1, log: [...v.log, line(v.seq + 1, text, { seat })], ...extra });

test("对方每一步演完、看清那句话就放下一步，最长 1.2 秒", (t) => {
  const first = foeView("p2");
  const steps = foeTurn(first);
  const { f, wait } = quick(t, first);
  steps.slice(0, 3).forEach((s) => f.push(s));
  assert.equal(f.view.seq, steps[0].seq);
  assert.ok(f.beat.ms >= 700 && f.beat.ms <= PLAY_MAX);
  assert.ok(f.play.moments.moved.length);
  wait(f.beat.ms + 20);
  assert.equal(f.view.seq, steps[1].seq);
  wait(6000);
  assert.equal(f.view.seq, steps[2].seq);
});

test("回答待选步数不变：添了战报就另算一步，聊天还是并进去", (t) => {
  const { f, wait } = quick(t, foeView("p2"));
  const a = step(f.view, "p1", "突击兵 1 移动 3 格");
  const b = { ...a, log: [...a.log, line(a.seq, "突击兵 1 恢复 2 点生命")] };
  const said = { ...b, chat: [{ at: "", seat: "p1", nickname: "朋友", text: "等我" }] };
  f.push(a);
  f.push(b);
  assert.equal(f.left, 1);
  f.push(said);
  assert.equal(f.left, 1);
  assert.equal(f.view.log.length, a.log.length);
  wait(1300);
  assert.equal(f.view, said);
  assert.match(f.beat.step.summary[0], /恢复/);
});

test("断线回来、切回这一页、撤销：直接摆最新的，不演也不攒", (t) => {
  const first = foeView("p2");
  const steps = foeTurn(first);
  const { f, wait } = quick(t, first);
  // 只差一步也不补演。
  f.lose("offline", true);
  f.push(steps[0]);
  assert.equal(f.view, steps[0]);
  assert.equal(f.play, null);
  assert.equal(diffMoments(first, f.view, 0), null);
  f.lose("offline", false);

  wait(50);
  f.push(steps[1]);
  assert.ok(f.play);
  f.push(steps[2]);
  assert.equal(f.left, 1);
  f.hold("away", true);
  wait(3000);
  assert.equal(f.view.seq, steps[1].seq);
  f.push(steps[3]);
  assert.equal(f.left, 0);
  f.hold("away", false);
  assert.equal(f.view, steps[3]);
  assert.equal(f.play, null);

  const back = { ...step(steps[3], "p1", "撤销第 6 步"), log: [...steps[3].log.map((l) => (l.seq === steps[3].seq ? { ...l, undone: true } : l)), line(steps[3].seq + 1, "撤销第 6 步", { kind: "undo" })] };
  f.push(back);
  assert.equal(f.play, null);
  assert.ok(jumped(steps[3], f.view));
});

test("看结果时对方走了很多步：前面的直接到位，停在下一次打完的攻击前面", (t) => {
  const { f, wait } = quick(t, foeView("p2"));
  f.hold("stage", true);
  const walk = (v, i) => step(v, "p1", `突击兵 1 移动到 ${i}`);
  let v = f.view;
  for (let i = 0; i < 4; i++) f.push((v = walk(v, i)));
  const before = v;
  const hit = step(v, "p1", "突击兵 1 攻击 游击手 1", { rolls: [...v.rolls, { id: "new", seq: v.seq + 1, seat: "p1", kind: "attack", automatic: true, applied: true, dice: [{ dieId: "red", pool: "attack", face: 1, rerolled: false }] }] });
  f.push((v = hit));
  f.push((v = walk(v, 9)));
  assert.equal(f.view.seq, before.seq);
  assert.equal(f.play, null);
  assert.equal(f.left, 2);
  f.hold("stage", false);
  // 真桌面上这时面板打开，又把队列停住。
  wait(40);
  assert.equal(f.view.seq, hit.seq);
  assert.ok(f.play);
  // 点“跳过”照样到最新。
  f.skip();
  assert.equal(f.view, v);
  assert.equal(f.play, null);
});

test("排队的开门从放出来那一刻开始演", (t) => {
  const first = foeView("p2");
  const { f, wait } = quick(t, { ...first, map: { ...first.map, edges: [...first.map.edges, { id: "h:0,0", kind: "door", open: false }] } });
  const a = step(f.view, "p1", "突击兵 1 移动 3 格");
  f.push(a);
  f.push(step(a, "p1", "突击兵 1 开门", { map: { ...a.map, edges: a.map.edges.map((e) => (e.id === "h:0,0" ? { ...e, open: true } : e)) } }));
  wait(1300);
  const { moments } = f.play;
  assert.equal(moments.doors.length, 1);
  assert.equal(moments.doors[0].at, moments.at);
  assert.ok(moments.at > 1600);
});

test("上一份画得慢，下一份就晚一点起步，最多晚 0.2 秒", (t) => {
  const { f, wait } = quick(t, base);
  const mine = (v) => step(v, v.you, "移动", { figures: v.figures.map((x, i) => (i ? x : { ...x, damage: x.damage + 1 })) });
  const a = mine(base);
  f.push(a);
  const first = f.play;
  assert.equal(first.at, 1000);
  wait(150);
  f.drew(first);
  f.push(mine(a));
  assert.equal(f.play.at, 1150 + 150);
  wait(900);
  f.drew(f.play);
  f.push(mine(f.view));
  assert.equal(f.play.at, 2050 + 200);
});

test("我自己动手马上演，不排队", (t) => {
  const { f } = quick(t, foeView("p2"));
  const mine = step(f.view, "p2", "游击手 1 开门");
  f.push(mine);
  assert.equal(f.view, mine);
  assert.equal(f.beat, null);
  f.stop();
});

test("换轮只报第几回合；进状态阶段、断线补上来的不报", () => {
  const v = (extra) => ({ seq: 1, round: 1, initiative: "p1", mode: "campaign", map: { id: "m" }, phase: "activation", figures: [], zones: [], trackers: [{ id: "threat", value: 2 }], log: [], groups: [], ...extra });
  const said = { view: v(), base: v(), recap: null };
  assert.equal(nextRecap(said, v({ seq: 2, phase: "status", trackers: [{ id: "threat", value: 6 }] }), true).recap, null);
  const next = nextRecap(said, v({ seq: 2, round: 2 }), true);
  assert.deepEqual([next.recap.round, next.recap.threat], [2, null]);
  // 报着的时候来了别的，接着报。
  assert.equal(nextRecap(next, v({ seq: 3, round: 2 }), true).recap, next.recap);
  assert.equal(nextRecap(said, v({ seq: 5, round: 2 }), true).recap, null);
});

test("开箱：箱子那一格弹一次锁扣，收走时不再来一遍；没说是哪个箱子的不猜，别的互动照旧是一个框", () => {
  const crate = base.tokens[0];
  const gone = { tokens: base.tokens.filter((t) => t.id !== crate.id) };
  const supply = { kind: "supply", figureId: "f1", cardId: "c1" };
  const boxes = (changes, extra) => (played([line(base.seq + 1, "互动", { changes: changes.map((c, i) => ({ ...c, order: i + 1 })) })], extra)?.lights ?? []).filter((l) => l.box).map((l) => l.fx);
  assert.deepEqual(boxes([{ kind: "interact", tokenId: crate.id }, supply, { kind: "token.remove", tokenId: crate.id }], gone), ["lid"]);
  assert.deepEqual(boxes([{ kind: "interact", tokenId: crate.id }]), [undefined]);
  assert.deepEqual(boxes([supply, { kind: "interact", tokenId: "没有这个" }]), []);
});
