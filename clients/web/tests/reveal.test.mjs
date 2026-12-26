// 指着才露出来的按钮（部署卡删组、骰子重掷和去掉、计数器删除）：触屏一下点不到，鼠标照旧。
// 跑法：cd clients/web && npm test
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
  // 只转用到的文件，不用扫依赖做预打包（扫到一半关服务会报错）。
  optimizeDeps: { noDiscovery: true, include: [] },
});
after(() => vite.close());
const { nextShown } = await vite.ssrLoadModule("/src/ui/reveal.ts");

/** 触屏点一下：进入、按下、离开、点击，和浏览器发的顺序一样。返回按下之后、点击之前的样子（决定点不点得到按钮）和点完的样子。 */
const touch = (now, tap, button = false) => {
  const pressed = nextShown(nextShown(now, "enter", tap, false), "down", tap, false);
  return { pressed, done: nextShown(nextShown(pressed, "leave", tap, false), "click", tap, false, button) };
};

test("触屏第一下只露出按钮，第二下点按钮才执行，点完收起", () => {
  const first = touch(null, true);
  assert.deepEqual(first, { pressed: null, done: "touch" });
  assert.deepEqual(touch(first.done, true, true), { pressed: "touch", done: null });
});

test("只给鼠标的按钮，触屏怎么点都不露出来", () => {
  assert.deepEqual(touch(null, false), { pressed: null, done: null });
  // 触屏笔记本：鼠标正指着、按钮露着时用手指点，按下就先撤掉。
  assert.equal(touch("mouse", false).pressed, null);
});

test("鼠标移上去就露出来，连点几下不收，移开才收", () => {
  for (const tap of [true, false]) {
    let now = nextShown(null, "enter", tap, true);
    assert.equal(now, "mouse");
    for (const on of ["down", "click", "down", "click"]) now = nextShown(now, on, tap, true, true);
    assert.equal(now, "mouse");
    assert.equal(nextShown(now, "leave", tap, true), null);
  }
});
