import { useEffect, useLayoutEffect, useMemo, useRef, useState, type CSSProperties, type MutableRefObject } from "react";
import { assetUrl } from "../api/rest";
import type { ConditionDef, Figure, MapDef, MapImage, Owner, ReachCell, Seat, TableView, Token, TokenDef, UnitDef } from "../api/types";
import { maxHealth } from "./activation";
import { figureNo, markersText, markerTotal, tokenLook, tokenName, zhName } from "./labels";
import { MapDefs } from "./mapDefs";
import { BELOW, LINE, linesAbove, linesOver, rowAt, type Burst } from "./bursts";
import { bodiesOf } from "./conditionHints";
import { AilShape, boltLong, fxOf, FxShape, LAND, phoneWide, roomFor, SWING, type Ail, type Body, type Landed, type Opened, type Swing } from "./fx";
import { BURST_MS, footfalls, legs, reducedMotion, resumed, SLIDE_MS, trimmed, type FoeTrail, type Light, type Moments } from "./moments";
import { around, closeUp, READ_CELL, shortTop, spreads, spreadTop, TINY_CELL, within } from "./frameMap";
import { cardsBottom, duelView, type View } from "./duelFrame";
import type { Base } from "./landing";
import { placeFlag, type RouteLook, type Taken } from "./routeLook";
import type { Strike } from "./strikes";
import type { Pointed } from "./MapTip";
import { extraTags } from "./moveCost";
import type { DoorObject } from "./objects";
import { givesWay, HOLD_MS, onLitCell, pressedOn, type Aim } from "./tap";
import { TOKEN_ICONS, iconInk, tokenIconKind } from "./tokenIcons";

/** 一格在 SVG 里的边长。所有坐标都按格换算，缩放交给外层 transform。 */
export const CELL = 48;
/** 战斗时推近，一格最大多少像素。 */
const DUEL_CELL = 84;

export type Ping = { id: number; x: number; y: number; seat: Seat | null };

export type MapViewProps = {
  map: MapDef;
  figures: Figure[];
  tokens: Token[];
  units: Map<string, UnitDef>;
  tokenDefs: Map<string, TokenDef>;
  conditions: Map<string, ConditionDef>;
  groupsActivated: Set<string>;
  selectedId: string | null;
  /** 正在行动的棋子现在就打得到的敌人、物件和门：描一圈断开的白边，点了直接看攻击预估。 */
  inRange?: string[];
  reach: MapCell[] | null;
  /**
   * 待选或选攻击目标时要点的格子（准星）：hot 是待选区里鼠标正指着的那一项。只画不接点击，点击照常落到格子或棋子上。
   * 带 tokenId 的（剧情检定选目标标记，#666）同格叠着几枚时，准星只框那一枚。
   * 带 cell 的是站着棋子的待选落点（#833、#851），框成可落格的颜色，不是攻击准星。
   * 带 pick 的是等我挑的候选，用“轮到你选”的黄色实线画；带 target 的是能打的目标，红色准星，四角加粗。带 edges 的框住这几条门边，不框格子。
   * 都不带的是指着的那块板块、区域，逐格描亮。
   * 带 seek 的只是告诉人“目标说的是这几个”，不能点选，用强调色画。
   */
  marks?: { x: number; y: number; key: string; hot?: boolean; tokenId?: string; cell?: boolean; seek?: boolean; pick?: boolean; /** pick 的淡一档：不催人选，只是现在点它也行。 */ soft?: boolean; target?: boolean; edges?: string[] }[];
  /** 轮末逐枚移动危险标记时正在挪的那枚（#1060）：单独描一圈，和它能去的可落格对上。 */
  movingTokenId?: string | null;
  /** 现在必须看得见的格子（待选的落点、准星）：出了可视区或被状态条盖住时，地图挪最少的距离把它们露出来。 */
  focus?: { x: number; y: number }[];
  /** 顺带想露出来的一大片（全部可走的格子）：不用缩放、挪一下就都看得见时按它挪，不行就只管 focus。 */
  focusWide?: { x: number; y: number }[];
  /** focus 是手机上刚点中、等再点一下的那一项：滑过去、太小就放大，取景还按整批候选留着，换一项不会一缩一放。 */
  bring?: boolean;
  /** focus 只是一批候选里正指着的那个时，整批在这里：一屏放不放得下按整批算，指来指去地图不会一缩一放。 */
  focusSpan?: { x: number; y: number }[];
  /** focus 是对方刚动过的地方：平滑地跟过去，四周多留一点；平面图上格子太小时放大到看得清。 */
  glide?: boolean;
  /** 刚切到这张图时，保证这一块在画面里：正盯着的那枚棋子连同四周一圈，按格。 */
  keep?: { x: number; y: number; w: number; h: number };
  /** 该自己动了、又没在跟着对方看：变成真时地图放回默认取景。 */
  settled?: boolean;
  /** 地图顶上被状态条（含展开的待选区）盖住的高度，像素。 */
  topInset?: number;
  /** 状态条本身（不含提示行、待选区）的下沿，像素。整图适配时地图放在它下面；没给就按一行估。 */
  hudSpace?: number;
  /** 底下被底座常占的高度（像素）：整图落在它上面。底座临时长高的那一截走 dock。 */
  bottomInset?: number;
  /** 左右各给压在边上的小窗让出多少像素。只在整图取景时用。 */
  sideInset?: number;
  /** 指挥舱：血条是一小格一小格的，剩几点只在指到、选中、打得到时写；一组只有一枚的不写编号。3D 自己看皮肤，不用传。 */
  fine?: boolean;
  /**
   * 地图下沿被盖住的几块：右下角的骰卡和详情，左下角对方那一步的播报。measure 当场量，key 在要再让一次时变。
   * 要露出来的格子也避开它们。
   */
  dock?: { key: string; measure: () => Cover[] };
  /** 战斗画面开着时正在交战的两枚棋子占的格子：镜头推近到它们之间，不给就退回原来的地方。 */
  duel?: { x: number; y: number }[];
  /** 这个值变了（换回合、进状态阶段）就重新整图适配：之前为露出交战格子挪开的地图回到中间。玩家拖过地图就不动。 */
  refitKey?: string;
  /** 正在行动的棋子：换了就把给待选区、详情让位时缩小或挪偏的地图放回来。 */
  turnKey?: string;
  /** 地图大到放整张看不清棋子时，默认取景对准这些格子（见 frameMap 的 closeUp）。 */
  home?: { x: number; y: number }[];
  /** 这些格子周围还想露出几格。 */
  homeRing?: number;
  /** 顶栏的“复位视角”按钮调它：地图把自己的复位挂上来，忘掉玩家拖过的视角，先看整张图；大地图再点一次回到棋子跟前。 */
  resetView?: MutableRefObject<(() => void) | null>;
  /** 顶栏的转动按钮调它：只有 3D 挂，cw 为顺时针，每次转 45°。 */
  turnView?: MutableRefObject<((cw: boolean) => void) | null>;
  /** 逐枚放置时已经选好的格子（#251），按选取顺序写序号。只画不接点击。 */
  picked?: { x: number; y: number; n: number }[];
  /**
   * 大型棋子能一步转向的落点（#252）：每个画一圈转向后的底座虚线，(cx, cy) 处一个转向钮（格为单位），点钮调 onRotate(key)。
   * 几个落点的底座会叠在一起，所以只有钮能点，鼠标停在钮上时那圈底座加亮，并提示要花几点（title）。
   */
  rotations?: { key: string; x: number; y: number; w: number; h: number; cx: number; cy: number; title: string }[];
  onRotate?: (key: string) => void;
  /** 正在挑占好几格的棋子放哪：给一格，返回放下去占的整个底座。鼠标指着就画出来；landed 是已经看好、等确认的。 */
  landing?: (x: number, y: number) => Base | undefined;
  landed?: Base;
  /** 指着、点着的落点换了。没指着是 null。 */
  onLand?: (b: Base | null) => void;
  /** 从指着的落点打得到谁：一人一条线，要靠特殊行动的画虚线。 */
  strikes?: Strike[] | null;
  /** 鼠标指着能走到的格子时画出会走的路线（含起点，按棋子中心给，占几格的可以带小数）；没有路线的格子返回 undefined。 */
  routeTo?: (x: number, y: number) => [number, number][] | undefined;
  /** 指着、点着的落点怎么走过去，连同每步的花费和沿途会碰上的。有它就不画 routeTo 那条。 */
  walk?: RouteLook | null;
  /** 棋子头上冒的字，倒下的另在原来的格子上画一会儿红叉和名字（见 bursts.ts，只画，不接点击）。 */
  bursts?: (Burst & { name?: string })[];
  /** 这一步的变化：棋子滑过来、门打开、掉血的数字，各播一次短动画（见 moments.ts）。 */
  moments?: Moments | null;
  /** 对方刚才走的路和打的人：自己动手之前一直画着。 */
  foeTrail?: FoeTrail | null;
  losLines: [number, number, number, number][] | null;
  pings: Ping[];
  /** 部署区。默认开局还没人上图、或正从备战区拖棋子时才显示；zonesPinned 时一直显示（剧本启用的部署区）。 */
  deployZones: { seat: Seat; cells: [number, number][] }[];
  zonesPinned?: boolean;
  /** 遭遇战任务命名的房间、点位（#1089）：一直画出范围和名字，和部署区、可落格分开画。 */
  regions?: MapRegion[];
  /** 有板块贴图时，地形和墙是否画成半透明标注。 */
  overlay: boolean;
  /** 给了就把玩家拖动、缩放过的 2D 视角按它和地图存在本标签页，刷新后恢复（传房间号）。 */
  viewKey?: string;
  /** at 是点中的那一格：大型棋子占几格，待选按格区分时要知道点的是哪一格。 */
  onSelectFigure: (figureId: string | null, e: { altKey: boolean; shiftKey: boolean }, at?: { x: number; y: number }) => void;
  onCellClick: (x: number, y: number, e: { altKey: boolean; shiftKey: boolean }) => void;
  /** route 是拖着 routeFigureId 走过的每一步（不含起点，最后一步是落点），见 routeFigureId。 */
  onFigureDrop: (figureId: string, x: number, y: number, route?: [number, number][]) => void;
  /** 正在花移动点的单格棋子：拖它时记下鼠标经过的格子当路线，地图上画出来，松手时随落点交给 onFigureDrop。 */
  routeFigureId?: string | null;
  /** 剧本的跨区移动连接（#663）：拖到连接另一端时，路线从这一端直接跳过去，见 extendRoute。 */
  movementLinks?: TableView["movementLinks"];
  /** 内容包要求斜走时拐角两侧都通（settings.geometry.diagonal 是 bothRoutes）；默认通一侧就能走，见 routeOpen。 */
  bothRoutes?: boolean;
  /** 有待选时不让拖棋子和标记（服务器一定拒绝）：按住拖动不出影子、松手不交落点，点一下照常选中。 */
  dragLocked?: boolean;
  /** 地形和通行例外的提示（#184）：格子一组画虚线框，门边墙边画虚线，鼠标停上去看 text。只是提示，判定在服务器。 */
  hints?: MapHint[];
  /** 拖动标记换位置。不传就拖不动：按着标记滑是挪地图。 */
  onTokenDrop?: (tokenId: string, x: number, y: number) => void;
  /** 点一下标记物（没拖动）：看详情、翻面、移除、互动。 */
  onSelectToken?: (tokenId: string, e: { altKey: boolean; shiftKey: boolean }) => void;
  /** 右键点一下，或手指按住：只看这枚棋子、标记的资料，正在挑格子、挑目标时也不算选中它。 */
  onInspect?: (at: { kind: "figure" | "token"; id: string }) => void;
  /** 鼠标指着的棋子、标记或门换了（没指着是 null）：旁边写出它的名字，见 MapTip。 */
  onPoint?: (at: Pointed | null) => void;
  /** 点门（传点中的门边和落点那一格）：开关门、看可攻击门的详情或选作攻击目标，由桌面决定；没入座（或桌面只读）时不传，门就点不动。 */
  onDoorClick?: (edgeId: string, at?: { x: number; y: number }) => void;
  /** 现在点哪里有结果：指尖落在这些格子里时，不让给旁边的门和标记，见 tap.ts。 */
  aim?: Aim;
  /** 桌面上的门（见 objects.ts）：锁着的标锁，可攻击的标剩余生命。 */
  doors?: DoorObject[];
  /**
   * 英雄放门、开门（#768）。slots 是能放门的起始边：标亮，指着时画出从它连 span 条边的整扇门（见 doorSpan），点了调 onDoorSlot。
   * glow 是能打开的门的边：标亮，点击照常走 onDoorClick。
   */
  doorPick?: { slots: string[]; span: number; glow: string[] } | null;
  onDoorSlot?: (edgeId: string) => void;
};

/** tag：直接写在这片格子角上的短字（困难地形），有它的用琥珀色实线描边。 */
export type MapHint = { key: string; text: string; cells?: [number, number][]; edgeId?: string; tag?: string };
/** pick：点一下就走过去或选中的格子，画得比只看范围的醒目。cost 小于 0 是服务器没给花费，不写数字。strain：要补几点疲劳才走得到。faint：还没花行动，只是先看看能走到哪。 */
export type MapCell = ReachCell & { pick?: boolean; strain?: number; faint?: boolean };

type Drag =
  | { kind: "pan"; held?: boolean; startX: number; startY: number; tx: number; ty: number; moved: boolean; token?: string; door?: string; rotate?: string; slot?: string }
  | {
      kind: "figure" | "token";
      id: string;
      startX: number;
      startY: number;
      moved: boolean;
      /** 按住看过资料了，松手不再算点。 */
      held?: boolean;
      cell: [number, number] | null;
      /** 记路线时：棋子原来的格子、走过的每一步，以及鼠标真正走到过格子中间的那些格（"x,y"）。 */
      from?: [number, number];
      route?: [number, number][];
      firm?: Set<string>;
    };

/** 斜走一步时拐角是空的：拐角上没有墙、关着的门、阻挡边，两侧的格也不是阻挡或不可通行。只用来拉直拖出来的路线，能不能走由服务器判断。 */
function cornerOpen(map: MapDef, a: [number, number], c: [number, number]) {
  const cx = Math.max(a[0], c[0]);
  const cy = Math.max(a[1], c[1]);
  const ids = new Set([`h:${cx - 1},${cy}`, `h:${cx},${cy}`, `v:${cx},${cy - 1}`, `v:${cx},${cy}`]);
  if (map.edges.some((e) => ids.has(e.id) && !(e.kind === "door" && e.open))) return false;
  return [
    [a[0], c[1]],
    [c[0], a[1]],
  ].every(([x, y]) => !"#x_".includes(map.terrain[y]?.[x] ?? "_"));
}

/**
 * 拖动时鼠标从路线末端跳到 to（拖得快会跳格）：按国王步一格一格补上，走回头路就把绕的圈剪掉，回到起点就清空。
 * 鼠标斜着拖总会擦过旁边一格，变成先横后竖两步：擦过的那格鼠标没走到过中间（不在 firm 里）、拐角又是空的，
 * 就拉直成一步斜走，免得白花移动点；故意拖进格子中间的照样留着（比如要经过某个区域）。返回新的路线，不改原来的。
 * 跨区连接（#663）：鼠标进了某条连接的终点，而路线（含起点）经过它的起点，就退回到起点、一步跳到终点，
 * 中间鼠标划过的格子都不要；鼠标回到走过的格子就退回到那里；终点就在末端旁边时照常走一格。能不能跳由服务器判断。
 * owner 是这枚棋子归哪一方：只给另一方用的连接（#1273）不拿来跳。
 */
export function extendRoute(
  map: MapDef,
  from: [number, number],
  route: [number, number][],
  to: [number, number],
  firm: Set<string>,
  links?: TableView["movementLinks"],
  owner?: Owner,
): [number, number][] {
  const out = [...route];
  let [x, y] = out.at(-1) ?? from;
  if (links?.length && Math.max(Math.abs(to[0] - x), Math.abs(to[1] - y)) > 1) {
    const path = [from, ...out];
    // 拖回走过的格子（比如跳过去又拖回连接起点）是反悔：退回到那一格，不再跳一次。
    const back = path.findIndex(([px, py]) => px === to[0] && py === to[1]);
    if (back >= 0) return out.slice(0, back);
    // 从最近走过的连接起点跳，绕回去再跳也只留最后一段。
    let at = -1;
    for (const l of links) {
      if ((l.seat && l.seat !== owner) || l.to.x !== to[0] || l.to.y !== to[1]) continue;
      for (let i = path.length - 1; i > at; i--) if (path[i][0] === l.from.x && path[i][1] === l.from.y) at = i;
    }
    if (at >= 0) return [...out.slice(0, at), [to[0], to[1]]];
  }
  while (x !== to[0] || y !== to[1]) {
    x += Math.sign(to[0] - x);
    y += Math.sign(to[1] - y);
    if (x === from[0] && y === from[1]) {
      out.length = 0;
      continue;
    }
    const i = out.findIndex(([px, py]) => px === x && py === y);
    if (i >= 0) {
      out.length = i + 1;
      continue;
    }
    // 新格和倒数第二格（没有就是起点）本来就挨着：中间那格只是擦过、能直接过去，就去掉。
    const a = out.length >= 2 ? out[out.length - 2] : out.length === 1 ? from : null;
    const b = out.at(-1);
    const c: [number, number] = [x, y];
    const grazed = b && !firm.has(`${b[0]},${b[1]}`);
    if (a && grazed && Math.abs(a[0] - x) <= 1 && Math.abs(a[1] - y) <= 1 && (a[0] === x || a[1] === y || cornerOpen(map, a, c))) out.pop();
    out.push(c);
  }
  return out;
}

