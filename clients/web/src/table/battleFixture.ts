// 战斗过程面板的样例：攻击样例里点了“攻击”以后怎么打，每种打法的骰面都写死，画面每次一样。
// 重掷、电照着点的来，加减在这里算好，和服务器推送的一份桌面同样的形状。

import type { AttackSteps, AttackTarget, ChoiceView, LogChange, LogEntry, Roll, RollDie, Seat, SurgePreview, SurgePreviewRequest, TableView } from "../api/types";
import { attackPackage, attackPreview } from "./attackFixture";
import type { ChoiceOption } from "./choiceDice";

type Mod = AttackSteps["modifiers"][number];
/** 哪枚棋子的哪个能力。 */
type Named = { id: string; label: string; ability: string };
/** 问的时候服务器带的提示：最多几点伤害、会波及谁。 */
type Hint = Pick<ChoiceOption, "maxDamage" | "blastTargets" | "cleaveTargets">;
/** 掷完以后停下来问的：重掷（挑一颗，换成写好的面）、别的效果（只问用不用）、花电。 */
type Ask =
  /** swaps：除了照原样重掷，还能换成别的攻击骰重掷，同一颗就有几项。 */
  | { kind: "reroll"; seat: Seat; source: Named; prompt: string; faces: Record<number, number>; swaps?: boolean; hint?: Hint }
  | { kind: "effect"; seat: Seat; source: Named; prompt: string; yes: string; gives?: Mod; /** 用了就多波及到这几个。 */ hits?: AttackSteps["others"]; hint?: Hint }
  | { kind: "surge" };
type Script = {
  /** 每颗骰子落在第几面，先攻击骰后防御骰。 */
  faces: number[];
  asks?: Ask[];
  surges?: { cost: number; label: string; damage?: number; pierce?: number; accuracy?: number; condition?: string; /** 打人的疲劳加减几点。 */ strain?: number }[];
  others?: AttackSteps["others"];
  /** 结论以后打人的自己又掉几点：不算在这一枪里，收了面板才轮到它。 */
  bleed?: number;
  conditions?: AttackSteps["conditions"];
  /** 被效果弄成打空。 */
  void?: boolean;
};

const PLUS = { cost: 1, label: "+1 伤害", damage: 1 };
const PIERCE = { cost: 1, label: "穿透 1", pierce: 1 };
/** 键是“谁打谁”，和攻击预览的样例对得上。 */
const SCRIPTS: Record<string, Script> = {
  // 重掷一颗，再花两次电，确定打出伤害了才问要不要带爆炸。
  "f1 f9": {
    faces: [2, 2, 1, 5], surges: [PLUS, PIERCE],
    asks: [{ kind: "reroll", seat: "p1", source: { id: "u-assault", label: "突击兵 1", ability: "瞄准镜" }, prompt: "请选择要重掷的攻击骰", faces: { 0: 3, 1: 3, 2: 3 }, hint: { maxDamage: 3 } }, { kind: "surge" },
      { kind: "effect", seat: "p1", source: { id: "u-assault", label: "突击兵 1", ability: "碎片弹" }, prompt: "是否受到 1 点疲劳，获得爆炸 1", yes: "发动", hits: [{ figureId: "f7", label: "侦察兵 1", damage: 1, reason: "blast" }], hint: { blastTargets: [{ kind: "figure", id: "f7" }] } }],
  },
  // 够不到。
  "f1 f7": { faces: [1, 0, 0, 4] },
  // 终端打坏，炸开时离得近的自己也挨一下，打完身上的流血再掉一点。
  "f1 k2": { faces: [0, 3, 4], others: [{ figureId: "f1", label: "突击兵 1", damage: 1, reason: "blast" }], bleed: 1 },
  // 被完全避开。
  "f11 f9": { faces: [3, 3, 3], surges: [PLUS] },
  // 骰子够了，被效果弄空。
  "f11 f7": { faces: [3, 3, 2, 1], void: true },
  // 重掷时能换骰，电里有一项免费。
  "f11 k2": {
    faces: [2, 0, 2], surges: [{ cost: 0, label: "穿透 1", pierce: 1 }, PLUS],
    asks: [{ kind: "reroll", seat: "p1", source: { id: "u-gunner", label: "多管炮手", ability: "备用枪管" }, prompt: "请选择要重掷的攻击骰", faces: { 0: 3, 1: 3, 2: 3 }, swaps: true }, { kind: "surge" }],
  },
  // 防守方先用效果挡一下，进攻方再花电，打完带状态。
  "f9 f4 w1": {
    faces: [2, 3, 2, 0], surges: [PLUS, { cost: 1, label: "流血", condition: "bleed" }, { cost: 0, label: "恢复 1 点疲劳", strain: -1 }],
    asks: [{ kind: "effect", seat: "p1", source: { id: "u-heavy", label: "重装兵", ability: "厚甲" }, prompt: "是否加 1 格挡", yes: "加 1 格挡", gives: { field: "block", amount: 1, source: "厚甲" } }, { kind: "surge" }],
  },
  // 近战，电够花两次。
  "f9 f4 w2": { faces: [2, 2, 1], surges: [{ cost: 1, label: "穿透 2", pierce: 2 }, { cost: 2, label: "+2 伤害", damage: 2 }], asks: [{ kind: "surge" }], others: [{ figureId: "f1", label: "突击兵 1", damage: 1, reason: "cleave" }] },
  // 打大型目标，伤害全被挡住。
  "f9 f12": { faces: [0, 1, 0, 2, 0], surges: [PLUS] },
  // 打门。
  "f9 v:10,4": { faces: [3, 0, 3] },
  // 炸箱子。
  "f9 k1": { faces: [3, 3, 3] },
};

