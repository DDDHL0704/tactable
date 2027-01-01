// 前后两份桌面差了什么、对方最后一步是哪一批、现在等不等我动。写法同 shopPrice.test.mjs。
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
const { along, diffMoments, footfalls, jumped, lastFoeStep, legs, resumed, slideOf, walkedTo } = await vite.ssrLoadModule("/src/table/moments.ts");
const { layBursts, stack } = await vite.ssrLoadModule("/src/table/bursts.ts");
const { bodiesGained, bodiesOf } = await vite.ssrLoadModule("/src/table/conditionHints.ts");
const { awaitingMe } = await vite.ssrLoadModule("/src/table/awaiting.ts");
const { campaignWaits } = await vite.ssrLoadModule("/src/campaign/activeChoices.ts");

const figure = (extra) => ({ id: "f1", groupId: "g1", owner: "p1", x: 1, y: 1, w: 1, h: 1, damage: 0, flags: {}, conditions: [], defeated: false, ...extra });
const door = (open) => ({ id: "v:3,1", kind: "door", open });
const view = (extra) => ({
  seq: 1, round: 1, mode: "skirmish", you: "p2", map: { id: "m", edges: [door(false)] }, figures: [figure()], tokens: [], rolls: [], log: [], groups: [], trackers: [], ...extra,
});
const log = (seq, seat, text) => ({ seq, batchId: `b${seq}`, at: "2026-01-01T00:00:00Z", seat, text, undone: false });

test("挪位、掉血、开门、换轮各算一处变化", () => {
  const m = diffMoments(view(), view({ seq: 2, round: 2, figures: [figure({ x: 3, damage: 2 })], map: { id: "m", edges: [door(true)] } }), 0);
  assert.deepEqual(m.moved.map((s) => [s.id, s.trail]), [["f1", [[-2, 0], [0, 0]]]]);
  // 数字冒在挨打时站的格子上。
  assert.deepEqual(m.marks.map((k) => [k.kind, k.text, k.x]), [["hurt", "-2", 1], ["come", "打开", 2.5]]);
  assert.deepEqual(m.doors.map((d) => d.edgeId), ["v:3,1"]);
  assert.equal(m.round, true);
});

test("同一步掷了骰子，掉血等骰子落定再冒", () => {
  const roll = { id: "r1", seq: 2, kind: "attack", dice: [{ dieId: "red", face: 0 }, { dieId: "red", face: 1 }] };
  const m = diffMoments(view(), view({ seq: 2, rolls: [roll], figures: [figure({ damage: 1 })] }), 0);
  assert.equal(m.roll, true);
  assert.equal(m.marks.length, 1);
  assert.ok(m.after >= 650);
});

test("头上冒的字：恢复、疲劳、状态来去、负伤、击败", () => {
  const kinds = (was, now) => diffMoments(view({ figures: [figure(was)] }), view({ seq: 2, figures: [figure(now)] }), 0)?.marks.map((k) => k.text ?? `${k.kind}:${k.conditionId}`);
  assert.deepEqual(kinds({ damage: 3, strain: 1 }, { damage: 1, strain: 0 }), ["+2", "疲劳 -1"]);
  assert.deepEqual(kinds({ strain: 0, conditions: ["stun"] }, { damage: 1, strain: 2, conditions: ["bleed"] }), ["-1", "疲劳 +2", "gain:bleed", "lose:stun"]);
  // 负伤翻面把伤害清零，不能写成恢复。
  assert.deepEqual(kinds({ damage: 5 }, { damage: 0, flags: { wounded: true } }), ["负伤"]);
  // 倒下的状态跟着没了，不一件件说。
  assert.deepEqual(kinds({ damage: 2, conditions: ["stun"] }, { damage: 4, defeated: true, x: null, y: null, conditions: [] }), ["-2", "击败"]);
});

