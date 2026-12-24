// 剧情读到哪了：同一序号分几次发来的剧情不漏。跑法：cd clients/web && npm test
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
const { parseReadMark, readMark, unreadEvents } = await vite.ssrLoadModule("/src/campaign/readMark.ts");
after(() => vite.close());

const ids = (events) => events.map((e) => e.id);

test("同一序号后到的剧情还算没读", () => {
  const first = [{ id: "old", seq: 3 }, { id: "push", seq: 9 }];
  const mark = readMark(first);
  assert.deepEqual(unreadEvents(first, mark), []);
  assert.deepEqual(ids(unreadEvents([...first, { id: "reveal", seq: 9 }, { id: "twist", seq: 9 }], mark)), ["reveal", "twist"]);
});

test("同一事件在同一序号里又发生一次也算没读", () => {
  const mark = readMark([{ id: "push", seq: 9 }]);
  assert.equal(unreadEvents([{ id: "push", seq: 9 }, { id: "push", seq: 9 }], mark).length, 1);
});

test("旧版只存一个数：那个序号的都算读过", () => {
  const mark = parseReadMark("9");
  assert.deepEqual(ids(unreadEvents([{ id: "a", seq: 9 }, { id: "b", seq: 10 }], mark)), ["b"]);
  assert.equal(parseReadMark(null), null);
  assert.deepEqual(parseReadMark(JSON.stringify(readMark([{ id: "a", seq: 9 }]))), { seq: 9, keys: ["a#1"] });
});
