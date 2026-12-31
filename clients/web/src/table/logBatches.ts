import type { LogEntry, Roll, Seat } from "../api/types";
import { damageText } from "./labels";
import { isKind } from "./logKind";

/**
 * 房间日志按批次折叠（#259–#263）：一次操作和它引出的连锁（攻击、效果、剧情、结算）共用一个 batchId，
 * 默认只看结果，展开才看每一步和数值明细，日志区不被一场攻击的十几行刷满。
 *
 * 服务器给每行写了收起时的短句就用它的。没写的（旧房间、少数还没写的行）从中文里认，认不出的一律当结果显示，最多是多显示几行，不会漏信息。
 */
export type LogBatch = {
  key: string;
  at: number;
  seat: Seat | null;
  lines: LogEntry[];
  /** 折叠时显示的：每行只留结论那一句。整批都是别处说过的才是空的。 */
  summary: string[];
  /** summary 每一句出自哪一行。 */
  from: LogEntry[];
  /** 折叠时有没有藏起来的内容（整行或长行后半句），有才给展开钮。 */
  folded: boolean;
  undone: boolean;
};

const FALLS: ReadonlySet<string> = new Set(["defeat", "wound", "token.destroy", "door.destroy"]);
/** 这一句说的是谁倒下、什么被毁。没带变化的行从字面认。 */
export const isFall = (text: string, l: LogEntry) => l.changes?.some((c) => FALLS.has(c.kind)) ?? /击败|摧毁|负伤/.test(text);

/**
 * 连续、同一步、同一 batchId 的日志算一批；旧日志没有 batchId，一行一批。
 * 开局逐枚摆放共用一个 batchId，却一枚一步、能单独撤，所以步号也要一样。
 */
export function logBatches(log: LogEntry[], rolls: Roll[] = []): LogBatch[] {
  const out: LogEntry[][] = [];
  for (const l of log) {
    const last = out[out.length - 1];
    if (l.batchId && last?.[0].batchId === l.batchId && last[0].seq === l.seq) last.push(l);
    else out.push([l]);
  }
  const seen = new Map<string, number>();
  return out.map((lines) => {
    const { summary, from, folded } = summarize(lines, rolls);
    // 同一 seq 可能有好几批（剧本动作和触发它的操作），key 带上是第几个同名批次。
    // 不用整体下标：视图只带最近 200 条，满了以后旧行从头上掉，下标跟着变，展开的批次会被收起。
    const base = `${lines[0].batchId ?? ""}:${lines[0].seq}`;
    const n = seen.get(base) ?? 0;
    seen.set(base, n + 1);
    return {
      key: `${base}-${n}`,
      at: Date.parse(lines[0].at),
      seat: lines.find((l) => l.seat)?.seat ?? null,
      lines,
      summary,
      from,
      folded,
      undone: lines.every((l) => l.undone),
    };
  });
}

/** 战报里的一行：一批日志，或者只有步号的一步。cut 是能撤到这一步的编号。 */
export type LogRow = { seq: number; at: number; cut?: string; batch?: LogBatch };

/**
 * 战报排哪几行，“撤到这里”放在哪几行。一步可能有好几批（它引出的剧情另算一批），钮只放在最前面那批上。
 * 能撤、战报里却没有的步（本席看不到，或者已经滚出最近 200 行）补一行，只有步号，排在它该在的位置。
 */
export function logRows(batches: LogBatch[], points: { id: string; seq: number }[]): LogRow[] {
  const left = new Map(points.map((p) => [p.seq, p.id]));
  const rows: LogRow[] = batches.map((batch) => {
    const seq = batch.lines[0].seq;
    const cut = batch.undone ? undefined : left.get(seq);
    if (cut) left.delete(seq);
    return { seq, at: batch.at, cut, batch };
  });
  for (const [seq, cut] of left) {
    const next = rows.findIndex((r) => r.seq > seq);
    const i = next < 0 ? rows.length : next;
    rows.splice(i, 0, { seq, at: (rows[i] ?? rows[i - 1])?.at ?? 0, cut });
  }
  return rows;
}

/** 一行拆成句子（按句号），展开后一句一行；攻击结算这种服务器把明细接在结论后面的长行靠这个拆开。 */
export function sentences(l: LogEntry, rolls: Roll[] = []): string[] {
  const parts = l.text.match(/[^。]+。?/g)?.map((s) => s.trim()).filter(Boolean);
  if (!parts?.length) return [l.text];
  if (l.summary == null && isKind(l, "attack.result")) parts[0] = withRealDamage(parts[0], l, rolls);
  return parts;
}

/**
 * 攻击结论里的“造成 N 点伤害”是结算量，伤害被效果改成 0 或疲劳时又已经换成实际的数。两个数不同就按骰卡的说法都写上。
 * 数从这张骰卡取。骰卡已经滚出列表的，看这一行自己的明细，免得同一条战报过一阵换了说法；明细里也没有就原样不动。
 */
