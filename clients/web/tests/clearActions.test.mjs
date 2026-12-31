// 按钮能不能点、写什么：标记详情的互动、只有一个目标的“互动”、同名选项、出错条、进房按钮。写法同 weapons.test.mjs。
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
const { doorActor, fillable, regionShort, regionStep, shortText, soleInteraction, tokenUse } = await vite.ssrLoadModule("/src/table/activation.ts");
const { optionFace, placed, regionLabel, tileCellsOf, tileName } = await vite.ssrLoadModule("/src/table/choiceText.ts");
const { errorText } = await vite.ssrLoadModule("/src/table/errorText.ts");
const { roomEntry } = await vite.ssrLoadModule("/src/campaign/activeChoices.ts");

const interact = (o) => ({ id: "interact", type: "interact", label: "互动", enabled: true, targetIds: ["box"], ...o });
const table = (o = {}) => ({
  you: "p2",
  activation: { seat: "p2", figureId: "hero" },
  action: { activeSeat: "p2", figureId: "hero", choice: null, available: [interact(o.interact)] },
  ...o.view,
});

test("激活中：箱子在服务器列的目标里才能点，隔着墙的跟着状态条变灰", () => {
  assert.deepEqual(tokenUse(table(), ["box"], false), { actor: "hero", target: "box", reason: null });
  // 附加格点的是整个物件，目标可能只列了主标记。
  assert.equal(tokenUse(table(), ["part", "box"], false).target, "box");
  assert.deepEqual(tokenUse(table(), ["far"], false), { actor: "hero", target: null, reason: "够不着，或现在不能互动" });
  assert.equal(tokenUse(table({ interact: { enabled: false, reason: "没有合法目标" } }), ["box"], false).reason, "没有合法目标");
});

test("开门：互动整个不能用时照服务器原话，只是够不着的由门自己说", () => {
  assert.deepEqual(doorActor(table({ interact: { targetIds: ["gate"] } }), "hero", "gate"), { id: "hero", canOpen: true, reason: null });
  assert.deepEqual(doorActor(table(), "hero", "gate"), { id: "hero", canOpen: false, reason: null });
  const why = (o) => doorActor(table({ interact: { enabled: false, targetIds: [], ...o } }), "hero", "gate").reason;
  assert.equal(why({ reason: "本次激活的行动已用完", reasonKind: "blocked" }), "本次激活的行动已用完");
  // 只看 reasonKind，不看那句话写了什么。
  assert.equal(why({ reason: "旁边没有能互动的东西，最近的终端差 2 格", reasonKind: "range" }), null);
});

test("轮到对方、有待选、还没选棋子时都不能点", () => {
  const foe = { seat: "p1", figureId: "guard" };
  assert.equal(tokenUse(table({ view: { activation: foe } }), ["box"], false).reason, "轮到对方行动");
  const base = table().action;
  assert.equal(tokenUse(table({ view: { activation: null, action: { ...base, activeSeat: "p1" } } }), ["box"], false).reason, "轮到对方行动");
  assert.equal(tokenUse(table({ view: { action: { ...base, choice: { id: "c" } } } }), ["box"], false).reason, "等选择完成");
  assert.equal(tokenUse(table({ view: { action: { ...base, figureId: null } } }), ["box"], false).reason, "先选要行动的棋子");
});

test("两次激活之间照旧能补记，拾取不行；自由桌面不看轮到谁，旧服务器全放行", () => {
  const between = { activation: null, action: { ...table().action, figureId: null } };
  assert.deepEqual(tokenUse(table({ view: between }), ["box"], false), { actor: null, target: null, reason: null });
  assert.equal(tokenUse(table({ view: between }), ["box"], true).reason, "开始激活后才能拾取");
  const free = { freeSetup: true, activation: null, action: { ...between.action, activeSeat: "p1" } };
  assert.equal(tokenUse(table({ view: free }), ["box"], false).reason, null);
  assert.equal(tokenUse({ you: "p2", activation: null }, ["box"], true).reason, null);
});

