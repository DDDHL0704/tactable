// 任务结算的账：一笔只列一次，手动改过的单列。写法同 finishList.test.mjs。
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
const { askedGrant, assigned, extraNotes, nextGrant, recipientsOf, summed, tellsMore, payout } = await vite.ssrLoadModule("/src/campaign/payout.ts");

const xp = (heroId, value) => ({ name: "经验值", group: heroId, value, resource: "xp", heroId });
const credits = (value) => ({ name: "信用点", value, resource: "credits" });
const side = (values = [], items = []) => ({ values, items });
const before = { p1: side([{ name: "影响力", value: 3, resource: "influence" }]), p2: side([credits(250), xp("a", 1), xp("b", 1)]) };
const after2 = (p2, p1 = before.p1) => ({ p1, p2 });
const money = (id, resource, amount, more) => ({ id, resource, amount, seat: "p2", ...more });
const brief = (rows) => rows.map((r) => [r.amount ?? r.cardIds ?? r.unitId, r.label, r.from, r.heroIds.join("")].filter((x) => x !== undefined && x !== "").flat().join(" "));

test("逐笔列着的照着列，叫法写在旁边，余额里不再数第二遍", () => {
  const resourceGrants = [money("g1", "credits", 100, { label: "任务奖励" }), money("supply-crates", "credits", 100, { label: "物资箱", crateCount: 2 })];
  const pay = payout({ before, preview: { sides: after2(side([credits(450), xp("a", 1), xp("b", 1)])), resourceGrants }, perCrate: 50 });
  assert.deepEqual(brief(pay.p2), ["+100 信用点 任务奖励", "+100 信用点 物资箱"]);
  assert.deepEqual(pay.p2[1].crates, { count: 2, each: 50 });
  assert.equal(pay.p2[1].was, undefined);
  assert.deepEqual(pay.p1, []);
});

test("摆出来时同一种资源合成一个总数，来处一笔笔留着；没定的、延后的、手动改的、一件件的不合", () => {
  const row = (amount, label, more) => ({ id: `${amount}${label}`, amount, label, heroIds: [], ...more });
  const rows = summed([row("+400", "信用点", { from: "任务奖励" }), row("+1", "线索"), row("+200", "信用点", { from: "物资箱", crates: { count: 4, each: 50 } })]);
  assert.deepEqual(rows.map((r) => [r.amount, r.label, r.parts?.map((p) => `${p.amount} ${p.from}`)]), [["+600", "信用点", ["+400 任务奖励", "+200 物资箱"]], ["+1", "线索", undefined]]);
  assert.equal(rows[0].parts[1].crates.count, 4);
  const apart = [row("+400", "信用点"), row("+100", "信用点", { state: "later" }), row("+50", "信用点", { was: "+100" }), row("+1 件", "医疗包"), row("+1 件", "医疗包"), row("+1", "经验值", { heroIds: ["a"] }), row("+1", "经验值", { heroIds: ["b"] })];
  assert.deepEqual(summed(apart), apart);
});

test("每名英雄都有的并成一笔，给得不一样多的分开写", () => {
  const each = [money("x1", "xp", 1, { heroId: "a" }), money("x2", "xp", 1, { heroId: "b" })];
  const same = payout({ before, preview: { sides: after2(side([credits(250), xp("a", 2), xp("b", 2)])), resourceGrants: each } });
  assert.deepEqual(brief(same.p2), ["+1 经验值 ab"]);
  const more = payout({ before, preview: { sides: after2(side([credits(250), xp("a", 2), xp("b", 3)])), resourceGrants: [each[0], { ...each[1], amount: 2 }] } });
  assert.deepEqual(brief(more.p2), ["+1 经验值 a", "+2 经验值 b"]);
});

test("没逐笔列的看存档差多少", () => {
  const pay = payout({ before, preview: { sides: after2(side([credits(250), xp("a", 1), xp("b", 1), { name: "线索", value: 2 }], [{ name: "医疗包", count: 1 }])) } });
  assert.deepEqual(brief(pay.p2), ["+2 线索", "+1 件 医疗包"]);
  // 旧记录什么都没留，只报净变动。
  assert.deepEqual(brief(payout({ before, after: after2(side([credits(400), xp("a", 1), xp("b", 1)])) }).p2), ["+150 信用点"]);
});

test("延后的和没选定的都写明，不加进这次；候选不当成已经拿到", () => {
  const preview = {
    sides: before,
    resourceGrants: [money("g1", "credits", 100, { deferred: true }), money("g2", "xp", 2, { chooseHero: true })],
    cardGrants: [{ id: "c1", cardDefId: "lamp", options: ["lamp", "rope"], count: 1, seat: "p2" }],
  };
  assert.deepEqual(payout({ before, preview }).p2.map((r) => [r.state, r.amount ?? r.cardIds]), [["asking", "+2"], ["asking", ["lamp", "rope"]], ["later", "+100"]]);
});

test("结算时手动改过的单列一笔，删掉的也算", () => {
  const planned = side([credits(300), xp("a", 1), xp("b", 1)], [{ name: "医疗包", count: 1 }]);
  const pay = payout({
    before,
    after: after2(side([credits(300), xp("a", 1), xp("b", 1), { name: "线索", value: 1 }])),
    preview: { sides: after2(planned), resourceGrants: [money("supply-crates", "credits", 50, { label: "物资箱", crateCount: 2 })] },
    perCrate: 50,
  });
  assert.deepEqual(pay.p2.map((r) => [r.amount, r.label, r.was]), [["+50", "信用点", "+100"], ["+1 件", "医疗包", undefined], ["+1", "线索", ""], ["-1 件", "医疗包", ""]]);
});

