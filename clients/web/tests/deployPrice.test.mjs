// 部署和增援的价签：写真要付的，减到 0 照样写 0，怎么付还要选的写待定。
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
const { costTitle, ThreatCost } = await vite.ssrLoadModule("/src/table/Threat.tsx");
const { applyFixtureOp, fixtureDeployView } = await vite.ssrLoadModule("/src/table/fixture.ts");

const tag = (of) => renderToStaticMarkup(createElement(ThreatCost, { of })).replace(/<svg.*?<\/svg>/, "").replace(/<\/?i[^>]*>/g, "");
const offer = (more) => ({ groupId: "g", kind: "deploy", cost: 6, ...more });

test("价签写实付，减过的划掉牌面原价", () => {
  assert.equal(tag(offer({ actualCost: 6 })), "6");
  assert.match(renderToStaticMarkup(createElement(ThreatCost, { of: offer({ actualCost: 6 }) })), /<svg.*<\/svg>6<\/i>$/);
  assert.equal(tag(offer({ actualCost: 4 })), "<s>6</s>4");
  // 窗口另定基础价时，划掉的仍是牌面原价；比牌面贵就只写要付的。
  assert.equal(tag(offer({ baseCost: 3, actualCost: 3 })), "<s>6</s>3");
  assert.equal(tag(offer({ actualCost: 7 })), "7");
});

test("减到 0 写 0，不当成没有价钱", () => {
  assert.equal(tag(offer({ actualCost: 0 })), "<s>6</s>0");
  assert.equal(tag(offer({ cost: 0, actualCost: 0 })), "0");
  assert.equal(costTitle(offer({ actualCost: 0 }), 5), "花 0 点威胁，剩 5");
});

test("怎么付还要选的写待定，附窗口基础价，没有就附牌面价，不算余额", () => {
  assert.equal(tag(offer({ costPending: true })), "待定 <small>原 6</small>");
  assert.equal(tag(offer({ baseCost: 0, costPending: true })), "待定 <small>原 0</small>");
  assert.equal(costTitle(offer({ costPending: true }), 5), "原价 6，实付看接下来怎么选");
});

test("样例按价签上的数扣，免费的一点不扣", () => {
  const threat = (v) => v.trackers.find((t) => t.id === "threat").value;
  const after = (groupId, type = "status.deploy") => threat(applyFixtureOp(fixtureDeployView, { type, groupId }).view);
  assert.equal(threat(fixtureDeployView), 12);
  assert.equal(after("g6"), 12);
  assert.equal(after("g7"), 9);
  assert.equal(after("g1", "status.reinforce"), 10);
});
