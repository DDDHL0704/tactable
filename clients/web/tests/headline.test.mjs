// 指挥舱正上方那一句的用例：每种情形只说一件事，先后顺序不乱。写法同 labels.test.mjs。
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
const { headlineOf } = await vite.ssrLoadModule("/src/table/headline.ts");

const name = (s) => (s === "p1" ? "红方" : "蓝方");
const idle = { figure: null, prompt: null, walk: false, peek: false, hit: null, actionsLeft: 0 };
const figure = { id: "a", x: 1, y: 1, defeated: false };
const table = (over) => ({ mode: "campaign", you: "p2", round: 2, groups: [], figures: [figure], trackers: [], phase: "activation", ...over });
const acting = (over = {}, seat = "p2") => table({ activation: { groupId: "g", seat, figureId: "a", actionsLeft: 2 }, action: { phase: "activation", activeSeat: seat, available: [], actionsLeft: 2, movementPoints: 0 }, ...over });

test("自己行动：写是谁，再写点哪里", () => {
  const at = (d) => headlineOf(acting(), name, { ...idle, figure: "步兵 1", actionsLeft: 2, ...d });
  assert.deepEqual(at({ walk: true, hit: "敌人" }), { seat: "p2", mine: true, who: "轮到你：步兵 1", act: "点发光的格子移动，或点敌人开火" });
  assert.equal(at({ peek: true }).act, "先点移动，再点要去的格子");
  assert.equal(at({ peek: true, hit: "敌人" }).act, "点敌人开火，或先点移动");
  assert.equal(at({ hit: "敌人" }).act, "点敌人开火");
  // 终端这类物件也描了圈时，不能只说敌人。
  assert.equal(at({ hit: "圈里的目标" }).act, "点圈里的目标开火");
  assert.equal(at({ prompt: "点要攻击的目标", walk: true }).act, "点要攻击的目标");
  // 停在撤离口上：接着走也行，但差的那一步先说。
  assert.equal(at({ step: "按“互动”撤离，花 1 移动点", walk: true }).act, "按“互动”撤离，花 1 移动点");
  // 站在撤离口上还差移动点：不叫他“点要去的格子”，走开就白站了。
  assert.equal(at({ short: 1, peek: true }).act, "补 1 点移动，就能按“互动”");
  assert.equal(at({ short: 1, peek: true, hit: "敌人" }).act, "点敌人开火，或补 1 点移动按“互动”");
  assert.equal(at({ actionsLeft: 0 }).act, "行动用完了");
});

test("对方行动：写等谁、谁在动", () => {
  assert.deepEqual(headlineOf(acting({}, "p1"), name, { ...idle, figure: "重装兵 2" }), { seat: "p1", mine: false, who: "等红方行动", act: "重装兵 2 正在行动" });
  assert.equal(headlineOf(acting({}, "p1"), name, { ...idle, figure: "重装兵 2", actionsLeft: 1 }).act, "重装兵 2 正在行动，还剩 1 个行动");
  // 对方还在看上一段：先说这个。轮到自己时不提。
  assert.equal(headlineOf(acting({}, "p1"), name, { ...idle, figure: "重装兵 2", watching: "对方在看剧情" }).act, "对方在看剧情");
  assert.notEqual(headlineOf(acting(), name, { ...idle, figure: "步兵 1", watching: "对方在看剧情" }).act, "对方在看剧情");
});

test("撤销请求压过别的，待选压过轮到谁", () => {
  const choice = { optionCount: 2, id: "c", options: [], placement: { figureId: "a", figureLabel: "步兵 3", index: 1, total: 4, selectedCells: [{ x: 1, y: 1 }] } };
  const picking = acting({ action: { phase: "activation", activeSeat: "p2", waitingFor: "p2", available: [], actionsLeft: 1, movementPoints: 0, choice } });
  assert.deepEqual(headlineOf(picking, name, { ...idle, figure: "步兵 1" }), { seat: "p2", mine: true, who: "轮到你选", act: "步兵 3，第 2/4 个" });
  const asked = { ...picking, undoRequest: { requestId: "u", requester: "p1", targetId: "t", summary: "" } };
  assert.equal(headlineOf(asked, name, idle).who, "红方想撤销一步");
  assert.equal(headlineOf({ ...asked, undoRequest: { ...asked.undoRequest, steps: 4 } }, name, idle).who, "红方想撤销 4 步");
  assert.equal(headlineOf({ ...asked, you: "p1" }, name, idle).who, "等蓝方答复撤销请求");
});

test("对方在选：有说明就照说明写", () => {
  const wait = (waitText) => acting({ action: { phase: "activation", activeSeat: "p1", waitingFor: "p1", available: [], actionsLeft: 1, movementPoints: 0, choice: { optionCount: 2, waitText } } }, "p1");
  assert.equal(headlineOf(wait("选重装兵的落点"), name, idle).who, "等红方选重装兵的落点");
  assert.equal(headlineOf(wait(undefined), name, idle).who, "等红方选择");
  assert.equal(headlineOf(wait("选重装兵的落点"), name, { ...idle, figure: "步兵 1", actionsLeft: 2 }).act, "步兵 1 正在行动，还剩 2 个行动");
});

test("还没人行动：让这一方挑一个", () => {
  const open = (you) => headlineOf(table({ you, action: { phase: "activation", activeSeat: you, available: [], actionsLeft: 0, movementPoints: 0 } }), name, idle);
  assert.deepEqual(open("p2"), { seat: "p2", mine: true, who: "轮到你", act: "选一名英雄开始行动" });
  assert.equal(open("p1").act, "选一组开始行动");
});

test("给谁挑上场的格子：写摆放谁", () => {
  const picking = acting({ action: { phase: "activation", activeSeat: "p2", waitingFor: "p2", available: [], actionsLeft: 0, movementPoints: 0, choice: { optionCount: 2, id: "c", options: [] } } });
  const line = headlineOf(picking, name, { ...idle, placing: "步兵", prompt: "选择步兵的部署格" });
  assert.deepEqual([line.who, line.act], ["摆放 步兵", "点亮着的格子"]);
});

test("轮末、结局", () => {
  assert.equal(headlineOf(table({ statusStarting: true }), name, idle).who, "正在结算这一轮");
  assert.equal(headlineOf(table({ story: { result: {} } }), name, idle).who, "任务结束");
  assert.equal(headlineOf(table({ campaignTaskStatus: "settled", story: { result: {} } }), name, idle).who, "任务已结算");
  assert.equal(headlineOf(table({ figures: [] }), name, idle).who, "准备开局");
});
