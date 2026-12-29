// 战报按服务器标的种类认，旧存档没标的从文字里认；换轮收骰卡的先后也在这里。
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
const { isKind, roundTurned, undoneSeq } = await vite.ssrLoadModule("/src/table/logKind.ts");

const line = (seq, text, more = {}) => ({ seq, at: "2026-12-28T00:00:00Z", seat: "p1", text, undone: false, ...more });

test("标了就按标的，没标才看文字", () => {
  assert.equal(isKind(line(1, "公开议程「快攻」"), "agenda.reveal"), true);
  assert.equal(isKind(line(1, "亮出一张议程", { kind: "agenda.reveal" }), "agenda.reveal"), true);
  assert.equal(isKind(line(1, "公开议程「快攻」", { kind: "story.trigger" }), "agenda.reveal"), false);
  assert.equal(isKind(line(1, "同分，比较击败费用，红方胜"), "score.tie"), true);
  assert.equal(undoneSeq(line(4, "红方 撤销第 3 步")), 3);
  assert.equal(undoneSeq(line(4, "红方 撤销第 3 步", { kind: "undo", undoneSeq: 2 })), 2);
  assert.equal(undoneSeq(line(4, "突击兵 1 移动")), null);
});

const hit = (rollId) => line(5, "甲 攻击 乙，命中，造成 2 点伤害。", { kind: "attack.result", rollId });
const next = line(5, "双方都激活完了", { kind: "round.start" });

test("换轮收骰卡：同一步里先打完再换轮才收，换完轮再打的留着", () => {
  assert.equal(roundTurned({ id: "r1", seq: 5 }, [hit("r1"), next]), true);
  assert.equal(roundTurned({ id: "r1", seq: 5 }, [next, hit("r1")]), false);
  // 同一步里前一轮打了一次、换轮后又打了一次：看的是后一次。
  assert.equal(roundTurned({ id: "r2", seq: 5 }, [hit("r1"), next, hit("r2")]), false);
  assert.equal(roundTurned({ id: "r1", seq: 5 }, [hit("r1"), next, hit("r2")]), true);
  assert.equal(roundTurned({ id: "r1", seq: 5 }, [hit("r1"), { ...next, undone: true }]), false);
});

test("没标是哪张骰卡的旧战报，按序号和措辞认", () => {
  const old = line(5, "结束回合，进入第 3 回合");
  assert.equal(roundTurned({ id: "r1", seq: 5 }, [line(5, "甲 攻击 乙，未命中。"), old]), true);
  assert.equal(roundTurned({ id: "r1", seq: 6 }, [old]), false);
  assert.equal(roundTurned({ id: "r1", seq: 5 }, [line(6, "进入状态阶段，威胁 +2")]), true);
});