/**
 * 拖出来的路线走不走得通，只挑页面自己就看得出的：有一步跨过墙、关着的门、阻挡或不可通行的边，或者踩进阻挡、不可通行的格和没有板块的地方，就是走不通。
 * 走不通的不画轨迹，松手也不交路线，只交落点，由服务器找路。鼠标一格一格拖过去的和跳格补出来的一样算。
 * 拿不准的都当走得通，照旧由服务器判断：有通行例外的边、另按能走的地形算的格、跨区连接那一跳。
 * 有机动的棋子不受阻挡、不可通行的格和边限制，墙和关着的门照挡。
 * 斜走一步和服务器一样看拐角两侧的直角路线：通一侧就能走，bothRoutes 时要两侧都通。拉直用的 cornerOpen 更严，不能拿来判走不走得通。
 */
export function routeOpen(
  map: MapDef,
  from: [number, number],
  route: [number, number][],
  mover?: Pick<Figure, "owner" | "mobile">,
  links?: TableView["movementLinks"],
  bothRoutes = false,
): boolean {
  const eased = new Set((map.terrainOverrides ?? []).filter((o) => o.terrain === "." || o.terrain === "~").flatMap((o) => o.cells.map(String)));
  // 先把拿不准的边和格去掉，剩下的才是真挡路的，后面几处判断都看它。
  const solid: MapDef = {
    ...map,
    edges: map.edges.filter((e) => !(e.kind === "door" && e.open) && !e.passThrough?.length && !(mover?.mobile && (e.kind === "blocking" || e.kind === "impassable"))),
    terrain: map.terrain.map((row, y) => [...row].map((c, x) => (c !== "_" && (mover?.mobile || eased.has(`${x},${y}`)) ? "." : c)).join("")),
  };
  const blocked = ([x, y]: [number, number]) => "#x_".includes(solid.terrain[y]?.[x] ?? "_");
  // 相邻两格之间隔着东西。
  const walled = (a: [number, number], b: [number, number]) => {
    const id = a[0] === b[0] ? `h:${b[0]},${Math.max(a[1], b[1])}` : `v:${Math.max(a[0], b[0])},${b[1]}`;
    return solid.edges.some((e) => e.id === id);
  };
  return route.every((b, i) => {
    const a = i ? route[i - 1] : from;
    if (links?.some((l) => (!l.seat || l.seat === mover?.owner) && l.from.x === a[0] && l.from.y === a[1] && l.to.x === b[0] && l.to.y === b[1])) return true;
    if (blocked(b)) return false;
    if (a[0] === b[0] || a[1] === b[1]) return !walled(a, b);
    const sides = ([[b[0], a[1]], [a[0], b[1]]] as [number, number][]).map((via) => !blocked(via) && !walled(a, via) && !walled(via, b));
    return bothRoutes ? sides.every(Boolean) : sides.some(Boolean);
  });
}

/**
 * 按住 Alt 标点，或有选中棋子时按住 Shift 测距：这是在看，不能开门、转向，那两样会花行动或移动点（审计 TAU-026）。
 * 这时门和转向钮都当普通格子，交给 onCellClick 按按键处理。没选中棋子时按 Shift 测不了距，照常开门、转向。
 */
export function lookingClick(e: { altKey: boolean; shiftKey: boolean }, selectedId: string | null, figures: Figure[]) {
  return e.altKey || (e.shiftKey && figures.some((f) => f.id === selectedId && f.x !== null));
}

/** 地图上点得到的东西。 */
const TAPPABLE = "[data-figure],[data-token],[data-door],[data-rotate],[data-slot]";

/** W、A、S、D 各往哪边挪镜头（x 向右、y 向下为正）。按物理键位认，换了键盘布局也是左手那四个键。 */
const WASD: Record<string, [number, number]> = { KeyW: [0, -1], KeyS: [0, 1], KeyA: [-1, 0], KeyD: [1, 0] };

const TYPING = 'input:not([type="checkbox"], [type="radio"], [type="range"]), textarea, select, [contenteditable]:not([contenteditable="false"])';
/** 盖满画面的：攻击确认、战斗和检定、剧情、各种弹窗。选开放组只占下半截，上面还看得见地图，不算。 */
const COVERING = '[aria-modal="true"], .story-veil, .modal-backdrop:not(:has(> .open-groups))';

/** 正在打字，或者地图整个被盖住了，按键才不给地图。焦点停在哪个按钮上都不要紧。 */
const keysElsewhere = (at: EventTarget | null) => Boolean((at instanceof Element && at.closest(TYPING)) || document.querySelector(COVERING));

/** 整张图都看得见时：画面正中那一点不出地图四周各缩进一成的框，挪到最角上也还剩三分之一多。 */
const EDGE = 0.1;
/** 画面从正中到边有 half 格时，最近的板块最多离正中多远：总有三格伸进画面，放得很大、装不下三格时伸到离正中三分之一处。 */
const reach = (half: number) => half - Math.min((half * 2) / 3, 3);
const clamp = (v: number, lo: number, hi: number) => Math.min(Math.max(v, lo), hi);

type Land = ReturnType<typeof mapBounds> & { cells: [number, number][] };
const lands = new WeakMap<MapDef, Land>();
/** 有板块的范围和每一格。同一份地图只扫一次，挪镜头时直接用。 */
export function landOf(map: MapDef): Land {
  let land = lands.get(map);
  if (!land) {
    const all = map.terrain.flatMap((row, y) => [...row].map((_, x): [number, number] => [x, y]));
    const solid = all.filter(([x, y]) => !isVoid(map, x, y));
    lands.set(map, (land = { ...mapBounds(map), cells: solid.length ? solid : all }));
  }
  return land;
}

/**
 * 画面正中指着的那一点（格子坐标）要拉回去多少格，没挪过头就是 0。half 是画面从正中到左右、上下边各有几格。2D、3D 都按它收。
 * 光看外框不够：地图缺角、中间有洞时，放大后外框里也有整屏没板块的地方，所以还要挨着某一格板块。
 */
export function strayed(x: number, y: number, land: Land, half: [number, number]): [number, number] {
  const [ax, ay] = half.map(reach);
  // 缩进的一成不超过上面那段，放大后边上的板块才挪得到眼前，两条规矩也不会互相拉扯。
  const [mx, my] = [Math.min(land.w * EDGE, ax), Math.min(land.h * EDGE, ay)];
  let best: [number, number] = [0, 0];
  let least = Infinity;
  for (const [cx, cy] of land.cells) {
    const dx = clamp(clamp(x, cx - ax, cx + 1 + ax), land.x + mx, land.x + land.w - mx) - x;
    const dy = clamp(clamp(y, cy - ay, cy + 1 + ay), land.y + my, land.y + land.h - my) - y;
    const far = Math.hypot(dx, dy);
    if (far < least) [best, least] = [[dx, dy], far];
    if (!far) break;
  }
  return best;
}

/**
 * 按住 W、A、S、D 平移地图（2D、3D 共用）：按住一直挪，松开就停，两个键一起按斜着挪。
 * step 拿到这一帧镜头往哪边挪（x 向右、y 向下为正，斜着时已归一）和经过的秒数。
 * 带 Ctrl、⌘、Alt 的按键留给快捷键；按下修饰键时把按住的全放掉，因为 Mac 上按着 ⌘ 松开字母键不发 keyup，不放掉会一直挪。
 */
export function useWasdPan(step: (x: number, y: number, dt: number) => void) {
  const stepRef = useRef(step);
  stepRef.current = step;
  useEffect(() => {
    const held = new Set<string>();
    let raf = 0;
    let last = 0;
    const tick = (now: number) => {
      // 按着的时候点进了输入框，或者弹出盖满画面的东西：当作松开了。
      if (keysElsewhere(document.activeElement)) held.clear();
      let x = 0;
      let y = 0;
      for (const k of held) {
        x += WASD[k][0];
        y += WASD[k][1];
      }
      // 第一帧没有上一帧的时间，按 1/60 秒算；切走再回来时一帧最多算 0.1 秒，免得一下跳很远。
      const dt = last ? Math.min((now - last) / 1000, 0.1) : 1 / 60;
      last = now;
      const len = Math.hypot(x, y);
      if (len > 0) stepRef.current(x / len, y / len, dt);
      raf = held.size ? requestAnimationFrame(tick) : 0;
      if (!raf) last = 0;
    };
    const down = (e: KeyboardEvent) => {
      if (e.ctrlKey || e.metaKey || e.altKey) return held.clear();
      if (!(e.code in WASD) || keysElsewhere(e.target)) return;
      held.add(e.code);
      if (!raf) raf = requestAnimationFrame(tick);
    };
    const up = (e: KeyboardEvent) => held.delete(e.code);
    const blur = () => held.clear();
    window.addEventListener("keydown", down);
    window.addEventListener("keyup", up);
    window.addEventListener("blur", blur);
    return () => {
      window.removeEventListener("keydown", down);
      window.removeEventListener("keyup", up);
      window.removeEventListener("blur", blur);
      cancelAnimationFrame(raf);
    };
  }, []);
}

/** 把 [lo, hi] 挪进 [min, max] 要挪的距离；本来就在里面或放不下时不挪。3D 桌面挪镜头也用它。 */
export function nudge(lo: number, hi: number, min: number, max: number) {
  if (hi - lo > max - min) return 0;
  if (lo < min) return min - lo;
  if (hi > max) return max - hi;
  return 0;
}

/** 屏幕上的一个框：左、右、上、下。 */
export type Frame = readonly [x0: number, x1: number, y0: number, y1: number];
/** 盖在地图上的一块：横着占 left 到 right，从 top 盖到 bottom；没写 bottom 就一直盖到底。 */
export type Cover = { left: number; right: number; top: number; bottom?: number };
type Screen = { width: number; height: number; top: number };

const under = ([x0, x1, y0, y1]: Frame, covers: Cover[]) => covers.some((c) => x1 > c.left && x0 < c.right && y1 > c.top && y0 < (c.bottom ?? Infinity));
const shifted = ([x0, x1, y0, y1]: Frame, dx: number, dy: number): Frame => [x0 + dx, x1 + dx, y0 + dy, y1 + dy];

/**
 * 一批格子（屏幕上的外框）要挪多少才都看得见：先挪进可视区（顶上让出状态条），
 * 再避开盖着地图下沿的骰卡、详情和播报：每一块从旁边或上面让开，挑一共挪得最少的（审计第 6 条）。
 * 怎么都放不下时第三个数给出要缩到的比例（不小于 0.6），调用方缩完再算一次；缩到 0.6 也放不下就只管可视区。
 * 压在角上的小窗（有 bottom 的）只在不用缩图时避开：外框大的一批格子几乎总会碰到角，为它缩图不值。
 */
export function clearShift(box: Frame, size: Screen, covers: Cover[], pad = 8): [number, number, number] {
  const dx = nudge(box[0], box[1], pad, size.width - pad);
  const dy = nudge(box[2], box[3], size.top + pad, size.height - pad);
  const at = shifted(box, dx, dy);
  if (!under(at, covers)) return [dx, dy, 1];
  const [w, h] = [box[1] - box[0], box[3] - box[2]];
  // 没被盖住的几块地方。没变窄、没变矮的那一边照可视区算，本来就比可视区大的不算放不下。
  const rooms = covers
    .reduce(
      (all, c) =>
        all.flatMap((r) => [
          { ...r, bottom: Math.min(r.bottom, c.top) },
          { ...r, right: Math.min(r.right, c.left) },
          { ...r, left: Math.max(r.left, c.right) },
          ...(c.bottom === undefined ? [] : [{ ...r, top: Math.max(r.top, c.bottom) }]),
        ]),
      [{ left: 0, right: size.width, top: size.top, bottom: size.height }],
    )
    .map((r) => ({
      ...r,
      scale: Math.min(
        r.left === 0 && r.right === size.width ? Infinity : (r.right - r.left - 2 * pad) / w,
        r.bottom === size.height && r.top === size.top ? Infinity : (r.bottom - r.top - 2 * pad) / h,
      ),
    }));
  const moves = rooms
    .filter((r) => r.scale >= 1)
    .map((r) => [nudge(at[0], at[1], r.left + pad, r.right - pad), nudge(at[2], at[3], r.top + pad, r.bottom - pad)])
    .sort((a, b) => Math.abs(a[0]) + Math.abs(a[1]) - Math.abs(b[0]) - Math.abs(b[1]));
  if (moves.length) return [dx + moves[0][0], dy + moves[0][1], 1];
  const low = covers.filter((c) => c.bottom === undefined);
  if (low.length < covers.length) return clearShift(box, size, low, pad);
  const zoom = Math.max(...rooms.map((r) => r.scale));
  return [dx, dy, zoom >= 0.6 ? zoom : 1];
}

/**
 * 跟着对方看时要挪多少：四周多留 margin，头上留到 headTop，冒的字才不会被状态条切掉。
 * 地方不够就先不多留，再不够就只管格子（字放不下的往脚下摞，见 bursts.ts 的 rowAt）。
 */
export function followShift(box: Frame, headTop: number, size: Screen, covers: Cover[], margin: number): [number, number, number] {
  const tall: Frame = [box[0], box[1], Math.min(box[2], headTop), box[3]];
  for (const pad of [margin, 8]) {
    const [dx, dy] = clearShift(tall, size, covers, pad);
    const at = shifted(tall, dx, dy);
    if (at[0] >= 0 && at[1] <= size.width && at[2] >= size.top && at[3] <= size.height && !under(at, covers)) return [dx, dy, 1];
  }
  return clearShift(box, size, covers);
}

/** 跟着对方看时镜头滑过去的时长，和平面图上一格至少多少像素。 */
const GLIDE_MS = 420;
export const FOLLOW_CELL = 34;
/** 这一批格子（按原大小算的框）最多能放多大还装得下，四周留一格半。 */
const fitCells = ([x0, x1, y0, y1]: readonly [number, number, number, number], width: number, height: number) =>
  Math.min(width / (x1 - x0 + 3 * CELL), height / (y1 - y0 + 3 * CELL));

/** 框住一扇门：门线四周各多出这么多格。 */
const DOOR_PAD = 0.2;
/** 这几条门边连同四周一圈的外框，以格为单位；一条都认不出时是 null。2D、3D 共用。 */
export function doorFrame(edgeIds: string[]): { x: number; y: number; w: number; h: number } | null {
  const segs = edgeIds.map(edgeSegment).filter((s) => s !== null);
  if (!segs.length) return null;
  const [xs, ys] = [segs.flatMap((s) => [s[0], s[2]]), segs.flatMap((s) => [s[1], s[3]])];
  const [x, y] = [Math.min(...xs) - DOOR_PAD, Math.min(...ys) - DOOR_PAD];
  return { x, y, w: Math.max(...xs) + DOOR_PAD - x, h: Math.max(...ys) + DOOR_PAD - y };
}

type Bar = { x: number; y: number; w: number; h: number };
/** 准星四角加粗的八小条：外沿和线宽 line 的边框对齐，只往里加粗，挨着的两个目标不会连成一片。门框窄，跟着变细。2D、3D 共用。 */
export function cornerBars({ x, y, w, h }: Bar, line: number): Bar[] {
  const short = Math.min(w, h) + line;
  // 再粗再长就把棋子的脸盖住了，看不清打的是谁。
  const [t, n] = [Math.min(line * 1.7, short * 0.22), short * 0.27];
  const [x0, y0, x1, y1] = [x - line / 2, y - line / 2, x + w + line / 2, y + h + line / 2];
  return [y0, y1 - t].flatMap((top, i) =>
    [x0, x1].flatMap((side, j) => [
      { x: j ? side - n : side, y: top, w: n, h: t },
      { x: j ? side - t : side, y: i ? y1 - n : y0, w: t, h: n },
    ]),
  );
}

/** 打得到的门：两头各一个括号，长边中间断开，和棋子脚下断开的圈是一个意思。2D、3D 共用。 */
export function doorBrackets({ x, y, w, h }: Bar, t: number): Bar[] {
  const tall = h > w;
  const leg = Math.max(w, h) * 0.34;
  return [0, 1].flatMap((end) =>
    tall
      ? [{ x, y: end ? y + h - t : y, w, h: t }, ...[x, x + w - t].map((side) => ({ x: side, y: end ? y + h - leg : y, w: t, h: leg }))]
      : [{ x: end ? x + w - t : x, y, w: t, h }, ...[y, y + h - t].map((side) => ({ x: end ? x + w - leg : x, y: side, w: leg, h: t }))],
  );
}

/** 没量到状态条时按一行估的高度（Table 的 .status-hud）。 */
const HUD_SPACE = 56;

/**
 * 整张图从地图区顶上多少像素往下摆。base 是状态条本身占的，below 是连同展开的待选区；scaleAt 算出从那里往下摆时图有多大。
 * 待选区开着时让开它（开局选部署英雄时部署区常在图顶上）；让开会把图缩到六成以下时不让，宁可盖住一点。2D、3D 共用。
 */
export const fitTop = (base: number, below: number, scaleAt: (top: number) => number) => (below > base && scaleAt(below) >= scaleAt(base) * 0.6 ? below : base);

