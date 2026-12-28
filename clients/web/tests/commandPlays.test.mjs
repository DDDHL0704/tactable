// 遭遇战手牌哪张能打（QueryCommandPlays）：什么时候问、过期的回答丢不丢、每张牌怎么读。
// 跑法：cd clients/web && npm test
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
  // 只转用到的文件，不用扫依赖做预打包（扫到一半关服务会报错）。
  optimizeDeps: { noDiscovery: true, include: [] },
});
after(() => vite.close());
const { canSubmit, cardPlay, playsAsker } = await vite.ssrLoadModule("/src/table/commandPlays.ts");
const { CardRow } = await vite.ssrLoadModule("/src/table/CardArea.tsx");

/** 手里攥着回话的服务器：每次查询记下来，由测试决定什么时候回、回什么。 */
const desk = () => {
  const sent = [];
  const shown = [];
  const ask = playsAsker((plays) => new Promise((reply, fail) => sent.push({ plays, reply, fail })), (a) => shown.push(a));
  return { sent, shown, ask };
};
const settle = () => new Promise((r) => setTimeout(r));
const view = (viewOrder) => ({ viewOrder });
const reply = (viewOrder, more = {}) => ({ viewOrder, canSubmit: false, reason: "请至少选择一张指令牌", cards: [], ...more });

test("连着来几个视图：路上只有一次查询，回来只为最新的再问一次", async () => {
  const { sent, shown, ask } = desk();
  const none = [];
  ask({ view: view(1), plays: none });
  ask({ view: view(2), plays: none });
  ask({ view: view(3), plays: none });
  assert.equal(sent.length, 1);
  sent[0].reply(reply(1));
  await settle();
  assert.equal(sent.length, 2);
  assert.deepEqual(shown, []);
  sent[1].reply(reply(3));
  await settle();
  assert.equal(sent.length, 2);
  assert.deepEqual(shown.map((a) => a.viewOrder), [3]);
});

test("等的时候已选变了、换了连接：旧回答丢掉重问", async () => {
  const { sent, shown, ask } = desk();
  const none = [];
  const one = [{ cardId: "a" }];
  const same = view(5);
  ask({ view: same, plays: none });
  ask({ view: same, plays: one });
  sent[0].reply(reply(5));
  await settle();
  assert.deepEqual(shown, []);
  assert.equal(sent[1].plays, one);
  // 重连后序号从头数，可能撞上同一个数：视图不是同一份就不认。
  ask({ view: view(5), plays: one });
  sent[1].reply(reply(5, { canSubmit: true }));
  await settle();
  assert.deepEqual(shown, []);
  sent[2].reply(reply(5, { canSubmit: true }));
  await settle();
  assert.equal(shown.length, 1);
  assert.equal(shown[0].plays, one);
});

test("回答比手上的视图新：先不用，也不追着问，等那份视图来了再问", async () => {
  const { sent, shown, ask } = desk();
  ask({ view: view(1), plays: [] });
  sent[0].reply(reply(2));
  await settle();
  assert.deepEqual([shown.length, sent.length], [0, 1]);
  ask({ view: view(2), plays: [] });
  assert.equal(sent.length, 2);
});

test("查询失败报空，下一份视图照样再问；不用问了，晚到的回答不作数", async (t) => {
  t.mock.method(console, "warn", () => {});
  const { sent, shown, ask } = desk();
  ask({ view: view(1), plays: [] });
  sent[0].fail(new Error("断了"));
  await settle();
  assert.deepEqual(shown, [null]);
  ask({ view: view(2), plays: [] });
  assert.equal(sent.length, 2);
  ask(null);
  sent[1].reply(reply(2));
  await settle();
  assert.deepEqual([shown.length, sent.length], [1, 2]);
});

const free = { id: "free", name: "Free", nameZh: "整备", deck: "command" };
const bound = { id: "bound", name: "Bound", nameZh: "突击", deck: "command", commandUser: { anyFigure: true } };
const option = (cardId, more = {}) => ({ cardId, playable: false, figureIds: [], withoutFigure: false, reason: null, ...more });
const standing = ["f1", "f2"];

