// 战斗过程面板写的字：一次自动攻击的命中、电、伤害、目标各怎么来的。
// 数字都来自服务器：有逐步明细（Roll.steps）就逐项写，旧记录没有时按骰卡的汇总写个大概。这里只组织文字，不推算规则。

import type { Roll, TableView } from "../api/types";
import type { Combatant } from "./attackPlan";

/** 过程面板管的攻击：服务器自动结算的那种。手动掷的骰子还在骰卡上改。 */
export const isBattle = (r: Roll) => r.kind === "attack" && Boolean(r.automatic);
/** 属性检定，都是服务器自动结算的。 */
export const isCheck = (r: Roll) => r.kind === "test" && Boolean(r.test);
/** 在过程面板里演的掷骰；别的（手动攻击、自由掷骰）还摆骰卡。 */
export const isStaged = (r: Roll) => isBattle(r) || isCheck(r);

/** 有没有合计可写。逐步明细随时按当前骰面给；没有明细的服务器等人重掷时还没算，合计是空的。 */
export const isCounted = (r: Roll) => r.tally?.hit != null || Boolean(r.steps?.accuracy);

/**
 * 这一下现在算成什么样。打完了看 tally；还停在重掷、花电时看服务器的预计（留着这些骰子、不再花电）。
 * 旧待选没有预计，花电那一步还有 tally，别的是 null：不知道就不写，不自己算。
 */
export const reckoned = (r: Roll): Roll["tally"] => (!r.applied && r.estimate) || (r.tally?.hit != null ? r.tally : null);

/** 重掷、花电之前先说一句：就这么打会怎样。 */
export function outlook(r: Roll): string | null {
  const now = r.applied ? null : r.estimate;
  return !now ? null : now.hit === false ? (hitLine(r).why ?? null) : `现在打得中，伤害 ${now.netDamage} 点`;
}

/** 花电的键上写的：这么花打出去会怎样。open 是买了还要再选、再掷，只说得出“可能”。 */
export function foretold(r: Roll, e: NonNullable<Roll["estimate"]> & { open?: boolean }): string {
  const maybe = e.open ? "可能" : "";
  if (e.hit) return `${maybe}造成 ${e.netDamage} 点伤害`;
  const short = (needOf(r) ?? 0) - e.accuracy;
  return e.dodge === 0 && short > 0 ? `距离${maybe}还差 ${short}` : `${maybe}打不中`;
}

/** 命中要掷出的距离。近战没有额外门槛时是 null。 */
export function needOf(r: Roll): number | null {
  if (r.steps) return r.steps.accuracy.need;
  if (r.requiredAccuracy != null) return r.requiredAccuracy;
  return r.measure?.ranged === false ? null : (r.measure?.distance ?? null);
}

/** 加成一项项写出来，带来源；服务器没给来源的合成一句“加成”。 */
function gains(r: Roll, field: string, sum: number): string[] {
  const listed = (r.steps?.modifiers ?? []).filter((m) => m.field === field && m.amount !== 0);
  const rest = sum - listed.reduce((n, m) => n + m.amount, 0);
  const signed = (n: number) => (n > 0 ? `+${n}` : `−${-n}`);
  return [...listed.map((m) => `${m.source ?? "加成"} ${signed(m.amount)}`), ...(rest !== 0 ? [`加成 ${signed(rest)}`] : [])];
}

/** 命中那一行。还没打完时 hit 是现在打不打得中，让人决定值不值得重掷、花电；服务器没给预计就是 null。 */
export function hitLine(r: Roll): { text: string; hit: boolean | null; why?: string } {
  const need = needOf(r);
  if (!isCounted(r)) return { text: need === null ? "近战，不用比距离" : `要掷出距离 ${need}`, hit: null };
  const now = reckoned(r);
  const total = now?.accuracy ?? r.steps?.accuracy.total ?? 0;
  const hit = now?.hit ?? null;
  const short = need === null ? 0 : need - total;
  const a = r.steps?.accuracy;
  const added = a ? [...gains(r, "accuracy", a.modifiers), ...(a.surge ? [`电 +${a.surge}`] : [])] : [];
  const rolled = need === null ? "近战，不用比距离" : `掷出距离 ${[a?.dice ?? total, ...added].join("，")}${added.length ? `，共 ${total}` : ""}，要 ${need}`;
  const why =
    hit !== false ? undefined
    : !r.applied ? (now!.dodge > 0 ? "对方掷出大防御，现在打不中" : short > 0 ? `距离还差 ${short}，现在打不中` : "现在打不中")
    : r.missReason === "effect" ? "效果让这一下打空了"
    : now!.dodge > 0 ? "对方掷出大防御，完全避开"
    : short > 0 ? `距离差 ${short}，够不到`
    : undefined;
  return { text: rolled, hit, why };
}