test("打门、打坏物件：门上掉生命，摧毁写在原地；捡走的不算摧毁", () => {
  const edge = (damage, open = false) => ({ m: { id: "m", edges: [{ id: "v:3,1", kind: "door", open, health: open ? undefined : 4, damage: open ? undefined : damage }] } });
  const roll = (target) => ({ id: "r1", seq: 2, kind: "attack", dice: [], applied: true, target });
  const hit = diffMoments(view({ map: edge(1).m }), view({ seq: 2, map: edge(3).m }), 0);
  assert.deepEqual(hit.marks.map((k) => [k.text, k.x, k.y]), [["-2", 2.5, 1]]);
  const broken = diffMoments(view({ map: edge(1).m }), view({ seq: 2, map: edge(0, true).m, rolls: [roll({ kind: "door", id: "v:3,1" })] }), 0);
  assert.deepEqual(broken.marks.map((k) => k.text), ["摧毁"]);
  const box = { id: "k1", x: 2, y: 2, health: 3, damage: 0 };
  assert.deepEqual(diffMoments(view({ tokens: [box] }), view({ seq: 2, rolls: [roll({ kind: "token", id: "k1" })] }), 0).marks.map((k) => k.text), ["摧毁"]);
  assert.equal(diffMoments(view({ tokens: [box] }), view({ seq: 2 }), 0), null);
  // 打满伤害留在原地的，掉了多少和摧毁都说。
  assert.deepEqual(diffMoments(view({ tokens: [box] }), view({ seq: 2, tokens: [{ ...box, damage: 3, incapacitated: true }] }), 0).marks.map((k) => k.text), ["-3", "摧毁"]);
  // 受过伤的门是自己人开的：不算恢复，也不算摧毁。
  assert.deepEqual(diffMoments(view({ map: edge(1).m }), view({ seq: 2, map: edge(0, true).m }), 0).marks.map((k) => [k.kind, k.text]), [["come", "打开"]]);
});

test("同一枚的几件事一件接一件冒，记账用的状态不冒", () => {
  const marks = [{ id: "f1", kind: "hurt", text: "-2", x: 1, y: 1, w: 1, h: 1 }, { id: "f1", kind: "gain", conditionId: "stun", x: 1, y: 1, w: 1, h: 1 }, { id: "f2", kind: "gain", conditionId: "used", x: 2, y: 1, w: 1, h: 1 }];
  const defs = new Map([["stun", { id: "stun", name: "眩晕", color: "#8e6bd1", category: "harmful" }], ["used", { id: "used", name: "本回合用过", color: "#777" }]]);
  const list = layBursts(marks, defs, 1000, 650);
  assert.deepEqual(list.map((b) => b.text), ["-2", "眩晕"]);
  assert.equal(list[0].delay, 650);
  assert.ok(list[1].delay > list[0].delay);
  // 一行行往上摞；头上还有没散的，接着往上排。
  const up = stack([], list);
  assert.deepEqual(up.map((b) => b.row), [0, 1]);
  assert.deepEqual(stack(up, list).map((b) => b.row), [0, 1, 2, 3]);
  // 前面的散了、快散完了，就从最低一行再来。
  assert.deepEqual(stack(up, list.slice(0, 1).map((b) => ({ ...b, start: b.start + 1400 }))).map((b) => b.row), [0, 1, 0]);
  assert.deepEqual(stack(up, list.map((b) => ({ ...b, start: b.start + 5000 }))).map((b) => b.row), [0, 1, 0, 1]);
  // 斜着挨在一起的两枚：下面那枚第二行的“击败”和上面那枚第一行一样高，“负伤”就往上让一行；隔开的、窄的不让。
  const near = (x, y, texts) => texts.map(([kind, text], n) => ({ id: `${x},${y}`, kind, text, key: `${x},${y}:${n}`, color: null, x, y, w: 1, h: 1, start: 0, delay: n * 380, row: 0 }));
  const low = near(4, 5, [["hurt", "-6"], ["down", "击败"]]);
  assert.deepEqual(stack([], [...low, ...near(5, 4, [["hurt", "负伤"]])]).map((b) => b.row), [0, 1, 1]);
  assert.deepEqual(stack([], [...low, ...near(6, 4, [["hurt", "负伤"]])]).map((b) => b.row), [0, 1, 0]);
  assert.deepEqual(stack([], [...near(4, 5, [["hurt", "-6"]]), ...near(5, 5, [["hurt", "-2"]])]).map((b) => b.row), [0, 0]);
  // 没分好坏的内容包，状态都冒。
  assert.equal(layBursts(marks, new Map([...defs].map(([id, d]) => [id, { ...d, category: undefined }])), 1000, 0).length, 3);
});