type State = { script: Script; health: { left: number; max: number }; ask: number; mods: Mod[]; spent: AttackSteps["surgesSpent"]; rerolls: AttackSteps["rerolls"]; others: AttackSteps["others"]; left: number };
/** 停在每个待选时的进度，撤销回到那一步也接得上。 */
const going = new Map<string, State>();
const face = (d: RollDie) => attackPackage.dice.find((x) => x.id === d.dieId)?.faces[d.face];

/** 按现在的骰面、加成和花掉的电，把骰卡上的数和逐步明细写齐。 */
function counted(r: Roll, st: State): Roll {
  const dice = (pool: RollDie["pool"], k: "damage" | "surge" | "accuracy" | "block" | "evade" | "dodge") => r.dice.reduce((n, d) => n + (d.pool === pool ? (face(d)?.[k] ?? 0) : 0), 0);
  const mod = (k: Mod["field"]) => st.mods.reduce((n, m) => n + (m.field === k ? m.amount : 0), 0);
  const got = (k: "damage" | "pierce" | "accuracy") => st.spent.reduce((n, s) => n + (s[k] ?? 0), 0);
  const need = r.requiredAccuracy ?? (r.measure?.ranged ? r.measure.distance : null);
  const accuracy = dice("attack", "accuracy") + mod("accuracy") + got("accuracy");
  const surge = dice("attack", "surge") + mod("surge");
  const evaded = Math.min(surge, dice("defense", "evade"));
  const spent = st.spent.reduce((n, s) => n + s.cost, 0);
  const dodge = dice("defense", "dodge");
  const hit = !st.script.void && dodge === 0 && (need === null || accuracy >= need);
  const damage = dice("attack", "damage") + mod("damage") + got("damage");
  const block = dice("defense", "block") + mod("block");
  const net = hit ? Math.max(0, damage - Math.max(0, block - got("pierce"))) : 0;
  st.left = surge - evaded - spent;
  return {
    ...r,
    modifiers: { ...r.modifiers, pierce: got("pierce"), surgeSpent: spent },
    ...(st.script.void && { missReason: "effect" as const }),
    tally: { damage, surge, accuracy, block, evade: dice("defense", "evade"), dodge, netSurge: st.left, netDamage: net, hit },
    steps: {
      attackSources: r.steps?.attackSources ?? [], removedAttackDice: r.steps?.removedAttackDice, removedDefenseDice: r.steps?.removedDefenseDice, modifiers: st.mods,
      accuracy: { dice: dice("attack", "accuracy"), modifiers: mod("accuracy"), surge: got("accuracy"), total: accuracy, need },
      surge: { dice: dice("attack", "surge"), modifiers: mod("surge"), evaded, spent, left: st.left },
      surgesSpent: st.spent,
      damage: { dice: dice("attack", "damage"), modifiers: mod("damage"), surge: got("damage"), block, pierce: got("pierce"), net },
      rerolls: st.rerolls,
      target: r.applied ? { before: st.health.left, after: Math.max(0, st.health.left - net), max: st.health.max, defeated: net >= st.health.left } : null,
      others: r.applied && hit ? [...(st.script.others ?? []), ...st.others] : [],
      conditions: r.applied && hit ? [...(st.script.conditions ?? []), ...st.spent.flatMap((s) => {
        const id = st.script.surges?.find((x) => x.label === s.label)?.condition;
        return id && r.targetFigureId ? [{ figureId: r.targetFigureId, conditionId: id, change: "gained" as const }] : [];
      })] : [],
    },
  };
}

