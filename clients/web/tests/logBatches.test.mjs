// 日志折叠的用例：攻击结算行只留结论一句，主目标那行“受到 N 点攻击伤害”藏进明细。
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
const { logBatches, logRows, sentences } = await vite.ssrLoadModule("/src/table/logBatches.ts");

const at = "2026-12-23T00:00:00Z";
const batch = (...texts) => logBatches(texts.map((text) => ({ seq: 1, batchId: "b1", at, seat: "p2", text, undone: false })))[0];

test("用武器的攻击：结论一句，受到伤害那行藏起来", () => {
  const b = batch(
    "步兵 1 受到 3 点攻击伤害",
    "重装兵 1 用「长杖」攻击 步兵 1，命中，造成 4 点伤害。电 2，抵消 1，使用 1，剩余 0。 伤害 3（骰面） + 1（电能力）。结算 4 点伤害。",
  );
  assert.deepEqual(b.summary, ["重装兵 1 用「长杖」攻击 步兵 1，命中，造成 4 点伤害。"]);
  assert.equal(b.folded, true);
});

test("不带武器名的攻击照旧折叠", () => {
  const b = batch("步兵 2 受到 2 点攻击伤害", "重装兵 2 攻击 步兵 2，命中，造成 2 点伤害。伤害 2（骰面）。");
  assert.deepEqual(b.summary, ["重装兵 2 攻击 步兵 2，命中，造成 2 点伤害。"]);
});

test("未命中也认", () => {
  const b = batch("重装兵 1 用「长杖」攻击 步兵 1，未命中。攻击骰电 0。");
  assert.deepEqual(b.summary, ["重装兵 1 用「长杖」攻击 步兵 1，未命中。"]);
});

// 服务器写的整行：结论里是结算量，主目标实际扣了多少在最后一句。
const hit = (said, net, real) =>
  `重装兵 1 用「长杖」攻击 步兵 1，命中，造成 ${said} 点伤害。电 0，抵消 0，使用 0，剩余 0。 伤害 4（骰面） + 0（修正） + 0（电能力）。结算 ${net} 点伤害。 主目标实际受到 ${real} 点伤害。`;

test("实际扣的和结算的不一样：两个数都写，展开后第一句也一样", () => {
  const said = "重装兵 1 用「长杖」攻击 步兵 1，命中，结算 3，实际扣 2。";
  assert.deepEqual(batch(hit(3, 3, 2)).summary, [said]);
  const lines = sentences({ text: hit(3, 3, 2) });
  assert.equal(lines[0], said);
  // 明细照服务器原文，不改。
  assert.deepEqual(lines.slice(-2), ["结算 3 点伤害。", "主目标实际受到 2 点伤害。"]);
});

test("伤害被效果改成 0：结论里已经是 0，结算量从明细里取", () => {
  assert.deepEqual(batch(hit(0, 3, 0)).summary, ["重装兵 1 用「长杖」攻击 步兵 1，命中，结算 3，实际扣 0。"]);
});

test("两个数相同照旧只写一个", () => {
  assert.deepEqual(batch(hit(3, 3, 3)).summary, ["重装兵 1 用「长杖」攻击 步兵 1，命中，造成 3 点伤害。"]);
  assert.deepEqual(batch(hit(0, 0, 0)).summary, ["重装兵 1 用「长杖」攻击 步兵 1，命中，造成 0 点伤害。"]);
});

/** 服务器标了种类和骰卡的几行，同一批。 */
const marked = (...lines) => lines.map((l) => ({ seq: 1, batchId: "b1", at, seat: "p2", undone: false, ...l }));
const card = (id, net, damageSuffered) => ({ id, steps: { damage: { net } }, damageSuffered });