/** 电那一行：掷出几点、被抵掉几点、花了几点、还剩几点。 */
export function surgeLine(r: Roll): { text: string; left: number; spent: { label: string; cost: number }[] } {
  const s = r.steps?.surge;
  const dice = s?.dice ?? r.tally?.surge ?? 0;
  const evaded = s?.evaded ?? Math.min(dice, r.tally?.evade ?? 0);
  const spent = s?.spent ?? r.modifiers.surgeSpent;
  const parts = [`掷出 ${dice}`, ...(s ? gains(r, "surge", s.modifiers) : []), ...(evaded ? [`被抗电抵掉 ${evaded}`] : []), ...(spent ? [`花掉 ${spent}`] : [])];
  return { text: parts.join("，"), left: s?.left ?? r.tally?.netSurge ?? 0, spent: r.steps?.surgesSpent ?? [] };
}

/** 伤害算式的一项：sign 是前面的运算符号，第一项没有。 */
export type Term = { sign?: "+" | "−"; n: number; text: string };

/** 这一下有几点穿透。没有明细时，花电买来的服务器没单独写，从结果倒回去：格挡没拦满的就是被穿透的。 */
export function pierceOf(r: Roll): number {
  if (r.steps) return r.steps.damage.pierce;
  const net = r.tally?.netDamage ?? 0;
  return Math.max(r.modifiers.pierce, net > 0 ? Math.max(0, r.tally?.block ?? 0) - ((r.tally?.damage ?? 0) - net) : 0);
}

/** 伤害那一行的算式；打不中时没有算式。net 是得数，没打完又没有预计时不知道，是 null。 */
export function damageTerms(r: Roll): { terms: Term[]; net: number | null } {
  const now = reckoned(r);
  if (now?.hit === false) return { terms: [], net: 0 };
  const d = r.steps?.damage;
  const rolled = d?.dice ?? r.tally?.damage ?? 0;
  const block = Math.max(0, d?.block ?? r.tally?.block ?? 0);
  const net = r.applied ? (d?.net ?? now?.netDamage ?? 0) : (now?.netDamage ?? null);
  const pierce = pierceOf(r);
  const stopped = Math.max(0, block - pierce);
  const listed = d ? (r.steps!.modifiers.filter((m) => m.field === "damage" && m.amount !== 0)) : [];
  const rest = (d?.modifiers ?? 0) - listed.reduce((n, m) => n + m.amount, 0);
  const term = (n: number, text: string): Term => ({ sign: n < 0 ? "−" : "+", n: Math.abs(n), text });
  const terms: Term[] = [{ n: rolled, text: d ? "掷出" : "掷出和加成" }, ...listed.map((m) => term(m.amount, m.source ?? "加成"))];
  if (rest !== 0) terms.push(term(rest, "加成"));
  if (d?.surge) terms.push(term(d.surge, "电"));
  if (block > 0) terms.push({ sign: "−", n: stopped, text: pierce > 0 ? `格挡 ${block}，被穿透 ${Math.min(block, pierce)}` : "格挡" });
  return { terms, net };
}

/** 目标真正掉了多少生命。结算完才有。效果把伤害挡掉或换成别的时，和算出来的不同。旧记录没写实扣就是 null，不拿算出来的顶替。 */
export function suffered(r: Roll): number | null {
  if (!r.applied) return null;
  return r.damageSuffered ?? (r.tally?.hit === false || r.tally?.netDamage === 0 ? 0 : null);
}

const OUTCOME = { wounded: "负伤", withdrawn: "退出", defeated: "击败" } as const;