test("“互动”只有一个目标时写会做什么", () => {
  assert.equal(soleInteraction(interact({ targetLabels: { box: "领取补给箱" } })), "领取补给箱");
  assert.equal(soleInteraction(interact({ targetLabels: { box: "互动：控制台" } })), "控制台");
  // 区域的编号两处都列，算一个。
  assert.equal(soleInteraction(interact({ targetIds: ["r"], targetRegions: [{ id: "r" }], targetLabels: { r: "撤离（1 移动点）" } })), "撤离（1 移动点）");
  assert.equal(soleInteraction(interact({ targetIds: ["box", "door"], targetLabels: { box: "领取补给箱" } })), null);
  assert.equal(soleInteraction(interact({ enabled: false, targetLabels: { box: "领取补给箱" } })), null);
  assert.equal(soleInteraction(interact()), null);
});

test("走到撤离口还差那 1 点移动：服务器列了才说，说清花几点", () => {
  const at = (o) => regionStep(interact({ targetIds: ["r"], targetRegions: [{ id: "r" }], targetLabels: { r: "撤离（1 移动点）" }, ...o }));
  assert.equal(at(), "按“互动”撤离，花 1 移动点");
  // 服务器分开给了就照它，免费的不用说。
  const now = (movementPointCost) => at({ targetRegions: [{ id: "r", actionLabel: "登船", movementPointCost }], targetLabels: {} });
  assert.deepEqual([now(2), now(0), now(undefined)], ["按“互动”登船，花 2 移动点", null, null]);
  // 移动点不够时服务器不列；花行动的区域互动不是差这一步。
  assert.equal(at({ enabled: false }), null);
  assert.equal(at({ targetLabels: { r: "搜查货舱" } }), null);
  assert.equal(at({ targetRegions: null }), null);
  // 两处都行时说不准是哪一处。
  assert.equal(at({ targetRegions: [{ id: "r" }, { id: "s" }], targetLabels: { r: "撤离（1 移动点）", s: "登船（2 移动点）" } }), null);
  assert.equal(regionStep(undefined), null);
});

test("站在撤离口上移动点不够：说清是哪一处、还差几点", () => {
  const at = (o) => shortText(interact({ enabled: false, regionShortfalls: [{ id: "r", label: "撤离口", cost: 2, missing: 1 }], ...o }));
  assert.equal(at(), "撤离口：还差 1 点移动");
  // 几处都差时先说差得少的；互动已经能按、服务器没给时不说。
  assert.equal(at({ regionShortfalls: [{ id: "s", label: "船舱", cost: 3, missing: 3 }, { id: "r", label: "撤离口", cost: 1, missing: 1 }] }), "撤离口：还差 1 点移动");
  assert.equal(at({ enabled: true }), null);
  assert.equal(at({ regionShortfalls: null }), null);
  assert.equal(regionShort(undefined), null);
});

test("撤离口上差的点补得上才叫人补", () => {
  const near = { type: "interact", enabled: false, regionShortfalls: [{ id: "r", label: "撤离口", cost: 2, missing: 2 }] };
  const at = (left, ...more) => fillable({ action: { strainMoveRemaining: left, available: [near, ...more] } });
  const strain = { type: "action.strainMove", enabled: true };
  assert.equal(at(0, { type: "move", enabled: true }), 2);
  assert.equal(at(2, { type: "move", enabled: false }, strain), 2);
  // 行动用完，疲劳只够换 1 点。
  assert.equal(at(1, { type: "move", enabled: false }, strain), undefined);
  assert.equal(at(2, { ...strain, enabled: false }), undefined);
  assert.equal(fillable({ action: null }), undefined);
});

