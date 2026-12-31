// 属性名翻译（合并检定写成“insight + tech”）和棋子叫法的用例。跑法：cd clients/web && npm test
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
const { attributeName, figureNo, sayFigure } = await vite.ssrLoadModule("/src/table/labels.ts");

test("单项、合并检定都翻成中文，认不出的照原样", () => {
  assert.equal(attributeName("strength"), "力量");
  assert.equal(attributeName("insight + tech"), "洞察 + 技术");
  assert.equal(attributeName("insight+tech"), "洞察 + 技术");
  assert.equal(attributeName("luck"), "luck");
  assert.equal(attributeName(null), "属性");
});

// 编号：一组只有一枚、桌上没有同名的就不写。
const solo = { id: "u-one", name: "重装兵", figures: 1 };
const trio = { id: "u-three", name: "突击兵", figures: 3 };
const units = new Map([[solo.id, solo], [trio.id, trio]]);
const fig = (id, groupId, unit, no, more = {}) => ({ id, groupId, unitDefId: unit.id, label: `${unit.name} ${no}`, x: 1, y: 1, defeated: false, flags: {}, ...more });
const grp = (id, unit, owner = "p1") => ({ id, unitDefId: unit.id, label: unit.name, owner });

test("单枚单位不写编号；同名的另一组在场就写，不分哪一方；倒下、退出、没上场的不算", () => {
  const one = fig("a", "g1", solo, 1);
  const twin = (more, owner) => ({ groups: [grp("g1", solo), grp("g2", solo, owner)], figures: [one, fig("b", "g2", solo, 1, more)] });
  assert.equal(sayFigure(one, units, { groups: [grp("g1", solo)], figures: [one] }), "重装兵");
  assert.equal(sayFigure(one, units, twin({})), "重装兵 1");
  assert.equal(sayFigure(one, units, twin({}, "p2")), "重装兵 1");
  assert.equal(sayFigure(one, units, twin({ x: null, y: null })), "重装兵");
  assert.equal(sayFigure(one, units, twin({ defeated: true })), "重装兵");
  assert.equal(sayFigure(one, units, twin({ flags: { withdrawn: true } })), "重装兵");
});

test("一组好几枚只剩一枚，照旧写编号；找不到棋子是问号", () => {
  const last = fig("c", "g3", trio, 2);
  assert.equal(sayFigure(last, units, { groups: [grp("g3", trio)], figures: [fig("d", "g3", trio, 1, { defeated: true }), last] }), "突击兵 2");
  assert.equal(sayFigure(undefined, units, { groups: [], figures: [] }), "?");
});

test("编号只看标签末尾的数，单位后来改了译名也认得出", () => {
  assert.deepEqual(["突击兵 2", "旧译名 12", "3", "七号机 7", "重装兵"].map((label) => figureNo({ label })), ["2", "12", "3", "7", "重装兵"]);
});