export function MapView(props: MapViewProps) {
  const { map } = props;
  const boxRef = useRef<HTMLDivElement>(null);
  const [view, setView] = useState({ k: 1, tx: 0, ty: 0 });
  const viewRef = useRef(view);
  viewRef.current = view;
  const drag = useRef<Drag | null>(null);
  const [ghost, setGhost] = useState<[number, number] | null>(null);
  /** 鼠标停在哪一格，只在挑落点时记。 */
  const [over, setOver] = useState<[number, number] | null>(null);
  const base = (over && props.landing?.(...over)) ?? props.landed;
  const baseKey = base && `${base.x},${base.y},${base.w},${base.h}`;
  useEffect(() => props.onLand?.(base ?? null), [baseKey]);
  // 拖着正在行动的棋子时走过的路线（含起点），松手就清掉。
  const [trail, setTrail] = useState<[number, number][] | null>(null);
  // 拖着棋子时画拖过的路，没拖就画指着那格会走的路。
  const route = trail ?? (over && !drag.current ? props.routeTo?.(...over) : undefined);
  const walk = trail ? null : props.walk;
  const artMode = Boolean(map.images?.length || map.background);

  // 玩家手动拖动或缩放过之后，就不再自动适配，免得窗口一变视角就跳。
  const userMoved = useRef(false);

  const hudSpace = Math.max(HUD_SPACE, (props.hudSpace ?? 0) + 6);
  const hudSpaceRef = useRef(hudSpace);
  hudSpaceRef.current = hudSpace;
  // 状态条连同展开的待选区的下沿。适配时如果待选区正开着，整张图放到它下面（见下面按 topInset 重新适配那段）。
  const topInsetRef = useRef(0);
  topInsetRef.current = props.topInset ?? 0;
  const [bottomInset, sideInset] = [props.bottomInset ?? 0, props.sideInset ?? 0];
  const insets = useRef({ bottomInset, sideInset });
  insets.current = { bottomInset, sideInset };
  const saveKey = props.viewKey ? `map-view:${props.viewKey}:${map.id}` : null;
  const saveRef = useRef(saveKey);
  saveRef.current = saveKey;
  const fitRef = useRef<((how?: "grow" | "force") => boolean) | null>(null);
  const homeRef = useRef({ cells: props.home, ring: props.homeRing });
  homeRef.current = { cells: props.home, ring: props.homeRing };
  /** 玩家点过按钮要看整张图：大地图也不裁，直到再点一次。 */
  const whole = useRef(false);
  /** 要露出来的格子散得一块装不下（找目标、挑部署区）：先放整张图，选完再回来。 */
  const spread = useRef(false);
  /** 上次取景框住的是哪一块；tiny 是整张放进来看不清，close 是这次只取了一块。 */
  const framed = useRef({ y: 0, tiny: false, close: false, top: 0 });
  // 自动适配了几次：适配会把视角摆回整图，要露出来的格子得再让一次（见下面的 focus）。
  const [fits, setFits] = useState(0);
  // 先同步改 ref：WASD 每帧、适配后紧跟着的露格子都在上一次的基础上接着挪，等不到重新渲染。
  const gliding = useRef(0);
  /** 正滑向哪里；没在滑就没有。 */
  const goal = useRef<{ k: number; tx: number; ty: number } | null>(null);
  const putView = (v: { k: number; tx: number; ty: number }) => {
    cancelAnimationFrame(gliding.current);
    goal.current = null;
    viewRef.current = v;
    setView(v);
  };
  /** 不跳过去，用不到半秒滑到。中途玩家动了地图或又要挪，就从当时的位置算起。 */
  const glideTo = (to: { k: number; tx: number; ty: number }) => {
    const [from, start] = [viewRef.current, performance.now()];
    const step = (now: number) => {
      const p = Math.min(1, (now - start) / GLIDE_MS);
      const e = p * p * (3 - 2 * p);
      putView({ k: from.k + (to.k - from.k) * e, tx: from.tx + (to.tx - from.tx) * e, ty: from.ty + (to.ty - from.ty) * e });
      if (p === 1) return;
      goal.current = to;
      gliding.current = requestAnimationFrame(step);
    };
    cancelAnimationFrame(gliding.current);
    goal.current = to;
    gliding.current = requestAnimationFrame(step);
  };
  useEffect(() => () => cancelAnimationFrame(gliding.current), []);
  // 玩家拖动、缩放：之后不再自动适配，并把视角记下来（只在这里写，免得初次渲染的默认视角盖掉存的）。
  const moveView = ({ k, tx, ty }: { k: number; tx: number; ty: number }) => {
    userMoved.current = true;
    const { width, height } = boxRef.current!.getBoundingClientRect();
    const midY = (hudSpaceRef.current + height - insets.current.bottomInset) / 2;
    const half: [number, number] = [width / 2 / k / CELL, (height - insets.current.bottomInset - midY) / k / CELL];
    const [dx, dy] = strayed((width / 2 - tx) / k / CELL, (midY - ty) / k / CELL, landOf(mapRef.current), half);
    const v = { k, tx: tx - dx * CELL * k, ty: ty - dy * CELL * k };
    putView(v);
    if (saveRef.current) sessionStorage.setItem(saveRef.current, JSON.stringify(v));
  };

  /** 战斗时推近以前的视角，打完退回这里。有它的时候别的取景都先不动。 */
  const before = useRef<{ view: View; size: string; cards: number } | null>(null);

  // WASD 平移：屏幕上每秒挪 600 像素，和缩放无关。
  useWasdPan((x, y, dt) => {
    if (before.current) return;
    const v = viewRef.current;
    moveView({ ...v, tx: v.tx - x * 600 * dt, ty: v.ty - y * 600 * dt });
  });

  const bounds = useMemo(() => mapBounds(map), [map]);
  const mapRef = useRef(map);
  mapRef.current = map;
  const boundsRef = useRef(bounds);
  boundsRef.current = bounds;
  // 换地图、露出新板块或容器尺寸变化时把整张图放进视口（底部多留一点给板块厚度）。存过视角的（刷新前拖动、缩放过）照存的来。
  useLayoutEffect(() => {
    const box = boxRef.current;
    if (!box) return;
    const saved = saveKey ? sessionStorage.getItem(saveKey) : null;
    userMoved.current = saved !== null;
    if (saved) putView(JSON.parse(saved));
    // grow：只在能放大一成以上、或地图有一截挪到画面外时才重新适配。force：玩家点了按钮，一定重摆。返回有没有动。
    const fit = (how?: "grow" | "force") => {
      if (userMoved.current || before.current) return false;
      const { width: full, height: tall } = box.getBoundingClientRect();
      if (full === 0 || tall === 0) return false;
      const all = boundsRef.current;
      // 底座常占的那一条、两边小窗让出来的都不算，图摆在剩下的中间。
      const { bottomInset: taken, sideInset: side } = insets.current;
      const [width, height] = [full - 2 * side, tall - taken];
      // 地图正上方浮着状态条（回合、轮到谁），整张图放在它下面，不被挡住。
      // 只露出几格的小图不放得太大，免得一格占半个屏幕。
      const scaleAt = (top: number) => Math.min(1.5, Math.min(width / (all.w * CELL), (height - top) / (all.h * CELL + 12)) * 0.92);
      const [base, below] = [hudSpaceRef.current, topInsetRef.current + 6];
      const now = goal.current ?? viewRef.current;
      // 裁不裁只看状态条最高时占的，状态条一高一矮、待选区一开一合时不在整张和一块之间来回跳。
      const tiny = scaleAt(base) * CELL < TINY_CELL;
      const close = tiny && !whole.current && !spread.current;
      const top = spreadTop(below, height, spread.current) ?? shortTop(base, below, spread.current, close) ?? fitTop(base, below, scaleAt);
      const k = close ? READ_CELL / CELL : scaleAt(top);
      const [cols, rows] = [(width * 0.92) / READ_CELL, ((height - top) * 0.92) / READ_CELL - 12 / CELL];
      const home = around(homeRef.current.cells ?? [], homeRef.current.ring ?? 0, all, cols, rows);
      const b = close ? closeUp(all, cols, rows, home) : all;
      // 只取一块时，要看的棋子都还露着、也没被缩小，就不动。
      const shown = (c: { x: number; y: number }) => {
        const [x, y, s] = [now.tx + c.x * CELL * now.k, now.ty + c.y * CELL * now.k, CELL * now.k];
        return x >= 0 && x + s <= full && y >= top && y + s <= height;
      };
      // 跟着对方看时没有要看的棋子，交给跟随；场上没有自己的棋子时照样重摆，不能当成都露着。
      const mine = home.filter((c) => within(b, c));
      const steady = !homeRef.current.cells || (mine.length > 0 && mine.every(shown));
      // 状态条收短了，地图上面空出一格多、下面却被切掉：挪上去就能多露几格。
      const [north, south] = [now.ty + all.y * CELL * now.k, now.ty + (all.y + all.h) * CELL * now.k];
      const slack = how === "grow" && north - top > CELL * now.k && south > height + (CELL * now.k) / 3;
      if (close && framed.current.close && how !== "force" && now.k >= k * 0.9 && steady && !slack) return false;
      const mw = b.w * CELL;
      const mh = b.h * CELL + 12;
      const right = now.tx + (b.x + b.w) * CELL * now.k;
      const bottom = now.ty + (b.y + b.h) * CELL * now.k;
      const cut = Math.max(-now.tx - b.x * CELL * now.k, top - now.ty - b.y * CELL * now.k, right - full, bottom - height) > (CELL * now.k) / 3;
      if (!close && how === "grow" && !cut && k < now.k * 1.1) return false;
      // 只取一块时换个地方看是滑过去的，不然棋子走出画面那一下找不着北。
      const pan = close && framed.current.close && how === "grow" && !reducedMotion();
      framed.current = { y: b.y, tiny, close, top };
      (pan ? glideTo : putView)({ k, tx: (full - mw * k) / 2 - b.x * CELL * k, ty: top + (height - top - mh * k) / 2 - b.y * CELL * k });
      setFits((n) => n + 1);
      return true;
    };
    fitRef.current = fit;
    fit();
    // 窗口变了、取景没动：候选可能被裁掉一截，或一屏放不下了，下面露格子的照新尺寸再算一次。
    const ro = new ResizeObserver(() => void (fit() || (userMoved.current && !before.current) || setFits((n) => n + 1)));
    ro.observe(box);
    return () => ro.disconnect();
  }, [map.id, bounds.x, bounds.y, bounds.w, bounds.h, saveKey]);

  // 战斗时推近到交战双方，和立体图的 closeUp 一样：收了画面退回去，再把这期间没顾上的取景补一遍。
  const duelKey = props.duel?.map((c) => `${c.x},${c.y}`).join(" ") ?? "";
  useEffect(() => {
    const box = boxRef.current!.getBoundingClientRect();
    const { width, height } = box;
    const size = `${width}x${height}`;
    const go = reducedMotion() ? putView : glideTo;
    if (duelKey) {
      before.current ??= { view: goal.current ?? viewRef.current, size, cards: cardsBottom(box) };
      return go(duelView(props.duel!, width, height, CELL, DUEL_CELL, before.current.cards));
    }
    if (!before.current) return;
    // 从确认换到掷骰中间会空一下，等一等再退，镜头不来回晃。
    const wait = window.setTimeout(() => {
      const was = before.current!;
      before.current = null;
      if (userMoved.current || was.size === size) go(was.view);
      fitRef.current?.(was.size === size ? "grow" : "force");
      setFits((n) => n + 1);
    }, 150);
    return () => window.clearTimeout(wait);
  }, [duelKey, fits]);

  // 状态条折行变高（窄屏激活时）：没手动动过地图就重新适配一次，整张图挪到它下面。
  useEffect(() => void fitRef.current?.(), [hudSpace, bottomInset, sideInset]);
  // 待选区展开后盖住了地图上沿：没手动动过地图就重新适配到它下面。收起时不放大回去，免得每个待选都让地图一缩一放；
  // 下次换阶段适配时再按当时的状态条摆。
  const topInset = props.topInset ?? 0;
  // 只取了一块的不缩放，高了矮了都看一眼：棋子被盖住、或上面空出来了就滑过去。
  useEffect(() => {
    const { k, ty } = viewRef.current;
    // 手机上刚把镜头带到点中的那一项：“再点确认”让按钮高了一点，不为它重摆。
    if (props.bring) return;
    if (framed.current.close) {
      if (!props.glide) fitRef.current?.("grow");
    } else if (!userMoved.current && topInset + 6 > ty + framed.current.y * CELL * k + 1) fitRef.current?.();
  }, [topInset]);
  // 换了阶段：骰卡这时已经收起，上一阶段为避开它挪开的地图回到中间。适配后 fits 加一，下面的露格子会按新视角再算一次。
  useEffect(() => void fitRef.current?.(), [props.refitKey]);
  // 给很高的待选区让位时缩小的地图、避开详情时挪出画面小半格以上的地图，换了人行动就放回来，每轮到一枚棋子最多放一次。
  // 平常的一两行待选缩得少，不到一成就不动，免得每次激活都跳。待选区收起比换人晚一拍，所以也跟着 topInset 再看一次。
  // 跟着对方看时不动，免得和播报抢镜头；看完、该自己动了再放回来。
  const settled = Boolean(props.settled);
  const turn = useRef({ key: props.turnKey, settled, refitted: true });
  useEffect(() => {
    const was = turn.current;
    if (was.key !== props.turnKey || (settled && !was.settled)) was.refitted = false;
    [was.key, was.settled] = [props.turnKey, settled];
    if (props.glide) return;
    if (!was.refitted && fitRef.current?.("grow")) was.refitted = true;
  }, [props.turnKey, topInset, props.glide, settled]);

  // 只取了一块时，正在行动的棋子走出画面（或离边不到三格）就跟过去。
  const homeKey = props.home?.map((c) => `${c.x},${c.y}`).join(" ") ?? "";
  useEffect(() => {
    if (framed.current.close && !props.glide) fitRef.current?.("grow");
  }, [homeKey]);

  // 复位视角（顶栏按钮）：忘掉存的视角，看整张图；已经是整张图了，大地图就回到棋子跟前。
  useEffect(() => {
    const ref = props.resetView;
    if (!ref) return;
    ref.current = () => {
      whole.current = userMoved.current || !whole.current;
      userMoved.current = false;
      if (saveRef.current) sessionStorage.removeItem(saveRef.current);
      fitRef.current?.("force");
    };
    return () => {
      ref.current = null;
    };
  }, [props.resetView]);

  // 待选要点的格子、交战双方被状态条或下沿的骰卡、详情、播报盖住，或出了视口：挪最少的距离露出来（只挪不缩放，不记成玩家的视角）。
  // 一批格子大到放不下时不挪，免得顾此失彼；玩家自己拖开以后，下一批格子再来、或盖住的那块变了时才会再挪。
  const focusKey = props.focus?.map((c) => `${c.x},${c.y}`).join(" ") ?? "";
  const spanKey = props.focusSpan?.map((c) => `${c.x},${c.y}`).join(" ") ?? "";
  const wideKey = props.focusWide?.map((c) => `${c.x},${c.y}`).join(" ") ?? "";
  const dockKey = props.dock?.key ?? "";
  const measureDock = props.dock?.measure;
  useEffect(() => {
    const box = boxRef.current;
    if (!box || before.current) return;
    const { width, height } = box.getBoundingClientRect();
    const below = topInset + 6;
    // 放不放得下按待选区下面真正剩的地方算，不然会以为放得下、其实压在它底下。
    const room = height - bottomInset;
    const wide = !props.glide && spreads(props.focusSpan ?? props.focus ?? [], (width * 0.92) / READ_CELL, ((room - below) * 0.92) / READ_CELL);
    // 已经是整张、待选区或状态条的高矮又变了的，也重摆一次。
    const top = spreadTop(below, room, wide);
    if (!props.bring && (wide !== spread.current || (top !== undefined && Math.abs(top - framed.current.top) > 1))) {
      spread.current = wide;
      // 重新取景后 fits 加一，这里会再跑一遍。
      if (fitRef.current?.()) return;
    }
    if (!focusKey) return;
    // 正滑着就从要滑到的地方算起，还得再挪也接着滑。
    const { k, tx, ty } = goal.current ?? viewRef.current;
    const place = goal.current && !reducedMotion() ? glideTo : putView;
    const parse = (key: string) => key.split(" ").map((c) => c.split(",").map(Number));
    const box2 = { width, height, top: topInset };
    const covers = measureDock?.() ?? [];
    const frame = (v: { k: number; tx: number; ty: number }, cells = parse(focusKey)) => {
      const s = CELL * v.k;
      const xs = cells.map(([x]) => v.tx + x * s);
      const ys = cells.map(([, y]) => v.ty + y * s);
      return [Math.min(...xs), Math.max(...xs) + s, Math.min(...ys), Math.max(...ys) + s] as const;
    };
    let v = { k, tx, ty };
    /** 以这批格子的中心为准放大或缩小。 */
    const scaled = (z: number) => {
      const [x0, x1, y0, y1] = frame(v);
      const [cx, cy] = [(x0 + x1) / 2, (y0 + y1) / 2];
      return { k: v.k * z, tx: cx - (cx - v.tx) * z, ty: cy - (cy - v.ty) * z };
    };
    if (props.glide || props.bring) {
      // 对方刚动过的地方：离边太近就让到里面来；一格不到 FOLLOW_CELL 像素（手机上的整图）就以它为中心放大。
      const near = userMoved.current ? k : Math.max(k, Math.min(FOLLOW_CELL / CELL, fitCells(frame({ k: 1, tx: 0, ty: 0 }), width, room - topInset)));
      v = scaled(near / k);
      const margin = Math.min(CELL * near, width * 0.12, (room - topInset) * 0.12);
      const over = (props.focus ?? []).map((c) => [c.y, linesOver(props.bursts ?? [], c)]).filter(([, n]) => n > 0);
      const headTop = Math.min(...over.map(([y, n]) => v.ty + (y * CELL - n * LINE) * near));
      let [dx, dy, zoom] = followShift(frame(v), headTop, box2, covers, margin);
      if (zoom < 1) {
        v = scaled(zoom);
        [dx, dy] = clearShift(frame(v), box2, covers);
      }
      if (!dx && !dy && v.k === k) return;
      const to = { k: v.k, tx: v.tx + dx, ty: v.ty + dy };
      return reducedMotion() ? putView(to) : glideTo(to);
    }
    if (wideKey) {
      const [x0, x1, y0, y1] = frame(v, parse(wideKey));
      const [dx, dy, zoom] = clearShift([x0, x1, y0, y1], box2, covers);
      if (zoom === 1 && !under([x0 + dx, x1 + dx, y0 + dy, y1 + dy], covers) && x1 - x0 <= width && y1 - y0 <= height - topInset) {
        if (dx || dy) place({ k, tx: tx + dx, ty: ty + dy });
        return;
      }
    }
    let [dx, dy, zoom] = clearShift(frame(v), box2, covers);
    if (zoom < 1) {
      // 放不下就以这批格子的中心为准缩小一点，再挪。
      v = scaled(zoom);
      [dx, dy] = clearShift(frame(v), box2, covers);
    }
    if (dx || dy || v.k !== k) place({ k: v.k, tx: v.tx + dx, ty: v.ty + dy });
  }, [focusKey, spanKey, wideKey, topInset, bottomInset, dockKey, measureDock, fits, props.bring]);

  // 从立体图切过来：刚才盯着的那枚连同邻格要在画面里，不然得重新找。存着的视角、整图都放得下时不动。
  useEffect(() => {
    const box = boxRef.current!.getBoundingClientRect();
    const keep = props.keep;
    if (!keep || before.current) return;
    const { k, tx, ty } = goal.current ?? viewRef.current;
    const s = CELL * k;
    const [dx, dy, zoom] = clearShift([tx + keep.x * s, tx + (keep.x + keep.w) * s, ty + keep.y * s, ty + (keep.y + keep.h) * s], { width: box.width, height: box.height, top: topInset }, measureDock?.() ?? []);
    if (zoom === 1 && (dx || dy)) putView({ k, tx: tx + dx, ty: ty + dy });
  }, []);

  // 滚轮缩放要阻止页面滚动，React 的 onWheel 是被动监听，只能挂原生事件。
  useEffect(() => {
    const box = boxRef.current;
    if (!box) return;
    const onWheel = (e: WheelEvent) => {
      e.preventDefault();
      const rect = box.getBoundingClientRect();
      const px = e.clientX - rect.left;
      const py = e.clientY - rect.top;
      const { k, tx, ty } = viewRef.current;
      const nk = Math.min(4, Math.max(0.25, k * Math.exp(-e.deltaY * 0.0015)));
      moveView({ k: nk, tx: px - ((px - tx) * nk) / k, ty: py - ((py - ty) * nk) / k });
    };
    box.addEventListener("wheel", onWheel, { passive: false });
    return () => box.removeEventListener("wheel", onWheel);
  }, []);

  /** 鼠标位置换成格子坐标（带小数）。 */
  const cellFraction = (clientX: number, clientY: number): [number, number] => {
    const rect = boxRef.current!.getBoundingClientRect();
    const { k, tx, ty } = viewRef.current;
    return [(clientX - rect.left - tx) / k / CELL, (clientY - rect.top - ty) / k / CELL];
  };
  const cellAt = (clientX: number, clientY: number): [number, number] | null => {
    const [fx, fy] = cellFraction(clientX, clientY);
    const x = Math.floor(fx);
    const y = Math.floor(fy);
    if (x < 0 || y < 0 || x >= map.width || y >= map.height) return null;
    return [x, y];
  };

  // 挪位的沿走过的路滑过来，刚上场的从上方落下。只动 translate，占格和点击范围从一开始就在新位置，不用等它播完。
  // 自己拖过去的不再滑一遍。撤销时 moments 变成空的，还在滑的立刻停在新位置。
  const dropped = useRef<string | null>(null);
  useLayoutEffect(() => {
    const m = props.moments;
    if (!m) for (const a of boxRef.current?.getAnimations({ subtree: true }) ?? []) if (a.id === "slide") a.cancel();
    if (!m || performance.now() - m.at > BURST_MS) return;
    /** 底座前缘压出一小段亮弧，每走进一格一下；手机上只有停下那一下。减少动态时不滑，只在终点亮一会儿。 */
    const press = (el: Element, feet: number[], ms: number) => {
      for (const at of window.matchMedia("(pointer: coarse)").matches ? feet.slice(-1) : feet) el.querySelector(".foot-arc")?.animate([{ opacity: 1 }, { opacity: reducedMotion() ? 1 : 0 }], { duration: ms, delay: at });
    };
    if (reducedMotion()) {
      for (const v of m.moved) for (const el of boxRef.current?.querySelectorAll(`[data-figure="${CSS.escape(v.id)}"]`) ?? []) press(el, [0], 600);
      return;
    }
    // 新的演法里走路、开火、冒字都从同一刻数起，那一刻可能还没到。
    const wait = m.lights ? m.at - performance.now() : 0;
    const parts = (id: string) => {
      const at = CSS.escape(id);
      return boxRef.current?.querySelectorAll(`[data-figure="${at}"], [data-token="${at}"], [data-hp="${at}"]`) ?? [];
    };
    for (const v of m.moved) {
      if (v.id === dropped.current) continue;
      for (const el of parts(v.id)) {
        const before = el.getAnimations().find((a) => a.id === "slide");
        const now = before && getComputedStyle(el).translate;
        before?.cancel();
        const [x, y = 0] = now && now !== "none" ? now.split(" ").map((s) => parseFloat(s) / CELL) : [0];
        const s = resumed(v, [x, y]);
        el.animate(s.trail.map(([dx, dy], i) => ({ translate: `${dx * CELL}px ${dy * CELL}px`, ...(s.times && { offset: s.times[i] / s.ms }) })), { id: "slide", duration: s.ms, delay: wait, fill: "backwards", easing: s.times ? "linear" : "ease-in-out" });
        press(el, footfalls(s).map((at) => wait + at), 90);
      }
    }
    for (const id of m.placed.filter((x) => !m.late || x !== dropped.current))
      for (const el of parts(id)) el.animate([{ translate: `0px ${-CELL / 2}px`, opacity: 0 }, { translate: "0px 0px", opacity: 1 }], { duration: SLIDE_MS, delay: wait + (m.late?.[id] ?? 0), fill: "backwards", easing: "ease-out" });
    dropped.current = null;
  }, [props.moments]);

  const holding = useRef<number>(undefined);
  /** 右键和长按：不管现在在挑什么，指着谁就看谁的资料。 */
  const inspect = (el: Element | null | undefined) => {
    const [figure, token] = [el?.getAttribute("data-figure"), el?.getAttribute("data-token")];
    if (!figure && !token) return;
    if (drag.current) drag.current.held = true;
    props.onInspect?.(figure ? { kind: "figure", id: figure } : { kind: "token", id: token! });
  };

  /** 这次按下不算数：不交落点，也不当点击。 */
  const cancelDrag = () => {
    clearTimeout(holding.current);
    drag.current = null;
    setGhost(null);
    setTrail(null);
  };

  const onPointerDown = (e: React.PointerEvent) => {
    if (e.button !== 0) return;
    // 第二根手指落下就不是在拖棋子了（ZS-033）：以前会改成拖它按到的标记，第一根手指一松就把标记挪走。
    // 手指全部离开之前 isPrimary 一直是 false，中途换手指也不会又拖起来。
    pointAt(null);
    if (drag.current || !e.isPrimary) return cancelDrag();
    let target = (e.target as Element).closest(TAPPABLE);
    // 指尖落在要点的亮格里：手机浏览器可能已经把 target 让给了旁边的门，按坐标重新认一次（RE-014）。用鼠标时两次认到的一样。
    if (props.aim && onLitCell(props.aim, cellAt(e.clientX, e.clientY))) {
      const under = document.elementFromPoint(e.clientX, e.clientY);
      if (under && e.currentTarget.contains(under)) target = pressedOn(target, under.closest(TAPPABLE), props.aim);
    }
    const pressed = target;
    const piece = target?.getAttribute("data-figure") ?? target?.getAttribute("data-token");
    if (piece && givesWay(props.aim, cellAt(e.clientX, e.clientY), piece, props.figures.find((f) => f.id === piece) ?? props.tokens.find((t) => t.id === piece))) target = null;
    const figureId = target?.getAttribute("data-figure");
    const tokenId = target?.getAttribute("data-token");
    // 按在门上也先当平移：拖开了照常平移，没拖动松手才算点门。
    const door = target?.getAttribute("data-door") ?? undefined;
    const rotate = target?.getAttribute("data-rotate") ?? undefined;
    const slot = target?.getAttribute("data-slot") ?? undefined;
    if (figureId) {
      // 只给单格棋子记路线：大棋子按哪一格算步子说不清，照旧只交落点。
      const f = figureId === props.routeFigureId ? props.figures.find((g) => g.id === figureId) : undefined;
      const from: [number, number] | undefined = f && f.x !== null && f.y !== null && f.w * f.h === 1 ? [f.x, f.y] : undefined;
      drag.current = { kind: "figure", id: figureId, startX: e.clientX, startY: e.clientY, moved: false, cell: null, ...(from ? { from, route: [], firm: new Set<string>() } : {}) };
    }
    else if (tokenId && props.onTokenDrop) drag.current = { kind: "token", id: tokenId, startX: e.clientX, startY: e.clientY, moved: false, cell: null };
    else drag.current = { kind: "pan", startX: e.clientX, startY: e.clientY, tx: view.tx, ty: view.ty, moved: false, token: tokenId ?? undefined, door, rotate, slot };
    if (e.pointerType !== "mouse" && pressed) holding.current = window.setTimeout(() => drag.current && !drag.current.moved && inspect(pressed), HOLD_MS);
    (e.currentTarget as Element).setPointerCapture(e.pointerId);
  };

  // 鼠标正指着哪个棋子、标记或门，换了才说一声。按着拖的时候不说。
  const pointed = useRef("");
  const pointAt = (e: React.PointerEvent | null) => {
    const el = e?.pointerType === "mouse" ? (e.target as Element).closest("[data-figure],[data-token],[data-door]") : null;
    const kind = (["figure", "token", "door"] as const).find((k) => el?.hasAttribute(`data-${k}`));
    const id = kind ? el!.getAttribute(`data-${kind}`)! : "";
    if (pointed.current === `${kind}:${id}`) return;
    pointed.current = `${kind}:${id}`;
    if (props.fine) {
      // 只给指着的那条挂个记号，由样式把点数亮出来，整张图不用重画。
      const root = boxRef.current!;
      root.querySelector("[data-over]")?.removeAttribute("data-over");
      if (kind && kind !== "door") root.querySelector(kind === "figure" ? `[data-hp="${id}"]` : `[data-life="${id}"]`)?.setAttribute("data-over", "");
    }
    if (!kind) return props.onPoint?.(null);
    const [at, box] = [el!.getBoundingClientRect(), boxRef.current!.getBoundingClientRect()];
    props.onPoint?.({ kind, id, x: at.left + at.width / 2 - box.left, y: at.top - box.top - (props.fine ? 20 * view.k : 0) });
  };

  const onPointerMove = (e: React.PointerEvent) => {
    const d = drag.current;
    if (!d) pointAt(e);
    if ((props.landing || props.routeTo) && e.pointerType === "mouse") {
      const c = cellAt(e.clientX, e.clientY);
      setOver((o) => (o?.[0] === c?.[0] && o?.[1] === c?.[1] ? o : c));
    }
    if (!d) return;
    const dx = e.clientX - d.startX;
    const dy = e.clientY - d.startY;
    // 移动不到 4 像素算点击，避免手抖把点击变成拖动。
    if (!d.moved && Math.hypot(dx, dy) < 4) return;
    d.moved = true;
    if (d.kind === "pan") {
      moveView({ ...viewRef.current, tx: d.tx + dx, ty: d.ty + dy });
    } else if (props.dragLocked) {
      d.cell = null;
    } else {
      d.cell = cellAt(e.clientX, e.clientY);
      setGhost(d.cell);
      if (d.from && d.route && d.firm && d.cell) {
        const f = props.figures.find((g) => g.id === d.id);
        d.route = extendRoute(map, d.from, d.route, d.cell, d.firm, props.movementLinks, f?.owner);
        // 鼠标离格子中心不到三分之一格，算真的走进了这格，拉直时不去掉它。
        const [fx, fy] = cellFraction(e.clientX, e.clientY);
        if (Math.hypot(fx - d.cell[0] - 0.5, fy - d.cell[1] - 0.5) < 0.33) d.firm.add(`${d.cell[0]},${d.cell[1]}`);
        setTrail(routeOpen(map, d.from, d.route, f, props.movementLinks, props.bothRoutes) ? [d.from, ...d.route] : null);
      }
    }
  };

  const onPointerUp = (e: React.PointerEvent) => {
    const d = drag.current;
    cancelDrag();
    if (!d) return;
    if (d.held && !d.moved) return;
    const mods = { altKey: e.altKey, shiftKey: e.shiftKey };
    if (d.kind === "pan") {
      if (d.moved) return;
      if (d.token) return props.onSelectToken?.(d.token, mods);
      const looking = lookingClick(mods, props.selectedId, props.figures);
      if (!looking && d.slot && props.onDoorSlot) return props.onDoorSlot(d.slot);
      const cell = cellAt(e.clientX, e.clientY);
      if (!looking && d.door && props.onDoorClick) return props.onDoorClick(d.door, cell ? { x: cell[0], y: cell[1] } : undefined);
      if (!looking && d.rotate && props.onRotate) return props.onRotate(d.rotate);
      if (cell) props.onCellClick(cell[0], cell[1], mods);
      else props.onSelectFigure(null, mods);
      return;
    }
    if (!d.moved) {
      if (d.kind === "figure") {
        const cell = cellAt(e.clientX, e.clientY);
        props.onSelectFigure(d.id, mods, cell ? { x: cell[0], y: cell[1] } : undefined);
      }
      else props.onSelectToken?.(d.id, mods);
      return;
    }
    if (!d.cell) return;
    dropped.current = d.id;
    if (d.kind === "figure") props.onFigureDrop(d.id, d.cell[0], d.cell[1], d.route);
    else props.onTokenDrop?.(d.id, d.cell[0], d.cell[1]);
  };

  const dragging = drag.current && drag.current.kind !== "pan" ? drag.current.id : null;
  // 大单位先画，小棋子叠在上面也看得见、点得到；同格的小棋子按 stackLayout 散开。
  // 指挥舱：现在能选来打的，血条上写出点数；一组只有一枚的不写编号。
  const aimed = (x: number, y: number, tokenId?: string) => Boolean(props.marks?.some((m) => m.target && (m.tokenId ? m.tokenId === tokenId : !m.edges && m.x === x && m.y === y)));
  const occupied = (f: Figure) => Array.from({ length: f.w * f.h }, (_, i) => ({ x: f.x! + (i % f.w), y: f.y! + Math.floor(i / f.w) }));
  const lone = (f: Figure) => props.figures.filter((o) => o.groupId === f.groupId).length === 1;
  const byArea = useMemo(() => [...props.figures].sort((a, b) => b.w * b.h - a.w * a.h), [props.figures]);
  const stack = useMemo(() => stackLayout(props.figures), [props.figures]);
  const tokenPlace = useMemo(() => tokenLayout(props.tokens, props.figures), [props.tokens, props.figures]);
  const tokenMark = (t: Token) => (
    <TokenMark
      key={t.id}
      token={t}
      def={t.defId ? props.tokenDefs.get(t.defId) : undefined}
      faded={dragging === t.id}
      moving={props.movingTokenId === t.id}
      inRange={props.inRange?.includes(t.id)}
      place={tokenPlace.get(t.id)}
    />
  );
  const showMarks = !artMode || props.overlay;

  // 冒的字放头上还是脚下，按地图停稳以后的位置定，滑着的时候不来回跳。
  const rest = goal.current ?? view;
  return (
    <div
      className="map"
      ref={boxRef}
      onPointerDown={onPointerDown}
      onPointerMove={onPointerMove}
      onPointerUp={onPointerUp}
      onPointerLeave={() => {
        setOver(null);
        pointAt(null);
      }}
      // 滚轮一缩放，指着的东西就挪了位置：名字先收起，鼠标再动按新位置写。
      onWheel={() => pointAt(null)}
      // 系统手势、来电打断时没有 pointerup。
      onLostPointerCapture={cancelDrag}
      // 地图上右键不弹浏览器菜单。平移只靠左键拖空白处，不用右键：按住右键拖常被浏览器或扩展的鼠标手势当成后退、关标签。
      onContextMenu={(e) => {
        e.preventDefault();
        inspect((e.target as Element).closest(TAPPABLE));
      }}
      // 在别处选了字、选区盖到棋盘上时，按下也会被当成拖文字，指针跟着被取消。棋盘里没有要这样拖的东西，一律不让开始。
      onDragStart={(e) => e.preventDefault()}
      // 从侧栏备战区把棋子拖进地图（HTML 拖放，和地图内的指针拖动分开）。
      onDragOver={(e) => {
        if (!e.dataTransfer.types.includes("text/x-figure")) return;
        e.preventDefault();
        setGhost(cellAt(e.clientX, e.clientY));
      }}
      onDragLeave={() => setGhost(null)}
      onDrop={(e) => {
        const id = e.dataTransfer.getData("text/x-figure");
        setGhost(null);
        if (!id) return;
        e.preventDefault();
        const cell = cellAt(e.clientX, e.clientY);
        if (cell) props.onFigureDrop(id, cell[0], cell[1]);
      }}
    >
      <svg width="100%" height="100%">
        <MapDefs />
        <g transform={`translate(${view.tx},${view.ty}) scale(${view.k})`}>
          <TileBase map={map} />
          {map.background && <TileImage image={map.background} />}
          {map.images?.map((img, i) => <TileImage key={`${i}:${img.assetId}`} image={img} />)}
          {artMode ? showMarks && <TerrainMarks map={map} /> : <Terrain map={map} />}
          {!artMode && <Lighting map={map} />}
          {(props.zonesPinned || ghost || props.figures.every((f) => f.x === null)) && <DeployZones zones={props.deployZones} />}
          {props.regions && <Regions regions={props.regions} />}
          {props.reach && <Reach cells={props.reach}>{walk && <WalkLine walk={walk} />}</Reach>}
          {walk && !props.reach && <WalkLine walk={walk} />}
          {props.hints && <CellHints hints={props.hints} tags={!props.reach} />}
          {showMarks && <Edges map={map} subtle={artMode} />}
          {props.moments?.doors.map((d) => <DoorParting key={d.key} edgeId={d.edgeId} at={d.at} quick={Boolean(props.moments!.lights)} />)}
          {props.hints && <EdgeHints hints={props.hints} />}
          {props.foeTrail && <FoeTrailMarks trail={props.foeTrail} />}
          {props.onDoorClick && <DoorHits map={map} />}
          {props.tokens.filter((t) => !tokenPlace.get(t.id)?.top).map(tokenMark)}
          {byArea.map((f) =>
            f.x === null || f.y === null || f.defeated ? null : (
              <FigureMark
                key={f.id}
                figure={f}
                fine={props.fine && (lone(f) ? "lone" : "tagged")}
                unit={props.units.get(f.unitDefId)}
                conditions={props.conditions}
                activated={props.groupsActivated.has(f.groupId)}
                selected={props.selectedId === f.id}
                inRange={props.inRange?.includes(f.id)}
                faded={dragging === f.id}
                place={stack.get(f.id)}
              />
            ),
          )}
          {props.tokens.filter((t) => tokenPlace.get(t.id)?.top).map(tokenMark)}
          {walk && <WalkCosts walk={walk} zoom={view.k} figures={props.figures} />}
          <g className="hp-bars">
            {props.tokens.map((t) => t.health != null && <TokenLife key={t.id} token={t} fine={props.fine && (aimed(t.x, t.y, t.id) ? "hot" : "cool")} faded={dragging === t.id} zoom={view.k} place={tokenPlace.get(t.id)} />)}
            {byArea.map((f) => {
              // 上限读补偿后的 figures[].health，没发时按单位定义。
              const health = maxHealth(f, props.units.get(f.unitDefId));
              return f.x === null || f.y === null || f.defeated || health <= 0 ? null : (
                <HpBar key={f.id} figure={f} health={health} no={lone(f) ? undefined : figureNo(f)} fine={props.fine && (f.id === props.selectedId || props.inRange?.includes(f.id) || occupied(f).some((c) => aimed(c.x, c.y)) ? "hot" : "cool")} place={stack.get(f.id)} faded={dragging === f.id} zoom={view.k} />
              );
            })}
          </g>
          {props.regions && <Regions regions={props.regions} names />}
          {props.doors && <DoorBadges doors={props.doors} zoom={view.k} fine={props.fine && ((d) => (props.inRange?.includes(d.id) || props.marks?.some((m) => m.target && m.edges?.some((e) => d.edgeIds.includes(e))) ? "hot" : "cool"))} />}
          {props.doors?.filter((d) => props.inRange?.includes(d.id)).map((d) => {
            const box = doorFrame(d.edgeIds);
            return box && <path key={d.id} className="range-door" d={doorBrackets(box, 0.08).map((b) => `M${b.x * CELL} ${b.y * CELL}h${b.w * CELL}v${b.h * CELL}h${-b.w * CELL}z`).join("")} />;
          })}
          {/* 放门的位置压在棋子上面画：站在门边的棋子不挡点。 */}
          {props.doorPick && <DoorPick pick={props.doorPick} />}
          {props.moments?.lights?.map((l) => <LightMark key={l.key} light={l} />)}
          {fxOf(props.bursts, roomFor(phoneWide())).map((b) => (
            <StampMark key={`fx ${b.key}`} on={b} fx={b.fx} ail={b.ail} at={b.start + b.delay} />
          ))}
          {props.bursts?.map((b) => (
            <BurstMark key={b.key} b={b} row={rowAt(b.row, linesAbove(rest.ty + b.y * CELL * rest.k, topInset, LINE * rest.k))} />
          ))}
          {props.bursts?.filter((b) => b.kind === "down").map((b) => <FallenMark key={b.key} b={b} />)}
          {props.bursts?.filter((b) => b.cells).map((b) => <GroundMark key={`ground ${b.key}`} b={b} />)}
          {props.marks && (
            <g className="choice-marks" pointerEvents="none">
              {props.marks.map((m) => {
                // 候选的框粗细按屏幕像素保底：手机上一格只有十来像素，照格子比例画就细得看不见。外面压一道深色边，草地、亮地板上都分得清。
                // 能打的目标也一样，另把四角加粗成准星：红色部署区、红边房间里不靠颜色也认得出。
                const line = m.soft ? Math.max(2, 1.4 / view.k) : m.pick || m.target ? Math.max(m.hot ? 6 : 4, (m.hot ? 3 : 2.2) / view.k) : 0;
                const drawn = (x: number, y: number, w: number, h: number, rx: number) => {
                  const rim = m.soft ? 2 : Math.max(3, 1.8 / view.k);
                  const corners = m.target && cornerBars({ x, y, w, h }, line).map((b) => `M${b.x} ${b.y}h${b.w}v${b.h}h${-b.w}z`).join("");
                  const kind = `${m.target ? " target" : " pick"}${m.soft ? " soft" : ""}${m.hot ? " hot" : ""}`;
                  return line ? (
                    <g key={`${m.key}@${m.x},${m.y}`}>
                      <rect className="choice-rim" x={x} y={y} width={w} height={h} rx={m.target ? 0 : rx} style={{ strokeWidth: line + rim }} />
                      {corners && <path className="choice-rim" d={corners} style={{ strokeWidth: rim }} />}
                      <rect className={`choice-mark${kind}`} x={x} y={y} width={w} height={h} rx={m.target ? 0 : rx} style={{ strokeWidth: line }} />
                      {corners && <path className={`choice-corners${kind}`} d={corners} />}
                    </g>
                  ) : (
                    <rect key={`${m.key}@${m.x},${m.y}`} className={`choice-mark${m.cell ? " cell" : ""}${m.seek ? " seek" : ""}${m.hot ? " hot" : ""}`} x={x} y={y} width={w} height={h} rx={rx} />
                  );
                };
                const door = m.edges && doorFrame(m.edges);
                if (door) return drawn(door.x * CELL, door.y * CELL, door.w * CELL, door.h * CELL, 6);
                // 同格叠放的标记按 tokenLayout 缩小、挪到格里的一角，准星跟着框那一小格；格里只有它一枚时照常框整格。
                const place = m.tokenId ? tokenPlace.get(m.tokenId) : undefined;
                // 叠放时每枚各框一小格，留一点空隙，同格两枚的框不连在一起；没有棋子压着的叠得密，框贴着标记画。
                const half = place ? (place.top ? CELL / 2 - 4 : 14) * place.s : CELL / 2 - Math.max(2, line / 2);
                const cx = (m.x + 0.5 + (place?.dx ?? 0)) * CELL;
                const cy = (m.y + 0.5 + (place?.dy ?? 0)) * CELL;
                return drawn(cx - half, cy - half, half * 2, half * 2, place ? 3 : 4);
              })}
            </g>
          )}
          {props.picked && (
            <g className="picked-marks" pointerEvents="none">
              {props.picked.map((p) => (
                <g key={`${p.x},${p.y}`} transform={`translate(${p.x * CELL} ${p.y * CELL})`}>
                  <rect x={3} y={3} width={CELL - 6} height={CELL - 6} rx={4} />
                  <text x={CELL / 2} y={CELL / 2}>
                    {p.n}
                  </text>
                </g>
              ))}
            </g>
          )}
          {props.rotations && props.onRotate && (
            <g className="rotate-marks">
              {props.rotations.map((r) => (
                <g key={r.key} className="rotate-mark" data-rotate={r.key}>
                  <rect className="rotate-foot" x={r.x * CELL + 3} y={r.y * CELL + 3} width={r.w * CELL - 6} height={r.h * CELL - 6} rx={6} pointerEvents="none" />
                  <g className="rotate-knob" transform={`translate(${r.cx * CELL} ${r.cy * CELL})`}>
                    <title>{r.title}</title>
                    <circle r={13} />
                    {/* 顺时针的弯箭头 */}
                    <path d="M 2.75 -4.76 A 5.5 5.5 0 1 1 -2.75 -4.76" />
                    <polygon points="-0.4,-6.4 -5.2,-6 -3,-2.1" />
                  </g>
                </g>
              ))}
            </g>
          )}
          {props.losLines?.map(([x1, y1, x2, y2], i) => (
            <line key={i} className="los" x1={x1 * CELL} y1={y1 * CELL} x2={x2 * CELL} y2={y2 * CELL} />
          ))}
          {!walk && route && route.length > 1 && (
            <polyline className="move-trail" points={route.map(([x, y]) => `${(x + 0.5) * CELL},${(y + 0.5) * CELL}`).join(" ")} pointerEvents="none" />
          )}
          {ghost && <rect className="drop-ghost" x={ghost[0] * CELL + 2} y={ghost[1] * CELL + 2} width={CELL - 4} height={CELL - 4} rx={8} />}
          {base && <rect className="drop-ghost base" x={base.x * CELL + 2} y={base.y * CELL + 2} width={base.w * CELL - 4} height={base.h * CELL - 4} rx={8} />}
          {props.strikes?.map((s) => <StrikeLine key={s.id} strike={s} />)}
          {walk && <WalkFlags walk={walk} zoom={view.k} taken={takenOn(props.reach ?? [], props.figures, view.k)} land={bounds} />}
          {base?.note && (
            <text className="base-note" x={(base.x + base.w / 2) * CELL} y={(base.y + base.h / 2) * CELL} pointerEvents="none">
              {base.note}
            </text>
          )}
          {props.pings.map((p) => (
            <circle key={p.id} className={`ping ${p.seat ?? ""}`} cx={(p.x + 0.5) * CELL} cy={(p.y + 0.5) * CELL} r={CELL / 2} />
          ))}
        </g>
      </svg>
    </div>
  );
}

