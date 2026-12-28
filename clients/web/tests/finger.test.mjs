// 手指点开的大图什么时候开始接手指：点开的那一下走完就接，紧接着的第二下不漏到底下（RE-018）。
// 事件发在 Node 自带的 EventTarget 上，先后顺序照浏览器派发的来。写法同 cardRow.test.mjs。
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
const { watchFinger } = await vite.ssrLoadModule("/src/ui/finger.ts");

const page = () => {
  const target = new EventTarget();
  const finger = watchFinger(target);
  const send = (type, pointerType = "touch") => target.dispatchEvent(Object.assign(new Event(type), { pointerType }));
  const at = (type, pointerType, clientX, clientY) => target.dispatchEvent(Object.assign(new Event(type), { pointerType, clientX, clientY }));
  let solid = 0;
  return { finger, send, at, open: () => finger.afterTap(() => solid++), solid: () => solid };
};

test("大图在点击派发完以后才画出来：当场就接手指，多快的第二下都接得住", () => {
  const p = page();
  p.send("pointerover");
  p.send("pointerdown");
  p.send("click");
  p.open();
  assert.equal(p.finger.touching(), true);
  assert.equal(p.solid(), 1);
});

test("大图在点击之前就画出来：等这一下的点击走完再接，不抢底下那张牌的点击", () => {
  const p = page();
  p.send("pointerdown");
  p.open();
  assert.equal(p.solid(), 0);
  p.send("click");
  assert.equal(p.solid(), 1);
  // 后面的点击不再重复。
  p.send("click");
  assert.equal(p.solid(), 1);
});

test("这一下变成滑动、或在等的时候收起了，都不挂着", () => {
  const p = page();
  p.send("pointerdown");
  p.open();
  p.send("pointercancel");
  assert.equal(p.solid(), 1);
  p.send("pointerdown");
  p.open()();
  p.send("click");
  assert.equal(p.solid(), 1);
});

test("等不到点击时定时器兜底", (t) => {
  t.mock.timers.enable({ apis: ["setTimeout"] });
  const p = page();
  p.send("pointerdown");
  p.open();
  t.mock.timers.tick(399);
  assert.equal(p.solid(), 0);
  t.mock.timers.tick(1);
  assert.equal(p.solid(), 1);
});

test("鼠标停着、手指点过，浏览器补报的移入不算挪；位置变了才算", () => {
  const p = page();
  let moved = 0;
  const stop = p.finger.onMouseMove(() => moved++);
  const { at } = p;
  at("pointerover", "mouse", 40, 200);
  at("pointermove", "mouse", 40, 200);
  assert.equal(moved, 0);
  // 手指点在别处，随后浏览器按鼠标原来的位置补一次。
  at("pointerdown", "touch", 40, 120);
  at("pointermove", "touch", 42, 121);
  at("pointerover", "mouse", 40, 200);
  at("pointermove", "mouse", 40, 200);
  assert.equal(moved, 0);
  at("pointermove", "mouse", 40, 201);
  assert.equal(moved, 1);
  stop();
  at("pointermove", "mouse", 60, 201);
  assert.equal(moved, 1);
});

test("分得出鼠标和手指，鼠标按着不算手指没走完", () => {
  const p = page();
  p.send("pointerover");
  assert.equal(p.finger.touching(), true);
  p.send("pointerover", "mouse");
  p.send("pointerdown", "mouse");
  assert.equal(p.finger.touching(), false);
  p.open();
  assert.equal(p.solid(), 1);
});