/** 停下来问的那一项；轮不到就是 null。 */
function asking(r: Roll, st: State): { seat: Seat; choice: ChoiceView } | null {
  for (; st.ask < (st.script.asks?.length ?? 0); st.ask++) {
    const ask = st.script.asks![st.ask];
    const base = { id: `${r.id}:${st.ask}:${st.spent.length}`, rollId: r.id };
    if (ask.kind === "reroll") {
      const options = r.dice.flatMap((d, dieIndex) => {
        if (d.pool !== "attack") return [];
        const label = `第 ${dieIndex + 1} 颗，${attackPackage.dice.find((x) => x.id === d.dieId)?.name}骰`;
        const others = ask.swaps ? attackPackage.dice.filter((x) => x.pool === "attack" && x.id !== d.dieId) : [];
        return [{ id: String(dieIndex), label, dieIndex, ...ask.hint }, ...others.map((x) => ({ ...ask.hint, id: `${dieIndex}:${x.id}`, label: `${label}，换成${x.name}骰重掷`, dieIndex, dieId: x.id }))];
      });
      return { seat: ask.seat, choice: { ...base, kind: "effect", purpose: "reroll", prompt: ask.prompt, source: { kind: "unit", ...ask.source }, optionCount: options.length + 1, options: [...options, { id: "finish", label: "结束重掷" }] } };
    }
    if (ask.kind === "effect")
      return { seat: ask.seat, choice: { ...base, kind: "effect", prompt: ask.prompt, source: { kind: "unit", ...ask.source }, optionCount: 2, options: [{ id: "yes", label: ask.yes, ...ask.hint }, { id: "pass", label: "不用" }] } };
    const options = (st.script.surges ?? []).filter((s) => s.cost <= st.left && !st.spent.includes(s)).map((s) => {
      const next = counted(r, { ...st, spent: [...st.spent, s] }).tally!;
      const cost = st.spent.reduce((n, x) => n + x.cost, s.cost);
      return { id: s.label, label: `花 ${s.cost} 点：${s.label}`, surgeCost: s.cost, surgeUsesLeft: 1, surgeLabel: s.label, surgeOnly: s.damage || s.condition ? undefined : s.pierce ? (s.accuracy ? "accuracyPierce" as const : "pierce" as const) : s.accuracy ? "accuracy" as const : undefined, preview: `命中，造成 ${next.netDamage} 点伤害。电 ${next.surge}，抵消 ${next.surge - next.netSurge - cost}，使用 ${cost}，剩余 ${next.netSurge}。` };
    });
    if (r.tally?.hit && options.length)
      return { seat: r.seat, choice: { ...base, kind: "surge", prompt: `剩余 ${st.left} 点电，请选择花法`, optionCount: options.length + 1, options: [...options, { id: "finish", label: "结束花费" }] } };
  }
  return null;
}

