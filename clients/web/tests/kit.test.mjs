// 状态条上常驻的能力和涌动。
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
const { abilitiesOf, Kit } = await load("/src/table/Kit.tsx");
const { figureFace } = await load("/src/table/activation.ts");

const costs = (textZh) => abilitiesOf({ textZh }).map((a) => [a.name, a.cost]);

test("能力只取名字和自己付的代价", () => {
  assert.deepEqual(costs("冲刺：【特殊行动】受到 2【疲劳】。移动最多 4 格。\n重掷：攻击时可受到 1【疲劳】，重掷 1 颗攻击骰。\n掩护：相邻友方防御 +1。"), [
    ["冲刺", "1 行动、2 疲劳"],
    ["重掷", "1 疲劳"],
    ["掩护", ""],
  ]);
  // 让别人受到的疲劳、条件里写的疲劳不是代价；自己也付、对方也受时只算自己付的。
  assert.deepEqual(costs("压制：【特殊行动】选择 3 格内一个单位。该单位受到 3【疲劳】。\n鼓舞：选择 3 格内另一个已受到至少 1【疲劳】的友方。\n盯防：你可以受到 1【疲劳】，使攻击方受到 2【疲劳】。"), [
    ["压制", "1 行动"],
    ["鼓舞", ""],
    ["盯防", "1 疲劳"],
  ]);
  // 没有名字的行（特性、数值）不列，没填能力文字的也不出错。
  assert.deepEqual(costs("特性　机器人。\n生命 3，速度 4：不照常激活。"), []);
  assert.deepEqual(abilitiesOf({}), []);
});

test("英雄行动时写出能力和涌动；服务器已经给了按钮的不重复；部署卡单位另写速度和攻击骰", () => {
  const view = missionView("p2");
  const f = view.figures.find((x) => x.id === "mf0");
  const face = figureFace(pkg.units.find((u) => u.id === f.unitDefId), f, view, pkg);
  const line = (v, stats = false) =>
    renderToStaticMarkup(createElement(Kit, { face, view: v, pkg, stats, onOpen: () => {} })).replace(/<[^>]+>/g, " ").replace(/\s+/g, " ").trim();
  assert.equal(line(view), "疾行 1 行动、1 疲劳 补枪 1 疲劳 先看路 1 +1 伤害");
  const ready = { id: "e1", type: "effect.activate", label: "疾行", enabled: true, cost: "1 个行动、1 疲劳" };
  assert.doesNotMatch(line({ ...view, action: { ...view.action, available: [...view.action.available, ready] } }), /疾行/);
  assert.match(line(view, true), /^速度 4 近战|^速度 4 远程/);
});