// ---------- 地形 ----------

export const isVoid = (map: MapDef, x: number, y: number) => (map.terrain[y]?.[x] ?? "_") === "_";

/** 有板块的格子占的范围。换图后只露出一部分的地图，四周有整行整列的空格，取景按这块算，不按整张图的宽高。 */
export function mapBounds(map: MapDef) {
  let [x0, y0, x1, y1] = [map.width, map.height, -1, -1];
  for (let y = 0; y < map.height; y++)
    for (let x = 0; x < map.width; x++) {
      if (isVoid(map, x, y)) continue;
      x0 = Math.min(x0, x);
      x1 = Math.max(x1, x);
      y0 = Math.min(y0, y);
      y1 = Math.max(y1, y);
    }
  return x1 < 0 ? { x: 0, y: 0, w: map.width, h: map.height } : { x: x0, y: y0, w: x1 - x0 + 1, h: y1 - y0 + 1 };
}

/** 板块的厚度：每个非空格子下方垫一块深色，露出来的就是地图边缘的侧面，看起来像摆在桌上的实体板块。 */
export function TileBase({ map }: { map: MapDef }) {
  const rects: React.ReactNode[] = [];
  for (let y = 0; y < map.height; y++)
    for (let x = 0; x < map.width; x++) {
      if (isVoid(map, x, y)) continue;
      rects.push(<rect key={`s${x},${y}`} className="tile-shadow" x={x * CELL + 4} y={y * CELL + 10} width={CELL} height={CELL} />);
      rects.push(<rect key={`e${x},${y}`} className="tile-edge" x={x * CELL} y={y * CELL + 5} width={CELL} height={CELL} />);
    }
  return <g pointerEvents="none">{rects}</g>;
}

