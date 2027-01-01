// 确认面板里挑好的攻击骰：每收到一份成功的回执才往下答一颗，不成就整份作废，两次攻击分开存。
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
const { DicePicks } = await vite.ssrLoadModule("/src/table/dicePicks.ts");

const fight = (attackerFigureId, id) => ({ attackerFigureId, target: { kind: "figure", id } });
const mine = fight("hero", "guard");
const ask = (n, attack = mine, ids = ["red", "blue"]) => ({ optionCount: ids.length, kind: "attack.dice", prompt: `第${n}/2颗攻击骰选哪种？`, attack, options: ids.map((id) => ({ id, label: id })) });
const rollOf = (id, { attackerFigureId, target }) => ({ id, attackerFigureId, targetFigureId: target.id });
/** 回执由用例决定什么时候到、成没成。 */
const receipt = () => {
  let done;
  const sent = new Promise((r) => (done = r));
  return { sent, done };
};
const desk = () => {
  const answers = [];
  let turns = 0;
  const picks = new DicePicks(() => turns++);
  /** 问到一颗：答了的话返回那一份回执。 */
  const met = (c, seq = 8) => {
    const r = receipt();
    let asked = false;
    const over = picks.answer(c, seq, (die) => ((asked = true), answers.push(die), r.sent));
    return asked ? (ok) => (r.done(ok), over) : null;
  };
  return { picks, answers, met, turns: () => turns };
};

test("宣告和每一颗都等到成功的回执，再答下一颗", async () => {
  const { picks, answers, met, turns } = desk();
  const declared = receipt();
  const over = picks.hold(mine, ["red", "blue"], 8, [], declared.sent);
  // 桌面比回执先到：先等着。
  assert.equal(met(ask(1)), null);
  declared.done(true);
  await over;
  assert.equal(turns(), 1);
  const first = met(ask(1));
  assert.equal(met(ask(2)), null);
  await first(true);
  // 回执比桌面先到：这一问答过了，不再答一遍，也不作废。
  assert.equal(met(ask(1)), null);
  await met(ask(2))(true);
  assert.deepEqual(answers, ["red", "blue"]);
});

test("第一颗没送到、同一席在别处答了：余下的作废，由玩家自己点", async () => {
  const { picks, answers, met } = desk();
  await picks.hold(mine, ["red", "blue"], 8, [], Promise.resolve(true));
  const first = met(ask(1));
  // 重连后桌面已经问到第二颗，第一颗的补发还没有结果。
  assert.equal(met(ask(2)), null);
  await first(false);
  assert.equal(met(ask(2)), null);
  assert.deepEqual(answers, ["red"]);
  // 别处先答了第一颗、这边还没开口，也一样。
  await picks.hold(mine, ["red", "blue"], 8, [], Promise.resolve(true));
  assert.equal(met(ask(2)), null);
  assert.equal(met(ask(1)), null);
});

test("宣告被拒或断线没成：不替同一席在别处宣告的攻击答", async () => {
  for (const sent of [Promise.resolve(false), Promise.reject(new Error("断开"))]) {
    const { picks, answers, met } = desk();
    await picks.hold(mine, ["red", "blue"], 8, [], sent);
    assert.equal(met(ask(1)), null);
    assert.equal(met(ask(1, fight("hero", "scout"))), null);
    assert.deepEqual(answers, []);
  }
  // 回执还在路上时，别处的攻击先问到了：不是同一个目标，不动也不答。
  const { picks, met } = desk();
  void picks.hold(mine, ["red", "blue"], 8, [], receipt().sent);
  assert.equal(met(ask(1, fight("hero", "scout"))), null);
});

test("中途插进来的反击掷了骰，原来那次的还在；自己掷了、取消、撤销才清", async () => {
  const back = fight("guard", "hero");
  const held = async () => {
    const d = desk();
    await d.picks.hold(mine, ["red", "blue"], 8, [rollOf("old", mine)], Promise.resolve(true));
    d.picks.prune({ seq: 8, rolls: [rollOf("old", mine)] });
    return d;
  };
  const kept = await held();
  kept.picks.prune({ seq: 8, rolls: [rollOf("old", mine), rollOf("r1", back)] });
  await kept.met(ask(1))(true);
  await kept.met(ask(2))(true);
  assert.deepEqual(kept.answers, ["red", "blue"]);
  for (const view of [{ seq: 8, rolls: [rollOf("r2", mine)] }, { seq: 9, rolls: [] }, { seq: 7, rolls: [] }]) {
    const gone = await held();
    gone.picks.prune(view);
    assert.equal(gone.met(ask(1)), null);
  }
});

test("认不出第几颗、没有挑好的那种，都由玩家自己点", async () => {
  for (const c of [{ ...ask(1), prompt: "选一颗攻击骰" }, ask(1, mine, ["blue", "green"]), { ...ask(1), attack: null }]) {
    const { picks, met } = desk();
    await picks.hold(mine, ["red", "blue"], 8, [], Promise.resolve(true));
    assert.equal(met(c), null);
  }
});
