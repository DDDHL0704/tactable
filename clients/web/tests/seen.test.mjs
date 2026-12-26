// 两人同时点同一个确认只生效一次：哪些操作带桌面序号、带的是哪一份。写法同 shopPrice.test.mjs。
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
const { pinned, seenSeq, watch } = await vite.ssrLoadModule("/src/table/seen.ts");

const view = (seq, by) => ({ seq, you: "p1", log: [{ seq, seat: by }] });

test("结束回合、开关门带序号；摆棋子和加减一格不带", () => {
  for (const type of ["round.end", "door.toggle", "token.flip"]) assert.equal(pinned({ type }, 7).seq, 7);
  assert.equal(pinned({ type: "figure.move", x: 1, y: 1 }, 7).seq, undefined);
  assert.equal(pinned({ type: "tracker.adjust", delta: 1 }, 7).seq, undefined);
  assert.equal(pinned({ type: "roll.modify", damage: 1 }, 7).seq, undefined);
  assert.equal(pinned({ type: "roll.modify", surgeSpent: 1 }, 7).seq, 7);
});

test("点开确认时记下的序号，之后不换成新的", () => {
  const asked = pinned({ type: "round.end" }, 7);
  assert.equal(pinned(asked, 8).seq, 7);
});

test("对方的更新刚到，仍算照旧桌面点的；看清以后算新的", () => {
  const s = watch(watch(null, view(7, "p2"), 0), view(8, "p2"), 1000);
  assert.equal(seenSeq(s, 1100), 7);
  assert.equal(seenSeq(s, 1400), 8);
});

test("自己做的那一步、刚进房，都直接算新的", () => {
  assert.equal(seenSeq(watch(null, view(7, "p2"), 0), 10), 7);
  assert.equal(seenSeq(watch(watch(null, view(7, "p2"), 0), view(8, "p1"), 1000), 1010), 8);
});
