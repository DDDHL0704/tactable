// 哪几屏用新画面：默认、全看、全退三种，记在本机。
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
  optimizeDeps: { noDiscovery: true, include: [] },
});
after(() => vite.close());

const kept = new Map();
globalThis.localStorage = { getItem: (k) => kept.get(k) ?? null, setItem: (k, v) => void kept.set(k, v), removeItem: (k) => void kept.delete(k) };
const open = (search) => (globalThis.location = { search });
const { deskPages, motionOn, pageOn } = await vite.ssrLoadModule("/src/table/skin.ts");
const on = () => ["upgrade", "shop", "pick", "loadout", "settle"].filter((p) => pageOn(p));

test("默认只有升级和结算是新画面，别的要带地址才看得到", () => {
  open("");
  assert.deepEqual(on(), ["upgrade", "settle"]);
  open("?pages=bridge");
  assert.equal(on().length, 5);
  // 记在本机：地址里没有了也还在，直到换别的。
  open("");
  assert.equal(on().length, 5);
  open("?pages=off");
  assert.deepEqual(on(), []);
  open("");
  assert.deepEqual(on(), []);
  open("?pages=on");
  assert.deepEqual(on(), ["upgrade", "settle"]);
});

test("牌桌退回旧样子，盖在上面的结算也是旧的", () => {
  open("?skin=off");
  assert.equal(deskPages(), false);
  open("?skin=bridge");
  assert.equal(deskPages(), true);
});

test("牌桌默认是新的演法，退回以前的记在本机；预览时记过打开的照常", () => {
  open("");
  assert.equal(motionOn(), true);
  kept.set("tactable.motion", "on");
  assert.equal(motionOn(), true);
  open("?motion=off");
  assert.equal(motionOn(), false);
  open("");
  assert.equal(motionOn(), false);
  open("?motion=on");
  assert.equal(motionOn(), true);
  open("");
  assert.equal(motionOn(), true);
});