export function TileImage({ image }: { image: MapImage }) {
  const w = image.w * CELL;
  const h = image.h * CELL;
  const cx = image.x * CELL + w / 2;
  const cy = image.y * CELL + h / 2;
  // 转 90 / 270 度时图片本身宽高互换，先按转后的外框摆中心，再绕中心旋转。
  const quarter = image.rotation === 90 || image.rotation === 270;
  const iw = quarter ? h : w;
  const ih = quarter ? w : h;
  return (
    <image
      href={assetUrl(image.assetId)}
      x={cx - iw / 2}
      y={cy - ih / 2}
      width={iw}
      height={ih}
      opacity={image.opacity ?? 1}
      preserveAspectRatio="none"
      transform={image.rotation ? `rotate(${image.rotation} ${cx} ${cy})` : undefined}
      pointerEvents="none"
    />
  );
}

/** 同样的地板重复太多会显得假，按坐标散列挑几种板子。 */
const plateVariant = (x: number, y: number) => {
  const h = (x * 73856093) ^ (y * 19349663);
  const v = Math.abs(h) % 11;
  return v === 0 ? "floor-vent" : v === 1 ? "floor-grate" : "floor";
};

export function Terrain({ map }: { map: MapDef }) {
  const cells: React.ReactNode[] = [];
  map.terrain.forEach((row, y) => {
    for (let x = 0; x < map.width; x++) {
      const c = row[x] ?? "_";
      if (c === "_") continue;
      const at = { x: x * CELL, y: y * CELL, width: CELL, height: CELL };
      const key = `${x},${y}`;
      if (c === "~") cells.push(<rect key={key} {...at} fill="url(#tx-rubble)" />);
      else if (c === "#") cells.push(<rect key={key} {...at} fill="url(#tx-crate)" />);
      else if (c === "x") cells.push(<rect key={key} {...at} fill="url(#tx-pit)" />);
      else cells.push(<rect key={key} {...at} fill={`url(#tx-${plateVariant(x, y)})`} />);
    }
  });
  return <g pointerEvents="none">{cells}</g>;
}

/** 演示贴图是平铺的，整张图盖一层中间亮、四周暗的光，看起来更有纵深。 */
export function Lighting({ map }: { map: MapDef }) {
  const cells: React.ReactNode[] = [];
  for (let y = 0; y < map.height; y++)
    for (let x = 0; x < map.width; x++)
      if (!isVoid(map, x, y)) cells.push(<rect key={`${x},${y}`} x={x * CELL} y={y * CELL} width={CELL} height={CELL} />);
  return (
    <g pointerEvents="none">
      <clipPath id="map-shape">{cells}</clipPath>
      <rect clipPath="url(#map-shape)" width={map.width * CELL} height={map.height * CELL} fill="url(#g-light)" />
    </g>
  );
}

/** 有板块贴图时只画半透明标注：格线、困难、阻挡、不可通行。 */
export function TerrainMarks({ map }: { map: MapDef }) {
  const cells: React.ReactNode[] = [];
  map.terrain.forEach((row, y) => {
    for (let x = 0; x < map.width; x++) {
      const c = row[x] ?? "_";
      if (c === "_") continue;
      const cls = { "~": "mark difficult", "#": "mark block", x: "mark pit" }[c] ?? "mark";
      cells.push(<rect key={`${x},${y}`} className={cls} x={x * CELL} y={y * CELL} width={CELL} height={CELL} />);
    }
  });
  return <g pointerEvents="none">{cells}</g>;
}

/** 动画从 at 那一刻（performance.now）起。切换平面和立体后再挂上来的，接着演到哪儿算哪儿，演完的不从头放。 */
function useStart(at: number): CSSProperties {
  const [delay] = useState(() => at - performance.now());
  return { animationDelay: `${delay}ms` };
}

/** 头上冒一件事：底座闪一下，字往上走，几件事一行行往上摞。数字最大；状态是带自己颜色的小牌。 */
function BurstMark({ b, row }: { b: Burst; row: number }) {
  const [cx, y] = [(b.x + b.w / 2) * CELL, row < 0 ? (b.y + b.h) * CELL + BELOW - (row + 1) * LINE : b.y * CELL - 6 - row * LINE];
  const pill = !["hurt", "heal", "down"].includes(b.kind);
  const width = [...b.text].reduce((n, c) => n + (c < "\u0100" ? 11 : 20), 18);
  const late = useStart(b.start + b.delay);
  // 状态扣的血前面带着状态名，名字小一号，不抢数字。
  const gap = b.ail ? b.text.lastIndexOf(" ") : 0;
  return (
    <g className={["burst", b.kind, (b.fx || !b.text) && "faint"].filter(Boolean).join(" ")} pointerEvents="none">
      {(b.kind === "hurt" || b.kind === "heal") && <rect className="burst-flash" x={b.x * CELL + 2} y={b.y * CELL + 2} width={b.w * CELL - 4} height={b.h * CELL - 4} rx={6} style={late} />}
      {b.text && <g className="burst-text" style={late}>
        {pill && <rect x={cx - width / 2} y={y - 14} width={width} height={28} rx={5} style={b.color ? { fill: b.color } : undefined} />}
        <text x={cx} y={y}>
          {gap > 0 && <tspan className="burst-by">{b.text.slice(0, gap)}</tspan>}
          {b.text.slice(gap)}
        </text>
      </g>}
    </g>
  );
}

