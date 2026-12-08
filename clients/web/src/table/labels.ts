import type { Figure, UnitDef } from "../api/types";

/** 棋子编号：后端的标签带单位名（如“步兵 2”），地图和侧栏只要后面的编号。 */
export function figureNo(f: Figure, unit: UnitDef | undefined) {
  const label = f.label.trim();
  if (unit && label.startsWith(unit.name)) return label.slice(unit.name.length).trim() || label;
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