function withRealDamage(result: string, l: LogEntry, rolls: Roll[]) {
  const r = l.rollId ? rolls.find((x) => x.id === l.rollId) : undefined;
  const said = (p: RegExp) => { const n = p.exec(l.text)?.[1]; return n === undefined ? null : Number(n); };
  const net = r ? (r.steps?.damage.net ?? r.tally?.netDamage) : said(/结算 (\d+) 点伤害。/);
  const real = r ? r.damageSuffered : said(/主目标实际受到 (\d+) 点伤害。/);
  if (net == null || real == null || net === real) return result;
  return result.replace(/造成 \d+ 点伤害/, damageText(net, real));
}

// 折叠时不显示的行分两种。
// 重复的：别处已经说清楚了，只藏不提，不为它们给展开钮。
const NOISE = [
  /完成规则选择$/, // 待选续跑，选了什么已经体现在结果里
  /宣告(自动)?攻击$/,
  /^本次激活结束，/, // 和「X 结束激活」重复
  /^轮到.+激活$/, // 状态条上写着轮到谁
  /^正在选部署位置$/, // 选完就有部署了谁那一行；还没选完时只有这一行，照样显示
];
// 过程和数值：结论行已经说了结果，想知道怎么来的再展开看。
const DETAIL = [
  /，攻击骰 .*，防御骰 /, // 骰面，攻击卡上也看得到
  /^重掷 /,
  /支付 \d+ 点/, // 效果费用
  /^使用.+，花费 \d+ 个行动/,
  /花费 \d+ 枚/, // 花标记（#276）：效果费用，或攻击里花强化标记加的修正，攻击卡和结论行看得到结果
];
// 效果生效行：「「棋子」的「能力」生效，说明。修正一。修正二。」默认只看谁的哪个能力和说明。
// 旧房间的日志是「棋子 的「来源」 生效」（#267 前），两种都认：能力名的右括号后面紧跟“生效”。
// 别的长行（需手动处理的规则原文、剧情）照原样全显示，折掉会漏掉要玩家照做的话。
const EFFECT = /」 ?生效[，。]/;
// 效果的单步行（伤害、计数器，#276 的标记增减、转交）：「「来源」的「能力」，某棋子获得 2 枚某标记。某棋子持有……。」
// 来源和能力同名时只有一对括号。折叠时只看第一句做了什么，后面的持有数是明细；
// 这批里有了单步行，同一能力那句光秃秃的「……」生效。」就是重复的。
const EFFECT_STEP = /^(「[^」]+」(?:的「[^」]+」)?)，/;
// 有短句的行正文只写结果，是谁的哪个能力在原文开头，从那里取回来。
const SOURCE = /^(「[^」]+」)(?:的(「[^」]+」))? ?(?:生效[，。]|，)/;
const BARE_EFFECT = /^(「[^」]+」(?:的「[^」]+」)?) ?生效。$/;

function summarize(lines: LogEntry[], rolls: Roll[]): Pick<LogBatch, "summary" | "from" | "folded"> {
  // 主目标受伤那行，同一批里看得到同一次攻击的结论才是重复的。骰卡滚出列表时两行一起没了编号，照样对得上。
  const told = (l: LogEntry) => isKind(l, "attack.primary") && lines.some((x) => isKind(x, "attack.result") && x.rollId === l.rollId);
  const stepped = new Set(lines.map((l) => EFFECT_STEP.exec(l.text)?.[1]).filter(Boolean));
  const noise = (l: LogEntry) => l.summary == null && (NOISE.some((p) => p.test(l.text)) || stepped.has(BARE_EFFECT.exec(l.text)?.[1]));
  const detail = (l: LogEntry) => told(l) || l.summary === "" || (l.summary == null && DETAIL.some((p) => p.test(l.text)));
  const keep = lines.filter((l) => !noise(l) && !detail(l));
  // 整批都藏了（比如攻击还在等选电），显示最新一行，不让这批空着。
  const shown = keep.length ? keep : lines.filter((l) => l.summary !== "").slice(-1);
  let folded = lines.some((l) => detail(l) && !shown.includes(l));
  // 同一个来源接连几句，只在头一句写。
  let last = "";
  const summary = shown.map((l) => {
    const names = (l.summary && SOURCE.exec(l.text)?.slice(1).filter(Boolean)) || [];
    const repeat = names.join() === last;
    last = names.join();
    if (l.summary) {
      folded ||= l.summary !== l.text;
      // 短句里已经写出来的名字不再写一遍。
      const from = repeat ? [] : names.filter((n) => !l.summary!.includes(n.slice(1, -1)));
      return from.length ? `${from.join("的")}，${l.summary}` : l.summary;
    }
    const parts = sentences(l, rolls);
    if (parts.length > 1 && (isKind(l, "attack.result") || EFFECT.test(parts[0]) || EFFECT_STEP.test(parts[0]))) {
      folded = true;
      return parts[0];
    }
    return l.text;
  });
  return { summary, from: shown, folded };
}