test("描亮边照服务器的回答；要和别的牌合用的也描，但不能单独打", () => {
  const queue = [];
  const answer = {
    ...reply(1),
    plays: queue,
    cards: [
      option("a", { playable: true, withoutFigure: true }),
      option("b", { playable: true, figureIds: ["f1"] }),
      option("c", { reason: "没有合法目标", queueOnlyFigureIds: ["f2"] }),
      option("d", { reason: "没有合法目标" }),
    ],
  };
  const of = (id, def = bound) => cardPlay(answer, queue, id, def, standing);
  assert.deepEqual(of("a", free), { lit: true, allowed: true, withoutFigure: true, users: [], direct: [], reason: null });
  assert.deepEqual(of("b"), { lit: true, allowed: true, withoutFigure: false, users: ["f1"], direct: ["f1"], reason: null });
  assert.deepEqual(of("c"), { lit: true, allowed: true, withoutFigure: false, users: ["f2"], direct: [], reason: "没有合法目标" });
  assert.deepEqual(of("d"), { lit: false, allowed: false, withoutFigure: false, users: [], direct: [], reason: "没有合法目标" });
});

test("还没有回答、刚抽到手的牌：不描边，按钮放行，要棋子的给在场的挑", () => {
  assert.deepEqual(cardPlay(null, [], "a", free, standing), { lit: false, allowed: true, withoutFigure: true, users: [], direct: [], reason: null });
  assert.deepEqual(cardPlay(null, [], "b", bound, standing), { lit: false, allowed: true, withoutFigure: false, users: standing, direct: standing, reason: null });
  const old = { ...reply(1), plays: [], cards: [option("a")] };
  const fresh = cardPlay(old, [], "new", bound, standing);
  assert.deepEqual([fresh.lit, fresh.allowed], [false, true]);
  // 查询失败时排着的牌也不描，但照样能拿下来、能交。
  const queued = cardPlay(null, [{ cardId: "a" }], "a", free, standing);
  assert.deepEqual([queued.lit, queued.allowed], [false, true]);
});

test("一张都没列还带原因：整手都不能打，写同一句", () => {
  const answer = { ...reply(1), plays: [], reason: "本轮不能打出指令牌" };
  assert.deepEqual(cardPlay(answer, [], "a", free, standing), { lit: false, allowed: false, withoutFigure: false, users: [], direct: [], reason: "本轮不能打出指令牌" });
});

test("整批能不能交看这一批的回答；排上的牌一直描着，交不了的原因写在它上面", () => {
  const queue = [{ cardId: "c", figureId: "f2" }];
  const wait = { ...reply(1), plays: [], cards: [] };
  assert.equal(canSubmit(null, queue), true);
  // 刚加进去、回答还是上一批的：先不能交。
  assert.equal(canSubmit(wait, queue), false);
  const short = { ...reply(1), plays: queue, reason: "还不能宣告攻击", cards: [option("c", { reason: "不能同名" }), option("e", { playable: true, figureIds: ["f2"] })] };
  assert.equal(canSubmit(short, queue), false);
  assert.deepEqual(cardPlay(short, queue, "c", bound, standing), { lit: true, allowed: true, withoutFigure: false, users: [], direct: [], reason: "还不能宣告攻击" });
  assert.equal(canSubmit({ ...short, canSubmit: true, reason: null }, queue), true);
  // 刚拿下来：上一次的回答说它不能再排一张，不能拿来把亮边去掉。
  assert.deepEqual([cardPlay(short, [], "c", bound, standing).lit, cardPlay(short, [], "c", bound, standing).reason], [true, null]);
});

test("手牌区只给能打的描亮边，没有原因那行字；别的牌、只能看的时候不描", () => {
  const defs = new Map([["bound", bound], ["plan", { id: "plan", name: "Plan", nameZh: "增援" }]]);
  const card = (id, defId) => ({ id, defId, faceUp: false, exhausted: false });
  const noop = () => {};
  const how = (c) => ({ lit: c.id === "a", allowed: c.id === "a", withoutFigure: false, users: [], direct: [], reason: "没有合法目标" });
  const commands = { queue: [], setQueue: noop, how, nameOf: String, play: noop };
  const row = (more) => renderToStaticMarkup(createElement(CardRow, { kind: "hand", cards: [card("a", "bound"), card("c", "bound"), card("b", "plan")], defs, seat: "p1", mine: true, onMove: noop, onExhaust: noop, onRemove: noop, commands, ...more }));
  assert.equal(row().match(/playable/g).length, 1);
  assert.doesNotMatch(row(), /没有合法目标/);
  assert.match(row(), /tabindex="0"[^>]*>.*突击/);
  assert.doesNotMatch(row({ mine: false }), /playable/);
});
