// 占好几格的棋子落位：横竖分开挑，点哪一格都找得到盖得住它的落法。写法同 moments.test.mjs。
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
const { coveredBy, inPose, landingAt, landingFor, landings, optionCell, posesOf } = await vite.ssrLoadModule("/src/table/landing.ts");
const { PosePicker } = await vite.ssrLoadModule("/src/table/PosePicker.tsx");

const spot = (id, x, y, w, h) => ({ id, label: "", cell: { x, y }, ...(w ? { w, h } : {}) });
const choice = (options, kind = "story.placeCell") => ({ id: "c", kind, optionCount: options.length, options });

test("同一格横竖两项分开挑，按各自的编号提交", () => {
  const list = landings(choice([spot("3,4", 3, 4, 2, 1), spot("3,4:turn", 3, 4, 1, 2), spot("5,4", 5, 4, 2, 1)]));
  assert.deepEqual(posesOf(list), ["wide", "tall"]);
  assert.equal(landingAt(inPose(list, "wide"), 3, 4).key, "3,4");
  assert.equal(landingAt(inPose(list, "tall"), 3, 4).key, "3,4:turn");
  // 点底座盖得到的另一格，也放得下去；盖不到的地方没有。
  assert.equal(landingAt(inPose(list, "wide"), 4, 4).key, "3,4");
  assert.equal(landingAt(inPose(list, "tall"), 3, 5).key, "3,4:turn");
  assert.equal(landingAt(inPose(list, "tall"), 4, 4), undefined);
  assert.deepEqual(coveredBy(inPose(list, "wide")).map((c) => `${c.x},${c.y}`), ["3,4", "4,4", "5,4", "6,4"]);
});

test("先列哪种朝向就默认哪种；方底座没有横竖", () => {
  assert.deepEqual(posesOf(landings(choice([spot("1,1", 1, 1, 1, 2), spot("1,1:turn", 1, 1, 2, 1)]))), ["tall", "wide"]);
  const square = landings(choice([spot("1,1", 1, 1, 2, 2)]));
  assert.deepEqual(posesOf(square), []);
  assert.equal(inPose(square, undefined).length, 1);
});

test("旧待选没有宽高时照旧按一格算；效果放置带宽高的也是落点", () => {
  assert.deepEqual(optionCell("story.placeCell", spot("1,2", 1, 2)), { x: 1, y: 2, w: 1, h: 1 });
  assert.equal(optionCell("story.placeCell", { id: "1,2", label: "停在这里" }), null);
  assert.deepEqual(optionCell("effect.pick", { id: "cell:4:5:turn", label: "", cell: { x: 4, y: 5 }, w: 1, h: 2 }), { x: 4, y: 5, w: 1, h: 2 });
  assert.deepEqual(optionCell("effect.pick", { id: "cell:4:5", label: "" }), { x: 4, y: 5, w: 1, h: 1 });
  // 打大型目标选的是瞄准哪一格，不带宽高，不当落点。
  assert.equal(optionCell("attack.cell", spot("0", 4, 5)), null);
});

const panel = (landing) => renderToStaticMarkup(createElement(PosePicker, { onPose() {}, sending: false, ...landing }));

test("横放竖放的开关，放不下的朝向点不了；看好位置才出“放在这里”", () => {
  const both = panel({ pose: "wide", poses: ["wide", "tall"] });
  assert.match(both, /aria-pressed="true"[^>]*><i class="wide"/);
  assert.match(both, /aria-pressed="false"[^>]*><i class="tall"/);
  assert.doesNotMatch(both, /disabled|放在这里/);
  const one = panel({ pose: "wide", poses: ["wide"], onPlace() {} });
  assert.match(one, /disabled[^>]*><i class="tall"/);
  assert.match(one, /放在这里/);
  // 方底座没有横竖可换。
  assert.doesNotMatch(panel({ poses: [] }), /横放/);
});

const walk = (x, y, cost) => ({ id: `cell:${x}:${y}`, label: "", cell: { x, y }, moveCost: { cost, difficultExtra: 0, enemyExtra: 0 } });

test("走过去的落点服务器只给左上格：底座照走的那枚补，花几点写在底座上", () => {
  const big = landings(choice([walk(3, 4, 2), { id: "attack", label: "原地攻击" }], "action.inserted"), { w: 2, h: 2 });
  assert.deepEqual(big.map(({ x, y, w, h, note, key }) => ({ x, y, w, h, note, key })), [{ x: 3, y: 4, w: 2, h: 2, note: "2", key: "cell:3:4" }]);
  // 只占一格的花费写在格子上，不重写一遍；按格数走的没有花费，底座照样补。
  assert.equal(landings(choice([walk(3, 4, 2)], "effect"), { w: 1, h: 1 })[0].note, undefined);
  assert.equal(landings(choice([{ id: "cell:3:4", label: "", cell: { x: 3, y: 4 } }], "action.inserted"), { w: 2, h: 1 })[0].w, 2);
  // 放下来的不是走，不拿别人的底座去补；服务器给了宽高的以它为准。
  assert.equal(landings(choice([spot("3,4", 3, 4)]), { w: 2, h: 2 })[0].w, 1);
  assert.equal(landings(choice([{ ...walk(3, 4, 1), w: 1, h: 2 }], "effect"), { w: 2, h: 1 })[0].h, 2);
});

test("走过去时站着棋子的格子只认左上格，点自己不会走", () => {
  const list = landings(choice([walk(3, 4, 1)], "action.inserted"), { w: 2, h: 2 });
  assert.equal(landingFor(list, 4, 5, new Set(["4,5"])), undefined);
  assert.equal(landingFor(list, 3, 4, new Set(["3,4"])).key, "cell:3:4");
  assert.equal(landingFor(list, 4, 5, new Set()).key, "cell:3:4");
  assert.equal(landingFor(list, 4, 5, null).key, "cell:3:4");
});
