import type { CardDef, ScenarioDef, Seat, TableView, UnitDef } from "../api/types";
import { otherSeat } from "../api/types";

/** 遭遇战标准开场的组军期：双方各自组军、各自确认，都确认后服务器一起公开并开始部署。 */
export type RosterStage = {
  /** 已经确认阵容的座位。 */
  ready: Seat[];
  /** 双方都确认过：阵容公开过了，部署被撤销才退回这里，只能重新部署。 */
  opened: boolean;
  /** 本席还没确认，能改自己的部署组和牌。 */
  editing: boolean;
};

/** 这个场景能不能走标准开场：有任务牌堆，或者双方的部署区都画了。都没有的服务器只开自由桌面。 */
export const standardOpening = (s: ScenarioDef) =>
  Boolean(s.skirmishMissionDecks) || (s.zones?.length === 2 && (["p1", "p2"] as Seat[]).every((seat) => s.zones!.some((z) => z.seat === seat && z.cells.length > 0)));

/** 不在组军期（自由桌面、已经开打、战役）返回 null。 */
export function rosterStage(view: TableView): RosterStage | null {
  const ready = view.skirmishReadySeats;
  if (!ready) return null;
  const opened = ready.length === 2;
  return { ready, opened, editing: view.you !== null && !opened && !ready.includes(view.you) };
}

/**
 * 这一席的阵容现在扣着：组军期服务器不发对方的部署组，牌区也都报 0 张。照着画会像对方什么都没选，要另画一叠扣着的牌。
 * 空座位没有阵容可扣。
 */
export const sealedArmy = (view: TableView, seat: Seat) =>
  Boolean(view.skirmishReadySeats) && view.you !== seat && view.seats[seat].playerId !== null && !view.groups.some((g) => g.owner === seat);

/** 遭遇战正面摆在场上的升级牌（#989）。 */
export const upgradesOf = (view: TableView, seat: Seat, cards: Map<string, CardDef>) =>
  (view.zones.find((z) => z.id === `${seat}-play`)?.cards ?? []).filter((c) => c.faceUp && c.defId && cards.get(c.defId)?.skirmishUpgrade);

/** 一方的部署费用：部署组加遭遇战的升级牌，和服务器开局检查 40 点的口径一致。 */
export function armyPoints(view: TableView, seat: Seat, units: Map<string, UnitDef>, cards: Map<string, CardDef>) {
  const groups = view.groups.filter((g) => g.owner === seat).reduce((sum, g) => sum + (units.get(g.unitDefId)?.cost ?? 0), 0);
  const upgrades = view.mode === "skirmish" ? upgradesOf(view, seat, cards).reduce((sum, c) => sum + (cards.get(c.defId!)?.cost ?? 0), 0) : 0;
  return groups + upgrades;
}

/**
 * 现在该不该亮出双方阵容。due 是这个浏览器在这个房间经历过组军期、公开后还没看过；自由桌面没有组军期，不会亮。
 * 已经打起来（激活开始、过了第一回合）再打开页面就不补了。
 */
export const armiesOpen = (view: TableView, due: boolean) =>
  due && !view.skirmishReadySeats && view.mode === "skirmish" && view.round === 1 && !view.activation && (["p1", "p2"] as Seat[]).every((s) => view.groups.some((g) => g.owner === s));

/** 组军期等我做什么；不用我动是 null。对方还没入座时确认不了，组好了就只是在等人。 */
export function rosterAwaiting(view: TableView, roster: RosterStage): string | null {
  if (roster.opened) return "等你开局";
  if (!roster.editing) return null;
  const built = view.groups.some((g) => g.owner === view.you);
  return built && !view.seats[otherSeat(view.you!)].playerId ? null : "等你组军";
}
