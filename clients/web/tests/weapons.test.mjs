// 改装装在哪件武器上：按持有编号配对，两把同名武器也分得清。写法同 shopPrice.test.mjs。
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
const { weaponLabel, weaponOf } = await vite.ssrLoadModule("/src/table/weapons.ts");

const cards = [
  { id: "rifle", name: "Rifle", nameZh: "步枪" },
  { id: "scope", name: "Scope", nameZh: "瞄准镜" },
  { id: "grip", name: "Grip", nameZh: "握把" },
];
const defs = new Map(cards.map((c) => [c.id, c]));
// 两把同名的步枪，两张改装都在第二把上。
const row = [
  { id: "a", defId: "rifle", ownedCardId: "o1" },
  { id: "b", defId: "rifle", ownedCardId: "o2" },
  { id: "c", defId: "scope", ownedCardId: "o3", attachedToOwnedCardId: "o2" },
  { id: "d", defId: "grip", ownedCardId: "o4", attachedToOwnedCardId: "o2" },
];
const zones = [{ id: "p1-hand", cards: [] }, { id: "p2-hero-x", cards: row }];

test("选武器时只有装着改装的那把带上改装名", () => {
  assert.equal(weaponLabel("步枪", zones, cards, "a"), "步枪");
  assert.equal(weaponLabel("步枪", zones, cards, "b"), "步枪（瞄准镜、握把）");
  assert.equal(weaponLabel("徒手", zones, cards, "不在桌上"), "徒手");
});

test("改装牌说得出装在哪件武器上", () => {
  assert.equal(weaponOf(row, defs, row[2]), "步枪");
  assert.equal(weaponOf(row, defs, row[0]), null);
  assert.equal(weaponOf(row.slice(2), defs, row[2]), null);
});
