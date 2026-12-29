// 检定确认和检定过程的样例（#/fixture/check），没有后端时用来看画面。内容全部是原创占位，概率是逐面枚举好的固定数据。

import type { AttackTarget, ChoiceView, InteractionOptionPreview, InteractionPreview, InteractionPreviewRequest, LogEntry, Roll, RollTest, Seat, TableView } from "../api/types";
import { attackPackage, attackView } from "./attackFixture";
import { attributeName } from "./labels";

type Script = {
  /** 每颗骰子落在第几面。 */
  faces: number[];
  /** 付一点疲劳能重掷：每颗换成哪一面。 */
  reroll?: number[];
  /** 过了以后战报里跟着的几条。 */
  then: string[];
};
type Deed = InteractionOptionPreview & { script: Script };

const precise = { dieId: "atk-precise" };
const heavy = { dieId: "atk-heavy" };
/**
 * 键是目标编号。门要接着上次的成功数、能付疲劳重掷；终端两种属性任选；箱子旁边有人盯着要扣一个；仓库没有这项属性的骰子。
 * truth 是盖着的标记翻开后真正要考的那一项，几项都只是可能。
 */
const DEEDS: Record<string, { deeds: Deed[]; notes: string[]; truth?: number }> = {
  "v:10,4": {
    notes: ["未计入掷完后付 1 点疲劳的重掷。"],
    deeds: [{
      label: "撬开闸门（力量检定）", result: "闸门打开",
      check: { attribute: "strength", dice: [heavy, precise, { ...precise, source: "专注" }], required: 3, priorRetained: 1, modifiers: [], keeps: true,
        odds: { pass: 0.2593, successMean: 2, successes: [{ value: 1, p: 0.2963 }, { value: 2, p: 0.4444 }, { value: 3, p: 0.2222 }, { value: 4, p: 0.037 }] } },
      script: { faces: [0, 1, 2], reroll: [2, 2, 0], then: ["巡逻兵 1 与 闸门 互动", "打开闸门"] },
    }],
  },
  k2: {
    notes: [],
    deeds: [
      { label: "接入终端（技术检定）", result: "关掉警报",
        check: { attribute: "tech", dice: [precise], required: 1, priorRetained: 0, modifiers: [], keeps: true, odds: { pass: 0.3333, successMean: 0.3333, successes: [{ value: 0, p: 0.6667 }, { value: 1, p: 0.3333 }] } },
        script: { faces: [0], then: [] } },
      { label: "接入终端（洞察检定）", result: "关掉警报",
        check: { attribute: "insight", dice: [precise, precise], required: 1, priorRetained: 0, modifiers: [], keeps: true, odds: { pass: 0.5556, successMean: 0.6667, successes: [{ value: 0, p: 0.4444 }, { value: 1, p: 0.4444 }, { value: 2, p: 0.1111 }] } },
        script: { faces: [2, 0], then: ["巡逻兵 1 与 终端 互动", "警报关闭", "库房的门解锁", "威胁减少 2", "侦察兵 1 获得专注", "红方失去 1 点行动", "哨塔的灯灭了"] } },
    ],
  },
  k1: {
    notes: ["未计入指挥官方花 2 威胁再扣 1 个成功。"],
    deeds: [{
      label: "搜查物资箱（洞察检定）", result: "抽一张补给牌",
      check: { attribute: "insight", dice: [precise, precise], required: 2, priorRetained: 0, modifiers: [{ amount: -1, source: "重装兵在旁边" }], keeps: false, odds: { pass: 0, successMean: 0.1111, successes: [{ value: 0, p: 0.8889 }, { value: 1, p: 0.1111 }] } },
      script: { faces: [2, 2], then: ["抽到急救包"] },
    }],
  },
  k3: {
    notes: [],
    truth: 1,
    deeds: [
      { label: "打开货柜（可能检定：力量）",
        check: { attribute: "strength", dice: [heavy, precise], required: 2, priorRetained: 0, modifiers: [], keeps: true, odds: { pass: 0.1111, successMean: 0.6667, successes: [{ value: 0, p: 0.4444 }, { value: 1, p: 0.4444 }, { value: 2, p: 0.1111 }] } },
        script: { faces: [0, 0], then: [] } },
      { label: "打开货柜（可能检定：洞察）",
        check: { attribute: "insight", dice: [precise, precise], required: 1, priorRetained: 0, modifiers: [], keeps: true, odds: { pass: 0.5556, successMean: 0.6667, successes: [{ value: 0, p: 0.4444 }, { value: 1, p: 0.4444 }, { value: 2, p: 0.1111 }] } },
        script: { faces: [2, 0], then: ["巡逻兵 1 与 货柜 互动", "货柜里是一箱绷带"] } },
    ],
  },
  yard: {
    notes: [],
    deeds: [{
      label: "搬开路障（力量检定）", result: "后院的路打通",
      check: { attribute: "strength", dice: [], automaticSuccesses: 1, required: 1, priorRetained: 0, modifiers: [], keeps: true, odds: { pass: 1, successMean: 1, successes: [{ value: 1, p: 1 }] } },
      script: { faces: [], then: ["巡逻兵 1 与 后院 互动", "后院的路打通"] },
    }],
  },
};