test("弹窗里选的人没记进预填，看谁多出了这么多，不当成手动改过", () => {
  const pay = payout({
    before,
    after: after2(side([credits(250), xp("a", 1), xp("b", 3)])),
    preview: { sides: before, resourceGrants: [money("g2", "xp", 2, { chooseHero: true })] },
  });
  assert.deepEqual(brief(pay.p2), ["+2 经验值 b"]);
  assert.equal(pay.p2[0].state, undefined);
});

test("永久取得的单位只列给指挥官方", () => {
  const pay = payout({ before, preview: { sides: before, earnedVillainUnitDefIds: ["heavy"] } });
  assert.deepEqual([brief(pay.p1), pay.p2], [["heavy"], []]);
});

test("正在分的是哪一笔：对不上问句的不摆", () => {
  const preview = { sides: before, cardGrants: [{ id: "c1", cardDefId: "lamp", count: 1, seat: "p2", chooseHero: true }], resourceGrants: [money("g1", "credits", 100, { mayDefer: true })] };
  assert.deepEqual(askedGrant(preview, { prompt: "确认奖励「提灯」" }, () => "提灯"), { cardId: "lamp" });
  assert.equal(askedGrant(preview, { prompt: "确认奖励「绳子」" }, () => "提灯"), null);
  assert.deepEqual(askedGrant({ ...preview, cardGrants: [] }, { prompt: "确认奖励「100 信用点」" }, () => ""), { amount: "+100", label: "信用点" });
  // 服务器写了是哪一笔就照它，不看问句，也不看先后。
  assert.deepEqual(askedGrant(preview, { grantId: "g1", prompt: "这笔给谁？" }, () => ""), { amount: "+100", label: "信用点" });
  assert.equal(askedGrant(preview, { grantId: "x", prompt: "确认奖励「提灯」" }, () => "提灯"), null);
});

test("手动宣布的结局：先牌后数目逐笔问给谁，选好的写回账上，随结算一起交", () => {
  const preview = {
    sides: before,
    resourceGrants: [money("x", "xp", 2, { chooseHero: true }), money("late", "xp", 1, { chooseHero: true, deferred: true })],
    cardGrants: [{ id: "c", cardDefId: "lamp", count: 1, seat: "p2", chooseHero: true }, { id: "d", cardDefId: "rope", count: 1, seat: "p2", heroId: "a" }],
  };
  assert.deepEqual(nextGrant(preview, {}), { id: "c", prize: { cardId: "lamp" } });
  assert.deepEqual(nextGrant(preview, { c: "a" }), { id: "x", prize: { amount: "+2", label: "经验值" } });
  // 延后的不问。
  const picks = { c: "a", x: "b" };
  assert.equal(nextGrant(preview, picks), null);
  assert.deepEqual(recipientsOf(preview, picks), { cardRecipients: [{ grantId: "c", heroId: "a" }], resourceRecipients: [{ grantId: "x", heroId: "b" }] });
  assert.deepEqual(recipientsOf({ cardGrants: [preview.cardGrants[1]] }, {}), {});
  const filled = assigned(preview, picks);
  assert.equal(filled.sides.p2.values.find((v) => v.heroId === "b").value, 3);
  assert.equal(preview.sides.p2.values.find((v) => v.heroId === "b").value, 1);
  // 只列一次，不再写“还没定给谁”。
  assert.deepEqual(brief(payout({ before, preview: filled }).p2.filter((r) => !r.state)), ["+2 经验值 b", "lamp a", "rope a"]);
});

test("下次整备多抽的议程列给指挥官方，来由只是“额外议程牌”的不重复写", () => {
  const agendaDrawGrants = [{ seat: "p1", amount: 1, label: "额外议程牌" }, { seat: "p1", amount: 2, label: "守住了灯塔", optional: true }];
  const pay = payout({ before, preview: { sides: before, agendaDrawGrants } });
  assert.deepEqual(pay.p1.map((r) => [r.draws, r.from, r.optional]), [[1, undefined, false], [2, "守住了灯塔", true]]);
  assert.deepEqual(pay.p2, []);
});

test("奖励牌自己的说明跟着牌走；备注里只去掉这一句，旧存档没有就照文字认", () => {
  const card = { id: "c1", cardDefId: "lamp", count: 1, seat: "p2", heroId: "a", note: "交给守灯人。" };
  const pay = payout({ before, preview: { sides: before, cardGrants: [card, { ...card, id: "c2", heroId: "b" }] } });
  assert.deepEqual(pay.p2.map((r) => [r.note, r.heroIds]), [["交给守灯人。", ["a", "b"]]]);
  const notes = ["交给守灯人。", "提灯的油下一关还能用。"];
  assert.deepEqual(extraNotes(notes, ["提灯"], ["交给守灯人。"]), [notes[1]]);
  assert.deepEqual(extraNotes(notes, ["提灯"]), [notes[0]]);
});

test("奖励牌的说明：只讲谁拿哪张的不写，有条件、限期的才写", () => {
  for (const note of ["获得此奖励牌。", "选一名英雄获得「提灯」。", "把这张奖励牌交给守灯人。", "英雄获得守灯人（老兵）作为盟友。"]) assert.equal(tellsMore(note), false, note);
  for (const note of ["获得这张牌，下一关结束时弃掉。", "天亮以前只能用一次。"]) assert.equal(tellsMore(note), true, note);
});

test("备注：牌已经在账上的说明不再写，别的照留", () => {
  const notes = ["选一名英雄获得「提灯」。", "获得此奖励牌。", "下次整备可以多抽一张议程。"];
  assert.deepEqual(extraNotes(notes, ["提灯"]), [notes[2]]);
  assert.deepEqual(extraNotes(notes, []), notes);
});
