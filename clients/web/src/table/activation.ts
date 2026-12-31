import { otherSeat, type ActionOption, type Activation, type ContentPackage, type Figure, type Group, type Op, type Seat, type TableView, type UnitDef } from "../api/types";
import { heldWeapons, unarmedAttack, type Face } from "./weapons";

/**
 * 激活标记（契约第 8 节）。部署组默认 1 个标记，两名英雄的战役每位英雄 2 个，三名英雄时全队轮转 1 个额外的。
 * 旧服务器不发标记字段：按 1 个标记算，activated 就是用掉了。
 */
export const tokensOf = (g: Group) => g.activationTokens ?? 1;
export const usedOf = (g: Group) => g.activationsUsed ?? (g.activated ? 1 : 0);

/** 服务器支不支持激活标记和“开始激活”：看部署组有没有带标记字段。没有部署组时无所谓。 */
export const hasActivations = (view: TableView) => view.groups.some((g) => g.activationTokens !== undefined);

/** 这一组在地图上还有没被击败的棋子（备战区里的、全被击败的不算能激活）。 */
/** 一组开始激活时能先行动的棋子：组里在图上、没被击败的。规则让控制方任选先后，服务器收 activation.start 带的 figureId。 */
export function firstFigures(view: TableView, g: Group): Figure[] {
  return g.figureIds.flatMap((id) => view.figures.filter((f) => f.id === id && !f.defeated && f.x !== null));
}

export function groupOnMap(view: TableView, g: Group): boolean {
  return g.figureIds.some((id) => {
    const f = view.figures.find((x) => x.id === id);
    return f && !f.defeated && f.x !== null;
  });
}

/** 没有自己的激活：座位同伴和随别的组一起激活的同伴。服务器照样给它们发标记数，但不拿来排激活。 */
export const noOwnActivation = (g: Group) => Boolean(g.seatCompanion || g.sharedActivationWith?.length);

/** 还能开始激活：在地图上、还有没用的标记。 */
export const canActivate = (view: TableView, g: Group) => !noOwnActivation(g) && usedOf(g) < tokensOf(g) && groupOnMap(view, g);

/** 服务器有没有发轮到谁（#104）；旧服务器不发，开始激活不按轮次拦。 */
export const turnKnown = (view: TableView) => view.activationTurn !== undefined;

/** 轮次允许自己开始激活：服务器说轮到自己，或者旧服务器不管轮次。 */
export const myTurn = (view: TableView) => !turnKnown(view) || (view.you !== null && view.activationTurn === view.you);

/** 服务器给的这一类选项（view.action.available，按座位投影）；旧服务器没有 action 时是 undefined。 */
export const option = (view: TableView, type: string): ActionOption | undefined => view.action?.available.find((o) => o.type === type);

/**
 * 这一组现在能不能由自己开始激活。有 action 时以服务器为准（activation.start 可用且组在 targetIds 里），
 * 旧服务器按标记、在不在地图上和轮次推算。
 */
export function startable(view: TableView, g: Group): boolean {
  if (view.you === null || inStatusPhase(view)) return false;
  if (view.action) {
    // 自己有人在行动时服务器还给这一项（reselect）：刚选了人、什么都没做，点别的组就是直接换过去。
    const start = option(view, "activation.start");
    return Boolean(start?.enabled && (!view.activation || start.reselect) && start.targetIds?.includes(g.id));
  }
  return !view.activation && g.owner === view.you && hasActivations(view) && canActivate(view, g) && myTurn(view);
}

/** 刚选了人、还什么都没做：点谁就直接换成谁，不用撤销，也不用对方点头。动过以后服务器收起这两项，这里就空了。 */
export function swapFigures(view: TableView): Figure[] {
  const a = view.activation;
  if (!a?.figureId || a.seat !== view.you || view.action?.choice) return [];
  const mates = option(view, "activation.figure");
  const others = view.groups.filter((g) => g.id !== a.groupId && startable(view, g)).flatMap((g) => firstFigures(view, g));
  return [...(mates?.enabled && mates.reselect ? nextFigures(view) : []), ...others];
}

/** 棋子的生命上限：服务器发了补偿后的就用它，否则用单位定义。 */
export const maxHealth = (f: Figure, unit: UnitDef | undefined) => f.health ?? unit?.health ?? 0;

/** 英雄的耐力：服务器发了算过物品和加成的就用它，否则用单位定义。没有耐力的是 null。 */
export const maxStrain = (f: Figure, unit: UnitDef | undefined) => f.endurance ?? unit?.strain ?? null;

