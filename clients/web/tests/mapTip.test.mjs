// 指着地图上的东西写出名字；灰着的按钮说得出原因。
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
const load = (path) => vite.ssrLoadModule(path);
const { missionPackage: pkg, missionView } = await load("/src/table/missionFixture.ts");
const { describe } = await load("/src/table/MapTip.tsx");
const { WhyButton } = await load("/src/table/WhyButton.tsx");

const view = missionView("p2");
const point = { id: "spot", defId: "t-point", label: "Alpha Point", color: "#3a3", x: 2, y: 5, faceUp: true, owner: null };
const door = { id: "gate", edgeIds: ["h:1,1", "h:2,1"], name: "中门", open: false, shut: true };
const scene = {
  figures: view.figures,
  tokens: [...view.tokens, point],
  doors: [door, { ...door, id: "v:9,9", edgeIds: ["v:9,9"], name: null, open: true }],
  units: new Map(pkg.units.map((u) => [u.id, u])),
  tokenDefs: new Map([...pkg.tokens, { id: "t-point", name: "Alpha Point", nameZh: "甲部署点", color: "#3a3" }].map((t) => [t.id, t])),
  map: view.map,
  hints: [{ key: "e", edgeId: "h:2,1", text: "英雄方可以穿过" }],
  zones: [{ id: "green", name: "Green", cells: [[2, 5]] }],
  names: { units: new Map(), trackers: [], seatName: (s) => (s === "p1" ? "指挥官方" : "英雄方") },
};
const at = (kind, id, over) => describe({ kind, id }, { ...scene, ...over });

test("终端、部署点、门和棋子都说得出名字", () => {
  assert.equal(at("token", "term0")[0], "终端");
  assert.deepEqual(at("token", "spot"), ["甲部署点", "已启用"]);
  // 部署区没启用时不写，也不说“没启用”。
  assert.deepEqual(at("token", "spot", { zones: [] }), ["甲部署点"]);
  // 点中的是整扇门的哪一条边都认得，谁能穿过跟在后面。
  assert.deepEqual(at("door", "h:1,1"), ["中门", "锁着", "英雄方可以穿过"]);
  assert.deepEqual(at("door", "v:9,9"), ["门", "开着"]);
  const hero = view.figures.find((f) => f.id === "mf0");
  assert.match(at("figure", hero.id)[0], /^\S+/);
  assert.deepEqual(at("figure", hero.id, { figures: [{ ...hero, flags: { incapacitated: true } }] }).slice(1), ["失去行动能力"]);
});

test("盖着的标记：不知道正面的写服务器给的名字，知道的写明是背面", () => {
  const hide = (over) => ({ tokens: [{ ...point, faceUp: false, ...over }] });
  assert.deepEqual(at("token", "spot", hide({ defId: null, label: "暗面标记" })), ["暗面标记"]);
  assert.deepEqual(at("token", "spot", hide({})), ["甲部署点（背面）"]);
  assert.deepEqual(at("token", "gone"), []);
});

test("灰按钮有原因就点得动，没原因才真的禁用", () => {
  const html = (props) => renderToStaticMarkup(createElement(WhyButton, { onClick() {}, ...props }, "攻击"));
  assert.match(html({ on: false, reason: "看不见目标" }), /<button aria-disabled="true"[^>]*title="看不见目标"[^>]*>攻击/);
  assert.match(html({ on: false }), /^<button disabled=""/);
  assert.equal(html({ on: true, reason: "用不上", title: "再点目标" }), '<button title="再点目标">攻击</button>');
});
