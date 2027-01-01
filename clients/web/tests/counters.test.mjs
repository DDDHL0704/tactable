import assert from "node:assert/strict";
import { after, before, test } from "node:test";
import { createServer } from "vite";

let vite, c;
before(async () => {
  vite = await createServer({ configFile: false, appType: "custom", server: { middlewareMode: true, hmr: false, ws: false }, optimizeDeps: { noDiscovery: true } });
  c = await vite.ssrLoadModule("/src/table/counters.ts");
});
after(() => vite.close());

// 0 号面：两点伤害；1 号面：一点伤害、一点电；2 号面：两个格挡；3 号面：一个抗电。
const FACES = [{ damage: 2, accuracy: 3 }, { damage: 1, surge: 1, accuracy: 2 }, { block: 2 }, { evade: 1 }];
const faceOf = (d) => FACES[d.face];
const die = (face, pool = "attack", more = {}) => ({ dieId: "x", pool, face, rerolled: false, ...more });
const MODS = { damage: 0, surge: 0, accuracy: 0, block: 0, evade: 0, pierce: 0, surgeSpent: 0, notes: [] };
const steps = (more = {}) => ({
  attackSources: [], modifiers: [], accuracy: { dice: 5, modifiers: 0, surge: 0, total: 5, need: 4 }, surge: { dice: 1, modifiers: 0, evaded: 0, spent: 0, left: 1 }, surgesSpent: [],
  damage: { dice: 3, modifiers: 0, surge: 0, block: 2, pierce: 0, net: 1 }, rerolls: [], target: null, others: [], conditions: [], ...more,
});
const roll = (more = {}) => ({
  id: "r", seq: 1, seat: "p1", kind: "attack", label: null, measure: { distance: 4, los: true, ranged: true }, modifiers: MODS, applied: true,
  dice: [die(0), die(1), die(2, "defense")], tally: { damage: 3, surge: 1, accuracy: 5, block: 2, evade: 0, dodge: 0, netSurge: 1, netDamage: 1, hit: true }, steps: steps(), ...more,
});
const marks = (list) => list.map((m) => `${m.kind}${m.die ?? "-"}${m.state === "on" ? "" : ` ${m.state}`}`);

test("标记从哪颗骰出来，格挡从右往左抵掉伤害", () => {
  const out = c.counters(roll(), faceOf, 1);
  assert.deepEqual(out.range, { total: 5, need: 4 });
  assert.deepEqual(marks(out.surge), ["surge1"]);
  assert.deepEqual(marks(out.damage), ["damage0", "damage0", "damage1"]);
  assert.deepEqual(marks(out.guard), ["block2", "block2"]);
  const end = c.counters(roll(), faceOf, 3);
  assert.deepEqual(marks(end.damage), ["damage0", "damage0 gone", "damage1 gone"]);
  assert.deepEqual(marks(end.guard), ["block2 gone", "block2 gone"]);
});

test("电：被抗电抵掉的靠右，花掉的变暗，剩下的在左边", () => {
  const s = steps({ surge: { dice: 1, modifiers: 2, evaded: 1, spent: 1, left: 1 } });
  const r = roll({ dice: [die(1), die(3, "defense")], steps: s, tally: { ...roll().tally, evade: 1 } });
  assert.deepEqual(marks(c.counters(r, faceOf, 1).surge), ["surge0", "surge- spent", "surge-"]);
  const out = c.counters(r, faceOf, 2);
  assert.deepEqual(marks(out.surge), ["surge0", "surge- spent", "surge- gone"]);
  assert.deepEqual(marks(out.guard.filter((m) => m.kind === "evade")), ["evade1 gone"]);
});

test("正在排的单子要花几点，就先暗几个电；拿掉又亮回来", () => {
  const r = roll({ applied: false, steps: steps({ surge: { dice: 1, modifiers: 2, evaded: 0, spent: 0, left: 3 } }) });
  const lit = (planned) => c.counters(r, faceOf, 2, planned).surge.filter((m) => m.state === "on").length;
  assert.deepEqual([lit(0), lit(1), lit(3)], [3, 2, 0]);
  // 真花掉的和刚排上的分开：真花掉的才缩下去。
  const half = roll({ applied: false, steps: steps({ surge: { dice: 1, modifiers: 2, evaded: 0, spent: 1, left: 2 } }) });
  assert.deepEqual(marks(c.counters(half, faceOf, 2, 1).surge), ["surge1", "surge- due", "surge- spent"]);
});

