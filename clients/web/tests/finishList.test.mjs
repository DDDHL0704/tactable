// 手动结束任务的列表：同名结局要分得清（RE-027）。内容都是占位的。写法同 skirmishEnd.test.mjs。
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
  optimizeDeps: { noDiscovery: true, include: [] },
});
after(() => vite.close());
const { StoryCommand } = await vite.ssrLoadModule("/src/campaign/StoryParts.tsx");

const book = { id: "grey-harbor", name: "Grey Harbor", sides: { p1: { name: "巡防军" }, p2: { name: "游击队" } } };
const at = { storybookId: "grey-harbor", heroes: 2, trackers: [{ id: "crates", name: "剩下的补给箱", owner: null, value: 7 }] };
const xp = (seat, unit) => ({ seat, kind: "value", name: "XP", nameZh: "经验值", amount: 1, unit });
const influence = { seat: "p1", kind: "value", name: "Influence", nameZh: "影响力", amount: 1 };
const credits = (more = {}) => ({ seat: "p2", kind: "value", name: "Credits", nameZh: "信用点", amount: 25, unit: "perHero", ...more });
const result = (id, winner, textZh, rewards) => ({ id, winner, story: { text: `${id} in English`, textZh }, rewards });

/** 列表每一项写了什么：[胜方, 摘要, ...奖励]。 */
const list = (results) => {
  const html = renderToStaticMarkup(createElement(StoryCommand, { book, notes: [], pending: [], results, rewardsAt: at, onTrigger() {}, onEnd() {} }));
  return [...html.matchAll(/<li[^>]*>(.*?)<\/li>/g)].map(([, li]) => {
    assert.match(li, /<button>结束<\/button>$/);
    return [...li.matchAll(/<(b|span|small)(?: [^>]*)?>([^<]*)</g)].map((m) => m[2]);
  });
};
const rewardsOf = (...rewards) => list([result("a", "p1", "码头守住了。", rewards)])[0].slice(2);

test("文字整段相同：靠奖励分清", () => {
  assert.deepEqual(list([
    result("early", "p1", "码头失守。", [xp("p1"), influence]),
    result("late", "p1", "码头失守。", [xp("p1"), xp("p2", "eachHero")]),
  ]), [
    ["巡防军胜", "码头失守。", "巡防军另得 经验值 +1 · 影响力 +1"],
    ["巡防军胜", "码头失守。", "巡防军另得 经验值 +1", "游击队另得 每名英雄 经验值 +1"],
  ]);
});

test("第一段相同：摘要改用第一处不同的那段，没有这一段的照旧；另一方同样的开头不受影响", () => {
  assert.deepEqual(list([
    result("signal", "p1", "船没赶上。\n灯塔发来了信号。\n天亮了。", [xp("p1"), credits()]),
    result("silent", "p1", "船没赶上。", [xp("p1")]),
    result("north", "p2", "船离了港。\n\n北面有人接应。"),
    result("south", "p2", "船离了港。\n\n南面有人接应。"),
    result("draw", null, "船没赶上。\n双方都撤了。"),
  ]), [
    ["巡防军胜", "灯塔发来了信号。", "巡防军另得 经验值 +1", "游击队另得 信用点 +50"],
    ["巡防军胜", "船没赶上。", "巡防军另得 经验值 +1"],
    ["游击队胜", "北面有人接应。"],
    ["游击队胜", "南面有人接应。"],
    ["共同结局", "船没赶上。"],
  ]);
});

test("文字和奖励都相同：两项写得一样，不硬凑差别", () => {
  const [a, b] = list([result("a", "p1", "追丢了。", [influence]), result("b", "p1", "追丢了。", [influence])]);
  assert.deepEqual(a, ["巡防军胜", "追丢了。", "巡防军另得 影响力 +1"]);
  assert.deepEqual(b, a);
});

test("要到结算才知道给不给的写“最多”，按条件分几条给的加成一句", () => {
  const saved = (value) => ({ type: "tracker", id: "saved", op: "gte", value });
  assert.deepEqual(rewardsOf(credits({ when: saved(1) }), credits({ when: saved(2) }), credits()), ["游击队另得 信用点 最多 +100 · 信用点 +50"]);
  assert.deepEqual(rewardsOf({ ...influence, kind: "agendaDraw", nameZh: "额外议程牌", amount: 3, optionalAgendaDraw: true }), ["巡防军另得 额外议程牌 最多 +3 张"]);
});

test("只在某本故事书里给的奖励，按现在这本决定写不写", () => {
  const only = (storybookId) => ({ type: "storybook", storybookId });
  assert.deepEqual(rewardsOf({ ...influence, when: only("other") }), []);
  assert.deepEqual(rewardsOf({ ...influence, when: { type: "not", condition: only("other") } }), ["巡防军另得 影响力 +1"]);
});

test("按计数给的照现在的计数算，不够一份就不写；物品、单位照结算页的叫法", () => {
  assert.deepEqual(rewardsOf({ ...influence, unit: "perTrackerStep", trackerId: "crates", step: 3 }), ["巡防军另得 影响力 +2"]);
  assert.deepEqual(rewardsOf({ ...influence, unit: "perTrackerStep", trackerId: "crates", step: 8 }), []);
  assert.deepEqual(rewardsOf({ seat: "p2", kind: "item", name: "Field Kit", nameZh: "医疗包", amount: 1 }, { seat: "p1", kind: "earnedVillain", name: "Heavy", nameZh: "重装兵" }), ["巡防军另得 重装兵 永久取得", "游击队另得 医疗包 +1 件"]);
});
