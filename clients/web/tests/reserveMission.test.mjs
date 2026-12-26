// 打完一关当场定下一关（关末选关）的用例：两席各看到什么，定下的剧情关在星图上怎么排。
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
const { reserving } = await vite.ssrLoadModule("/src/campaign/story.ts");
const { Journey } = await vite.ssrLoadModule("/src/campaign/StoryCampaign.tsx");
const { sampleCampaignStory, storybooks, storyPackage } = await vite.ssrLoadModule("/src/campaign/storyFixture.ts");

const page = (progress, hold = null) =>
  renderToStaticMarkup(createElement(Journey, { book: storybooks[0], progress: { ...sampleCampaignStory, ...progress }, pkg: storyPackage, onStart: () => {}, onSkip: () => {}, hold }));
const count = (html, text) => html.split(text).length - 1;

const options = [{ id: "mission:broken-bridge", label: "断桥" }, { id: "mission:lighthouse", label: "灯塔" }];
// 指挥官方在选：p1 收到选项，p2 只有选项数和在等谁。
const choosing = { you: "p1", next: [], choice: { id: "reserve:7:last", kind: "campaign.preparation", prompt: "请选择下一张剧情任务，选定后不能更改", optionCount: 2, options } };
const waiting = { you: "p2", next: [], waitingFor: "p1", choice: { optionCount: 2 } };

test("两席都认得出正在关末选关", () => {
  assert.equal(reserving({ ...sampleCampaignStory, ...choosing }), true);
  assert.equal(reserving({ ...sampleCampaignStory, ...waiting }), true);
});

test("整备完成后的选关、别的整备待选、终局领奖都不算", () => {
  const next = ["broken-bridge", "lighthouse"];
  assert.equal(reserving({ ...sampleCampaignStory, next, nextKind: "choice", choicesBy: "p1", choice: { ...choosing.choice, id: "campaign:7:last", kind: "campaign.nextMission" } }), false);
  assert.equal(reserving({ ...sampleCampaignStory, next, nextKind: "choice", choicesBy: "p1", waitingFor: "p1", choice: { optionCount: 2 } }), false);
  assert.equal(reserving({ ...sampleCampaignStory, next: [], choice: { ...choosing.choice, id: "preparation:7" } }), false);
  assert.equal(reserving({ ...sampleCampaignStory, next: [], waitingFor: "p1" }), false);
  assert.equal(reserving(null), false);
});

test("等待的一席只写在等谁选，没有选项，也没有开始按钮", () => {
  const html = page(waiting, "等守备军选择");
  assert.equal(count(html, "等守备军选择下一个任务"), 1);
  for (const text of ["领取奖励", "断桥", "灯塔", "开始任务", "战役结束"]) assert.equal(count(html, text), 0, text);
});

test("选的一席星图上没有能开的任务，也不当成战役打完了", () => {
  const html = page(choosing, true);
  for (const text of ["开始任务", "跳过", "没有能打的可选任务", "战役结束"]) assert.equal(count(html, text), 0, text);
});

test("终局等对方领延后的奖励，照旧写领取奖励", () => {
  assert.equal(count(page({ you: "p2", next: [], waitingFor: "p1" }, "等守备军选择"), "等守备军领取奖励"), 1);
});

test("先定下的剧情关排在支线后面，轮到它时就是固定的下一关", () => {
  const before = page({ next: ["fog-yard"], choicesBy: "p2", nextKind: "choice", reservedMissionId: "broken-bridge" });
  assert.equal(count(before, "jr-stop story later"), 1);
  assert.equal(count(before, "断桥"), 1);
  assert.equal(count(before, "开始任务"), 0);
  const turn = page({ next: ["broken-bridge"], nextKind: "mission", reservedMissionId: "broken-bridge" });
  assert.equal(count(turn, " later"), 0);
  assert.equal(count(turn, "jr-stop story next"), 1);
  assert.equal(count(turn, "开始任务"), 1);
});