test("同一个 seq 来两批：先得到专注，打完又去掉，两条字的键不重", () => {
  const defs = new Map([["focus", { id: "focus", name: "专注", color: "#46c07a", category: "beneficial" }]]);
  const mark = (kind) => [{ id: "f1", kind, conditionId: "focus", x: 1, y: 1, w: 1, h: 1 }];
  const gained = layBursts(mark("gain"), defs, 1000, 0);
  const both = stack(gained, layBursts(mark("lose"), defs, 1600, 0));
  assert.deepEqual(both.map((b) => b.text), ["专注", "专注解除"]);
  assert.equal(new Set(both.map((b) => b.key)).size, 2);
});

test("专注、隐匿、负伤在脚下有自己的形状，得到时扣一下、各响一声，去掉时不响", () => {
  const defs = new Map([["focus", { id: "focus", name: "Focus", nameZh: "专注", color: "#46c07a" }], ["hidden", { id: "hidden", name: "隐匿", color: "#6b7a90" }], ["stun", { id: "stun", name: "眩晕", color: "#8e6bd1" }]]);
  const on = (id, conditions, wounded) => bodiesOf({ id, conditions, flags: { wounded } }, defs);
  assert.deepEqual(on("f1", ["stun", "focus", "hidden"], true), ["wounded", "focused", "hidden"]);
  assert.deepEqual(on("f1", ["stun"], false), []);
  const at = (id, kind, conditionId, more) => ({ id, kind, conditionId, x: 1, y: 1, w: 1, h: 1, ...more });
  const marks = [at("f1", "gain", "focus", { delay: 200 }), at("f2", "gain", "focus", { delay: 600 }), at("f2", "gain", "stun"), at("f3", "lose", "hidden")];
  assert.deepEqual(layBursts(marks, defs, 0, 0).map((b) => b.fx), ["focused", "focused", undefined, undefined]);
  assert.deepEqual(bodiesGained(marks, defs), [{ body: "focused", delay: 200 }]);
  // 翻到负伤面也算一次。
  const hero = { id: "f9", x: 2, y: 2, w: 1, h: 1, damage: 9, strain: 0, conditions: [], flags: {} };
  const turned = diffMoments(view({ figures: [hero] }), view({ seq: 2, figures: [{ ...hero, damage: 0, flags: { wounded: true } }] }), 0);
  assert.deepEqual(bodiesGained(turned.marks, defs).map((b) => b.body), ["wounded"]);
});

test("聊天、重连后隔了几步、撤销，都不播", () => {
  assert.equal(diffMoments(view(), view(), 0), null);
  const hit = { figures: [figure({ damage: 2 })] };
  assert.equal(diffMoments(view(), view({ seq: 3, ...hit }), 0), null);
  assert.equal(diffMoments(view(), view({ seq: 2, ...hit, log: [log(2, "p1", "红方 撤销第 1 步")] }), 0), null);
});

test("对方最后一步跳过只说激活的记录，自己动过手就没有", () => {
  const lines = [log(1, "p1", "突击兵 1 移动到 (2,3)"), log(2, "p1", "结束激活，突击兵")];
  assert.deepEqual(lastFoeStep({ log: lines, rolls: [] }, "p2").summary, ["突击兵 1 移动到 (2,3)"]);
  assert.equal(lastFoeStep({ log: [...lines, log(3, "p2", "游击手 开始激活")], rolls: [] }, "p2"), null);
  assert.equal(lastFoeStep({ log: lines, rolls: [] }, null), null);
});

test("对方撤销：说撤了哪一句，骰面不带", () => {
  const said = (lines) => lastFoeStep({ log: lines, rolls: [] }, "p2")?.summary;
  const undone = { ...log(2, "p1", "突击兵 1 攻击 游击手 1，攻击骰 红 2、蓝 3"), undone: true };
  assert.deepEqual(said([log(1, "p2", "结束激活"), undone, log(3, "p1", "撤销第 2 步")]), ["撤销了：突击兵 1 攻击 游击手 1"]);
  // 太早的日志没带回来，就照原样写第几步。
  assert.deepEqual(said([log(3, "p1", "撤销第 2 步")]), ["撤销第 2 步"]);
  // 服务器标了撤的是第几步，就不看那句话怎么写。
  const back = { ...log(3, "p1", "红方 收回一步"), kind: "undo", undoneSeq: 2 };
  assert.deepEqual(said([undone, back]), ["撤销了：突击兵 1 攻击 游击手 1"]);
  assert.deepEqual(said([back]), ["红方 收回一步"]);
  assert.equal(jumped(view(), view({ seq: 2, log: [{ ...back, seq: 2 }] })), true);
  // 标成别的的，写得再像也不算撤销；只说进了状态阶段的不当成一步。
  assert.equal(jumped(view(), view({ seq: 2, log: [{ ...log(2, "p1", "撤销第 1 步"), kind: "round.start" }] })), false);
  assert.equal(said([{ ...log(2, "p1", "红方 收拾这一轮"), kind: "round.status" }]), undefined);
});

