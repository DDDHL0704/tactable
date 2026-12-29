// 走之前就看得到的花费：总数和多花的部分都用服务器算好的，这里只拼字。
import type { MovementCost } from "../api/types";

type Extra = Pick<Partial<MovementCost>, "difficultExtra" | "enemyExtra"> & { strain?: number };

/** 写在格子上的短句：一格只放得下四五个字。要补疲劳的只写疲劳，点下去之前最该知道的是这个。 */
export const extraTags = (c: Extra): string[] => (c.strain ? [`疲劳 ${c.strain}`] : [c.difficultExtra ? `困难 +${c.difficultExtra}` : "", c.enemyExtra ? `敌方 +${c.enemyExtra}` : ""].filter(Boolean));

/** 写在提示里的整句，和操作记录的说法一样。 */
export function costText(c: MovementCost): string {
  if (!c.cost) return "不花移动点";
  const extra = [c.enemyExtra ? `穿过敌方 +${c.enemyExtra}` : "", c.difficultExtra ? `困难地形 +${c.difficultExtra}` : ""].filter(Boolean);
  return `花 ${c.cost} 点移动${extra.length ? `：${extra.join("，")}` : ""}`;
}
