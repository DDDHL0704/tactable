// 整备流水、结算战报里新添的换牌走哪几趟。写法同 payout.test.mjs。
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
const { tripsOf } = await vite.ssrLoadModule("/src/campaign/trips.ts");

const line = (at, text, changes, more) => ({ at, seat: "p2", text, changes, ...more });
const move = (fromZoneId, toZoneId, cardId, more) => ({ kind: "cardMove", amount: 1, fromZoneId, toZoneId, cardId, ...more });
const old = line("1", "开始整备");

test("买到的从货架去他那一件，找不到那件就去他的头像；卖掉的离开", () => {
  const buy = line("2", "买下", [{ kind: "balance", order: 1 }, move("shopOffers", "owned", "gun", { groupId: "h1", order: 2 })], { transaction: { ownedCardId: "o7" } });
  assert.deepEqual(tripsOf([old], [old, buy]), [{ cardId: "gun", from: ["shelf:gun"], to: ["own:o7", "own:gun", "who:h1"] }]);
  const sell = line("3", "卖掉", [move("owned", "removed", "gun")], { transaction: { ownedCardId: "o7" } });
  assert.deepEqual(tripsOf([old, buy], [old, buy, sell]), [{ cardId: "gun", from: ["own:o7", "own:gun"], to: [] }]);
});

test("结算按 order 一张张领，牌归谁看它自己的那一席，不看是谁点的确认", () => {
  const pay = [line("2", "领牌", [move("reward", "owned", "b", { order: 2, seat: "p1" }), move("reward", "owned", "a", { order: 1, seat: "p2", groupId: "h2" })])];
  assert.deepEqual(tripsOf([old], [old, ...pay]).map((t) => [t.cardId, t.to.at(-1)]), [["a", "who:h2"], ["b", "who:p1"]]);
});

test("不补演：接不上的、撤掉的、没离手的、看不见牌面的、旧记录都不走", () => {
  assert.deepEqual(tripsOf([line("0", "别处的")], [old, line("2", "买", [move("class", "owned", "x")])]), []);
  const quiet = [line("2", "撤掉的", [move("class", "owned", "x")], { undone: true }), line("3", "装上", [move("owned", "owned", "x", { event: "attach" })]), line("4", "暗的", [move("agendaOffers", "agendaPool")]), line("5", "旧的")];
  assert.deepEqual(tripsOf([old], [old, ...quiet]), []);
  // 一模一样的两行，认后面那一行。
  assert.deepEqual(tripsOf([old, old], [old, old]), []);
});