test("标了骰卡的结论：数从那张骰卡取，措辞变了也认得出", () => {
  const log = marked(
    { text: "步兵 1 少了 2 点生命", kind: "attack.primary", rollId: "r1" },
    { text: "重装兵 1 打中 步兵 1，造成 3 点伤害。电 0。", kind: "attack.result", rollId: "r1" },
  );
  const [b] = logBatches(log, [card("r2", 9, 1), card("r1", 3, 2)]);
  assert.deepEqual(b.summary, ["重装兵 1 打中 步兵 1，结算 3，实际扣 2。"]);
  assert.deepEqual(b.from, [log[1]]);
  // 骰卡上还没写实际扣了多少，不拿结算的数顶上。
  assert.deepEqual(logBatches(log, [card("r1", 3, undefined)])[0].summary, ["重装兵 1 打中 步兵 1，造成 3 点伤害。"]);
});

test("骰卡滚出列表后，同一条战报还是原来的说法", () => {
  const log = (rollId) => marked({ text: "步兵 1 受到 2 点攻击伤害", kind: "attack.primary", rollId }, { text: hit(3, 3, 2), kind: "attack.result", rollId });
  const before = logBatches(log("r1"), [card("r1", 3, 2)])[0].summary;
  assert.deepEqual(before, ["重装兵 1 用「长杖」攻击 步兵 1，命中，结算 3，实际扣 2。"]);
  assert.deepEqual(logBatches(log(undefined), [])[0].summary, before);
});

test("一批里打了两次：只藏看得到结论的那一次", () => {
  const log = marked(
    { text: "步兵 1 受到 1 点攻击伤害", kind: "attack.primary", rollId: "r2" },
    { text: "步兵 1 受到 2 点攻击伤害", kind: "attack.primary", rollId: "r1" },
    { text: hit(2, 2, 2), kind: "attack.result", rollId: "r1" },
  );
  assert.deepEqual(logBatches(log, [card("r1", 2, 2), card("r2", 1, 1)])[0].summary, ["步兵 1 受到 1 点攻击伤害", "重装兵 1 用「长杖」攻击 步兵 1，命中，造成 2 点伤害。"]);
});

test("标了别的种类的行，不因为措辞像就当成攻击结论", () => {
  const log = marked({ text: "步兵 1 受到 2 点攻击伤害" }, { text: "触发剧情「甲 攻击 乙，命中」。", kind: "story.trigger" });
  assert.deepEqual(logBatches(log)[0].summary, ["步兵 1 受到 2 点攻击伤害", "触发剧情「甲 攻击 乙，命中」。"]);
});

test("服务器写了短句就用整句，原文有别的话的能展开；空串不写，也不拿它顶上", () => {
  const result = { text: hit(3, 3, 2), kind: "attack.result", rollId: "r1", summary: "重装兵 1攻击步兵 1，命中。伤害4，挡掉1，实受2，生命6→4" };
  const [b] = logBatches(marked({ text: "步兵 1 受到 2 点攻击伤害", kind: "attack.primary", rollId: "r1", summary: "步兵 1受2伤害" }, result, { text: "「甲」的「乙」生效。", summary: "" }, { text: "重掷 第 1 颗", summary: "重掷第1颗骰，伤害 1→伤害 2" }), [card("r1", 3, 2)]);
  assert.deepEqual(b.summary, [result.summary, "重掷第1颗骰，伤害 1→伤害 2"]);
  assert.deepEqual([b.from[0].text, b.folded], [result.text, true]);
  // 展开照服务器原文，不改数。
  assert.equal(sentences(result, [card("r1", 3, 2)])[0], "重装兵 1 用「长杖」攻击 步兵 1，命中，造成 3 点伤害。");
  // 短句和原文一样：没有别的可看，不给展开。
  assert.equal(logBatches(marked({ text: "红方抽了2张指令牌", summary: "红方抽了2张指令牌" }))[0].folded, false);
  // 整批都是别处说过的：收起时没有字。旁边还有旧写法的行就照旧显示那一行。
  assert.deepEqual(logBatches(marked({ text: "「甲」生效。", summary: "" }))[0].summary, []);
  assert.deepEqual(logBatches(marked({ text: "步兵 1 宣告攻击" }, { text: "「甲」生效。", summary: "" }))[0].summary, ["步兵 1 宣告攻击"]);
});