/** 倒下的：原地一个红叉，下面写名字。 */
function FallenMark({ b: m }: { b: NonNullable<MapViewProps["bursts"]>[number] }) {
  return (
    <g className="fallen-mark" pointerEvents="none" style={useStart(m.start + m.delay)}>
      <line x1={m.x * CELL + 10} y1={m.y * CELL + 10} x2={(m.x + m.w) * CELL - 10} y2={(m.y + m.h) * CELL - 10} />
      <line x1={(m.x + m.w) * CELL - 10} y1={m.y * CELL + 10} x2={m.x * CELL + 10} y2={(m.y + m.h) * CELL - 10} />
      <text x={(m.x + m.w / 2) * CELL} y={(m.y + m.h) * CELL + 12}>
        {m.name}
      </text>
    </g>
  );
}

/** 盖在一块底座上的形状，和立体图里的一样大、一样快（mapFx3d.ts）。at 是从哪一刻起。 */
function StampMark({ on, fx, ail, at, ms = LAND[fx].ms }: { on: NonNullable<Light["box"]>; fx: Landed | Body | Opened; ail?: Ail; at: number; ms?: number }) {
  const { from, to, up = 0 } = LAND[fx];
  const late = useStart(at);
  return (
    <svg className={`map-fx ${fx}`} x={on.x * CELL} y={on.y * CELL} width={on.w * CELL} height={on.h * CELL} viewBox="0 0 64 64" preserveAspectRatio="none" pointerEvents="none">
      <g style={{ ...late, animationDuration: `${ms}ms`, ["--from" as string]: from, ["--to" as string]: to, ["--up" as string]: `${up * 64}px` }}>
        {fx === "ail" ? <AilShape ail={ail!} /> : <FxShape kind={fx} />}
      </g>
    </svg>
  );
}

/** 地形变了的几格：沿着外沿描一圈，一起亮一下。 */
function GroundMark({ b }: { b: Burst }) {
  const { rects, segs } = zoneShape(b.cells!, ZONE_INSET);
  const c = (v: number) => v * CELL;
  return (
    <g className="ground-mark" pointerEvents="none" style={useStart(b.start + b.delay)}>
      <path className="ground-fill" d={rects.map(([x, y, w, h]) => `M${c(x)} ${c(y)}h${c(w)}v${c(h)}h${-c(w)}z`).join("")} />
      <path className="ground-line" d={segs.map(([x1, y1, x2, y2]) => `M${c(x1)} ${c(y1)}L${c(x2)} ${c(y2)}`).join("")} />
    </g>
  );
}

/** 出手：短尾飞过去，刀弧在跟前横着划。 */
function SwingMark({ line: [[x1, y1], [x2, y2]], fx, style }: { line: NonNullable<Light["line"]>; fx: Swing; style: CSSProperties }) {
  const far = Math.hypot(x2 - x1, y2 - y1);
  const bolt = fx === "bolt";
  const { wide } = SWING[fx];
  const long = bolt ? boltLong(far) : SWING.slash.long;
  const turn = (Math.atan2(y2 - y1, x2 - x1) * 180) / Math.PI;
  return (
    <g className={`map-swing ${fx}`} pointerEvents="none" transform={bolt ? `translate(${x1 * CELL} ${y1 * CELL}) rotate(${turn})` : `translate(${x2 * CELL} ${y2 * CELL}) rotate(${turn})`}>
      <g style={{ ...style, ["--go" as string]: `${Math.max(0, far - long) * CELL}px` }}>
        <svg x={bolt ? 0 : (-0.07 - long / 2) * CELL} y={(-wide / 2) * CELL} width={long * CELL} height={wide * CELL} viewBox="0 0 128 64" preserveAspectRatio="none">
          <FxShape kind={fx} />
        </svg>
      </g>
    </g>
  );
}

/** 闪一下：从谁指向谁的一道线，或者框住一件东西。 */
function LightMark({ light: { line, box, ms, at, fx } }: { light: Light }) {
  const style = { ...useStart(at), animationDuration: `${ms}ms` };
  // 有自己形状的是新画面的，旧画面照旧是一道线、一个框：两样都摆上，样式表里各藏一样。
  if (fx)
    return (
      <>
        {fx === "lid" ? <StampMark on={box!} fx={fx} at={at} ms={ms} /> : <SwingMark line={line!} fx={fx} style={style} />}
        <LightMark light={{ key: "", at, ms, line, box }} />
      </>
    );
  if (line) return <line className="map-light" pointerEvents="none" x1={line[0][0] * CELL} y1={line[0][1] * CELL} x2={line[1][0] * CELL} y2={line[1][1] * CELL} style={style} />;
  return box ? <rect className="map-light" pointerEvents="none" x={box.x * CELL + 2} y={box.y * CELL + 2} width={box.w * CELL - 4} height={box.h * CELL - 4} rx={6} style={style} /> : null;
}

/** 边 id 换成格点线段：h:x,y 是格子 (x,y) 的上边，v:x,y 是左边。 */
export function edgeSegment(id: string): [number, number, number, number] | null {
  const m = /^([hv]):(-?\d+),(-?\d+)$/.exec(id);
  if (!m) return null;
  const x = Number(m[2]);
  const y = Number(m[3]);
  return m[1] === "h" ? [x, y, x + 1, y] : [x, y, x, y + 1];
}

/**
 * 放门的起始边连成整扇门（#768）：h 往右、v 往下连 count 条边，和服务器摆门的方向一致。
 * 返回整扇门的线段（格点坐标）；起始边认不出时是 null。
 */
export function doorSpan(start: string, count: number): [number, number, number, number] | null {
  const s = edgeSegment(start);
  if (!s) return null;
  const [x1, y1, x2, y2] = s;
  return [x1, y1, x1 + (x2 - x1) * count, y1 + (y2 - y1) * count];
}

export function Edges({ map, subtle }: { map: MapDef; subtle: boolean }) {
  const shadows: React.ReactNode[] = [];
  const bodies: React.ReactNode[] = [];
  for (const e of map.edges) {
    const s = edgeSegment(e.id);
    if (!s) continue;
    const [x1, y1, x2, y2] = s.map((v) => v * CELL);
    const line = { x1, y1, x2, y2 };
    const horizontal = y1 === y2;
    if (subtle) {
      bodies.push(<line key={e.id} className={`edge-mark ${e.kind}${e.open ? " open" : ""}`} {...line} />);
      continue;
    }
    if (e.kind === "wall") {
      shadows.push(<line key={e.id} className="wall-shadow" x1={x1 + 3} y1={y1 + 4} x2={x2 + 3} y2={y2 + 4} />);
      bodies.push(
        <g key={e.id}>
          <line className="wall-outer" {...line} />
          <line className="wall-body" {...line} />
          <line className="wall-top" {...line} />
        </g>,
      );
    } else if (e.kind === "door") {
      const mx = (x1 + x2) / 2;
      const my = (y1 + y2) / 2;
      // 门框两端的立柱，开门时只剩立柱和一条虚线。
      const post = (px: number, py: number, k: string) => <rect key={k} className="door-post" x={px - 5} y={py - 5} width={10} height={10} rx={2} />;
      bodies.push(
        <g key={e.id} className={e.open ? "door open" : "door"}>
          {!e.open && (
            <>
              <line className="door-outer" {...line} />
              <line className="door-panel" {...line} />
              <line className="door-light" {...line} />
              <line className="door-split" x1={horizontal ? mx : mx - 5} y1={horizontal ? my - 5 : my} x2={horizontal ? mx : mx + 5} y2={horizontal ? my + 5 : my} />
            </>
          )}
          {e.open && <line className="door-open-line" {...line} />}
          {post(x1, y1, "a")}
          {post(x2, y2, "b")}
        </g>,
      );
    } else if (e.kind === "impassable") {
      // 不可通行边只挡移动，画成虚线，和挡视线的实心墙、阻挡边分开。
      shadows.push(<line key={e.id} className="edge-impassable-shadow" x1={x1 + 3} y1={y1 + 4} x2={x2 + 3} y2={y2 + 4} />);
      bodies.push(<line key={e.id} className="edge-impassable" {...line} />);
    } else {
      const t = 8;
      const r = horizontal
        ? { x: Math.min(x1, x2), y: y1 - t / 2, width: Math.abs(x2 - x1), height: t }
        : { x: x1 - t / 2, y: Math.min(y1, y2), width: t, height: Math.abs(y2 - y1) };
      shadows.push(<rect key={e.id} className="wall-shadow-rect" {...r} x={r.x + 3} y={r.y + 4} />);
      bodies.push(<rect key={e.id} className="barrier" {...r} />);
    }
  }
  return (
    <g pointerEvents="none">
      {shadows}
      {bodies}
    </g>
  );
}

/**
 * 门的点击区：沿门画一条透明粗线，比门本身宽，好点中。画在棋子和标记物下面，压在门上的棋子照样先被点到。
 * 有板块贴图、门的标注藏起来时也能点，和 3D 一样。
 * 它和门中间的小牌盖住了通行提示那一层，谁能穿过要由它们自己说。
 */
export function DoorHits({ map }: { map: MapDef }) {
  return (
    <g>
      {map.edges
        .filter((e) => e.kind === "door")
        .map((e) => {
          const s = edgeSegment(e.id);
          if (!s) return null;
          const [x1, y1, x2, y2] = s.map((v) => v * CELL);
          return <line key={e.id} className="door-hit" data-door={e.id} x1={x1} y1={y1} x2={x2} y2={y2} />;
        })}
    </g>
  );
}

/**
 * 关着的门上标锁和剩余生命，和棋子的生命小牌一个样式。点小牌等于点门（带上门边）。
 * 门边常站着棋子，小牌压在棋子上面画，免得被挡住。
 * 开着的门不能攻击、锁也不起作用，不标。
 */
function DoorBadges({ doors, zoom, fine }: { doors: DoorObject[]; zoom: number; fine?: false | ((d: DoorObject) => Fine) }) {
  return (
    <g>
      {doors
        .filter((d) => !d.open && (d.shut || d.health !== null))
        .map((d) => {
          const hp = d.health === null ? null : Math.max(0, d.health - d.damage);
          const h = barFont(zoom) + 2;
          return (
            <g key={d.id} className="door-badge" data-door={d.edgeIds[0]} transform={`translate(${d.cx * CELL} ${d.cy * CELL})`}>
              {d.shut && (
                <>
                  <rect className="door-lock" x={-10} y={-8} width={20} height={16} rx={8} />
                  <LockGlyph x={0} />
                </>
              )}
              {/* 有锁时生命写在锁下面，两样都看得清。 */}
              {hp !== null && (
                <g className="hp-bar">
                  {fine ? <FineBar cx={0} y={d.shut ? 9 : -3} w={34} hp={hp} max={d.health!} fine={fine(d)} zoom={zoom} thing /> : <LifeBar cx={0} y={d.shut ? 7 : -h / 2} w={34} hp={hp} max={d.health!} zoom={zoom} />}
                </g>
              )}
            </g>
          );
        })}
    </g>
  );
}

/** 门打开的那一下：两扇门板从中间往两边缩进立柱，缩完就只剩 Edges 画的虚线。 */
function DoorParting({ edgeId, at, quick }: { edgeId: string; at: number; quick: boolean }) {
  const [delay] = useState(() => at - performance.now());
  const s = edgeSegment(edgeId);
  if (!s) return null;
  const [x1, y1, x2, y2] = s.map((v) => v * CELL);
  const mid = { x2: (x1 + x2) / 2, y2: (y1 + y2) / 2 };
  const late = delay > 0 ? { animationDelay: `${delay}ms` } : undefined;
  return (
    <g className={quick ? "door-parting quick" : "door-parting"} pointerEvents="none">
      <line pathLength={1} x1={x1} y1={y1} {...mid} style={late} />
      <line pathLength={1} x1={x2} y1={y2} {...mid} style={late} />
    </g>
  );
}

/** 对方刚才走的路（虚线，起点留一个空圈）和打的人（实线）：垫在棋子下面，箭头停在底座外沿。 */
function FoeTrailMarks({ trail }: { trail: FoeTrail }) {
  const arrow = (line: FoeTrail["moves"][number], cls: string, key: string) => {
    const path = legs(line);
    const t = path.at(-1);
    return (
      t && (
        <g key={key} className={cls}>
          {path.map((p, i) => (
            <line key={i} x1={p.x1 * CELL} y1={p.y1 * CELL} x2={p.x2 * CELL} y2={p.y2 * CELL} />
          ))}
          <polygon points="0,0 -9,-5 -9,5" transform={`translate(${t.x2 * CELL} ${t.y2 * CELL}) rotate(${(t.angle * 180) / Math.PI})`} />
        </g>
      )
    );
  };
  return (
    <g className={`foe-trail ${trail.seat}`} pointerEvents="none">
      {trail.moves.map((m, i) => (
        <g key={i}>
          <circle cx={m.from[0] * CELL} cy={m.from[1] * CELL} r={m.r * CELL * 0.6} />
          {arrow(m, "walk", "walk")}
        </g>
      ))}
      {trail.shot && arrow(trail.shot, "shot", "shot")}
    </g>
  );
}

/** 从落点连到打得到的人：红线，他脚下一圈。要再用一个特殊行动才够得着的画虚线，每个行动的名字写一次。 */
function StrikeLine({ strike }: { strike: Strike }) {
  const t = trimmed(strike);
  return (
    <g className={strike.by ? "strike by" : "strike"} pointerEvents="none">
      {t && <line x1={t.x1 * CELL} y1={t.y1 * CELL} x2={t.x2 * CELL} y2={t.y2 * CELL} />}
      <circle cx={strike.to[0] * CELL} cy={strike.to[1] * CELL} r={(strike.r + 0.04) * CELL} />
      {strike.named && t && (
        <text x={(t.x1 + (t.x2 - t.x1) * (strike.mid ?? 0.5)) * CELL} y={(t.y1 + (t.y2 - t.y1) * (strike.mid ?? 0.5)) * CELL}>
          {strike.by}
        </text>
      )}
    </g>
  );
}

/** 要走的路：到得了的画实线，停下以后到不了的画虚线。垫在步数、棋子和血条下面。 */
function WalkLine({ walk }: { walk: RouteLook }) {
  const path = (line: [number, number][]) => line.map(([x, y]) => `${x * CELL},${y * CELL}`).join(" ");
  return (
    <>
      <polyline className="move-trail sure" points={path(walk.line)} />
      {walk.rest.length > 1 && <polyline className="move-trail" points={path(walk.rest)} />}
    </>
  );
}

/** 每步花几点，靠着走到的那一格左边。字在屏幕上一样大，图缩小了也认得出。 */
function WalkCosts({ walk, zoom, figures }: { walk: RouteLook; zoom: number; figures: Figure[] }) {
  const u = Math.max(1, 1 / zoom);
  return (
    <g className="walk" pointerEvents="none">
      {walk.costs.map((c, i) => {
        const r = c.why ? 9 : 7.5;
        // 下面一格站着人，他的生命写在这一格的下沿：往上让一点。
        const up = figures.some((f) => f.x !== null && !f.defeated && f.y === Math.floor(c.y) + 1 && f.x <= c.x && c.x < f.x + f.w) ? Math.max(0, r * u + fineRise(zoom) + 1 - CELL / 2) : 0;
        return (
          <g key={i} className={c.why ? "walk-cost more" : "walk-cost"} transform={`translate(${c.x * CELL + 3} ${c.y * CELL - up}) scale(${u}) translate(${r} 0)`}>
            <circle r={r} />
            <text>{c.cost}</text>
            {c.why && (
              <text className="walk-why" x={1 - r} y={r + 7}>
                {c.why}
              </text>
            )}
          </g>
        );
      })}
    </g>
  );
}

/** 短牌要让开的：右边中间的步数，棋子和它头上写的生命。棋子要紧一些。 */
const takenOn = (reach: MapCell[], figures: Figure[], zoom: number): Taken[] => [
  ...reach.filter((c) => c.cost >= 0).map((c) => ({ x: c.x + 0.68, y: c.y + 0.39, w: 0.2, h: 0.22, n: 1 })),
  ...figures.flatMap((f) => (f.x === null || f.y === null || f.defeated ? [] : [{ x: f.x + f.w / 2 - 0.35, y: f.y - fineRise(zoom) / CELL, w: 0.7, h: fineRise(zoom) / CELL, n: 3 }, { x: f.x + 0.1, y: f.y + 0.1, w: f.w - 0.2, h: f.h - 0.2, n: 3 }])),
];

/** 沿途会碰上的事，挂在那一格旁边。 */
function WalkFlags({ walk, zoom, taken, land }: { walk: RouteLook; zoom: number; taken: Taken[]; land: { x: number; w: number } }) {
  const u = Math.max(1, 1 / zoom);
  return (
    <g className="walk" pointerEvents="none">
      {walk.flags.map((f) => {
        const w = textWidth(f.text) + 12;
        const { x, y } = placeFlag(f, (w * u) / CELL, (18 * u) / CELL, taken, land);
        return (
          <g key={`${f.x},${f.y}`} className={f.sure ? "walk-flag sure" : "walk-flag"} transform={`translate(${x * CELL} ${y * CELL}) scale(${u})`}>
            <rect x={-w / 2} y={-9} width={w} height={18} rx={4} />
            <text>{f.text}</text>
          </g>
        );
      })}
    </g>
  );
}
/** 13 号字大约多宽：汉字和全角标点一格，数字和空格半格。 */
const textWidth = (s: string) => [...s].reduce((n, c) => n + (c.charCodeAt(0) > 255 ? 13 : 7), 0);

