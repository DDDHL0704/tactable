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

/**
 * 翻到背面、但自己知道是什么的标记物（遭遇战里翻面，或者指挥官看自己的暗面标记）。
 * 内容包只配正面图，背面统一画成灰色的同一个标记；身份对自己保密的（defId 为空）才画问号。
 */
export const isTokenBack = (t: Token) => !t.faceUp && t.defId !== null;
export const TOKEN_BACK = "#8d929b";

// 属性检定的三种属性，名字照术语表；内容包里别的键原样显示。
export const ATTRIBUTE_NAMES: Record<string, string> = { strength: "力量", insight: "洞察", tech: "技术" };
export const attributeName = (key: string | null | undefined) => (key ? (ATTRIBUTE_NAMES[key] ?? key) : "属性");
