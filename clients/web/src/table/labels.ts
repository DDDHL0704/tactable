import type { Figure, Token, TokenDef, UnitDef } from "../api/types";

/**
 * 棋子编号：后端的标签带单位名（如“步兵 2”），地图和侧栏只要后面的编号。
 * 有中文名的单位，新建的棋子标签用中文名，老房间里的还是原名，两种前缀都认。
 */
export function figureNo(f: Figure, unit: UnitDef | undefined) {
  const label = f.label.trim();
  for (const name of [unit?.nameZh?.trim(), unit?.name]) {
    if (name && label.startsWith(name)) return label.slice(name.length).trim() || label;
  }
  return label;
}

/** 完整称呼：单位名加编号。 */
export const figureName = (f: Figure | undefined, units: Map<string, UnitDef>) => {
  if (!f) return "?";
  const unit = units.get(f.unitDefId);
  return `${unit ? zhName(unit) : "?"} ${figureNo(f, unit)}`;
};

type Named = { name: string; nameZh?: string | null };

/** 显示名：内容包给了中文名就用中文名，没给用原名。 */
export const zhName = (d: Named) => d.nameZh?.trim() || d.name;

/** 悬停提示：显示的是中文名时提示原名；没有中文名返回 undefined，不加提示。 */
export const origName = (d: Named | undefined) => (d && d.nameZh?.trim() && d.nameZh.trim() !== d.name ? d.name : undefined);

/** 标记物显示名：翻开、标签没被玩家改过（还是定义里的原名）时用定义的中文名。 */
export function tokenName(t: Token, def: TokenDef | undefined) {
  return def && t.faceUp && t.label === def.name ? zhName(def) : t.label;
}