test("等不等我动：别人的待选不算，轮到自己和自己的待选才算", () => {
  const action = (extra) => ({ phase: "activation", activeSeat: "p1", available: [], waitingFor: "p1", choice: null, ...extra });
  assert.equal(awaitingMe(view({ action: action() })), null);
  assert.equal(awaitingMe(view({ action: action({ activeSeat: "p2" }) })), "轮到你");
  assert.equal(awaitingMe(view({ action: action({ choice: { optionCount: 2 } }) })), null);
  assert.equal(awaitingMe(view({ action: action({ choice: { optionCount: 2, id: "c1", kind: "attack.target" } }) })), "等你选目标");
  assert.equal(awaitingMe(view({ you: null, action: action({ activeSeat: "p2" }) })), null);
});

test("战役页：整备分谁先谁后，自己整备完接着能开任务算同一件事", () => {
  const camp = (extra) => ({ name: "c", activeRoomId: null, story: { you: "p1", choice: null, waitingFor: null, next: ["m1"] }, preparation: null, ...extra });
  const prep = (p1, p2) => ({ setupComplete: true, sideDeck: null, status: { p1, p2 } });
  const keys = (c, prepares = true, choosing = false) => campaignWaits(c, prepares, choosing).map((w) => [w.key, w.text]);
  assert.deepEqual(keys(camp({ preparation: prep("inProgress", "waiting") })), [["next", "轮到你整备"]]);
  assert.deepEqual(keys(camp({ preparation: prep("waiting", "inProgress") })), []);
  assert.deepEqual(keys(camp({ preparation: { setupComplete: true, sideDeck: null, status: null } })), [["next", "可以开任务"]]);
  // 下一关归英雄方选，指挥官方只是等。
  assert.deepEqual(keys(camp({ story: { you: "p1", choice: null, next: ["m1", "m2"], choicesBy: "p2" } })), []);
  // 英雄方才挑支线，指挥官方这时只是等。
  const deck = { setupComplete: true, status: null, sideDeck: { needsChoice: true, built: false } };
  assert.deepEqual(keys(camp({ preparation: deck })), []);
  assert.deepEqual(keys(camp({ preparation: deck, story: { you: "p2", choice: null, waitingFor: null, next: ["m1"] } })), [["next", "等你挑支线"]]);
  assert.deepEqual(keys(camp({ activeRoomId: "r" }), true, true).map((k) => k[0]), ["choice", "room"]);
});

const step = (x, y, w = 1, h = 1) => ({ x, y, w, h });
const walked = (path, extra) => ({ figureId: "f1", mode: "move", path, cost: path.length - 1, difficultExtra: 0, enemyExtra: 0, ...extra });

test("有路线就一格一格拐着走，双方拿到同一份记录看到的一样", () => {
  const path = [step(1, 1), step(1, 2), step(2, 3), step(3, 3)];
  for (const you of ["p1", "p2", null]) {
    const next = view({ you, seq: 2, figures: [figure({ x: 3, y: 3 })], log: [{ ...log(2, "p1", "移动"), movement: walked(path) }] });
    const [s] = diffMoments(view({ you }), next, 0).moved;
    assert.deepEqual(s.trail, [[-2, -2], [-2, -1], [-1, 0], [0, 0]]);
  }
});

test("没给路线、直接放置、已撤销的记录都走直线", () => {
  const to = { x: 4, y: 1 };
  const line = [[-3, 0], [0, 0]];
  assert.deepEqual(slideOf("f1", step(1, 1), { ...step(0, 0), ...to }).trail, line);
  assert.deepEqual(slideOf("f1", step(1, 1), { ...step(0, 0), ...to }, [walked([step(1, 1), step(4, 1)], { mode: "place" })]).trail, line);
  const next = view({ seq: 2, figures: [figure(to)], log: [{ ...log(2, "p1", "移动"), undone: true, movement: walked([step(1, 1), step(2, 2), step(4, 1)]) }] });
  assert.deepEqual(diffMoments(view(), next, 0).moved[0].trail, line);
});