/**
 * 这一下把目标打成了什么样。骰卡上写着就照骰卡；战报里有这张骰卡的结论、骰卡上却没写，就是没倒下（或者还没定）。
 * 旧记录两样都没有，从日志里认：“某某 负伤”“某某 退出”“击败 某某，移出地图”，措辞对不上就不写。
 * 中间停下来重掷、花电时，结算比掷骰晚几步：认写着“主目标实际受到”的那一步。
 */
export function fallOf(r: Roll, view: TableView): "负伤" | "退出" | "击败" | "摧毁" | null {
  const outcome = r.steps?.targetOutcome;
  if (outcome) return outcome === "defeated" && r.target && r.target.kind !== "figure" ? "摧毁" : OUTCOME[outcome];
  if (view.log.some((l) => !l.undone && l.kind === "attack.result" && l.rollId === r.id)) return null;
  const name = (r.targetFigureId && view.figures.find((f) => f.id === r.targetFigureId)?.label) || r.targetLabel;
  if (!name) return null;
  const done = view.log.find((l) => l.seq >= r.seq && !l.undone && !l.kind && l.text.includes("主目标实际受到"))?.seq ?? r.seq;
  for (const l of view.log) {
    if (l.seq !== done || l.undone) continue;
    if (l.text === `${name} 负伤`) return "负伤";
    if (l.text === `${name} 退出`) return "退出";
    if (l.text.startsWith(`击败 ${name}，`)) return "击败";
  }
  return null;
}

/**
 * 目标生命从几到几。有逐步明细就按明细；没有时用开打前的生命（was）减掉这次实际扣的。
 * 翻开旧记录又没有明细，was 是 null，就不画生命条；没写实际扣了多少也不画。
 * turned 是负伤翻过来那一面的上限：明细里的 after 已经是新一面的，max 还是原来那一面的。top 是打完以后的上限。
 */
export function lifeChange(r: Roll, was: Pick<Combatant, "left" | "max"> | null, turned?: number): { before: number; after: number; max: number; top: number } | null {
  const t = r.steps?.target;
  if (t) return { before: t.before, after: t.after, max: t.max, top: turned || t.max };
  if (!was || was.max <= 0) return null;
  const lost = r.applied ? suffered(r) : 0;
  return lost === null ? null : { before: was.left, after: Math.max(0, was.left - lost), max: was.max, top: was.max };
}

/** 结论，一句话。没结算完是 null。 */
export function conclusion(r: Roll, foe: string, end: string | null): string | null {
  if (!r.applied) return null;
  const h = hitLine(r);
  if (h.hit === false) return `未命中${h.why ? `，${h.why}` : ""}`;
  const n = suffered(r);
  // 名字常以编号结尾，后面空一格，免得和“受到”挤在一起。
  const name = /\d$/.test(foe) ? `${foe} ` : foe;
  const fate = end && (end === "击败" || end === "摧毁" ? `被${end}` : end);
  const net = r.tally?.netDamage ?? n ?? 0;
  if (n === null) return `命中，算出 ${net} 点伤害${fate ? `，${name}${fate}` : ""}`;
  // 为什么一点没掉，骰卡上没写，不替它猜。
  if (n === 0) return fate ? `${name}${fate}` : net > 0 ? "命中，目标没掉生命" : "命中，但没打出伤害";
  // 打倒时扣到 0 为止，比算出来的少。上面刚写着 5 点，这里把两个数的关系说清楚。
  if (fate && n < net && r.steps?.target?.before === n) return `${name}只剩 ${n} 点生命，挨了 ${net} 点，${fate}`;
  return `${name}受到 ${n} 点伤害${n === net ? "" : `（算出来 ${net}）`}${fate ? `，${fate}` : ""}`;
}

const FATE: Record<string, string> = { 负伤: "倒下，翻到负伤面", 退出: "倒下，退出任务", 击败: "被击败", 摧毁: "被摧毁" };

/**
 * “指挥舱”的结论：一个大数和下面一句。数写这一下打出多少，和亮着的伤害标记对得上，目标剩的生命不够扣也照写，
 * 实际扣几点放在“怎么算的”里。被效果减掉、免掉的才写减完的数，并说清减了几点；是谁减的服务器没给，不猜。
 */