/**
 * 放门、开门（#768）：能打开的门沿边亮一道；能放门的起始边画一段虚线，指着时整扇门的位置亮出来（纯 CSS 悬停），
 * 点击区是起始边上的透明粗线（data-slot），松手时交给 onDoorSlot。
 */
function DoorPick({ pick }: { pick: NonNullable<MapViewProps["doorPick"]> }) {
  const line = (s: [number, number, number, number] | null) => s && { x1: s[0] * CELL, y1: s[1] * CELL, x2: s[2] * CELL, y2: s[3] * CELL };
  return (
    <g className="door-pick">
      {pick.glow.map((id) => {
        const l = line(edgeSegment(id));
        return l && <line key={id} className="door-glow" pointerEvents="none" {...l} />;
      })}
      {pick.slots.map((id) => {
        const l = line(edgeSegment(id));
        const whole = line(doorSpan(id, pick.span));
        return (
          l &&
          whole && (
            <g key={id} className="door-slot" data-slot={id}>
              <line className="door-slot-preview" pointerEvents="none" {...whole} />
              <line className="door-slot-mark" pointerEvents="none" {...l} />
              <line className="door-slot-hit" {...l} />
            </g>
          )
        );
      })}
    </g>
  );
}

/** 小锁：锁梁加锁身，中心在 (x, 0)。 */
function LockGlyph({ x }: { x: number }) {
  return (
    <g className="lock-glyph" transform={`translate(${x} 0)`}>
      <path d="M-2.6 -0.5v-2.2a2.6 2.6 0 0 1 5.2 0v2.2" />
      <rect x={-4} y={-0.8} width={8} height={6.3} rx={1.3} />
    </g>
  );
}

/** 部署区轮廓往格子里缩多少（格子单位），免得和墙、格线叠在一起。 */
export const ZONE_INSET = 0.06;

/**
 * 一个部署区的形状（格子单位）：同区相邻的格连成一块。rects 是填充块，和同区相邻的一边不缩，
 * 块之间不留缝；segs 是外轮廓线段，凸角往里收、凹角往外伸，首尾正好接上。
 */
export function zoneShape(cells: [number, number][], inset: number) {
  const has = new Set(cells.map(([x, y]) => `${x},${y}`));
  const at = (x: number, y: number) => has.has(`${x},${y}`);
  const rects: [number, number, number, number][] = [];
  const segs: [number, number, number, number][] = [];
  // 四条边按顺时针：外法线 n，沿边方向 t，起点相对格子左上角的位置 p。
  const sides = [
    { n: [0, -1], t: [1, 0], p: [0, 0] },
    { n: [1, 0], t: [0, 1], p: [1, 0] },
    { n: [0, 1], t: [-1, 0], p: [1, 1] },
    { n: [-1, 0], t: [0, -1], p: [0, 1] },
  ];
  for (const [x, y] of cells) {
    const l = at(x - 1, y) ? 0 : inset;
    const r = at(x + 1, y) ? 0 : inset;
    const u = at(x, y - 1) ? 0 : inset;
    const d = at(x, y + 1) ? 0 : inset;
    rects.push([x + l, y + u, 1 - l - r, 1 - u - d]);
    for (const { n: [nx, ny], t: [tx, ty], p: [px, py] } of sides) {
      if (at(x + nx, y + ny)) continue;
      // 起点：前一格不在区里是凸角，往里收；前一格在、它外侧那格也在是凹角，往外伸；否则直线接上。
      const s = !at(x - tx, y - ty) ? inset : at(x - tx + nx, y - ty + ny) ? -inset : 0;
      const e = !at(x + tx, y + ty) ? -inset : at(x + tx + nx, y + ty + ny) ? inset : 0;
      const bx = x + px - nx * inset;
      const by = y + py - ny * inset;
      segs.push([bx + tx * s, by + ty * s, bx + tx * (1 + e), by + ty * (1 + e)]);
    }
  }
  return { rects, segs };
}

/**
 * 按单位的地形例外画一圈虚线框，困难地形画实线。框里透明地铺一层接住悬停，好显示说明；
 * 点击照样按坐标落到格子上（地图的点击按鼠标位置算格，不看点中了哪个元素）。
 * tags：标着可走的格子时，多花几点写在每一格上，角上的短字先收起。
 */
export function CellHints({ hints, tags }: { hints: MapHint[]; tags: boolean }) {
  const c = (v: number) => v * CELL;
  return (
    <g className="map-hints">
      {hints.map((h) => {
        if (!h.cells?.length) return null;
        const { rects, segs } = zoneShape(h.cells, ZONE_INSET * 2);
        return (
          <g key={h.key} className={h.tag ? "map-hint rough" : "map-hint"}>
            <title>{h.text}</title>
            <path className="hint-fill" d={rects.map(([x, y, w, hh]) => `M${c(x)} ${c(y)}h${c(w)}v${c(hh)}h${-c(w)}z`).join("")} />
            <path className="hint-line" d={segs.map(([x1, y1, x2, y2]) => `M${c(x1)} ${c(y1)}L${c(x2)} ${c(y2)}`).join("")} />
            {h.tag && tags && (
              <text className="hint-tag" x={c(regionLabelAt(h.cells)[0]) + 5} y={c(regionLabelAt(h.cells)[1]) + 14}>
                {h.tag}
              </text>
            )}
          </g>
        );
      })}
    </g>
  );
}

/** 有通行例外的墙、门、阻挡边：沿边画一条虚线，悬停看谁能穿过。画在门的点击区下面，不挡开门；门上的说明跟着门的名字一起写（见 MapTip）。 */
function EdgeHints({ hints }: { hints: MapHint[] }) {
  return (
    <g className="map-hints">
      {hints.map((h) => {
        const s = h.edgeId ? edgeSegment(h.edgeId) : null;
        if (!s) return null;
        const [x1, y1, x2, y2] = s.map((v) => v * CELL);
        return (
          <g key={h.key} className="map-hint edge">
            <title>{h.text}</title>
            <line className="hint-hit" x1={x1} y1={y1} x2={x2} y2={y2} />
            <line className="hint-line" x1={x1} y1={y1} x2={x2} y2={y2} />
          </g>
        );
      })}
    </g>
  );
}

function DeployZones({ zones }: { zones: { seat: Seat; cells: [number, number][] }[] }) {
  return (
    <g className="deploy-zones">
      {zones.map((z, i) => {
        const { rects, segs } = zoneShape(z.cells, ZONE_INSET);
        const c = (v: number) => v * CELL;
        return (
          <g key={i} className={`deploy-zone ${z.seat}`}>
            <path className="dz-fill" d={rects.map(([x, y, w, h]) => `M${c(x)} ${c(y)}h${c(w)}v${c(h)}h${-c(w)}z`).join("")} />
            <path className="dz-line" d={segs.map(([x1, y1, x2, y2]) => `M${c(x1)} ${c(y1)}L${c(x2)} ${c(y2)}`).join("")} />
          </g>
        );
      })}
    </g>
  );
}

/** labelAt：名字写在哪一格，桌面按棋子和标记的位置挑好；没给就用 regionLabelAt 的默认格。 */
export type MapRegion = { id: string; name: string; cells: [number, number][]; labelAt?: [number, number] };

/**
 * 区域名字写在哪一格，名字压在这格的轮廓上沿，往右写。2D、3D 共用。
 * 默认最上一行最左那格。给了 taken（放着标记、站着棋子的格）和 figures（站着棋子的格），键为“x,y”，
 * 就从上到下、从左到右挑一处名字盖到的几格都空着的，免得字压住棋子的血条和头像。
 * 3D 默认从南边斜看，下一行棋子的血条浮起来正好落在这行上沿，所以先找下一行同几列也没棋子的；
 * 找不到再只看这一行；还找不到就写在默认格。
 */
export function regionLabelAt(cells: [number, number][], name?: string, taken?: Set<string>, figures?: Set<string>) {
  const first = cells.reduce((a, c) => (c[1] < a[1] || (c[1] === a[1] && c[0] < a[0]) ? c : a));
  if (!name || !taken?.size) return first;
  // 名字大约占几格宽：2D 字号 11px，汉字一字一个字号宽，字母数字算一半多点；前面还空了几像素。3D 的字按屏幕大小画，照这个估。
  const width = [...name].reduce((w, ch) => w + (ch.charCodeAt(0) > 255 ? 11 : 6.5), 0) + 6;
  const span = Math.max(1, Math.ceil(width / CELL));
  const row = (x: number, y: number) => Array.from({ length: span }, (_, i) => `${x + i},${y}`);
  const sorted = [...cells].sort((a, b) => a[1] - b[1] || a[0] - b[0]);
  const free = ([x, y]: [number, number]) => row(x, y).every((k) => !taken.has(k));
  const clear = ([x, y]: [number, number]) => free([x, y]) && row(x, y + 1).every((k) => !figures?.has(k));
  return sorted.find(clear) ?? sorted.find(free) ?? first;
}

/** 区域轮廓往格子里缩得比部署区多，两种框挨着、重叠时也分得开。 */
const REGION_INSET = ZONE_INSET * 3;

/**
 * 场景区域（#1089）：米白点线圈出范围，不铺底色，和阵营色实线的部署区、青色的可落格、淡紫虚线的提示分开。
 * 轮廓画在棋子下面；名字（names）另画一层在棋子上面，压在轮廓上沿。都不接点击，点格子照常落到地图上。
 */
function Regions({ regions, names }: { regions: MapRegion[]; names?: boolean }) {
  const c = (v: number) => v * CELL;
  return (
    <g className="map-regions">
      {regions.map((r) => {
        if (!r.cells.length) return null;
        if (names) {
          const [lx, ly] = r.labelAt ?? regionLabelAt(r.cells);
          return (
            <text key={r.id} className="region-name" x={c(lx + REGION_INSET) + 3} y={c(ly + REGION_INSET) + 4}>
              {r.name}
            </text>
          );
        }
        const { segs } = zoneShape(r.cells, REGION_INSET);
        return <path key={r.id} className="region-line" d={segs.map(([x1, y1, x2, y2]) => `M${c(x1)} ${c(y1)}L${c(x2)} ${c(y2)}`).join("")} />;
      })}
    </g>
  );
}

/** children 夹在格子和字中间：要走的路线不压住步数。 */
export function Reach({ cells, children }: { cells: MapCell[]; children?: React.ReactNode }) {
  return (
    <g pointerEvents="none">
      {/* 点一下就生效的格子画得比移动范围醒目：在偏蓝的地块上浅色框几乎看不见。 */}
      {cells.map((c) => (
        <rect key={`${c.x},${c.y}`} className={c.strain ? "reach pick far" : c.pick ? "reach pick" : c.canEnd ? (c.faint ? "reach faint" : "reach") : "reach pass"} x={c.x * CELL + 3} y={c.y * CELL + 3} width={CELL - 6} height={CELL - 6} rx={7} />
      ))}
      {children}
      {cells.map((c) => (
        <g key={`${c.x},${c.y}`}>
          {/* 格子下沿是下一格那枚棋子写生命的地方：步数摆在右边中间，不和“12/12”连成一串。左上角写了两行的才让到下面。 */}
          {c.cost >= 0 && (
            <text className="reach-cost" x={(c.x + 1) * CELL - 7} y={extraTags(c).length > 1 ? (c.y + 1) * CELL - 7 : (c.y + 0.5) * CELL + 5}>
              {c.cost}
            </text>
          )}
          {extraTags(c).map((t, i) => (
            <text key={t} className="reach-extra" x={c.x * CELL + 6} y={c.y * CELL + 15 + i * 12}>
              {t}
            </text>
          ))}
        </g>
      ))}
    </g>
  );
}

// ---------- 棋子和标记物 ----------

/** 生命条的填充色：满血绿、一半黄、见底红，中间按比例连续过渡。2D、3D 共用；换皮时 3D 传页面变量里的三档，2D 由样式表接手（.hp-fill）。 */
const HP_STOPS = [
  [0xe0, 0x57, 0x4f],
  [0xe8, 0xb1, 0x4a],
  [0x5f, 0xc9, 0x8b],
];
export function hpBarColor(ratio: number, stops: number[][] = HP_STOPS) {
  const t = Math.max(0, Math.min(1, ratio)) * 2;
  const i = Math.min(1, Math.floor(t));
  const [a, b] = [stops[i], stops[i + 1]];
  return `rgb(${a.map((v, j) => Math.round(v + (b[j] - v) * (t - i))).join(",")})`;
}

/**
 * 同一格上叠着的 1×1 棋子（开放落点允许叠放）：缩小后在格子里散开，每个都看得见、点得到。
 * 返回要挪的棋子相对格子中心的偏移和缩放（格子单位），没叠的不在表里。2D、3D 共用。
 */
export function stackLayout(figures: Figure[]) {
  const cells = new Map<string, Figure[]>();
  for (const f of figures) {
    if (f.x === null || f.y === null || f.defeated || f.w !== 1 || f.h !== 1) continue;
    const key = `${f.x},${f.y}`;
    cells.set(key, [...(cells.get(key) ?? []), f]);
  }
  const out = new Map<string, { dx: number; dy: number; s: number }>();
  for (const group of cells.values()) {
    if (group.length === 2) {
      // 两个沿对角线错开，比左右并排留得大一点。
      out.set(group[0].id, { dx: -0.2, dy: -0.2, s: 0.6 });
      out.set(group[1].id, { dx: 0.2, dy: 0.2, s: 0.6 });
    } else if (group.length > 2) {
      const n = Math.ceil(Math.sqrt(group.length));
      group.forEach((f, i) => out.set(f.id, { dx: ((i % n) + 0.5) / n - 0.5, dy: (Math.floor(i / n) + 0.5) / n - 0.5, s: 1.1 / n }));
    }
  }
  return out;
}

/**
 * 和棋子同格的标记物缩小挪到格角、压在棋子上面画（top），棋子和标记物都看得见、点得到——攻击时它们是两个目标。
 * 被棋子带着的标记挂在棋子底边正中（held 记携带者阵营，2D 画一圈阵营色），和掉在同格地上的（格角）分得开。
 * 没有棋子、几个标记物叠在同一格时像棋子一样散开。返回相对格子中心的偏移和缩放（格子单位）。2D、3D 共用。
 */
export function tokenLayout(tokens: Token[], figures: Figure[]) {
  const taken = new Set<string>();
  for (const f of figures) {
    if (f.x === null || f.y === null || f.defeated) continue;
    for (let i = 0; i < f.w; i++) for (let j = 0; j < f.h; j++) taken.add(`${f.x + i},${f.y + j}`);
  }
  const cells = new Map<string, Token[]>();
  const held = new Map<string, Token[]>();
  for (const t of tokens) {
    if (t.carrierFigureId) held.set(t.carrierFigureId, [...(held.get(t.carrierFigureId) ?? []), t]);
    else cells.set(`${t.x},${t.y}`, [...(cells.get(`${t.x},${t.y}`) ?? []), t]);
  }
  // 先占右下角：右上是棋子编号、左上是状态点，头顶是生命条。
  const corners = [
    [0.33, 0.3],
    [-0.33, 0.3],
    [-0.33, -0.3],
    [0.33, -0.3],
  ];
  const out = new Map<string, { dx: number; dy: number; s: number; top: boolean; held?: string }>();
  for (const [figureId, list] of held) {
    const owner = figures.find((f) => f.id === figureId)?.owner ?? "neutral";
    list.forEach((t, i) => out.set(t.id, { dx: (i - (list.length - 1) / 2) * 0.34, dy: 0.36, s: 0.5, top: true, held: owner }));
  }
  for (const [key, list] of cells) {
    if (taken.has(key)) list.forEach((t, i) => out.set(t.id, { dx: corners[i % 4][0], dy: corners[i % 4][1], s: 0.5, top: true }));
    else if (list.length === 2) {
      // 标记本身只占格子的六成，两枚沿对角错开不用缩很多。
      list.forEach((t, i) => out.set(t.id, { dx: i ? 0.22 : -0.22, dy: i ? 0.22 : -0.22, s: 0.75, top: false }));
    } else if (list.length > 2) {
      const n = Math.ceil(Math.sqrt(list.length));
      list.forEach((t, i) => out.set(t.id, { dx: ((i % n) + 0.5) / n - 0.5, dy: (Math.floor(i / n) + 0.5) / n - 0.5, s: 1.5 / n, top: false }));
    }
  }
  return out;
}

/**
 * 3D 里和棋子同格的标记怎么摆。dx、dy 是 tokenLayout 给的格角偏移，turn 是镜头绕竖轴转过的角度，cellPx 是一格在屏幕上的宽。
 * 偏移跟着镜头转：转到哪边都落在屏幕上的同一个角，不会躲到棋子的编号和生命条后面。
 * 大小按格子算，留出棋子中间能点；镜头拉远时不小于 14 像素，图标还认得出。
 */
export function cornerMark(dx: number, dy: number, turn: number, cellPx: number) {
  const [cos, sin] = [Math.cos(turn), Math.sin(turn)];
  return { x: dx * cos + dy * sin, z: dy * cos - dx * sin, px: Math.max(14, cellPx * 0.44) };
}