test("中途停下来选过东西：走完时给的是整条路，只播还没走的那一段", () => {
  const whole = walked([step(1, 1), step(2, 1), step(3, 1), step(3, 2), step(3, 3)]);
  assert.deepEqual(slideOf("f1", step(3, 1), step(3, 3), [whole]).trail, [[0, -2], [0, -1], [0, 0]]);
  // 位置没变的那次推送不重走一遍。
  const last = view({ seq: 2, figures: [figure({ x: 3, y: 3 })], log: [{ ...log(2, "p1", "移动"), movement: whole }] });
  assert.equal(diffMoments(view({ figures: [figure({ x: 3, y: 3 })] }), last, 0), null);
});

test("大型棋子原地转向也算一步，按底座中心走", () => {
  const turn = walked([step(1, 1, 2, 1), step(1, 1, 1, 2), step(1, 2, 1, 2)]);
  assert.deepEqual(slideOf("f1", step(1, 1, 2, 1), step(1, 2, 1, 2), [turn]).trail, [[0.5, -1.5], [0, -1], [0, 0]]);
  // 左上角没动、只换了横竖，桌面上也算挪了。
  const flat = view({ figures: [figure({ w: 2 })] });
  const up = view({ seq: 2, figures: [figure({ h: 2 })], log: [{ ...log(2, "p1", "移动"), movement: walked([step(1, 1, 2, 1), step(1, 1, 1, 2)]) }] });
  assert.deepEqual(diffMoments(flat, up, 0).moved.map((s) => [s.id, s.trail]), [["f1", [[0.5, -0.5], [0, 0]]]]);
});

test("走得越远用时越长，但有上限；没走完又挪，从看到的位置接着走", () => {
  const far = (n) => slideOf("f1", step(0, 0), step(n, 0), [walked(Array.from({ length: n + 1 }, (_, i) => step(i, 0)))]);
  assert.ok(far(1).ms < far(4).ms);
  assert.ok(far(30).ms < 2000);
  const s = resumed(far(1), [-0.5, 0]);
  assert.deepEqual(s.trail, [[-1.5, 0], [-1, 0], [0, 0]]);
  assert.deepEqual(along(s, 0), [-1.5, 0]);
  assert.deepEqual(along(s, 1), [0, 0]);
  assert.equal(resumed(far(1), null).trail.length, 2);
});

test("撤销、隔了几步都要直接归位", () => {
  assert.equal(jumped(view(), view({ seq: 2, log: [log(2, "p1", "红方 撤销第 1 步")] })), true);
  assert.equal(jumped(view(), view({ seq: 4 })), true);
  assert.equal(jumped(view(), view({ seq: 2 })), false);
});

test("对方走过的路照拐的弯画，最后一段停在底座外沿", () => {
  const path = legs({ from: [0.5, 0.5], via: [[1.5, 0.5]], to: [1.5, 2.5], r: 0.5 });
  assert.deepEqual(path.map(({ x1, y1, x2, y2 }) => [x1, y1, x2, y2]), [[0.5, 0.5, 1.5, 0.5], [1.5, 0.5, 1.5, 2]]);
  assert.equal(legs({ from: [0.5, 0.5], to: [2.5, 0.5], r: 0 }).length, 1);
});

test("撤销后走过的路只留到棋子现在站的那格", () => {
  const path = [[0.5, 0.5], [1.5, 0.5], [1.5, 1.5]];
  assert.deepEqual(walkedTo(path, [1.5, 1.5]), path);
  assert.deepEqual(walkedTo(path, [1.5, 0.5]), [[0.5, 0.5], [1.5, 0.5]]);
  assert.deepEqual(walkedTo(path, [0.5, 0.5]), [[0.5, 0.5]]);
  assert.deepEqual(walkedTo(path, [4.5, 4.5]), [[0.5, 0.5], [4.5, 4.5]]);
});

test("落脚：每走进一格算一下，停在原地等的不算；没排时间的只有停下那一下", () => {
  assert.deepEqual(footfalls({ id: "f1", trail: [[-2, 0], [-1, 0], [-1, 0], [0, 0]], times: [0, 130, 400, 530], ms: 530 }), [130, 530]);
  assert.deepEqual(footfalls({ id: "f1", trail: [[-2, 0], [-2, 0], [0, 0]], times: [0, 200, 330], ms: 330 }), [330]);
  assert.deepEqual(footfalls({ id: "f1", trail: [[-2, 0], [0, 0]], ms: 300 }), [300]);
});
