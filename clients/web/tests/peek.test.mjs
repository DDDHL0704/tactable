// 点开的牌面大图多大、摆在哪（走查 10）：手机横屏左图右文，转屏后不出屏幕，桌面和平板照旧。
// 跑法：cd clients/web && npm test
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
  // 只转用到的文件，不用扫依赖做预打包（扫到一半关服务会报错）。
  optimizeDeps: { noDiscovery: true, include: [] },
});
after(() => vite.close());
const { peekAt, peekBox, scrolling } = await vite.ssrLoadModule("/src/table/Peek.tsx");

const card = (left, top) => ({ left, top, right: left + 75, width: 75, height: 105 });
const inScreen = (at, width, height, view) => at.left >= 8 && at.top >= 8 && at.left + width <= view.w - 8 && at.top + height <= view.h - 8;

test("手机横屏点开的牌左图右文，不超过屏幕高", () => {
  const view = { w: 844, h: 390 };
  assert.deepEqual(peekBox(view, true, 220, 508), { side: true, width: 508, max: 374 });
  // 走查那张手牌的位置。
  assert.ok(inScreen(peekAt(card(745, 147), 508, 308, view, true), 508, 308, view));
  assert.deepEqual(peekBox({ w: 568, h: 320 }, true, 220, 508), { side: true, width: 472, max: 304 });
});

test("又矮又窄排不下两列，悬停预览和只有一张图的，都不并排", () => {
  assert.deepEqual(peekBox({ w: 390, h: 400 }, true, 220, 508), { side: false, width: 220, max: 384 });
  assert.equal(peekBox({ w: 844, h: 390 }, false, 220, 508).side, false);
  // 原图最宽 720，矮屏上旁边留出能点的空。
  assert.deepEqual(peekBox({ w: 667, h: 375 }, true, 720), { side: false, width: 571, max: 359 });
});

test("宽屏点开后转成横屏，按原来的位置也收得进屏幕", () => {
  const view = { w: 844, h: 390 };
  assert.ok(inScreen(peekAt(card(1100, 600), 508, 308, view, true), 508, 308, view));
});

test("桌面和平板照旧：宽 220，贴着那张牌；悬停底边那排的放正上方", () => {
  for (const view of [{ w: 1280, h: 720 }, { w: 768, h: 1024 }, { w: 390, h: 844 }]) assert.deepEqual(peekBox(view, true, 220, 508), { side: false, width: 220, max: view.h - 16 });
  const view = { w: 1280, h: 720 };
  assert.deepEqual(peekAt(card(900, 560), 220, 480, view, true), { left: 668, top: 232 });
  assert.deepEqual(peekAt(card(900, 560), 220, 480, view, false), { left: 900, top: 68 });
});

test("牌的大图横屏左图右文，整张牌都在屏幕里；部署牌竖屏和桌面照旧宽 300", () => {
  // 牌宽按高度收窄的那一档写在样式里，两种牌共用；最长的牌是 472×750，部署牌上下边框共 4 像素。
  const css = readFileSync(new URL("../src/styles.css", import.meta.url), "utf8");
  const [, wide, share] = /\.peek\.side \.unit-peek \{[^}]*width: min\((\d+)px, calc\(var\(--peek-max\) \* ([\d.]+)\)\)/.exec(css);
  for (const view of [{ w: 844, h: 390 }, { w: 740, h: 360 }, { w: 667, h: 375 }, { w: 568, h: 320 }]) {
    const box = peekBox(view, true, 300, 508);
    assert.equal(box.side, true);
    const width = Math.min(Number(wide), box.max * Number(share));
    assert.ok((width * 750) / 472 + 4 <= box.max, `${view.w}×${view.h} 牌太高`);
    // 右边的说明至少排得下十几个字一行。
    assert.ok(box.width - width - 8 >= 220, `${view.w}×${view.h} 说明太窄`);
  }
  for (const view of [{ w: 390, h: 844 }, { w: 1280, h: 720 }]) assert.deepEqual(peekBox(view, true, 300, 508), { side: false, width: 300, max: view.h - 16 });
  // 鼠标悬停的不改。
  assert.equal(peekBox({ w: 844, h: 390 }, false, 300, 508).side, false);
});

test("在大图上滑：长说明正滚着的不收，放得下的一滑就收", () => {
  assert.equal(scrolling({ scrollHeight: 420, clientHeight: 344 }), true);
  assert.equal(scrolling({ scrollHeight: 200, clientHeight: 200 }), false);
  assert.equal(scrolling(null), false);
});

test("竖屏下半截点开的预览转成横屏，整张都在屏幕里；转回竖屏回到原位", () => {
  const upright = { w: 390, h: 844 };
  // 走查点到的几处：组军页的牌、部署牌，桌边头像，棋子详情的大头像。
  for (const [left, top] of [[30, 575], [40, 590], [84, 655], [190, 764], [20, 468]]) {
    const before = peekAt(card(left, top), 300, 560, upright, false);
    assert.ok(inScreen(before, 300, 560, upright), `${left},${top} 竖屏`);
    for (const view of [{ w: 844, h: 390 }, { w: 740, h: 360 }, { w: 568, h: 320 }]) {
      const box = peekBox(view, true, 300, 508);
      for (const height of [200, box.max]) assert.ok(inScreen(peekAt(card(left, top), box.width, height, view, false), box.width, height, view), `${left},${top} 转到 ${view.w}×${view.h} 高 ${height}`);
    }
    assert.deepEqual(peekAt(card(left, top), 300, 560, upright, false), before);
  }
});

test("鼠标指着的都在屏幕里，放正上方时位置不变", () => {
  const view = { w: 1280, h: 720 };
  for (const top of [560, 640, 712]) assert.equal(peekAt(card(600, top), 220, 480, view, false).top, top - 12 - 480);
});

test("鼠标悬停的说明太长、上下排比屏幕还高时改成左图右文；放得下的、窄屏的照旧", () => {
  const view = { w: 1280, h: 720 };
  assert.deepEqual(peekBox(view, false, 220, 508, true), { side: true, width: 508, max: 704 });
  assert.deepEqual(peekBox(view, false, 220, 508, false), { side: false, width: 220, max: 704 });
  assert.deepEqual(peekBox({ w: 390, h: 844 }, false, 220, 508, true), { side: false, width: 220, max: 828 });
  // 只有一张图、没有说明的不并排。
  assert.equal(peekBox(view, false, 560, undefined, true).side, false);
  for (const left of [20, 600, 1190]) assert.ok(inScreen(peekAt(card(left, 600), 508, 350, view, false), 508, 350, view));
});
