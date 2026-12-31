// 还剩行动就结束激活的提示；威胁写每轮涨多少；部署卡和部署按钮上的数看得懂。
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
const { EndAsk, leftBehind, onStep, untouched, WinAsk, winOther } = await load("/src/table/Spare.tsx");
const { ThreatValue } = await load("/src/table/Threat.tsx");
const { UnitBasics } = await load("/src/table/HeroVitals.tsx");

const text = (component, props) =>
  renderToStaticMarkup(createElement(component, props))
    .replace(/<[^>]+>/g, " ")
    .replace(/\s+/g, " ")
    .trim();

test("还剩行动就结束，记下剩几个；行动用完了不提", () => {
  const v = { ...missionView("p2"), undoTarget: { id: "attack" } };
  assert.deepEqual(leftBehind(v), { left: 2, before: "attack" });
  assert.equal(leftBehind({ ...v, action: { ...v.action, actionsLeft: 0 } }), null);
  assert.equal(leftBehind({ ...v, activation: { ...v.activation, figureId: null } }), null);
  assert.equal(leftBehind({ ...v, activation: null }), null);
});

test("快赢时问一句，第二个键写的就是点下去会做的事", () => {
  assert.equal(winOther("activation.end", true), "仍要结束");
  assert.equal(winOther("activation.figure", true), "仍要换人");
  assert.equal(winOther("action.move", false), "做别的");
  assert.equal(text(WinAsk, { label: "登上运输艇", other: "仍要结束", onWin() {}, onOther() {} }), "登上运输艇 就能赢 登上运输艇 仍要结束");
});

test("什么都没做就结束才先问一句；动过、拿过移动点、用过疲劳都不问", () => {
  const v = missionView("p2");
  const at = (more) => untouched({ ...v, action: { ...v.action, ...more } });
  assert.equal(at({}), `${v.activation.figureId}@${v.seq}`);
  for (const more of [{ actionIndex: 1, actionsLeft: 1 }, { actionsLeft: 0 }, { movementPoints: 1 }, { strainMoveUses: 1 }]) assert.equal(at(more), null);
  // 问过以后桌面又变了，这次确认作废。
  assert.notEqual(untouched({ ...v, seq: v.seq + 1 }), at({}));
  assert.equal(untouched({ ...v, activation: null }), null);
  assert.equal(untouched({ ...v, action: undefined }), null);
  assert.equal(text(EndAsk, { onEnd() {}, onStay() {} }), "一个行动都没用 接着行动 就到这里");
});

test("提示认准结束激活那一步，再走一步就收起", () => {
  const start = { left: 2, before: "attack" };
  // 桌面还没更新时先等着。
  assert.equal(onStep(start, "attack"), start);
  const ended = onStep(start, "end");
  assert.equal(ended.step, "end");
  assert.equal(onStep(ended, "end"), ended);
  assert.equal(onStep(ended, "next"), null);
  // 撤回了结束激活，最新一步回到之前那一步，也收起。
  assert.equal(onStep(ended, "attack"), null);
  assert.equal(onStep(null, "end"), null);
  // 开局第一步就是结束激活：之前没有能撤的。
  assert.equal(onStep({ left: 2, before: undefined }, "end").step, "end");
});

test("威胁写每轮涨多少，不涨也写明，服务器没给就只写现有的", () => {
  const level = { id: "threat-level", name: "威胁等级", owner: "p1", value: 2 };
  assert.equal(text(ThreatValue, { value: 0, level, gain: 2 }), "威胁 0 ，每轮 +2");
  assert.equal(text(ThreatValue, { value: 5, level, gain: 0 }), "威胁 5 ，本轮不涨");
  assert.equal(text(ThreatValue, { value: 3, level }), "威胁 3");
  assert.match(renderToStaticMarkup(createElement(ThreatValue, { value: 3, level })), /title="用来部署和增援（威胁等级 2）"/);
});

test("部署卡上有速度和攻击骰", () => {
  const unit = pkg.units.find((u) => u.id === "u-heavy");
  const line = text(UnitBasics, { face: unit, pkg });
  assert.match(line, new RegExp(`^速度 ${unit.speed} `));
  assert.equal(line.split(" ").length, 2 + unit.attack.dice.length);
});