test("收起时写清是谁的哪个能力：接连几句只写一次，短句里有的名字不重复", () => {
  const said = (...lines) => logBatches(marked(...lines))[0].summary;
  const plus = { text: "「步兵 1」的「瞄准」生效，本次攻击距离 +2、伤害 +1。", summary: "本次攻击距离+2，伤害+1" };
  assert.deepEqual(said(plus, { text: "「红方」的「急令」生效，本次攻击伤害 +1。", summary: "本次攻击伤害+1" }), ["「步兵 1」的「瞄准」，本次攻击距离+2，伤害+1", "「红方」的「急令」，本次攻击伤害+1"]);
  assert.deepEqual(said(plus, { text: "「步兵 1」的「瞄准」，步兵 2 受到 1 点伤害。", summary: "步兵 2受1伤害，生命3→2" }), ["「步兵 1」的「瞄准」，本次攻击距离+2，伤害+1", "步兵 2受1伤害，生命3→2"]);
  assert.deepEqual(said({ text: "「红方」的「急令」，红方 抽了 2 张指令牌。", summary: "红方抽了2张指令牌" }), ["「急令」，红方抽了2张指令牌"]);
  assert.deepEqual(said({ text: "「浓烟」，步兵 1 获得状态。", summary: "步兵 1获得「浓烟」" }), ["步兵 1获得「浓烟」"]);
});

test("部署选完了只说部署了谁；还在选的时候说正在选", () => {
  assert.deepEqual(batch("正在选部署位置", "部署 步兵 ×2，花费 7，威胁 8 → 1").summary, ["部署 步兵 ×2，花费 7，威胁 8 → 1"]);
  assert.deepEqual(batch("正在选部署位置").summary, ["正在选部署位置"]);
});

test("逐枚摆放共用一个批次，一枚一步：分开算，撤掉最后一枚只划那一枚", () => {
  const put = (seq, undone = false) => ({ seq, batchId: "d1", at, seat: "p1", text: `摆上第 ${seq} 枚`, undone });
  const batches = logBatches([put(5), put(6), put(7, true)]);
  assert.deepEqual(batches.map((b) => [b.summary[0], b.undone]), [["摆上第 5 枚", false], ["摆上第 6 枚", false], ["摆上第 7 枚", true]]);
  assert.equal(new Set(batches.map((b) => b.key)).size, 3);
  assert.deepEqual(logRows(batches, [{ id: "u6", seq: 6 }, { id: "u5", seq: 5 }]).map((r) => r.cut), ["u5", "u6", undefined]);
});

test("能撤的步每一步都有一行：战报里没有的只写步号，排在它该在的位置", () => {
  const line = (seq, batchId) => ({ seq, batchId, at: `2026-12-31T00:00:${seq}Z`, seat: "p2", text: `第 ${seq} 步做的`, undone: false });
  const points = [15, 14, 13, 12, 9, 8].map((seq) => ({ id: `u${seq}`, seq }));
  // 13 这一步引出的剧情另算一批，钮只放在头一批上；14 本席看不到；8、9 已经滚出去了；15 之后还没有战报。
  const rows = logRows(logBatches([line(12, "a"), line(13, "b"), line(13, "c")]), points);
  assert.deepEqual(rows.map((r) => [r.seq, r.cut, Boolean(r.batch)]), [[8, "u8", false], [9, "u9", false], [12, "u12", true], [13, "u13", true], [13, undefined, true], [14, "u14", false], [15, "u15", false]]);
  assert.ok(rows.every((r, i) => !i || r.at >= rows[i - 1].at));
});
