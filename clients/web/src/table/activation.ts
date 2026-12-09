import type { Figure, Group, TableView, UnitDef } from "../api/types";

/**
 * 激活标记（契约第 8 节）。部署组默认 1 个标记，两名英雄的战役每位英雄 2 个，三名英雄时全队轮转 1 个额外的。
 * 旧服务器不发标记字段：按 1 个标记算，activated 就是用掉了。
 */
export const tokensOf = (g: Group) => g.activationTokens ?? 1;
export const usedOf = (g: Group) => g.activationsUsed ?? (g.activated ? 1 : 0);

/** 服务器支不支持激活标记和“开始激活”：看部署组有没有带标记字段。没有部署组时无所谓。 */
export const hasActivations = (view: TableView) => view.groups.some((g) => g.activationTokens !== undefined);

/** 这一组在地图上还有没被击败的棋子（备战区里的、全被击败的不算能激活）。 */
export function groupOnMap(view: TableView, g: Group): boolean {
  return g.figureIds.some((id) => {
    const f = view.figures.find((x) => x.id === id);
    return f && !f.defeated && f.x !== null;
  });
}

/** 还能开始激活：在地图上、还有没用的标记。 */
export const canActivate = (view: TableView, g: Group) => usedOf(g) < tokensOf(g) && groupOnMap(view, g);

/** 棋子的生命上限：服务器发了补偿后的就用它，否则用单位定义。 */
export const maxHealth = (f: Figure, unit: UnitDef | undefined) => f.health ?? unit?.health ?? 0;
