import type { LogEntry, Seat } from "../api/types";

/**
 * 房间日志按批次折叠（#259–#263）：一次操作和它引出的连锁（攻击、效果、剧情、结算）共用一个 batchId，
 * 默认只看结果，展开才看每一步和数值明细，日志区不被一场攻击的十几行刷满。
 *
 * 分类全靠服务器写好的中文日志。认不出的行一律当结果显示，服务器改了措辞最多是多显示几行，不会漏信息。
 */
export type LogBatch = {
  key: string;
  at: number;
  seat: Seat | null;
  lines: LogEntry[];
  /** 折叠时显示的：每行只留结论那一句。 */
  summary: string[];
  /** 折叠时有没有藏起来的内容（整行或长行后半句），有才给展开钮。 */
  folded: boolean;
  undone: boolean;
};

/** 连续、同一 batchId 的日志算一批；旧日志没有 batchId，一行一批。 */
export function logBatches(log: LogEntry[]): LogBatch[] {
  const out: LogEntry[][] = [];
  for (const l of log) {
    const last = out[out.length - 1];
    if (l.batchId && last?.[0].batchId === l.batchId) last.push(l);
    else out.push([l]);
  }
  return out.map((lines, i) => {
    const { summary, folded } = summarize(lines);
    return {
      // 同一 seq 可能有好几批（剧本动作和触发它的操作），key 带上位置。
      key: `${lines[0].batchId ?? lines[0].seq}-${i}`,
      at: Date.parse(lines[0].at),
      seat: lines.find((l) => l.seat)?.seat ?? null,
      lines,
      summary,
      folded,
      undone: lines.every((l) => l.undone),
    };
  });
}

/** 一行拆成句子（按句号），展开后一句一行；攻击结算这种服务器把明细接在结论后面的长行靠这个拆开。 */
export function sentences(text: string): string[] {
  const parts = text.match(/[^。]+。?/g)?.map((s) => s.trim()).filter(Boolean);
  return parts?.length ? parts : [text];
}

// 折叠时不显示的行分两种。
// 重复的：别处已经说清楚了，只藏不提，不为它们给展开钮。
const NOISE = [
  /完成规则选择$/, // 待选续跑，选了什么已经体现在结果里
  /宣告(自动)?攻击$/,
  /^本次激活结束，/, // 和「X 结束激活」重复
  /^轮到.+激活$/, // 状态条上写着轮到谁
];
// 过程和数值：结论行已经说了结果，想知道怎么来的再展开看。
const DETAIL = [
  /，攻击骰 .*，防御骰 /, // 骰面，攻击卡上也看得到
  /^重掷 /,
  /支付 \d+ 点/, // 效果费用
  /^使用.+，花费 \d+ 个行动/,
];
// 攻击结算行：「A 攻击 B，命中，造成 2 点伤害。……」（徒手攻击同样）；有它时主目标那行「受到 N 点攻击伤害」是重复的。
const ATTACK_RESULT = /^\S.* (徒手)?攻击 .+，(命中|未命中)/;
const PRIMARY_DAMAGE = /受到 \d+ 点攻击伤害$/;
// 效果生效行：「「棋子」的「能力」生效，说明。修正一。修正二。」默认只看谁的哪个能力和说明。
// 旧房间的日志是「棋子 的「来源」 生效」（#267 前），两种都认：能力名的右括号后面紧跟“生效”。
// 别的长行（需手动处理的规则原文、剧情）照原样全显示，折掉会漏掉要玩家照做的话。
const EFFECT = /」 ?生效[，。]/;

function summarize(lines: LogEntry[]): { summary: string[]; folded: boolean } {
  const hasResult = lines.some((l) => ATTACK_RESULT.test(l.text));
  const noise = (l: LogEntry) => NOISE.some((p) => p.test(l.text));
  const detail = (l: LogEntry) => DETAIL.some((p) => p.test(l.text)) || (hasResult && PRIMARY_DAMAGE.test(l.text));
  const keep = lines.filter((l) => !noise(l) && !detail(l));
  // 整批都藏了（比如攻击还在等选涌动），显示最新一行，不让这批空着。
  const shown = keep.length ? keep : lines.slice(-1);
  let folded = lines.some((l) => detail(l) && !shown.includes(l));
  const summary = shown.map((l) => {
    const parts = sentences(l.text);
    if (parts.length > 1 && (ATTACK_RESULT.test(parts[0]) || EFFECT.test(parts[0]))) {
      folded = true;
      return parts[0];
    }
    return l.text;
  });
  return { summary, folded };
}