/** watch 坐在红方，自己的两枚棋子被效果逼着各做一次检定，同一步里来的，一次次看。 */
export function checkView(scene: string | undefined, you: Seat): TableView {
  const v = attackView("attack", "p2");
  return {
    ...v, you: scene === "watch" ? "p1" : you,
    figures: v.figures.map((f) => (f.id === "f9" ? { ...f, x: 9, y: 4, conditions: ["focus"] } : f)),
    tokens: [
      ...v.tokens.map((t) => (t.id === "k2" ? { ...t, x: 8, y: 5 } : t.id === "k1" ? { ...t, x: 8, y: 3 } : t)),
      { id: "k3", defId: null, label: "货柜", color: null, x: 9, y: 3, faceUp: false, owner: null },
    ],
    action: {
      ...v.action!,
      available: [{
        id: "interact", type: "interact", label: "互动", enabled: true, targetIds: ["v:10,4", "k2", "k1", "k3"],
        targetLabels: { "v:10,4": "闸门", k2: "终端", k1: "物资箱", k3: "货柜", yard: "后院" }, targetRegions: [{ id: "yard", label: "后院", cells: [{ x: 9, y: 5 }, { x: 9, y: 6 }] }],
      }],
    },
  };
}

export const checkPreview = (v: TableView, r: InteractionPreviewRequest): InteractionPreview | null => {
  const found = DEEDS[r.target.id];
  return found ? { viewOrder: v.viewOrder ?? v.seq, canSubmit: true, options: found.deeds.map(({ script: _, ...o }, i) => (found.deeds.length > 1 && found.truth === undefined ? { ...o, optionId: String(i) } : o)), notes: found.notes, ...(found.truth !== undefined ? { undecided: true as const } : {}) } : null;
};

const surge = (dieId: string, face: number) => attackPackage.dice.find((d) => d.id === dieId)?.faces[face]?.surge ?? 0;
type State = { target: AttackTarget; deed: Deed; reroll: boolean };
/** 停在每个待选时的进度，撤销回到那一步也接得上。 */
const going = new Map<string, State>();

function tested(roll: Roll, deed: Deed): RollTest {
  const c = deed.check!;
  const rolled = roll.dice.reduce((n, d) => n + surge(d.dieId, d.face), 0);
  const penalty = -c.modifiers.reduce((n, m) => n + Math.min(0, m.amount), 0);
  const total = Math.max(0, rolled + (c.automaticSuccesses ?? 0) - penalty) + c.priorRetained;
  const passed = total >= c.required;
  return {
    ruleId: "fx", required: c.required, rolled, ...(penalty ? { penalty } : {}), ...(c.automaticSuccesses != null ? { automaticSuccesses: c.automaticSuccesses } : {}),
    priorRetained: c.priorRetained, total, retained: passed || !c.keeps ? 0 : total, passed,
  };
}

