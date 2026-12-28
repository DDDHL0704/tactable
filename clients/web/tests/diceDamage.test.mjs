// 骰卡写的伤害要和战报对得上：实际扣的和结算的不一样时两个数都写，一样时只写一个。
// 跑法：cd clients/web && npm test
import { after, test } from "node:test";
import assert from "node:assert/strict";
import { fileURLToPath } from "node:url";
import { createElement } from "react";
import { renderToStaticMarkup } from "react-dom/server";
import { createServer } from "vite";

const vite = await createServer({
  configFile: false,
  root: fileURLToPath(new URL("..", import.meta.url)),
  logLevel: "error",
  appType: "custom",
  server: { middlewareMode: true, ws: false },
  // 只转用到的文件，不用扫依赖做预打包（扫到一半关服务会报错）。
  optimizeDeps: { noDiscovery: true, include: [] },
});
after(() => vite.close());
const { AddMenu, DicePanel, ownAdd } = await vite.ssrLoadModule("/src/table/DicePanel.tsx");

/** 一次结算完的自动攻击：结算 net，实际扣 real；real 不给就是没有这项的旧记录。 */
const attack = (seq, net, real) => ({
  id: `r${seq}`,
  seq,
  seat: "p1",
  kind: "attack",
  label: null,
  attackerFigureId: null,
  targetFigureId: null,
  targetLabel: "步兵 1",
  automatic: true,
  applied: true,
  measure: { distance: 2, los: true, ranged: true },
  dice: [],
  modifiers: { damage: 0, surge: 0, accuracy: 0, block: 0, evade: 0, pierce: 0, surgeSpent: 0, notes: [] },
  tally: { damage: net, surge: 0, accuracy: 6, block: 0, evade: 0, dodge: 0, netSurge: 0, netDamage: net, hit: true },
  damageSuffered: real,
});
const die = (id, name, pool) => ({ id, name, color: "#888", pool, faces: [] });
const dice = [die("d1", "红骰", "attack"), die("d2", "蓝骰", "attack"), die("d3", "黑骰", "defense")];
const panel = (...rolls) =>
  renderToStaticMarkup(
    createElement(DicePanel, {
      view: { seq: rolls.at(-1).seq, you: "p1", rolls, figures: [], tokens: [], zones: [], log: [], activation: null },
      pkg: { dice, tokens: [], cards: [] },
      units: new Map(),
      run: async () => {},
    }),
  );
const verdict = (html) => /class="verdict">([^<]*)</.exec(html)?.[1];
const history = (html) => /roll-history.*?<b>([^<]*)</.exec(html)?.[1];

test("骰卡结论：溢出或被减掉时写两个数，相同和旧记录只写一个", () => {
  assert.equal(verdict(panel(attack(1, 3, 2))), "结算 3，实际扣 2");
  assert.equal(verdict(panel(attack(1, 3, 0))), "结算 3，实际扣 0");
  assert.equal(verdict(panel(attack(1, 3, 3))), "造成 3 点伤害");
  assert.equal(verdict(panel(attack(1, 3, undefined))), "造成 3 点伤害");
});

test("历史摘要：不一样时写实际扣的，相同照旧", () => {
  assert.equal(history(panel(attack(1, 3, 2), attack(2, 1, 1))), "实际扣 2");
  assert.equal(history(panel(attack(1, 3, 3), attack(2, 1, 1))), "3 伤害");
});

test("格挡被减到 0 以下，写 0", () => {
  const r = attack(1, 4, 4);
  r.modifiers = { ...r.modifiers, block: -1 };
  r.tally = { ...r.tally, block: -1 };
  assert.match(panel(r), /格挡<b>0<\/b>/);
});

test("手动掷骰的加骰：平时收着，攻防两排各有一个＋，检定没有；展开后每种颜色一个按钮", () => {
  const html = panel({ ...attack(1, 3, 3), automatic: false, applied: false });
  assert.equal(html.match(/class="die-plus" aria-expanded="false"/g).length, 2);
  assert.doesNotMatch(html, /add-menu/);
  const check = { ...attack(1, 0, 0), kind: "test", automatic: false, applied: false, tally: null, measure: null };
  assert.doesNotMatch(panel({ ...check, dice: [{ dieId: "d1", pool: "test", face: 0 }], test: { required: 1, rolled: 0, total: 0, retained: 0, passed: false } }), /die-plus/);
  const menu = renderToStaticMarkup(createElement(AddMenu, { dice, onPick() {} }));
  assert.deepEqual([...menu.matchAll(/<button[^>]*>([^<]*)</g)].map((m) => m[1]), ["红骰", "蓝骰", "黑骰"]);
});

test("骰卡留在原处只认自己点＋加的那一排；重掷、别的排、别的卡、已结算的照旧滚", () => {
  const roll = attack(1, 3, 3);
  const open = { ...roll, applied: false };
  const picked = { id: "r1", pool: "attack" };
  const anim = { rollId: "r1", token: 7, land: new Map(), addedTo: "attack" };
  assert.equal(ownAdd(anim, open, picked), 7);
  assert.equal(ownAdd(anim, open, null), 0);
  assert.equal(ownAdd({ ...anim, addedTo: "defense" }, open, picked), 0);
  assert.equal(ownAdd({ ...anim, addedTo: undefined }, open, picked), 0);
  assert.equal(ownAdd({ ...anim, rollId: "r2" }, open, picked), 0);
  assert.equal(ownAdd(anim, { ...open, id: "r2" }, picked), 0);
  assert.equal(ownAdd(anim, roll, picked), 0);
  assert.equal(ownAdd(null, open, picked), 0);
});
