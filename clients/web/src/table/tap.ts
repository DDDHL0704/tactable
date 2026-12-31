/**
 * 按下时点的是什么（RE-014）。
 * 手机浏览器会把触点让给附近“能点”的东西（门、标记、转向钮），事件的 target 不一定在指尖底下；3D 里门的点击范围也比看得见的门板大。
 * 平时靠这个好点中门。指尖落在要点的亮格里时按坐标认，免得格子被旁边的门抢走。
 */
type Cell = { x: number; y: number };

/** 现在点哪里有结果。any：点哪一格都行（给标记挑新位置、从备战区摆上来）；cells：要点的亮格；edges：这次能选的门的边；take：本身就是要点的棋子和标记。 */
export type Aim = { any: boolean; cells: Cell[]; edges: string[]; take?: string[] };

export const onLitCell = (aim: Aim | undefined, cell: [number, number] | null) =>
  Boolean(aim && cell && (aim.any || aim.cells.some((c) => c.x === cell[0] && c.y === cell[1])));

/**
 * 指尖在亮格里、碰到的却是一枚不用选的棋子或标记：让给亮格。立体地图上棋子高，斜着看会盖住身后的格子，点哪都点到人。
 * 它自己就站在这一格的不让，桌面会当成点那一格；要看它的资料用右键或长按。
 */
export const givesWay = (aim: Aim | undefined, cell: [number, number] | null, id: string, at?: { x: number | null; y: number | null; w?: number; h?: number }) =>
  Boolean(aim && cell && !aim.any && !aim.take?.includes(id) && onLitCell(aim, cell)) &&
  !(at && at.x !== null && at.y !== null && cell![0] >= at.x && cell![0] < at.x + (at.w ?? 1) && cell![1] >= at.y && cell![1] < at.y + (at.h ?? 1));

/** 手指按住不动这么久（毫秒）就是要看资料，不是点。 */
export const HOLD_MS = 450;

/** 门线两侧各多宽算点在门上，以格为单位：和 styles.css 里 .door-hit 的 18 像素一致（一格 48）。 */
export const DOOR_GRIP = 9 / 48;

/**
 * 指尖落在亮格里时认哪个元素。near 是浏览器给的，under 是坐标底下真有的；都没有就是点格子。
 * 底下压着棋子、标记、门、按钮就认它。底下是空地时，只有这次能选的门还让它先。
 */
export const pressedOn = <T extends { getAttribute: (name: string) => string | null }>(near: T | null, under: T | null, aim: Aim) =>
  under ?? (near && aim.edges.includes(near.getAttribute("data-door") ?? "") ? near : null);