/** 摆上这一步的检定：能重掷就停下来问，没有就结算，把后果写进战报。 */
function settle(v: TableView, roll: Roll, st: State, note: string): TableView {
  const seq = v.seq + 1;
  const test = tested(roll, st.deed);
  const ask = !st.deed.script.reroll ? null : st.reroll ? "die" : roll.dice.some((d) => d.rerolled) ? null : "pay";
  const id = `${roll.id}:${seq}`;
  const base = { id, rollId: roll.id };
  const open = roll.dice.flatMap((d, i) => (d.rerolled ? [] : [{ id: String(i), label: `重掷第 ${i + 1} 颗骰`, dieIndex: i }]));
  const choice: ChoiceView | undefined =
    ask === "pay" ? { ...base, kind: "interact.checkStrainReroll", prompt: "是否承受 1 点疲劳并重掷任意数量的骰？", optionCount: 2, options: [{ id: "skip", label: "不重掷" }, { id: "pay", label: "承受 1 点疲劳并重掷" }] }
    : ask === "die" && open.length ? { ...base, kind: "interact.checkRerollDie", prompt: "请选择一颗尚未重掷的检定骰，或结束重掷", optionCount: open.length + 1, options: [...open, { id: "finish", label: "结束重掷" }] }
    : undefined;
  if (choice) going.set(id, st);
  const r = { ...roll, test, applied: !choice };
  const at = new Date().toISOString();
  const line = (text: string): LogEntry => ({ seq, batchId: `b${seq}`, at, seat: roll.seat, text, undone: false });
  const me = v.figures.find((f) => f.id === roll.attackerFigureId);
  const who = attackPackage.units.find((u) => u.id === me?.unitDefId)?.name ?? "";
  const done = `${who} ${me?.label ?? ""} 检定「${attributeName(roll.label)}」掷出 ${test.rolled} 点，累计 ${test.total}/${test.required}，${test.passed ? "成功" : test.retained ? `部分成功，保留 ${test.retained} 点` : "失败"}`;
  const opened = !choice && test.passed && st.target.kind === "door";
  return {
    ...v, seq,
    rolls: v.rolls.some((x) => x.id === r.id) ? v.rolls.map((x) => (x.id === r.id ? r : x)) : [...v.rolls, r],
    log: [...v.log, line(note), ...(choice ? [] : [{ ...line(done), kind: "check.result" as const, rollId: r.id }, ...(test.passed ? st.deed.script.then : []).map(line)])],
    action: v.action && { ...v.action, waitingFor: choice ? roll.seat : null, choice },
    map: opened ? { ...v.map, edges: v.map.edges.map((e) => (e.id === st.target.id ? { ...e, open: true } : e)) } : v.map,
  };
}

/** 点了“掷骰”。同一个目标有两种做法时，和服务器一样再问一遍选哪种。 */
export function beginCheck(v: TableView, a: { figureId: string; target: AttackTarget }): TableView {
  const { deeds, truth } = DEEDS[a.target.id];
  if (truth !== undefined) return cast({ ...v, tokens: v.tokens.map((t) => (t.id === a.target.id ? { ...t, faceUp: true } : t)) }, a.target, deeds[truth]);
  if (deeds.length > 1) {
    const id = `pick:${a.target.kind}:${a.target.id}:${v.seq}`;
    return { ...v, seq: v.seq + 1, action: { ...v.action!, waitingFor: "p2", choice: { id, kind: "interact.choose", prompt: "请选择要进行的互动", optionCount: deeds.length, options: deeds.map((d, i) => ({ id: String(i), label: d.label })) } } };
  }
  return cast(v, a.target, deeds[0]);
}