test("只有同名的按钮带位置", () => {
  const items = [
    { label: "哨兵", at: { x: 2, y: 0 } },
    { label: "哨兵", at: { x: 5, y: 3 } },
    { label: "补给箱", at: { x: 1, y: 1 } },
    { label: "跳过", at: null },
    { label: "跳过", at: null },
  ];
  assert.deepEqual(placed(items).map((i) => i.label), ["哨兵（第 1 行第 3 列）", "哨兵（第 4 行第 6 列）", "补给箱", "跳过", "跳过"]);
});

test("出错条：连上后改口，等对方选时不提撤销，过了就收起", () => {
  const lost = { text: "正在重新连接，这步没有发出", code: "notSent" };
  assert.equal(errorText(lost, false, null), lost.text);
  assert.equal(errorText(lost, true, null), "连接已恢复，上一步没有发出");
  const pending = { text: "还有待选，请先完成选择或撤销", code: "choicePending" };
  assert.equal(errorText(pending, true, "me"), pending.text);
  assert.equal(errorText(pending, true, "红方"), "等红方选完再操作");
  assert.equal(errorText(pending, true, null), null);
  assert.equal(errorText({ text: "没有可达格" }, true, null), "没有可达格");
  assert.equal(errorText(null, true, null), null);
});

test("没进过的任务房间写“进房”", () => {
  const read = new Set(["story-brief:room-1:mission-1"]);
  globalThis.localStorage = { getItem: (k) => (read.has(k) ? "1" : null) };
  assert.equal(roomEntry("room-2", "mission-1", true), "进房");
  assert.equal(roomEntry("room-1", "mission-1", true), "回房选择");
  assert.equal(roomEntry("room-1", "mission-1", false), "回到任务");
});

test("选带哪组盟友时画它的部署卡，编号本来就是牌的照旧", () => {
  const cards = [{ id: "c-scout" }, { id: "c-form" }];
  const units = new Map([["scout", { id: "scout", cardId: "c-scout" }], ["plain", { id: "plain" }]]);
  assert.equal(optionFace("unit:scout", cards, units)?.id, "c-scout");
  assert.equal(optionFace("scout", cards, units)?.id, "c-scout");
  assert.equal(optionFace("c-form", cards, units)?.id, "c-form");
  assert.equal(optionFace("unit:plain", cards, units), undefined);
  assert.equal(optionFace("skip", cards, units), undefined);
});

test("区域互动一项一个价：没写进名字的补上，0 点写不花，没给的照原文", () => {
  const at = (label, more) => regionLabel({ label, region: { id: "exit", label: "出口", cells: [], ...more } });
  assert.equal(at("花移动点撤离", { actionLabel: "花移动点撤离", movementPointCost: 2 }), "花移动点撤离（2 移动点）");
  assert.equal(at("花移动点撬锁（技术检定）", { actionLabel: "花移动点撬锁", movementPointCost: 1 }), "花移动点撬锁（1 移动点）（技术检定）");
  assert.equal(at("花移动点撤离", { actionLabel: "花移动点撤离", movementPointCost: 0 }), "花移动点撤离（不花移动点）");
  assert.equal(at("撤离（1 移动点）", { actionLabel: "撤离", movementPointCost: 1 }), "撤离（1 移动点）");
  assert.equal(at("搜查", { actionLabel: "搜查" }), "搜查");
  assert.equal(regionLabel({ label: "攻击" }), "攻击");
});

test("板块按钮只写板块名，带前缀的也认；剧本自己起名的区域照原文", () => {
  const map = { tileCells: { "01A": [[2, 3]] } };
  assert.equal(tileName("01A", map, []), "01A");
  assert.equal(tileName("tile:01A", map, []), "01A");
  assert.deepEqual(tileCellsOf("tile:01A", map, []), [[2, 3]]);
  const own = [{ id: "01A", cells: [[5, 5]] }];
  assert.equal(tileName("tile:01A", map, own), null);
  assert.deepEqual(tileCellsOf("tile:01A", map, own), [[5, 5]]);
  assert.equal(tileName("token:1", map, []), null);
});