/** 花电试排，和服务器的 QuerySurgePreview 一样回。 */
export function surgePreview(v: TableView, { choiceId, surgeIds }: SurgePreviewRequest): SurgePreview | null {
  const [st, choice] = [going.get(choiceId), v.action?.choice];
  const roll = v.rolls.find((x) => x.id === choice?.rollId);
  if (!st || !roll || choice?.id !== choiceId || choice.kind !== "surge") return null;
  const all = st.script.surges ?? [];
  const spent = [...st.spent, ...surgeIds.map((id) => all.find((s) => s.label === id)!)];
  const total = (list: State["spent"]) => counted(roll, { ...st, spent: list }).tally!;
  const now = total(spent);
  return {
    viewOrder: 0, ok: true, estimate: now, possible: false,
    options: all.filter((s) => choice.options?.some((o) => o.id === s.label)).map((s) => {
      const reason = spent.includes(s) ? "本次攻击已使用这项能力" : s.cost > now.netSurge ? `还差${s.cost - now.netSurge}电` : null;
      return { id: s.label, canSelect: !reason, reason, estimate: reason ? null : total([...spent, s]), possible: false };
    }),
  };
}

/** 摆上这一步的骰卡：有要问的就停下，没有就结算、扣血。 */
function settle(v: TableView, roll: Roll, st: State, log: string, paid: LogChange[] = []): TableView {
  let r = counted(roll, st);
  const ask = asking(r, st);
  const seq = v.seq + 1;
  if (!ask) r = counted({ ...r, applied: true, damageSuffered: Math.min(st.health.left, r.tally!.netDamage) }, st);
  // 和服务器一样：没打完时带着就这么打的预计；花电之前还不定命中，没有合计，花完再问的照常有。
  else {
    r = { ...r, estimate: r.tally };
    if (ask.choice.kind !== "surge" && st.script.asks!.slice(st.ask).some((a) => a.kind === "surge")) r = { ...r, tally: null };
  }
  const rolls = v.rolls.some((x) => x.id === r.id) ? v.rolls.map((x) => (x.id === r.id ? r : x)) : [...v.rolls, r];
  const hurt = r.damageSuffered ?? 0;
  const gone = r.steps!.target?.defeated;
  // 英雄第一次打满是负伤：换一面，伤害清零，人还在原地。
  const hero = v.groups.some((g) => g.heroId && g.figureIds.includes(r.targetFigureId ?? "")) && !v.figures.find((f) => f.id === r.targetFigureId)?.flags.wounded;
  if (gone) r.steps!.targetOutcome = hero ? "wounded" : "defeated";
  // 和服务器一样，负伤的写新一面的生命，不写 0。
  if (gone && hero) r.steps!.target = { ...r.steps!.target!, after: st.health.max, defeated: false };
  const next: TableView = {
    ...v, seq, rolls,
    log: [...v.log, { seq, batchId: `b${seq}`, at: new Date().toISOString(), seat: r.seat, text: log, undone: false, rollId: r.id, ...(paid.length > 0 && { changes: paid }) }],
    action: v.action && { ...v.action, waitingFor: ask?.seat ?? null, choice: ask?.choice },
  };
  if (ask) {
    going.set(ask.choice.id!, { ...st });
    return next;
  }
  const name = (id: string | null | undefined) => {
    const f = v.figures.find((x) => x.id === id);
    return f && `${attackPackage.units.find((u) => u.id === f.unitDefId)?.name} ${f.label}`;
  };
  const target = name(r.targetFigureId) ?? r.targetLabel;
  const net = r.tally!.netDamage;
  const result = r.tally!.hit ? `命中，造成 ${net} 点伤害。电 ${r.tally!.surge}。结算 ${net} 点伤害。 主目标实际受到 ${hurt} 点伤害。` : "未命中。";
  const line = (text: string, kind?: LogEntry["kind"], ...changes: LogChange[]): LogEntry => ({ seq, batchId: `b${seq}`, at: next.log.at(-1)!.at, seat: r.seat, text, undone: false, ...(kind ? { kind, rollId: r.id } : {}), ...(changes.length ? { changes } : {}) });
  const aim = r.target!.kind === "figure" ? { figureId: r.target!.id } : r.target!.kind === "token" ? { tokenId: r.target!.id } : { doorId: r.target!.id };
  const from = { sourceFigureId: r.attackerFigureId! };
  const bleed = st.script.bleed ?? 0;
  return {
    ...next,
    log: [
      ...next.log,
      ...(hurt ? [line(`${target} 受到 ${hurt} 点攻击伤害`, "attack.primary", { kind: "damage", ...aim, amount: hurt, ...from })] : []),
      ...r.steps!.others.map((o) => line(`${o.label} 受到 ${o.damage} 点伤害`, undefined, { kind: "damage", figureId: o.figureId ?? undefined, amount: o.damage, ...from })),
      ...(gone ? [line(!r.targetFigureId ? `${target} 被摧毁` : hero ? `${target} 负伤` : `击败 ${target}，移出地图`, undefined, { kind: hero ? "wound" : aim.figureId ? "defeat" : aim.tokenId ? "token.destroy" : "door.destroy", ...aim })] : []),
      line(`${name(r.attackerFigureId)} 攻击 ${target}，${result}`, "attack.result"),
      ...(bleed ? [line(`${name(r.attackerFigureId)} 流血，受到 ${bleed} 点伤害`, undefined, { kind: "damage", figureId: r.attackerFigureId!, amount: bleed })] : []),
    ],
    figures: next.figures.map((f) => {
      const gains = r.steps!.conditions.filter((c) => c.figureId === f.id).map((c) => c.conditionId);
      const extra = r.steps!.others.find((o) => o.figureId === f.id)?.damage ?? 0;
      const after = { ...f, damage: f.damage + extra + (f.id === r.attackerFigureId ? bleed : 0) + (f.id === r.targetFigureId ? hurt : 0), conditions: [...f.conditions, ...gains] };
      if (!gone || f.id !== r.targetFigureId) return after;
      return hero ? { ...after, damage: 0, flags: { ...f.flags, wounded: true } } : { ...after, defeated: true, x: null, y: null };
    }),
    // 打坏的物件和服务器一样直接拿走。
    tokens: next.tokens.flatMap((t) => (r.target?.id !== t.id ? [t] : gone ? [] : [{ ...t, damage: (t.damage ?? 0) + hurt }])),
    map: { ...next.map, edges: next.map.edges.map((e) => (e.id !== r.target?.id ? e : gone ? { ...e, open: true, health: undefined, damage: undefined } : { ...e, damage: (e.damage ?? 0) + hurt })) },
  };
}