function cast(v: TableView, target: AttackTarget, deed: Deed): TableView {
  const c = deed.check!;
  const left = (v.action?.actionsLeft ?? 1) - 1;
  const roll: Roll = {
    id: `t${v.seq + 1}`, seq: v.seq + 1, seat: "p2", kind: "test", label: c.attribute, attackerFigureId: "f9", targetFigureId: null, target, targetLabel: target.kind === "region" ? "后院" : null,
    dice: c.dice.map((d, i) => ({ dieId: d.dieId, pool: "test", face: deed.script.faces[i], rerolled: false })),
    modifiers: { damage: 0, surge: 0, accuracy: 0, block: 0, evade: 0, pierce: 0, surgeSpent: 0, notes: [] }, measure: null, tally: null, applied: false,
  };
  const spent = { ...v, activation: v.activation && { ...v.activation, actionsLeft: left }, action: v.action && { ...v.action, actionsLeft: left, choice: undefined } };
  return settle(spent, roll, { target, deed, reroll: false }, "互动");
}

/** 选了待选里的一项。 */
export function answerCheck(v: TableView, optionId: string): TableView {
  const choice = v.action!.choice!;
  const pick = /^pick:(token|door):(.+):\d+$/.exec(choice.id ?? "");
  if (pick) return cast(v, { kind: pick[1] as AttackTarget["kind"], id: pick[2] }, DEEDS[pick[2]].deeds[Number(optionId)]);
  const st = going.get(choice.id!)!;
  const roll = v.rolls.find((r) => r.id === choice.rollId)!;
  const over = { ...st, deed: { ...st.deed, script: { ...st.deed.script, reroll: undefined } }, reroll: false };
  if (optionId === "skip" || optionId === "finish") return settle(v, roll, over, "完成规则选择");
  if (optionId === "pay") return settle({ ...v, figures: v.figures.map((f) => (f.id === "f9" ? { ...f, strain: f.strain + 1 } : f)) }, roll, { ...st, reroll: true }, "巡逻兵 1 承受 1 点疲劳以重掷检定骰");
  const i = Number(optionId);
  return settle(v, { ...roll, dice: roll.dice.map((d, n) => (n === i ? { ...d, face: st.deed.script.reroll![i], rerolled: true } : d)) }, st, `重掷检定的第 ${i + 1} 颗骰`);
}

/** 一个效果让红方两枚棋子各做一次检定，没有对象，同一步里都结算完。 */
export function forcedChecks(v: TableView): TableView {
  const seq = v.seq + 1;
  const at = new Date().toISOString();
  const line = (text: string, of?: Roll): LogEntry => ({ seq, batchId: `b${seq}`, at, seat: "p1", text, undone: false, ...(of ? { kind: "check.result", rollId: of.id } : {}) });
  const make = (id: string, dieId: string, face: number): Roll => {
    const n = surge(dieId, face);
    return {
      id: `t${seq}${id}`, seq, seat: "p1", kind: "test", label: "strength", attackerFigureId: id, targetFigureId: null, dice: [{ dieId, pool: "test", face, rerolled: false }],
      modifiers: { damage: 0, surge: 0, accuracy: 0, block: 0, evade: 0, pierce: 0, surgeSpent: 0, notes: [] }, measure: null, tally: null, applied: true,
      test: { ruleId: "fx", required: 1, rolled: n, total: n, retained: 0, passed: n >= 1 },
    };
  };
  const rolls = [make("f4", "atk-heavy", 0), make("f1", "atk-heavy", 2)];
  return {
    ...v, seq, rolls: [...v.rolls, ...rolls],
    figures: v.figures.map((f) => (f.id === "f4" ? { ...f, damage: f.damage + 2 } : f)),
    log: [...v.log, line("「力量」检定取得 0 点，所需 1 点。", rolls[0]), line("重装兵 1 受到 2 点伤害"), line("「力量」检定取得 1 点，所需 1 点。", rolls[1])],
  };
}
