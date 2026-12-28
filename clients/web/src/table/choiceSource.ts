// 待选是谁或哪张牌引出来的，名字怎么写。

type Source = { label: string; ability?: string | null };

/** 棋子自己的能力写成“棋子名「能力名」”：同一枚可能有好几个能力，光有棋子名看不出是哪个。 */
export const sourceName = (s: Source): string => (s.ability ? `${s.label}「${s.ability}」` : s.label);

/** 写在 text 前面的来源名，text 里已经有的那一半不再写，两样都有就是 null。 */
export function sourceBefore(s: Source | null | undefined, text: string | null | undefined): string | null {
  if (!s) return null;
  const who = !text?.includes(s.label);
  const what = Boolean(s.ability) && !text?.includes(s.ability!);
  if (who) return what ? sourceName(s) : s.label;
  return what ? `「${s.ability}」` : null;
}
