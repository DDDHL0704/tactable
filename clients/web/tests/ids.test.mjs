// 从局域网的 http 地址打开时没有 crypto.randomUUID，编号照样生成得出来。写法同 shopPrice.test.mjs。
import { after, beforeEach, test } from "node:test";
import assert from "node:assert/strict";
import { readdirSync, readFileSync } from "node:fs";
import { fileURLToPath } from "node:url";
import { createServer } from "vite";

const root = fileURLToPath(new URL("..", import.meta.url));
const vite = await createServer({
  configFile: false,
  root,
  logLevel: "error",
  appType: "custom",
  server: { middlewareMode: true, ws: false },
  optimizeDeps: { noDiscovery: true, include: [] },
});
after(() => vite.close());
const { newId } = await vite.ssrLoadModule("/src/ids.ts");
const { getIdentity } = await vite.ssrLoadModule("/src/identity.ts");

const V4 = /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/;
beforeEach(() => delete crypto.randomUUID);
/** 换成 http 地址下的样子：randomUUID 没有，getRandomValues 还在。 */
const overHttp = () => Object.defineProperty(crypto, "randomUUID", { value: undefined, configurable: true });

test("没有 randomUUID 时，编号仍是标准的 v4 格式，不重复", () => {
  overHttp();
  assert.equal(crypto.randomUUID, undefined);
  const ids = Array.from({ length: 5000 }, newId);
  for (const id of ids) assert.match(id, V4);
  assert.equal(new Set(ids).size, ids.length);
});

test("有 randomUUID 时格式一样", () => {
  assert.equal(typeof crypto.randomUUID, "function");
  assert.match(newId(), V4);
});

test("新访客从 http 地址进来，拿得到玩家编号", () => {
  overHttp();
  assert.match(getIdentity().playerId, V4);
});

test("别处不直接调 randomUUID：本机测不出来，朋友从 http 地址一打开就报错", () => {
  const files = readdirSync(`${root}/src`, { recursive: true }).filter((f) => /\.tsx?$/.test(f));
  assert.ok(files.length > 50);
  assert.deepEqual(files.filter((f) => readFileSync(`${root}/src/${f}`, "utf8").includes("crypto.randomUUID")), ["ids.ts"]);
});