/** 贴图上的一点（u、v 从 0 到 1）在不在尖角朝上、顶满贴图的六边形里。四个角是透明的，点在那里不算点中标记。 */
export function inHexagon(u: number, v: number) {
  const [x, y] = [Math.abs(u - 0.5), Math.abs(v - 0.5)];
  return x <= Math.sqrt(3) / 4 && y <= 0.5 - x / Math.sqrt(3);
}

/** 正八角形的顶点，平边朝上下。 */
function octagon(cx: number, cy: number, radius: number): string {
  return Array.from({ length: 8 }, (_, i) => {
    const a = Math.PI / 8 + (i * Math.PI) / 4;
    return `${(cx + radius * Math.cos(a)).toFixed(1)},${(cy + radius * Math.sin(a)).toFixed(1)}`;
  }).join(" ");
}

function FigureMark(p: {
  figure: Figure;
  /** 指挥舱：编号写在血条左边（FineBar），这里不画；状态让到右上角。lone 是一组就它一枚，没有编号。 */
  fine?: "lone" | "tagged" | false;
  unit: UnitDef | undefined;
  conditions: Map<string, ConditionDef>;
  activated: boolean;
  selected: boolean;
  inRange?: boolean;
  faded: boolean;
  /** 同格叠放时的偏移和缩放（见 stackLayout）。 */
  place?: { dx: number; dy: number; s: number };
}) {
  const f = p.figure;
  const w = f.w * CELL;
  const h = f.h * CELL;
  const cx = f.x! * CELL + w / 2;
  const cy = f.y! * CELL + h / 2;
  const round = f.w === 1 && f.h === 1;
  const r = Math.min(w, h) / 2 - 7;
  const cls = ["figure", f.owner, p.activated && "activated", p.selected && "selected", p.faded && "faded", f.flags.wounded && "wounded", f.flags.incapacitated && "incapacitated"]
    .filter(Boolean)
    .join(" ");
  const art = p.unit?.image;
  // 单格棋子：p1（战役的指挥官方）底座是八角形、p2 是圆形，只看形状也分得出两边；颜色另由阵营色区分。
  const base = round
    ? f.owner === "p1"
      ? { el: "polygon" as const, attrs: { points: octagon(cx, cy, r * 1.06) } }
      : { el: "circle" as const, attrs: { cx, cy, r } }
    : { el: "rect" as const, attrs: { x: cx - w / 2 + 6, y: cy - h / 2 + 6, width: w - 12, height: h - 12, rx: 4 } };
  const Base = (extra: React.SVGProps<SVGCircleElement & SVGRectElement & SVGPolygonElement>) =>
    base.el === "circle" ? <circle {...base.attrs} {...extra} /> : base.el === "polygon" ? <polygon {...base.attrs} {...extra} /> : <rect {...base.attrs} {...extra} />;
  const pl = p.place;
  const transform = pl ? `translate(${cx + pl.dx * CELL} ${cy + pl.dy * CELL}) scale(${pl.s}) translate(${-cx} ${-cy})` : undefined;
  return (
    <g className={cls} data-figure={f.id} transform={transform}>
      <ellipse className="figure-shadow" cx={cx + 2} cy={cy + 5} rx={round ? r + 2 : w / 2 - 4} ry={round ? r : h / 2 - 6} />
      {p.selected && round && <circle className="select-ring" cx={cx} cy={cy} r={r + 8} />}
      {p.inRange && <rect className="range-ring" x={cx - w / 2 + 2} y={cy - h / 2 + 2} width={w - 4} height={h - 4} rx={round ? w / 2 : 10} pathLength={4} />}
      <Base className="figure-base" fill={`url(#g-base-${f.owner})`} />
      {art ? (
        <image
          href={assetUrl(art)}
          x={cx - r + 2}
          y={cy - r + 2}
          width={2 * r - 4}
          height={2 * r - 4}
          clipPath="url(#clip-disc)"
          preserveAspectRatio="xMidYMid slice"
        />
      ) : (
        <text className="figure-glyph" x={cx} y={cy + r * 0.34} fontSize={r * 0.95}>
          {p.unit ? zhName(p.unit).slice(0, 1) : "?"}
        </text>
      )}
      <Base className="figure-rim" fill="none" />
      {bodiesOf(f, p.conditions).map((k) => (
        <svg key={k} className="body-mark" x={cx - w / 2} y={cy - h / 2} width={w} height={h} viewBox="0 0 64 64" preserveAspectRatio="none">
          <FxShape kind={k} />
        </svg>
      ))}
      {p.fine ? (
        <path className="foot-arc" d={footArc(cx, cy + (round ? 0 : h / 2 - w / 2), round ? r + 3 : w / 2 - 3)} />
      ) : (
        <g className="figure-no">
          <circle cx={cx + r * 0.78} cy={cy - r * 0.78} r={7.5} />
          <text x={cx + r * 0.78} y={cy - r * 0.78 + 3.2}>
            {figureNo(f)}
          </text>
        </g>
      )}
      {/* 负伤的英雄：左下角一个“伤”字，写在底座的缺口上；旧画面没有缺口，外圈换成断开的虚线。 */}
      {f.flags.wounded && (
        <g className="wound-tag">
          <rect x={cx - r * 0.95 - 7} y={cy + r * 0.62 - 7} width={14} height={14} rx={2} />
          <text x={cx - r * 0.95} y={cy + r * 0.62 + 3.6}>
            伤
          </text>
        </g>
      )}
      {/* 身上的状态：左上角（有编号牌的在右上角）一排小方块，状态色底、状态名的第一个字，悬停看全名。 */}
      {f.conditions.map((c, i) => {
        const def = p.conditions.get(c);
        const x = p.fine === "tagged" ? cx + r * 0.95 - i * 13 : cx - r * 0.95 + i * 13;
        const y = cy - r * 0.95;
        return (
          <g key={c} className="cond-chip">
            <title>{def ? zhName(def) : c}</title>
            <rect x={x - 6.5} y={y - 6.5} width={13} height={13} rx={2} fill={def?.color ?? "#999"} />
            <text x={x} y={y + 3.4}>
              {def ? zhName(def).slice(0, 1) : "?"}
            </text>
          </g>
        );
      })}
      {/* 身上的标记（#276）：右下角一个菱形写总枚数，和左下角的“伤”对称；悬停看每种的名字和数量。 */}
      {f.markers?.length ? (
        <g className="marker-chip">
          <title>{markersText(f.markers)}</title>
          <rect x={cx + r * 0.95 - 6} y={cy + r * 0.62 - 6} width={12} height={12} transform={`rotate(45 ${cx + r * 0.95} ${cy + r * 0.62})`} />
          <text x={cx + r * 0.95} y={cy + r * 0.62 + 3.2}>
            {markerTotal(f.markers)}
          </text>
        </g>
      ) : null}
    </g>
  );
}

/** 底座正前方（图的下面）那一小段弧。 */
const footArc = (cx: number, cy: number, r: number) => `M${cx - r * 0.64} ${cy + r * 0.77}A${r} ${r} 0 0 0 ${cx + r * 0.64} ${cy + r * 0.77}`;

/**
 * 头顶生命条：横条按剩余生命 / 上限填充，条上写“5/10”。
 * 单独一层画在所有棋子和标记物上面，不会被相邻格的棋子压住；不接点击（.hp-bars），点它等于点下面的棋子。
 * 同格叠放时跟棋子用同一个偏移和缩放。
 */
/** 一条生命：按剩余比例填色，中间写“3/7”。棋子、标记物、门用同一种，一眼认得出是生命。cx 是中线，y 是上沿。 */
function LifeBar({ cx, y, w, hp, max, zoom }: { cx: number; y: number; w: number; hp: number; max: number; zoom: number }) {
  const font = barFont(zoom);
  const h = font + 2;
  const ratio = max > 0 ? hp / max : 1;
  return (
    <>
      <rect className="hp-bar-track" x={cx - w / 2} y={y} width={w} height={h} rx={3} />
      {hp > 0 && <rect className={ratio < 0.5 ? "hp-fill low" : "hp-fill"} style={{ ["--mix" as string]: `${Math.round((ratio * 2 - (ratio < 0.5 ? 0 : 1)) * 100)}%` }} x={cx - w / 2 + 1.5} y={y + 1.5} width={(w - 3) * ratio} height={h - 3} rx={2} fill={hpBarColor(ratio)} />}
      <text x={cx} y={y + h / 2 + font * 0.36} fontSize={font}>
        {hp}/{max}
      </text>
    </>
  );
}

/** 指挥舱的血条：细细一条，一点一格，数得出剩几点。hot 时上面写“3/7”；cool 时字也在，指到了才亮（[data-over]）。thing 是门和物件。 */
type Fine = "hot" | "cool";
function FineBar({ cx, y, w: all, hp, max, fine, thing, zoom, no, seat }: { cx: number; y: number; w: number; hp: number; max: number; fine: Fine; thing?: boolean; zoom: number; /** 一组好几枚的：血条左边一块阵营色小牌写编号，和立体图头顶那块一个样。 */ no?: string; seat?: string }) {
  const each = Math.ceil(max / 16);
  const n = Math.ceil(max / each);
  const size = fineFont(zoom);
  const tag = no ? tagWidth(no, zoom) : 0;
  const w = all - tag;
  const left = cx - all / 2 + tag;
  const step = (w - 2) / n;
  const ratio = hp / max;
  return (
    <g className={["fine-bar", fine, thing && "thing"].filter(Boolean).join(" ")}>
      {no && (
        <g className={`figure-tag ${seat}`}>
          <rect x={left - tag} y={y + 3 - tagHeight(zoom) / 2} width={tag - 1} height={tagHeight(zoom)} rx={3} />
          <text x={left - (tag + 1) / 2} y={y + 3 + tagHeight(zoom) * 0.3} fontSize={tagHeight(zoom) - 3}>
            {no}
          </text>
        </g>
      )}
      <rect className="hp-bar-track" x={left} y={y} width={w} height={6} rx={1.5} />
      <g className={ratio < 0.5 ? "hp-fill low" : "hp-fill"} style={{ ["--mix" as string]: `${Math.round((ratio * 2 - (ratio < 0.5 ? 0 : 1)) * 100)}%` }}>
        {Array.from({ length: n }, (_, i) => {
          const full = Math.min(1, Math.max(0, hp / each - i));
          return full > 0 && <rect key={i} x={left + 1.5 + i * step} y={y + 1.5} width={(step - 1) * full} height={3} />;
        })}
      </g>
      <text className="fine-hp" x={Math.max(left + w / 2, tag && left + `${hp}/${max}`.length * size * 0.26)} y={y - 3 + fineDrop(zoom)} fontSize={size}>
        {hp}/{max}
      </text>
    </g>
  );
}

/** 剩几点、编号：地图缩得再小，屏幕上也不小于 12 像素。 */
const fineFont = (zoom: number) => Math.max(13, 12 / zoom);
/** 字放大了就往下贴着血条，不往上压住那一格的步数。 */
const fineDrop = (zoom: number) => Math.min(4, (fineFont(zoom) - 13) * 0.6);
/** 棋子头上写的“3/7”伸进上一格多高。 */
const fineRise = (zoom: number) => 7 - fineDrop(zoom) + fineFont(zoom) * 0.72;
const tagHeight = (zoom: number) => Math.max(11, 12 / zoom) + 3;
const tagWidth = (no: string, zoom: number) => tagHeight(zoom) + 1 + (no.length - 1) * 6;

// 地图缩得小时字跟着放大一点（屏幕上不小于约 8 像素，最多放到 12），条宽不变，不压到隔壁格的血条。
const barFont = (zoom: number) => Math.min(12, Math.max(8, 8 / zoom));

/** 标记物的生命条，贴在标记下沿，画在最上面一层。和棋子同格时标记缩在格角，条不跟着缩，摆在小图标靠格子中间的一侧。 */
function TokenLife({ token, fine, faded, zoom, place }: { token: Token; fine?: Fine | false; faded: boolean; zoom: number; place?: { dx: number; dy: number; s: number; top: boolean } }) {
  const font = barFont(zoom);
  const x = (token.x + 0.5 + (place?.dx ?? 0)) * CELL;
  const y = (token.y + 0.5 + (place?.dy ?? 0)) * CELL;
  const r = 15 * (place?.s ?? 1);
  const w = place ? 30 : 34;
  const beside = place?.top ? (r + 1 + w / 2) * (place.dx < 0 ? 1 : -1) : 0;
  return (
    <g className={faded ? "hp-bar faded" : "hp-bar"} data-life={token.id}>
      {fine ? (
        <FineBar cx={x + beside} y={beside ? y - 3 : Math.min(y + r + 3, (token.y + 1) * CELL - 7)} w={w} hp={Math.max(0, token.health! - (token.damage ?? 0))} max={token.health!} fine={fine} zoom={zoom} thing />
      ) : (
        <LifeBar
          cx={x + beside}
          y={beside ? y - font / 2 - 1 : Math.min(y + r + 6, (token.y + 1) * CELL - font - 3)}
          w={w}
          hp={Math.max(0, token.health! - (token.damage ?? 0))}
          max={token.health!}
          zoom={zoom}
        />
      )}
    </g>
  );
}

function HpBar(p: { figure: Figure; health: number; fine?: Fine | false; no?: string; place?: { dx: number; dy: number; s: number }; faded: boolean; zoom: number }) {
  const { figure: f, health, place, faded } = p;
  const w = f.w * CELL;
  const cx = f.x! * CELL + w / 2;
  const cy = (f.y! + f.h / 2) * CELL;
  // 底边压在本格顶部的空白里，往上伸进上一格底部的空白，不挡编号和状态点。
  const y = f.y! * CELL - barFont(p.zoom);
  const transform = place ? `translate(${cx + place.dx * CELL} ${cy + place.dy * CELL}) scale(${place.s}) translate(${-cx} ${-cy})` : undefined;
  return (
    <g className={faded ? "hp-bar faded" : "hp-bar"} data-hp={f.id} transform={transform}>
      {p.fine ? (
        <FineBar cx={cx} y={f.y! * CELL - 4} w={Math.min(w - (p.no ? 4 : 8), 60)} hp={Math.max(0, health - f.damage)} max={health} fine={p.fine} zoom={p.zoom} no={p.no} seat={f.owner} />
      ) : (
        <LifeBar cx={cx} y={y} w={Math.min(w - 8, 60)} hp={Math.max(0, health - f.damage)} max={health} zoom={p.zoom} />
      )}
    </g>
  );
}

export function TokenMark(p: { token: Token; def: TokenDef | undefined; faded: boolean; moving: boolean; /** 现在打得到，和敌人一样描一圈。 */ inRange?: boolean; place?: { dx: number; dy: number; s: number; held?: string } }) {
  const { token, def, faded, place } = p;
  const cx = (token.x + 0.5) * CELL;
  const cy = (token.y + 0.5) * CELL;
  const r = 15;
  const hexOf = (rad: number) =>
    Array.from({ length: 6 }, (_, i) => {
      const a = (Math.PI / 3) * i + Math.PI / 6;
      return `${cx + rad * Math.cos(a)},${cy + rad * Math.sin(a)}`;
    }).join(" ");
  const hex = hexOf(r);
  const look = tokenLook(token, def);
  // 翻开、没配图的标记按用途画通用图标（见 tokenIcons），认不出的照旧写首字。
  const icon = look.known && !look.image && token.faceUp ? tokenIconKind(def) : null;
  // 标签没被玩家改过（还是定义里的原名）时，按中文名显示。
  const label = tokenName({ ...token, faceUp: true }, def);
  const transform = place ? `translate(${cx + place.dx * CELL} ${cy + place.dy * CELL}) scale(${place.s}) translate(${-cx} ${-cy})` : undefined;
  return (
    <g
      className={`token${faded ? " faded" : ""}${look.dim ? " back" : ""}${token.incapacitated ? " incapacitated" : ""}${p.moving ? " moving" : ""}${place?.held ? ` held ${place.held}` : ""}`}
      data-token={token.id}
      style={{ ["--tok" as string]: look.color }}
      transform={transform}
    >
      <polygon className="token-shadow" points={hex} transform="translate(2 4)" />
      {place?.held && <polygon className="token-held" points={hexOf(r + 7)} />}
      <polygon className="token-base" points={hex} />
      {p.moving && <polygon className="token-ring" points={hexOf(r + 5)} />}
      {p.inRange && <circle className="range-ring" cx={cx} cy={cy} r={r + 7} pathLength={4} />}
      {look.image ? (
        <image href={assetUrl(look.image)} x={cx - 11} y={cy - 11} width={22} height={22} clipPath="url(#clip-disc)" />
      ) : icon ? (
        <path className="token-icon" d={TOKEN_ICONS[icon]} transform={`translate(${cx - 8.5} ${cy - 8.5}) scale(${17 / 24})`} stroke={iconInk(look.color)} />
      ) : (
        <text x={cx} y={cy + 4.5}>
          {look.known ? label.slice(0, 1) : "?"}
        </text>
      )}
      {/* 身上的标记（#421）：右上角菱形写总枚数（底下中间是生命），悬停看每种的名字和数量。 */}
      {token.markers?.length ? (
        <g className="marker-chip">
          <title>{markersText(token.markers)}</title>
          <rect x={cx + r * 0.95 - 6} y={cy - r * 0.62 - 6} width={12} height={12} transform={`rotate(45 ${cx + r * 0.95} ${cy - r * 0.62})`} />
          <text x={cx + r * 0.95} y={cy - r * 0.62 + 3.2}>
            {markerTotal(token.markers)}
          </text>
        </g>
      ) : null}
    </g>
  );
}