export function verdict(r: Roll, foe: string, end: string | null): { big: string | number; miss: boolean; line: string } | null {
  if (!r.applied) return null;
  const h = hitLine(r);
  if (h.hit === false) return { big: "没打中", miss: true, line: h.why ?? "" };
  const real = suffered(r);
  const net = r.tally?.netDamage ?? real ?? 0;
  const n = real ?? net;
  const before = r.steps?.target?.before;
  const swapped = (r.attackDetails ?? []).find((s) => s.includes("攻击伤害改为"));
  // 生命不够扣：扣到 0 为止，不是谁减的。没写原来几点的旧记录，倒下了就当是这样。
  const short = !swapped && n > 0 && (before == null ? end !== null : n >= before);
  const cut = short ? 0 : Math.max(0, net - n);
  const name = /\d$/.test(foe) ? `${foe} ` : foe;
  const fell = end && `${name}${FATE[end] ?? end}`;
  const lost = cut > 0 && (swapped?.includes("疲劳") ? `${cut} 点伤害改成了疲劳` : n > 0 ? `效果减掉 ${cut} 点` : `${net} 点伤害被效果免掉了`);
  const line =
    lost ? `${lost}${fell ? `，${fell}` : n > 0 ? `，${name}受到 ${n} 点伤害` : ""}`
    : fell ? fell
    : net > 0 ? `${name}受到 ${net} 点伤害`
    : (r.steps?.damage.block ?? r.tally?.block ?? 0) > 0 && (r.tally?.damage ?? 0) > 0 ? "打中了，伤害全被挡住"
    : "打中了，没打出伤害";
  return { big: cut > 0 ? n : net, miss: false, line };
}

/** 负伤的后果跟在结论下面写一句：只看“负伤”两个字不知道还能撑几次。 */
export const fateNote = (fate: string | null) => (fate === "负伤" ? "换成负伤面，再被击败就退出任务" : null);

/** 历史里那一行的结果。目标剩的生命不够扣、效果减了伤害时和算出来的不同，写实际扣的，对得上战报。 */
export function shortResult(r: Roll): string | null {
  if (!r.applied) return null;
  if (r.tally?.hit === false) return "未命中";
  const net = r.tally?.netDamage ?? 0;
  const real = suffered(r);
  return real === null || real === net ? `${net} 伤害` : `实际扣 ${real}`;
}

/** 攻击停在第几步：骰子、命中、电、伤害、目标。 */
export const LAST_STEP = 4;

/**
 * 看过的掷骰。新来一次攻击时，在它之前就打完的都算看过，不排着队等玩家一个个点；
 * 被插进来的攻击打断的那次还没打完，不算。撤销后又没打完的重新算没看过。
 * 断线期间打完的只留断线前正看着的那次（prev 里没打完的），别的去历史里翻。
 */
export function trackSeen(seen: ReadonlySet<string>, prev: TableView, next: TableView): ReadonlySet<string> {
  const before = new Map(prev.rolls.map((r) => [r.id, r]));
  const battles = next.rolls.filter(isStaged);
  const fresh = battles.some((r) => !before.has(r.id));
  const jumped = next.seq - prev.seq > 1;
  const out = new Set(seen);
  for (const r of battles) {
    const old = before.get(r.id);
    if (!r.applied) out.delete(r.id);
    else if (jumped ? !old || old.applied : fresh && old?.applied) out.add(r.id);
  }
  return out;
}

/**
 * 哪一次该摆出来：先是打完还没看过的，再是停下来等人选的，待选点了名就按它。
 * 打完的有好几次时，后来插进来的先看；同一步里一起掷的（几枚棋子各做一次检定）按先后一次次看。
 * 点名的那次还没掷（检定前问花不花威胁，编号先占着）就先不摆，不能挂到外面没打完的攻击上。
 * 没打完但服务器也没在等谁选的，是中断的旧记录，不摆。
 */
export function currentBattle(view: TableView, seen: ReadonlySet<string>): Roll | null {
  const staged = view.rolls.filter(isStaged);
  const unseen = staged.filter((r) => r.applied && !seen.has(r.id));
  const latest = Math.max(...unseen.map((r) => r.seq));
  const done = unseen.find((r) => r.seq === latest);
  const choice = view.action?.choice;
  if (done || !choice) return done ?? null;
  const open = staged.filter((r) => !r.applied);
  return (choice.rollId ? open.find((r) => r.id === choice.rollId) : open.at(-1)) ?? null;
}