/** 服务器按棋子记行动：激活里带 doneFigureIds（figureId 可能为 null）。旧服务器两个都不带，按整组算。 */
export const perFigure = (a: Activation | null | undefined): a is Activation => a != null && (a.figureId !== undefined || Array.isArray(a.doneFigureIds));

/**
 * 当前激活组里还能轮到的棋子，按组里的顺序。组内逐枚激活（#161）：服务器在 available 里给 activation.figure，
 * 候选就是它的 targetIds；有 action 却没给这一项，说明组里没有下一枚了。
 * 候选可能有别的部署组里的共享同伴（#542）：本组的按组里顺序排前面，同伴跟在后面。
 * 更早的服务器没有这一项：按在地图上、没被击败、这次还没行动过、也不是正在行动的推算（同伴取 companionFigureIds）。不按棋子记的返回空。
 */
export function nextFigures(view: TableView): Figure[] {
  const a = view.activation;
  if (!perFigure(a)) return [];
  // 替换激活（#199）：行动的棋子出自替代组。
  const group = view.groups.find((g) => g.id === (a.actingGroupId ?? a.groupId));
  // 有待选时 available 是空的，这时照旧推算，免得“第几个”跳动。
  const own = group?.figureIds ?? [];
  if (view.action && !view.action.choice) {
    const ids = option(view, "activation.figure")?.targetIds ?? [];
    return [...own.filter((id) => ids.includes(id)), ...ids.filter((id) => !own.includes(id))].flatMap((id) => view.figures.filter((f) => f.id === id));
  }
  const done = new Set(a.doneFigureIds ?? []);
  return [...own, ...(a.companionFigureIds ?? []).filter((id) => !own.includes(id))]
    .map((id) => view.figures.find((f) => f.id === id))
    .filter((f): f is Figure => Boolean(f) && !f!.defeated && f!.x !== null && !done.has(f!.id) && f!.id !== a.figureId);
}

/** 正在行动的这枚刚选上、什么都没做：这时发 activation.figure 是换人，它还算没动过，不是结束它。 */
export const swapping = (view: TableView): boolean => Boolean(view.activation?.figureId && option(view, "activation.figure")?.reselect);

/** 这一下是不是免费换人：选中的还什么都没做，服务器给这一项标了 reselect。 */
export const reselects = (view: TableView, op: Op): boolean =>
  Boolean(view.activation?.figureId) && (op.type === "activation.start" || op.type === "activation.figure") && Boolean(option(view, op.type)?.reselect);

/** 正在行动的这枚到此为止，接着轮到 next。会被当成换人时先单独结束它，下一枚等下一步再叫。 */
export const endInto = (view: TableView, next: Figure | undefined): Op => (next && !swapping(view) ? { type: "activation.figure", figureId: next.id } : { type: "activation.end" });

/**
 * 轮到哪一方激活：有组正在激活就是它那一方；否则先手方先激活，之后双方轮流，按用掉的激活标记数比；
 * 一方没有剩余标记了，另一方接着连续激活。只算地图上还有没被击败棋子的部署组。
 * 返回 null 表示双方都激活完了（或者还没摆棋子）。平台不强制顺序，这里只是推算出来提示玩家。
 */
export function whoseTurn(view: TableView): Seat | null {
  // 服务器给了 action（自动结算地基）就照它：activeSeat 是现在能推进流程的一方，状态阶段里是指挥官方。
  if (view.action) return view.action.phase === "activation" ? view.action.activeSeat : null;
  if (view.activation) return view.activation.seat;
  // 服务器记了轮到谁（#104）就照它；下面的推算只给不发这个字段的旧服务器用。
  if (turnKnown(view)) return view.activationTurn ?? null;
  const mine = (s: Seat) => view.groups.filter((g) => g.owner === s);
  const ready = (s: Seat) => mine(s).filter((g) => groupOnMap(view, g)).reduce((n, g) => n + Math.max(0, tokensOf(g) - usedOf(g)), 0);
  const done = (s: Seat) => mine(s).reduce((n, g) => n + usedOf(g), 0);
  const first = view.initiative;
  const second = otherSeat(first);
  if (!ready(first)) return ready(second) ? second : null;
  if (!ready(second)) return first;
  return done(first) <= done(second) ? first : second;
}

/** 战役停在状态阶段（部署和增援窗口）：这时不能开始激活，也不能再结束回合。 */
export const inStatusPhase = (view: TableView) => view.mode === "campaign" && view.phase === "status";

/** 已经打起来了：有人激活过。开局前的部署、附牌这些布置不算。换轮时激活标记会收回，第一轮的状态阶段另认。 */
export const underway = (view: TableView) =>
  view.round > 1 || Boolean(view.activation) || inStatusPhase(view) || view.groups.some((g) => g.activated || (g.activationsUsed ?? 0) > 0);

