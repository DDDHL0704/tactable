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
  return `${unit?.name ?? "?"} ${figureNo(f, unit)}`;
};
