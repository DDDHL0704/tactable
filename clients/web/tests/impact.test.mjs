import assert from "node:assert/strict";
import { after, test } from "node:test";
import { createServer } from "vite";

const vite = await createServer({ configFile: false, appType: "custom", server: { middlewareMode: true, hmr: false, ws: false }, optimizeDeps: { noDiscovery: true } });
const { guardCue, impactOf, paidFor } = await vite.ssrLoadModule("/src/table/impact.tsx");
const { fxOf } = await vite.ssrLoadModule("/src/table/fx.tsx");
after(() => vite.close());

const roll = (tally, more = {}) => ({ id: "r", applied: true, damageSuffered: 0, tally: { hit: true, dodge: 0, netDamage: 0, ...tally }, ...more });
const board = (gone = 0, range = null) => ({ range, surge: [], damage: [], guard: Array.from({ length: gone }, () => ({ kind: "block", die: null, state: "gone" })) });

test("一种结果一个形状，照结算好的原因；说不清的不画", () => {
  assert.equal(impactOf(roll({ netDamage: 2 }, { damageSuffered: 2 }), board(1)), "spark");
  assert.equal(impactOf(roll({}), board(2)), "shield");
  assert.equal(impactOf(roll({ hit: false, dodge: 1 }), board()), "dodge");
  assert.equal(impactOf(roll({ hit: false }), board(0, { total: 3, need: 5 })), "short");
  // 被效果弄空的，就算同时掷出了大防御、也够不着，也照服务器说的原因。
  assert.equal(impactOf(roll({ hit: false, dodge: 1 }, { missReason: "effect" }), board(0, { total: 3, need: 5 })), "break");
  // 没有伤害可挡、免了伤、还没结算、没有合计的都不画。
  assert.equal(impactOf(roll({}), board()), null);
  assert.equal(impactOf(roll({ netDamage: 2 }), board(1)), null);
  assert.equal(impactOf(roll({}, { applied: false }), board(2)), null);
  assert.equal(impactOf(roll({}, { tally: null }), board(2)), null);
});

test("抵伤害那一拍只有一声：全挡一整声，挡掉一部分减半，没有盾挡的不响；没打中的各有一声", () => {
  assert.deepEqual(guardCue("shield", board(2)), { cue: "block", loud: 1, touch: true });
  assert.deepEqual(guardCue("spark", board(1)), { cue: "block", loud: 0.5, touch: true });
  assert.equal(guardCue("spark", board()), null);
  assert.deepEqual(["dodge", "short", "break"].map((x) => guardCue(x, board()).cue), ["dodge", "short", "break"]);
  assert.equal(guardCue(null, board()), null);
});

test("花掉的电：只认同一次攻击里新花的，说得出加到了哪里", () => {
  const at = (surgesSpent, damage = 0, pierce = 0, range = 0, id = "r") => ({ id, steps: { surgesSpent, damage: { surge: damage, pierce, block: 1 }, accuracy: { surge: range } } });
  const plus = { label: "+1 伤害", cost: 1, damage: 1 };
  const free = { label: "穿透 1", cost: 0, pierce: 1 };
  assert.deepEqual(paidFor(at([]), at([plus], 1)), { cost: 1, damage: 1, pierce: 0, range: false });
  assert.deepEqual(paidFor(at([plus], 1), at([plus, free], 1, 1)), { cost: 0, damage: 0, pierce: 1, range: false });
  // 一面盾已经穿掉了，再买穿透没有盾可穿。
  assert.equal(paidFor(at([free], 0, 1), at([free, free], 0, 2)).pierce, 0);
  assert.equal(paidFor(at([]), at([{ label: "+2 距离", cost: 1, accuracy: 2 }], 0, 0, 2)).range, true);
});

test("放弃、撤销、换了一次攻击都不算花电", () => {
  const at = (n, id = "r") => ({ id, steps: { surgesSpent: Array(n).fill({ label: "x", cost: 1 }), damage: { surge: n, pierce: 0, block: 0 }, accuracy: { surge: 0 } } });
  assert.deepEqual([paidFor(at(1), at(1)), paidFor(at(2), at(1)), paidFor(at(0), at(1, "other")), paidFor(at(0), { id: "r", steps: null })], [null, null, null, null]);
});

test("一起落的几处超过上限，先留打坏的、再留爆炸波及的；不同时刻的各算各的", () => {
  const b = (key, fx, delay = 0) => ({ key, fx, start: 0, delay });
  const keys = (list, most) => fxOf(list, most).map((x) => x.key);
  assert.deepEqual(keys([b("a", "tick"), b("b", "arc"), b("c", "chips"), b("d")], 2), ["b", "c"]);
  assert.deepEqual(keys([b("a", "arc"), b("b", "arc"), b("c", "arc"), b("d", "tick", 320)], 2), ["a", "b", "d"]);
  assert.deepEqual(keys(undefined, 2), []);
});