/**
 * 剧本部署窗口开着（#181）时由哪一方部署，没开窗返回 null。效果也能在激活途中打开窗口（#365）。
 * 服务器给 deploymentWindowSeat（#373）时以它为准，双方和旁观者都有。旧服务器没有这项：部署方从 available 拿到
 * “完成剧本部署”；别的座位看投影猜：不在激活和待选里、没有任何可选操作、等的是 p1，激活途中开的窗口认不出。
 * 有待选（比如部署费用）时走通用待选区，这里当作没开。
 */
export function storyDeploySeat(view: TableView): Seat | null {
  const a = view.action;
  if (!a || a.choice || a.phase === "ended") return null;
  if (a.deploymentWindowSeat !== undefined) return a.deploymentWindowSeat;
  if (option(view, "status.deployDone")) return "p1";
  return !view.activation && view.you !== "p1" && a.available.length === 0 && a.activeSeat === "p1" ? "p1" : null;
}

export const storyDeployWindow = (view: TableView) => storyDeploySeat(view) !== null;

/**
 * 棋子当前这一面的单位数据：负伤的英雄用单位的 wounded 覆盖健康面（填了的字段整项替换），其余照原样。
 * 生命上限另外优先读 figures[].health（服务器已算好补偿和负伤面）。
 */
export function faceOf(unit: UnitDef | undefined, f: Figure | undefined): UnitDef | undefined {
  if (!unit || !f?.flags.wounded) return unit;
  return woundedFace(unit) ?? unit;
}

/**
 * 棋子现在用的单位数据：先按 faceOf 取负伤面。战役英雄带上手里的武器（起始武器会卖掉、换掉，单位定义里那份不会跟着变），
 * 剧情收走了装备就换成徒手那份；
 * 遭遇战换上附属专属升级牌给的电（#1056）。
 * 遭遇战里本组附的升级牌是这个单位的专属牌、牌上填了 attachment.surges，就整份替换单位电，空数组即没有电。
 * 服务器认组上第一张附属升级牌，这里同样只看第一张。武器和临时攻击自带的电不受影响，结算以服务器为准。
 */
export function figureFace(unit: UnitDef | undefined, f: Figure | undefined, view: TableView, pkg: ContentPackage): Face | undefined {
  const face = faceOf(unit, f);
  if (!face || !f) return face;
  if (view.mode !== "skirmish") {
    const weapons = heldWeapons(f, view, pkg);
    if (weapons.length > 0) return { ...face, weapons };
    const bare = unarmedAttack(f, view, pkg);
    return bare ? { ...face, ...bare } : face;
  }
  const play = view.zones.find((z) => z.id === `${f.owner}-play` && !z.disabled);
  const card = play?.cards.find((c) => c.attachedToGroupId === f.groupId && c.faceUp && !c.disabled && pkg.cards.some((d) => d.id === c.defId && d.skirmishUpgrade?.attachment));
  const upgrade = card && pkg.cards.find((d) => d.id === card.defId)?.skirmishUpgrade;
  return upgrade?.requiredUnitId === f.unitDefId && upgrade.attachment?.surges ? { ...face, surges: upgrade.attachment.surges } : face;
}

/** 单位的负伤面：wounded 里填了的字段整项替换健康面，没填的照健康面；没有负伤面就是 null（建战役选英雄时也看它）。 */
export function woundedFace(unit: UnitDef): UnitDef | null {
  const w = unit.wounded;
  if (!w) return null;
  const picked = Object.fromEntries(Object.entries(w).filter(([, v]) => v !== undefined && v !== null)) as Partial<UnitDef>;
  return { ...unit, ...picked };
}

/**
 * 标记详情里谁能去互动、按钮能不能点，和状态条上的“互动”同一套说法：
 * 轮到对方、有待选时不能点；自己激活中只有正在行动的棋子能互动，目标照服务器列的；两次激活之间能补记，拾取除外。
 * ids 是这个物件能算作目标的编号（自己和主标记）。旧服务器没有 action，全部放行。
 */
export function tokenUse(view: TableView, ids: string[], pickup: boolean): { actor: string | null; target: string | null; reason: string | null } {
  const no = (reason: string, actor: string | null = null) => ({ actor, target: null, reason });
  if (!view.action) return { actor: null, target: null, reason: null };
  // 自由桌面没有轮次之分，两次激活之间谁都能补记。
  const turn = view.activation?.seat ?? (view.freeSetup ? null : view.action.activeSeat);
  if (turn && turn !== view.you) return no("轮到对方行动");
  if (view.action.choice) return no("等选择完成");
  if (!view.activation) return pickup ? no("开始激活后才能拾取") : { actor: null, target: null, reason: null };
  const actor = view.action.figureId;
  if (!actor) return no("先选要行动的棋子");
  const o = option(view, "interact");
  const target = o?.enabled ? ids.find((id) => o.targetIds?.includes(id)) : undefined;
  if (target) return { actor, target, reason: null };
  return no((o?.enabled ? null : o?.reason) ?? "够不着，或现在不能互动", actor);
}

