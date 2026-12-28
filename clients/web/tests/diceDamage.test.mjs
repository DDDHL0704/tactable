// 历史那一行写的伤害要和战报对得上：实际扣的和结算的不一样时写实际扣的。手动掷的骰子还在骰卡上改。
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
const renderPanel = (rolls, more = {}) =>
  renderToStaticMarkup(
    createElement(DicePanel, {
      view: { seq: rolls.at(-1).seq, you: "p1", rolls, figures: [], tokens: [], zones: [], log: [], activation: null },
      pkg: { dice, tokens: [], cards: [] },
      units: new Map(),
      run: async () => {},
      onBattle() {},
      unseen: new Set(),
      ...more,
    }),
  );
const panel = (...rolls) => renderPanel(rolls);
const history = (html) => /roll-history.*?<b(?: class="\w+")?>([^<]*)</.exec(html)?.[1];

test("历史摘要：不一样时写实际扣的，相同和旧记录照旧", () => {
  assert.equal(history(panel(attack(1, 3, 2))), "实际扣 2");
  assert.equal(history(panel(attack(1, 3, 0))), "实际扣 0");
  assert.equal(history(panel(attack(1, 3, 3))), "3 伤害");
  assert.equal(history(panel(attack(1, 3, undefined))), "3 伤害");
});

test("自动攻击不摆骰卡，平时只露最近一行；正在过程面板里演的先不列", () => {
  const html = panel(attack(1, 3, 3), attack(2, 1, 1));
  assert.doesNotMatch(html, /roll-card/);
  assert.equal(html.match(/<li>/g).length, 1);
  assert.equal(history(html), "1 伤害");
  assert.equal(history(renderPanel([attack(1, 3, 3), attack(2, 1, 1)], { unseen: new Set(["r2"]) })), "3 伤害");
});

test("格挡被减到 0 以下，写 0", () => {
  const r = { ...attack(1, 4, 4), automatic: false };
  r.modifiers = { ...r.modifiers, block: -1 };
  r.tally = { ...r.tally, block: -1 };
  assert.match(panel(r), /格挡<b>0<\/b>/);
});

test("手动掷骰的加骰：平时收着，攻防两排各有一个＋；展开后每种颜色一个按钮", () => {
  const html = panel({ ...attack(1, 3, 3), automatic: false, applied: false });
  assert.equal(html.match(/class="die-plus" aria-expanded="false"/g).length, 2);
  assert.doesNotMatch(html, /add-menu/);
  const menu = renderToStaticMarkup(createElement(AddMenu, { dice, onPick() {} }));
  assert.deepEqual([...menu.matchAll(/<button[^>]*>([^<]*)</g)].map((m) => m[1]), ["红骰", "蓝骰", "黑骰"]);
});

test("检定不摆骰卡，在历史里占一行；没结算完的不写过没过", () => {
  const check = { ...attack(1, 0, 0), kind: "test", automatic: false, tally: null, measure: null, dice: [{ dieId: "d1", pool: "test", face: 0 }], test: { required: 1, rolled: 0, total: 0, retained: 0, passed: false } };
  const html = panel(check);
  assert.doesNotMatch(html, /roll-card/);
  assert.equal(history(html), "没过");
  assert.equal(history(panel({ ...check, test: { ...check.test, total: 1, passed: true } })), "通过");
  assert.doesNotMatch(panel({ ...check, applied: false }), /没过|通过/);
});

test("骰卡留在原处只认自己点＋加的那一排，别的排、别的卡、没加过的不算", () => {
  const roll = { id: "r1", dice: [{ dieId: "d3", pool: "defense", face: 0 }, { dieId: "d1", pool: "attack", face: 0 }] };
  assert.equal(ownAdd(roll, { id: "r1", pool: "attack" }), true);
  assert.equal(ownAdd(roll, { id: "r1", pool: "defense" }), false);
  assert.equal(ownAdd(roll, { id: "r2", pool: "attack" }), false);
  assert.equal(ownAdd(roll, null), false);
});