test("电买来的伤害接在后面；穿透掉的格挡变暗，不抵伤害", () => {
  const s = steps({ damage: { dice: 3, modifiers: 0, surge: 1, block: 2, pierce: 1, net: 3 } });
  const out = c.counters(roll({ steps: s }), faceOf, 3);
  assert.deepEqual(marks(out.damage), ["damage0", "damage0", "damage1", "damage- gone"]);
  assert.deepEqual(marks(out.guard), ["block2 gone", "block2 spent"]);
  // 穿透先抵盾：这时伤害都还亮着；刚掷出来时盾也还是好的。
  const early = c.counters(roll({ steps: s }), faceOf, 2);
  assert.deepEqual(marks(early.guard), ["block2", "block2 spent"]);
  assert.ok(early.damage.every((m) => m.state === "on"));
  assert.deepEqual(marks(c.counters(roll({ steps: s }), faceOf, 1).guard), ["block2", "block2"]);
});

test("挡掉几点就有几个盾和几点伤害一起暗，一个对一个；盾比伤害多时多出来的还亮着", () => {
  const pairs = (damage) => {
    const s = steps({ damage: { dice: 3, modifiers: 0, surge: 0, pierce: 0, net: 0, block: 2, ...damage } });
    const out = c.counters(roll({ steps: s }), faceOf, 3);
    return [out.guard, out.damage].map((l) => l.filter((m) => m.state === "gone").length);
  };
  assert.deepEqual(pairs({}), [2, 2]);
  assert.deepEqual(pairs({ dice: 1 }), [1, 1]);
  assert.deepEqual(pairs({ pierce: 1 }), [1, 1]);
  assert.deepEqual(pairs({ pierce: 3 }), [0, 0]);
});

test("没打中：伤害全灭，格挡没用上；近战不写距离；移除结果的骰子不算", () => {
  const miss = roll({ tally: { ...roll().tally, hit: false, netDamage: 0 } });
  const out = c.counters(miss, faceOf, 3);
  assert.ok(out.damage.every((m) => m.state === "gone"));
  assert.ok(out.guard.every((m) => m.state === "on"));
  assert.equal(c.counters(roll({ steps: steps({ accuracy: { dice: 5, modifiers: 0, surge: 0, total: 5, need: null } }) }), faceOf, 1).range, null);
  const old = roll({ steps: undefined, tally: null, dice: [die(0, "attack", { resultRemoved: true }), die(1), die(2, "defense")] });
  assert.deepEqual(marks(c.counters(old, faceOf, 1).damage), ["damage1"]);
});

test("用不上的花电：距离够了还加距离，没有格挡还穿透；带着别的好处就算用得上", () => {
  const r = roll();
  const idle = (label, at) => c.idleSurge({ label }, at);
  const far = roll({ steps: steps({ accuracy: { dice: 3, modifiers: 0, surge: 0, total: 3, need: 4 } }) });
  assert.equal(idle("花 1 点：+2 距离", r), "距离已够");
  assert.equal(idle("花 1 点：+2 距离", far), null);
  assert.equal(idle("花 1 点：穿透 1", r), null);
  const bare = roll({ steps: steps({ damage: { dice: 3, modifiers: 0, surge: 0, block: 0, pierce: 0, net: 3 } }) });
  assert.equal(idle("花 1 点：穿透 1", bare), "没有格挡可穿");
  assert.equal(idle("花 2 点：+2【距离】，穿透 1（第 2 项）", bare), "距离已够，也没有格挡可穿");
  assert.equal(idle("花 1 点：+1 伤害，+2 距离", bare), null);
  assert.equal(idle("花 1 点：流血", bare), null);
  // 服务器标了没用的照它说，不管是什么好处。
  assert.equal(c.idleSurge({ label: "花 1 点：爆炸 1", surgeLabel: "爆炸 1", noEffect: true, noEffectReason: "无人会被波及" }, roll()), "无人会被波及");
  // 服务器写了只有哪样好处就照它，没写的就是还有别的，文字再像也不算白花。
  const now = (surgeOnly, at) => c.idleSurge({ label: "花 1 点：+2 距离", surgeLabel: "+2 距离", surgeOnly }, at);
  assert.deepEqual([now("accuracy", r), now("pierce", bare), now("accuracyPierce", bare), now("accuracyPierce", r), now(undefined, bare)], ["距离已够", "没有格挡可穿", "距离已够，也没有格挡可穿", null, null]);
  const melee = roll({ steps: steps({ accuracy: { dice: 0, modifiers: 0, surge: 0, total: 0, need: null } }) });
  assert.equal(now("accuracy", melee), "不需要距离");
});