/** 只有一个能互动的目标时，“互动”按钮上直接写会做什么（“拾取……”“领取……”），名字照服务器给的。 */
/**
 * 正在行动的棋子能不能互动开这扇门。reason 只在互动整个不能用时给（行动用完、状态不许），照服务器原话；
 * 只是没有够得着的目标时不给：那句说的是最近的东西，这扇门离得远由门的详情自己说。
 */
export function doorActor(view: TableView, figureId: string, doorId: string) {
  const o = option(view, "interact");
  return { id: figureId, canOpen: Boolean(o?.enabled && o.targetIds?.includes(doorId)), reason: o?.enabled || o?.reasonKind === "range" ? null : (o?.reason ?? null) };
}
export function soleInteraction(o: ActionOption | undefined): string | null {
  const ids = o?.enabled ? [...new Set([...(o.targetIds ?? []), ...(o.targetRegions ?? []).map((r) => r.id)])] : [];
  const label = ids.length === 1 ? o?.targetLabels?.[ids[0]] : null;
  return label ? label.replace(/^互动[：\s]/, "") : null;
}

/**
 * 走到了地方、还要花移动点才算数的那一步（撤离口）。旧服务器没分开给，互动名是“撤离（1 移动点）”。
 * 移动点不够时服务器不列这一项，这里就没有，不猜。
 */
export function regionStep(o: ActionOption | undefined): string | null {
  const steps = (o?.enabled ? (o.targetRegions ?? []) : []).flatMap((r) => {
    const [, name, cost] = r.actionLabel ? ["", r.actionLabel, r.movementPointCost] : (/^(.+)（(\d+) 移动点）$/.exec(o!.targetLabels?.[r.id] ?? "") ?? []);
    return name && Number(cost) > 0 ? [`按“互动”${name}，花 ${cost} 移动点`] : [];
  });
  return steps.length === 1 ? steps[0] : null;
}

/** 人已经站在撤离口这类地方，互动还灰着，只差移动点（#1536）。几处都差时说差得最少的那处。 */
export function regionShort(o: ActionOption | undefined): { label: string; missing: number } | null {
  const near = o?.enabled ? undefined : [...(o?.regionShortfalls ?? [])].sort((a, b) => a.missing - b.missing)[0];
  return near ? { label: near.label, missing: near.missing } : null;
}

/** 站在撤离口上差的那几点，这会儿补不补得上：还能花行动移动，或者疲劳够换。补不上就没有，不叫人白费劲。 */
export function fillable(view: TableView): number | undefined {
  const near = regionShort(option(view, "interact"));
  const strain = option(view, "action.strainMove")?.enabled ? (view.action?.strainMoveRemaining ?? 0) : 0;
  return near && (option(view, "move")?.enabled || strain >= near.missing) ? near.missing : undefined;
}

/** 点灰着的“互动”时说的那一句。 */
export const shortText = (o: ActionOption) => {
  const near = regionShort(o);
  return near && `${near.label}：还差 ${near.missing} 点移动`;
};

/** 光写“负伤”看不出还能撑几次。组卡上指着看，点开详情写在名字下面。 */
export const WOUNDED = "换成负伤面，再被击败就退出任务";

/**
 * 棋子身上要写出来的状态，按轻重排：退出任务、撤离（#217）就只写这一个；失去行动能力（#192）和负伤可以同时有。
 * 组卡上地方窄，失去行动能力写成“失能”，悬停看全称。
 */
export function stateTags(f: Figure | undefined, narrow = false): { text: string; title?: string }[] {
  if (!f) return [];
  if (f.flags.withdrawn) return [{ text: "已退出" }];
  // 组卡上阵亡的本来就画暗，不再写字。
  if (f.defeated) return narrow ? [] : [{ text: "已击败" }];
  if (f.evacuated) return [{ text: f.evacuatedRound ? `第 ${f.evacuatedRound} 轮撤离` : "已撤离" }];
  return [
    f.flags.incapacitated && (narrow ? { text: "失能", title: "失去行动能力" } : { text: "失去行动能力" }),
    f.flags.wounded && { text: "负伤", title: WOUNDED },
  ].filter((t): t is { text: string; title?: string } => Boolean(t));
}
