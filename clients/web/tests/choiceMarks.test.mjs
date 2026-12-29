// 待选的候选和能打的目标在地图上怎么框：剧情选项指着门时框哪扇、门框多大、准星的四角、为露候选看整张图时从哪往下摆。写法同 weapons.test.mjs。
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
const { doorAt, doorCells } = await vite.ssrLoadModule("/src/table/objects.ts");
const { cornerBars, doorFrame } = await vite.ssrLoadModule("/src/table/MapView.tsx");
const { spreadTop } = await vite.ssrLoadModule("/src/table/frameMap.ts");

const west = { id: "west", name: "仓库西门", edgeIds: ["v:3,2", "v:3,3"] };
const north = { id: "north", name: "仓库北门", edgeIds: ["h:3,2", "h:4,2"] };
const plain = { id: "h:9,9", name: null, edgeIds: ["h:9,9"] };

test("门两边的格子不重复，横门竖门都算", () => {
  assert.deepEqual(doorCells(west), [{ x: 2, y: 2 }, { x: 3, y: 2 }, { x: 2, y: 3 }, { x: 3, y: 3 }]);
  assert.deepEqual(doorCells(plain), [{ x: 9, y: 8 }, { x: 9, y: 9 }]);
});

test("一格挨着两扇门，按选项里写的名字认", () => {
  assert.equal(doorAt([west, north], { x: 3, y: 2 }, "打开仓库北门")?.id, "north");
  assert.equal(doorAt([west, north], { x: 3, y: 2 }, "仓库西门 · 甲")?.id, "west");
  // 两扇都挨着、名字又对不上：不猜。
  assert.equal(doorAt([west, north], { x: 3, y: 2 }, "关上大门"), undefined);
});

test("没写名字的，提到门又只挨着一扇才算；没提门的照旧框那一格", () => {
  assert.equal(doorAt([west, plain], { x: 9, y: 9 }, "关上大门并锁定")?.id, "h:9,9");
  assert.equal(doorAt([west, plain], { x: 9, y: 9 }, "部署到东侧"), undefined);
  assert.equal(doorAt([west, plain], { x: 6, y: 6 }, "打开仓库西门"), undefined);
});

test("门框围住整扇门，四周各多一点", () => {
  const f = doorFrame(["v:3,2", "v:3,3"]);
  assert.ok(f.x < 3 && f.x + f.w > 3 && f.y < 2 && f.y + f.h > 4);
  assert.ok(f.w < 1 && f.h < 3);
  assert.equal(doorFrame(["坏的"]), null);
});

test("准星四角往里加粗：不超出边框外沿，挨着的两个目标不相碰", () => {
  const bars = cornerBars({ x: 2, y: 2, w: 44, h: 44 }, 4);
  assert.equal(bars.length, 8);
  for (const b of bars) assert.ok(b.x >= 0 && b.y >= 0 && b.x + b.w <= 48 && b.y + b.h <= 48);
  // 四个角各有一横一竖，都比边框粗。
  for (const [x, y] of [[0, 0], [48, 0], [0, 48], [48, 48]])
    assert.equal(bars.filter((b) => (b.x === x || b.x + b.w === x) && (b.y === y || b.y + b.h === y) && Math.min(b.w, b.h) > 4).length, 2);
});

test("窄的门框上，四角不会把框填满", () => {
  const f = doorFrame(["v:3,2", "v:3,3"]);
  const across = cornerBars(f, 0.09).filter((b) => Math.abs(b.y - Math.min(f.y)) < 0.1 && b.h > b.w);
  assert.equal(across.length, 2);
  assert.ok(across[0].w + across[1].w < f.w * 0.7);
});

test("为露候选看整张图：摆在待选区下面；剩不到 120 像素就不让", () => {
  assert.equal(spreadTop(210, 420, true), 210);
  assert.equal(spreadTop(310, 420, true), undefined);
  assert.equal(spreadTop(210, 420, false), undefined);
});
