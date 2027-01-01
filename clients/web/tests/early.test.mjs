// 上一步的结果还没看清、键锁着时：哪些等，哪些照常，早先挑好的几时替人答。写法同 beat.test.mjs。
import { after, test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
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
const { answerNow, lockMap, tooEarly } = await vite.ssrLoadModule("/src/table/early.ts");

test("公开议程这类收不回来的也等键亮了再交；撤销和答复撤销不等", () => {
  assert.equal(tooEarly("campaign.useAgenda", true), true);
  assert.equal(tooEarly("campaign.useAgenda", false), false);
  for (const type of ["undo", "undo.answer", "undo.cancel"]) assert.equal(tooEarly(type, true), false);
});

test("代答：断着线、键没亮都先留着，连回来再答；同一问只答一次", () => {
  assert.equal(answerNow("c1", undefined, false, false), false);
  assert.equal(answerNow("c1", undefined, true, true), false);
  assert.equal(answerNow("c1", undefined, false, true), true);
  assert.equal(answerNow("c1", "c1", false, true), false);
  assert.equal(answerNow("c2", "c1", false, true), true);
  assert.equal(answerNow(undefined, undefined, false, true), false);
});

test("锁着时没有转向钮；锁着按下、亮了才松手的那一下不算，再点一次才转", () => {
  const turned = [];
  const map = { rotations: [{ key: "3,4" }], onRotate: (key) => turned.push(key), onCellClick() {}, onSelectFigure() {}, onFigureDrop() {}, onSelectToken() {} };
  const pressed = { current: true };
  const locked = lockMap(map, true, pressed, undefined);
  assert.equal(locked.rotations, undefined);
  locked.onRotate("3,4");
  assert.deepEqual(turned, []);

  pressed.current = true;
  const lit = lockMap(map, false, pressed, undefined);
  assert.equal(lit.rotations, map.rotations);
  lit.onRotate("3,4");
  assert.deepEqual(turned, []);
  lit.onRotate("3,4");
  assert.deepEqual(turned, ["3,4"]);
});

test("锁着时拉开的牌照样看、照样收，只锁会改变局面的键", () => {
  const read = (path) => readFileSync(new URL(path, import.meta.url), "utf8");
  assert.doesNotMatch(read("../src/table/Table.tsx"), /desk-drawer[^>]*\sinert=/);
  const rule = /([^{}]*\.desk-drawer\.early[^{}]*)\{([^}]*)\}/.exec(read("../src/styles.css").replace(/\/\*[\s\S]*?\*\//g, ""));
  assert.match(rule[2], /pointer-events: none/);
  for (const keep of [".desk-shut", "[aria-expanded]"]) assert.ok(rule[1].includes(keep));
  assert.ok(rule[1].includes(".peek-tools button"));
});