function healthOf(v: TableView, t: AttackTarget) {
  const f = v.figures.find((x) => x.id === t.id);
  const thing = v.tokens.find((x) => x.id === t.id) ?? v.map.edges.find((e) => e.id === t.id);
  const max = f ? (attackPackage.units.find((u) => u.id === f.unitDefId)?.health ?? 1) : (thing?.health ?? 1);
  return { max, left: max - (f?.damage ?? thing?.damage ?? 0) };
}

/** 点了“攻击”。plain 是没有逐步明细的旧服务器。 */
export function beginBattle(v: TableView, a: { attackerFigureId: string; target: AttackTarget; weaponCardId?: string }): TableView {
  const weapon = a.weaponCardId ? ` ${a.weaponCardId}` : "";
  const script = SCRIPTS[`${a.attackerFigureId} ${a.target.id}${weapon}`] ?? SCRIPTS[`${a.attackerFigureId} ${a.target.id}`] ?? { faces: [] };
  // 自己挑骰子的那一位，服务器会再问挑哪几颗；样例直接当成两颗精准，要挑三颗时再加一颗重击。
  const picked = ["atk-precise", "atk-precise", ...(a.target.id === "f7" ? ["atk-heavy"] : [])];
  const p = attackPreview(v, a.attackerFigureId === "f11" ? { ...a, attackDice: picked } : a);
  const pool = [...p.attackDice.map((d) => ({ dieId: d.dieId, pool: "attack" as const })), ...p.defenseDice.map((d) => ({ dieId: d.dieId, pool: "defense" as const }))];
  const mine = v.figures.find((f) => f.id === a.attackerFigureId)!;
  const label = v.tokens.find((t) => t.id === a.target.id)?.label ?? "门";
  const id = `b${v.seq + 1}`;
  const st: State = { script, health: healthOf(v, a.target), ask: 0, mods: p.modifiers.map((m) => ({ ...m })), spent: [], rerolls: [], others: [], left: 0 };
  const roll: Roll = {
    id, seq: v.seq + 1, seat: mine.owner as Seat, kind: "attack", label: null, automatic: true, attackerFigureId: a.attackerFigureId,
    targetFigureId: a.target.kind === "figure" ? a.target.id : null, target: a.target, targetLabel: a.target.kind === "figure" ? null : label, weaponCardId: a.weaponCardId ?? null,
    measure: { distance: p.distance, los: true, ranged: p.weapon.type === "ranged" }, applied: false,
    dice: pool.map((d, i) => ({ ...d, face: script.faces[i] ?? 0, rerolled: false })),
    modifiers: { damage: 0, surge: 0, accuracy: 0, block: 0, evade: 0, pierce: 0, surgeSpent: 0, notes: [] }, tally: null,
    steps: { attackSources: p.attackDice.flatMap((d, dieIndex) => (d.source ? [{ dieIndex, source: d.source }] : [])), removedAttackDice: p.removedAttackDice, removedDefenseDice: p.removedDefenseDice } as AttackSteps,
  };
  // 行动在宣告时就花掉，和服务器一样。
  const left = (v.action?.actionsLeft ?? 1) - 1;
  const spent: TableView = {
    ...v,
    activation: v.activation && { ...v.activation, actionsLeft: left },
    action: v.action && { ...v.action, actionsLeft: left, available: v.action.available?.map((o) => ({ ...o, enabled: left > 0 })) },
  };
  return settle(spent, roll, st, "宣告攻击");
}

