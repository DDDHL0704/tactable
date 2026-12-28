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
const { coveredBy, inPose, landingAt, landings, optionCell, posesOf } = await vite.ssrLoadModule("/src/table/landing.ts");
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
