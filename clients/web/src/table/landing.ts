// 待选里的落点：棋子放下去占哪几格、横放还是竖放。能放哪都由服务器列好，这里只挑出来给地图画。
import type { ChoiceView, MovementCost } from "../api/types";

/** note 写在底座正中：走到这儿花几点。 */
export type Base = { x: number; y: number; w: number; h: number; note?: string };
/** 一种落法：x、y 是底座左上格，key 是提交用的选项编号。 */
export type Landing = Base & { key: string; moveCost?: MovementCost | null };
export type Pose = "wide" | "tall";

export const TEST_TARGET = "story.figureTestTarget";

/**
 * 待选项里的落点：插入行动的 `cell:x:y`（#188）、剧情和状态阶段放置带的 `cell`（`story.placeCell`，#193），以及带底座宽高的（#1414）。
 * 这些画在地图上点，待选区不逐个列按钮（全图选空格时会有几百个）。
 * 剧情检定选目标格（#613）也写成 `cell:x:y`，但它选的是放着标记物的格子、只有几处，标签还带枚数：
 * 不当落点，按准星画（见 targetCell），待选区照样列按钮。
 */
export function optionCell(kind: string | undefined, o: { id: string; cell?: { x: number; y: number } | null; w?: number; h?: number }): Base | null {
  if (kind === TEST_TARGET) return null;
  if (o.cell && o.w && o.h) return { x: o.cell.x, y: o.cell.y, w: o.w, h: o.h };
  // 剧情放置的落点 #1106 起都带 cell（英雄、盟友、剧情部署和标记移动）。不带 cell 的（“停在这里”#1203、结束移动）
  // 编号可能也写成“x,y”，但它是按钮，不当落点。
  if (kind === "story.placeCell") return o.cell ? { x: o.cell.x, y: o.cell.y, w: 1, h: 1 } : null;
  const m = /^cell:(\d+):(\d+)$/.exec(o.id);
  return m ? { x: Number(m[1]), y: Number(m[2]), w: 1, h: 1 } : null;
}

export const landings = (choice: ChoiceView | null | undefined): Landing[] =>
  (choice?.options ?? []).flatMap((o) => {
    const c = optionCell(choice?.kind, o);
    return c ? [{ ...c, key: o.id, moveCost: o.moveCost }] : [];
  });

const poseOf = (b: Base): Pose | null => (b.w > b.h ? "wide" : b.h > b.w ? "tall" : null);
/** 这次能怎么放。方的底座没有横竖，是空的；服务器先列原来的朝向，所以第一个就是默认的。 */
export const posesOf = (list: Landing[]): Pose[] => [...new Set(list.map(poseOf))].filter((p) => p !== null);
export const inPose = (list: Landing[], pose: Pose | undefined): Landing[] => (pose ? list.filter((l) => poseOf(l) === pose) : list);

export const cellsOf = (b: Base) => Array.from({ length: b.w * b.h }, (_, i) => ({ x: b.x + (i % b.w), y: b.y + Math.floor(i / b.w) }));
/** 指着这一格时放在哪：先当它是左上格，不行就找一种盖得到这一格的。 */
export const landingAt = (list: Landing[], x: number, y: number): Landing | undefined =>
  list.find((l) => l.x === x && l.y === y) ?? list.find((l) => x >= l.x && x < l.x + l.w && y >= l.y && y < l.y + l.h);
/** 所有落法盖得到的格子，不重复。 */
export function coveredBy(list: Landing[]): { x: number; y: number }[] {
  const out = new Map<string, { x: number; y: number }>();
  for (const l of list) for (const c of cellsOf(l)) out.set(`${c.x},${c.y}`, c);
  return [...out.values()];
}