/** 选了待选里的一项。rest 是花电一次排好的后面几项，交了（空的也算）就和服务器一样不再问余下的电。 */
export function answerBattle(v: TableView, optionId: string, rest?: string[]): TableView {
  const choice = v.action?.choice;
  const roll = v.rolls.find((r) => r.id === choice?.rollId);
  const kept = choice?.id && going.get(choice.id);
  if (!roll || !kept) return v;
  const st = { ...kept };
  const ask = st.script.asks![st.ask];
  let next = roll;
  let tired = 0;
  const over = optionId === "pass" || optionId === "finish";
  if (over) st.ask++;
  else if (ask.kind === "surge") {
    const buys = [optionId, ...(rest ?? [])].map((id) => st.script.surges!.find((s) => s.label === id)!);
    st.spent = [...st.spent, ...buys];
    tired = buys.reduce((n, s) => n + (s.strain ?? 0), 0);
    if (rest) st.ask++;
  }
  else if (ask.kind === "effect") {
    if (ask.gives) st.mods = [...st.mods, ask.gives];
    if (ask.hits) st.others = [...st.others, ...ask.hits];
    st.ask++;
  } else {
    const [at, swap] = optionId.split(":");
    const i = Number(at);
    const to = ask.faces[i] ?? 0;
    st.rerolls = [...st.rerolls, { dieIndex: i, seat: ask.seat, source: ask.source.ability, fromFace: roll.dice[i].face, toFace: to }];
    next = { ...roll, dice: roll.dice.map((d, k) => (k === i ? { ...d, dieId: swap ?? d.dieId, face: to, rerolled: true } : d)) };
    st.ask++;
  }
  const me = roll.attackerFigureId!;
  const after = tired ? { ...v, figures: v.figures.map((f) => (f.id === me ? { ...f, strain: f.strain + tired } : f)) } : v;
  return settle(after, next, st, over ? "不使用" : "完成规则选择", tired ? [{ kind: "strain", figureId: me, amount: tired, sourceFigureId: me }] : []);
}
