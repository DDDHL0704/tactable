import { Fragment, lazy, Suspense, useCallback, useEffect, useLayoutEffect, useMemo, useReducer, useRef, useState, type DragEvent, type ReactNode } from "react";
import type { ConnectionState } from "../api/hub";
import { assetUrl } from "../api/rest";
import type {
  ActionOption,
  AttackPreview,
  AttackPreviewRequest,
  InteractionPreview,
  InteractionPreviewRequest,
  LandingTargets,
  AttackTarget,
  Campaign,
  CardDef,
  CampaignSides,
  ChoiceSource,
  CommandPlay,
  CommandPlays,
  ContentPackage,
  DieDef,
  Figure,
  Group,
  Measure,
  MeasureTarget,
  Op,
  Owner,
  ReachCell,
  Result,
  Roll,
  RouteAsk,
  RouteReply,
  RouteStep,
  Seat,
  SurgePreview,
  SurgePreviewRequest,
  TableView,
  TargetAsk,
  TargetReason,
  TargetReply,
  Token,
  TokenDef,
  Tracker,
  UnitDef,
  Watching,
} from "../api/types";
import { otherSeat } from "../api/types";
import { newId } from "../ids";
import { bodiesGained, hintsFor, type HintMoment } from "./conditionHints";
import { useDetailsOpen } from "./detailsOpen";
import { useAttention } from "../ui/attention";
import { IconLayers, IconLock, IconRecenter, IconTurn } from "../ui/icons";
import { MuteButton, playCue } from "../ui/sound";
import { cleanSides } from "../campaign/SideEditor";
import { SettleModal, type Recipients } from "../campaign/SettleModal";
import { optionOutcomes } from "../campaign/outcomes";
import { scriptFor } from "../campaign/scriptText";
import { StoryControls, StoryLayer, type StoryAsk } from "../campaign/StoryLayer";
import { useStoryNews } from "../campaign/storyNews";
import { useArm, useSeatPalette } from "../campaign/StoryParts";
import { finger } from "../ui/finger";
import { announceCampaignVersion } from "../campaign/versionPing";
import { openDeployRegions, sideName, stageRegions, storyZh, type StoryRegion, type StoryText, type Storybook } from "../campaign/story";
import { canActivate, doorActor, faceOf, figureFace, fillable, firstFigures, hasActivations, inStatusPhase, maxHealth, maxStrain, nextFigures, noOwnActivation, perFigure, regionShort, regionStep, shortText, tokensOf, tokenUse, turnKnown, usedOf, soleInteraction, startable, swapFigures, reselects, stateTags, option, storyDeployWindow, storyDeploySeat, whoseTurn, WOUNDED, endInto, swapping } from "./activation";
import { awaitingMe, leadOf } from "./awaiting";
import { SkirmishEnd } from "./SkirmishEnd";
import { ArmyReveal, useArmyReveal } from "./ArmyReveal";
import { CardPasses } from "./CardPass";
import { CrateList, CrateReveal, useOpened } from "./CrateReveal";
import { OpenGroups } from "./OpenGroups";
import { CheckConfirm } from "./CheckConfirm";
import { AttackConfirm, type AttackConfirmProps, type AttackOrder } from "./AttackConfirm";
import { BattleStage, BattleStrip, useBattle } from "./BattleStage";
import { warmTray } from "./BridgeStage";
import { unseen, useBursts, type Burst } from "./bursts";
import { RoundRecap } from "./RoundRecap";
import { useRecap } from "./recap";
import { useSkin } from "./skin";
import { ChatEntry, DeskFigure, DeskIcon, DeskKey, DeskPick, DeskPips, DeskSteps, GoalPanel, Squad, ToolMenu, TurnCall } from "./Bridge";
import { headlineOf, type Doing, type Headline } from "./headline";
import "./bridge.css";
import { combatant, printedDice, unquoted } from "./attackPlan";
import { armyPoints, rosterStage, sealedArmy, type RosterStage } from "./roster";
import { AttachedCards, CardArea, CardFace, CardPeek, CardRow, HeroCards, SUPPLY_DECK, type AgendaAction } from "./CardArea";
import { deedAnswer, sentDeed } from "./checkPlan";
import { choiceRoll, dieIndexOf, optionDie, optionDieKind, type ChoiceOption } from "./choiceDice";
import { DicePicks } from "./dicePicks";
import { attackHints, optionFace, optionParts, placed, regionLabel, SURGE_END, surgeEnd, tileCellsOf, tileName } from "./choiceText";
import { sourceBefore, sourceName } from "./choiceSource";
import { errorText } from "./errorText";
import { DicePanel, DieChip } from "./DicePanel";
import { FoeBeat, lastLine } from "./FoeBeat";
import { watchingNow, watchingText } from "./watching";
import { answerNow, lockMap, tooEarly } from "./early";
import { instant, type Follower } from "./follow";
import { doorSides } from "./frameMap";
import { LayerMenu } from "./LayerMenu";
import { conditionTip, figureName, figureNo, groupName, groupNumber, groupSuffix, isOnlyOne, isTokenBack, markerText, origName, sayFigure, TOKEN_BACK, tokenLook, tokenName, zhName } from "./labels";
import { useUnitPeek, ZoomArt } from "./Peek";
import { AttributeDice, cardImage, UnitAbilities, UnitStats } from "./UnitStats";
import { mapHints, roughHints, tokenRules } from "./hints";
import { goalDeed, goalLines, litDeeds, losesWin, winLine, type Deed } from "./deeds";
import { cellsOf as cellsUnder, coveredBy, inPose, isWalk, landingAt, landingFor, landings, optionCell, posesOf, TEST_TARGET, type Base, type Pose } from "./landing";
import { actionsFix, fixableTrackers, fixKey, freelyCounted, freeObjects, MAX_ACTIONS, PRESET_TRACKERS, settledByRules, trackerFix, withReason, type Fix } from "./manual";
import { pinned, seenSeq, watch, type Seen } from "./seen";
import { followFoe, trailOf, type FoeWalk } from "./foeTrail";
import { carryOver, diffMoments, footfalls, jumped, lastFoeStep, reducedMotion, type FoeTrail, type Moments } from "./moments";
import { describe, MapTip, type Pointed } from "./MapTip";
import { MapView, regionLabelAt, routeOpen, type Cover, type MapCell, type MapViewProps, type Ping } from "./MapView";
import { costText } from "./moveCost";
import { logBatches, logRows, sentences, type LogBatch } from "./logBatches";
import { isKind } from "./logKind";
import { useEdgeFade } from "../ui/EdgeFade";
import { useDismiss } from "../ui/dismiss";
import { useReveal } from "../ui/reveal";
import { canAttackDoor, doorAt, doorCells, doorObjects, doorOpening, objectHost, objectParts, seekTime, turnedUp, withObjectHealth, type DoorActor, type DoorObject, type Seek } from "./objects";
import { DetailSheet } from "./DetailSheet";
import { HeroVitals, HeroWeapons, UnitBasics } from "./HeroVitals";
import { Kit } from "./Kit";
import { armyList, PlanBuilder, rosterFor } from "./PlanBuilder";
import { answersBoth, oneAsk } from "./oneAsk";
import { PosePicker, type LandingControl } from "./PosePicker";
import { GoalBoard, useGoals } from "./GoalBoard";
import { guarded, tallyOf } from "./goals";
import { EndAsk, leftBehind, SpareNote, untouched, useSpare, WinAsk, winOther, type Spare } from "./Spare";
import { spotAt, spread, strikesFrom, walkSpots, type Strike, type WalkSpot } from "./strikes";
import { farCells, HitOrStepAsk, StrainAsk, strainRoom, type HitOrStep, type StrainStep } from "./strainWalk";
import { stillAsking, WhyAsk, whyMarks, whyText, worthSaying, type Why } from "./targetWhy";
import { costTitle, ThreatCost, ThreatValue } from "./Threat";
import { UndoAsk, undoKey, undoTalk } from "./UndoAsk";
import { CutBar, STALE_UNDO, UndoButton, useUndoCut } from "./undoCut";
import { WhyButton } from "./WhyButton";
import { Statuses, Words } from "./Words";
import { cratesOwed, type Purse } from "./purse";
import { terrainNow } from "./terrain";
import { TOKEN_ICONS, iconInk, tokenDefMap, tokenIconKind } from "./tokenIcons";
import { walkRoute, type MoveLink } from "./walkRoute";
import { routeLook, worthLook } from "./routeLook";
import { heldWeapons, weaponInUse, weaponLabel, type Face } from "./weapons";

// 3D 桌面（样机）按需加载，three.js 不进 2D 的首屏包。
const MapView3D = lazy(() => import("./MapView3D").then((m) => ({ default: m.MapView3D })));
const THREE_D_KEY = "tactable.3d";
/** 浏览器能不能画 3D；不能就只留 2D，也不显示切换按钮。只查一次。 */
const HAS_WEBGL = (() => {
  try {
    return Boolean(document.createElement("canvas").getContext("webgl2"));
  } catch {
    return false;
  }
})();

export type TableActions = {
  do: (op: Op) => Promise<Result>;
  takeSeat: (seat: Seat) => Promise<Result>;
  queryReach: (figureId: string, mp: number) => Promise<{ cells: ReachCell[] }>;
  queryMeasure: (from: MeasureTarget, to: MeasureTarget) => Promise<Measure>;
  queryCommandPlays: (plays: CommandPlay[]) => Promise<CommandPlays>;
  /** 攻击前的命中率和伤害分布；给不出时是 null。 */
  queryAttackPreview: (request: AttackPreviewRequest) => Promise<AttackPreview | null>;
  /** 花电排好的一组、再加某一项，打出去会怎样。 */
  querySurgePreview: (request: SurgePreviewRequest) => Promise<SurgePreview | null>;
  /** 旧服务器没有这个接口时会失败，按不用确认处理。 */
  queryInteractionPreview: (request: InteractionPreviewRequest) => Promise<InteractionPreview | null>;
  /** 这枚棋子站到那一格（底座左上格）能打到谁。旧服务器没有。 */
  queryLanding?: (figureId: string, x: number, y: number) => Promise<LandingTargets>;
  /** 这样走每步花几点、沿途会碰上什么。旧服务器没有。 */
  queryRoute?: (ask: RouteAsk) => Promise<RouteReply>;
  /** 点到的目标为什么打不了、互动不了，换到哪里就行。 */
  queryTargetReason?: (ask: TargetAsk) => Promise<TargetReply>;
  ping: (x: number, y: number) => void;
  chat: (text: string) => void;
  /** 报给对方自己正在看哪一段演出。 */
  watching?: (w: Watching | null) => void;
};

type Props = {
  view: TableView;
  /** 对方连着走几步时 view 是正放到的那一步，后面的在这里排着。 */
  follow?: Follower | null;
  pkg: ContentPackage;
  actions: TableActions;
  connection: ConnectionState;
  pings: Ping[];
  /** 战役存档里的信用点和经验，不是战役房间或读不到就是 null。 */
  purse?: Purse | null;
  /** 对方还在看哪一段演出。 */
  foeWatching?: Watching | null;
};

/** 发一个操作；失败时弹提示，返回是否成功。 */
type Run = (op: Op) => Promise<boolean>;

/** 遭遇战的胜利分。 */
const VICTORY = 40;

/** 牌面、战报、待选里提到状态的地方都认得这一包的状态，点开看解释。 */
export const Table = (props: Props) => (
  <Statuses.Provider value={props.pkg.conditions}>
    <Desk {...props} />
  </Statuses.Provider>
);

function Desk({ view: pushed, follow = null, pkg, actions, connection, pings, purse = null, foeWatching = null }: Props) {
  // 分出胜负或战役任务结算后桌面只读：按旁观者渲染，所有操作入口都藏起来；聊天和标点照常。
  // 判胜后、结算前服务器只收撤销，所以撤销、结局页还按自己的座位（live）给；撤回结局，操作入口跟着回来。
  const live = useMemo(() => oneAsk(pushed), [pushed]);
  const settled = live.campaignTaskStatus === "settled";
  const over = settled || Boolean(live.skirmishResult || live.story?.result);
  const view = useMemo(() => (over ? { ...live, you: null } : live), [live, over]);
  const [settling, setSettling] = useState(false);
  // 按故事书打的任务：顶栏可以重新打开简报；有结局时“结算任务”先看结局，再从结局里结算（奖励预填）。
  const [storyAsk, setStoryAsk] = useState<StoryAsk | null>(null);
  const [briefOpen, setBriefOpen] = useState(false);
  const storyBook = live.story ? (pkg.storybooks?.find((b) => b.id === live.story!.storybookId) ?? null) : null;
  const crates = cratesOwed(live, storyBook);
  const scenario = pkg.scenarios.find((s) => s.id === live.scenarioId);
  const scenarioNotes = scenario?.notes?.trim();
  useSeatPalette(storyBook);
  // 指挥舱：换一套摆法，选择、提交、撤销还是这里的同一份。
  const skin = useSkin(live.mode);
  const bridge = skin === "bridge";
  useEffect(() => {
    if (bridge) warmTray(pkg.dice);
  }, [bridge]);
  const units = useMemo(() => new Map(pkg.units.map((u) => [u.id, u])), [pkg]);
  const tokenDefs = useMemo(() => tokenDefMap(pkg.tokens), [pkg]);
  const conditions = useMemo(() => new Map(pkg.conditions.map((c) => [c.id, c])), [pkg]);
  // 这一步的变化：短动画和音效。不在这一页时只响“轮到你”，掷骰、命中这些不出声。
  const moments = useMoments(live, connection === "online", follow);
  // 正在打的这次攻击。双方看到的是同一份，分出胜负也要先看完，所以不按座位。
  const battle = useBattle(live, follow);
  // 刚打完的攻击由过程面板演到目标那一行再响，这里不抢着响。
  const cuedBattle = useRef<string | null>(null);
  useEffect(() => {
    if (!moments || document.hidden) return;
    const after = reducedMotion() ? 0 : moments.after;
    const ended = battle.roll?.applied && !battle.review ? battle.roll.id : null;
    const staged = ended !== null && ended !== cuedBattle.current;
    cuedBattle.current = ended;
    if (moments.roll) playCue("roll");
    // 几扇门同开只响一声。新的演法里门和箱子各跟着自己那一下响。
    const cued = (x: { at: number }) => (reducedMotion() ? 0 : x.at - moments.at);
    const door = moments.doors.find((d) => d.at >= moments.at);
    if (door && moments.lights) playCue("slide", cued(door));
    else if (door) playCue("door", after);
    for (const l of moments.lights ?? []) if (l.fx === "lid") playCue("latch", cued(l));
    // 走路：起步轻、落定沉，只走一格的只响后一下。停在半路等人选的只响起步，还没落定。
    const going = live.action?.pendingMovement?.figureId;
    const walk = moments.moved.find((s) => s.times || s.id === going);
    if (walk) {
      const feet = footfalls(walk);
      const halfway = walk.id === going;
      if (halfway || (feet.length > 1 && !reducedMotion())) playCue("step", reducedMotion() ? 0 : walk.times?.[walk.times.indexOf(feet[0]) - 1]);
      if (!halfway) playCue("plant", reducedMotion() ? 0 : feet.at(-1));
    }
    if (moments.defeat && !staged) playCue("defeat", after);
    else if (!staged && moments.marks.some((k) => k.kind === "hurt" && !OWN_CUES.some((fx) => fx === k.fx))) playCue("hit", after);
    if (!staged) for (const { body, delay } of bodiesGained(moments.marks, conditions)) playCue(body === "wounded" ? "wound" : body, reducedMotion() ? 0 : (delay ?? after));
    // 新的演法里轮号落定那一下自己响（RoundRecap）。
    if (moments.round && !follow?.motion) playCue("round");
  }, [moments]);
  // 轮到自己（激活、待选、部署、换轮）时提醒：标签页标题、图标加点、响一声。排在上面的音效后面，不和它们叠在一起。
  // 对方连着走了几步、还在一步步放时，等放到那里再提醒；人不在这一页就按最新的来。
  const awaiting = awaitingMe(document.hidden && follow ? follow.live : live);
  const tableName = live.mode === "campaign" && scenario ? zhName(scenario) : live.name;
  // 撤销请求不排队：停在打完的结果上、对方的动作还在演，也马上看得到、答得了。
  const newest = follow?.live ?? live;
  const undoing = newest.undoRequest && [newest.undoTarget, ...(newest.undoPoints ?? [])].find((t) => t?.id === newest.undoRequest!.targetId);
  const undoSaid = newest.you ? undoTalk(newest, undoing ? undoSummary(newest, undoing) : null) : null;
  const [undoRead, setUndoRead] = useState("");
  const undoAsk = undoSaid && undoKey(undoSaid) !== undoRead ? undoSaid : null;
  useAttention(
    [
      ...(undoAsk?.kind === "answer" ? [{ key: `undo:${undoAsk.id}`, text: "对方想撤销", name: tableName }] : []),
      ...(awaiting ? [{ key: "table", text: awaiting, name: tableName }] : []),
    ],
    connection === "online",
  );
  // 选中的棋子存在本标签页，刷新后还选着；棋子不在了 selected 自然是空。
  const selKey = `table-sel:${live.roomId}`;
  const [selectedId, setSelectedId] = useState<string | null>(() => sessionStorage.getItem(selKey));
  useEffect(() => {
    if (selectedId) sessionStorage.setItem(selKey, selectedId);
    else sessionStorage.removeItem(selKey);
  }, [selKey, selectedId]);
  const [tokenId, setTokenId] = useState<string | null>(null);
  // 打开详情的门（可攻击的门点开详情，普通门点一下直接开关）。
  const [doorId, setDoorId] = useState<string | null>(null);
  // 最近选过的自己的棋子：点标记物互动时默认用它。
  const lastFigure = useRef<string | null>(null);
  const [reach, setReach] = useState<ReachCell[] | null>(null);
  /** 鼠标指着状态条上的“移动”时，先看花掉这个行动能走到哪；鼠标离开就收起。 */
  const [ahead, setAhead] = useState<ReachCell[] | null>(null);
  const aheadAsk = useRef(0);
  const [measure, setMeasure] = useState<{ to: string; result: Measure } | null>(null);
  const [failed, setFailed] = useState<{ text: string; code?: string } | null>(null);
  const setError = (text: string | null, code?: string) => setFailed(text === null ? null : { text, code });
  // 不是出错、但要让人知道的一句话（比如公开议程收不回），几秒后自己消失。
  const [notice, setNotice] = useState<string | null>(null);
  useEffect(() => {
    if (!notice) return;
    const t = setTimeout(() => setNotice(null), 5000);
    return () => clearTimeout(t);
  }, [notice]);
  // 撤销到公开议程那一步：牌留在公开区（对方已经看过，后端有意不收回），日志只写“撤销第 N 步”。
  // 新变成已撤销的有公开议程那种条目就提示，谁点的撤销双方都看到。进房时已撤销的不算。
  const undoneReveals = live.log.filter((l) => l.undone && isKind(l, "agenda.reveal")).map((l) => l.seq);
  const undoneKey = undoneReveals.join(",");
  const knownUndone = useRef(new Set(undoneReveals));
  useEffect(() => {
    const fresh = undoneReveals.some((seq) => !knownUndone.current.has(seq));
    knownUndone.current = new Set(undoneReveals);
    if (fresh) setNotice("公开过的议程撤销后仍保持公开");
  }, [undoneKey]); // undoneKey 就是这组序号，变了才比
  const [overlay, setOverlay] = useState(true);
  // 默认 3D；玩家切回过 2D 就记住。
  const [threeD, setThreeD] = useState(() => HAS_WEBGL && localStorage.getItem(THREE_D_KEY) !== "0");
  const toggle3d = () =>
    setThreeD((v) => {
      localStorage.setItem(THREE_D_KEY, v ? "0" : "1");
      return !v;
    });
  // 发起攻击时先选攻击方，再在地图上点目标。
  const [targeting, setTargeting] = useState<string | null>(null);
  // 选攻击目标时先选的武器（#274，房间里的武器牌实例）。不选就不带，服务器按目标定武器，分不出来时发 attack.weapon 待选。
  const [weapon, setWeapon] = useState<string | null>(null);
  // 点了目标先弹确认面板，点“攻击”才提交；取消就回到选目标。
  const [aim, setAim] = useState<{ attackerId: string; target: AttackTarget; cell?: { x: number; y: number } } | null>(null);
  useEffect(() => {
    setWeapon(null);
    // 在地图上直接点敌人时，攻击方和目标是一起定下的，不清。
    setAim((a) => (a && a.attackerId === targeting ? a : null));
  }, [targeting]);
  // 状态条下沿（含展开的待选区），地图按它把要点的格子让出来。
  const [hudBottom, setHudBottom] = useState(0);
  // 状态条本身（不含提示行、待选区）的下沿，整图适配时留出来（见 useHudBottom）。
  const [hudBase, setHudBase] = useState(0);
  // 右下角骰卡和详情占的那块，地图同样让开（审计第 6 条）。
  const dock = useDock();
  const space = useDeskSpace(bridge);
  // 手机上两边的队伍横在地图上下各一排，立体图把这两排也让出来：站在顶排的棋子有一截高。平面图没有这一截，照旧。
  const rows = bridge && threeD ? space.rows : 0;
  // 地图窄时收起的骰卡放到状态条里，不压在要点的格子上：这是状态条留给它的位置。
  const [diceSlot, setDiceSlot] = useState<HTMLElement | null>(null);
  // 顶栏“复位视角”按钮调地图挂上来的复位（2D、3D 各挂各的）。
  const resetView = useRef<(() => void) | null>(null);
  const turnView = useRef<((cw: boolean) => void) | null>(null);
  const mapPoint = useRef<((p: Pointed | null) => void) | null>(null);
  // 新的掷骰一出来，详情先收起，把地图右侧留给骰卡。
  const lastRollSeq = view.rolls[view.rolls.length - 1]?.seq ?? 0;
  const { shut: detailsShut, open: openDetails, close: shutDetails } = useDetailsOpen(lastRollSeq);
  // 地图窄时骰卡和详情一次只展开一个（界面检查第 7 条）：详情开着时骰卡缩成一个按钮，
  // 点它收起详情；待选指着骰卡（重掷、电）时骰卡优先，详情先不摆。地图矮（1280×720 这类窗口）时同样处理，
  // 不然整块骰卡压在上面，详情只剩一百来像素要自己滚。
  const narrow = dock.narrow || dock.short;
  const rollChoice = Boolean(view.action?.choice?.rollId);
  const detailsHidden = detailsShut || (narrow && rollChoice);
  // 备战区的棋子点了“放到地图”（审计 TAU-029）：记下是哪一枚，下一次点格子就把它放上去，和从组卡拖进地图一样交 figure.move。
  // 触屏拖不动小编号时用它。换选别的、开始激活、出现待选、按 Esc 或已经放上去了都退出（见下面 benchOn），免得看完详情误落子。
  // reason：战役状态阶段在详情的手动修正里摆一枚（#669），点了格子先问理由。
  const [benchPick, setBenchPick] = useState<{ id: string; reason: boolean } | null>(null);
  // 标记详情的手动修正里点了“移动”：记下是哪一枚，下一次点的格子就是新位置，写完理由才发。
  // 换选别的、关掉详情、出现待选、按 Esc 都退出（见下面 tokenOn）。
  const [tokenPick, setTokenPick] = useState<{ id: string; name: string } | null>(null);
  // 点了状态条上的“互动”：记下互动的棋子，底部提示去点门或标记物；点到了就提交 interact，按 Esc 收起。
  const [interacting, setInteracting] = useState<string | null>(null);
  // 英雄放门、开门（#768）：点了状态条上的“放门”或“开门”（有好几扇能开时），地图标出能放门的边或能开的门，点到了就提交。
  // 服务器不再给对应的候选（用过了、换了棋子、激活结束）就自动退出。
  const [doorPick, setDoorPick] = useState<"place" | "open" | null>(null);
  // 要开始激活的这一组不止一枚能动，正在挑哪一枚先动。
  // 状态条列出候选、地图上描出来，点哪边都行；Esc 或“取消”收起，激活开始或换了棋子就自动收起。
  const [figurePick, setFigurePick] = useState<string | null>(null);
  const placement = view.you === "p2" && !view.action?.choice ? (live.story?.doorPlacement ?? null) : null;
  const doorMode = doorPick === "place" && placement?.edgeIds.length ? "place" : doorPick === "open" && placement?.doorIds.length ? "open" : null;
  useEffect(() => {
    if (!doorMode) setDoorPick(null);
  }, [doorMode]);
  const submitDoor = (target: { edgeId: string } | { doorId: string }) => {
    setDoorPick(null);
    void run({ type: "story.doorPlacement", ...target });
  };
  // 手动修正要写理由（A 包）：放回备战区、激活外挪棋子、手动交棒。先记下要发的操作，地图底部问一句理由再发。
  const [ask, setAsk] = useState<Fix | null>(null);
  // 待选（B 包起攻击目标、占格、重掷、电、顺劈都走它）：正在提交的待选 ID 挡连点；鼠标指着的选项在地图上加粗。
  const [choiceSending, setChoiceSending] = useState<string | null>(null);
  const [hoverOption, setHoverOption] = useState<string | null>(null);
  /** 手机上点中了、等再点一下的那一项：地图把镜头带过去。 */
  const [armedOption, setArmedOption] = useState<string | null>(null);

  const selected = view.figures.find((f) => f.id === selectedId) ?? null;
  const selectedToken = view.tokens.find((t) => t.id === tokenId) ?? null;
  // 门组：剧本的在 story.doors，遭遇战场景配的在 doors（#1093），字段一样，画法共用。
  const doorGroups = live.doors ?? live.story?.doors;
  const doors = useMemo(() => doorObjects(view.map, doorGroups, view.you), [view.map, doorGroups, view.you]);
  // 多格物件的附加格（#1078）在地图上借主标记的生命画，几格同一个数。
  const mapTokens = useMemo(() => view.tokens.map((t) => withObjectHealth(view.tokens, t)), [view.tokens]);
  const seatName = (s: Seat) => (storyBook ? sideName(storyBook, s) : view.seats[s].label);
  const drawnMap = useMemo(() => terrainNow(view.map, view.trackers), [view.map, view.trackers]);
  const bothRoutes = pkg.settings?.geometry?.diagonal === "bothRoutes";
  const hints = useMemo(
    () => mapHints(view.map, view.tokens, tokenDefs, { units, trackers: view.trackers, seatName }),
    // seatName 每次渲染都是新函数，它只看战役书和座位名，按这两样算。
    [view.map, view.tokens, tokenDefs, units, view.trackers, storyBook, view.seats],
  );
  const selectedDoor = doors.find((d) => d.id === doorId) ?? null;
  // 对方刚做的最后一步：切回来一眼看到谁动了、打了谁。自己一动手就收起。
  const foeStep = useMemo(() => lastFoeStep(live, settled ? null : live.you), [live.log, live.rolls, live.you, settled]);
  const foeTrail = useFoeTrail(view, foeStep, moments, doors);
  const activated = useMemo(() => new Set(view.groups.filter((g) => g.activated && !noOwnActivation(g)).map((g) => g.id)), [view.groups]);
  // 自己一方在近侧（下方），对手在远侧（上方）；旁观者按指挥官方在下。
  const me: Seat = live.you ?? "p1";
  const foe = otherSeat(me);
  const commanding = live.mode === "campaign" && live.you === "p1" && Boolean(live.story) && !live.story?.result && !settled;
  // 任务目标常驻在右栏（GoalBoard）；公开的事件、只有自己知道的剧情和剧本控制收进顶栏的“任务”，都没有就不摆这个钮。
  const hasMission = live.story ? (live.story.revealedEvents?.length ?? 0) > 0 || secretEvents(live).length > 0 || commanding : Boolean(scenarioNotes);
  const mission = (
    <>
      <MissionPanel view={live} pkg={pkg} />
      <StoryControls view={live} pkg={pkg} actions={actions} />
    </>
  );
  const artMode = Boolean(view.map.images?.length || view.map.background);
  // 按故事书打的任务标剧本启用的部署区，一直显示（增援随时会用）；算不出来（英雄方、后端还没发）时
  // 退回场景的部署区，和遭遇战一样只在开局和拖棋子时显示。
  const storyZones = useMemo(() => (live.story ? openDeployRegions(live.story) : null), [live.story]);
  const deployZones = useMemo(
    () =>
      storyZones
        ? storyZones.map((r) => ({ seat: r.deployment!.seat, cells: r.cells }))
        : // 遭遇战的部署区只在开局和拖棋子时画，画的是能摆的格子：场景配了 deployCells（#1101）就按它，比部署区大。
          (pkg.scenarios.find((s) => s.id === view.scenarioId)?.zones ?? []).map((z) => ({ seat: z.seat, cells: z.deployCells ?? z.cells })),
    [storyZones, pkg, view.scenarioId],
  );
  // 遭遇战按控制标记计分（#949）：实际抽到的场景（view.scenarioId 跟着抽取换）里配的那类标记，服务器不让手动翻面和拾取。
  const controlTokenDef = view.mode === "skirmish" ? (pkg.scenarios.find((s) => s.id === view.scenarioId)?.skirmishControl?.tokenDefId ?? null) : null;
  // 遭遇战任务命名的房间、点位（#1089）：跟着实际抽到的场景，一直画在棋盘上。
  const sceneRegions = useMemo(
    () => pkg.scenarios.find((s) => s.id === view.scenarioId)?.regions?.map((r) => ({ id: r.id, name: zhName(r), cells: r.cells })),
    [pkg, view.scenarioId],
  );

  // 遭遇战的胜负由服务器判（#889）：全灭对方的普通棋子，或胜利分到 40 且领先。在桌面上提示一次，点掉就不再挡着；
  // 撤销会把结果一起撤回，横幅跟着收起，之后再判出来照样提示。
  const skirmishResult = view.mode === "skirmish" ? (view.skirmishResult ?? null) : null;
  const winner = skirmishResult?.winner;
  const [winSeen, setWinSeen] = useState<Seat | null>(null);
  useEffect(() => {
    if (!winner) setWinSeen(null);
  }, [winner]);

  // 状态一变，旧的可达格和测量就可能不对了，清掉让玩家重新查。
  // 待选接着往下走时服务器沿用原来的 seq，棋子却可能已经被推开（ZS-036），所以待选、棋子位置和门也一起比。
  const desk = useMemo(
    () => [view.seq, view.action?.choice?.id, ...view.figures.map((f) => `${f.x},${f.y},${f.w}`), ...doors.map((d) => `${d.id}${d.open}`)].join("|"),
    [view, doors],
  );
  const lastDesk = useRef(desk);
  useEffect(() => {
    if (desk !== lastDesk.current) {
      lastDesk.current = desk;
      setReach(null);
      previewMove(null);
      setMeasure(null);
    }
  }, [desk]);

  // 对方把结局撤销了：开着的结算弹窗跟着收起。
  const noResult = Boolean(live.story && !live.story.result);
  useEffect(() => {
    if (noResult) setSettling(false);
  }, [noResult]);

  // 换图（或撤销换图）后旧地图上的选中、攻击目标都不作数了。
  const lastMap = useRef(view.map.id);
  useEffect(() => {
    if (view.map.id === lastMap.current) return;
    lastMap.current = view.map.id;
    setSelectedId(null);
    setTokenId(null);
    setDoorId(null);
    setTargeting(null);
    setInteracting(null);
  }, [view.map.id]);

  /** 插入攻击选中了打谁、还没点“攻击”。 */
  const [insertedAt, setInsertedAt] = useState<{ choice: string; option: string } | null>(null);
  /**
   * 提交待选：每次新提交生成新的 requestId，带当前 seq；断线补发用同一个操作对象，requestId 不变（服务器按它去重）。
   * 待选区的按钮和地图上的准星格都走这里。
   */
  const resolveChoice = async (optionId: string, more: { unitDefIds?: string[]; nextSurgeIds?: string[]; combined?: true } = {}) => {
    const c = view.action?.choice;
    if (!c?.id || choiceSending === c.id) return false;
    setHoverOption(null);
    setArmedOption(null);
    // 插入攻击点了目标：能一起答的先摆出确认面板，点“攻击”才交。
    if (!more.combined && c.combined?.kind === "attackTarget" && c.combined.options.some((o) => o.id === optionId)) {
      setInsertedAt({ choice: c.id, option: optionId });
      return true;
    }
    setChoiceSending(c.id);
    return run({ type: "choice.resolve", choiceId: c.id, optionId, ...more, ...(answersBoth(c) ? { combined: true } : {}), requestId: newId(), seq: view.seq }).finally(() => setChoiceSending(null));
  };

  // 两人都能点的切换和推进带上玩家看到的桌面序号，同时点也只生效一次（见 seen.ts）。
  const seen = useRef<Seen | null>(null);
  seen.current = watch(seen.current, view, performance.now());
  const pin = (op: Op) => pinned(op, seenSeq(seen.current!, performance.now()));

  /** 手动修正：服务器给了 action（A 包起要理由）就先问理由；旧服务器不收理由，直接发。写理由期间桌面变了，按点开时的算。 */
  const askReason = (label: string, op: Op) => (view.action ? setAsk({ label, op: pin(op) }) : void run(op));
  /** 手动加减一格：正在写理由时接着点就并进同一笔（见 manual.ts），抵消了就收起。 */
  const askFix = (next: (open?: Op) => Fix | null) => {
    const fix = next(ask?.op);
    if (fix) askReason(fix.label, fix.op);
    else setAsk(null);
  };

  // 还剩行动就点了结束激活：状态条上留一句，能马上撤回来。
  const [spare, setSpare] = useSpare(view);
  // 什么都没做就点了结束激活：先问一句，记下是哪一刻问的。点“就到这里”才真的结束，连点结束激活不算。
  const [endAsk, setEndAsk] = useState<string | null>(null);
  const endSure = useRef(false);
  // 先问了一句、没交上去的那一步：答“就到这里”时照原样交。
  const endOp = useRef<Op>({ type: "activation.end" });
  // 做一步就赢时，把机会花在别处之前先问一句。答过不赢，这次激活就不再问。other 是第二个键上的字。
  const deed = goalDeed(view);
  const [winHeld, setWinHeld] = useState<{ seq: number; other: string; go: () => void } | null>(null);
  const winLeft = useRef<string | null>(null);
  const winAsk = deed?.wins && winHeld?.seq === view.seq ? winHeld : null;
  const winTurn = `${view.action?.activationId ?? view.activation?.groupId}`;
  const holdWin = (go: () => void, other = "做别的") => {
    if (!deed?.wins || winLeft.current === winTurn) return false;
    endSure.current = false;
    setWinHeld({ seq: view.seq, other, go });
    return true;
  };
  const [strainStep, setStrainStep] = useState<StrainStep | null>(null);
  const strainAsk = strainStep?.seq === view.seq ? strainStep : null;
  // 答了“走过去”、还没走完：别的键都按不动，免得以为没走成又点了“结束”，付的疲劳、花的行动就白费了。
  const [going, setGoing] = useState(false);
  const inFlight = useRef(0);
  // 手指点了一格，正在问路上有没有要先看清的。n 每点一下、每交一个操作就加一，没问完的那一下就作废：只有最后点的算数。
  const tapped = useRef({ n: 0, key: "", asking: "" });
  const run: Run = async (raw) => {
    // 结果还没看清就按的不算，也不攒着。撤销随时可以。
    if (going || tooEarly(raw.type, early)) return false;
    tapped.current.n++;
    // 免费换人只在选中的还什么都没做时成立。前一步没回来就换，后端会按“结束前一枚”处理，剩下的行动和移动点全丢：等它回来，再带上看到的步号。
    const free = reselects(view, raw);
    if (free && inFlight.current > 0) return false;
    const op = free ? { ...raw, seq: seenSeq(seen.current!, performance.now()) } : pin(raw);
    // 组里换下一枚，正在行动的这枚也就到此为止；还没动过就换的，它照旧算没动过，不用问。
    const ending = op.type === "activation.end" || (op.type === "activation.figure" && Boolean(view.activation?.figureId) && !swapping(view));
    // 问过这一句，“一个行动都没用”就不再问。
    if (losesWin(view, deed, op, ending) && holdWin(() => ((endSure.current = ending), void run(raw)), winOther(op.type, ending))) return false;
    const idle = ending ? untouched(view) : null;
    if (idle && !endSure.current) {
      endOp.current = raw;
      setEndAsk(idle);
      return false;
    }
    endSure.current = false;
    if (ending) setSpare(leftBehind(view));
    // 新操作先清掉上一次的失败原因：互动这类常被拒的操作，旧原因留着会被当成这一次的结果。
    setError(null);
    // 上一次操作指着的格子也作废，要接着用的由 runAimed 在提交后再记（ZS-135）。
    aimed.current = null;
    inFlight.current++;
    const walk = op.type === "figure.move" && strainAsk !== null;
    if (walk) setGoing(true);
    try {
      const r = await actions.do(op);
      if (!r.ok) setError(r.error ?? "操作没有成功", r.code);
      if (!r.ok && ending) setSpare(null);
      // 接着做下一步了，刚翻的那张牌就收起。答的是它引出的那一问，就留着看去了哪儿。
      if (r.ok && crateOn && crate.used !== undefined) closeCrate();
      return r.ok;
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
      return false;
    } finally {
      inFlight.current--;
      if (walk) setGoing(false);
    }
  };

  /** 撤销要看拒绝原因（#671）：撤销目标或桌面变了（staleUndoTarget、staleSeq）由撤销确认自己处理，别的原因照常写进出错条。 */
  const undo = async (op: Op): Promise<Result> => {
    setError(null);
    try {
      const r = await actions.do(op);
      if (!r.ok && !STALE_UNDO.has(r.code ?? "")) setError(r.error ?? "撤销没有成功", r.code);
      return r;
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
      return { ok: false };
    }
  };

  /**
   * 结算要在弹窗里显示失败原因，所以单独返回错误文字，成功返回 null。带上开始编辑时的存档版本；
   * 存档在别处被改过时服务器拒绝并给最新存档（latest），弹窗留着草稿让玩家核对后重交。
   */
  const settle = async (
    sides: CampaignSides,
    notes: string | null,
    campaignVersion: number | undefined,
    recipients: Recipients,
  ): Promise<{ error: string; latest?: Campaign } | null> => {
    try {
      const r = await actions.do({ type: "campaign.settle", sides, notes, ...recipients, ...(campaignVersion === undefined ? {} : { campaignVersion }) });
      if (r.ok) return null;
      return { error: r.error ?? "结算没有成功", latest: r.code === "campaign_version_conflict" ? r.campaign : undefined };
    } catch (e) {
      return { error: e instanceof Error ? e.message : String(e) };
    }
  };

  /**
   * 战役议程（公开、移出）带存档版本。战役页在别处改过存档时，桌面上的版本还是旧的：服务器拒绝并给最新存档，
   * 这里记下最新版本，提示一句，玩家再点一次就用新版本提交。
   */
  const agendaVersion = useRef(0);
  // 存档版本变了（议程在桌面上扣费、公开或移出），让同一浏览器里开着的战役页马上刷新影响力和持有牌。
  useEffect(() => {
    if (live.campaignId && live.campaignVersion !== undefined) announceCampaignVersion(live.campaignId, live.campaignVersion);
  }, [live.campaignId, live.campaignVersion]);
  const agenda = async (ownedCardId: string, action: AgendaAction) => {
    // 不走 run：牌的大图开着时上一步的结果才到，那一下不算，公开了收不回来。
    if (tooEarly("campaign.useAgenda", early)) return;
    const campaignVersion = Math.max(live.campaignVersion ?? 0, agendaVersion.current);
    try {
      const r = await actions.do({ type: "campaign.useAgenda", campaignVersion, ownedCardId, action });
      // 后端撤销公开时牌留在公开区：对方已经看过，信息收不回。
      if (r.ok) return void (action === "reveal" && setNotice("议程已公开。撤销这一步，牌也会保持公开"));
      if (r.code === "campaign_version_conflict" && r.campaign) {
        agendaVersion.current = r.campaign.version ?? agendaVersion.current;
        const kept = r.campaign.ownedCards?.some((o) => o.id === ownedCardId);
        setError(kept ? "战役存档刚在别处更新过，已换成最新版本，再点一次即可" : "战役存档已更新，这张议程已经不在存档里");
      } else setError(r.error ?? "操作没有成功");
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    }
  };
  const onAgenda = live.campaignId ? agenda : undefined;

  useEffect(() => {
    if (!targeting && !interacting && !ask && !benchPick && !tokenPick && !doorPick && !figurePick) return;
    const onKey = (e: KeyboardEvent) => {
      if (e.key !== "Escape") return;
      setTargeting(null);
      setInteracting(null);
      setAsk(null);
      setBenchPick(null);
      setTokenPick(null);
      setDoorPick(null);
      setFigurePick(null);
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [targeting, interacting, ask, benchPick, tokenPick, doorPick, figurePick]);
  // 打开了门或标记物的详情、换了行动的棋子、或者这次激活结束了，互动提示就收起。
  // 只认“打开了”详情：点“互动”时会先关掉详情（select），那一下不能把刚进的互动又收掉（审计 TAU-075）。
  const activationId = view.action?.activationId ?? view.activation?.groupId ?? null;
  const actingFigureId = view.activation?.figureId ?? null;
  useEffect(() => {
    if (doorId || tokenId) setInteracting(null);
  }, [doorId, tokenId]);
  // 分出胜负时正开着的选目标、选互动对象、写理由也一起收掉（ZS-137）：再点下去服务器都不收。
  useEffect(() => {
    if (!over) return;
    setTargeting(null);
    setInteracting(null);
    setAsk(null);
    setFigurePick(null);
  }, [over]);
  useEffect(() => {
    setInteracting(null);
    // 剩余行动改的是正在行动的这一枚；换了人，写到一半的这笔就不作数了。
    setAsk((a) => (a?.op.type === "activation.setActions" ? null : a));
  }, [activationId, actingFigureId]);
  const p1Regions = useMemo(() => (storyZones ?? []).filter((r) => r.deployment?.seat === "p1"), [storyZones]);

  const [planning, setPlanning] = useState(false);
  // 本方的部署组列表开着没有：剧本战役里从状态条的“手动修正”打开，所以由牌桌记。
  const [adding, setAdding] = useState(false);
  // 状态条上的“手动修正”摊开没有。
  const [manual, setManual] = useState(false);
  // 指挥舱平时不摆两边的牌，点队伍上的“牌”才拉开那一方的。
  const [drawer, setDrawer] = useState<Seat | null>(null);
  // 遭遇战标准开场的组军期：服务器只收组军和确认，桌上别的手动操作都先收起。
  const roster = rosterStage(view);
  // 确认了、开始部署了，开着的开局方案也收起：再载入服务器不收。
  const editing = roster ? roster.editing : true;
  useEffect(() => {
    if (!editing) setPlanning(false);
  }, [editing]);
  const [armiesShown, closeArmies] = useArmyReveal(live);
  // 在地图上点的是大型单位的哪一格，或者把备战区的棋子拖到了哪一格：服务器接着问占格、落点时用（见下面的 useEffect）。
  // 只算给这一次提交：没成功就清掉，又提交了别的操作也清掉（见 run）。部署另记是哪一组，免得旧落点放到别的组上。
  const aimed = useRef<{ x: number; y: number; seq: number; groupId?: string } | null>(null);
  const runAimed = (op: Op, cell?: { x: number; y: number }, groupId?: string) => {
    const sent = run(op);
    if (!cell) return sent;
    const aim = { ...cell, seq: view.seq, groupId };
    aimed.current = aim;
    void sent.then((ok) => {
      if (!ok && aimed.current === aim) aimed.current = null;
    });
    return sent;
  };
  // 确认面板里挑好的攻击骰：服务器宣告后逐颗问，照挑好的答（见 dicePicks.ts）。
  const [pickTurn, nextPick] = useReducer((n: number) => n + 1, 0);
  const [dicePicks] = useState(() => new DicePicks(nextPick));
  const attack = (attackerId: string, target: AttackTarget, cell?: { x: number; y: number }) => {
    setError(null);
    setAim({ attackerId, target, cell });
  };
  /** 确认面板里点了“攻击”，到这里才提交。没成功时面板留着，还在选目标。 */
  // 上一次点“攻击”的时刻：过程面板接在确认面板原位，不再弹一次。
  const struckAt = useRef(-Infinity);
  const strike = async (attackerId: string, target: AttackTarget, order: AttackOrder) => {
    const a = view.figures.find((f) => f.id === attackerId);
    if (!a) return false;
    struckAt.current = performance.now();
    // 自动攻击（B 包）：服务器掷骰、算结果，重掷、电、顺劈这些在待选区里选。
    let sent: Promise<boolean>;
    if (view.action && attackerId === view.action.figureId) {
      sent = runAimed(
        { type: "attack.declare", attackerFigureId: attackerId, target: { kind: target.kind, id: target.id }, ...(order.weaponCardId ? { weaponCardId: order.weaponCardId } : {}), ...(order.cell ? { cell: order.cell } : {}) },
        order.cell,
      );
      void dicePicks.hold({ attackerFigureId: attackerId, target }, order.attackDice, view.seq + 1, view.rolls, sent);
    } else {
      // 手动掷骰时骰子由前端给，服务器照单掷：英雄按选中的武器给骰，没有武器的按当前这一面（负伤面、徒手）的骰池。
      const dice = printedDice(a, target, order.weaponCardId ?? null, { view, pkg, units, tokenDefs, doors });
      sent = run({
        type: "attack.roll",
        attackerFigureId: a.id,
        // 服务器按这件武器是近战还是远程来量距离。
        ...(dice.weaponCardId ? { weaponCardId: dice.weaponCardId } : {}),
        // 棋子目标照旧传 targetFigureId；标记物和门用第 12 节的 target。
        ...(target.kind === "figure" ? { targetFigureId: target.id } : { target }),
        attackDice: order.attackDice ?? dice.attack,
        defenseDice: dice.defense,
      });
    }
    const ok = await sent;
    if (ok) setTargeting(null);
    return ok;
  };

  // auto：开始激活、换下一枚、点状态条的移动攻击互动，都只选中、把详情收起来，正要看地图时不挡着。
  // 能力和电在状态条上常驻（Kit），点棋子、点英雄卡才打开详情。
  const select = (id: string | null, auto = false) => {
    if (id && view.figures.find((f) => f.id === id)?.owner === view.you) lastFigure.current = id;
    if (auto) shutDetails();
    else {
      openDetails();
      setDrawer(null);
    }
    setTokenId(null);
    setDoorId(null);
    setSelectedId(id);
    setReach(null);
    setMeasure(null);
    setBenchPick((cur) => (cur?.id === id ? cur : null));
  };
  const closeDetails = () => {
    // 正在挑落点：只收起详情，接着挑；不摆了按状态条上的“取消”。
    if (benchOn) return shutDetails();
    select(null);
    // 收起要压过 select 里的打开：换下一枚行动时靠“详情关着”认出该跟过去。
    shutDetails();
  };
  // 指挥舱里牌和详情浮在地图上：Esc 一次收一样，先收上面的牌。正在挑目标、挑落点时 Esc 归那边。
  const busy = Boolean(targeting || interacting || ask || benchPick || tokenPick || doorPick || figurePick);
  const floating = !bridge || busy ? null : drawer ? "drawer" : !detailsShut && (selectedId || doorId || tokenId) ? "details" : null;
  useEffect(() => {
    if (!floating) return;
    const esc = (e: KeyboardEvent) => {
      if (e.key !== "Escape") return;
      if (floating === "drawer") setDrawer(null);
      else closeDetails();
    };
    window.addEventListener("keydown", esc);
    return () => window.removeEventListener("keydown", esc);
  }, [floating]);

  // 替换（#211）后本次激活可能保留编号、换成另一组的棋子：选中的是原来行动的那枚，就跟着选新的；瞄准作废。
  const prevActing = useRef(actingFigureId);
  useEffect(() => {
    const prev = prevActing.current;
    prevActing.current = actingFigureId;
    if (prev === actingFigureId) return;
    setTargeting(null);
    // 什么都没选时开始新激活：只跟自己的棋子。
    const mineActing = view.figures.find((f) => f.id === actingFigureId)?.owner === view.you;
    // 自己的棋子开始行动时，选着的棋子详情没开也跟过去，和什么都没选一样。
    // 行动的棋子阵亡时中间会空一拍（先没有人行动，再换下一枚），选着的已经阵亡也跟过去。
    // 选着的是自己另一枚棋子（多半是刚行动完的那枚，详情还开着）也跟过去；在看对方的棋子就不打断。
    const leaveOwn = mineActing && selected?.owner === view.you;
    if (actingFigureId && (selectedId === prev || selected?.defeated || leaveOwn || (mineActing && detailsShut)) && (prev !== null || mineActing)) select(actingFigureId, true);
    // 只在行动的棋子换了时跟一次，选中状态的其他变化不触发。
  }, [actingFigureId]);
  // 选着的棋子离场了（盟友回合末离开）：收起它的详情，不然一直盖着地图。
  const selectedOnMap = useRef<string | null>(null);
  useEffect(() => {
    const left = selected && selected.x === null && !selected.defeated && selectedOnMap.current === selected.id;
    selectedOnMap.current = selected && selected.x !== null ? selected.id : null;
    if (left) select(null);
  }, [selected]);

  // 可达格和测距要等服务器回话。回来时换了棋子、换了图、桌面往前走了一步，或者同一种查询又发了一次，
  // 这次的结果就丢掉，免得 A 的可达格晚到、画在已经选中的 B 身上（界面检查第 27 条）。
  const asked = useRef({ reach: 0, measure: 0 });
  const scope = useRef({ figure: selectedId, map: view.map.id, desk });
  scope.current = { figure: selectedId, map: view.map.id, desk };
  const query = <T,>(kind: "reach" | "measure", figureId: string, send: () => Promise<T>, done: (result: T) => void) => {
    const n = ++asked.current[kind];
    const at = scope.current;
    const current = () => {
      const now = scope.current;
      return asked.current[kind] === n && now.figure === figureId && now.map === at.map && now.desk === at.desk;
    };
    send().then(
      (result) => {
        if (current()) done(result);
      },
      (e) => {
        if (current()) setError(e instanceof Error ? e.message : String(e));
      },
    );
  };
  /** 清掉可达格，还在路上的可达格查询也作废。 */
  const dropReach = () => {
    asked.current.reach++;
    setReach(null);
  };
  /** 花一个移动行动后有多少点：正在行动的把手里剩的也算上。 */
  const movePoints = (f: Figure) => (f.speed ?? faceOf(units.get(f.unitDefId), f)?.speed ?? 0) + (view.action?.figureId === f.id ? view.action.movementPoints : 0);
  const askReach = (f: Figure) => query("reach", f.id, () => actions.queryReach(f.id, movePoints(f)), (r) => setReach(r.cells));
  /** 只是顺手看一眼，查不到就不画，不报错；没指着了、桌面变了，晚到的结果也不要。 */
  const previewMove = (f: Figure | null) => {
    const n = ++aheadAsk.current;
    setAhead(null);
    if (f) actions.queryReach(f.id, movePoints(f)).then((r) => n === aheadAsk.current && r.cells.length > 0 && setAhead(r.cells), () => {});
  };

  const measureTo = (to: MeasureTarget, label: string) => {
    if (!selected) return;
    query("measure", selected.id, () => actions.queryMeasure({ figureId: selected.id }, to), (result) => setMeasure({ to: label, result }));
  };

  // 状态条上的“移动”“攻击”：选中正在行动的棋子，直接标出能走的格子或进入选目标。
  const nowMove = (f: Figure) => {
    // 从攻击、互动改主意走路：先退出选目标，不然底部还写着点目标，第一下点格子只会退出选目标（审计 TAU-018）。
    setTargeting(null);
    setInteracting(null);
    previewMove(null);
    select(f.id, true);
    // 服务器管行动（A 包）：花 1 个行动换移动点，可落格随后由 figure.move 的 cellOptions 标出。
    if (view.action) {
      dropReach();
      void run({ type: "action.move" });
      return;
    }
    askReach(f);
  };
  // 攻击选目标和互动选目标互斥：进一个就退出另一个，免得画面写着选攻击目标，点下去却按互动走。
  const aimAt = (id: string) => {
    setInteracting(null);
    setTargeting(id);
  };
  const lastAct = Boolean(deed?.wins && deed.spends && view.action?.actionsLeft === 1);
  const nowAttack = (f: Figure) => {
    // 等挑好目标、看完预估再问就晚了，按下“攻击”就问。
    if (lastAct && holdWin(() => nowAttack(f))) return;
    select(f.id, true);
    aimAt(f.id);
  };
  const nowInteract = (f: Figure) => {
    select(f.id, true);
    setTargeting(null);
    setInteracting(f.id);
  };
  /** 互动行动（D 包）：交给服务器判断能不能互动（距离、门锁、标记有没有人带着），不能就把原因报出来。 */
  const interact = (figureId: string, target: AttackTarget) => {
    setInteracting(null);
    struckAt.current = performance.now();
    return run({ type: "interact", figureId, target });
  };
  // 要检定的互动先停在确认面板：问得到预览、而且真有检定才弹，拾取、开门这些照旧直接做。
  const [checking, setChecking] = useState<{ figureId: string; target: AttackTarget; first: InteractionPreview } | null>(null);
  const askingCheck = useRef(false);
  const pickedDeed = useRef<ReturnType<typeof sentDeed>>(null);
  const interactWith = async (figureId: string, target: AttackTarget) => {
    if (askingCheck.current) return false;
    // 预览只算正在行动的棋子；没有行动可言的自由桌面照旧直接互动。
    if (view.action?.figureId !== figureId) return interact(figureId, target);
    askingCheck.current = true;
    pickedDeed.current = null;
    setError(null);
    const first = await actions.queryInteractionPreview({ figureId, target }).catch((e) => {
      console.info(`[tactable] 互动预览没有拿到，直接互动：${e instanceof Error ? e.message : String(e)}`);
      return null;
    });
    askingCheck.current = false;
    if (!first?.options.some((o) => o.check)) return interact(figureId, target);
    setChecking({ figureId, target, first });
    return false;
  };
  // 换了棋子、停下来等人选、或者掷出来了，这次确认就作废，不留着以后又弹出来。
  const checkGone = checking !== null && (live.action?.figureId !== checking.figureId || Boolean(live.action.choice));
  useEffect(() => {
    if (checkGone) setChecking(null);
  }, [checkGone]);
  /** 能完成目标的那件事：只有一处就直接做，好几处到图上挑。 */
  const doDeed = (at = deed?.targets.length === 1 ? deed.targets[0] : undefined) => {
    if (!deed) return;
    setTargeting(null);
    setWinHeld(null);
    if (at) return void interactWith(deed.figureId, at);
    const f = view.figures.find((x) => x.id === deed.figureId);
    if (f) nowInteract(f);
  };
  /** 点到的是不是亮着的目标物件；多格物件点哪一格都算。 */
  const deedOn = (kind: AttackTarget["kind"], ...ids: string[]) => deed?.targets.find((t) => t.kind === kind && ids.includes(t.id));
  /** 详情里的“互动”“开门”也走同一个入口，别的操作原样提交。 */
  const runOrCheck: Run = (op) => (op.type === "interact" ? interactWith(op.figureId as string, op.target as AttackTarget) : run(op));
  // 自己正在行动的棋子（服务器管行动时）：点关着的门就是用它互动开门。
  const myActor = view.action && view.you !== null && view.activation?.seat === view.you ? (view.action.figureId ?? null) : null;
  // 它这会儿能互动的门和标记物，以服务器给的互动目标为准（门的锁、开门阵营、距离都算过了）。
  const interactOption = myActor ? option(view, "interact") : undefined;
  const interactIds = interactOption?.enabled ? (interactOption.targetIds ?? []) : [];

  // 待选的选项里带格子坐标的（攻击目标“步兵 2（3，4）”、大型目标的占格“坐标（3，4），距离 2”）：在地图上画准星，点准星格或格上的棋子就选它。
  // 不按 kind 分别处理，以后别的待选带坐标也一样。
  const myChoice = view.action?.choice?.id ? view.action.choice : null;
  // 断过线就不替玩家答了：中间可能问过别的，留给玩家自己点。
  useEffect(() => {
    if (connection !== "online") pickedDeed.current = null;
  }, [connection]);
  // 效果让自己选一扇门（遭遇战 openDoor #1093、closeDoor）：选项编号就是门的编号。能选的门在地图上标亮，点门就选它。
  const choiceDoorIds = useMemo(
    () => new Set((myChoice?.options ?? []).filter((o) => doors.some((d) => d.id === o.id)).map((o) => o.id)),
    [myChoice, doors],
  );
  // 效果让自己选部署组（轮流部署 #1101、任务暗选 #1098）：选项编号是组实例编号，点组卡选；组里有棋子在地图上的，点棋子也行（choiceMarks）。
  const choiceGroupIds = useMemo(
    () => new Set((myChoice?.options ?? []).filter((o) => view.groups.some((g) => g.id === o.id)).map((o) => o.id)),
    [myChoice, view.groups],
  );
  // 能“放到地图”的：自己的、在备战区、没被击败也没退出任务，而且是两次激活之间（开局布置也算）、不在状态阶段、没有待选。
  // 和从组卡拖进地图不用写理由的那种情况一致，能不能放、放哪由服务器判断。
  // 留组（#1065）的棋子由服务器在门槛达到时发待选整组部署，不从备战区手动拖上去。
  const benchable = (f: Figure | undefined) =>
    Boolean(
      f && view.you !== null && !roster && f.owner === view.you && f.x === null && !f.defeated && !f.awaitingReinforcement && !f.flags.withdrawn && !view.activation && !inStatusPhase(view) && !myChoice &&
        !view.groups.find((g) => g.id === f.groupId)?.setAside,
    );
  /**
   * 战役状态阶段指挥官方从备战区上场要整组部署（#669）：这枚所在的组整组都在备战区时返回这组，
   * 拖它进地图或点“放到地图”就部署这一组，能放哪些格由服务器逐枚给出来选。
   * 组里有棋子已经在地图上、被击败或退出的没法整组部署，只能手动修正（要写理由）。
   */
  const statusReserve = (f: Figure | undefined) =>
    Boolean(f && view.you === "p1" && f.owner === "p1" && f.x === null && !f.defeated && !f.awaitingReinforcement && !f.flags.withdrawn && inStatusPhase(view) && !myChoice && !view.story?.result);
  const statusGroup = (f: Figure | undefined) => {
    const g = f && statusReserve(f) ? view.groups.find((x) => x.id === f.groupId) : undefined;
    return g && g.figureIds.every((id) => statusReserve(view.figures.find((x) => x.id === id))) ? g : undefined;
  };
  // 地图窄时详情盖着半张图，要在图上点落点就先收起来。
  const clearMap = () => {
    if (narrow) shutDetails();
  };
  // 手机上详情从屏幕底部盖上来：接着要在地图上点、要答待选或要写理由时，自己先收走。
  const pending = myChoice?.id;
  useEffect(() => {
    if (dock.narrow && (pending || targeting || reach || ask)) shutDetails();
  }, [pending, targeting, reach, ask]);
  const deployGroup = (g: Group, first?: { x: number; y: number }) => {
    setBenchPick(null);
    clearMap();
    runAimed({ type: "status.deploy", groupId: g.id, chooseCells: true }, first, g.id);
  };
  const benchOn = benchPick ? view.figures.find((f) => f.id === benchPick.id && (benchPick.reason ? statusReserve(f) : benchable(f))) : undefined;
  useEffect(() => {
    if (benchPick && !benchOn) setBenchPick(null);
  }, [benchPick, benchOn]);
  const pickSpot = (f: Figure, reason: boolean) => {
    if (benchOn?.id === f.id) return setBenchPick(null);
    setBenchPick({ id: f.id, reason });
    clearMap();
  };
  const tokenOn =
    tokenPick && tokenPick.id === selectedToken?.id && !selectedToken.carrierFigureId && !targeting && !interacting && !view.action?.choice && !over ? selectedToken : undefined;
  useEffect(() => {
    if (tokenPick && !tokenOn) setTokenPick(null);
  }, [tokenPick, tokenOn]);
  /** 点了新位置：先写理由。点回原来那一格就是不挪了。 */
  const placeToken = (x: number, y: number) => {
    setTokenPick(null);
    if (tokenOn && (tokenOn.x !== x || tokenOn.y !== y))
      askReason(`把 ${tokenPick!.name} 挪到第 ${y + 1} 行第 ${x + 1} 列`, { type: "token.move", tokenId: tokenOn.id, x, y });
  };
  const outcomes = useMemo(() => optionOutcomes(view, pkg, doors, (myChoice?.kind === "story.event" && myChoice.options) || []), [view, pkg, doors, myChoice]);
  const choiceMarks = useMemo(
    () =>
      (myChoice?.options ?? []).flatMap((o): { x: number; y: number; key: string; tokenId?: string; cell?: boolean; door?: string }[] => {
        // 落点选项（编号 cell:x:y）由 choiceCells 画成可落格。#1052 起这类选项也带 cell，这里再画准星就重了一层，
        // 落点上站着棋子时还和 occupiedChoice 的框同键。
        if (optionCell(myChoice?.kind, o)) return [];
        // 选项是一块区域（#1147）：整块逐格框出来，点任一格都回这个选项。
        if (o.region) return o.region.cells.map((c) => ({ x: c.x, y: c.y, key: o.id, cell: true }));
        // 服务器给了零基坐标就用它（目标改向 #251；#1060 起攻击、顺劈、效果选格都带）。下面按编号和标签找格子的只作兜底。
        // 剧情检定选目标标记还带标记实例（#666）：准星画在那一枚上，点哪枚选哪项。
        // 剧情选标记（story.chooseToken）#1106 起也带 cell，编号就是标记编号：照旧记下这一枚，同格几枚时点哪枚选哪项。
        if (o.cell) {
          const tokenId = o.tokenId ?? view.tokens.find((x) => x.id === o.id && !x.carrierFigureId)?.id;
          // 说的是一扇门的，框住整扇门；点门、点服务器给的门边那一格都是选它。
          const door = tokenId ? undefined : (doors.find((d) => d.id === (o.target?.kind === "door" ? o.target.id : o.id)) ?? doorAt(doors, o.cell, o.label))?.id;
          return [{ x: o.cell.x, y: o.cell.y, key: o.id, ...(tokenId ? { tokenId } : {}), ...(door ? { door } : {}) }];
        }
        const target = targetCell(myChoice?.kind, o.id);
        if (target) return [{ ...target, key: o.id }];
        const m = /（(\d+)，(\d+)）/.exec(o.label);
        if (m) return [{ x: Number(m[1]), y: Number(m[2]), key: o.id }];
        // 标签里的“第 N 行第 M 列”（从 1 数，#1051）：万一哪类选项还没带 cell，靠它兜底。
        const rc = /第 (\d+) 行第 (\d+) 列/.exec(o.label);
        if (rc) return [{ x: Number(rc[2]) - 1, y: Number(rc[1]) - 1, key: o.id }];
        // 选项编号就是棋子编号的（选携带者 #225 这类）：准星画在棋子上，点棋子也能选。大棋子只画左上一格，点它任一格都算。
        const f = view.figures.find((x) => x.id === o.id && x.x !== null && x.y !== null);
        if (f) return [{ x: f.x!, y: f.y!, key: o.id }];
        // 选项编号是部署组的：组里在地图上的棋子都画准星，点哪个都是选这组。
        const g = view.groups.find((x) => x.id === o.id);
        if (g)
          return g.figureIds.flatMap((id) => {
            const m = view.figures.find((x) => x.id === id && x.x !== null && x.y !== null);
            return m ? [{ x: m.x!, y: m.y!, key: o.id }] : [];
          });
        // 选项编号就是标记物编号的（剧情选一枚地面标记拿取或移动，story.chooseToken #936）：准星画在那一枚上，点它就选；
        // 同格别的标记不算（choiceOnToken）。被带着的标记不在地上，只留待选区的按钮。
        const t = view.tokens.find((x) => x.id === o.id && !x.carrierFigureId);
        if (t) return [{ x: t.x, y: t.y, key: o.id, tokenId: t.id }];
        // 剧情选项一项动到几处的（四台终端、部署点和一扇门），服务器不给位置，从剧本动作里找。
        return (outcomes.get(o.id)?.spots ?? []).map((s) => ({ ...s, key: o.id }));
      }),
    [myChoice, view.figures, view.tokens, view.groups, doors, outcomes],
  );
  const cellsOf = (m: { x: number; y: number; door?: string }) => {
    const door = m.door && doors.find((d) => d.id === m.door);
    return door ? doorCells(door) : [{ x: m.x, y: m.y }];
  };
  // 候选要露出来的格子：门取两边的，整扇都看得见。
  const choiceFocus = [...choiceMarks.flatMap(cellsOf), ...doors.filter((d) => choiceDoorIds.has(d.id)).flatMap(doorCells)];
  // 手机上点中的那一项，四周各多带一格，看得出在哪块地方。
  const armedCells = armedOption ? choiceMarks.filter((m) => m.key === armedOption).flatMap(cellsOf) : [];
  const broughtCells = armedCells.length
    ? [
        { x: Math.min(...armedCells.map((c) => c.x)) - 1, y: Math.min(...armedCells.map((c) => c.y)) - 1 },
        { x: Math.max(...armedCells.map((c) => c.x)) + 1, y: Math.max(...armedCells.map((c) => c.y)) + 1 },
      ]
    : null;
  // 待选项里的落点（插入行动、剧情放置）：画成可落格，点格子就选它，不在待选区逐个列按钮。
  const lands = view.figures.find((f) => f.id === myChoice?.figureId && f.x !== null);
  const landed = useMemo(() => landings(myChoice, lands), [myChoice, lands]);
  // 是走过去，不是放下来：站着棋子的格子只认左上格，免得点一下自己就走了。
  const crowd = useMemo(() => {
    if (!myChoice?.options?.some((o) => optionCell(myChoice.kind, o) && isWalk(myChoice.kind, o))) return null;
    return new Set(view.figures.filter((f) => f.x !== null && !f.defeated).flatMap((f) => cellsUnder({ x: f.x!, y: f.y!, w: f.w, h: f.h })).map((c) => `${c.x},${c.y}`));
  }, [myChoice, view.figures]);
  // 长方形底座横放还是竖放：默认按服务器先列的那种，自己换过的在这一串落位里一直沿用。
  const poses = posesOf(landed);
  const [turned, setTurned] = useState<Pose | null>(null);
  const pose = turned && poses.includes(turned) ? turned : poses[0];
  const spots = useMemo(() => inPose(landed, pose), [landed, pose]);
  const big = spots.some((l) => l.w * l.h > 1);
  // 插进来走一步、走完接着攻击的：也先看从那里打得到谁。只走这一步的点了就走。旧待选没说，正在行动的那枚多半会接着打。
  const looks = big || (crowd !== null && myChoice!.kind === "action.inserted" && (myChoice!.attackAfterMove ?? myChoice!.figureId === view.action?.figureId));
  /** 看好了、还没放下的那一格：触屏没有悬停，先点一下看整个底座占哪几格、打得到谁。 */
  const [aimedSpot, setAimedSpot] = useState<{ choice?: string; x: number; y: number } | null>(null);
  const ready = aimedSpot && aimedSpot.choice === myChoice?.id ? landingFor(spots, aimedSpot.x, aimedSpot.y, crowd) : undefined;
  useEffect(() => {
    if (!myChoice) setTurned(null);
  }, [!myChoice]);
  // 占好几格的把盖得到的格子都标亮，点哪一格就放在盖得到它的地方。
  const choiceCells = useMemo(
    () =>
      big
        ? coveredBy(spots).flatMap((c) => {
            const spot = landingFor(spots, c.x, c.y, crowd);
            return spot ? [{ ...c, key: spot.key, moveCost: null }] : [];
          })
        : spots,
    [spots, big, crowd],
  );
  /** 点地图选中了一项。触屏放占好几格的棋子、走过去接着打的，第一下只看位置，点同一处第二下才算。 */
  const pickSpotOption = (id: string, at?: { x: number; y: number } | null) => {
    const spot = at && finger.touching() && ready?.key !== id ? spots.find((l) => l.key === id) : undefined;
    if (!spot) return resolveChoice(id);
    const look = () => setAimedSpot({ choice: myChoice?.id, x: at!.x, y: at!.y });
    if (looks) return look();
    void lookFirst(spot.x, spot.y).then((first) => {
      if (first) look();
      else if (first === false) resolveChoice(id);
    });
  };
  // 一格对着几个选项时不猜，等玩家点标记本身或待选区的按钮：同格几枚标记（#666），
  // 大型棋子推离时同一左上格的横竖两种放法（#885）。
  const onlyChoice = (hits: { key: string }[]) => (new Set(hits.map((m) => m.key)).size === 1 ? hits[0].key : undefined);
  const choiceAt = (cells: { x: number; y: number }[]) =>
    onlyChoice([...choiceMarks, ...choiceCells].filter((m) => cells.some((c) => c.x === m.x && c.y === m.y)));
  /** 点中标记物时选哪项：选项指着这枚标记就选它；别的选项只按格子认，指着同格另一枚标记的不算（#666），和点空格一样不猜（ZS-040）。 */
  const choiceOnToken = (t: Token) =>
    choiceMarks.find((m) => "tokenId" in m && m.tokenId === t.id)?.key ??
    onlyChoice([...choiceMarks, ...choiceCells].filter((m) => !("tokenId" in m) && m.x === t.x && m.y === t.y));
  const figureCells = (f: Figure) =>
    f.x === null || f.y === null ? [] : Array.from({ length: f.w * f.h }, (_, i) => ({ x: f.x! + (i % f.w), y: f.y! + Math.floor(i / f.w) }));
  // 区域名字避开棋子和地上的标记：名字写在区域上沿，会压住那格棋子的血条，有棋子时挪到区域里别的空处。
  const mapRegions = useMemo(() => {
    if (!sceneRegions?.length) return undefined;
    const figures = new Set<string>();
    for (const f of view.figures) {
      if (f.defeated || f.x === null || f.y === null) continue;
      for (let i = 0; i < f.w * f.h; i++) figures.add(`${f.x + (i % f.w)},${f.y + Math.floor(i / f.w)}`);
    }
    const taken = new Set(figures);
    for (const t of view.tokens) if (!t.carrierFigureId) taken.add(`${t.x},${t.y}`);
    return sceneRegions.map((r) => ({ ...r, labelAt: regionLabelAt(r.cells, r.name, taken, figures) }));
  }, [sceneRegions, view.figures, view.tokens]);
  /**
   * 点中棋子时选哪个待选项：大型目标的几个占格各是一个选项，按点中的那一格选。
   * 点中的格上没有选项时，这枚棋子只对应一个选项（选携带者这类，准星只画在左上格）才选它；对应几个就不猜，等玩家点准星或待选区的按钮。
   */
  const choiceOnFigure = (f: Figure, at?: { x: number; y: number }) => {
    const cells = figureCells(f);
    const hits = [...choiceMarks, ...choiceCells].filter((m) => cells.some((c) => c.x === m.x && c.y === m.y));
    const exact = at ? hits.filter((m) => m.x === at.x && m.y === at.y) : [];
    return onlyChoice(exact.length ? exact : hits);
  };
  /** 交战双方占的格子，打人的在前。多格物件（#1078）按实际命中的那一格（cell），单格的就是标记本身。 */
  const pairCells = (attackerId: string | null, target?: AttackTarget | null, cell?: { x: number; y: number } | null) => {
    const on = (id: string | null) => {
      const f = id ? view.figures.find((x) => x.id === id) : undefined;
      return f ? figureCells(f) : [];
    };
    const token = target?.kind === "token" ? view.tokens.find((x) => x.id === target.id) : undefined;
    const door = target?.kind === "door" ? doors.find((x) => x.id === target.id) : undefined;
    const hit = target?.kind === "figure" ? on(target.id) : token ? [cell ?? { x: token.x, y: token.y }] : door ? [{ x: Math.floor(door.cx), y: Math.floor(door.cy) }] : [];
    return [...on(attackerId), ...(hit.length ? hit : cell ? [cell] : [])];
  };
  // 攻击的骰卡摆着时，攻防双方要露在骰卡和详情外面（审计第 6 条）。位置按这张骰卡记一次，之后棋子挪动、倒下都不再跟着挪地图；
  // 打完轮到别的棋子行动（骰卡收起）就不再管，和骰卡一样收起过的不再翻出来。
  const fightRoll = (view.action?.choice?.rollId && view.rolls.find((r) => r.id === view.action?.choice?.rollId)) || view.rolls[view.rolls.length - 1];
  const fightId = fightRoll?.kind === "attack" ? fightRoll.id : null;
  const fightAt = useMemo(() => {
    if (!fightRoll || !fightId) return undefined;
    const cells = pairCells(fightRoll.attackerFigureId, fightRoll.targetFigureId ? { kind: "figure", id: fightRoll.targetFigureId } : fightRoll.target, fightRoll.targetCell);
    return cells.length ? cells : undefined;
  }, [fightId]);
  const fightDone = useRef<string | null>(null);
  if (fightRoll?.applied && actingFigureId && actingFigureId !== fightRoll.attackerFigureId) fightDone.current = fightRoll.id;
  // 指挥舱打的时候镜头自己推近，结果算完就放下：手机上不会为了露出两边一直停在整张图。
  const fightCells = fightId && fightDone.current !== fightId && !(bridge && fightRoll?.applied) ? fightAt : undefined;
  // 选攻击目标时：服务器给的合法目标（攻击选项的 targetIds）画准星，点别的就当取消。
  // 选互动目标时同样标出服务器给的棋子和标记物（门有自己的门标，不再画准星）；只有正在行动的棋子才有这份目标。
  const attackOption = targeting && view.action ? option(view, "attack") : undefined;
  // 手动掷骰（出手的不是正在行动的棋子）时服务器不给武器选项，从英雄手上的武器里选，默认第一件。
  const shooter = targeting && targeting !== view.action?.figureId ? view.figures.find((f) => f.id === targeting) : undefined;
  const handWeapons = shooter ? heldWeapons(shooter, view, pkg) : [];
  // 有几把武器时：选了哪把只标这把够得着的目标，没选标全部。
  const weapons = attackOption?.weapons ?? [];
  // 选中的武器这会儿够不到任何目标（比如对方撤销了移动），就当没选：列表、准星和提交都回到不限武器（审计 TAU-069）。
  const liveWeapon = weapons.some((w) => w.cardId === weapon && w.targetIds.length > 0) ? weapon : null;
  useEffect(() => {
    if (weapon && !liveWeapon && attackOption) setWeapon(null);
  }, [weapon, liveWeapon, attackOption]);
  // 攻击确认面板：自己点了目标的，或者效果引出的攻击停在掷骰前等确认的（待选 attack.confirm，谁打谁由服务器说）。
  const confirming = ((): { key: string; props: Omit<AttackConfirmProps, "look" | "queryPreview" | "queryMeasure" | "error" | "onRay" | "onGuard"> } | null => {
    const both = myChoice?.combined;
    const asked = myChoice?.kind === "attack.confirm" ? myChoice.attack : both?.attack;
    // 谁打谁服务器已经定下，这里只差点头。answer 是点“攻击”交什么。
    const agreed = (target: AttackTarget, cell: { x: number; y: number } | null | undefined, answer: () => Promise<boolean>) => ({
      attackerId: asked!.attackerFigureId, target, settled: cell ?? null,
      weapons: [], weaponId: asked!.weaponCardId ?? null, onWeapon: () => {},
      onAttack: (order: AttackOrder) => {
        // 挑好的骰子服务器确认后才逐颗问，和自己宣告的攻击一样照着答，不让人再挑一遍。
        struckAt.current = performance.now();
        const sent = answer();
        void dicePicks.hold({ attackerFigureId: asked!.attackerFigureId, target }, order.attackDice, view.seq, view.rolls, sent);
        return sent;
      },
    });
    if (myChoice?.kind === "attack.confirm" && asked?.target) {
      const back = myChoice.options?.find((o) => o.id === "back");
      return { key: myChoice.id!, props: { ...agreed(asked.target, asked.cell, () => resolveChoice("attack")), onBack: back && (() => void resolveChoice(back.id)), backLabel: back?.label } };
    }
    // 反击：要不要打、打得怎么样一屏答完。
    if (both?.kind === "counterattack" && asked?.target) {
      const [go, skip] = both.options;
      return {
        key: myChoice!.id!,
        props: {
          ...agreed(asked.target, asked.cell, () => resolveChoice(go.id, { combined: true })),
          ask: [sourceBefore(myChoice!.source, both.prompt), both.prompt].filter(Boolean).join("："), onBack: () => void resolveChoice(skip.id), backLabel: skip.label, firm: true,
        },
      };
    }
    const inserted = both?.kind === "attackTarget" && insertedAt?.choice === myChoice!.id ? both.options.find((o) => o.id === insertedAt!.option) : undefined;
    if (asked && inserted?.target)
      return {
        key: `${myChoice!.id} ${inserted.id}`,
        props: { ...agreed(inserted.target as AttackTarget, inserted.cell, () => resolveChoice(inserted.id, { combined: true })), onBack: () => setInsertedAt(null), backLabel: "重新选择" },
      };
    if (!aim || targeting !== aim.attackerId || view.action?.choice) return null;
    const list = aim.attackerId === view.action?.figureId
      ? weapons.map((w) => ({ id: w.cardId, label: weaponLabel(w.label, view.zones, pkg.cards, w.cardId), reach: w.targetIds.includes(aim.target.id) }))
      : handWeapons.map((w) => ({ id: w.id, label: w.name, reach: true }));
    // 先前选的武器打不到这个目标，就换成第一件打得到的。
    const held = list.find((w) => w.id === weapon && w.reach) ?? list.find((w) => w.reach);
    return {
      key: `${aim.attackerId} ${aim.target.id}`,
      props: {
        attackerId: aim.attackerId, target: aim.target, clicked: aim.cell,
        weapons: list, weaponId: held?.id ?? null, onWeapon: setWeapon,
        onAttack: (order) => strike(aim.attackerId, aim.target, order),
        onBack: () => setAim(null),
      },
    };
  })();
  // 过程面板：打到一半要在地图上选的（推到哪格、波及谁），或者正在给插进来的攻击选目标，就先让出地图。
  const pendingChoice = live.action?.choice;
  const mapChoice = Boolean(myChoice && (choiceCells.length || choiceMarks.length || choiceDoorIds.size)) || Boolean(pendingChoice?.attack ?? pendingChoice?.combined?.attack);
  const stageOn = battle.roll !== null && (battle.review || battle.roll.applied || !mapChoice);
  // 选中了打谁：把看过去的那条线画出来，和按住 Shift 测距画的一样。瞄准哪一格由确认面板说。
  const [ray, setRay] = useState<Measure["losLines"]>(null);
  // “指挥舱”的战斗画面开着时，三维镜头推近到交战双方之间。翻旧记录不推：棋子早不在那儿了。
  const duel = !skin || battle.review ? undefined : stageOn ? (battle.roll!.id === fightId ? fightAt : undefined) : confirming ? pairCells(confirming.props.attackerId, confirming.props.target, confirming.props.settled) : undefined;
  // 念剧情也盖着地图。攻击、检定引出来的剧情，等看完结果收起面板再念。
  const news = useStoryNews(live);
  // 新的演法里等这一步演完：看得到棋子走到那一格，再弹出它引来的剧情。
  const playing = usePlaying(follow);
  // 决定下一问的结果都露面了没有。没有就先锁着：问话看得见，按钮、地图、快捷键一起等它。战斗画面里的选项自己等骰子。
  const clear = useClear(follow);
  const early = !clear && !stageOn && awaitingMe(view) !== null;
  /** 这一下是不是锁着的时候按下去的：松手时正好亮了，也不算。 */
  const pressedEarly = useRef(false);
  // 打大型单位：瞄准哪一格在确认面板里选好了，占格直接用它，不再问一遍。
  // 上一步的结果还没看清时键锁着，代答也等到那时候；同一问只答一次。
  const metChoice = useRef<string | undefined>(undefined);
  useEffect(() => {
    const cell = aimed.current;
    // 答完、撤掉了就忘掉：撤销后重做，问的可能还是同一个编号。
    if (!myChoice) metChoice.current = undefined;
    if (!myChoice || !answerNow(myChoice.id, metChoice.current, early, connection === "online")) return;
    metChoice.current = myChoice.id;
    aimed.current = null;
    // 同一个座位在另一台设备上打了出去：这边还停在点目标，不收起来会把待选挡住。
    setTargeting(null);
    setInteracting(null);
    // 拖进来的那一格正好能放，就放在那里，不用再点一次；只认紧接着的这一步、正在放的就是拖进来的那一组。
    const placingGroup = view.figures.find((f) => f.id === myChoice.placement?.figureId)?.groupId;
    const dropAt = cell?.groupId && cell.groupId === placingGroup && myChoice.kind === "story.placeCell" && view.seq === cell.seq + 1 ? choiceAt([cell]) : undefined;
    // 横竖都放得下时先停在这里，让人看过朝向再放。
    if (dropAt && poses.length > 1 && cell) return setAimedSpot({ choice: myChoice.id, x: cell.x, y: cell.y });
    if (dropAt) return void resolveChoice(dropAt);
    const options = myChoice.options ?? [];
    // 确认检定时选好了用哪项属性，服务器紧接着问就照着答；问的是别的就作废，不留给以后效果引出的互动。
    const deed = pickedDeed.current;
    pickedDeed.current = null;
    if (myChoice.kind === "interact.choose") {
      const answer = deed && deedAnswer(deed, myChoice, view.seq);
      if (answer !== null) void resolveChoice(answer);
      return;
    }
    if (!cell || myChoice.kind !== "attack.cell") return;
    const hit = options.filter((o) => o.cell?.x === cell.x && o.cell?.y === cell.y);
    if (hit.length === 1) void resolveChoice(hit[0].id);
  }, [myChoice?.id, early, connection]);
  useEffect(() => dicePicks.prune(view), [view]);
  // pickTurn：上一颗的回执到了，接着答下一颗。
  useEffect(() => {
    if (myChoice?.kind === "attack.dice" && !early && connection === "online") void dicePicks.answer(myChoice, view.seq, resolveChoice);
  }, [myChoice?.id, early, connection, pickTurn]);
  // 开出的牌停在地图边上，跟着那一步翻过来，不等谁关。
  const { crate, flip, more: moreCrates, close: closeCrate } = useOpened(live, follow);
  const crateOn = crate !== null && !briefOpen && !stageOn;
  const [cratesShown, setCratesShown] = useState(false);
  const cratesOpened = live.story?.supplyCrates?.opened ?? [];
  const storyOn = news.told && !stageOn && !playing;
  // 换轮说一声变了什么，排在看结果、念剧情后面。任务打完了就不说了。
  const { recap, open: openRound, done: closeRecap, cut: cutRecap } = useRecap(live, follow?.motion);
  const recapOn = recap !== null && clear && !briefOpen && !stageOn && !storyOn && !armiesShown && !live.story?.result && !live.skirmishResult?.winner;
  // 左下角说着对方刚做了什么。换轮小结说着同一件事，它在的时候让开。
  const beatOn = Boolean(foeStep) && !stageOn && !battle.folded && !recapOn;
  // 战报摊开、正停在最底下，最后几步就写在那儿：浮条不再说一遍，后面还排着的只留“跳过”。翻着旧的时候照样说。
  const [logOpen, setLogOpen] = useState(false);
  const [logLow, setLogLow] = useState(true);
  const lastSteps = useMemo(() => (bridge ? logBatches(live.log, live.rolls).filter((b) => !b.undone && b.summary.length > 0).slice(-3) : []), [bridge, live.log, live.rolls]);
  const lastStep = lastSteps.at(-1);
  const beatRead = logOpen && logLow && lastSteps.some((b) => b.key === foeStep?.key);
  const foeBeat = foeStep && beatOn && <FoeBeat step={foeStep} look={{ view: live, pkg, units, tokenDefs, doors }} follow={follow} read={beatRead} />;
  // 只报第几回合的那一道，正播着就开打了：算说完了，不等面板收起再从头播一遍、盖住地图。
  // 只看开打的那一下；面板开着时才换的轮照旧等收起再说。
  useEffect(() => {
    if (stageOn) cutRecap();
  }, [stageOn]);
  // 对方攒了几步、直接跳过去的里面换了轮：只报最后这一轮。
  const lastRound = useRef(live.round);
  useEffect(() => {
    if (live.round > lastRound.current && follow?.rushed === live.seq) openRound();
    lastRound.current = live.round;
  }, [live.round]);
  // 面板盖着地图时先攒着，收起来再冒：打完点“继续”，看得到谁头上掉了多少。
  // 新的演法里换轮那一道不挡着后面的：半秒后下一步就接着演。
  const veiled = stageOn || storyOn || (recapOn && !follow?.motion);
  const hits = useBursts(live, moments, veiled, conditions);
  const drawn = useHeld(view, moments, hits);
  // 地图画的是演到这一刻的：还没轮到拿走的东西、还没变的地形照旧。
  const shownTokens = useMemo(() => (drawn.tokens === view.tokens ? mapTokens : drawn.tokens.map((t) => withObjectHealth(drawn.tokens, t))), [drawn.tokens, view.tokens]);
  const shownMap = drawn.map === view.map ? drawnMap : drawn.map;
  const rough = useMemo(() => roughHints(shownMap), [shownMap]);
  useOwnCues(hits.list);
  const bursts = useMemo(
    () => hits.list.filter((b) => !instant() || (b.kind !== "gone" && b.kind !== "ground")).map((b) => (b.kind === "down" ? { ...b, name: sayFigure(live.figures.find((f) => f.id === b.id), units, live).replace(/^\?$/, "") } : b)),
    [hits.list, units],
  );
  // 翻旧记录不算在看；对方走完的那一步一直写在左下角，只有还在放、后面还排着的才算。
  const seeing = watchingNow(live, { story: storyOn ? news : null, brief: briefOpen, roll: stageOn && !battle.review ? battle.roll : null, recap: recapOn, step: foeBeat && (playing || (follow?.left ?? 0) > 0) ? foeStep : null });
  useEffect(() => actions.watching?.(seeing), [JSON.stringify(seeing)]);
  // 正在看打完的结果：对方后面的动作先等着，点了“继续”再往下放。
  const watching = stageOn && !battle.review && battle.roll!.applied;
  useLayoutEffect(() => follow?.hold("stage", watching), [follow, watching]);
  useLayoutEffect(() => follow?.hold("story", storyOn), [follow, storyOn]);
  useLayoutEffect(() => follow?.hold("round", recapOn && !follow.motion), [follow, recapOn]);
  // 这个待选就是正在打的这次攻击里的，在过程面板里选。
  const choiceOnStage = stageOn && !battle.review && !battle.roll!.applied && Boolean(pendingChoice);
  const askHints = attackHints(pendingChoice?.options ?? [], (t) => combatant(t, { view: live, pkg, units, tokenDefs, doors }, true)?.name ?? null);
  const interactTargets = interacting && interacting === view.action?.figureId ? option(view, "interact") : undefined;
  // 能互动的区域（#1147）：整块标在地图上，点其中任一格都是对这块区域互动；没有区域时是空的，照旧只有门、标记物、棋子。
  const interactRegions = interactTargets?.targetRegions ?? [];
  const regionAt = (x: number, y: number) => interactRegions.find((r) => r.cells.some((c) => c.x === x && c.y === y))?.id;
  const pickTargets = targeting && view.action
    ? (weapons.find((w) => w.cardId === liveWeapon)?.targetIds ?? attackOption?.targetIds ?? [])
    : (interactTargets?.targetIds ?? []);
  // 只有一种互动时点了就直接结算，所以按钮写服务器给的互动名和费用（“撤离（1 移动点）”，#1202）；没给的（好几种互动、暗面标记）写目标自己的名字。
  const interactName = (id: string) => (interactTargets && interacting ? interactTargets.targetLabels?.[id] : null);
  // 合法目标逐个列在提示条里（不再让服务器列出：只有一个目标时服务器会直接出手）。点哪个才对哪个出手，和在地图上点它一样。
  const named = [
    ...pickTargets.flatMap((id): { target: AttackTarget; label: string; at: { x: number; y: number } | null }[] => {
      const f = view.figures.find((x) => x.id === id);
      if (f) return [{ target: { kind: "figure", id }, label: interactName(id) ?? sayFigure(f, units, view), at: f.x === null || f.y === null ? null : { x: f.x, y: f.y } }];
      const t = view.tokens.find((x) => x.id === id);
      if (t) return [{ target: { kind: "token", id }, label: interactName(id) ?? tokenName(t, t.defId ? tokenDefs.get(t.defId) : undefined), at: { x: t.x, y: t.y } }];
      const d = doors.find((x) => x.id === id);
      return d ? [{ target: { kind: "door", id }, label: interactName(id) ?? d.name ?? "门", at: { x: Math.floor(d.cx), y: Math.floor(d.cy) } }] : [];
    }),
    ...interactRegions.map((r) => ({ target: { kind: "region" as const, id: r.id }, label: interactName(r.id) ?? r.label, at: r.cells[0] ?? null })),
  ];
  const targetList = placed(named);
  const waiting = view.action?.choice ? (view.action.choice.id ? "me" : view.action.waitingFor ? seatName(view.action.waitingFor) : "对方") : null;
  const error = errorText(failed, connection === "online", waiting);
  // 鼠标指着或键盘停在哪个目标按钮上，地图上就描亮它的准星。
  const [hotTarget, setHotTarget] = useState<string | null>(null);
  const marksOf = (id: string) => {
    const f = view.figures.find((x) => x.id === id);
    if (f) return figureCells(f).map((c, i) => ({ ...c, key: `${id}:${i}`, hot: id === hotTarget }));
    // 多格物件（#1078）：主标记和附加格各画一个准星，点哪格都是打这个物件，瞄哪格等服务器问。
    const t = view.tokens.find((x) => x.id === id);
    return t ? objectParts(view.tokens, t).map((p) => ({ x: p.x, y: p.y, key: p.id, hot: id === hotTarget })) : [];
  };
  const targetMarks = pickTargets.flatMap(marksOf).concat(
    // 区域用可落格的框色逐格框出来，看着是一整块地方，和棋子、标记物的红准星分开。
    interactRegions.flatMap((r) => r.cells.map((c) => ({ x: c.x, y: c.y, key: `${r.id}:${c.x},${c.y}`, hot: r.id === hotTarget, cell: true }))),
  );
  // 选目标时地图要露出来的：全部候选连同自己这一枚，一屏放不下就看整张；指着哪个先保证露出哪个。门取两边的格子。
  const targetCells = [
    ...targetMarks.map((m) => ({ x: m.x, y: m.y, hot: m.hot })),
    ...doors.filter((d) => pickTargets.includes(d.id)).flatMap((d) => doorSides(d).map((c) => ({ ...c, hot: d.id === hotTarget }))),
  ];
  const aimer = targetCells.length ? view.figures.find((f) => f.id === view.action?.figureId && f.x !== null) : undefined;
  const targetSpan = targetCells.length ? [...targetCells, ...(aimer ? figureCells(aimer) : [])] : undefined;
  const targetFocus = targetCells.some((c) => c.hot) ? targetCells.filter((c) => c.hot) : targetSpan;
  // 挑先动的棋子：这一组在图上的棋子，这一组不能再开始就作废。
  useEffect(() => setFigurePick(null), [activationId, actingFigureId]);
  const pickGroup = figurePick ? view.groups.find((g) => g.id === figurePick && startable(view, g)) : undefined;
  const pickFigures = pickGroup ? firstFigures(view, pickGroup) : [];
  // 一枚做完、等着挑下一枚：还没动的在地图上框出来，点它也行。
  const nextUp = view.activation && view.activation.seat === view.you && !view.activation.figureId && !view.action?.choice ? nextFigures(view) : [];
  // 选错了人：还没动过就能直接点别人换过去（用户 12-31 那局 19 次撤销里 6 次只是选错了人）。
  const swapTo = targeting || interacting ? [] : swapFigures(view);
  const swapMarks = swapTo.flatMap((f) => figureCells(f).map((c, i) => ({ ...c, key: `swap:${f.id}:${i}`, pick: true, soft: true })));
  const swap = (f: Figure) => void run(f.groupId === view.activation?.groupId ? { type: "activation.figure", figureId: f.id } : { type: "activation.start", groupId: f.groupId, figureId: f.id });
  const swapGroups = useMemo(() => new Set(swapTo.map((f) => f.groupId).filter((id) => id !== view.activation?.groupId)), [view, targeting, interacting]);
  const pickMarks = [...pickFigures, ...nextUp].flatMap((f) => figureCells(f).map((c, i) => ({ ...c, key: `${f.id}:${i}`, hot: f.id === hotTarget, pick: true })));
  const pickFigure = (f: Figure) => {
    setFigurePick(null);
    void run(pickGroup ? { type: "activation.start", groupId: pickGroup.id, figureId: f.id } : { type: "activation.figure", figureId: f.id });
  };
  // 状态条上点了某组：只有一枚能动就直接开始，不止一枚先挑；再点同一组收起。
  const startGroup = (g: Group) => {
    if (firstFigures(view, g).length < 2) return void run({ type: "activation.start", groupId: g.id });
    setFigurePick(pickGroup?.id === g.id ? null : g.id);
  };
  // “其余留守”：正在行动的这枚和组里还没动的都不动了，服务器一步结束整组，撤回也是一步。
  // 带上确认时看到的步号：这中间桌面变了，服务器不收。
  const restAll = (seq: number) => {
    endSure.current = true;
    void run({ type: "activation.end", endRemaining: true, seq });
    // 是他自己说都不动的，不再提醒“还有行动没用”。
    setSpare(null);
  };
  // 部署栏里鼠标指着或键盘停在哪个部署区按钮上，地图上就描亮这个区的格子（审计 TAU-045）。
  const [hotRegion, setHotRegion] = useState<string | null>(null);
  const regionMarks = (p1Regions.find((r) => r.id === hotRegion)?.cells ?? []).map(([x, y]) => ({ x, y, key: `${hotRegion}:${x},${y}`, hot: true }));
  // 待选落点上站着棋子（效果逐格移动经过占格 #833、进入别的棋子占格 #851）：可落格画在棋子底下几乎看不见，
  // 再在棋子上面框一下。点棋子本身照常按点中的那一格提交（choiceOnFigure）。
  const occupied = (c: { x: number; y: number }) => view.figures.some((f) => !f.defeated && figureCells(f).some((p) => p.x === c.x && p.y === c.y));
  const occupiedChoice = choiceCells.filter(occupied);
  // 大型棋子推离（#885）：选项只在左上格画准星，同一左上格可能有横竖两种放法。指着待选区哪一项，就把那种放法的整个底座框出来。
  const hotFootprint = myChoice?.kind === MASSIVE_PUSH && hoverOption ? footprintOf(hoverOption) : [];
  // 选地图板块的待选（#1018 本轮生效的板块、#1019 控制权）：指着哪一项，就把那块板块的格子描亮，和部署区一样。
  const hotTile =
    hoverOption && myChoice?.options?.some((o) => o.id === hoverOption)
      ? tileCellsOf(hoverOption, view.map, live.story ? stageRegions(live.story) : []).map(([x, y]) => ({ x, y, key: `${hoverOption}:${x},${y}`, hot: true }))
      : [];
  // 自己正在行动、还有移动点：服务器给的可落格一直标在地图上，点格子或拖棋子就走过去。
  const moveOption = view.you !== null && view.activation?.seat === view.you ? option(view, "figure.move") : undefined;
  const nearCells: MapCell[] = moveOption?.enabled ? (moveOption.cellOptions ?? []).map(([x, y], i) => ({ x, y, cost: -1, canEnd: true, pick: true, ...moveOption.moveCosts?.[i] })) : [];
  // 再远一两格，补上疲劳就走得到的：另查一次，换个颜色接在外圈，点了先确认要受几点疲劳。
  const walker = view.figures.find((f) => f.id === view.action?.figureId && f.owner === view.you && f.x !== null);
  const handPoints = view.action?.movementPoints ?? 0;
  const spareStrain = walker ? strainRoom(view) : 0;
  const [far, setFar] = useState<{ seq: number; cells: ReachCell[] } | null>(null);
  useEffect(() => {
    if (!walker || !spareStrain) return setFar(null);
    let on = true;
    // 查不到就不画外圈，手里的点数照样能走。
    actions.queryReach(walker.id, handPoints + spareStrain).then((r) => on && setFar({ seq: view.seq, cells: r.cells }), () => {});
    return () => void (on = false);
  }, [view.seq, walker?.id, handPoints, spareStrain]);
  const farReach = spareStrain && far?.seq === view.seq ? far.cells : [];
  const allCells = [...nearCells, ...farCells(farReach, handPoints, nearCells)];
  const moveCells = allCells.length ? allCells : null;
  /** 走到标出来的一格。要补疲劳的先问一句，再点同一格也算答应。手指点的，路上有多花的、会触发什么的也先看清。 */
  const walkTo = async (figureId: string, x: number, y: number) => {
    setOnto(null);
    const strain = moveCells?.find((c) => c.x === x && c.y === y)?.strain ?? 0;
    // 要补疲劳的当场就问，不等路线。前面点的那格还在等答复的话就不作数了，再点回去得重新看。
    if (strain) tapped.current.asking = "";
    // 手指没有悬停：占好几格的先点一下看清占哪几格、打得到谁，再点同一处才走。
    const again = strainAsk?.x === x && strainAsk.y === y;
    const first = !again && (strain > 0 || (finger.touching() && (wide(walker) || (await lookFirst(x, y)))));
    if (first === null) return;
    if (first) return setStrainStep({ x, y, strain, seq: view.seq });
    // 画着哪条路就交哪条路。
    const path = routed?.key === landKey && routed.x === x && routed.y === y ? routed.steps.map((s) => ({ x: s.x, y: s.y, ...(s.rotate ? { rotate: true } : {}) })) : undefined;
    // 疲劳和移动一次交上去，服务器算同一步：撤销一次就整趟退回，没走成也不扣疲劳。没走成时提示留着，再点一下接着走。
    if (await run({ type: "figure.move", figureId, x, y, ...(strain ? { strain } : {}), ...(path ? { path } : {}) })) setStrainStep(null);
  };
  const movingId = moveCells ? (view.action?.figureId ?? null) : null;
  const wide = (f: Figure | null | undefined) => Boolean(f && f.w * f.h > 1);
  // 正在看别的棋子的移动范围（详情里点了“看移动范围”）：地图只画它的范围，点格子也不走正在行动的棋子，
  // 收起预览或换选中就恢复（审计 TAU-081）。
  const walkCells = reach !== null && selectedId !== movingId ? null : moveCells;
  // 鼠标指着能走到的格子就画出会走的路线，绕开谁、从哪边过一眼看得到。正在行动的用服务器随落点给的连线，预览范围用查询里的上一步。
  const mapReach = ahead ?? (walkCells ? null : reach);
  const routeSize = view.figures.find((f) => f.id === (mapReach && !ahead ? selectedId : view.action?.figureId));
  const routeTo = useMemo(() => {
    const linksOf = (cells: ReachCell[]) => cells.flatMap((c) => (c.previous ? [[c.x, c.y, c.previous.x, c.previous.y] as MoveLink] : []));
    const links: MoveLink[] = mapReach ? linksOf(mapReach) : (moveOption?.moveLinks ?? []);
    const farLinks = mapReach ? [] : linksOf(farReach);
    const near = new Set(nearCells.map((c) => `${c.x},${c.y}`));
    const ends = new Set((mapReach ? mapReach.filter((c) => c.canEnd) : (moveCells ?? [])).map((c) => `${c.x},${c.y}`));
    if ((!links.length && !farLinks.length) || !ends.size) return undefined;
    // 占好几格的棋子按底座左上格记路，线从底座中间画。
    const [dx, dy] = routeSize ? [(routeSize.w - 1) / 2, (routeSize.h - 1) / 2] : [0, 0];
    return (px: number, py: number) => {
      const { x, y } = (wide(routeSize) && spotAt(stops, { x: px, y: py }, occupied)) || { x: px, y: py };
      return ends.has(`${x},${y}`) ? walkRoute(mapReach || near.has(`${x},${y}`) ? links : farLinks, x, y)?.map(([a, b]): [number, number] => [a + dx, b + dy]) : undefined;
    };
    // 桌面每动一次 view 都换新的，范围和落点跟着它变。
  }, [view, mapReach, walkCells === null, far]);
  const faint = useMemo(() => (bridge && ahead ? ahead.map((c) => ({ ...c, faint: true })) : ahead), [bridge, ahead]);
  // 指着落点就画出整块底座和花费，再问服务器从那里打得到谁：不用走过去才发现够不着、扑不到（用户 12-31 那局 8 次撤销都在这上面）。
  const shownReach: MapCell[] | null = faint ?? walkCells ?? reach;
  const stops = shownReach && routeSize ? walkSpots(shownReach, routeSize) : [];
  const baseAt = (s: WalkSpot | undefined): Base | undefined => s && { x: s.x, y: s.y, w: s.w, h: s.h, ...(wide(routeSize) && s.cell.cost > 0 ? { note: String(s.cell.cost) } : {}) };
  /** 点这一格是走到哪儿：占好几格的棋子，点底座会盖到的哪一格都行。 */
  const stopAt = (x: number, y: number) => (walkCells && walker ? spotAt(walkSpots(walkCells, walker), { x, y }, occupied) : undefined);
  // 大棋子挪一格，新位置和自己的底座重叠，那格的高亮压在棋子底下；能停进去的别的棋子的格子也一样。都在棋子上面框一下。
  const occupiedWalk = myChoice || targeting || interacting || doorMode ? [] : (walkCells ?? []).filter(occupied);
  // 右栏目标里指着（或点了）“终端还剩 4 个”：地图上把这几个框出来。点的没有“离开”，过几秒自己收。
  // still：标记刚翻开时自己框的。不挪地图，免得抢走正在选的落点；地图露出来以后多留一会儿。
  const [seek, setSeek] = useState<Seek | null>(null);
  const seekLeft = seekTime(seek, { stage: stageOn, story: storyOn, recap: recapOn });
  useEffect(() => {
    if (seekLeft === null) return;
    const t = setTimeout(() => setSeek(null), seekLeft);
    return () => clearTimeout(t);
  }, [seek, seekLeft]);
  const goals = useGoals(live, veiled || playing, Boolean(follow?.motion), (ids) => setSeek({ ids, hold: true, still: true }));
  /** 战斗画面里指着给格挡的守卫：地图上框出来。 */
  const pointGuard = (figureIds: string[] | null) => setSeek(figureIds && { ids: figureIds, hold: false });
  // 问号换成正面没有动静：把刚翻开的这几枚框出来，找得到是哪个变了。
  const lastTokens = useRef(view.tokens);
  useEffect(() => {
    const ids = turnedUp(lastTokens.current, view.tokens);
    lastTokens.current = view.tokens;
    if (ids.length) setSeek({ ids, hold: true, still: true });
  }, [view.tokens]);
  // 占好几格的物件，附加的几格也一起框；目标直接点名附加的那一格时也认。
  const seekMarks: NonNullable<MapViewProps["marks"]> = seek ? view.tokens.filter((t) => seek.ids.includes(t.attackTargetId ?? t.id) || seek.ids.includes(t.id)).map((t) => ({ x: t.x, y: t.y, key: `seek:${t.id}`, tokenId: t.id, seek: true })) : [];
  // 目标里说的是一枚棋子（要保护的那位），框它占的格子。
  if (seek) for (const f of view.figures) if (seek.ids.includes(f.id)) seekMarks.push(...figureCells(f).map((c) => ({ ...c, key: `seek:${f.id}:${c.x},${c.y}`, seek: true })));
  const seekFocus = Boolean(seek?.hold && !seek.still && seekMarks.length);
  // 要打谁用红色准星，别的等我挑的都用“轮到你选”的黄色框；门都是框住整扇。
  const aiming = myChoice ? Boolean(myChoice.kind?.startsWith("attack.")) : targeting !== null;
  const look = aiming ? { target: true } : { pick: true };
  const doorFrameOf = (d: DoorObject, hot: boolean) => ({ x: Math.floor(d.cx), y: Math.floor(d.cy), key: d.id, edges: d.edgeIds, ...look, hot });
  // 开着攻击确认时只框正在打的那一个，别的候选先收起来。
  const struck = targeting ? confirming?.props.target.id : undefined;
  const aimMarks = struck ? marksOf(struck) : targetMarks;
  const targetDoors = doors.filter((d) => (struck ? d.id === struck : pickTargets.includes(d.id))).map((d) => doorFrameOf(d, d.id === hotTarget));
  const choiceFrames = onePerPlace([
    ...choiceMarks.map((m) => ({ ...m, ...(m.cell ? {} : look), edges: doors.find((d) => d.id === m.door)?.edgeIds, hot: m.key === hoverOption })),
    ...doors.filter((d) => choiceDoorIds.has(d.id)).map((d) => doorFrameOf(d, d.id === hoverOption)),
  ]);
  const pickable = choiceFrames.length || occupiedChoice.length || hotTile.length
    ? [
        ...choiceFrames,
        ...occupiedChoice.map((c) => ({ ...c, cell: true, hot: c.key === hoverOption })),
        ...hotFootprint.map((c) => ({ ...c, key: `${hoverOption}:${c.x},${c.y}`, cell: true, hot: true })),
        ...hotTile,
      ]
    : aimMarks.length || targetDoors.length
      ? [...aimMarks.map((m) => ({ ...m, ...("cell" in m ? {} : look) })), ...targetDoors]
      : pickMarks.length
        ? pickMarks
        : regionMarks.length
        ? regionMarks
        : occupiedWalk.length
        ? occupiedWalk.map((c) => ({ x: c.x, y: c.y, key: `walk:${c.x},${c.y}`, cell: true }))
        : swapMarks.length
        ? swapMarks
        : undefined;
  // 能完成目标的物件自己亮起来，走到旁边就看得见；做了就赢的再亮一档，对方那边也亮。
  const deedCells = (target: Deed["targets"][number]): { x: number; y: number; tokenId?: string }[] =>
    target.kind === "region"
      ? (interactOption?.targetRegions?.find((r) => r.id === target.id)?.cells ?? [])
      : target.kind === "figure"
        ? view.figures.filter((f) => f.id === target.id).flatMap(figureCells)
        : target.kind === "token"
          ? view.tokens.filter((t) => objectHost(view.tokens, t).id === target.id || t.id === target.id).map((t) => ({ x: t.x, y: t.y, tokenId: t.id }))
          : [];
  const goalMarks: NonNullable<MapViewProps["marks"]> = myChoice || targeting || interacting || doorMode || tokenOn || benchOn || pickFigures.length
    ? []
    : litDeeds(view).flatMap(({ target, wins }) => [
        ...doors.filter((d) => target.kind === "door" && d.id === target.id).map((d) => ({ ...doorFrameOf(d, wins), key: `goal:${d.id}` })),
        ...deedCells(target).map((c) => ({ x: c.x, y: c.y, ...(c.tokenId ? { tokenId: c.tokenId } : {}), key: `goal:${target.id}:${c.x},${c.y}`, pick: true, hot: wins })),
      ]);
  const marks: MapViewProps["marks"] = goalMarks.length + seekMarks.length ? [...(pickable ?? []), ...goalMarks, ...seekMarks] : pickable;

  // 点开正在走的棋子的详情时，详情停在地图右下，常把棋子和它身边的可落格盖住（棋子在图右半边时）：
  // 让地图挪开。挪一下就能把全部可落格露出来最好（focusWide），不然只露棋子和周围两格，免得走得远的棋子一选就把地图缩小。
  // 刚激活、还没点“移动行动”时也让：小窗口上详情一出来就压住行动的那枚。
  const actingId = view.you !== null && view.activation?.seat === view.you ? (view.action?.figureId ?? null) : null;
  // 打完接着走时骰卡还开着，也会盖住可落格。
  // 轮到自己动手、手上又没在选别的：现在打得到的敌人和物件脚下描一圈，点它就看这次攻击的预估，不用先按“攻击”。
  const attackNow = actingId && !view.action?.choice && !targeting && !interacting && !doorMode && !tokenOn && !benchOn && !pickFigures.length ? option(view, "attack") : undefined;
  const hittable = attackNow?.enabled ? (attackNow.targetIds ?? []) : [];
  const foesInRange = view.figures.filter((f) => f.owner !== view.you && hittable.includes(f.id)).map((f) => f.id);
  // 多格物件服务器只说主标记，附加的几格一起描。
  const objectsInRange = view.tokens.filter((t) => hittable.includes(objectHost(view.tokens, t).id)).map((t) => t.id);
  const doorsInRange = doors.filter((d) => hittable.includes(d.id));
  const inRange = [...foesInRange, ...objectsInRange, ...doorsInRange.map((d) => d.id)];
  // 指挥舱：轮到这枚棋子、手里没有移动点时，不用指着“移动”也先淡淡标出花了行动能走到哪。桌面一变上面那处会清掉，这里再问一次。
  const peekId = bridge && actingId && !moveCells && !view.action?.choice && !targeting && !interacting && !doorMode && !tokenOn && !benchOn && !pickFigures.length && option(view, "move")?.enabled ? actingId : null;
  useEffect(() => {
    if (bridge) previewMove(view.figures.find((f) => f.id === peekId) ?? null);
  }, [bridge, peekId, desk]);
  // 从指着的落点打得到谁。走过去以后没有行动了，打得到也没用，不画；挑特殊行动的落点时不算，放下就能打。
  const lander = choiceCells.length ? view.figures.find((f) => f.id === myChoice?.figureId && f.x !== null) : routeSize;
  const actsThen = choiceCells.length ? 1 : lander?.id === view.action?.figureId ? (view.action?.actionsLeft ?? 0) - (ahead ? 1 : 0) : 1;
  // 问的时候是哪一刻的桌面。推来新的、续问下一步、换了棋子、断过线，旧线当场作废，还没回来的也不算；鼠标停在原处的再问一次。
  const landKey = [connection, live.viewOrder ?? 0, myChoice?.id, lander?.id, actsThen].join(" ");
  const [struckFrom, setStruckFrom] = useState<{ key: string; lines: Strike[] } | null>(null);
  const strikes = struckFrom?.key === landKey ? struckFrom.lines : null;
  const landOn = useRef<{ base: Base | null; n: number }>({ base: null, n: 0 });
  // 指着的落点怎么走过去：每步花几点、沿途会碰上什么。花了移动点才走得动，还没点“移动”时问不出来，只画线。
  const [routed, setRouted] = useState<{ key: string; figureId: string; x: number; y: number; steps: RouteStep[] } | null>(null);
  const routeAsk = (x: number, y: number): RouteAsk | null => {
    if (choiceCells.length) return myChoice?.kind === "action.inserted" && lands ? { figureId: lands.id, x, y, choiceId: myChoice.id } : null;
    if (!walker || !walkCells || mapReach) return null;
    const strain = moveCells?.find((c) => c.x === x && c.y === y)?.strain;
    // 线已经画出来了，就问这一条。占好几格的连线里没有转向，让服务器自己找。
    const path = wide(walker) ? undefined : routeTo?.(x, y)?.slice(1).map(([px, py]) => ({ x: px, y: py }));
    return { figureId: walker.id, x, y, ...(path ? { path } : {}), ...(strain ? { strain } : {}) };
  };
  /** 问不出来（旧服务器、断线）就当没有，照原来的走。 */
  const askRoute = async (ask: RouteAsk | null): Promise<RouteReply | null> => (ask && actions.queryRoute ? await actions.queryRoute(ask).catch(() => null) : null);
  // 桌面变了、改成选攻击或互动的目标了，刚才点的那一格就不走了。
  const tapKey = [connection, view.seq, myChoice?.id, targeting, interacting, doorMode, tokenOn?.id, benchOn?.id].join(" ");
  tapped.current.key = tapKey;
  /** 手指点的这一下要不要先看清再走。问的工夫里又点了别处、桌面变了，这一下就不算，是 null。不让人等：没答复又点了同一格，或者过了 0.4 秒，就直接走。 */
  const lookFirst = async (x: number, y: number): Promise<boolean | null> => {
    const n = ++tapped.current.n;
    const at = `${x},${y} ${tapKey}`;
    if (tapped.current.asking === at) {
      tapped.current.asking = "";
      return false;
    }
    tapped.current.asking = at;
    // 手已经按在“攻击”这类键上了，松手才算点。答复赶在这中间回来，就会先多走一步，所以一按下就作废。
    const pressed = (e: PointerEvent) => {
      if ((e.target as Element).closest("button")) tapped.current.n++;
    };
    window.addEventListener("pointerdown", pressed, true);
    const r = await Promise.race([askRoute(routeAsk(x, y)), new Promise<null>((go) => setTimeout(go, 400, null))]);
    window.removeEventListener("pointerdown", pressed, true);
    if (tapped.current.asking === at) tapped.current.asking = "";
    if (n !== tapped.current.n || tapped.current.key !== tapKey) return null;
    return Boolean(r?.ok && worthLook(r.steps));
  };
  const lookFrom = (base: Base | null) => {
    const n = ++landOn.current.n;
    landOn.current.base = base;
    setStruckFrom(null);
    setRouted(null);
    if (!base) return;
    // 鼠标一路划过去的不问，停住了才问。
    window.setTimeout(() => {
      if (landOn.current.n !== n) return;
      const ask = routeAsk(base.x, base.y);
      void askRoute(ask).then((r) => r?.ok && landOn.current.n === n && r.viewOrder === (live.viewOrder ?? 0) && setRouted({ ...ask!, key: landKey, steps: r.steps }));
      if (!lander || lander.owner !== view.you || actsThen < 1 || !actions.queryLanding) return;
      actions.queryLanding(lander.id, base.x, base.y).then(
        (r) => landOn.current.n === n && r.viewOrder === (live.viewOrder ?? 0) && setStruckFrom({ key: landKey, lines: strikesFrom(base, r, view.figures, view.tokens, doors) }),
        () => {},
      );
    }, 80);
  };
  useEffect(() => lookFrom(landOn.current.base), [landKey]);
  const walkLook = useMemo(() => {
    const f = routed?.key === landKey ? view.figures.find((x) => x.id === routed.figureId) : undefined;
    if (!f || f.x === null || f.y === null) return null;
    return routeLook({ id: f.id, x: f.x, y: f.y, w: f.w, h: f.h }, routed!.steps, (id) => {
      const other = view.figures.find((x) => x.id === id);
      return other && sayFigure(other, units, view);
    });
  }, [routed, landKey]);

  // 点了没亮的敌人、物件：问一句为什么不行，写在状态条上，差几格、被什么挡着、换到哪儿就行画在地图上。
  const [why, setWhy] = useState<Why | null>(null);
  const [whyTold, setWhyTold] = useState<{ why: Why; key: string; reason: TargetReason } | null>(null);
  const whyLive =
    why && actions.queryTargetReason && stillAsking(why, { seq: view.seq, actor: view.action?.figureId, choice: myChoice?.id, attack: targeting, interact: interacting, selected: selectedId }) ? why : null;
  const whyKey = whyLive && [connection, live.viewOrder ?? 0].join(" ");
  useEffect(() => {
    if (!whyLive) return;
    let on = true;
    const { seq, aiming, go, ...ask } = whyLive;
    // 连着点好几个的，停下来才问最后一个。
    const t = window.setTimeout(() => {
      actions.queryTargetReason!(ask).then(
        (r) => {
          // 桌面已经换了的不算，新的一份推来会再问。
          if (!on || r.viewOrder !== (live.viewOrder ?? 0)) return;
          if (!r.ok && r.reason) return setWhyTold({ why: whyLive, key: whyKey!, reason: r.reason });
          setWhy(null);
          if (aiming) go();
        },
        () => {
          if (!on) return;
          setWhy(null);
          if (aiming) go();
        },
      );
    }, 120);
    return () => {
      on = false;
      window.clearTimeout(t);
    };
  }, [whyLive, whyKey]);
  useEffect(() => {
    if (why && !whyLive) setWhy(null);
  }, [why, whyLive]);
  // 只多了条聊天这类推送，话先留着，等新答复来换；桌面走了一步 whyLive 就没了。
  const whyActor = whyLive && view.figures.find((f) => f.id === whyLive.figureId);
  const whyNear = whyTold?.key === whyKey ? (whyTold?.reason.nearest ?? null) : null;
  const whyShown =
    whyLive && whyActor && whyTold?.why === whyLive && worthSaying(whyTold.reason, whyLive.aiming)
      ? {
          text: whyText(whyTold.reason, whyLive.action, (id) => {
            const f = view.figures.find((x) => x.id === id);
            return f && sayFigure(f, units, view);
          }),
          near: whyNear,
          marks: whyMarks({ ...whyTold.reason, nearest: whyNear }, whyActor, whyLive.target, { figures: view.figures, tokens: view.tokens, doors }),
        }
      : null;
  // 能走的格子正亮着时，这格上已经写了花几点，不再写一遍。
  const whyStep = whyShown?.marks.step && { ...whyShown.marks.step, ...(!targeting && !interacting && stops.some((s) => s.x === whyShown.marks.step!.x && s.y === whyShown.marks.step!.y) ? { note: undefined } : {}) };
  const whyBlock: NonNullable<MapViewProps["marks"]> = whyShown
    ? [
        ...whyShown.marks.block.cells.map((c) => ({ ...c, key: `why:${c.x},${c.y}`, seek: true })),
        ...(whyShown.marks.block.edges.length ? [{ x: 0, y: 0, key: "why:edge", edges: whyShown.marks.block.edges, pick: true, soft: true }] : []),
      ]
    : [];
  /** 照建议的路走过去。手里点数不够的先花一个行动；没走成就停在那儿，不接着交下一步。 */
  const goNear = async () => {
    const [figureId, near] = [whyLive!.figureId, whyShown!.near!];
    setWhy(null);
    setGoing(true);
    if (!near.usesMoveAction || (await run({ type: "action.move" }))) await run({ type: "figure.move", figureId, x: near.x, y: near.y, path: near.path.map((p) => ({ x: p.x, y: p.y, ...(p.rotate ? { rotate: true } : {}) })) });
    setGoing(false);
  };
  /** 选目标时点到的：亮着的照常做，没亮的问为什么。自由桌面没有亮不亮，也照常做。 */
  const aimOr = (action: "attack" | "interact", figureId: string, target: AttackTarget, go: () => void) => {
    if (pickTargets.includes(target.id) || view.action?.figureId !== figureId || !actions.queryTargetReason) return go();
    setWhy({ figureId, action, target, ...(action === "attack" && liveWeapon ? { weaponId: liveWeapon } : {}), seq: view.seq, aiming: true, go });
  };
  /** 没在选目标，直接点了圈外的敌人：看他资料的同时，说一句差在哪。没行动了就不说。刚发动的能力正在选目标时，点到选不了的那个也说。 */
  const peekWhy = (f: Figure) => {
    const actor = view.action?.figureId;
    // 是哪条能力在问由服务器从这一问认，刷新以后也认得；不是能力选目标的它答不上来，照旧只开资料。
    if (myChoice?.id && actor) setWhy({ figureId: actor, action: "effect.activate", choiceId: myChoice.id, target: { kind: "figure", id: f.id }, seq: view.seq, aiming: false, go: () => {} });
    // 一个都打不到时攻击项整个是灰的，差在哪照样去问：隔着墙、够不着的说清楚，别的原因回来也不说（worthSaying）。
    const o = actingId && !myChoice && f.owner !== view.you && !f.defeated && (view.action?.actionsLeft ?? 0) > 0 ? option(view, "attack") : undefined;
    if (o) setWhy({ figureId: actingId!, action: "attack", target: { kind: "figure", id: f.id }, seq: view.seq, aiming: false, go: () => {} });
  };
  /** 点的是建议走过去的那一处。 */
  const onNear = (x: number, y: number) => Boolean(whyShown?.near && whyShown.marks.step && landingAt([{ ...whyShown.marks.step, key: "" }], x, y));
  /** 直接点圈里的：当场打开这次攻击的预估。 */
  const lookAttack = (target: AttackTarget, cell?: { x: number; y: number }) => {
    if (lastAct && holdWin(() => lookAttack(target, cell))) return;
    setOnto(null);
    setTargeting(actingId);
    attack(actingId!, target, cell);
  };
  const [onto, setOnto] = useState<HitOrStep | null>(null);
  const ontoAsk = onto?.seq === view.seq && (onto.deed ? deedOn(onto.target.kind, onto.target.id) : inRange.includes(onto.target.id)) ? onto : null;
  const mover = actingId && ((selectedId === actingId && !detailsHidden) || fightCells) ? view.figures.find((f) => f.id === actingId && f.x !== null) : undefined;
  const moverFocus = mover
    ? [
        { x: Math.max(0, mover.x! - 2), y: Math.max(0, mover.y! - 2) },
        { x: Math.min(view.map.width - 1, mover.x! + mover.w + 1), y: Math.min(view.map.height - 1, mover.y! + mover.h + 1) },
      ]
    : undefined;
  const askedFor = view.figures.find((f) => f.id === view.action?.choice?.figureId && f.x !== null);
  // 对方刚动过的地方，镜头跟过去；轮到自己走棋子了就不管它。
  // 剧情里上场的、打开的先带过去看，自己的棋子正在行动也一样；看上三秒，或接着做下一步，就回来。
  const [looked, setLooked] = useState(0);
  const coming = hits.cells.length > 0 && looked !== hits.at;
  useEffect(() => {
    if (!coming) return;
    const t = window.setTimeout(() => setLooked(hits.at), 3000);
    return () => window.clearTimeout(t);
  }, [coming, hits.at]);
  // 对方那几步放完、轮到自己挑谁行动时也不再跟着：最后一步还记着，不撤掉的话镜头一直停在对方那边。
  const myPick = awaitingMe(live) && !view.action?.figureId;
  const beatCells = coming ? hits.cells : !mover && !myPick && follow?.beat?.cells.length ? follow.beat.cells : undefined;
  // 攻击结算完、还有移动点：接下来要点的是可落格，不再只顾着露出交战双方。
  const walkOn = Boolean(mover && walkCells && fightRoll?.applied);
  // 大型棋子转向（#252）：花费移动点项给了 rotationOptions 就在地图上摆转向钮，选中后把那格作为一步带 rotate 的路线交上去。
  // 转向后宽高对调，底座按棋子现在的 w、h 反过来画；等待选、选目标、摆放时先不摆。
  const rotating = moveOption?.enabled && moveOption.rotationOptions?.length && !myChoice && !targeting && !interacting
    ? view.figures.find((f) => f.id === view.action?.figureId && f.x !== null)
    : undefined;
  // 转向钮摆在转向后新占的那几格中间：几个落点的钮各在不同的地方，也看得出往哪边转。
  const rotations = rotating
    ? moveOption!.rotationOptions!.map(([x, y], i) => {
        const own = figureCells(rotating);
        const cells = Array.from({ length: rotating.w * rotating.h }, (_, i) => ({ x: x + (i % rotating.h), y: y + Math.floor(i / rotating.h) }));
        const added = cells.filter((c) => !own.some((o) => o.x === c.x && o.y === c.y));
        const pick = added.length ? added : cells;
        const cx = pick.reduce((s, c) => s + c.x + 0.5, 0) / pick.length;
        const cy = pick.reduce((s, c) => s + c.y + 0.5, 0) / pick.length;
        const cost = moveOption!.rotationCosts?.[i];
        const spent = moveOption!.rotationDetails?.[i] ?? (cost === undefined ? null : { cost, difficultExtra: 0, enemyExtra: 0 });
        const title = `转向到这里${spent ? `（${costText(spent)}）` : ""}`;
        return { key: `${x},${y}`, x, y, w: rotating.h, h: rotating.w, cx, cy, title };
      })
    : undefined;

  // 入座被拒（对方刚坐下、房间满了、已在别的座位）时要说原因，不然点了没反应（界面检查第 24 条）。
  const takeSeat = (seat: Seat) => {
    setError(null);
    actions.takeSeat(seat).then(
      (r) => {
        if (!r.ok) setError(r.error ?? "没能入座");
      },
      (e) => setError(e instanceof Error ? e.message : String(e)),
    );
  };

  // 从“再来一局”进来的：坐回上一局那边（SkirmishEnd 记下的）。那边已经有人就照常自己选。
  useEffect(() => {
    const seatKey = `table-seat:${view.roomId}`;
    const seat = sessionStorage.getItem(seatKey) as Seat | null;
    if (!seat || live.you !== null) return;
    sessionStorage.removeItem(seatKey);
    if (!view.seats[seat].playerId) takeSeat(seat);
  }, [view.roomId, live.you]);

  const showReach = (f: Figure) => {
    if (reach) return dropReach();
    askReach(f);
  };

  // 正在选攻击目标、互动对象或落点时，状态条第一行就是这件事：可选的目标、武器和取消都在这里（审计第 23 条）。
  // Esc 也能取消（见上面的键盘处理）。
  const cancelPrompt = () =>
    benchOn ? setBenchPick(null) : tokenOn ? setTokenPick(null) : doorMode ? setDoorPick(null) : targeting ? setTargeting(null) : interacting ? setInteracting(null) : setFigurePick(null);
  const promptText = benchOn
    ? `点要放 ${sayFigure(benchOn, units, view)} 的格子`
    : tokenOn
      ? `点 ${tokenPick!.name} 的新位置`
      : doorMode
        ? doorMode === "place"
          ? "点要放门的位置"
          : "点要打开的门"
        : targeting
          ? "点要攻击的目标"
          : interacting
            ? interactRegions.length
              ? "点要互动的区域、门、标记物或棋子"
              : "点要互动的门、标记物或棋子"
            : pickFigures.length > 0
              ? pickGroup
                ? "点先行动的棋子"
                : "点接着行动的棋子"
              : null;
  // 跟着这句话的按钮：武器、目标、候选的棋子。
  const promptPicks = benchOn || tokenOn || doorMode ? null : targeting ? (
    <>
      {/* 两把以上武器才让先选：一把时直接用它。再点一次选中的就回到不限武器。 */}
      {view.action && targeting === view.action.figureId && weapons.length > 1 && (
        <span className="hud-prompt-group">
          {weapons.map((w) => (
            <button
              key={w.cardId}
              className={w.cardId === liveWeapon ? "on" : undefined}
              aria-pressed={w.cardId === liveWeapon}
              disabled={w.targetIds.length === 0}
              title={w.targetIds.length === 0 ? "这件武器够不到任何目标" : undefined}
              onClick={() => setWeapon(w.cardId === liveWeapon ? null : w.cardId)}
            >
              {weaponLabel(w.label, view.zones, pkg.cards, w.cardId)}
            </button>
          ))}
        </span>
      )}
      {handWeapons.length > 1 && (
        <span className="hud-prompt-group">
          {handWeapons.map((w, i) => {
            const on = handWeapons.some((x) => x.id === weapon) ? w.id === weapon : i === 0;
            return (
              <button key={w.id} className={on ? "on" : undefined} aria-pressed={on} onClick={() => setWeapon(w.id)}>
                {w.name}
              </button>
            );
          })}
        </span>
      )}
      {view.action && targeting === view.action.figureId && targetList.length > 0 && (
        <span className="hud-prompt-group" onMouseLeave={() => setHotTarget(null)}>
          {targetList.map((t) => (
            <button
              key={t.target.id}
              onMouseEnter={() => setHotTarget(t.target.id)}
              onFocus={() => setHotTarget(t.target.id)}
              onBlur={() => setHotTarget(null)}
              onClick={() => attack(targeting, t.target)}
            >
              {t.label}
            </button>
          ))}
        </span>
      )}
    </>
  ) : interacting ? (
    <>
      {targetList.length > 0 && (
        <span className="hud-prompt-group" onMouseLeave={() => setHotTarget(null)}>
          {targetList.map((t) => (
            <button
              key={t.target.id}
              onMouseEnter={() => setHotTarget(t.target.id)}
              onFocus={() => setHotTarget(t.target.id)}
              onBlur={() => setHotTarget(null)}
              onClick={() => interactWith(interacting, t.target)}
            >
              {t.label}
            </button>
          ))}
        </span>
      )}
    </>
  ) : pickFigures.length > 0 ? (
    <span className="hud-prompt-group" onMouseLeave={() => setHotTarget(null)}>
      {pickFigures.map((f) => (
        <button key={f.id} onMouseEnter={() => setHotTarget(f.id)} onFocus={() => setHotTarget(f.id)} onBlur={() => setHotTarget(null)} onClick={() => pickFigure(f)}>
          {sayFigure(f, units, view)}
        </button>
      ))}
    </span>
  ) : null;

  // 右下角（手机上从屏幕底部升起）的详情：选中的棋子、门或标记，同时只有一个。
  const closeDoor = () => setDoorId(null);
  const closeToken = () => (tokenOn ? shutDetails() : setTokenId(null));
  const details = detailsHidden
    ? null
    : selected
      ? {
          id: selected.id,
          close: closeDetails,
          card: (
            <Inspector
              figure={selected}
              bare={bridge}
              view={view}
              pkg={pkg}
              unit={figureFace(units.get(selected.unitDefId), selected, view, pkg)}
              reachOn={reach !== null}
              canMoveAhead={!moveCells && Boolean(option(view, "move")?.enabled)}
              measure={measure}
              onReach={() => showReach(selected)}
              onPlace={
                benchable(selected)
                  ? () => pickSpot(selected, false)
                  : statusGroup(selected)
                    ? () => deployGroup(statusGroup(selected)!)
                    : undefined
              }
              placeOn={benchOn?.id === selected.id && !benchPick?.reason}
              onPlaceOne={statusReserve(selected) ? () => pickSpot(selected, true) : undefined}
              placeOneOn={benchOn?.id === selected.id && Boolean(benchPick?.reason)}
              onClose={closeDetails}
              onAttack={view.you ? () => aimAt(selected.id) : undefined}
              targeting={targeting === selected.id}
              run={run}
              askReason={askReason}
            />
          ),
        }
      : selectedDoor && view.you && !roster
        ? {
            id: selectedDoor.id,
            close: closeDoor,
            card: (
              <DoorInspector
                key={selectedDoor.id}
                door={selectedDoor}
                actor={myActor ? doorActor(view, myActor, selectedDoor.id) : null}
                seatName={seatName}
                reclaim={placement?.doorIds.includes(selectedDoor.id) ? placement.strainCost : null}
                onClose={closeDoor}
                free={freeObjects(view)}
                paused={Boolean(view.action?.choice)}
                run={runOrCheck}
                askReason={askReason}
              />
            ),
          }
        : selectedToken
          ? {
              id: selectedToken.id,
              close: closeToken,
              card: (
                <TokenInspector
                  key={selectedToken.id}
                  token={selectedToken}
                  view={view}
                  units={units}
                  def={selectedToken.defId ? tokenDefs.get(selectedToken.defId) : undefined}
                  story={Boolean(live.story)}
                  scoring={Boolean(controlTokenDef) && selectedToken.defId === controlTokenDef}
                  lastFigure={lastFigure.current}
                  seatName={seatName}
                  onClose={closeToken}
                  run={runOrCheck}
                  askReason={askReason}
                  moving={tokenOn?.id === selectedToken.id}
                  onMove={(name) => {
                    if (tokenOn) return setTokenPick(null);
                    setAsk(null);
                    setBenchPick(null);
                    setDoorPick(null);
                    setFigurePick(null);
                    setTargeting(null);
                    setInteracting(null);
                    setTokenPick({ id: selectedToken.id, name });
                    clearMap();
                  }}
                />
              ),
            }
          : null;

  // 指挥舱没有常摆着的座位条：点开一枚棋子，它这一组的装备和附牌跟在详情后面。
  const gearOf = bridge && selected ? view.groups.find((g) => g.figureIds.includes(selected.id)) : undefined;
  const gear = gearOf && (
    <ul className="desk-gear">
      {gearOf.heroId && (
        <li>
          <HeroCards view={view} pkg={pkg} seat="p2" heroId={gearOf.heroId} run={run} />
        </li>
      )}
      <AttachedCards view={view} pkg={pkg} group={gearOf} run={run} />
    </ul>
  );
  // 指挥舱的详情装在一块机壳里，贴着那一方的队伍弹出来；手机上从底下升起，不用给地图让位。
  const detailCard = details && (bridge ? <div className={`desk-detail ${selected?.owner ?? ""}`} data-cover={dock.narrow ? undefined : true}>{details.card}{gear}</div> : details.card);
  // 剧本任务要等有结局才能结算（后端会拒），没结局前不给这个入口；要提前收场由指挥官在侧栏“结束任务”里选结局。
  const openSettle =
    view.campaignId && view.campaignTaskStatus === "active" && (!live.story || live.story.result)
      ? () => (live.story?.result ? setStoryAsk({ what: "end", n: Date.now() }) : setSettling(true))
      : undefined;
  const openBrief = view.mode === "campaign" || scenarioNotes ? () => setStoryAsk({ what: "brief", n: Date.now() }) : undefined;
  // 只有指挥官方有这个入口。
  const openScript = scriptFor(live) ? () => setStoryAsk({ what: "script", n: Date.now() }) : undefined;
  const farSeat = (
    <SeatPanel side="far" purse={purse} crates={crates} onCrates={() => setCratesShown(true)} view={view} pkg={pkg} units={units} seat={foe} selectedId={selectedId} onSelect={select} run={run} onAgenda={onAgenda} pickGroups={early ? undefined : choiceGroupIds} onPickGroup={resolveChoice} />
  );
  const nearSeat = (
    <SeatPanel side="near" planning={planning} onPlanning={setPlanning} adding={adding} onAdding={setAdding} purse={purse} crates={crates} onCrates={() => setCratesShown(true)} view={view} pkg={pkg} units={units} seat={me} selectedId={selectedId} onSelect={select} run={run} queryPlays={actions.queryCommandPlays} onAgenda={onAgenda} pickGroups={early ? undefined : choiceGroupIds} onPickGroup={resolveChoice} />
  );
  const nameFigure = (id: string) => {
    const f = live.figures.find((x) => x.id === id);
    return f ? sayFigure(f, units, live) : "";
  };
  const goalBoard = <GoalBoard lines={goalLines(goals.view, seatName, nameFigure)} view={goals.view} crossed={goals.crossed} me={me} name={seatName} tokenDefs={tokenDefs} isHero={(id) => units.get(id)?.strain != null} guard={guarded(goals.view, units)} onSeek={(ids, hold = false) => setSeek((was) => (ids ? { ids, hold } : was?.hold ? was : null))} />;
  const { threatLevel, plain: numbers } = hudTrackers(view);
  const cardsOf = (seat: Seat) => {
    const held = view.zones.filter((z) => z.owner === seat && (z.kind === "hand" || z.kind === "play")).reduce((n, z) => n + z.count, 0);
    return held ? { label: `牌 ${held}`, open: () => (shutDetails(), setDrawer((d) => (d === seat ? null : seat))) } : undefined;
  };
  const squad = (seat: Seat) => (
    <Squad
      seat={seat}
      view={drawn}
      pkg={pkg}
      units={units}
      selectedId={selectedId}
      hits={follow?.motion ? hits.list : undefined}
      onSelect={(id) => select(id)}
      pickGroups={early ? undefined : choiceGroupIds.size ? choiceGroupIds : swapGroups}
      softPick={!choiceGroupIds.size}
      onPickGroup={choiceGroupIds.size ? resolveChoice : (id) => startGroup(view.groups.find((g) => g.id === id)!)}
      xp={purse?.xp}
      onCards={cardsOf(seat)}
      values={
        seat === "p1"
          ? numbers.map((t) => (t.id === "threat" ? <ThreatValue key={t.id} value={t.value} level={threatLevel} gain={view.threatPerRound} /> : <span key={t.id}>{t.name} <b>{t.value}</b></span>))
          : [
              purse?.credits != null && <span key="credits">信用点 <b>{purse.credits}</b></span>,
              crates &&
                <button key="crates" className="desk-crates" onClick={() => setCratesShown(true)}>
                  物资箱 <b>{crates.count}</b>
                </button>,
            ]
      }
    />
  );

  return (
    // 没连上（重连中、进房被拒）时整桌只看不能点：这时发的操作结果没法确认。
    <div className={bridge ? "table desk" : "table"} inert={connection !== "online"}>
      {!bridge && <TopBar
        view={settled ? view : live}
        onSettle={openSettle}
        onBriefing={openBrief}
        onScript={openScript}
        locked={settled}
        connection={connection}
        actions={actions}
        run={run}
        undo={undo}
        hold={going}
        artMode={artMode}
        overlay={overlay}
        onOverlay={() => setOverlay((v) => !v)}
        threeD={threeD}
        onThreeD={toggle3d}
        onResetView={() => resetView.current?.()}
        onTurnView={(cw) => turnView.current?.(cw)}
        mission={hasMission ? mission : null}
      />}
      {!bridge && farSeat}
      <main className="board" onPointerDownCapture={() => (pressedEarly.current = early)}>
        {(() => {
          const glide = beatCells !== undefined && !(seekFocus || hotTile.length || choiceCells.length || choiceFocus.length || targetFocus || pickMarks.length || askedFor);
          // 大地图只取一块时对准谁：正在行动的棋子连同周围三格（homeRing），没人在行动就是自己的棋子（旁观看全部）。跟着对方看时镜头归播报管。
          const acting = view.figures.find((f) => f.id === view.action?.figureId && f.x !== null);
          const home = glide
            ? undefined
            : acting
              ? figureCells(acting)
              : view.figures.filter((f) => f.x !== null && !f.defeated && (view.you === null || f.owner === view.you)).flatMap(figureCells);
          const pieceOn = (x: number, y: number, ids: string[]) => view.figures.find((f) => ids.includes(f.id) && figureCells(f).some((c) => c.x === x && c.y === y));
          /** 框里的棋子、标记被前面高的挡着，这一下落在它脚下那格：照样算点它。 */
          const framedAt = (x: number, y: number, ids: string[]): AttackTarget | undefined => {
            const f = pieceOn(x, y, ids);
            if (f) return { kind: "figure", id: f.id };
            const t = view.tokens.find((k) => k.x === x && k.y === y && (ids.includes(k.id) || ids.includes(objectHost(view.tokens, k).id)));
            return t && { kind: "token", id: ids.includes(t.id) ? t.id : objectHost(view.tokens, t).id };
          };
          /** 亮着的目标物件占着这一格的是哪个。 */
          const goalAt = (x: number, y: number) => deed?.targets.find((t) => deedCells(t).some((c) => c.x === x && c.y === y));
          const calling = [...pickFigures, ...nextUp].map((f) => f.id);
          // 正问要不要付疲劳走过去的那一格：框着等答复，问句盖住了地图就让开。
          const strainBase = strainAsk ? baseAt(stops.find((s) => s.x === strainAsk.x && s.y === strainAsk.y)) : undefined;
          const swapIds = swapTo.map((f) => f.id);
          const showToken = (id: string) => {
            setSelectedId(null);
            setDoorId(null);
            setReach(null);
            setMeasure(null);
            openDetails();
            setTokenId(id);
          };
          const mapProps: MapViewProps = {
            map: shownMap,
            movementLinks: view.movementLinks,
            bothRoutes,
            figures: drawn.figures,
            tokens: shownTokens,
            movingTokenId: view.action?.choice?.movingTokenId ?? null,
            units,
            tokenDefs,
            conditions,
            groupsActivated: activated,
            // 待选是替某一枚棋子做的：选中圈先移到它身上，选完回到原来选着的那枚。
            selectedId: askedFor?.id ?? selectedId,
            inRange,
            // 选攻击、互动目标时不标可落格：这时点空格是取消，不是走过去。
            reach: choiceCells.length
              ? choiceCells.map((c) => ({ x: c.x, y: c.y, canEnd: true, pick: true, ...(c.moveCost?.cost ? c.moveCost : { cost: -1 }) }))
              : targeting || interacting || doorMode || tokenOn
                ? null
                : wide(routeSize) && shownReach
                  ? spread(stops, occupied)
                  : shownReach,
            routeTo: choiceCells.length || targeting || interacting || doorMode || tokenOn ? undefined : routeTo,
            marks: whyBlock.length ? [...(marks ?? []), ...whyBlock] : marks,
            // 待选要点的格子（落点、准星）、挑先动棋子时的候选，都没有时是正在交战的双方：被状态条、骰卡或详情盖住时地图让开，免得要先拖地图才看得见。
            // 都没有时是自己正在行动的棋子：缩放过地图的，刚激活时状态条多一行会压住它。
            // 选板块时指着的那块排在最前：板块按钮多，待选区会盖住半张图。
            focus: broughtCells ? broughtCells : strainBase ? [{ x: strainBase.x, y: strainBase.y }, { x: strainBase.x + strainBase.w - 1, y: strainBase.y + strainBase.h - 1 }] : seekFocus ? seekMarks : hotTile.length ? hotTile : choiceCells.length ? choiceCells : choiceFocus.length ? choiceFocus : targetFocus ? targetFocus : pickMarks.length ? pickMarks : askedFor ? figureCells(askedFor) : walkOn && !coming ? moverFocus : (beatCells ?? fightCells ?? moverFocus ?? (acting && ((bridge && details) || view.activation?.seat === view.you) ? figureCells(acting) : undefined)),
            focusSpan: seekFocus || hotTile.length || choiceCells.length || choiceFocus.length ? undefined : targetSpan,
            bring: broughtCells !== null,
            keep: beside(view.figures.find((f) => f.id === selectedId && f.x !== null) ?? acting, view.map),
            glide,
            // 该自己动了、又没在跟着看：跟着看时挪开、放大的地图这时放回来。
            // 指挥舱点开详情也会让，关掉就放回来。
            settled: !glide && !strainBase && awaitingMe(live) !== null && !(bridge && details),
            focusWide: strainBase || seekFocus || hotTile.length || choiceCells.length || choiceFocus.length || targetFocus || pickMarks.length || askedFor || (fightCells && !walkOn) || !mover || !walkCells ? undefined : [...walkCells, ...(fightCells ?? [])],
            topInset: hudBottom + rows,
            hudSpace: hudBase + rows,
            // 指挥舱底下的机壳和两边的队伍一直在，整图适配时把地方留出来。
            bottomInset: bridge ? space.bottom + rows : undefined,
            sideInset: bridge ? space.side : undefined,
            fine: bridge,
            // 跟着对方看时，播报换了一句、冒了新的字也再让一次。
            dock: { key: glide ? [dock.key, beatOn && foeStep?.key, Boolean(follow?.left), hits.at].join(" ") : strainBase ? `${dock.key} 问` : dock.key, measure: dock.measure },
            refitKey: `${view.round}:${view.phase ?? ""}`,
            // 没人在行动时的待选（开局放英雄、状态阶段部署）选完了也放回来，不然轮到自己激活时地图还停在让位的地方。
            turnKey: view.action?.figureId ?? (view.action?.choice ? "choice" : ""),
            home,
            homeRing: acting ? 3 : 0,
            resetView,
            turnView,
            // 逐枚放置时已经选好的格子带序号，服务器记着。
            picked: myChoice?.placement?.selectedCells.map((c, i) => ({ ...c, n: i + 1 })),
            // 替正在行动的这枚挑落点时，只占一格的也画：放下就能打的，指着就看得到打得到谁。
            landing: big || (choiceCells.length && myChoice?.figureId === view.action?.figureId)
              ? (x, y) => landingFor(spots, x, y, crowd)
              : stops.length && !choiceCells.length && !targeting && !interacting && !doorMode && !tokenOn
                ? (x, y) => baseAt(spotAt(stops, { x, y }, occupied))
                : undefined,
            landed: ready ?? whyStep ?? strainBase,
            onLand: lookFrom,
            // 点了打不了的，图上留给那句原因。
            walk: whyShown ? null : walkLook,
            // 点了打不了的：只留说原因的那条线，不和从落点打得到谁的线搅在一起。
            strikes: whyShown ? whyShown.marks.line && [whyShown.marks.line] : strikes,
            rotations,
            onPoint: (at) => mapPoint.current?.(at),
            onRotate: (key) => {
              if (!rotating) return;
              const [x, y] = key.split(",").map(Number);
              void run({ type: "figure.move", figureId: rotating.id, x, y, path: [{ x, y, rotate: true }] });
            },
            bursts,
            moments,
            foeTrail,
            losLines: measure?.result.losLines ?? ray,
            pings,
            deployZones,
            regions: mapRegions,
            hints: rough.length + hints.length ? [...rough, ...hints] : undefined,
            routeFigureId: movingId,
            // 待选期间服务器只收这次选择，拖棋子、拖标记一定被拒，干脆不让拖（界面检查核对时发现）。旁观、打完了和组军期也一样。
            dragLocked: Boolean(view.action?.choice) || view.you === null || roster !== null,
            viewKey: live.roomId,
            zonesPinned: storyZones !== null,
            overlay,
            onSelectFigure: (id, e, at) => {
              tapped.current.n++;
              const f = id ? view.figures.find((x) => x.id === id) : undefined;
              setWhy(null);
              // 先认按键：Alt 标点、Shift 测距都只是看，不能落进攻击、互动、待选这些会花行动的分支（审计 TAU-017）。
              const cell = at ?? (f && f.x !== null && f.y !== null ? { x: f.x, y: f.y } : undefined);
              if (e.altKey && cell) return void actions.ping(cell.x, cell.y);
              if (e.shiftKey && f && selected && f.id !== selected.id) return measureTo({ figureId: f.id }, sayFigure(f, units, view));
              // 给标记挑新位置时，点到的棋子、别的标记都只当它脚下那一格。
              if (tokenOn && cell && !e.shiftKey) return placeToken(cell.x, cell.y);
              const picked = f && !e.altKey && !e.shiftKey ? choiceOnFigure(f, at) : undefined;
              // 巨型棋子能停进失去行动能力的棋子（#253）和非巨型棋子（#505，服务器推开原来的棋子）的格子：
              // 移动中点到站在可停格上的别的棋子，当作点那一格。点中的那格能停就用它，大底座点在不能停的格上才找它别的可停格。
              // 点到正在走的大棋子自己身上框出来的格子，也是挪过去；点它别的格子照旧只是选中。
              const canStop = (c: { x: number; y: number }) => walkCells?.some((m) => m.x === c.x && m.y === c.y);
              const stepOnto =
                movingId && f && !e.altKey && !e.shiftKey
                  ? (at && canStop(at) ? at : id !== movingId ? figureCells(f).find(canStop) : undefined)
                  : undefined;
              // 标记被棋子踩住时（站在补给箱、暗面标记上再互动）点不到标记本身：棋子不是目标、脚下的标记是，就当点那个标记。
              const under = cell && !(id && pickTargets.includes(id)) ? view.tokens.find((t) => t.x === cell.x && t.y === cell.y && pickTargets.includes(t.id)) : undefined;
              if (picked) pickSpotOption(picked, at ?? cell);
              else if (f && [...pickFigures, ...nextUp].some((x) => x.id === f.id)) pickFigure(f);
              else if (f && swapTo.some((x) => x.id === f.id)) swap(f);
              else if (under && interacting) interactWith(interacting, { kind: "token", id: under.id });
              else if (under && targeting) attack(targeting, { kind: "token", id: under.id });
              // 互动模式下点别的棋子：以它为互动目标（#186），能不能互动由服务器按任务规则判断。
              // 点自己：服务器把自己列为互动目标时（#1091 减费检定）就对自己互动，不然照旧只是选中。
              // 点到站在可互动区域里的棋子（含自己），它本身又不是互动目标：当作点那一格，对区域互动（#1147）。
              else if (interacting && cell && !(id && pickTargets.includes(id)) && regionAt(cell.x, cell.y))
                interactWith(interacting, { kind: "region", id: regionAt(cell.x, cell.y)! });
              else if (interacting && id && (id !== interacting || pickTargets.includes(id))) aimOr("interact", interacting, { kind: "figure", id }, () => void interactWith(interacting, { kind: "figure", id }));
              else if (targeting) {
                if (id && id !== targeting) aimOr("attack", targeting, { kind: "figure", id }, () => attack(targeting, { kind: "figure", id }, cell ?? undefined));
                else setTargeting(null);
              } else if (id && deedOn("figure", id)) doDeed(deedOn("figure", id));
              else if (stepOnto && id && inRange.includes(id)) {
                setStrainStep(null);
                setOnto({ target: { kind: "figure", id }, cell, step: stepOnto, seq: view.seq });
              } else if (stepOnto) void walkTo(movingId!, stepOnto.x, stepOnto.y);
              else if (id && inRange.includes(id)) lookAttack({ kind: "figure", id }, cell);
              else {
                setOnto(null);
                select(id);
                if (f) peekWhy(f);
              }
            },
            onCellClick: (x, y, e) => {
              tapped.current.n++;
              setWhy(null);
              if (benchOn && !e.altKey && !e.shiftKey) {
                const op: Op = { type: "figure.move", figureId: benchOn.id, x, y };
                if (!benchPick?.reason) void run(op);
                else {
                  setBenchPick(null);
                  setAsk({ label: `把 ${sayFigure(benchOn, units, view)} 放到第 ${y + 1} 行第 ${x + 1} 列`, op });
                }
              }
              else if (e.altKey) actions.ping(x, y);
              else if (e.shiftKey && selected) measureTo({ x, y }, `(${x},${y})`);
              else if (tokenOn) placeToken(x, y);
              else if (onNear(x, y)) void goNear();
              else if (choiceAt([{ x, y }])) pickSpotOption(choiceAt([{ x, y }])!, { x, y });
              else if (pieceOn(x, y, calling)) pickFigure(pieceOn(x, y, calling)!);
              else if (pieceOn(x, y, swapIds)) swap(pieceOn(x, y, swapIds)!);
              else if (interacting && framedAt(x, y, pickTargets)) interactWith(interacting, framedAt(x, y, pickTargets)!);
              else if (interacting && regionAt(x, y)) interactWith(interacting, { kind: "region", id: regionAt(x, y)! });
              else if (targeting && framedAt(x, y, pickTargets)) attack(targeting, framedAt(x, y, pickTargets)!, { x, y });
              else if (targeting || interacting || doorMode || pickFigures.length) {
                setTargeting(null);
                setInteracting(null);
                setDoorPick(null);
                setFigurePick(null);
              } else if (movingId && stopAt(x, y)) void walkTo(movingId, stopAt(x, y)!.x, stopAt(x, y)!.y);
              else if (framedAt(x, y, inRange)) lookAttack(framedAt(x, y, inRange)!, { x, y });
              else if (goalAt(x, y)) doDeed(goalAt(x, y));
              else select(null);
            },
            onFigureDrop: (figureId, dropX, dropY, route) => {
              tapped.current.n++;
              if (!view.you) return;
              const f = view.figures.find((g) => g.id === figureId);
              // 占好几格的拖到哪儿松手，和点那一格一样算。
              const { x, y } = (figureId === movingId && wide(f) && stopAt(dropX, dropY)) || { x: dropX, y: dropY };
              // 拖到要补疲劳的格子上：和点那一格一样先问，路线由服务器挑省点的。
              if (figureId === movingId && moveCells?.some((c) => c.strain && c.x === x && c.y === y)) return void walkTo(figureId, x, y);
              // 拖着正在行动的棋子走（#184）：按拖过的格子交路线，经过哪些剧本区域就按这条路算；
              // 只走一步的和点格子一样，由服务器挑省点的路线。页面看得出走不通的路线（穿墙之类）也不交，让服务器找路。
              const path =
                figureId === movingId && f && f.x !== null && f.y !== null && route && route.length > 1 && routeOpen(drawnMap, [f.x, f.y], route, f, view.movementLinks, bothRoutes)
                  ? route.map(([px, py]) => ({ x: px, y: py }))
                  : undefined;
              const op: Op = { type: "figure.move", figureId, x, y, ...(path ? { path } : {}) };
              // 战役状态阶段指挥官方从备战区拖进地图（#669）：整组都在备战区就从这一格开始点整组落点；
              // 不能整组部署的只能手动修正，先问理由（旧服务器不收理由时也一样问，状态阶段服务器要理由）。
              const group = statusGroup(f);
              if (group) return deployGroup(group, { x, y });
              if (statusReserve(f)) return setAsk({ label: `把 ${sayFigure(f, units, view)} 放到第 ${y + 1} 行第 ${x + 1} 列`, op });
              // 正在行动的棋子拖动是花移动点；两次激活之间从备战区摆上地图是部署；别的挪动都是手动修正，要写理由。
              const normal = !view.action || figureId === movingId || figureId === view.action.figureId || (f && f.x === null && !f.defeated && !view.activation);
              if (normal) void run(op);
              else askReason(`把 ${sayFigure(f, units, view)} 挪到第 ${y + 1} 行第 ${x + 1} 列`, op);
            },
            // 标准遭遇战和有剧本的战役里标记拖不动（手机上滑地图最容易误拖），要挪从详情的“手动修正”里走。
            onTokenDrop: freeObjects(view) ? (tokenId, x, y) => view.you && void run({ type: "token.move", tokenId, x, y }) : undefined,
            onSelectToken: (id, e) => {
              const t = view.tokens.find((x) => x.id === id);
              tapped.current.n++;
              setWhy(null);
              // 和点棋子一样先认按键，攻击、互动之前（审计 TAU-017）。
              if (e.altKey && t) return void actions.ping(t.x, t.y);
              if (e.shiftKey && selected && t) return void measureTo({ x: t.x, y: t.y }, `(${t.x},${t.y})`);
              if (tokenOn && t) return placeToken(t.x, t.y);
              if (t && onNear(t.x, t.y)) return void goNear();
              const picked = t && !e.altKey && !e.shiftKey ? choiceOnToken(t) : undefined;
              if (picked) return pickSpotOption(picked, t);
              if (targeting) {
                // 攻击时点标记物：能攻击的就打它，不能的（含打满后留在原地的，#404）当取消。同格的棋子另点，是另一个目标。
                // 点多格物件的附加格（#1078）是打它的主标记。
                const host = t && objectHost(view.tokens, t);
                if (host?.health != null && !host.incapacitated) aimOr("attack", targeting, { kind: "token", id: host.id }, () => attack(targeting, { kind: "token", id: host.id }));
                else setTargeting(null);
                return;
              }
              // 区域里的标记物本身不是互动目标时，点它就是点那一格（#1147）。
              if (interacting && t && !pickTargets.includes(t.id) && regionAt(t.x, t.y)) return interactWith(interacting, { kind: "region", id: regionAt(t.x, t.y)! });
              if (interacting && t) return aimOr("interact", interacting, { kind: "token", id: objectHost(view.tokens, t).id }, () => void interactWith(interacting, { kind: "token", id }));
              // 走路时点到压在可落格上的标记（补给箱、部署点这类）：当作点那一格走过去，
              // 不打开标记详情，也不丢掉正在走的棋子。要看标记详情就等走完再点。描了圈的也打得到，先问要哪一样。
              const hit: AttackTarget | null = t && inRange.includes(t.id) ? { kind: "token", id: objectHost(view.tokens, t).id } : null;
              const stop = t && movingId ? stopAt(t.x, t.y) : undefined;
              const goal = t && deedOn("token", t.id, objectHost(view.tokens, t).id);
              if (goal && deed) {
                // 踩得上去的先问是做这件事还是走过去；做了就赢的不问。
                if (!stop || deed.wins) return doDeed(goal);
                setStrainStep(null);
                return setOnto({ target: goal, deed: deed.label, step: { x: stop.x, y: stop.y }, seq: view.seq });
              }
              if (stop) {
                if (!hit) return void walkTo(movingId!, stop.x, stop.y);
                setStrainStep(null);
                return setOnto({ target: hit, step: { x: stop.x, y: stop.y }, seq: view.seq });
              }
              if (hit) return lookAttack(hit);
              showToken(id);
            },
            onInspect: (at) => (at.kind === "figure" ? select(at.id) : showToken(at.id)),
            doors,
            doorPick:
              doorMode === "place"
                ? { slots: placement!.edgeIds, span: placement!.edgeCount, glow: [] }
                : doorMode === "open"
                  ? { slots: [], span: 1, glow: doors.filter((d) => placement!.doorIds.includes(d.id)).flatMap((d) => d.edgeIds) }
                  : choiceDoorIds.size
                    ? { slots: [], span: 1, glow: doors.filter((d) => choiceDoorIds.has(d.id)).flatMap((d) => d.edgeIds) }
                    : null,
            // 点了有结果的格子和这次能选的门：手指落在这些格子里时不被旁边的门、标记抢走（RE-014）。
            aim: {
              any: Boolean(tokenOn || benchOn),
              cells: [...choiceCells, ...choiceMarks, ...(whyShown?.near && whyShown.marks.step ? cellsUnder(whyShown.marks.step) : []), ...(marks ?? []).filter((m) => !m.edges && !m.seek), ...view.figures.filter((f) => inRange.includes(f.id)).flatMap(figureCells), ...view.tokens.filter((t) => inRange.includes(t.id)), ...(targeting || interacting || doorMode || !walkCells ? [] : wide(routeSize) ? spread(stops, occupied) : walkCells)],
              // 自己正在走的那枚也算：按着它身子拖，不能变成点它身后的格子。
              take: [...pickTargets, ...inRange, ...calling, ...swapIds, ...(deed?.targets ?? []).map((t) => t.id), ...(movingId ? [movingId] : []), ...view.figures.filter((f) => myChoice && choiceOnFigure(f)).map((f) => f.id), ...choiceMarks.flatMap((m) => ("tokenId" in m && m.tokenId ? [m.tokenId] : []))],
              edges: doors.filter((d) => choiceDoorIds.has(d.id) || pickTargets.includes(d.id) || inRange.includes(d.id) || choiceMarks.some((m) => m.door === d.id)).flatMap((d) => d.edgeIds),
            },
            onDoorSlot: doorMode === "place" ? (edgeId) => submitDoor({ edgeId }) : undefined,
            // 给标记挑新位置时门边不单独认，点到的都是格子。
            onDoorClick: view.you && !roster && !tokenOn
              ? (edgeId, at) => {
                  const door = doors.find((d) => d.edgeIds.includes(edgeId));
                  if (!door) return;
                  setWhy(null);
                  const showDoor = () => {
                    setSelectedId(null);
                    setTokenId(null);
                    openDetails();
                    setDoorId(door.id);
                  };
                  if (choiceDoorIds.has(door.id)) return resolveChoice(door.id);
                  const option = onlyChoice(choiceMarks.filter((m) => m.door === door.id));
                  if (option) return resolveChoice(option);
                  // 有待选时服务器只收选择和撤销，点到不相干的门不发操作（RE-014）：压在要点的亮格上就选那一格，不然只看详情。
                  if (view.action?.choice) {
                    const picked = at && choiceAt([at]);
                    return picked ? pickSpotOption(picked, at) : showDoor();
                  }
                  // 开门模式下点能开的门就开它；点别的门先退出模式，再按平常处理。
                  if (doorMode === "open" && placement!.doorIds.includes(door.id)) return submitDoor({ doorId: door.id });
                  setDoorPick(null);
                  if (targeting) {
                    if (canAttackDoor(door)) aimOr("attack", targeting, { kind: "door", id: door.id }, () => attack(targeting, { kind: "door", id: door.id }));
                    else setTargeting(null);
                    return;
                  }
                  if (interacting) return aimOr("interact", interacting, { kind: "door", id: door.id }, () => void interactWith(interacting, { kind: "door", id: door.id }));
                  if (inRange.includes(door.id)) return lookAttack({ kind: "door", id: door.id });
                  // 自己的棋子正在行动、服务器说它开得了这扇门：点一下就是一次互动。
                  if (myActor && !door.open && door.health === null && interactIds.includes(door.id)) return interactWith(myActor, { kind: "door", id: door.id });
                  // 自由桌面和没有剧本的战役里，关着的普通门点一下就开（最常用）。开着的、能攻击的、限定了开门阵营的门，
                  // 正在行动却开不了的门，以及别的房间里的门，点开详情：那里说明谁能开、为什么开不了，手动开关收在里面。
                  if (door.health !== null || door.open || door.openSeats !== null || myActor || !freeObjects(view)) return showDoor();
                  void run(toggleDoor(door));
                }
              : undefined,
          };
          const gated = lockMap(mapProps, early, pressedEarly, seekMarks);
          return threeD ? (
            <Suspense fallback={null}>
              <MapView3D {...gated} duel={duel} />
            </Suspense>
          ) : (
            <MapView {...gated} duel={duel} />
          );
        })()}
        <MapTip point={mapPoint} tell={(p) => describe(p, { figures: view.figures, tokens: mapTokens, doors, units, tokenDefs, map: view.map, hints, zones: p1Regions, names: { units, trackers: view.trackers, seatName }, groups: bridge ? view.groups : undefined })} />
        {!bridge && settled && live.campaignId && (
          <a className="settled-banner" href={`#/campaign/${encodeURIComponent(live.campaignId)}`}>
            任务已结算 · 回战役
          </a>
        )}
        {bridge && (
          <>
            <GoalPanel
              name={tableName}
              connection={connection}
              narrow={dock.narrow}
              files={
                <div className="desk-files">
                  {openBrief && <button onClick={openBrief}>简报</button>}
                  {openScript && <button onClick={openScript}>剧本</button>}
                  {hasMission && mission}
                </div>
              }
              goals={goalBoard}
              tally={tallyOf(goals.view, me)}
              crossed={goals.crossed.size > 0 && tallyOf(goals.view, me)?.name !== tallyOf(live, me)?.name}
              // 地图下沿正说着这一步：这里只留翻战报的入口，说完了再写回来。撤销那一句占着下沿时看不到，照写。
              last={lastStep ? [foeBeat && !beatRead && !undoAsk && foeStep?.key === lastStep.key ? "战报" : lastLine(lastStep, { view, units })] : []}
              log={<Log view={live} online={connection === "online"} onChat={actions.chat} undo={undo} only="log" onBottom={setLogLow} />}
              onLog={setLogOpen}
            />
            {squad(foe)}
            {squad(me)}
            <div className="desk-corner">
              {view.you !== null && <UndoButton view={settled ? view : live} undo={undo} hold={going} />}
              <ChatEntry view={live}>
                <Log view={live} online={connection === "online"} onChat={actions.chat} only="chat" />
              </ChatEntry>
              <ToolMenu onSlot={setDiceSlot}>
                {HAS_WEBGL && <button onClick={toggle3d}>{threeD ? "切回平面" : "3D 桌面"}</button>}
                <span className="desk-pair" data-stay>
                  {threeD && (
                    <>
                      <button title="逆时针转 45°" onClick={() => turnView.current?.(false)}>
                        <IconTurn size={18} />
                      </button>
                      <button title="顺时针转 45°" onClick={() => turnView.current?.(true)}>
                        <IconTurn size={18} cw />
                      </button>
                    </>
                  )}
                  <MuteButton />
                </span>
                <button onClick={() => resetView.current?.()}>复位视角</button>
                {artMode && <button onClick={() => setOverlay((v) => !v)}>{overlay ? "隐藏地形标注" : "显示地形标注"}</button>}
                {view.you !== null && !over && <button onClick={() => setManual((v) => !v)}>{manual ? "收起手动修正" : "手动修正"}</button>}
                {openSettle && !live.story && <button onClick={openSettle}>结算任务</button>}
              </ToolMenu>
            </div>
            {(drawer || adding) && (
              <div className={early ? "desk-drawer early" : "desk-drawer"}>
                <button className="desk-shut" onClick={() => (setDrawer(null), setAdding(false))}>
                  收起
                </button>
                {drawer === foe && !adding ? farSeat : nearSeat}
              </div>
            )}
          </>
        )}
        <StatusHud
          view={view}
          manual={manual}
          onManual={setManual}
          desk={
            bridge
              ? {
                  beat: foeBeat,
                  // 选目标时手里挑的那把只有自己看得到，掷了才是公开的。
                  weapon: (targeting && liveWeapon) || weaponInUse(live),
                  figures: drawn.figures,
                  hits: follow?.motion ? hits.list : undefined,
                  told: recapOn || Boolean(follow?.motion && confirming),
                  // 新的演法里还有几步在演、在排队时也等着，不压在正在走的棋子上。
                  wait: stageOn || storyOn || briefOpen || Boolean(follow?.motion && (playing || follow.behind)),
                  doing: { win: winLine(live), watching: foeWatching && watchingText(foeWatching), prompt: promptText, step: regionStep(interactOption), short: myActor ? fillable(view) : undefined, walk: Boolean(walkCells && nearCells.length), peek: Boolean(ahead?.length), hit: objectsInRange.length ? "圈里的目标" : foesInRange.length ? "敌人" : null },
                  over:
                    settled && live.campaignId ? (
                      <a className="desk-key end go ready" href={`#/campaign/${encodeURIComponent(live.campaignId)}`}>
                        <DeskIcon name="end" />
                        <b>回战役</b>
                      </a>
                    ) : openSettle && live.story?.result ? (
                      <DeskKey kind="end" look="go ready" label="结算任务" on onClick={openSettle} />
                    ) : null,
                }
              : undefined
          }
          spare={spare}
          endAsk={endAsk !== null && endAsk === untouched(view)}
          ontoAsk={ontoAsk?.target.kind ?? null}
          why={whyShown && { text: whyShown.text, paid: whyShown.near?.usesMoveAction }}
          onWhyGo={() => void goNear()}
          deed={deed}
          onDeed={() => doDeed()}
          winAsk={winAsk?.other ?? null}
          onWinAnswer={(win) => {
            if (win) return doDeed();
            winLeft.current = winTurn;
            setWinHeld(null);
            winAsk?.go();
          }}
          ontoDeed={ontoAsk?.deed}
          onOntoAnswer={(hit) => ontoAsk && (hit && ontoAsk.deed ? doDeed(deedOn(ontoAsk.target.kind, ontoAsk.target.id)) : hit ? lookAttack(ontoAsk.target, ontoAsk.cell) : void walkTo(movingId!, ontoAsk.step.x, ontoAsk.step.y))}
          strainAsk={winAsk ? null : strainAsk}
          hold={going}
          early={early}
          onStrainAnswer={(go) => (go && strainAsk && walker ? void walkTo(walker.id, strainAsk.x, strainAsk.y) : setStrainStep(null))}
          onEndAnswer={(end) => {
            setEndAsk(null);
            endSure.current = end;
            if (end) void run(endOp.current);
          }}
          book={storyBook}
          pkg={pkg}
          units={units}
          run={run}
          regions={p1Regions}
          onHoverRegion={setHotRegion}
          onMove={(f) => nowMove(f)}
          onMovePeek={previewMove}
          onAttack={nowAttack}
          onInteract={nowInteract}
          doorPick={doorMode}
          onDoor={(mode) => {
            // 只有一扇能开的门时直接开，不用再到地图上点。
            if (mode === "open" && placement?.doorIds.length === 1) return submitDoor({ doorId: placement.doorIds[0] });
            setTargeting(null);
            setInteracting(null);
            if (doorPick === mode) return setDoorPick(null);
            setDoorPick(mode);
            clearMap();
          }}
          onTakeSeat={settled || live.you ? undefined : takeSeat}
          askReason={askReason}
          askFix={askFix}
          pin={pin}
          choiceOnStage={choiceOnStage}
          choiceSending={choiceSending !== null}
          onResolveChoice={resolveChoice}
          askHints={askHints}
          onHoverChoice={(id, armed) => {
            setHoverOption(id);
            setArmedOption(armed ? id : null);
          }}
          choiceAt={(id) => choiceMarks.find((m) => m.key === id) ?? null}
          choiceSays={(id) => outcomes.get(id)?.says ?? ""}
          landing={looks || ready ? { pose, poses, onPose: setTurned, onPlace: ready && (() => resolveChoice(ready.key)), walks: crowd !== null } : undefined}
          onHudBottom={setHudBottom}
          onHudBase={setHudBase}
          onDiceSlot={!bridge && dock.narrow ? setDiceSlot : undefined}
          pickingGroup={pickGroup?.id ?? null}
          onStartGroup={startGroup}
          onRest={restAll}
          onKit={(id) => select(id)}
          onShowResult={() => setWinSeen(null)}
          onPlan={() => setPlanning(true)}
          onAddGroup={() => setAdding((v) => !v)}
          stop={bridge && promptText ? cancelPrompt : undefined}
          aim={targeting ? "attack" : interacting ? "interact" : undefined}
          prompt={bridge ? promptPicks : promptText && (
            <>
              <b>{promptText}</b>
              {promptPicks}
              <button className="hud-prompt-cancel" aria-keyshortcuts="Escape" onClick={cancelPrompt}>
                取消
              </button>
            </>
          )}
        />
        {recapOn && <RoundRecap key={`${recap.round} ${recap.at}`} recap={recap} pkg={pkg} units={units} seat={view.you} seatName={bridge ? (s) => (s === view.you ? "你" : seatName(s)) : seatName} book={storyBook} topInset={hudBottom} quick={follow?.motion} onDone={closeRecap} />}
        {crateOn && <CrateReveal key={crate.key} crate={crate} flip={flip} more={moreCrates} hold={storyOn} view={live} pkg={pkg} units={units} seatName={seatName} onDone={closeCrate} />}
        <StoryLayer
          view={live}
          pkg={pkg}
          ask={storyAsk}
          hold={armiesShown}
          news={news}
          busy={stageOn || playing}
          behind={follow?.behind}
          onStart={openRound}
          onBrief={setBriefOpen}
          onSettle={() => setSettling(true)}
          onResolveChoice={resolveChoice}
          choiceSending={choiceSending !== null}
          onConfirm={async (recipients) => {
            // 服务器自动结束的任务：按最新预填（待选选完后的资料和版本）直接结算。
            const p = live.story?.result?.rewardPreview;
            if (!p) return "还没有结算预填";
            const r = await settle(cleanSides(p.sides), null, p.campaignVersion ?? live.campaignVersion, recipients);
            return r ? r.error : null;
          }}
        />
        {settling && live.campaignId && (
          <SettleModal
            campaignId={live.campaignId}
            version={live.campaignVersion}
            preview={live.story?.result?.rewardPreview}
            seatNames={storyBook ? { p1: sideName(storyBook, "p1"), p2: sideName(storyBook, "p2") } : undefined}
            settled={settled}
            cards={pkg.cards}
            units={pkg.units}
            perCrate={storyBook?.preparation?.supply?.creditsPerCrate}
            onSettle={settle}
            onClose={() => setSettling(false)}
          />
        )}
        {winner && winner !== winSeen && !battle.roll && <SkirmishEnd view={live} goal={VICTORY} onClose={() => setWinSeen(winner)} />}
        {ask && (
          <ReasonAsk
            key={fixKey(ask.op)}
            label={ask.label}
            onCancel={() => setAsk(null)}
            onSubmit={(reason) => {
              const op = withReason(ask, reason);
              setAsk(null);
              void run(op);
            }}
          />
        )}
        <Notices view={view} />
        <BattleStrip battle={battle} look={{ view: live, pkg, units, tokenDefs, doors }} />
        {!bridge && foeBeat}
        {/* 掷骰结果和棋子、标记物、门的详情叠在地图右侧：都在地图上，视线不用跳到侧栏。 */}
        <div className={bridge && details ? `board-dock ${selected?.owner === me ? "near" : "far"}` : "board-dock"} ref={dock.ref}>
          <div className="dice-slot">
            {!roster && (
              <DicePanel
                view={view}
                pkg={pkg}
                units={units}
                run={run}
                compact={narrow && !rollChoice && Boolean((selected || (selectedDoor && view.you) || selectedToken) && !detailsShut)}
                onExpand={narrow ? shutDetails : undefined}
                fold={narrow && Boolean(benchOn || tokenOn)}
                slot={diceSlot}
                onBattle={battle.open}
                unseen={battle.unseen}
              />
            )}
          </div>
          {details && !dock.narrow && detailCard}
        </div>
        {/* 挂在 body 上，不跟着整桌的 inert 走，断线时先不摆。 */}
        {details && dock.narrow && connection === "online" && (
          <DetailSheet key={details.id} onClose={details.close}>
            {detailCard}
          </DetailSheet>
        )}
        {error ? (
          <div className="toast" role="alert" onClick={() => setError(null)}>
            {error}
          </div>
        ) : (
          notice && (
            <div className="toast note" role="status" onClick={() => setNotice(null)}>
              {notice}
            </div>
          )
        )}
      </main>
      {!bridge && nearSeat}
      {!bridge && (
        <aside className="side-right">
          {goalBoard}
          <Log view={live} online={connection === "online"} onChat={actions.chat} undo={undo} />
        </aside>
      )}
      {/* 结算时领的牌在结算那一屏上说，桌边不再演。 */}
      {bridge && follow?.motion && !settled && <CardPasses play={follow.play} rushed={follow.rushed === view.seq} view={view} pkg={pkg} units={units} covered={veiled} clearAt={Math.max(0, ...hits.list.map((b) => b.start + b.delay))} />}
      {live.you && undoAsk && <UndoAsk talk={undoAsk} seat={otherSeat(live.you)} name={seatName(otherSeat(live.you))} send={run} onRead={() => setUndoRead(undoKey(undoAsk))} />}
      {armiesShown && <ArmyReveal view={live} pkg={pkg} units={units} onClose={closeArmies} />}
      {cratesShown && <CrateList opened={cratesOpened} count={crates?.count ?? 0} each={storyBook?.preparation?.supply?.creditsPerCrate ?? null} view={live} pkg={pkg} units={units} onClose={() => setCratesShown(false)} />}
      {myChoice?.openGroups && !briefOpen && !early && <OpenGroups key={myChoice.id} ask={myChoice.openGroups} units={units} pkg={pkg} sending={choiceSending !== null} onConfirm={(unitDefIds) => void resolveChoice("confirm", { unitDefIds })} />}
      {stageOn && (
        <BattleStage
          battle={battle}
          look={{ view: { ...live, figures: drawn.figures }, pkg, units, tokenDefs, doors }}
          choice={choiceOnStage ? pendingChoice! : null}
          panel={choiceOnStage && <ChoicePanel key={pendingChoice!.id ?? ""} view={view} dice={pkg.dice} cards={pkg.cards} units={units} name={seatName} sending={choiceSending !== null} onResolve={resolveChoice} onHover={setHoverOption} at={() => null} hints={askHints} />}
          hints={askHints}
          sending={choiceSending !== null}
          onResolve={resolveChoice}
          querySurge={actions.querySurgePreview}
          name={seatName}
          still={performance.now() - struckAt.current < 3000}
          onGuard={pointGuard}
          skin={skin}
        />
      )}
      {checking && !checkGone && !stageOn && (
        <CheckConfirm
          key={`${checking.figureId} ${checking.target.id}`}
          look={{ view, pkg, units, tokenDefs, doors }}
          figureId={checking.figureId}
          target={checking.target}
          targetName={interactOption?.targetLabels?.[checking.target.id] ?? interactOption?.targetRegions?.find((r) => r.id === checking.target.id)?.label ?? null}
          first={checking.first}
          queryPreview={actions.queryInteractionPreview}
          error={failed?.text ?? null}
          onCheck={async (deed) => {
            pickedDeed.current = sentDeed(deed, view);
            const ok = await interact(checking.figureId, checking.target);
            if (ok) setChecking(null);
            else pickedDeed.current = null;
            return ok;
          }}
          onBack={() => setChecking(null)}
          skin={skin}
        />
      )}
      {confirming && !stageOn && !(early && myChoice) && (
        <AttackConfirm
          key={confirming.key}
          look={{ view, pkg, units, tokenDefs, doors }}
          queryPreview={actions.queryAttackPreview}
          queryMeasure={actions.queryMeasure}
          error={failed?.text ?? null}
          onRay={setRay}
          onGuard={pointGuard}
          skin={skin}
          {...confirming.props}
        />
      )}
    </div>
  );
}

// ---------- 顶栏 ----------

const connectionText: Record<ConnectionState, string> = {
  connecting: "连接中",
  online: "已连接",
  reconnecting: "重新连接中",
  offline: "已断开",
};

function TopBar(p: {
  view: TableView;
  connection: ConnectionState;
  actions: TableActions;
  run: Run;
  undo: (op: Op) => Promise<Result>;
  /** 有一步没走完，先不给撤。 */
  hold: boolean;
  artMode: boolean;
  overlay: boolean;
  onOverlay: () => void;
  threeD: boolean;
  onThreeD: () => void;
  onResetView: () => void;
  /** 3D 时转动视角，cw 为顺时针。给不方便按 Shift 拖动的人一个一点就转的办法。 */
  onTurnView: (cw: boolean) => void;
  /** 战役任务房间里入座的玩家才有：打开结算弹窗。 */
  onSettle?: () => void;
  /** 战役任务房间，或写了备注的遭遇战场景才有：重新打开简报。 */
  onBriefing?: () => void;
  /** 指挥官方才有：翻开整份剧本。 */
  onScript?: () => void;
  locked: boolean;
  /** 公开的事件、指挥官方的剧本控制，或者遭遇战的场景说明：点开才看。 */
  mission: ReactNode;
}) {
  const { view } = p;
  const [goals, setGoals] = useState(false);
  // 展开后会盖住状态条左半边（选组的按钮就在那里）：按 Esc 或点它外面就收起。
  const brandRef = useDismiss<HTMLDivElement>(goals, () => setGoals(false));
  return (
    <header className="topbar">
      <div className="brand" ref={brandRef}>
        <span className={`conn ${p.connection}`} title={connectionText[p.connection]} />
        <strong>{view.name}</strong>
        {p.onBriefing && (
          <button className="ghost brief-open" onClick={p.onBriefing}>
            简报
          </button>
        )}
        {p.onScript && (
          <button className="ghost brief-open" onClick={p.onScript}>
            剧本
          </button>
        )}
        {p.mission && (
          <button className={goals ? "ghost brief-open on" : "ghost brief-open"} aria-expanded={goals} onClick={() => setGoals((v) => !v)}>
            {view.story ? "任务" : "目标"}
          </button>
        )}
        {goals && p.mission && <div className="goals-pop">{p.mission}</div>}
      </div>
      <span className="spacer" />
      {HAS_WEBGL && (
        <button className={p.threeD ? "view-switch on" : "view-switch"} title={p.threeD ? "切回平面" : "3D 桌面"} onClick={p.onThreeD}>
          3D
        </button>
      )}
      {p.threeD && (
        <>
          <button className="icon" title="逆时针转 45°" onClick={() => p.onTurnView(false)}>
            <IconTurn size={16} />
          </button>
          <button className="icon" title="顺时针转 45°" onClick={() => p.onTurnView(true)}>
            <IconTurn size={16} cw />
          </button>
        </>
      )}
      <button className="icon" title={p.threeD ? "复位视角（拖动空白处或按 WASD 平移，按住 Shift 拖动旋转，滚轮缩放）" : "复位视角（拖动空白处或按 WASD 平移，滚轮缩放）"} onClick={p.onResetView}>
        <IconRecenter size={16} />
      </button>
      <MuteButton />
      {p.artMode && (
        <button className={p.overlay ? "icon overlay-switch on" : "icon overlay-switch"} title={p.overlay ? "隐藏地形标注" : "显示地形标注"} onClick={p.onOverlay}>
          <IconLayers size={16} />
        </button>
      )}
      {(HAS_WEBGL || p.artMode) && <LayerMenu {...p} canThreeD={HAS_WEBGL} />}
      {view.you !== null && (
        <>
          <UndoButton view={view} undo={p.undo} hold={p.hold} />
          {p.onSettle && <button onClick={p.onSettle}>结算任务</button>}
          {/* 进入状态阶段、结束回合挪到状态条：都激活完了才是主按钮，提前结束收在“手动修正”里。 */}
        </>
      )}
    </header>
  );
}

// ---------- 撤销 ----------

/** 要撤的那一步在本席日志里的摘要（折叠时那几句）；找不到对应日志返回 null，用整步回退的说法。 */
function undoSummary(view: TableView, t: NonNullable<TableView["undoTarget"]>) {
  if (t.seq === undefined) return null;
  // 同一步里跟着的剧本动作序号相同、批次可能不同，撤销会一起退回，所以按序号取整步。
  const lines = view.log.filter((l) => l.seq === t.seq && !l.undone);
  if (!lines.length || (t.batchId && !lines.some((l) => l.batchId === t.batchId))) return null;
  return logBatches(lines, view.rolls).flatMap((b) => b.summary);
}

// ---------- 战场中央的状态条 ----------

/**
 * 组军期的状态条：组军、确认本方阵容，确认后等对方、可以取消；公开过又撤回来的重新部署。
 * 按钮的字、能不能点和原因都照服务器给的写，原因直接摆在旁边，触屏也看得到。
 */
function RosterStatus({ view, roster, name, run, onPlan }: { view: TableView; roster: RosterStage; name: (s: Seat) => string; run: Run; onPlan?: () => void }) {
  if (!view.you) return <span className="hud-turn hud-roster wait">双方组军</span>;
  const foe = otherSeat(view.you);
  const unready = option(view, "skirmish.unready");
  if (unready)
    return (
      <span className={`hud-turn hud-roster ${foe} wait`}>
        等{name(foe)}准备
        <button className="hud-end" disabled={!unready.enabled} title={unready.reason ?? undefined} onClick={() => void run({ type: "skirmish.unready" })}>
          {unready.label}
        </button>
      </span>
    );
  const prepare = option(view, "skirmish.prepare");
  const empty = roster.editing && !view.groups.some((g) => g.owner === view.you);
  return (
    <span className={`hud-turn hud-roster ${view.you}`}>
      {!roster.opened && "组军"}
      {empty ? (
        <button className="primary hud-end" onClick={onPlan}>
          开局方案
        </button>
      ) : (
        prepare && (
          <>
            <button className="primary hud-end" disabled={!prepare.enabled} onClick={() => void run({ type: "skirmish.prepare" })}>
              {prepare.label}
            </button>
            {!prepare.enabled && prepare.reason && <small className="hud-why">{prepare.reason}</small>}
          </>
        )
      )}
    </span>
  );
}

/**
 * 前后两份桌面差了什么（见 moments.ts），地图动画和音效共用。两秒后不再给出，切换平面和立体时不会重播旧的。
 * 断线期间落下的步子不补播：重连后的第一份桌面只当起点。新的演法在 follow 里已经比过一次，直接拿来用。
 */
function useMoments(view: TableView, online: boolean, follow: Follower | null): Moments | null {
  const ref = useRef<{ view: TableView; online: boolean; moments: Moments | null }>({ view, online, moments: null });
  // 在渲染里算：棋子在新位置第一次画出来之前，就要知道它从哪滑过来。
  if (!follow?.motion && (ref.current.view !== view || ref.current.online !== online)) {
    const next = online && ref.current.online ? diffMoments(ref.current.view, view, performance.now()) : null;
    // 撤销、换图、重连补上来的：连正在播的也不要了，棋子直接回到该在的位置。
    const kept = jumped(ref.current.view, view) ? null : ref.current.moments;
    ref.current = { view, online, moments: next ? carryOver(kept, next) : kept };
  }
  const moments = follow?.motion ? follow.play?.moments : ref.current.moments;
  return moments && performance.now() - moments.at < 2000 ? moments : null;
}

/** 状态、地形、疲劳溢出让人掉的血各有一声轻的，别的照旧是命中那一声。 */
const OWN_CUES = ["ail", "spike", "spill"] as const;
/** 跟着地图上那一下响：战斗画面、剧情盖着的，等收起来冒出来了再响。几个人一起掉只响一声。 */
function useOwnCues(list: Burst[]) {
  const rung = useRef(new Set<string>());
  useEffect(() => {
    for (const cue of OWN_CUES) {
      const due = list.filter((b) => b.fx === cue && !rung.current.has(b.key));
      for (const b of due) rung.current.add(b.key);
      if (due.length && !document.hidden) playCue(cue, reducedMotion() ? 0 : Math.max(0, Math.min(...due.map((b) => b.start + b.delay)) - performance.now()));
    }
  }, [list]);
}

/**
 * 画在地图、两侧头像和战斗画面上的棋子：挨的每一笔露面以前，血、疲劳、状态照那一笔以前的画，一笔一笔换。
 * 拿走的东西、变了的地形也一样，到那一刻才换。快速结算不等。
 */
function useHeld(view: TableView, moments: Moments | null, hits: ReturnType<typeof useBursts>): TableView {
  const [, redraw] = useReducer((n: number) => n + 1, 0);
  const now = performance.now();
  const calm = instant();
  const waiting = calm ? [] : [...hits.list.filter((b) => unseen(b, false, now)), ...hits.held.filter((b) => unseen(b, true, now))];
  const leaving = calm ? [] : (moments?.held ?? []).filter((h) => moments!.at + h.until > now);
  const due = Math.min(...leaving.map((h) => moments!.at + h.until), ...waiting.map((b) => b.start + b.delay).filter((t) => t > now));
  useEffect(() => {
    if (due === Infinity) return;
    const t = window.setTimeout(redraw, due - performance.now() + 5);
    return () => window.clearTimeout(t);
  }, [due]);
  return useMemo(() => {
    // 同一个人挨了几笔，照最早还没露面的那一笔。
    const old = new Map([...leaving.map((h) => h.figure), ...waiting.flatMap((b) => b.was ?? []).reverse()].map((f) => [f.id, f]));
    const tokens = waiting.flatMap((b) => b.token ?? []);
    const terrain = waiting.find((b) => b.terrain)?.terrain;
    const table = tokens.length || terrain ? { ...view, ...(tokens.length && { tokens: [...view.tokens, ...tokens] }), ...(terrain && { map: { ...view.map, terrain } }) } : view;
    if (!old.size) return table;
    const here = new Set(view.figures.map((f) => f.id));
    const figures = view.figures.map((f) => {
      const was = old.get(f.id);
      if (!was) return f;
      const { damage, health, strain, conditions, flags } = was;
      // 倒下的、走掉的还站在原地；别的人该在哪儿就在哪儿，只有身上的数照旧。
      return f.x === null || f.defeated ? was : { ...f, damage, health, strain, conditions, flags };
    });
    return { ...table, figures: [...figures, ...[...old.values()].filter((f) => !here.has(f.id))] };
  }, [view, [...leaving.map((h) => h.figure.id), ...waiting.map((b) => b.key)].join()]);
}

/** 一枚棋子连同四周一圈，出了图的不算。 */
function beside(f: Figure | undefined, map: TableView["map"]) {
  if (!f || f.x === null || f.y === null) return undefined;
  const [x, y] = [Math.max(0, f.x - 1), Math.max(0, f.y - 1)];
  return { x, y, w: Math.min(map.width, f.x + f.w + 1) - x, h: Math.min(map.height, f.y + f.h + 1) - y };
}

/** 这一步还在演就是 true，演完重画一次。 */
function usePlaying(follow: Follower | null): boolean {
  const play = follow?.play ?? null;
  const left = play && !reducedMotion() ? play.at + play.ms - performance.now() : 0;
  const [, redraw] = useReducer((n: number) => n + 1, 0);
  useEffect(() => {
    if (left <= 0) return;
    const t = window.setTimeout(redraw, left + 10);
    return () => window.clearTimeout(t);
  }, [play, play?.ms]);
  return left > 0;
}

/** 决定下一问的结果都看见了没有（Follower.clear），到点重画一次。 */
function useClear(follow: Follower | null): boolean {
  const at = follow?.clearAt ?? 0;
  const [, redraw] = useReducer((n: number) => n + 1, 0);
  useLayoutEffect(() => {
    const left = at - performance.now();
    if (left <= 0) return;
    const t = window.setTimeout(redraw, left + 2);
    return () => window.clearTimeout(t);
  }, [at]);
  return follow?.clear() ?? true;
}

/** 对方这次激活走过的路和最后打的人，画在地图上（foeTrail.ts）。走过的路只有当场看着桌面推送才知道，刷新后就只剩攻击那条线。 */
function useFoeTrail(view: TableView, step: LogBatch | null, moments: Moments | null, doors: DoorObject[]): FoeTrail | null {
  const ref = useRef<FoeWalk | null>(null);
  ref.current = followFoe(ref.current, view, step, moments);
  return trailOf(ref.current, doors);
}

/**
 * 回合、先手、轮到谁、威胁（战役）、胜利分（遭遇战）放在地图正上方，双方抬眼就能看到。
 * 遭遇战的先手能点着换；威胁值由指挥官方调，胜利分各调各的。
 */
/**
 * 量状态条下沿，写到地图上的 --hud-bottom。状态条会换行、待选区展开时会变高，
 * 左上的效果提醒和右侧的骰卡、详情都按它让位，不写死偏移，免得被待选项盖住；
 * 地图也按它把待选要点的格子让出来（报给 Table 再传给地图）。
 * 两个分支的根节点都是 div，React 复用同一个元素，观察一次就够。
 */
/** 地图右下角骰卡和详情实际占的那块：左上角离地图（.board）左上角的像素，里面没东西时是 null。 */
function dockRect(el: HTMLElement | null) {
  const board = el?.parentElement;
  if (!el || !board) return null;
  const b = board.getBoundingClientRect();
  // 带 data-cover 的另外量：它不一定靠着右下角。
  const kids = [...el.children].filter((c) => !c.matches("[data-cover]")).map((c) => c.getBoundingClientRect()).filter((r) => r.width > 0 && r.height > 0);
  if (!kids.length) return null;
  return { left: Math.round(Math.min(...kids.map((k) => k.left)) - b.left), top: Math.round(Math.min(...kids.map((k) => k.top)) - b.top) };
}

/** 地图下沿被盖住的几块（见 MapViewProps.dock）：右下角的骰卡和详情，左下角对方那一步的播报，指挥舱里等着答的那一问。 */
function coversOf(el: HTMLElement | null): Cover[] {
  const board = el?.parentElement;
  const dock = dockRect(el);
  const [b, beat] = [board?.getBoundingClientRect(), board?.querySelector(".foe-beat")?.getBoundingClientRect()];
  // 指挥舱里压在地图上的目标窗、队伍和底座：都带 data-cover，现在多大就占多大。没压到底边的，绕过它下面也行。
  const desk = b
    ? [...board!.querySelectorAll<HTMLElement>("[data-cover]")].flatMap((c) => {
        const r = c.getBoundingClientRect();
        const bottom = Math.round(r.bottom - b.top);
        return r.width && r.height ? [{ left: Math.round(r.left - b.left), right: Math.round(r.right - b.left), top: Math.round(r.top - b.top), ...(bottom < b.height - 4 ? { bottom } : {}) }] : [];
      })
    : [];
  if (b && desk.length)
    for (const r of [beat, board!.querySelector('.desk-strip > .hud-spare[role="alert"]')?.getBoundingClientRect()]) if (r?.width) desk.push({ left: Math.round(r.left - b.left), right: Math.round(r.right - b.left), top: Math.round(r.top - b.top) });
  if (desk.length) return dock ? [...desk, { ...dock, right: Infinity }] : desk;
  return [
    ...(dock ? [{ ...dock, right: Infinity }] : []),
    // 手机上骰卡摊开时播报收着，量出来没有宽度。
    ...(b && beat?.width ? [{ left: 0, right: Math.round(beat.right - b.left), top: Math.round(beat.top - b.top) }] : []),
  ];
}

/** 地图窄到这个宽度（手机，或桌面窗口小、地图只剩一半宽）就按窄屏摆，和样式表里 @container (max-width: 600px) 一致。 */
const NARROW_BOARD = 600;
/** 地图矮到这个高度（1280×720 下上下两条座位条占掉大半）时，骰卡和详情也一次只展开一个。 */
const SHORT_BOARD = 480;

/** 指挥舱常占的地方，写在 bridge.css 里：底座多高、两边的队伍多宽。窗口变了重新读。 */
function useDeskSpace(on: boolean) {
  const [space, setSpace] = useState({ bottom: 0, side: 0, rows: 0 });
  useLayoutEffect(() => {
    if (!on) return;
    const read = () => {
      const css = getComputedStyle(document.documentElement);
      const px = (name: string) => parseFloat(css.getPropertyValue(name)) || 0;
      const next = { bottom: px("--dock-h"), side: px("--side-w"), rows: px("--squad-h") };
      setSpace((was) => (was.bottom === next.bottom && was.side === next.side && was.rows === next.rows ? was : next));
    };
    read();
    window.addEventListener("resize", read);
    return () => window.removeEventListener("resize", read);
  }, [on]);
  return space;
}

/**
 * 盯着停靠区：key 在那块变了时变（骰卡掷骰动画、展开历史会自己变高变矮，所以看子元素的尺寸和增删，不靠桌面重画），
 * 地图拿它当“要不要再挪一次”的信号；真要挪时用 measure 当场量，免得用到上一刻的。
 */
function useDock() {
  const [key, setKey] = useState("");
  const [narrow, setNarrow] = useState(false);
  const [short, setShort] = useState(false);
  const elRef = useRef<HTMLDivElement | null>(null);
  const stop = useRef<(() => void) | null>(null);
  const measure = useCallback(() => coversOf(elRef.current), []);
  const ref = useCallback((el: HTMLDivElement | null) => {
    stop.current?.();
    stop.current = null;
    elRef.current = el;
    if (!el?.parentElement) return;
    const update = () => {
      const r = dockRect(el);
      const desk = [...el.parentElement!.querySelectorAll("[data-cover]")].map((c) => `${c.clientWidth}x${c.clientHeight}${el.contains(c) ? `@${Math.round(c.getBoundingClientRect().left)}` : ""}`);
      setKey([r ? `${r.left},${r.top}` : "", ...desk].join(" ").trim());
      setNarrow(el.parentElement!.clientWidth <= NARROW_BOARD);
      setShort(el.parentElement!.clientHeight <= SHORT_BOARD);
    };
    const ro = new ResizeObserver(update);
    const watch = () => {
      ro.disconnect();
      ro.observe(el.parentElement!);
      for (const c of el.children) ro.observe(c);
      for (const c of el.parentElement!.querySelectorAll("[data-cover]")) ro.observe(c);
      update();
    };
    const mo = new MutationObserver(watch);
    mo.observe(el, { childList: true });
    // 指挥舱的几块直接挂在地图上，进出时重新认一遍。
    mo.observe(el.parentElement, { childList: true });
    watch();
    stop.current = () => {
      ro.disconnect();
      mo.disconnect();
    };
  }, []);
  return { ref, key, measure, narrow, short };
}

/**
 * 量状态条下沿。onChange 拿整条的（含提示行和展开的待选区），地图按它让出要点的格子；
 * onBase 拿不含提示行、待选区的那部分，取同一宽度下见过的最高值，整图适配按它留出顶上的位置。
 * 取最高值：窄屏时激活中按钮多、状态条会多折一两行，按当下高度留，每次激活开始结束地图都要缩放一次。
 */
function useHudBottom(onChange: (px: number) => void, onBase: (px: number) => void) {
  const observer = useRef<ResizeObserver | null>(null);
  const changed = useRef(onChange);
  changed.current = onChange;
  const based = useRef(onBase);
  based.current = onBase;
  const tallest = useRef({ width: 0, px: 0 });
  return useCallback((el: HTMLDivElement | null) => {
    observer.current?.disconnect();
    observer.current = null;
    const board = el?.closest<HTMLElement>(".board");
    if (!el || !board) return;
    const place = () => {
      const px = el.offsetTop + el.offsetHeight;
      board.style.setProperty("--hud-bottom", `${px}px`);
      changed.current(px);
      // 样式收起来的（矮屏待选时的“轮到你选”）没有位置，量出来全是 0，不能算进去。
      const rows = [...el.children].filter(
        (c) => c.getClientRects().length > 0 && !c.matches(".hud-prompt, .choice-panel") && !["absolute", "fixed"].includes(getComputedStyle(c).position),
      );
      if (!rows.length) return;
      const rects = rows.map((c) => c.getBoundingClientRect());
      const css = getComputedStyle(el);
      const tall =
        Math.max(...rects.map((r) => r.bottom)) - Math.min(...rects.map((r) => r.top)) + parseFloat(css.paddingTop) + parseFloat(css.paddingBottom);
      const base = Math.round(el.offsetTop + Math.max(tall, parseFloat(css.minHeight) || 0));
      const t = tallest.current;
      if (t.width !== board.clientWidth) tallest.current = { width: board.clientWidth, px: base };
      else if (base > t.px) t.px = base;
      based.current(tallest.current.px);
    };
    observer.current = new ResizeObserver(place);
    observer.current.observe(el);
    place();
  }, []);
}

/** 状态条上要写的数：威胁，和没有归属、双方都能调的计数器。 */
function hudTrackers(view: TableView) {
  const trackers = view.trackers.filter((t) => (view.mode === "campaign" && (t.id === "threat" || t.id === "threat-level")) || (t.owner === null && !PRESET_TRACKERS.has(t.id)));
  // 威胁等级不单独摆一个数：看不出是干什么的，玩家要知道的是每轮涨多少。
  const threatLevel = trackers.find((t) => t.id === "threat-level");
  // 任务目标那一栏已经写了做到几分之几的，这里不再写一遍。
  const counted = new Set((view.story?.progress ?? []).map((p) => storyZh(p.label)));
  // 同名的不止一个时分不清写的是哪个，都留着。
  const told = (t: Tracker) => counted.has(t.name) && trackers.filter((x) => x.name === t.name).length === 1;
  return { threatLevel, plain: trackers.filter((t) => t !== threatLevel && !told(t)) };
}

function StatusHud({
  view,
  spare,
  endAsk,
  onEndAnswer,
  deed,
  onDeed,
  winAsk,
  onWinAnswer,
  ontoDeed,
  ontoAsk,
  why,
  onWhyGo,
  onOntoAnswer,
  strainAsk,
  hold,
  early,
  onStrainAnswer,
  book,
  pkg,
  units,
  run,
  regions,
  onHoverRegion,
  onMove,
  onMovePeek,
  onAttack,
  onInteract,
  doorPick,
  onDoor,
  onTakeSeat,
  askReason,
  askFix,
  pin,
  choiceOnStage,
  choiceSending,
  onResolveChoice,
  askHints,
  onHoverChoice,
  choiceAt,
  choiceSays,
  landing,
  onHudBottom,
  onHudBase,
  onDiceSlot,
  pickingGroup,
  onStartGroup,
  onRest,
  onKit,
  prompt,
  stop,
  aim,
  onShowResult,
  onPlan,
  onAddGroup,
  manual,
  onManual,
  desk,
}: {
  view: TableView;
  /** 刚结束的那次激活还剩行动没用。 */
  spare: Spare | null;
  /** 什么都没做就点了结束激活，正等着确认。 */
  endAsk: boolean;
  onEndAnswer: (end: boolean) => void;
  /** 点中的既打得到、脚下又走得进：问的是棋子还是物件。 */
  /** 正在行动的那枚能完成目标的那件事。 */
  deed: Deed | null;
  onDeed: () => void;
  /** 做一步就赢，却要把机会花在别处：正等着答，值是第二个键上的字。 */
  winAsk: string | null;
  onWinAnswer: (win: boolean) => void;
  ontoDeed?: string;
  ontoAsk: AttackTarget["kind"] | null;
  /** 刚点的那个为什么不行；paid 有值时可以走过去，true 是要先花一个行动。 */
  why: { text: string; paid?: boolean } | null;
  onWhyGo: () => void;
  onOntoAnswer: (hit: boolean) => void;
  /** 点了要补疲劳才走得到的格子，正等着确认。 */
  strainAsk: StrainStep | null;
  /** 有一步没走完：看得见，按不动。 */
  hold: boolean;
  /** 上一步的结果还没看清：问话看得见，键先不亮。 */
  early: boolean;
  onStrainAnswer: (go: boolean) => void;
  book: Storybook | null;
  pkg: ContentPackage;
  units: Map<string, UnitDef>;
  run: Run;
  regions: StoryRegion[];
  onHoverRegion: (regionId: string | null) => void;
  onMove: (f: Figure) => void;
  /** 鼠标指到、离开“移动”按钮：先看能走到哪。 */
  onMovePeek: (f: Figure | null) => void;
  onAttack: (f: Figure) => void;
  onInteract: (f: Figure) => void;
  /** 英雄放门、开门（#768）：正在点哪一种；按钮点了调 onDoor。 */
  doorPick: "place" | "open" | null;
  onDoor: (mode: "place" | "open") => void;
  /** 点了能力和电那一行：打开这枚棋子的详情。 */
  onKit: (figureId: string) => void;
  /** 还没入座时在状态条上选座位（任务已结算时不给）。 */
  onTakeSeat?: (s: Seat) => void;
  /** 遭遇战结局收起后，点状态条上的“某方获胜”再打开。 */
  onShowResult?: () => void;
  onPlan?: () => void;
  onAddGroup: () => void;
  askReason: (label: string, op: Op) => void;
  askFix: (next: (open?: Op) => Fix | null) => void;
  /** 给操作记上点这一下时看到的桌面序号；要二次确认的在第一下就记。 */
  pin: (op: Op) => Op;
  /** 待选已经摆在战斗过程面板里，状态条上不再重复。 */
  choiceOnStage: boolean;
  choiceSending: boolean;
  onResolveChoice: (optionId: string) => void;
  /** 攻击里问要不要用能力时的提示。 */
  askHints: string[];
  onHoverChoice: (optionId: string | null, armed: boolean) => void;
  /** 待选的这一项在地图上的位置，没有就是 null。 */
  choiceAt: (optionId: string) => { x: number; y: number } | null;
  /** 剧情选项选了以后变成什么样（生命 4→7），没有就是空串。 */
  choiceSays: (optionId: string) => string;
  landing?: LandingControl;
  /** 状态条下沿到地图顶的距离（像素），变了就报。 */
  onHudBottom: (px: number) => void;
  onHudBase: (px: number) => void;
  /** 地图窄时才给：收起的骰卡按钮放在状态条行尾，这里交出它的位置。 */
  onDiceSlot?: (el: HTMLElement | null) => void;
  /** 正在挑先动棋子的组；点组按钮交给 onStartGroup，组里不止一枚能动时先挑。 */
  pickingGroup: string | null;
  onStartGroup: (g: Group) => void;
  /** 组里还没动的都不动了。 */
  onRest: (seq: number) => void;
  /** 正在选目标、互动对象或落点：放在状态条第一行。 */
  /** 指挥舱里只有候选的按钮：说明写在顶上那句，“取消”由底座摆。 */
  prompt?: ReactNode;
  /** 指挥舱：正等着在图上点什么，按它就不点了。 */
  stop?: () => void;
  aim?: "attack" | "interact";
  /** 威胁值、胜利分、剩余行动、提前结束这一阶段、手动交棒这些修正收在“手动修正”里，平时只看数。 */
  manual: boolean;
  onManual: (open: boolean) => void;
  /** 指挥舱：同一套判断，摆成顶上一句话加底下的底座。over 是打完以后底座上该按的那个键，beat 是对方刚做的一步。 */
  desk?: { beat: ReactNode; /** 正在用的武器牌。 */ weapon: string | null; /** 演到这一刻的棋子（useHeld）。 */ figures: Figure[]; hits?: Burst[]; /** 换人的牌：回合横幅、确认面板说过了就不亮，战斗和剧情收了再亮。 */ told: boolean; wait: boolean; doing: Omit<Doing, "figure" | "actionsLeft">; over: ReactNode };
}) {
  const hudRef = useHudBottom(onHudBottom, onHudBase);
  const firstRound = useRef(view.round);
  // 指挥舱的底座：没人行动时还摆着刚行动过的那位。
  const lastActor = useRef<string | null>(null);
  const name = (s: Seat) => (book ? sideName(book, s) : view.seats[s].label);
  const canSwap = view.you !== null && view.mode === "skirmish";
  // 先手按钮紧挨着选组的按钮，点错一下就换了先手：点两下才交出去（第一下只换成提示）。
  const swapArm = useArm(view.seq);
  const turn = whoseTurn(view);
  // 自己正在行动的棋子，状态条上写它有哪些能力和电。
  const acting = view.you !== null && view.activation?.seat === view.you ? view.figures.find((f) => f.id === view.activation!.figureId) : undefined;
  const actingFace = acting && figureFace(units.get(acting.unitDefId), acting, view, pkg);
  // 开始激活的按钮名（#249）：服务器按组给，同一单位有两组时带“第 N 组”；旧服务器没有就写单位名。
  const startLabels = option(view, "activation.start")?.targetLabels;
  const passOption = option(view, "activation.pass");
  const anyOnMap = view.figures.some((f) => f.x !== null && !f.defeated);
  // 遭遇战第一轮还没有棋子上场时先手还没定（标准开场要先比部署费用或掷先手骰），这时不写先手，免得看成已经定了。
  // 自由开场摆上第一枚棋子后就出来，照样能点着换。服务器没有“先手已定”的字段，按有没有棋子上场判断。
  const initiativeShown = view.mode === "skirmish" && (view.round > 1 || anyOnMap || Boolean(view.activation));
  // 战役的威胁值属于指挥官一方；没有归属的计数器双方都能调，也放这里。
  const { threatLevel, plain } = hudTrackers(view);
  const vp = (s: Seat) => view.trackers.find((t) => t.id === `vp-${s}`);
  // 胜利分涨了，分数后面的“/40”换成发亮的“+N”，两秒多后换回来，看得出刚才谁得了几分。第一次渲染只记下当前值，刷新页面不冒。
  const vp1 = vp("p1")?.value ?? 0;
  const vp2 = vp("p2")?.value ?? 0;
  const lastVp = useRef<Record<Seat, number> | null>(null);
  const [gain, setGain] = useState<Partial<Record<Seat, { n: number; key: number }>>>({});
  useEffect(() => {
    const prev = lastVp.current;
    lastVp.current = { p1: vp1, p2: vp2 };
    if (!prev) return;
    // 涨了记下涨多少；降了（撤销、手调减分）就把这一方还亮着的“+N”撤掉，免得写成“7+1”。
    const now = { p1: vp1, p2: vp2 };
    if (now.p1 === prev.p1 && now.p2 === prev.p2) return;
    setGain((g) => {
      const next = { ...g };
      for (const s of ["p1", "p2"] as Seat[]) {
        if (now[s] > prev[s]) next[s] = { n: now[s] - prev[s], key: Date.now() };
        else if (now[s] < prev[s]) delete next[s];
      }
      return next;
    });
  }, [vp1, vp2]);
  useEffect(() => {
    if (!gain.p1 && !gain.p2) return;
    const t = setTimeout(() => setGain({}), 2400);
    return () => clearTimeout(t);
  }, [gain]);
  // 额外胜利分（#1107）：和胜利分写在一起，双方一眼看到合计；可能有几项，按方加总。
  const bonusOf = (s: Seat | null) => view.trackers.filter((t) => t.bonus && t.owner !== null && t.owner === s);
  // 战役分阶段（旧服务器没有 phase 就不显示）。状态阶段里指挥官方确认部署和增援完成才换轮；任务已有结局就不再给确认。
  const phased = view.mode === "campaign" && view.phase !== undefined;
  // 剧本部署窗口（#181）期间暂停激活和换轮，状态条只说在等指挥官方部署；它也可能开在轮末的状态阶段里。
  const deploySeat = storyDeploySeat(view);
  const deployWindow = deploySeat !== null;
  const deployDone = option(view, "status.deployDone");
  const status = inStatusPhase(view) && !deployWindow;
  // 遭遇战也有状态阶段（A 包）：所有组激活完服务器自动进入，由本轮先手方确认进入下一回合。
  const skirmishStatus = view.mode === "skirmish" && view.action?.phase === "status";
  const statusDone = option(view, "statusDone");
  const setupDone = option(view, "skirmish.setupComplete");
  // 遭遇战标准开场（#899）先各自组军、确认，之后选先手、选区、选棋子和落点都走待选。
  // 升级前开的旧房间没有组军期，双方组好军、还没落子时服务器直接给开场这一项。
  const roster = rosterStage(view);
  const fixes = fixableTrackers(view, pkg.scenarios.find((s) => s.id === view.scenarioId));
  // 有待选时服务器只收选择和撤销（choicePending），手动修正先收起，选完再开。
  const fixing = manual && view.you !== null && !roster && !view.action?.choice;
  const shownTrackers = plain.filter((t) => !(fixing && fixes.includes(t)));
  // 自己这一枚正在行动时，“手动修正”里能改剩余行动；自由桌面直接点小圆点。
  const act = view.activation;
  const actions = act?.figureId && act.seat === view.you && !view.freeSetup ? (view.action?.actionsLeft ?? act.actionsLeft) : null;
  const prepare = roster ? undefined : option(view, "skirmish.prepare");
  // 遭遇战服务器判出胜负（#889）后不再给行动候选，只能撤销；状态条只写谁赢了。
  const skirmishWinner = view.mode === "skirmish" ? (view.skirmishResult?.winner ?? null) : null;
  const ended = Boolean(view.story?.result) || skirmishWinner !== null;
  const endLabel = phased ? "进入状态阶段" : "结束回合";
  // 有待选时（P0b）整个流程停在待选上：状态条下面的待选区说清谁在选什么，状态条上不再摆别的按钮。
  const choosing = Boolean(view.action?.choice);
  // 还没入座：状态条先只做这一件事，空着的座位各一个按钮（战役用阵营名）。
  const freeSeats = (["p1", "p2"] as Seat[]).filter((s) => !view.seats[s].playerId);
  const seating = view.you === null && onTakeSeat && freeSeats.length > 0;
  if (seating && !desk)
    return (
      <div ref={hudRef} className="status-hud seating">
        <span className="hud-turn">选一个座位</span>
        {freeSeats.map((s) => (
          <button key={s} className={`seat-btn ${s} hud-pick`} onClick={() => onTakeSeat(s)}>
            坐{name(s)}
          </button>
        ))}
      </div>
    );
  const mineChoice = Boolean(view.action?.choice?.id);
  const lead = roster ? null : leadOf(view, name);
  const fixRow = fixing && (
    <div className="hud-manual-row">
      {actions !== null && <Counter name="剩余行动" owner={view.you} value={actions} max={MAX_ACTIONS} onStep={(delta) => askFix((open) => actionsFix(actions, delta, open))} />}
      {fixes.map((t) => (
        <Counter
          key={t.id}
          name={t.name}
          owner={t.owner}
          value={t.value}
          onStep={(delta) => (view.freeSetup ? void run({ type: "tracker.adjust", trackerId: t.id, delta }) : askFix((open) => trackerFix(t, delta, open)))}
        />
      ))}
      {turn && !view.activation && <TurnHandOff view={view} name={name} askReason={askReason} />}
      {!status && !ended && turn && (
        <ArmButton label={endLabel} confirm={`还有没激活的组，确定${endLabel}？`} seq={view.seq} onConfirm={() => void run(pin({ type: "round.end" }))} />
      )}
      {view.mode === "campaign" && !freeObjects(view) && (
        <button className="hud-end" onClick={onAddGroup}>
          加部署组
        </button>
      )}
    </div>
  );
  if (desk) {
    const current = view.activation?.figureId ? view.figures.find((f) => f.id === view.activation!.figureId) : undefined;
    const actionsLeft = view.action?.actionsLeft ?? view.activation?.actionsLeft ?? 0;
    const nameOf = (f: Figure) => sayFigure(f, units, view);
    // 要在地图上点的待选，问话写到顶上那句，眼睛不用在地图和底座之间来回；要在底座上按的，问话就写在按钮旁边。
    const mapAsk = view.action?.choice;
    const asked = mapAsk?.id && !choiceOnStage && mapAsk.options?.some((o) => optionCell(mapAsk.kind, o)) ? unquoted(mapAsk.prompt ?? "").replace(/ 1，第 1\/1 枚/, "") || null : null;
    // 问话里点了名、还没上场的那枚：底座上放它的脸，知道在给谁挑地方。
    const placing = asked ? view.figures.find((f) => f.x === null && asked.includes(nameOf(f))) : undefined;
    const line: Headline = seating ? { seat: null, mine: true, who: "选一个座位" } : headlineOf(view, name, { ...desk.doing, prompt: desk.doing.prompt ?? asked, placing: placing && nameOf(placing), figure: current ? nameOf(current) : null, actionsLeft });
    const ourTurn = view.activation?.seat === view.you && view.you !== null;
    const face = (g: Group) => figureFace(units.get(g.unitDefId), view.figures.find((f) => g.figureIds.includes(f.id) && !f.defeated), view, pkg);
    // 底座上的人：正在行动的；还没人行动就是自己刚行动过的那位，再没有就取自己的第一个。
    if (acting) lastActor.current = acting.id;
    const alive = (f: Figure | undefined) => (f && f.x !== null && !f.defeated ? f : undefined);
    const shown = alive(current) ?? alive(view.figures.find((f) => f.id === lastActor.current)) ?? view.figures.find((f) => f.owner === (view.you ?? "p1") && alive(f));
    const deploying = deployWindow ? deploySeat === view.you : status && view.you === "p1";
    const roundOver = !status && !deployWindow && !ended && !choosing && !view.activation && anyOnMap && !turn && view.you !== null;
    const picking = !status && !deployWindow && !choosing && !view.activation && anyOnMap && turn !== null && view.you === turn;
    const nexts = ourTurn && !current && !choosing && perFigure(view.activation) ? nextFigures(view) : null;
    const askMine = mineChoice && !choiceOnStage && !view.action?.choice?.openGroups;
    const panel = !choiceOnStage && !view.action?.choice?.openGroups && (
      <ChoicePanel key={view.action?.choice?.id ?? ""} view={view} dice={pkg.dice} cards={pkg.cards} units={units} name={name} sending={choiceSending} onResolve={onResolveChoice} onHover={onHoverChoice} at={choiceAt} says={choiceSays} landing={landing} bare={lead !== null} hints={askHints} told={asked !== null} />
    );
    const idle = view.you === null ? null : choosing ? line.who : !ourTurn ? line.who : null;
    const acts: ActingProps = { view, pkg, units, run, onMove, onMovePeek, onAttack, onInteract, doorPick, onDoor, onRest, deed, onDeed };
    const cancel = stop && <DeskKey kind="cancel" look="end" label="取消" on onClick={stop} />;
    // 底座里同一时间只有一件事：后一步顶掉前一步。带着人的（行动、选目标、答待选）左边的脸和血条不动。
    const [kind, body]: [string, ReactNode] = seating
      ? ["pick", freeSeats.map((s) => <DeskKey key={s} kind="end" label={`坐${name(s)}`} look={`go ${s}`} on onClick={() => onTakeSeat!(s)} />)]
      : desk.over
        ? ["pick", desk.over]
        : stop
          ? aim && ourTurn && current
            ? // 主要靠点地图：大键不动，按着的那个亮着，候选缩成上面一行，“取消”占着“结束”的位置。
              ["act", <DeskActs {...acts} figure={shown} idle={idle} aim={{ key: aim, picks: prompt, stop }} />]
            : prompt
              ? ["ask", <><div className="desk-ask">{prompt}</div>{cancel}</>]
              : ["pick", cancel]
          : askMine
            ? ["ask", <div className="desk-ask">{panel}</div>]
            : deploying && !ended && !choosing
              ? [
                  "deploy",
                  <>
                    <div className="desk-ask">
                      <StatusDeploy view={view} units={units} regions={regions} onHoverRegion={onHoverRegion} run={run} />
                    </div>
                    {deployWindow
                      ? deployDone && <DeskKey kind="end" look="ready" label={deployDone.label} on={deployDone.enabled} reason={deployDone.reason} onClick={() => void run({ type: "status.deployDone" })} />
                      : // 服务器先弹一个“完成 / 继续部署”的待选（askConfirmation），选了“完成”才结算轮末、进入下一轮。
                        <DeskKey kind="end" look="ready" label="部署完成" title="结算这一轮的轮末效果，进入下一轮" on onClick={() => void run({ type: "round.statusDone", askConfirmation: true })} />}
                  </>,
                ]
              : nexts
                ? [
                    "pick",
                    <>
                      {nexts.map((f) => (
                        <DeskPick key={f.id} face={figureFace(units.get(f.unitDefId), f, view, pkg)} name={nameOf(f)} onClick={() => void run({ type: "activation.figure", figureId: f.id })} />
                      ))}
                      {view.action && nexts.length > 0 && <RestKey key={view.seq} view={view} n={nexts.length} onRest={onRest} />}
                      {(!view.action || nexts.length === 0) && <DeskKey kind="end" look="ready" label="结束" title="用掉这一组的一个激活标记，轮到下一组" on onClick={() => void run({ type: "activation.end" })} />}
                    </>,
                  ]
                : picking
                  ? [
                      "pick",
                      <>
                        {view.groups
                          .filter((g) => startable(view, g))
                          .map((g) => (
                            <DeskPick key={g.id} face={face(g)} name={startLabels?.[g.id] ?? groupName(g, units.get(g.unitDefId))} on={pickingGroup === g.id} onClick={() => onStartGroup(g)} />
                          ))}
                        {/* 按规则让过：服务器给了才摆，点了直接交给对方，不用写理由。 */}
                        {passOption && <DeskKey kind="next" label={passOption.label || "让过"} on={passOption.enabled} reason={passOption.reason} title={`不消耗激活标记，交给${name(otherSeat(turn!))}激活`} onClick={() => void run({ type: "activation.pass" })} />}
                      </>,
                    ]
                  : roundOver
                    ? ["pick", <DeskKey kind="end" look={view.you === "p1" ? "go ready" : "go"} label={endLabel} on onClick={() => void run({ type: "round.end" })} />]
                    : ["act", <DeskActs {...acts} figure={shown} idle={idle} />];
    const onPlate = kind === "act" ? shown : kind === "ask" ? (placing ?? (ourTurn ? shown : undefined)) : undefined;
    return (
      <>
        <div ref={hudRef} className={["desk-line", line.mine ? "mine" : "wait", line.seat].filter(Boolean).join(" ")} role="status">
          {anyOnMap && (
            <span className="desk-round">
              第 <b>{view.round}</b>
              {view.story?.roundLimit ? `/${view.story.roundLimit}` : ""} 回合
            </span>
          )}
          <strong key={line.who}>{line.who}</strong>
          {line.act && (
            <span className={line.win ? "desk-act win" : "desk-act"}>
              <Words>{line.act}</Words>
            </span>
          )}
        </div>
        <TurnCall line={line} name={name} told={desk.told} wait={desk.wait} />
        <div className={["desk-dock", kind, line.mine && "mine", kind === "act" && !ourTurn && "wait", early && "early"].filter(Boolean).join(" ")} data-cover inert={hold || early}>
          <div className="desk-strip">
            {desk.beat}
            {winAsk && deed && <WinAsk label={deed.label} other={winAsk} onWin={() => onWinAnswer(true)} onOther={() => onWinAnswer(false)} />}
            {ontoAsk && <HitOrStepAsk on={ontoAsk} deed={ontoDeed} onHit={() => onOntoAnswer(true)} onStep={() => onOntoAnswer(false)} />}
            {why && <WhyAsk {...why} onGo={onWhyGo} />}
            {strainAsk && <StrainAsk step={strainAsk} onGo={() => onStrainAnswer(true)} onStay={() => onStrainAnswer(false)} />}
            {endAsk && <EndAsk onEnd={() => onEndAnswer(true)} onStay={() => onEndAnswer(false)} />}
            {spare && !ended && !view.undoRequest && <SpareNote spare={spare} onUndo={() => void run({ type: "undo", undoTargetId: spare.step, seq: view.seq })} />}
            {!ended && <DefeatAsk view={view} units={units} run={run} />}
            {!choosing && !(kind === "act" && ourTurn) && <EffectButtons view={view} run={run} />}
            {!askMine && panel}
            {fixRow}
            {!view.action && <ActivationHints view={view} pkg={pkg} units={units} run={run} />}
          </div>
          <div className="desk-plate">
            {onPlate && <DeskFigure figure={desk.figures.find((f) => f.id === onPlate.id) ?? onPlate} name={nameOf(onPlate)} view={view} pkg={pkg} units={units} using={onPlate.id === current?.id ? desk.weapon : null} hits={desk.hits} onOpen={() => onKit(onPlate.id)} />}
            <div className={`desk-body ${kind}`}>{body}</div>
          </div>
        </div>
      </>
    );
  }
  return (
    <div ref={hudRef} className={["status-hud", mineChoice && "choosing", early && "early"].filter(Boolean).join(" ")} inert={hold || early}>
      {prompt && (
        <div className="hud-prompt" role="group">
          {prompt}
        </div>
      )}
      {roster ? (
        <RosterStatus view={view} roster={roster} name={name} run={run} onPlan={onPlan} />
      ) : (
        <span className="hud-round">
          {/* key 跟着回合：换轮时数字重新挂上，跳一下；进房间、刷新时不跳。 */}
          第 <b key={view.round} className={view.round === firstRound.current ? undefined : "turned"}>{view.round}</b>
          {view.story?.roundLimit ? `/ ${view.story.roundLimit} 回合` : "回合"}
        </span>
      )}
      {lead && <span className={`hud-lead ${lead.who} ${lead.mine ? "mine" : "foe"}`}>{lead.text}</span>}
      {/* 激活阶段不写：打头那句已经说了轮到谁激活。正在进状态阶段、开头的待选还没选完时先写上，能做什么仍看 inStatusPhase。 */}
      {view.statusStarting && !status && !deployWindow && <span className="hud-phase status p1">状态阶段</span>}
      {deployWindow && !ended && deployDone && (
        <span className={`hud-phase status ${deploySeat}`}>
          剧本部署
          {/* 直接点也行，等于跳过部署；部署和关窗都能撤销。 */}
          <WhyButton className="primary hud-end" on={deployDone.enabled} reason={deployDone.reason} onClick={() => void run({ type: "status.deployDone" })}>
            {deployDone.label}
          </WhyButton>
        </span>
      )}
      {status && (
        <span className="hud-phase status p1">
          状态阶段
          {view.you === "p1" && !ended && !choosing && (
            // 服务器先弹一个“完成 / 继续部署”的待选（askConfirmation），选了“完成”才结算轮末、进入下一轮。
            <button className="primary hud-end" title="部署和增援做完了：结算这一轮的轮末效果，进入下一轮" onClick={() => void run({ type: "round.statusDone", askConfirmation: true })}>
              部署和增援完成
            </button>
          )}
        </span>
      )}
      {skirmishStatus && !ended && (
        <span className="hud-phase status">
          状态阶段
          {statusDone?.enabled && (
            <button className="primary hud-end" onClick={() => void run({ type: "round.statusDone" })}>
              {statusDone.label}
            </button>
          )}
        </span>
      )}
      {initiativeShown && <span className="hud-init">
        先手
        {canSwap ? (
          <button
            className={`initiative ${view.initiative}`}
            title="点两下把先手交给对方"
            disabled={choosing}
            onClick={() => swapArm.press("swap", () => void run(pin({ type: "initiative.set", seat: otherSeat(view.initiative) })))}
          >
            {swapArm.armed === "swap" ? `再点交给${name(otherSeat(view.initiative))}` : name(view.initiative)}
          </button>
        ) : (
          <span className={`initiative ${view.initiative}`}>{name(view.initiative)}</span>
        )}
      </span>}
      {prepare && !choosing && (
        <span className="hud-turn">
          <button className="primary hud-end" disabled={!prepare.enabled} title={prepare.reason ?? undefined} onClick={() => void run({ type: "skirmish.prepare" })}>
            {prepare.label}
          </button>
        </span>
      )}
      {view.mode === "skirmish" && view.you && view.round === 1 && !anyOnMap && !roster && !prepare && !choosing &&
        // 自由桌面和旧房间：自己还没组军就在这里给下一步，组好了写明在等对方，不然状态条空着像卡住了。
        (!view.groups.some((g) => g.owner === view.you) ? (
          <span className="hud-turn">
            <button className="primary hud-end" title="开局前挑好部署组和指令卡，一次摆上" onClick={onPlan}>
              开局方案
            </button>
          </span>
        ) : (
          !view.groups.some((g) => g.owner === otherSeat(view.you!)) && <span className={`hud-turn ${otherSeat(view.you)}`}>等{name(otherSeat(view.you))}组军</span>
        ))}
      {skirmishWinner && (
        <button className={`hud-turn hud-result ${skirmishWinner}`} onClick={onShowResult}>
          {name(skirmishWinner)}获胜
        </button>
      )}
      {view.activation && !ended ? (
        <ActivationStatus view={view} pkg={pkg} units={units} run={run} onMove={onMove} onMovePeek={onMovePeek} onAttack={onAttack} onInteract={onInteract} doorPick={doorPick} onDoor={onDoor} onRest={onRest} deed={deed} onDeed={onDeed} />
      ) : (
        // 有结局就以结局为准，不再说轮到谁；状态阶段由上面的阶段说明代替；有待选时看下面的待选区。
        !status &&
        !skirmishStatus &&
        !deployWindow &&
        !ended &&
        !choosing &&
        anyOnMap &&
        (turn ? (
          view.you === turn && setupDone ? (
            // 遭遇战第一轮开打前（#577）：服务器只给先手方这一项，确认了才列可激活的组。有开场效果时停在待选区，选完按新的候选组激活。
            // 组详情里的“开始激活”照样能直接开打，服务器会一并收尾布置。
            <span className={`hud-turn ${turn}`}>
              <button className="primary hud-end" disabled={!setupDone.enabled} title={setupDone.reason ?? "双方都摆好了：结算开场效果，然后开始激活"} onClick={() => void run({ type: "skirmish.setupComplete" })}>
                {setupDone.label}
              </button>
            </span>
          ) : view.you === turn ? (
            // 轮到自己：能开始激活的组直接列成按钮，不用去下面组卡上找。有 action 时按服务器给的候选组。
            <span className={`hud-turn ${turn}`}>
              <span className="hud-btns">
                {view.groups
                  .filter((g) => startable(view, g))
                  .map((g) => {
                    const u = units.get(g.unitDefId);
                    return (
                      <button key={g.id} className="hud-pick" aria-pressed={pickingGroup === g.id} onClick={() => onStartGroup(g)}>
                        {startLabels?.[g.id] ?? groupName(g, u)}
                      </button>
                    );
                  })}
              </span>
              {/* 按规则让过（遭遇战待激活组比对方少，或剧本允许）：服务器给了才摆，点了直接交给对方，不用写理由。 */}
              {passOption && (
                <WhyButton className="hud-end" on={passOption.enabled} reason={passOption.reason} title={`不消耗激活标记，交给${name(otherSeat(turn))}激活`} onClick={() => void run({ type: "activation.pass" })}>
                  {passOption.label || "让过"}
                </WhyButton>
              )}
            </span>
          ) : null
        ) : (
          <span className="hud-turn done">
            {turnKnown(view) ? "本轮都激活完了" : "都激活过了"}
            {view.you !== null && (
              <button className="primary hud-end" onClick={() => void run({ type: "round.end" })}>
                {endLabel}
              </button>
            )}
          </span>
        ))
      )}
      {winAsk && deed && <WinAsk label={deed.label} other={winAsk} onWin={() => onWinAnswer(true)} onOther={() => onWinAnswer(false)} />}
            {ontoAsk && <HitOrStepAsk on={ontoAsk} deed={ontoDeed} onHit={() => onOntoAnswer(true)} onStep={() => onOntoAnswer(false)} />}
            {why && <WhyAsk {...why} onGo={onWhyGo} />}
      {strainAsk && <StrainAsk step={strainAsk} onGo={() => onStrainAnswer(true)} onStay={() => onStrainAnswer(false)} />}
      {endAsk && <EndAsk onEnd={() => onEndAnswer(true)} onStay={() => onEndAnswer(false)} />}
      {spare && !ended && !view.undoRequest && <SpareNote spare={spare} onUndo={() => void run({ type: "undo", undoTargetId: spare.step, seq: view.seq })} />}
      {!choosing && <EffectButtons view={view} run={run} />}
      {!choosing && acting && actingFace && (
        <Kit face={actingFace} view={view} pkg={pkg} stats={!campaignHero(view, acting, actingFace)} speed={acting.speed} onOpen={() => onKit(acting.id)} />
      )}
      {shownTrackers.length > 0 && (
        <span className="hud-values">
          {shownTrackers.map((t) =>
            t.id === "threat" ? (
              <ThreatValue key={t.id} value={t.value} level={threatLevel} gain={view.threatPerRound} />
            ) : (
              <span key={t.id} title={t.name}>
                {t.name} <b>{t.value}</b>
              </span>
            ),
          )}
        </span>
      )}
      {/* 有待选时点不了，收起来，不占一行。 */}
      {view.you !== null && !roster && !choosing && (
        <button className={manual ? "hud-manual on" : "hud-manual"} aria-expanded={manual} onClick={() => onManual(!manual)}>
          手动修正
        </button>
      )}
      {onDiceSlot && !roster && <span className="hud-dice" ref={onDiceSlot} />}
      {fixRow}
      <TokenPools view={view} pkg={pkg} />
      {view.mode === "skirmish" && !roster && (
        <div className="scoreboard">
          {(["p1", "p2"] as Seat[]).map((s) => {
            const t = vp(s);
            const value = t?.value ?? 0;
            const loose = t && view.freeSetup && view.you === s;
            const bonus = bonusOf(s);
            const extra = bonus.reduce((n, b) => n + b.value, 0);
            const pct = (n: number) => Math.min(100, (n / VICTORY) * 100);
            // 离 40 分不到 10 分（额外分也算）时整块亮起来，提醒双方这一方快赢了；分出胜负后不再亮。
            const near = !ended && value + extra >= VICTORY - 10;
            return (
              <div
                key={s}
                className={near ? `vp ${s} near` : `vp ${s}`}
                title={
                  bonus.length
                    ? `${name(s)}已得 ${value} 分，${bonus.map((b) => b.name).join("、")}另算 ${extra} 分，合计到 ${VICTORY} 分获胜；额外分随局面变，没了就不算`
                    : `${name(s)}的胜利分，到 ${VICTORY} 分获胜`
                }
              >
                {loose && (
                  <button className="step" title="胜利分减 1" disabled={choosing} onClick={() => void run({ type: "tracker.adjust", trackerId: t.id, delta: -1 })}>
                    −
                  </button>
                )}
                <span className="vp-value">
                  {value}
                  {gain[s] ? (
                    <small key={gain[s].key} className="vp-gain">
                      +{gain[s].n}
                    </small>
                  ) : (
                    <small>/{VICTORY}</small>
                  )}
                </span>
                {loose && (
                  <button className="step" title="胜利分加 1" disabled={choosing} onClick={() => void run({ type: "tracker.adjust", trackerId: t.id, delta: 1 })}>
                    +
                  </button>
                )}
                {bonus.length > 0 && (
                  <span className="vp-bonus">
                    额外 <b>{extra}</b>
                  </span>
                )}
                <span className="vp-bar">
                  <i style={{ width: `${pct(value)}%` }} />
                  {extra > 0 && <i className="extra" style={{ width: `${pct(value + extra) - pct(value)}%` }} />}
                </span>
              </div>
            );
          })}
        </div>
      )}
      {/* 任务或遭遇战结束后不再问负伤：只到任务结束为止的生命加成到期，英雄会刚好满伤，但这时确认已经没有意义。 */}
      {!ended && <DefeatAsk view={view} units={units} run={run} />}
      {!choosing && <StatusDeploy view={view} units={units} regions={regions} onHoverRegion={onHoverRegion} run={run} />}
      {!choiceOnStage && !view.action?.choice?.openGroups && <ChoicePanel key={view.action?.choice?.id ?? ""} view={view} dice={pkg.dice} cards={pkg.cards} units={units} name={name} sending={choiceSending} onResolve={onResolveChoice} onHover={onHoverChoice} at={choiceAt} says={choiceSays} landing={landing} bare={lead !== null} hints={askHints} />}
      {/* 流血、虚弱这些到点结算由服务器自动做（C 包），日志里有记录；旧服务器才需要提醒玩家手动处理。 */}
      {!view.action && <ActivationHints view={view} pkg={pkg} units={units} run={run} />}
    </div>
  );
}

/**
 * 状态阶段和剧本部署窗口里指挥官方的部署、增援：候选和价钱都来自服务器的 statusDeployment，已经按减费后的
 * 费用和落点筛过，列出来的就是付得起、放得下的，按钮上写真要付的价。选中一组后：自动摆放
 * （只提交组 ID，落点由服务器在所有启用的部署区里选）、指定另一个启用的部署区，或者在地图上点落点；
 * 后两种由服务器校验落点，放不下时把它的错误原样显示。
 */
function StatusDeploy({
  view,
  units,
  regions,
  onHoverRegion,
  run,
}: {
  view: TableView;
  units: Map<string, UnitDef>;
  regions: StoryRegion[];
  onHoverRegion: (regionId: string | null) => void;
  run: Run;
}) {
  const [pick, setPick] = useState<{ kind: "deploy" | "reinforce"; groupId: string } | null>(null);
  const windowDeploy = option(view, "status.deploy");
  if (view.you !== "p1" || view.story?.result) return null;
  const effects = deployRowEffects(view);
  const threat = view.trackers.find((t) => t.id === "threat")?.value ?? 0;
  // 没有候选的一栏不显示，两栏都空、也没有同伴部署效果就整行不显示。
  // 剧本部署窗口（#1104）的栏名用服务器给的 label。
  const lists = [
    { kind: "deploy" as const, title: windowDeploy?.label ?? "部署" },
    { kind: "reinforce" as const, title: option(view, "status.reinforce")?.label ?? "增援" },
  ]
    .map((l) => ({ ...l, items: view.statusDeployment?.candidates.filter((c) => c.kind === l.kind) ?? [] }))
    .filter((l) => l.items.length > 0);
  if (!lists.length && !effects.length) return null;
  // 选中的组不在候选里了（威胁花掉了、撤销了），就当没选。
  const picked = pick && lists.some((l) => l.items.some((c) => c.kind === pick.kind && c.groupId === pick.groupId)) ? pick : null;
  const chosen = picked ? view.groups.find((g) => g.id === picked.groupId) : undefined;
  const send = (extra: Record<string, unknown>) =>
    picked && void run({ type: picked.kind === "deploy" ? "status.deploy" : "status.reinforce", groupId: picked.groupId, ...extra }).then((ok) => ok && setPick(null));
  return (
    <div className="hud-deploy">
      {lists.map((l) => (
        <span key={l.kind} className="deploy-list">
          <b>
            {l.title}
            <small>{l.kind === "deploy" ? "整组" : "补 1 枚"}</small>
          </b>
          {l.items.map((c) => {
            const g = view.groups.find((x) => x.id === c.groupId);
            if (!g) return null;
            const on = picked?.kind === c.kind && picked.groupId === c.groupId;
            return (
              <button
                key={c.groupId}
                className={on ? "on" : undefined}
                aria-pressed={on}
                title={costTitle(c, threat)}
                onClick={() => setPick(on ? null : { kind: c.kind, groupId: c.groupId })}
              >
                {groupName(g, units.get(g.unitDefId))}
                <ThreatCost of={c} />
              </button>
            );
          })}
        </span>
      ))}
      {effects.length > 0 && (
        <span className="deploy-list">
          {effects.map((o) => (
            <WhyButton
              key={o.id}
              on={o.enabled}
              reason={o.reason}
              title={effectTitle(o)}
              onClick={() => {
                // 落点走效果自己的待选（先选部署点、再选格），手上正选着的组先放下，免得点格时放错。
                setPick(null);
                void run({ type: "effect.activate", effectId: o.id, requestId: newId(), seq: view.seq });
              }}
            >
              {o.label}
              {o.cost && <small>{o.cost}</small>}
              {gainsNothing(o) && <small>{NOTHING}</small>}
            </WhyButton>
          ))}
        </span>
      )}
      {picked && chosen && (
        <DeployWhere
          regions={regions}
          onHoverRegion={onHoverRegion}
          onSend={send}
        />
      )}
    </div>
  );
}

/** 选好组以后放到哪：自动摆、指定部署区、或去地图上点。 */
function DeployWhere({
  regions,
  onHoverRegion,
  onSend,
}: {
  regions: StoryRegion[];
  onHoverRegion: (regionId: string | null) => void;
  onSend: (extra: Record<string, unknown>) => void;
}) {
  // 这一栏因为摆好了、撤销了或换了组收起时，鼠标还停在按钮上也收不到离开事件：收起时把地图上的描亮一起撤掉。
  useEffect(() => () => onHoverRegion(null), [onHoverRegion]);
  // 三个都叫“绿色部署点”时光看名字分不清：只给重名的补上第一格的行列，写法和日志一样（审计 TAU-045）。
  const label = (r: StoryRegion) => {
    const name = zhName(r);
    const first = r.cells[0];
    return first && regions.some((o) => o !== r && zhName(o) === name) ? `${name}（第 ${first[1] + 1} 行第 ${first[0] + 1} 列）` : name;
  };
  return (
    <span className="deploy-where">
      <button className="primary" title={`由服务器选合法位置，想指定地点就${regions.length > 1 ? "选部署区或" : ""}自己点格子`} onClick={() => onSend({})}>
        自动摆放
      </button>
      {regions.length > 1 &&
        regions.map((r) => (
          <button
            key={r.id}
            title="摆到这个部署区"
            onMouseEnter={() => onHoverRegion(r.id)}
            onMouseLeave={() => onHoverRegion(null)}
            onFocus={() => onHoverRegion(r.id)}
            onBlur={() => onHoverRegion(null)}
            onClick={() => onSend({ regionId: r.id })}
          >
            {label(r)}
          </button>
        ))}
      <button title="在地图上逐枚点标亮的格子" onClick={() => onSend({ chooseCells: true })}>
        自己选格
      </button>
    </span>
  );
}

/**
 * 两次整组激活之间手动交棒（activation.passTurn，要写理由；旧服务器是 activationTurn.set）：按规则让过或纠正轮次时用，收在状态条的“手动修正”里。
 * 只有服务器记轮次、对方还有能激活的组时才给，任一入座玩家都能点。
 */
function TurnHandOff({ view, name, askReason }: { view: TableView; name: (s: Seat) => string; askReason: (label: string, op: Op) => void }) {
  const turn = view.activationTurn;
  if (view.you === null || !turn || view.activation) return null;
  const other = otherSeat(turn);
  if (!view.groups.some((g) => g.owner === other && canActivate(view, g))) return null;
  return (
    <button className="hud-end" title="按规则让过，或者轮次记错了要改" onClick={() => askReason(`交给${name(other)}激活`, { type: view.action ? "activation.passTurn" : "activationTurn.set", seat: other })}>
      交给{name(other)}激活
    </button>
  );
}

/**
 * 待选区（P0b，契约 ChoiceView）：服务器停下来等某一方选择时，贴在状态条下沿、与状态条同宽。
 * 选择方看到一句提示和每个选项一个大按钮；另一方和旁观者只看到一条“等某方选择”。
 * 不按 kind 分别做界面：以后的重掷、花电、指定格子、互动选项都走 prompt 加 options 这一套。
 * 提交时新生成 requestId、带当前 seq；断线补发用的是同一个操作对象，requestId 不变（服务器按它去重）。
 * 撤销照常在顶栏，服务器允许待选时撤销整批。
 */
/**
 * 大型棋子推离的落点待选（#885）：选项编号是“x,y”（保持朝向），找不到推移落点、换朝向放置时是“x,y,宽,高”。
 * 坐标是左上格，选项文字列全部占格；只有带宽高的能算出整个底座。
 */
const MASSIVE_PUSH = "figure.massivePush";
function footprintOf(id: string) {
  const m = /^(\d+),(\d+),(\d+),(\d+)$/.exec(id);
  if (!m) return [];
  const [x, y, w, h] = m.slice(1).map(Number);
  return Array.from({ length: w * h }, (_, i) => ({ x: x + (i % w), y: y + Math.floor(i / w) }));
}
const targetCell = (kind: string | undefined, id: string) => {
  const m = kind === TEST_TARGET ? /^cell:(\d+):(\d+)$/.exec(id) : null;
  return m ? { x: Number(m[1]), y: Number(m[2]) } : null;
};

/** 几个选项指着同一处时只画一个框，指着其中哪个都算亮；亮着的画在最后，不被旁边的框压住。 */
function onePerPlace<T extends { x: number; y: number; hot?: boolean; tokenId?: string; edges?: string[] }>(marks: T[]): T[] {
  const kept = new Map<string, T>();
  for (const m of marks) {
    const place = m.edges?.join() ?? `${m.tokenId ?? ""}@${m.x},${m.y}`;
    if (m.hot || !kept.has(place)) kept.set(place, m);
  }
  return [...kept.values()].sort((a, b) => Number(Boolean(a.hot)) - Number(Boolean(b.hot)));
}

/** 没有位置的选项超过这么多时，待选区也限高，不盖满地图。 */
const MANY_OPTIONS = 6;

/** 一排选项。限了高、排不下时里面滚：下面还有的，末一行淡出去，看得出能往下滑。 */
function OptionList({ children, onMouseLeave }: { children: ReactNode; onMouseLeave: () => void }) {
  const ref = useRef<HTMLDivElement>(null);
  const [more, setMore] = useState(false);
  const look = () => {
    const el = ref.current;
    if (el) setMore(el.scrollHeight - el.scrollTop - el.clientHeight > 4);
  };
  // 限了高的框自己不变大小，选项换了、按钮多出一行字时要在这里重看。
  useEffect(look);
  useEffect(() => {
    const ro = new ResizeObserver(look);
    ro.observe(ref.current!);
    return () => ro.disconnect();
  }, []);
  return (
    <div ref={ref} className="choice-options" data-more={more || undefined} onScroll={look} onMouseLeave={onMouseLeave}>
      {children}
    </div>
  );
}

function ChoicePanel({
  view,
  dice,
  cards,
  units,
  name,
  sending,
  onResolve,
  onHover,
  at,
  says,
  landing,
  bare = false,
  hints = [],
  told = false,
}: {
  view: TableView;
  dice: DieDef[];
  cards: CardDef[];
  units: Map<string, UnitDef>;
  name: (s: Seat) => string;
  sending: boolean;
  onResolve: (optionId: string) => void;
  /** armed 是触屏点中了、等再点一下的那一项。 */
  onHover: (optionId: string | null, armed: boolean) => void;
  at: (optionId: string) => { x: number; y: number } | null;
  /** 剧情选项选了以后变成什么样，写在按钮上。 */
  says?: (optionId: string) => string;
  landing?: LandingControl;
  /** 外面已经写了在等谁：等对方时只剩来源要说，没有来源就什么都不画。 */
  bare?: boolean;
  /** 写在问题下面：最多几点伤害、会波及谁。 */
  hints?: string[];
  /** 问话已经写在别处（指挥舱顶上那句），这里只留来源和选项。 */
  told?: boolean;
}) {
  // 鼠标指着（或键盘停在）哪个选项。上层按待选 ID 给 key，换了待选就重来，不会把上一个待选指着的项带过来。
  const [hot, setHot] = useState<string | null>(null);
  // 触屏没有悬停，点一下按钮先得到焦点再提交，估算来不及看（审计 TAU-020）。
  // 触屏点带估算的选项：第一下只摆出估算，再点同一项才提交；鼠标、键盘照旧一步。
  // 选项指着地图上几处不同的地方时也一样：第一下先看清说的是哪一处。
  const touch = useRef(false);
  // 点的是牌面选项时，大图也跟着这一下走，记在 card 里。
  const [armed, setArmed] = useState<{ id: string; card?: { def: CardDef; rect: DOMRect } } | null>(null);
  // 估算、地图准星和大图说的都是同一项：手指点过、等确认的优先，没有才看鼠标指着的。
  // 鼠标停在别的按钮上时，手指点完浏览器会在那里补一次移入，不能把刚点的那项换掉（RG-026）；鼠标真的挪了才放下。
  const focus = armed?.id ?? hot;
  useEffect(() => onHover(focus, armed !== null), [focus, armed !== null]);
  useEffect(() => finger.onMouseMove(() => setArmed(null)), []);
  // 指着牌面选项时的大图。
  const [peek, setPeek] = useState<{ def: CardDef; rect: DOMRect } | null>(null);
  const closeBig = () => {
    setPeek(null);
    setArmed((a) => a && { id: a.id });
  };
  const big = armed?.card ?? peek;
  const bigCard = big && view.you && <CardPeek def={big.def} rect={big.rect} seat={view.you} onClose={closeBig} />;
  const choice = view.action?.choice;
  if (!choice) return null;
  // 来源只是这一关的任务名时不贴：左上角一直写着。
  const source = choice.source?.kind === "mission" && !choice.source.ability ? null : choice.source;
  if (choice.id && choice.options?.length) {
    const cells = choice.options.filter((o) => optionCell(choice.kind, o)).length;
    // 插入行动：亮格是移动，和“攻击”并排让玩家二选一，写清楚点格子就是移动。
    const moves = choice.options.some((o) => optionCell(choice.kind, o) && (choice.kind === "action.inserted" || o.moveCost));
    // 选的是掷出的骰子（重掷、设置骰面的第一步）：按钮里画出这颗现在的骰面，服务器写的“第几面”就去掉。
    const roll = choiceRoll(choice, view.rolls);
    const rolled = (o: ChoiceOption) => roll?.dice[dieIndexOf(choice, o) ?? -1];
    const previews = choice.options.some((o) => o.preview);
    const hotPreview = choice.options.find((o) => o.id === focus)?.preview;
    // 选地图板块（#1018）：选项编号就是板块名，指着哪项地图上就描出哪块。按钮只写板块名，一屏摆得下二十多块。
    // 选武器（选项编号是武器牌实例）：武器名后面带上它的改装，两把枪分得清哪把装了什么。
    const label = (o: ChoiceOption) =>
      choice.kind === "attack.weapon"
        ? weaponLabel(o.label, view.zones, cards, o.id)
        : (tileName(o.id, view.map, view.story ? stageRegions(view.story) : []) ?? regionLabel(o));
    // 要打的指令牌（#1125）：选项带手牌实例编号，在本方手牌区找牌面；借来的牌在对手公开弃牌区里，一起找。
    // 带牌面的选项画成一排小牌，太多时横着滚，不往下撑，免得盖住地图；指着放大，触屏第一下放大、再点才选。
    const cardOf = (cardId?: string | null) => {
      if (!cardId) return undefined;
      const defId = view.zones.flatMap((z) => z.cards).find((c) => c.id === cardId)?.defId;
      return defId ? cards.find((d) => d.id === defId) : undefined;
    };
    const shown = choice.options.filter((o) => !optionCell(choice.kind, o));
    const faces = shown.flatMap((o) => {
      const def = o.cardId ? cardOf(o.cardId) : optionFace(o.id, cards, units);
      return def ? [{ o, def, key: o.cardId ?? def.id }] : [];
    });
    // “是否打出某牌”按谁来打分成几项时，这几项指着同一张牌：牌面只画一张，只供看，选项照旧是按钮。
    const sameCard = (f: { key: string }) => faces.filter((g) => g.key === f.key).length > 1;
    const picks = faces.filter((f) => !sameCard(f));
    const shared = faces.filter((f, i) => sameCard(f) && faces.findIndex((g) => g.key === f.key) === i).map((f) => f.def);
    const plain = picks.length ? shown.filter((o) => !picks.some((f) => f.o === o)) : shown;
    // 能力和指令牌合在一个待选里时（#1253）服务器先列能力再列牌：排在牌前面的选项就摆在牌前面，不自己重排。
    const firstCard = picks.length ? shown.indexOf(picks[0].o) : 0;
    const [ahead, rest] = [plain.filter((o) => shown.indexOf(o) < firstCard), plain.filter((o) => shown.indexOf(o) >= firstCard)];
    const spots = new Set(plain.flatMap((o) => at(o.id) ?? []).map((p) => `${p.x},${p.y}`));
    // 一批里有的要点两下、有的点一下就生效反而容易点错：只要指着两处以上，每一项都先选中再确定。
    const twice = spots.size > 1;
    // 要在地图上认地方的、选项多得会盖满地图的：状态条收起、待选区限高，把地图让出来。
    const yields = spots.size > 0 || cells > 0 || plain.length > MANY_OPTIONS;
    // 几枚标记同名时，按钮带上各自的位置。
    const names = new Map(placed(plain.map((o) => ({ id: o.id, label: label(o), at: at(o.id) }))).map((n) => [n.id, n.label]));
    const optionButton = (o: (typeof plain)[number]) => {
      const text = names.get(o.id)!;
      const die = rolled(o) ?? optionDie(choice, o, dice);
      const ends = choice.kind === "surge" && o.id === SURGE_END;
      const [lead, gain] = o.preview ? optionParts({ ...o, label: text }, armed?.id === o.id) : ["", ends ? surgeEnd(text, roll?.steps?.surge.left) : text];
      const color = optionDieKind(choice, o, dice)?.color;
      // 逐项来源（#1169）：和整个待选的来源不同、选项文字里也没写时才补，几张牌同时能发动时分得清是哪张。
      const from = o.source && (!choice.source || sourceName(o.source) !== sourceName(choice.source)) ? sourceBefore(o.source, o.label) : null;
      return (
        <button
          key={o.id}
          className={armed?.id === o.id ? "armed" : undefined}
          aria-pressed={twice ? armed?.id === o.id : undefined}
          disabled={sending}
          onPointerDown={(e) => (touch.current = e.pointerType !== "mouse")}
          onMouseEnter={() => setHot(o.id)}
          onFocus={() => setHot(o.id)}
          onClick={() => {
            if (touch.current && (o.preview || twice) && armed?.id !== o.id) return setArmed({ id: o.id });
            onResolve(o.id);
          }}
        >
          {die && <DieChip die={die} def={dice.find((d) => d.id === die.dieId)} />}
          {color && <i className="choice-die" style={{ ["--die" as string]: color }} />}
          {from && <small className="choice-src">{from}</small>}
          {lead && <span className="choice-lead">{lead}</span>}
          {die ? o.label.replace(/\s*第 \d+ 面(?=[，（]|$)/g, "") : gain}
          {says?.(o.id) && <small className="choice-says">{says(o.id)}</small>}
          {twice && !o.preview && armed?.id === o.id && <small className="choice-again">再点确认</small>}
        </button>
      );
    };
    return (
      <div className={`choice-panel mine${picks.length ? " cards" : yields ? " clear-map" : ""}`} role="group" aria-label={choice.prompt}>
        {(!told || source) && (
          <p className="choice-prompt">
            {source && <ChoiceSourceTag source={source} cards={cards} peeked={peek?.def} onPeek={setPeek} />}
            {!told && <Words>{unquoted(choice.prompt ?? "")}</Words>}
          </p>
        )}
        {hints.map((h) => (
          <p key={h} className="choice-preview">
            {h}
          </p>
        ))}
        {ahead.length > 0 && (
          <div className="choice-options ahead" onMouseLeave={() => setHot(null)}>
            {ahead.map(optionButton)}
          </div>
        )}
        {faces.length > 0 && (
          <div className="choice-cards" onMouseLeave={() => setPeek(null)}>
            {shared.map((def) => (
              <span
                key={def.id}
                className="choice-card"
                onMouseEnter={(e) => setPeek({ def, rect: e.currentTarget.getBoundingClientRect() })}
                // 手指滑动收起后再点同一处，浏览器不再报移入，只报一次移动。
                onMouseMove={(e) => peek?.def !== def && setPeek({ def, rect: e.currentTarget.getBoundingClientRect() })}
              >
                <span className={`mini-card ${view.you ?? ""}`}>
                  <CardFace def={def} />
                </span>
              </span>
            ))}
            {picks.map(({ o, def }) => (
              <button
                key={o.id}
                className={armed?.id === o.id ? "choice-card armed" : "choice-card"}
                aria-label={o.label}
                disabled={sending}
                onPointerDown={(e) => (touch.current = e.pointerType !== "mouse")}
                onMouseEnter={(e) => setPeek({ def, rect: clearOfAsk(e.currentTarget) })}
                onFocus={(e) => setPeek({ def, rect: clearOfAsk(e.currentTarget) })}
                onClick={(e) => {
                  if (touch.current && armed?.id !== o.id) return setArmed({ id: o.id, card: { def, rect: clearOfAsk(e.currentTarget) } });
                  closeBig();
                  onResolve(o.id);
                }}
              >
                <span className={`mini-card ${view.you ?? ""}`}>
                  <CardFace def={def} />
                </span>
                <span className="choice-card-label">{armed?.id === o.id ? "再点确认" : o.label}</span>
              </button>
            ))}
          </div>
        )}
        {bigCard}
        <OptionList onMouseLeave={() => setHot(null)}>
          {cells > 0 && <span className="choice-map">{moves ? "点亮格移动" : "在地图上点落点"}</span>}
          {landing && <PosePicker {...landing} sending={sending} />}
          {rest.map(optionButton)}
        </OptionList>
        {/* 电估算（#267）：按钮上只写花多少、得到什么，指着哪项在这里写选后的命中和伤害。
            放在按钮下面单独一行、常驻占位：估算变长只往下撑，按钮不挪位（审计 TAU-067）。 */}
        {previews && <p className="choice-preview">{hotPreview ? `选这项：${hotPreview}` : "\u00a0"}</p>}
      </div>
    );
  }
  const who = view.action?.waitingFor ?? view.action?.activeSeat ?? null;
  if (bare && !source) return null;
  // 来源公开时（#1169）等待方也看得到在选哪张牌、哪个单位的效果。
  return (
    <div className={`choice-panel wait ${who ?? ""}`} onMouseLeave={() => setPeek(null)}>
      {!bare && `等${who ? name(who) : "对方"}${choice.waitText ?? "选择"}`}
      {source && <ChoiceSourceTag source={source} cards={cards} peeked={peek?.def} onPeek={setPeek} />}
      {bigCard}
    </div>
  );
}

/** 牌面选项的大图从待选区上沿往上放，不盖住上面那句问话。 */
function clearOfAsk(card: HTMLElement): DOMRect {
  const { left, width, top, bottom } = card.getBoundingClientRect();
  const from = Math.min(top, card.closest(".choice-panel")!.getBoundingClientRect().top);
  return new DOMRect(left, from, width, bottom - from);
}

/** 待选来源的小牌：写来源名；来源是牌时指着放大牌面。 */
function ChoiceSourceTag({ source, cards, peeked, onPeek }: { source: ChoiceSource; cards: CardDef[]; peeked?: CardDef; onPeek: (p: { def: CardDef; rect: DOMRect } | null) => void }) {
  const def = source.kind === "card" ? cards.find((c) => c.id === source.id) : undefined;
  const show = def && ((e: React.MouseEvent<HTMLElement>) => onPeek({ def, rect: e.currentTarget.getBoundingClientRect() }));
  return (
    <span
      className={def ? "choice-source card" : "choice-source"}
      onMouseEnter={show}
      onMouseMove={peeked === def ? undefined : show}
      onMouseLeave={def ? () => onPeek(null) : undefined}
    >
      {sourceName(source)}
    </span>
  );
}

/** 手动修正的理由：地图底部一条，写一句话记进日志。Esc 或“取消”放弃这次修正。 */
function ReasonAsk({ label, onSubmit, onCancel }: { label: string; onSubmit: (reason: string) => void; onCancel: () => void }) {
  const [text, setText] = useState("");
  // 接着点加减时焦点在按钮上，这一笔改了就把光标放回来，直接写理由。
  const input = useRef<HTMLInputElement>(null);
  useEffect(() => input.current?.focus(), [label]);
  return (
    <form
      className="reason-ask"
      onSubmit={(e) => {
        e.preventDefault();
        if (text.trim()) onSubmit(text.trim());
      }}
    >
      <span>{label}</span>
      <input ref={input} maxLength={60} placeholder="理由，会记进日志" value={text} onChange={(e) => setText(e.target.value)} />
      <button type="submit" className="primary" disabled={!text.trim()}>
        确定
      </button>
      <button type="button" className="ghost" onClick={onCancel}>
        取消
      </button>
    </form>
  );
}

/**
 * 状态阶段和剧本部署窗口里指挥官方的主动效果（#829）：这时服务器只列同伴部署这类效果（比如重新部署座位同伴），
 * 摆进部署、增援那一行，状态条上的通用效果按钮不再重复。效果的落点照常走地图上的待选，选完回到这一行接着部署。
 */
function deployRowEffects(view: TableView) {
  if (view.you !== "p1" || view.story?.result || !(inStatusPhase(view) || storyDeployWindow(view))) return [];
  return (view.action?.available ?? []).filter((o) => o.type === "effect.activate");
}

/** 还能点、点了白花的恢复能力，服务器在说明末尾带这一句（#1603）。只在悬停里写，手机上看不到，提到按钮上来。 */
const NOTHING = "现在没有可恢复的";
const gainsNothing = (o: ActionOption) => o.enabled && Boolean(o.description?.endsWith(NOTHING));

/** 能力按钮悬停看的：名字常是整段能力原文，样式里截成一行，这里给全；任务效果另有说明（#1203）；禁用时接上原因。 */
const effectTitle = (o: ActionOption) => [o.label, o.description, o.enabled ? null : o.reason].filter(Boolean).join("\n");

/**
 * 玩家自己触发的效果（卡牌的“使用此能力”这类）：服务器在 available 里给 effect.activate 项，id 就是效果编号。
 * 每项一个按钮，禁用时悬停写服务器原因；提交带新 requestId 和当前 seq。
 */
function EffectButtons({ view, run }: { view: TableView; run: Run }) {
  const effects = (view.action?.available ?? []).filter((o) => o.type === "effect.activate");
  if (view.you === null || effects.length === 0 || deployRowEffects(view).length > 0) return null;
  return (
    <span className="hud-effects">
      {effects.map((o) => (
        <WhyButton
          key={o.id}
          className="hud-end"
          on={o.enabled}
          reason={o.reason}
          title={effectTitle(o)}
          onClick={() => void run({ type: "effect.activate", effectId: o.id, requestId: newId(), seq: view.seq })}
        >
          <span>{o.label}</span>
          {o.cost && <small>{o.cost}</small>}
          {gainsNothing(o) && <small>{NOTHING}</small>}
        </WhyButton>
      ))}
    </span>
  );
}

/**
 * 效果运行时的提醒（action.notices）：按 id 去重，叠在地图左上角状态条下面，一条一行，能点掉（只在本机）。
 * 只提醒、不挡操作：没有遮罩，不抢焦点，按钮照常能点。
 */
function Notices({ view }: { view: TableView }) {
  const [dismissed, setDismissed] = useState<Set<string>>(() => new Set());
  const list = [...new Map((view.action?.notices ?? []).map((n) => [n.id, n])).values()].filter((n) => !dismissed.has(n.id));
  if (!list.length) return null;
  return (
    <ul className="notices" aria-live="polite">
      {list.map((n) => (
        <li key={n.id}>
          <span>{n.text}</span>
          <button className="ghost" title="知道了" onClick={() => setDismissed((s) => new Set(s).add(n.id))}>
            ×
          </button>
        </li>
      ))}
    </ul>
  );
}

/** 点一下变成确认问句，再点一次才执行；点了别处，或者桌面变了，就复原。 */
function ArmButton({ label, confirm, seq, onConfirm }: { label: string; confirm: string; seq: number; onConfirm: () => void }) {
  const { armed, press } = useArm(seq);
  return (
    <button className={armed ? "hud-end danger" : "hud-end"} onClick={() => press("go", onConfirm)}>
      {armed ? confirm : label}
    </button>
  );
}

type ActHint = { key: string; figureId: string; moment: Extract<HintMoment, "action" | "activationEnd"> };

/**
 * 激活里到点的状态提醒：当前棋子的剩余行动变少（结算了一个行动）时提醒流血这类；
 * 棋子的激活结束（换下一个或结束激活）时提醒虚弱这类。看前后两次桌面的变化推出来，
 * 只提醒身上有这个状态的棋子，不挡操作，点“知道了”或处理完就收起；状态没了也自动收起。
 */
function ActivationHints({ view, pkg, units, run }: { view: TableView; pkg: ContentPackage; units: Map<string, UnitDef>; run: Run }) {
  const act = view.activation ?? null;
  const prev = useRef(act);
  const [items, setItems] = useState<ActHint[]>([]);
  useEffect(() => {
    const before = prev.current;
    prev.current = act;
    if (!before?.figureId) return;
    const f = view.figures.find((x) => x.id === before.figureId);
    const add: ActHint[] = [];
    if (act && act.groupId === before.groupId && act.figureId === before.figureId && act.actionsLeft < before.actionsLeft) add.push({ key: `a:${view.seq}`, figureId: before.figureId, moment: "action" });
    if (!act || act.figureId !== before.figureId) add.push({ key: `e:${view.seq}`, figureId: before.figureId, moment: "activationEnd" });
    const due = add.filter((h) => hintsFor(f, h.moment, pkg).length > 0);
    if (due.length) setItems((list) => [...list, ...due].slice(-4));
    // 只在激活的这几个值变化时比较；桌面别的变化不算到点。
  }, [act?.groupId, act?.figureId, act?.actionsLeft]);
  if (view.you === null) return null;
  const drop = (key: string) => setItems((list) => list.filter((x) => x.key !== key));
  const rows = items.flatMap((it) => {
    const f = view.figures.find((x) => x.id === it.figureId);
    return f ? hintsFor(f, it.moment, pkg).map((h) => ({ it, f, h })) : [];
  });
  return rows.map(({ it, f, h }) => (
    <div key={`${it.key}:${h.condition.id}`} className="hud-hint">
      <span>
        <i className="cond-dot" style={{ background: h.condition.color }} />
        <b>{zhName(h.condition)}</b>（{sayFigure(f, units, view)}）：{h.text}
      </span>
      {it.moment === "action" ? (
        <button className="hud-end" title="承受 1 点疲劳，超出耐力的部分变成伤害" onClick={() => void run({ type: "figure.strain", figureId: f.id, amount: 1, mode: "suffer" }).then((ok) => ok && drop(it.key))}>
          受 1 点疲劳
        </button>
      ) : (
        <button className="hud-end" onClick={() => void run({ type: "figure.adjust", figureId: f.id, conditionsRemove: [h.condition.id] }).then((ok) => ok && drop(it.key))}>
          弃置
        </button>
      )}
      <button className="hud-end" onClick={() => drop(it.key)}>
        知道了
      </button>
    </div>
  ));
}

/**
 * 伤害到了生命上限：服务器发 pendingDefeat，这里写清确认后会怎样（英雄负伤翻面、负伤英雄退出、其他棋子移出地图），
 * 坐下的任一方都能确认。“先不”只在本机收起，伤害或棋子变了会再出来；把伤害改回上限以下，服务器会撤掉提示。
 */
function DefeatAsk({ view, units, run }: { view: TableView; units: Map<string, UnitDef>; run: Run }) {
  const [later, setLater] = useState<string | null>(null);
  const pending = view.pendingDefeat?.figureId ?? null;
  // “先不”只管这一次待确认：服务器撤掉提示（伤害改回上限以下、撤销、确认了）就忘掉，
  // 下一次满伤哪怕同一枚、同样的伤害也重新问（审计 TAU-104）。
  useEffect(() => {
    if (!pending) setLater(null);
  }, [pending]);
  const f = pending ? view.figures.find((x) => x.id === pending) : undefined;
  if (!f || view.you === null) return null;
  // 负伤前后是两种确认（负伤翻面、退出任务），收起也分开记。
  const key = `${f.id}:${f.damage}:${f.flags.wounded ? "wounded" : ""}`;
  if (later === key) return null;
  const hero = Boolean(view.groups.find((g) => g.id === f.groupId)?.heroId);
  const acting = view.activation?.figureId === f.id;
  const [what, detail, label] =
    hero && !f.flags.wounded
      ? ["负伤", `清掉伤害，翻到负伤面${acting ? "，这次激活随即结束" : ""}`, "确认负伤"]
      : hero
        ? ["退出任务", "离开地图，个人牌保留但停用", "确认退出"]
        : ["被击败", "移出地图", "确认击败"];
  return (
    <div className={`hud-defeat ${f.owner}`}>
      <span>
        <b>{sayFigure(f, units, view)}</b> 生命归零，{what}：{detail}
      </span>
      <button className="primary hud-end" onClick={() => void run({ type: "figure.defeatConfirm", figureId: f.id })}>
        {label}
      </button>
      <button className="hud-end" title="先收起，改完伤害或撤销后再说" onClick={() => setLater(key)}>
        先不
      </button>
    </div>
  );
}

/** 战役英雄（有耐力的英雄方棋子）才能支付、恢复疲劳和休息；服务器同样按这个判断。 */
const campaignHero = (view: TableView, f: Figure, unit: UnitDef | undefined) => view.mode === "campaign" && f.owner === "p2" && unit?.strain != null;

type ActingProps = {
  view: TableView;
  pkg: ContentPackage;
  units: Map<string, UnitDef>;
  run: Run;
  onMove: (f: Figure) => void;
  onMovePeek: (f: Figure | null) => void;
  onAttack: (f: Figure) => void;
  onInteract: (f: Figure) => void;
  doorPick: "place" | "open" | null;
  onDoor: (mode: "place" | "open") => void;
  /** 组里还没动的都不动了。 */
  onRest: (seq: number) => void;
  /** 能完成目标的那件事：单独一个键，排在最前。 */
  deed: Deed | null;
  onDeed: () => void;
};

/** 这次激活走到哪、有哪些按钮：旧状态条和指挥舱的底座都照它摆，只差样子。 */
function activationParts({ view, units, run, onMove, onAttack, onInteract }: ActingProps) {
  const act = view.activation!;
  // 替换激活（#199）：标记记在原组上，行动的是替代组；状态条写替代组，后面注明代谁。
  const group = view.groups.find((g) => g.id === (act.actingGroupId ?? act.groupId));
  const unit = group && units.get(group.unitDefId);
  const standIn = act.actingGroupId ? view.groups.find((g) => g.id === act.groupId) : undefined;
  const standInName = standIn && `代${units.get(standIn.unitDefId) ? zhName(units.get(standIn.unitDefId)!) : standIn.label}`;
  // 名字后面的补充（代谁、第几个）合在一对括号里。
  const paren = (parts: (string | false | undefined | null)[]) => {
    const text = parts.filter(Boolean).join("，");
    return text && `（${text}）`;
  };
  const mine = view.you === act.seat;
  const setActions = (n: number) => void run({ type: "activation.setActions", actionsLeft: n });
  // 按棋子记行动：写出正在行动的是组里第几个；组里还有没行动的就给“其余留守”。
  const byFigure = perFigure(act);
  const current = act.figureId ? view.figures.find((f) => f.id === act.figureId) : undefined;
  const nexts = nextFigures(view);
  const done = act.doneFigureIds?.length ?? 0;
  const total = done + (current ? 1 : 0) + nexts.length;
  // 同名组的组号和“第几个”并进同一对括号：“某单位 1（第 2 组，第 1/3 个）”。
  const groupBase = unit ? zhName(unit) : (group?.label ?? "?");
  const groupNo = group ? groupNumber(group) : "";
  // 剩余行动：有 action 时用服务器的 actionsLeft，旧服务器用激活里的。
  const actionsLeft = view.action?.actionsLeft ?? act.actionsLeft;
  const hero = Boolean(current && campaignHero(view, current, faceOf(units.get(current.unitDefId), current)));
  // 行动小圆点（#249）：先画这次的基础行动数（失去行动能力、任务限制时只有 1 个，不再多画一个空的），
  // 激活中追加的（已用 + 剩余 − 基础）接在后面、另一种样式。旧服务器没有 baseActions，按 2 个画。
  const base = view.action?.baseActions ?? 2;
  const pips = Math.max(base, (view.action?.baseActions !== undefined ? view.action.actionIndex : 0) + actionsLeft, actionsLeft);
  // 每类行动在前端怎么做。“花费移动点”不是按钮：可落格直接标在地图上，点格子或拖棋子走过去。
  // 能解除的状态（#249）：只照服务器 available 里的 figure.conditionDiscard，targetIds 是当前棋子身上能解除的状态，
  // 没有可解除的状态时服务器不给这一项。每个状态一个按钮，禁用时悬停写服务器的原因。
  const discardOption = view.action?.available.find((o) => o.type === "figure.conditionDiscard");
  const discardIds = discardOption?.targetIds ?? [];
  const discardEnabled = discardOption?.enabled ?? false;
  const discardReason = discardOption?.reason ?? null;
  const handlers: Record<string, () => void> = {
    move: () => current && onMove(current),
    "action.strainMove": () => void run({ type: "action.strainMove" }),
    attack: () => current && onAttack(current),
    interact: () => current && onInteract(current),
    rest: () => current && void run({ type: "figure.rest", figureId: current.id }),
    // 组里只剩一枚没动时不用再挑，接着就是它。
    endActivation: () => void run(endInto(view, current && nexts.length === 1 ? nexts[0] : undefined)),
  };
  const titles: Record<string, string> = {
    move: "花 1 个行动拿到移动点，再点地图上标出的格子走过去",
    "action.strainMove": "英雄受 1 点疲劳，多 1 点移动（一次激活最多两次）",
    attack: "再到地图上点要攻击的目标",
    interact: "再到地图上点要互动的门、标记物或棋子，或者在提示条里点它的名字",
    rest: "花 1 个行动休息：按耐力恢复疲劳，多出来的治伤",
    // 组内逐枚激活：结束的只是这一枚，组里还有没激活的就接着选下一枚。
    endActivation: nexts.length > 0 ? `这一枚到此为止（剩下的行动和移动点作废），${nexts.length > 1 ? "再选组里下一枚" : `接着是 ${sayFigure(nexts[0], units, view)}`}` : "这一组激活完，轮到下一组",
  };
  // 有 action：按服务器给的 available 摆按钮，禁用的灰着、悬停看原因。休息只有战役英雄才有（#249），照给的摆；
  // 疲劳换点服务器对谁都给（非英雄是禁用的），只对英雄摆。旧服务器按剩余行动推算。
  const sole = soleInteraction(option(view, "interact"));
  const buttons: { type: string; label: string; enabled: boolean; title: string; note?: string | null }[] = view.action
    ? view.action.available
        .filter((o) => handlers[o.type] && (o.type !== "action.strainMove" || hero))
        .map((o) => ({ type: o.type, label: o.label, enabled: o.enabled, title: o.enabled ? titles[o.type] : (shortText(o) ?? o.reason ?? ""), note: o.type === "interact" ? sole : null }))
    : [
        ...(current && actionsLeft > 0
          ? [
              { type: "move", label: "移动", enabled: true, title: titles.move },
              { type: "attack", label: "攻击", enabled: true, title: titles.attack },
              ...(hero ? [{ type: "rest", label: "休息", enabled: true, title: titles.rest }] : []),
            ]
          : []),
        { type: "endActivation", label: "结束激活", enabled: true, title: titles.endActivation },
      ];
  // 只有正在行动的一方摆按钮；对方的选项全是禁用的，摆出来只是噪音。
  const showButtons = mine && buttons.some((b) => b.enabled);
  // 英雄放门、开门（#768）：服务器只在激活中的英雄这时能用才发，不占行动，放和开每次激活合计一次。
  const placement = mine && !view.action?.choice ? view.story?.doorPlacement : null;
  const strain = placement?.strainCost ? `（${placement.strainCost} 疲劳）` : "";
  const ending = buttons.find((b) => b.type === "endActivation");
  // 一组好几枚时写清结束的是哪一枚。
  const endLabel = current && total > 1 && figureNo(current) ? `结束 ${figureNo(current)} 号` : null;
  // 行动用完后灰着的移动、攻击、休息都只是因为没行动了，不再摆，留下还能用的（疲劳换移动点、免费能力）和“结束激活”。
  const actions = buttons.filter((b) => b.type !== "endActivation" && (b.enabled || actionsLeft > 0));
  // 有移动点却走不了（攻击后不能再动的单位、被推停了）：地图上没有可走的格子，把服务器给的原因写在点数后面。
  const move = mine && !view.action?.choice ? option(view, "figure.move") : undefined;
  const stuck = move && !move.enabled && move.reason ? `，${move.reason}` : "";
  // 付过的移动点还走得动：原地转向也算。靠补疲劳才到得了的不在这一项里。
  const walkable = Boolean(move?.enabled && (move.cellOptions?.length || move.rotationOptions?.length));
  return { act, groupBase, groupNo, standInName, paren, mine, setActions, byFigure, current, nexts, done, total, actionsLeft, hero, base, pips, discardIds, discardEnabled, discardReason, handlers, buttons, showButtons, placement, strain, ending, endLabel, actions, stuck, walkable };
}

/** 组里剩下的都不动了。先点一下看清几枚不动、作废多少，再点才算；桌面一变（外面按 seq 给 key）、去点了别处、交上去没成都重来。plain 是旧状态条上的小按钮。 */
function RestKey({ view, n, plain, onRest }: { view: TableView; n: number; plain?: boolean; onRest: (seq: number) => void }) {
  const [armed, setArmed] = useState(false);
  const box = useDismiss<HTMLButtonElement>(armed, () => setArmed(false));
  const lose = unspent(view);
  const go = () => {
    setArmed(!armed);
    if (armed) onRest(view.seq);
  };
  const ask = n > 1 ? `${n} 枚都不动？` : "剩下的不动？";
  if (plain)
    return (
      <button ref={box} className={armed ? "danger hud-end" : "hud-end"} onClick={go}>
        {armed ? (lose ? `放弃 ${lose}，${ask}` : ask) : "其余留守"}
      </button>
    );
  return <DeskKey ref={box} kind="stay" look={armed ? "sure" : ""} label={armed ? ask : "其余留守"} note={armed && lose && `放弃 ${lose}`} on onClick={go} />;
}

/**
 * 正在激活的一组：名字、剩几个行动，两个行动点（实心是还能用的）。激活的一方点实心用掉一个、点空心退回一个，
 * 做完点“结束激活”用掉这一组的一个标记。对方只看。
 */
function ActivationStatus(p: ActingProps) {
  const { view, pkg, units, run, onMovePeek, doorPick, onDoor, onRest, deed, onDeed } = p;
  const { act, groupBase, groupNo, standInName, paren, mine, setActions, byFigure, current, nexts, done, total, actionsLeft, base, pips, discardIds, discardEnabled, discardReason, handlers, showButtons, placement, strain, ending, endLabel, actions, stuck } = activationParts(p);
  // 组内逐枚激活（#161）：一枚结束后停在这里等本方选下一枚，组里每枚都激活完才算这组用完。
  // 服务器这时只给 activation.figure（候选是还没激活的棋子），不给结束激活；旧服务器照旧可以直接结束。
  if (byFigure && !current)
    return (
      <span className={`hud-active ${act.seat}`}>
        {groupBase}
        {paren([groupNo, standInName, done > 0 && `${done}/${total} 已激活`])}
        {nexts.length > 0 && "，选下一枚"}
        {mine &&
          nexts.map((f) => (
            <button key={f.id} className="hud-pick" onClick={() => void run({ type: "activation.figure", figureId: f.id })}>
              {sayFigure(f, units, view)}
            </button>
          ))}
        {mine && view.action && nexts.length > 0 && <RestKey key={view.seq} view={view} n={nexts.length} plain onRest={onRest} />}
        {mine && (!view.action || nexts.length === 0) && (
          <button className={nexts.length ? "hud-end" : "primary hud-end"} title="用掉这一组的一个激活标记，轮到下一组" onClick={() => void run({ type: "activation.end" })}>
            结束激活
          </button>
        )}
      </span>
    );
  return (
    <span className={`hud-active ${act.seat}`}>
      {current ? figureName(current, units, false) : groupBase}
      {paren([current ? groupNumber(current) : groupNo, standInName, current && total > 1 && `第 ${done + 1}/${total} 个`])}
      {current?.flags.incapacitated && <span className="face-tag">失去行动能力</span>}
      {/* 行动用完但还没结束（#1166：还能付疲劳换移动点或还有免费能力时服务器不自动结束）：对方这边写明在等什么。 */}
      {!mine && current && actionsLeft === 0 && view.action ? (
        <span className="act-left">行动已用完，还没结束激活</span>
      ) : (
        <span className="act-left">剩 {actionsLeft} 行动</span>
      )}
      <span className="act-pips">
        {Array.from({ length: pips }, (_, i) => {
          const left = i < actionsLeft;
          const extra = i >= base;
          const look = `pip${left ? " on" : ""}${extra ? " extra" : ""}`;
          const note = extra ? "激活中追加的行动。" : "";
          // 只有自由桌面能点着改；其余的由规则扣，只展示。
          return mine && view.freeSetup ? (
            <button key={i} className={look} disabled={Boolean(view.action?.choice)} title={note + (left ? "用掉一个行动" : "退回一个行动")} onClick={() => setActions(left ? actionsLeft - 1 : actionsLeft + 1)} />
          ) : (
            <i key={i} className={look} title={note + (left ? "还能用的行动" : "用掉的行动")} />
          );
        })}
      </span>
      {/* 移动点和这次激活已用的疲劳换点（A 包）：有才显示。 */}
      {(view.action?.movementPoints ?? 0) > 0 && (
        <span className="act-left">
          移动 <b>{view.action!.movementPoints}</b> 点{stuck}
        </span>
      )}
      {(view.action?.strainMoveUses ?? 0) > 0 && <span className="act-left">疲劳换点 {view.action!.strainMoveUses}/2</span>}
      {/* 能点的动作收成一组：窄屏时整组换到下一行，不跟着名字和行动数挤出屏幕（界面检查第 7 条）。 */}
      <span className="hud-btns">
        {showButtons && deed && (
          <button className="hud-act primary" onClick={onDeed}>
            {deed.label}
            {deed.wins && <small>就能赢</small>}
          </button>
        )}
        {showButtons &&
          actions.map((b) => (
            <WhyButton key={b.type} className="hud-act" on={b.enabled} reason={b.enabled ? null : b.title} title={b.title} onClick={handlers[b.type]} onPeek={b.type === "move" && current ? (on) => onMovePeek(on ? current : null) : undefined}>
              {b.label}
              {b.note && <small>{b.note}</small>}
            </WhyButton>
          ))}
        {showButtons &&
          current &&
          discardIds.map((id) => {
            const c = pkg.conditions.find((x) => x.id === id);
            return (
              <WhyButton
                key={id}
                className="hud-end"
                on={discardEnabled}
                reason={discardReason}
                title={`花 1 个行动弃置${c ? zhName(c) : "这个状态"}`}
                onClick={() => void run({ type: "figure.conditionDiscard", figureId: current.id, conditionId: id })}
              >
                解除{c ? zhName(c) : id}
              </WhyButton>
            );
          })}
        {placement && placement.edgeIds.length > 0 && (
          <button
            className={doorPick === "place" ? "hud-end on" : "hud-end"}
            aria-pressed={doorPick === "place"}
            title={`在地图上标出的边放一扇锁着的门，占 ${placement.edgeCount} 条边；放门、开门每次激活只能用一次`}
            onClick={() => onDoor("place")}
          >
            放门{strain}
          </button>
        )}
        {placement && placement.doorIds.length > 0 && (
          <button
            className={doorPick === "open" ? "hud-end on" : "hud-end"}
            aria-pressed={doorPick === "open"}
            title="打开放置的门，门收回备用；放门、开门每次激活只能用一次"
            onClick={() => onDoor("open")}
          >
            开门{strain}
          </button>
        )}
        {mine && view.action && nexts.length > 0 && !view.action.choice && <RestKey key={view.seq} view={view} n={nexts.length} plain onRest={onRest} />}
        {showButtons && ending && (
          // 行动用完后它就是下一步（#1166 起英雄常要自己点），换成主按钮并放大。
          <button className={`hud-stop ${actionsLeft > 0 ? "hud-end" : "primary hud-end hud-next"}`} disabled={!ending.enabled} title={(view.action?.movementPoints ?? 0) > 0 && actionsLeft === 0 ? "还剩移动点也可以就此结束；走完移动点会自动结束" : ending.title} onClick={handlers.endActivation}>
            {endLabel ?? ending.label}
          </button>
        )}
      </span>
    </span>
  );
}

const DESK_KEYS = [
  ["move", "移动"],
  ["attack", "攻击"],
  ["interact", "互动"],
  ["rest", "休息"],
] as const;

/**
 * 底座右边：上排是行动小灯和按需出现的免费动作，下排四个大键固定不挪，结束隔在最右。
 * 不能点的变灰，点一下说原因；这枚棋子压根没有的（部署单位不能休息）留空。idle 是轮不到自己时的原因。
 * 行动用完、付过的移动点也走不动了，“结束”才亮成下一步；还走得动时亮的是灯旁那个余数和图上的格子。
 */
function DeskActs({ figure, idle, aim, ...p }: ActingProps & { figure: Figure | undefined; idle: string | null; /** 正在图上挑目标：哪个键按着、候选的按钮、怎么放下。 */ aim?: { key: "attack" | "interact"; picks: ReactNode; stop: () => void } }) {
  const { view, pkg, units, run, doorPick, onDoor, onRest, deed, onDeed } = p;
  const a = view.activation ? activationParts(p) : null;
  const face = figure && faceOf(units.get(figure.unitDefId), figure);
  const hero = Boolean(figure && campaignHero(view, figure, face));
  const live = Boolean(a?.mine && !view.action?.choice);
  const points = live ? (view.action?.movementPoints ?? 0) : 0;
  const notes = (type: (typeof DESK_KEYS)[number][0], on: boolean, sole?: string | null) => {
    const o = option(view, type);
    if (type === "move") return on && figure ? `速度 ${figure.speed ?? face?.speed}` : null;
    if (type === "attack") return on && o?.targetIds?.length ? `${o.targetIds.length} 个目标` : null;
    if (type === "interact") return on ? (sole ?? null) : live && o?.reasonKind === "range" ? "附近没有" : null;
    return on && figure?.strain ? `疲劳 −${figure.strain}` : null;
  };
  const strainMove = live ? a!.buttons.find((b) => b.type === "action.strainMove") : undefined;
  // 能互动的全是目标里的那几处，“互动”就不用再摆一个。
  const others = option(view, "interact");
  const keys = deed && live && aim?.key !== "interact" && ![...(others?.targetIds ?? []), ...(others?.targetRegions ?? []).map((r) => r.id)].some((id) => !deed.targets.some((t) => t.id === id)) ? DESK_KEYS.filter(([type]) => type !== "interact") : DESK_KEYS;
  const ending = live ? a!.ending : undefined;
  const used = live && a!.actionsLeft === 0;
  const more = live && a!.nexts.length > 0;
  // 站在撤离口上只差移动点：写在“用疲劳多走”旁边。行动用完、疲劳又补得够时该按的是它，不是“结束”。
  const short = live ? regionShort(option(view, "interact")) : null;
  const patch = Boolean(short && used && strainMove?.enabled && (view.action?.strainMoveRemaining ?? 0) >= short.missing);
  return (
    <>
      <div className="desk-top">
        {a && <DeskPips total={a.pips} left={a.actionsLeft} onSet={live && view.freeSetup ? a.setActions : undefined} />}
        {points > 0 && <DeskSteps left={points} on={a!.walkable} />}
        {points > 0 && a!.stuck && !aim && !short && <span className="desk-stuck">{a!.stuck.slice(1)}</span>}
        {aim && <span className="desk-free">{aim.picks}</span>}
        <span className={aim ? "desk-free off" : "desk-free"}>
          {short && (
            <span className="desk-short">
              <span>{short.label}：</span>
              <span>还差 {short.missing} 点移动</span>
            </span>
          )}
          {strainMove && (strainMove.enabled || a!.actionsLeft > 0) && (
            <WhyButton className={patch ? "go" : undefined} on={strainMove.enabled} reason={strainMove.enabled ? null : strainMove.title} title={strainMove.title} onClick={a!.handlers["action.strainMove"]}>
              用疲劳多走
              {strainMove.enabled && !short && view.action?.strainMoveRemaining !== undefined && <small>还能补 {view.action.strainMoveRemaining} 点</small>}
            </WhyButton>
          )}
          {live &&
            a!.current &&
            a!.discardIds.map((id) => {
              const c = pkg.conditions.find((x) => x.id === id);
              return (
                <WhyButton key={id} on={a!.discardEnabled} reason={a!.discardReason} title={`花 1 个行动弃置${c ? zhName(c) : "这个状态"}`} onClick={() => void run({ type: "figure.conditionDiscard", figureId: a!.current!.id, conditionId: id })}>
                  解除{c ? zhName(c) : id}
                </WhyButton>
              );
            })}
          {a?.placement && a.placement.edgeIds.length > 0 && (
            <button aria-pressed={doorPick === "place"} title={`在地图上标出的边放一扇锁着的门，占 ${a.placement.edgeCount} 条边；放门、开门每次激活只能用一次`} onClick={() => onDoor("place")}>
              放门{a.strain}
            </button>
          )}
          {a?.placement && a.placement.doorIds.length > 0 && (
            <button aria-pressed={doorPick === "open"} title="打开放置的门，门收回备用；放门、开门每次激活只能用一次" onClick={() => onDoor("open")}>
              开门{a.strain}
            </button>
          )}
          {live && <EffectButtons view={view} run={run} />}
        </span>
      </div>
      <div className="desk-keys" style={{ ["--n" as string]: keys.length }}>
        {deed && live && (
          <div className="desk-deed">
            <DeskKey kind="goal" look={deed.wins ? "win" : ""} label={deed.label} note={deed.targets.length > 1 ? `${deed.targets.length} 处` : deed.cost} on onClick={onDeed} />
          </div>
        )}
        {keys.map(([type, label]) => {
          const b = live ? a!.buttons.find((x) => x.type === type) : undefined;
          if (type === "rest" && !hero) return <span key={type} className="desk-key blank" />;
          if (aim?.key === type) return <DeskKey key={type} kind={type} look="held" label={b?.label ?? label} note={notes(type, true)} on onClick={aim.stop} />;
          return <DeskKey key={type} kind={type} label={type === "move" ? label : (b?.label ?? label)} note={notes(type, Boolean(b?.enabled), b?.note)} on={Boolean(b?.enabled)} reason={b ? b.title : idle} title={b?.title} onClick={b ? a!.handlers[type] : () => {}} />;
        })}
      </div>
      <div className="desk-fin">
        {aim && <DeskKey kind="cancel" look="end" label="取消" on onClick={aim.stop} />}
        {more && !aim && <RestKey key={view.seq} view={view} n={a!.nexts.length} onRest={onRest} />}
        {!aim && <DeskKey kind="end" look={used && !patch && !deed && !a!.walkable ? "ready" : ""} label={(live && a!.endLabel) || "结束"} title={ending?.title} on={Boolean(ending?.enabled)} reason={ending ? ending.title : idle} onClick={ending ? a!.handlers.endActivation : () => {}} />}
      </div>
    </>
  );
}

/**
 * 只有自己看得到的剧情（#1203，比如“1 号终端是蓝色”）：弹过就只能翻日志找，列在这里随时能看，也提醒这条对方不知道。
 * 指挥官方那边没有正文的只是流程步骤（“轮末蔓延一处火点”），结果双方在地图上都看得见，不列。每回合都来一次的同名事件只留最近一条。
 */
function secretEvents(view: TableView) {
  const mine = (view.story?.events ?? []).filter((e) => e.onlySeat && e.onlySeat === view.you && (e.text || e.onlySeat === "p2"));
  return [...new Map(mine.sort((a, b) => a.seq - b.seq).map((e) => [storyZh(e.title), e])).values()];
}

/** 顶栏点开的任务说明：战役任务列提前公开的事件（#705，按公开先后）和只有自己知道的剧情；遭遇战和其他房间显示场景说明。 */
function MissionPanel({ view, pkg }: { view: TableView; pkg: ContentPackage }) {
  if (view.story) {
    const revealed = [...(view.story.revealedEvents ?? [])].sort((a, b) => a.seq - b.seq);
    const secret = secretEvents(view);
    const events = (list: { id: string; title: StoryText; text?: StoryText | null }[]) => (
      <ul className="mission-events">
        {list.map((e) => (
          <li key={e.id}>
            <b>{storyZh(e.title)}</b>
            {e.text && <span>{storyZh(e.text)}</span>}
          </li>
        ))}
      </ul>
    );
    if (!revealed.length && !secret.length) return null;
    return (
      <section className="mission">
        {revealed.length > 0 && events(revealed)}
        {secret.length > 0 && (
          <>
            <h3>对方看不到</h3>
            {events(secret)}
          </>
        )}
      </section>
    );
  }
  const notes = pkg.scenarios.find((s) => s.id === view.scenarioId)?.notes?.trim();
  if (!notes) return null;
  return (
    <section className="mission">
      <h3>目标</h3>
      {notes.split(/\n+/).map((line, i) => (
        <p key={i}>{line}</p>
      ))}
    </section>
  );
}

// ---------- 座位面板：单位卡和手牌 ----------

function UnitArt({ unit, seat, size, peek }: { unit: Face | undefined; seat: Owner; size: "s" | "l"; peek?: PeekBind }) {
  return (
    <div className={`unit-art ${seat} ${size}`} {...peek?.(unit, seat)}>
      {unit?.image ? <img src={assetUrl(unit.image)} alt="" /> : <span>{unit ? zhName(unit).slice(0, 1) : "?"}</span>}
    </div>
  );
}

type PeekBind = ReturnType<typeof useUnitPeek>["bind"];

/**
 * 一方的桌面区：自己在下方（近侧），对手在上方（远侧），像面对面坐着打牌。
 * 一条横排：座位名和费用，部署组卡，场上和英雄的公开牌，手牌（对手的只见牌背和张数），牌库和弃牌堆。
 * 放不下时横着滚，鼠标滚轮也能横滚。加部署组的单位列表浮在这一条上方。
 */
function SeatPanel(p: {
  side: "near" | "far";
  view: TableView;
  pkg: ContentPackage;
  units: Map<string, UnitDef>;
  seat: Seat;
  selectedId: string | null;
  onSelect: (id: string | null) => void;
  run: Run;
  queryPlays?: TableActions["queryCommandPlays"];
  onAgenda?: (ownedCardId: string, action: AgendaAction) => void;
  /** 自己的待选里能选的部署组（选项编号是组实例编号），点组卡选。 */
  pickGroups?: Set<string>;
  onPickGroup?: (groupId: string) => void;
  /** 本方的“开局方案”开着没有：状态条上也有一个按钮能打开，所以由牌桌记。 */
  planning?: boolean;
  onPlanning?: (open: boolean) => void;
  adding?: boolean;
  onAdding?: (open: boolean) => void;
  purse: Purse | null;
  crates: ReturnType<typeof cratesOwed>;
  /** 翻看每一箱开出了什么。 */
  onCrates: () => void;
}) {
  const { view, pkg, seat } = p;
  const info = view.seats[seat];
  const groups = view.groups.filter((g) => g.owner === seat);
  // 已撤离（#217）：撤走的棋子不再留在组卡上（不能再拖上地图），列在这一方末尾的“已撤离”区；整组都撤走的组不再占组卡。
  const figureOf = (id: string) => view.figures.find((f) => f.id === id);
  const cards = groups.filter((g) => !g.figureIds.length || !g.figureIds.every((id) => figureOf(id)?.evacuated));
  const escaped = groups
    .map((g) => ({ g, figures: g.figureIds.map(figureOf).filter((f): f is Figure => Boolean(f?.evacuated)) }))
    .filter((e) => e.figures.length > 0);
  const mine = view.you === seat;
  // 本席的英雄各占一列，自己的牌平铺在状态下面；对方那边只摆状态，牌照旧收着放在右边。
  const slotted = view.mode === "campaign" && p.side === "near" ? cards.flatMap((g) => g.heroId ?? []) : [];
  const heroSide = view.mode === "campaign" && seat === "p2";
  const deck = view.zones.find((z) => z.owner === seat && z.kind === "deck");
  // 遭遇战的升级牌（#989）正面放在场上区，和部署组一起计入 40 点部署费，和服务器开局检查的口径一致。
  const cardDefs = useMemo(() => new Map(pkg.cards.map((c) => [c.id, c])), [pkg]);
  const armyCost = armyPoints(view, seat, p.units, cardDefs);
  const stage = rosterStage(view);
  const sealed = sealedArmy(view, seat);
  // 本方场上升级牌的组军名单（#1074）：手动加部署组时只列名单里的单位，几张取交集。
  const allowed =
    view.mode === "skirmish"
      ? armyList((view.zones.find((z) => z.id === `${seat}-play`)?.cards ?? []).filter((c) => c.faceUp && !c.disabled).map((c) => pkg.cards.find((d) => d.id === c.defId)))
      : null;
  const roster = rosterFor(pkg, seat, view.mode === "campaign").filter((u) => !allowed || allowed.has(u.id));
  // 任务规定这一方不能自己加的单位（#215）：留在列表里但按不动，悬停写原因；服务器只发自己座位的。
  const excluded = new Set(mine ? (view.story?.rosterExclusions ?? []) : []);
  const unitPeek = useUnitPeek(pkg);
  // 轮到选组（选部署的英雄、选先动的组）时，能选的那几张卡要在看得见的地方：放不下时横滚到第一张能选的。
  const cardsRef = useRef<HTMLUListElement | null>(null);
  const pickKey = cards.filter((g) => p.pickGroups?.has(g.id)).map((g) => g.id).join(",");
  useEffect(() => {
    const box = cardsRef.current;
    const first = pickKey ? box?.querySelector<HTMLElement>(".unit-card.pickable") : null;
    if (!box || !first) return;
    const last = [...box.querySelectorAll<HTMLElement>(".unit-card.pickable")].pop()!;
    const b = box.getBoundingClientRect();
    const l = first.getBoundingClientRect().left;
    const r = last.getBoundingClientRect().right;
    if (l >= b.left && r <= b.right) return;
    box.scrollLeft += l - b.left - 8;
  }, [pickKey]);
  // 部署卡放不下时横滚：被截断的那一边淡出，看得出后面还有卡。
  const [fadeRef, cardsMore] = useEdgeFade<HTMLUListElement>();
  const setCardsBox = useCallback(
    (el: HTMLUListElement | null) => {
      cardsRef.current = el;
      fadeRef(el);
    },
    [fadeRef],
  );
  return (
    <section className={`seat-area ${seat} ${p.side}`}>
      {unitPeek.layer}
      <div
        className={`seat-strip${view.mode === "campaign" ? " campaign" : ""}${slotted.length ? " slots" : ""}${view.mode === "campaign" && cards.some((g) => g.heroId) ? " heroes" : ""}`}
        onWheel={(e) => {
          // 竖着滚的滚轮也让这一条横着走；本来就在横滚（触控板）时不管。指在部署组或牌区、那段放不下时滚那段，否则滚整条。
          if (Math.abs(e.deltaY) <= Math.abs(e.deltaX)) return;
          const strip = e.currentTarget;
          const part = [...strip.querySelectorAll<HTMLElement>(":scope > .unit-cards, :scope > .card-zone")].find((c) => c.contains(e.target as Node));
          const el = part && part.scrollWidth > part.clientWidth ? part : strip;
          if (el.scrollWidth > el.clientWidth) el.scrollLeft += e.deltaY;
        }}
      >
        <div className="seat-head">
          <div className="seat-name">
            <span className={`seat-dot ${info.connected ? "on" : ""}`} title={info.connected ? "在线" : "不在线"} />
            <strong>{info.label}</strong>
            {/* 不在线时换掉昵称：座位条窄，再加一段会把名字挤成两行。 */}
            {info.playerId && !info.connected ? <span className="seat-away">不在线</span> : <span className="muted">{info.nickname ?? "空座"}</span>}
          </div>
          {/* 战役里没有组军点数，合计说明不了什么。 */}
          {view.mode === "skirmish" && armyCost > 0 && (
            <span className="army-cost" title="这一方部署组和升级牌的费用合计">
              共 {armyCost} 点
            </span>
          )}
          {heroSide && p.purse?.credits != null && (
            <span className="purse">
              信用点 <b>{p.purse.credits}</b>
            </span>
          )}
          {heroSide && p.crates && (
            <button className="purse crates" onClick={p.onCrates}>
              物资箱 <b>{p.crates.count}</b>
              {p.crates.credits != null && (
                <small>
                  任务结束 <b>+{p.crates.credits}</b>
                </small>
              )}
            </button>
          )}
          {stage && info.playerId && <span className={stage.ready.includes(seat) ? "seat-ready on" : "seat-ready"}>{stage.ready.includes(seat) ? "已准备" : "组军中"}</span>}
          {/* 有剧本的战役由服务器布置双方的组，自己加组只用来补救，收在状态条的“手动修正”里。 */}
          {mine && (view.mode === "campaign" ? freeObjects(view) : !stage || stage.editing) && (
            <div className="seat-actions">
              <button className="ghost" title="从单位列表里挑一组放进备战区" aria-pressed={p.adding} onClick={() => p.onAdding?.(!p.adding)} disabled={roster.length === 0 || Boolean(view.action?.choice)}>
                + 加部署组
              </button>
              {deck && view.mode !== "campaign" && (
                <button className="ghost" title="开局前挑好部署组和指令卡，一次摆上" onClick={() => p.onPlanning?.(true)}>
                  开局方案
                </button>
              )}
            </div>
          )}
          {view.mode !== "campaign" && !stage && <SeatTrackers view={view} pkg={p.pkg} seat={seat} run={p.run} />}
        </div>
        {cards.length > 0 && (
          <ul className="unit-cards edge-fade" ref={setCardsBox} data-more={cardsMore || undefined}>
            {cards.map((g) => {
              const slot = g.heroId && slotted.includes(g.heroId) ? g.heroId : null;
              const card = (
                <UnitCard
                  as={slot ? "div" : "li"}
                  group={g}
                  view={view}
                  pkg={pkg}
                  unit={p.units.get(g.unitDefId)}
                  mine={mine}
                  selectedId={p.selectedId}
                  onSelect={p.onSelect}
                  run={p.run}
                  peek={unitPeek.bind}
                  xp={g.heroId ? p.purse?.xp[g.heroId] : undefined}
                  onPick={p.pickGroups?.has(g.id) && p.onPickGroup ? () => p.onPickGroup!(g.id) : undefined}
                />
              );
              return (
                <Fragment key={g.id}>
                  {slot ? (
                    <li className="hero-slot">
                      <div>
                        {card}
                        <HeroCards view={view} pkg={pkg} seat={seat} heroId={slot} run={p.run} />
                      </div>
                    </li>
                  ) : (
                    card
                  )}
                  <AttachedCards view={view} pkg={pkg} group={g} run={p.run} />
                </Fragment>
              );
            })}
          </ul>
        )}
        {escaped.length > 0 && (
          <div className="escaped-area">
            <span className="escaped-head">已撤离</span>
            {escaped.map(({ g, figures }) => {
              const unit = p.units.get(g.unitDefId);
              const whole = figures.length === g.figureIds.length;
              const rounds = [...new Set(figures.flatMap((f) => (f.evacuatedRound ? [f.evacuatedRound] : [])))];
              return (
                <span key={g.id} className={`escaped-item ${g.owner}`}>
                  {groupName(g, unit)}
                  {/* 只撤走了组里几枚时写编号，整组撤走时写枚数。 */}
                  {whole ? figures.length > 1 && ` ×${figures.length}` : ` ${figures.map((f) => figureNo(f)).join("、")}`}
                  {rounds.length > 0 && <small>第 {rounds.join("、")} 轮</small>}
                </span>
              );
            })}
          </div>
        )}
        {sealed ? (
          <div className="sealed-army" role="img" aria-label="扣着的阵容" title={stage?.opened ? undefined : "双方都确认后一起公开"}>
            <IconLock size={18} />
          </div>
        ) : (
          <CardArea view={view} pkg={pkg} seat={seat} run={p.run} queryPlays={p.queryPlays} onAgenda={p.onAgenda} slotted={slotted} />
        )}
      </div>
      {mine && p.adding && (!stage || stage.editing) && (
        <div className="roster">
          {roster.map((u) => (
            <button
              key={u.id}
              className="roster-item"
              disabled={excluded.has(u.id)}
              title={excluded.has(u.id) ? `本任务的阵容不能加入 ${zhName(u)}` : undefined}
              onClick={() => {
                p.onAdding?.(false);
                void p.run({ type: "group.create", unitDefId: u.id, owner: seat });
              }}
            >
              <UnitArt unit={u} seat={seat} size="s" peek={unitPeek.bind} />
              <span title={origName(u)}>{zhName(u)}</span>
              <span className="unit-cost">{u.cost}</span>
            </button>
          ))}
          <button className="ghost" onClick={() => p.onAdding?.(false)}>
            收起
          </button>
        </div>
      )}
      {p.planning && mine && deck && (
        <PlanBuilder
          pkg={pkg}
          seat={seat}
          deck={deck}
          play={view.zones.find((z) => z.owner === seat && z.kind === "play") ?? null}
          campaign={view.mode === "campaign"}
          replace={stage !== null}
          run={p.run}
          onClose={() => p.onPlanning?.(false)}
        />
      )}
    </section>
  );
}

function UnitCard(p: {
  group: Group;
  view: TableView;
  pkg: ContentPackage;
  unit: UnitDef | undefined;
  mine: boolean;
  selectedId: string | null;
  onSelect: (id: string | null) => void;
  run: Run;
  peek: PeekBind;
  /** 待选要自己选一个部署组、这组是选项之一时给（轮流部署 #1101、任务暗选 #1098）：点整张卡就选它。 */
  onPick?: () => void;
  /** 英雄没花掉的经验。 */
  xp?: number;
  /** 本席英雄的卡放在英雄那一列里，外面已经有 li。 */
  as: "li" | "div";
}) {
  const { group: g, unit, view, as: Box } = p;
  const tokens = tokensOf(g);
  const used = usedOf(g);
  // 同伴没有自己的激活：不画激活标记、不因“已激活”变暗，随哪个组行动写在名字旁边。
  const companion = noOwnActivation(g);
  const leads = g.sharedActivationWith?.flatMap((id) => p.pkg.units.find((u) => u.id === id) ?? []) ?? [];
  // 有待选时服务器只收选择和撤销：激活标记、拖上场、删组先不让点，选完恢复。组军期里确认了阵容也一样，取消准备再改。
  const roster = rosterStage(view);
  const paused = Boolean(view.action?.choice) || (roster !== null && !roster.editing);
  // 替换激活（#199）：原组和替代组都亮；逐枚行动的标记画在替代组的棋子上。
  const activating = view.activation?.groupId === g.id || view.activation?.actingGroupId === g.id;
  // 开始、结束激活都在状态条上（“现在”栏），组卡上不再放按钮。
  // 补偿后的生命上限按棋子发；一组的棋子上限相同，取第一个。
  const first = view.figures.find((f) => f.id === g.figureIds[0]);
  // 英雄一组只有一个棋子：负伤后卡上的数值换成负伤面，换了武器跟着换，退出后整张卡变暗。
  const face = figureFace(unit, first, view, p.pkg);
  // 全组阵亡的也一样：这一组现在激活不了，不能还亮着。
  const wiped = g.figureIds.length > 0 && g.figureIds.every((id) => view.figures.find((f) => f.id === id)?.defeated);
  const withdrawn = Boolean(first?.flags.withdrawn) || wiped;
  // 战役英雄：状态和武器直接写在卡上，名字就是选中他的按钮，不再另摆编号。
  const hero = view.mode === "campaign" && g.heroId && first && !first.evacuated ? first : null;
  // 按棋子记行动时：正在行动的、这次已行动完的、还没轮到的棋子各有标记。编号只管选中查看，换棋子行动在状态条和棋子详情里（会放弃余点，要确认）。
  const act = activating && perFigure(view.activation) ? view.activation! : null;
  const waiting = act ? new Set(nextFigures(view).map((f) => f.id)) : new Set<string>();
  // 名字折行时优先在“·”后面断（<wbr>，不往文字里塞零宽字符），不把名字最后一个字单独甩到第二行。
  const name = groupName(g, unit)
    .split("·")
    .map((part, i, all) => (i < all.length - 1 ? [part + "·", <wbr key={i} />] : part));
  // 还在备战区、能自己拖上场的棋子。
  const dragFrom = (f: Figure) => ({
    draggable: p.mine && !paused && !roster && f.x === null && !f.defeated && !f.awaitingReinforcement && !g.setAside,
    onDragStart: (e: DragEvent) => {
      e.dataTransfer.setData("text/x-figure", f.id);
      e.dataTransfer.effectAllowed = "move";
    },
  });
  // 删组按钮压在头像角上，平时只在真鼠标指着时给；触屏在棋子详情的手动修正里删，要点两下。
  // 组军时删组是常用的一步，撤销也收得回，按钮一直摆着，触屏也点得到。
  const [over, bindOver] = useReveal(false);
  return (
    <Box
      {...bindOver}
      className={`unit-card ${g.owner}${hero ? " hero" : ""}${hero && p.selectedId === hero.id ? " chosen" : ""}${g.activated && !withdrawn && !companion ? " activated" : ""}${activating ? " activating" : ""}${withdrawn ? " withdrawn" : ""}${p.onPick ? " pickable" : ""}`}
      // 选组时点卡上任何地方都是选这组，不再落到编号、激活标记这些按钮上。
      onClickCapture={
        p.onPick
          ? (e) => {
              e.stopPropagation();
              p.onPick!();
            }
          : undefined
      }
    >
      {/* 放大预览里的能力说明也按当前面（负伤后是负伤面的） */}
      <UnitArt unit={face} seat={g.owner} size="s" peek={p.peek} />
      <div
        className="unit-body"
        // 英雄卡上点哪儿都是选中他；自由桌面能点着改的激活标记除外。
        onClick={hero ? (e) => e.target instanceof Element && !e.target.closest(".activate") && p.onSelect(hero.id) : undefined}
      >
        <div className="unit-title">
          <strong title={origName(unit)}>
            {hero ? (
              <button className="unit-name" aria-pressed={p.selectedId === hero.id} {...dragFrom(hero)}>
                {name}
              </button>
            ) : (
              name
            )}
          </strong>
          {/* 一组一枚（英雄）时状态写在名字旁边；多枚的组看各枚的编号。 */}
          {g.figureIds.length === 1 &&
            stateTags(first, true).map((t) => (
              <span key={t.text} className="face-tag" title={t.title}>
                {t.text}
              </span>
            ))}
          {/* 盟友没有负伤面，倒下就退场：写出来，免得以为和英雄一样还能再起来。 */}
          {wiped && view.mode === "campaign" && g.owner === "p2" && !g.heroId && <span className="face-tag">已击败</span>}
          {/* 遭遇战留组（#1065）：开场没上场，门槛写在旁边附着的升级牌上，达到后服务器发待选整组部署。
              战役暂离（#1146）：剧本组在击败前被放在一旁，等剧情事件把它重新部署。 */}
          {g.setAside &&
            (view.mode === "campaign" ? (
              <span className="face-tag" title="击败前被放在一旁，等剧情重新部署">
                暂离
              </span>
            ) : (
              <span className="face-tag" title="开场留在场外的部署组：附属牌的门槛到了，或任务让它进场时，再整组部署">
                留组
              </span>
            ))}
          {leads.length > 0 && (
            <span className="face-tag owner" title={`和${leads.map(zhName).join("、")}一起激活，在那一组激活时换它行动`}>
              随组
            </span>
          )}
          {/* 剧本挂在这组身上的任务标记（#228），只数本席看得见的。 */}
          {g.attachedTokenCount ? (
            <span className="attached-tokens" title={`身上挂着 ${g.attachedTokenCount} 枚任务标记`}>
              <i />
              {g.attachedTokenCount}
            </span>
          ) : null}
          {unit && unit.cost > 0 && (
            <span className="unit-cost" title="部署费用">
              {unit.cost} 点
            </span>
          )}
          {/* 激活标记：实心是还没用的，空心是用过的。只有自由桌面能点着改；其余的由规则记，记错了在棋子详情的“手动修正”里改。 */}
          {!companion && !roster && <span className="act-dots" title={`激活标记：已用 ${used} / 共 ${tokens}${hero && tokens > 1 ? "。每回合英雄先各激活一次，再轮第二次" : ""}`}>
            {Array.from({ length: tokens }, (_, i) => {
              const spent = i >= tokens - used;
              const look = spent ? "activate spent" : "activate";
              return p.mine && view.freeSetup ? (
                <button
                  key={i}
                  className={look}
                  title={spent ? "已激活（点一下恢复）" : "未激活（激活完点一下标记）"}
                  disabled={paused}
                  onClick={() => void p.run({ type: "group.setActivated", groupId: g.id, activated: !spent })}
                />
              ) : (
                <i key={i} className={look} />
              );
            })}
            {tokens > 1 && (hero ? used < tokens && <small>第 {used + 1}/{tokens} 次</small> : <small>{used}/{tokens}</small>)}
          </span>}
        </div>
        <GroupMarks group={g} />
        {hero && face ? <HeroVitals figure={hero} face={face} pkg={p.pkg} xp={p.xp} /> : face && <UnitStats unit={face} pkg={p.pkg} hp={first && maxHealth(first, face)} />}
        {!hero && <div className="chips">
          {g.figureIds.map((id) => {
            const f = p.view.figures.find((x) => x.id === id);
            if (!f || f.evacuated) return null;
            const max = maxHealth(f, unit);
            const ratio = max > 0 ? Math.max(0, max - f.damage) / max : 1;
            const cls = [
              "chip",
              f.defeated && "defeated",
              // 等增援、留组和暂离的都不能自己拖上场，和备战区里能拖的分开：淡下去。
              f.x === null && !f.defeated && (f.awaitingReinforcement || g.setAside ? "awaiting" : "reserve"),
              f.flags.wounded && "wounded",
              f.flags.withdrawn && "withdrawn",
              f.flags.incapacitated && "incapacitated",
              p.selectedId === id && "selected",
              act?.figureId === id && "acting",
              act?.doneFigureIds?.includes(id) && "acted",
              p.mine && waiting.has(id) && "waiting",
            ]
              .filter(Boolean)
              .join(" ");
            return (
              <button
                key={id}
                className={cls}
                onClick={() => p.onSelect(id)}
                title={[
                  `${figureNo(f)} 号`,
                  act?.figureId === id && "正在行动",
                  act?.doneFigureIds?.includes(id) && "这次已行动",
                  unit && !f.defeated && `生命 ${Math.max(0, max - f.damage)}/${max}`,
                  f.flags.incapacitated && "失去行动能力",
                  f.flags.withdrawn ? "已退出任务" : f.defeated ? "已击败" : f.x === null && (f.awaitingReinforcement ? "等增援" : g.setAside ? (view.mode === "campaign" ? "暂离，等剧情重新部署" : "留组，等延迟部署") : !roster && "在备战区，拖到地图上部署"),
                ]
                  .filter(Boolean)
                  .join(" · ")}
                {...dragFrom(f)}
              >
                {figureNo(f)}
                {!f.defeated && (
                  <i className="chip-hp">
                    <b style={{ width: `${ratio * 100}%` }} />
                  </i>
                )}
              </button>
            );
          })}
          {g.figureIds.length === 1 && first && unit && !first.defeated && !first.evacuated && (() => {
            const max = maxHealth(first, unit);
            const left = Math.max(0, max - first.damage);
            return max > 0 ? <span className={left * 3 <= max ? "hp-left low" : "hp-left"}>{left}/{max}</span> : null;
          })()}
        </div>}
      </div>
      {hero && face && <HeroWeapons face={face} pkg={p.pkg} />}
      {!hero && face && view.mode === "campaign" && <UnitBasics face={face} pkg={p.pkg} />}
      {/* 战役里双方的组由剧本布置，指着英雄头像不该冒出“删掉”；只有能随手摆东西的房间才给。 */}
      {p.mine && !paused && (view.mode === "campaign" ? over && freeObjects(view) : over || roster) && (
        <button className="remove-group" title="删掉这个部署组（棋子一起拿走）" onClick={() => void p.run({ type: "group.remove", groupId: g.id })}>
          ×
        </button>
      )}
    </Box>
  );
}

/**
 * 部署组身上的标记，名字直接写出来（遭遇战的“侦察组”这类，#1098；剧本的 #410 也一样）。
 * 任务暗放的标记（#1098）：放的一方看得到名字，虚线框表示对方看不到；对方只收到空对象，画成背面，几枚画几个。
 */
function GroupMarks({ group: g }: { group: Group }) {
  const secret = g.secretMarkers ?? [];
  if (!g.markers?.length && !secret.length) return null;
  return (
    <div className="group-marks">
      {g.markers?.map((m) => (
        <span key={m.id} className="group-mark">
          <i />
          {m.label}
          {m.count > 1 && <b>×{m.count}</b>}
        </span>
      ))}
      {secret.map((m, i) =>
        m.label ? (
          <span key={m.id ?? i} className="group-mark secret" title="暗放的标记，对方看不到是哪种">
            <i />
            {m.label}
          </span>
        ) : (
          <span key={i} className="group-mark back" title="对方暗放的标记">
            <i />
          </span>
        ),
      )}
    </div>
  );
}

// ---------- 选中棋子 ----------

/** 剧本房间里移除标记物要说明怎么没的，剧情条件靠它区分拿走、拆掉和打爆。 */
const REMOVE_REASONS = [
  ["claimed", "拿取"],
  ["disarmed", "拆除"],
  ["destroyed", "摧毁"],
  ["removed", "移除"],
] as const;

/** 棋子占的格子到某一格的距离（横竖斜都算一步）。 */
const reachOf = (f: Figure, x: number, y: number) =>
  Math.max(f.x! - x, 0, x - (f.x! + f.w - 1), f.y! - y, y - (f.y! + f.h - 1));

/**
 * 标记物详情：点地图上的标记物打开。剧本房间里能让自己的棋子和它互动，
 * 默认用最近选过的棋子，没有就用离得最近的。互动合不合规矩由玩家自己判断，平台只记下来给剧情条件用。
 * 翻面、移除、挪位置和改伤害都是手动修正：自由桌面直接点（挪位置是拖），其余收在“手动修正”里（见 freeObjects），
 * 除了改伤害都要写理由。
 */
function TokenInspector(p: {
  token: Token;
  view: TableView;
  units: Map<string, UnitDef>;
  def: TokenDef | undefined;
  story: boolean;
  /** 遭遇战计分用的控制标记（#949）：服务器不让手动翻面和拾取，这两个按钮不给；能翻面的走行动里的互动。 */
  scoring: boolean;
  lastFigure: string | null;
  seatName: (s: Seat) => string;
  onClose: () => void;
  run: Run;
  askReason: (label: string, op: Op) => void;
  /** 正在地图上给它挑新位置。 */
  moving: boolean;
  onMove: (name: string) => void;
}) {
  const { token, view, def } = p;
  // 地形、入格费、挡数格（#1091），和地图上的提示同一份说法。
  const rules = tokenRules(token, def, view.map, { units: p.units, trackers: view.trackers, seatName: p.seatName });
  // 启用补给的任务（桌上有公共补给牌堆）里，英雄方点通用补给箱：只能由在场的已登记英雄领取，领了就抽一张补给牌。
  const supplyDeck = view.zones.find((z) => z.id === SUPPLY_DECK);
  const crate = token.kind === "crate" && Boolean(supplyDeck) && view.you === "p2";
  // 任务标记（D 包）：能拾取、带着走；被带着时写出是谁带着。
  const objective = token.kind === "objective" && !p.scoring;
  const carrier = token.carrierFigureId ? view.figures.find((f) => f.id === token.carrierFigureId) : undefined;
  // 多格物件的附加格（#1078）：生命、伤害和摧毁都是整个物件的，读写主标记；互动、移动、翻面照旧用这一枚。
  // 按摧毁移除也落在主标记上，剧本据此清掉其余几格。
  const host = objectHost(view.tokens, token);
  // 自己激活中由正在行动的棋子去互动（服务器查距离、扣行动），两次激活之间照旧用手动的互动和领取补记。
  const use = tokenUse(view, [token.id, host.id], objective && !crate);
  const isHero = (f: Figure) => Boolean(view.groups.find((g) => g.id === f.groupId)?.heroId) && !f.flags.withdrawn;
  const mine = view.you
    ? view.figures
        .filter((f) => f.owner === view.you && f.x !== null && !f.defeated && (!crate || isHero(f)) && (!use.actor || f.id === use.actor))
        .sort((a, b) => reachOf(a, token.x, token.y) - reachOf(b, token.x, token.y))
    : [];
  const [picked, setPicked] = useState(p.lastFigure);
  const figureId = (mine.find((f) => f.id === picked) ?? mine[0])?.id ?? "";
  const noUse = crate && supplyDeck!.count === 0 ? "补给牌抽完了" : use.reason;
  const interact = () => {
    const op: Op = use.target
      ? { type: "interact", figureId, target: { kind: "token", id: use.target } }
      : { type: crate ? "token.claimSupply" : objective ? "token.pickup" : "token.interact", tokenId: token.id, figureId };
    void p.run(op).then((ok) => ok && crate && p.onClose());
  };
  // 组军期桌上的标记只能看。
  const hands = view.you !== null && !rosterStage(view);
  const back = isTokenBack(token);
  const look = tokenLook(token, def);
  // 标记在本场可以有自己的名字（服务器写在 label 里）；自己认得的暗面标记，label 只写“暗面标记”，用定义的名字。
  const name = def && back ? zhName(def) : tokenName(token, def);
  const free = freeObjects(view);
  // 行动不归服务器管的桌子和自由桌面：不用先让棋子行动，谁都能补记。
  const byHand = !view.action || free;
  const [manualOn, setManual] = useState(false);
  // 有待选时服务器只收选择和撤销（choicePending），先收起，选完自动回来。
  const paused = Boolean(view.action?.choice);
  const manual = hands && (free || (manualOn && !paused));
  const flip = () => {
    const op: Op = { type: "token.flip", tokenId: token.id };
    if (free) void p.run(op);
    else p.askReason(`把 ${name} 翻到${token.faceUp ? "背面" : "正面"}`, op);
  };
  const remove = (reason?: string, text = "移除") => {
    const op: Op = { type: "token.remove", tokenId: reason === "destroyed" ? host.id : token.id, ...(reason ? { reason } : {}) };
    if (free) void p.run(op).then((ok) => ok && p.onClose());
    else p.askReason(`${text} ${name}`, op);
  };
  // 攻击和效果打到生命值时服务器当场摧毁，只有手动改伤害改到生命值才要玩家自己点摧毁（第 12 节），
  // 这时把“摧毁”（普通房间是“移除”）标亮。设定了打满后留在原地的（#404）不用摧毁，不标亮。
  const broken = host.health != null && (host.damage ?? 0) >= host.health && !host.incapacitated;
  // 剧本房间按原因移除收在“移除”里：“拿取”是记一笔拿走、把标记移出地图，不是带在身上，和上面的互动挨着容易点错（审计 TAU-073）。
  const [removing, setRemoving] = useState(false);
  return (
    <section className="inspector token-inspector">
      <span className={look.dim ? "token-art back" : "token-art"} style={{ ["--tok" as string]: look.color }}>
        {look.image ? (
          <img src={assetUrl(look.image)} alt="" draggable={false} />
        ) : look.known && token.faceUp && tokenIconKind(def) ? (
          <svg viewBox="0 0 24 24" aria-hidden="true">
            <path className="token-icon" d={TOKEN_ICONS[tokenIconKind(def)!]} stroke={iconInk(look.color)} />
          </svg>
        ) : (
          <b>{look.known ? name.slice(0, 1) : "?"}</b>
        )}
      </span>
      <div className="inspector-body">
        <header>
          <strong title={def && name === zhName(def) ? origName(def) : undefined}>
            {back ? `${name}（背面）` : name}
            {/* 打满伤害后留在原地（#404），和棋子详情一样写在名字后面。 */}
            {host.incapacitated && <span className="face-tag">失去行动能力</span>}
            {/* 归属方（#1102）：任务里“本方的、对方的标记”按它算，写在名字后面，用那一方的颜色。 */}
            {token.owner && <span className={`face-tag owner ${token.owner}`}>{p.seatName(token.owner)}</span>}
          </strong>
          <button className="close" onClick={p.onClose} title="关闭">
            ×
          </button>
        </header>
        {rules.length > 0 && <p className="token-rules">{rules.join("；")}</p>}
        {hands && host.health != null && (
          <ObjectDamage
            health={host.health}
            damage={host.damage ?? 0}
            onAdjust={manual ? (damage) => void p.run({ type: "object.adjust", target: { kind: "token", id: host.id }, damage }) : undefined}
          />
        )}
        {/* 身上的标记（#421）：和棋子一样只写名字和数量，增减由效果做。 */}
        {token.markers?.length ? (
          <div className="conditions">
            {token.markers.map((m) => (
              <span key={m.id} className="cond on marker">
                {markerText(m)}
              </span>
            ))}
          </div>
        ) : null}
        {carrier && (
          <div className="token-carrier">
            {sayFigure(carrier, p.units, p.view)} 带着
            {/* 按规则不能主动放下，定义里写明可以的（#481）才给按钮。 */}
            {carrier.owner === view.you && def?.allowVoluntaryDrop === true && (
              <button onClick={() => void p.run({ type: "token.drop", tokenId: token.id, figureId: carrier.id }).then((ok) => ok && p.onClose())}>放下</button>
            )}
          </div>
        )}
        {/* 遭遇战没有剧本，任务标记（含随机暗放、只知道能拾取的暗面标记，#1092）也在这里拾取。 */}
        {/* 自动结算的桌上，没有自己的棋子在行动就没有互动可做，整行不给（用户 12-31：增援时点了部署点，什么也没发生）。 */}
        {hands && (use.actor || byHand) && (p.story || crate || objective) && mine.length > 0 && !carrier && (
          <div className="token-interact">
            {mine.length > 1 && (
              <select value={figureId} onChange={(e) => setPicked(e.target.value)}>
                {mine.map((f) => {
                  const d = (f.id === view.action?.figureId ? view.action.targetDistances?.[token.id] : undefined) ?? reachOf(f, token.x, token.y);
                  return (
                    <option key={f.id} value={f.id}>
                      {sayFigure(f, p.units, p.view)}
                      {d > 1 ? `（${d} 格外）` : ""}
                    </option>
                  );
                })}
              </select>
            )}
            <WhyButton
              className={noUse ? undefined : "primary"}
              on={noUse === null}
              reason={noUse}
              title={noUse ?? (use.actor ? "用一个行动和它互动" : crate ? "拿走箱子，从补给牌堆顶抽一张给这位英雄" : objective ? "拾取后标记跟着这个棋子走" : undefined)}
              onClick={interact}
            >
              {crate ? "领取" : objective ? "拾取" : "互动"}
            </WhyButton>
          </div>
        )}
        {hands && (
          <div className="actions">
            {manual && !p.scoring && <button onClick={flip}>{token.faceUp ? "翻到背面" : "翻到正面"}</button>}
            {/* 被带着的跟着棋子走，服务器不收挪动。 */}
            {manual && !free && !carrier && (
              <button className={p.moving ? "on" : undefined} aria-pressed={p.moving} onClick={() => p.onMove(name)}>
                移动
              </button>
            )}
            {!manual ? null : p.story ? (
              <>
                <button className={removing ? "on" : broken ? "primary" : undefined} aria-expanded={removing || broken} onClick={() => setRemoving((v) => !v)}>
                  移除
                </button>
                {(removing || broken) &&
                  REMOVE_REASONS.map(([reason, cause]) => {
                    const text = reason === "removed" ? "直接移除" : `按${cause}移除`;
                    return (
                      <button
                        key={reason}
                        className={broken && reason === "destroyed" ? "primary" : undefined}
                        title={reason === "claimed" ? "记作被拿走，标记移出地图；要带着走用上面的互动" : undefined}
                        onClick={() => remove(reason, text)}
                      >
                        {text}
                      </button>
                    );
                  })}
              </>
            ) : (
              <button className={broken ? "primary" : undefined} onClick={() => remove()}>
                移除
              </button>
            )}
            {!free && (
              <button className={manual ? "manual-toggle on" : "manual-toggle"} aria-expanded={manual} disabled={paused} onClick={() => setManual((v) => !v)}>
                手动修正
              </button>
            )}
          </div>
        )}
      </div>
    </section>
  );
}

/** 标记物和门的伤害：和棋子一样，“−”是受 1 点伤害，“+”是恢复 1 点；没给 onAdjust 时只看。 */
function ObjectDamage({ health, damage, onAdjust }: { health: number; damage: number; onAdjust?: (damage: number) => void }) {
  return (
    <div className="hp-control">
      {onAdjust && (
        <button onClick={() => onAdjust(1)} title="受到 1 点伤害">
          −
        </button>
      )}
      <span title="剩余生命 / 生命上限">
        <small className="hp-name">生命</small>
        <b>{Math.max(0, health - damage)}</b>
        <small>/{health}</small>
      </span>
      {onAdjust && (
        <button onClick={() => onAdjust(-1)} disabled={damage === 0} title="恢复 1 点生命">
          +
        </button>
      )}
    </div>
  );
}

const toggleDoor = (door: DoorObject): Op =>
  door.grouped ? { type: "door.toggle", doorId: door.id } : { type: "door.toggle", edgeId: door.edgeIds[0] };

/**
 * 门的详情：开门、伤害、摧毁。锁着的门开不了，由任务规则（剧本）解锁。
 * 本方棋子正在行动时，开门是它的一次互动（花 1 个行动），能不能开看服务器给的互动目标（见 doorOpening）。
 * 手动开关、摧毁和改伤害：自由桌面直接点（关门收在“更多”里），其余收在“手动修正”里，除了改伤害都要写理由。
 * 攻击打到生命值时服务器当场摧毁，只有手动改伤害改到生命值才要玩家自己点摧毁，这时标亮；摧毁后门从地图上拿掉，算作打开过。
 */
function DoorInspector({
  door,
  actor,
  seatName,
  reclaim,
  onClose,
  free,
  paused,
  run,
  askReason,
}: {
  door: DoorObject;
  actor: DoorActor | null;
  seatName: (s: Seat) => string;
  /** 英雄放置的门，激活中的英雄这时能打开收回（#768）：要受的疲劳；不能时是 null。 */
  reclaim: number | null;
  onClose: () => void;
  /** 门能随手开关、摧毁的房间（freeObjects）。 */
  free: boolean;
  /** 有待选时服务器只收选择和撤销：手动修正先收起，开关门、摧毁都点不了。 */
  paused: boolean;
  run: Run;
  askReason: (label: string, op: Op) => void;
}) {
  const target = { kind: "door", id: door.id };
  // 打满后留在原地的门（#404）不标亮摧毁，开门照常是主按钮。
  const broken = door.health !== null && door.damage >= door.health && !door.incapacitated;
  const [more, setMore] = useState(false);
  const [manualOn, setManual] = useState(false);
  const manual = free || (manualOn && !paused);
  const opening = doorOpening(door, { actor, reclaim: reclaim !== null, free }, seatName);
  const { reason, who } = opening;
  // 服务器把这扇门列进了正在行动的棋子的互动目标，就以它为准：剧情检定的门锁着也能互动，结果由服务器按任务规则定（审计 TAU-074）。
  const check = Boolean(actor?.canOpen) && (opening.locked || door.shut);
  // 关着的门下面一句话：开不了就说为什么（单纯锁着的有锁标，不再重复），开得了只在限定了阵营时说谁能开。
  const note = door.open || opening.locked ? null : (reason ?? who);
  const open = () =>
    void run(
      opening.by === "reclaim" ? { type: "story.doorPlacement", doorId: door.id } : opening.by === "interact" ? { type: "interact", figureId: actor!.id, target } : toggleDoor(door),
    ).then((ok) => ok && opening.by === "reclaim" && onClose());
  const what = door.name ? ` ${door.name}` : "这扇门";
  /** 手动改这扇门：自由桌面直接发，其余先写理由。 */
  const fix = (verb: string, op: Op) => (free ? void run(op).then((ok) => ok && onClose()) : askReason(verb + what, op));
  return (
    <section className="inspector door-inspector">
      <div className="inspector-body">
        <header>
          <strong>
            {door.name ?? "门"}
            {door.incapacitated && <span className="face-tag">失去行动能力</span>}
          </strong>
          {door.shut && !door.open && (
            <span className="door-lock" title={opening.locked ? "已锁" : (who ?? "")}>
              <IconLock size={14} />
            </span>
          )}
          <button className="close" onClick={onClose} title="关闭">
            ×
          </button>
        </header>
        {door.health !== null && (
          <ObjectDamage health={door.health} damage={door.damage} onAdjust={manual ? (damage) => void run({ type: "object.adjust", target, damage }) : undefined} />
        )}
        {note && <p className="door-note">{note}</p>}
        <div className="actions">
          {/* 开门是常用操作：行动中是一次互动（要检定的门由服务器按任务规则定），自由桌面点了就开。 */}
          {!door.open && (
            <button
              className={broken ? undefined : "primary"}
              disabled={reason !== null || paused}
              title={
                reclaim !== null
                  ? "打开放置的门，门收回备用；放门、开门每次激活只能用一次"
                  : check
                    ? "花 1 个行动互动，能不能开按任务规则"
                    : actor?.canOpen
                      ? "花 1 个行动互动开门"
                      : (reason ?? "要检定的门先掷骰，通过了再开")
              }
              onClick={open}
            >
              {reclaim !== null ? `开门${reclaim ? `（${reclaim} 疲劳）` : ""}` : check ? "互动" : "开门"}
            </button>
          )}
          {!free && manual && !door.open && opening.force && <button onClick={() => fix("打开", toggleDoor(door))}>直接开门</button>}
          {manual && door.health !== null && !door.open && (
            <button className={broken ? "primary" : undefined} disabled={paused} onClick={() => fix("摧毁", { type: "door.destroy", target })}>
              摧毁
            </button>
          )}
          {free && door.open && (
            <button className={more ? "on" : ""} aria-expanded={more} onClick={() => setMore((v) => !v)}>
              更多
            </button>
          )}
          {door.open && (free ? more : manual) && (
            <button title="只在规则效果或任务要求关门时用；挡住的大型棋子按规则推开" disabled={paused} onClick={() => fix("关上", toggleDoor(door))}>
              关门
            </button>
          )}
          {!free && (
            <button className={manual ? "manual-toggle on" : "manual-toggle"} aria-expanded={manual} disabled={paused} onClick={() => setManual((v) => !v)}>
              手动修正
            </button>
          )}
        </div>
      </div>
    </section>
  );
}

/**
 * 棋子带着的任务标记（D 包）：标记跟着棋子走，地图上和棋子叠在一格。定义里写明能主动放下的，本方才有按钮：
 * 单格棋子直接放在脚下，大棋子由服务器问放在占的哪一格（待选，地图上有准星）。
 */
function Carrying({ figure, view, pkg, run }: { figure: Figure; view: TableView; pkg: ContentPackage; run: Run }) {
  const carried = view.tokens.filter((t) => t.carrierFigureId === figure.id);
  if (!carried.length) return null;
  const mine = view.you === figure.owner;
  return (
    <ul className="carrying">
      {carried.map((t) => {
        const def = t.defId ? pkg.tokens.find((d) => d.id === t.defId) : undefined;
        return (
          <li key={t.id}>
            <i className="tok-dot" style={{ ["--tok" as string]: t.color ?? def?.color ?? "#aaa" }} />
            带着<b>{tokenName(t, def)}</b>
            {mine && def?.allowVoluntaryDrop === true && (
              <button title="放在这个棋子脚下" onClick={() => void run({ type: "token.drop", tokenId: t.id, figureId: figure.id })}>
                放下
              </button>
            )}
          </li>
        );
      })}
    </ul>
  );
}

function Inspector(p: {
  figure: Figure;
  /** 指挥舱：只有它一枚叫这个名字的，后面不写编号。 */
  bare?: boolean;
  view: TableView;
  pkg: ContentPackage;
  unit: Face | undefined;
  reachOn: boolean;
  /** 正在行动、手里还没有移动点：也能先看花一个移动行动能走到哪。 */
  canMoveAhead?: boolean;
  measure: { to: string; result: Measure } | null;
  onReach: () => void;
  /** 在备战区、现在能放上地图时才有：点了再到地图上点格子（审计 TAU-029）；战役状态阶段是点整组的落点（#669）。 */
  onPlace?: () => void;
  placeOn?: boolean;
  /** 战役状态阶段手动修正里只摆这一枚（#669）：点格子后要写理由。 */
  onPlaceOne?: () => void;
  placeOneOn?: boolean;
  onClose: () => void;
  onAttack?: () => void;
  targeting: boolean;
  run: Run;
  askReason: (label: string, op: Op) => void;
}) {
  const { figure, unit, pkg, view } = p;
  const adjust = (patch: Record<string, unknown>) => void p.run({ type: "figure.adjust", figureId: figure.id, ...patch });
  // 手动修正里先放规则书上的状态（内容包给它们分了有害、有利）和已经挂着的；卡牌效果记账用的那几十个收起来。
  const common = (c: ContentPackage["conditions"][number]) => Boolean(c.category) || figure.conditions.includes(c.id);
  const classed = pkg.conditions.some((c) => c.category);
  const conditions = classed ? pkg.conditions.filter(common) : pkg.conditions;
  const moreConditions = classed ? pkg.conditions.filter((c) => !common(c)) : [];
  const conditionButton = (c: ContentPackage["conditions"][number]) => {
    const on = figure.conditions.includes(c.id);
    return (
      <button
        key={c.id}
        className={on ? "cond on" : "cond"}
        style={{ ["--c" as string]: c.color }}
        title={conditionTip(c, on)}
        onClick={() => adjust(on ? { conditionsRemove: [c.id] } : { conditionsAdd: [c.id] })}
      >
        {zhName(c)}
      </button>
    );
  };
  const max = maxHealth(figure, unit);
  // 阵亡后服务器把伤害清零（等着增援），这里写 0，不写满血。
  const hp = unit ? (figure.defeated ? 0 : Math.max(0, max - figure.damage)) : null;
  // 自己的棋子：可以从这里开始激活它这一组，也能改这一组的激活标记数（1～3，规则或卡牌给了额外激活时用）。
  const group = view.groups.find((g) => g.id === figure.groupId);
  // 组军期只看数值，不给激活、移动范围和手动修正。
  const roster = rosterStage(view) !== null;
  const own = !roster && view.you === figure.owner && hasActivations(view) && group;
  const ready = own && !view.activation && !inStatusPhase(view) && canActivate(view, group);
  // 能不能开始：有 action 时以服务器为准（见 startable），旧服务器按轮次推算。
  // 刚选了别的人、还没动过时也给：点了直接换成他。
  const canStart = Boolean(own && (ready || view.activation?.seat === view.you) && startable(view, group));
  // 本席还有别的组能开始（比如另一名英雄得先完成首次激活）时，这一组只灰着，不说“轮到对方”（审计 TAU-082）。
  const startOption = option(view, "activation.start");
  const startReason = startOption?.reason ?? (startOption?.enabled ? null : "轮到对方激活");
  // 自己这一组正在激活、这个棋子还没轮到：可以换它行动。
  const canSwitch = own && nextFigures(view).some((f) => f.id === figure.id);
  const acting = view.activation?.figureId === figure.id && view.you === figure.owner;
  // 自己另一组还在激活时点开这一组（#1166 起英雄行动用完也常要自己点结束）：这一组不能开始，给个去处，先结束正在行动的那一枚。
  // 同一组、随组激活的同伴不算，那些走上面的“换它行动”。
  const act = view.activation;
  const busy =
    own && act && act.seat === figure.owner && act.figureId && group.id !== act.groupId && group.id !== act.actingGroupId &&
    !act.companionFigureIds?.includes(figure.id) && canActivate(view, group)
      ? view.figures.find((f) => f.id === act.figureId)
      : undefined;
  const busyUnit = busy && pkg.units.find((u) => u.id === busy.unitDefId);
  const endOption = option(view, "endActivation");
  const tokens = group ? tokensOf(group) : 1;
  const setTokens = (n: number) => group && void p.run({ type: "group.setActivationTokens", groupId: group.id, tokens: n });
  const used = group ? usedOf(group) : 0;
  const setUsed = (activated: boolean) =>
    group && p.askReason(`${groupName(group, unit)}${activated ? "用掉" : "恢复"}一个激活标记`, { type: "group.setActivated", groupId: group.id, activated });
  const { armed, press } = useArm(view.seq);
  // 有耐力的是英雄：疲劳从 0 累积到耐力（术语照 ia 术语表），另能登记负伤、退出任务（剧本条件读这两个标记）。
  const endurance = maxStrain(figure, unit);
  const hero = campaignHero(view, figure, unit);
  const [strainN, setStrainN] = useState(1);
  const strain = (mode: "pay" | "suffer" | "recover") => void p.run({ type: "figure.strain", figureId: figure.id, amount: strainN, mode });
  const wounded = Boolean(figure.flags.wounded);
  const withdrawn = Boolean(figure.flags.withdrawn);
  const unitPeek = useUnitPeek(pkg);
  // 有待选时服务器只收选择和撤销（choicePending）：手动修正的按钮先收起，选完自动回来。
  const paused = Boolean(view.action?.choice);
  const [manualOn, setManual] = useState(false);
  // 已退出任务的战役英雄只读：服务器不收对它的任何修正，开关点了也一定被拒。要回退就用顶栏撤销（审计 TAU-106）。
  const settled = hero && withdrawn;
  const seated = view.you !== null && !roster;
  // 分出胜负时已经展开的也一起收掉（ZS-137）；撤回结局再回来。
  const manual = manualOn && seated && !paused && !settled;
  // 英雄的公开牌（审计 TAU-102）：点详情里的英雄名，就在这里展开这名英雄公开区（<座位>-hero-<英雄ID>）的牌。
  // 只读，点牌看大图；牌被转交、挪走或撤销时跟着桌面变。没有公开牌的英雄名字照旧不能点。
  const heroSeat = figure.owner === "neutral" ? null : figure.owner;
  const heroZone = group?.heroId && heroSeat ? view.zones.find((z) => z.id === `${heroSeat}-hero-${group.heroId}`) : undefined;
  const heroCards = heroZone?.cards.filter((c) => c.defId) ?? [];
  const [cardsOn, setCardsOn] = useState(false);
  const defs = useMemo(() => new Map(pkg.cards.map((c) => [c.id, c])), [pkg]);
  const name = unit ? zhName(unit) : "?";
  const card = unit ? cardImage(unit, pkg) : null;
  return (
    <section className={`inspector ${figure.owner}${manual ? " manual" : ""}`}>
      {unitPeek.layer}
      {/* 头像下面是卡面牌（部署卡）小样，点开看原图；没填 cardId 就只有头像。 */}
      <div className="inspector-art">
        <UnitArt unit={unit} seat={figure.owner} size="l" peek={unitPeek.bind} />
        {card && <ZoomArt src={card} seat={figure.owner} className="inspector-card" />}
      </div>
      <div className="inspector-body">
        <header>
          <strong title={origName(unit)}>
            {heroCards.length > 0 ? (
              <button className="name-cards" aria-expanded={cardsOn} title="看这名英雄本关的公开牌" onClick={() => setCardsOn(!cardsOn)}>
                {name}
              </button>
            ) : (
              name
            )}{" "}
            <span className="muted">{!(p.bare && isOnlyOne(figure, p.pkg.units.find((u) => u.id === figure.unitDefId), view)) && `${figureNo(figure)}${groupSuffix(figure)}`}</span>
            {stateTags(figure).map((t) => (
              <span key={t.text} className="face-tag" title={t.title}>
                {t.text}
              </span>
            ))}
          </strong>
          <button className="close" onClick={p.onClose} title="关闭">
            ×
          </button>
        </header>
        {stateTags(figure).some((t) => t.title === WOUNDED) && <p className="state-note">{WOUNDED}</p>}
        {unit && (
          <div className="hp-control">
            {manual && <button onClick={() => adjust({ damage: 1 })} title="受到 1 点伤害">
              −
            </button>}
            <span title="剩余生命 / 生命上限">
              <small className="hp-name">生命</small>
              <b>{hp}</b>
              <small>/{max}</small>
            </span>
            {manual && <button onClick={() => adjust({ damage: -1 })} title="恢复 1 点生命">
              +
            </button>}
            {endurance !== null && (
              <>
                {manual && <button onClick={() => adjust({ strain: -1 })} disabled={figure.strain === 0} title="恢复 1 点疲劳">
                  −
                </button>}
                <span className="strain" title="已受的疲劳 / 耐力上限">
                  <small className="hp-name">疲劳</small>
                  <b>{figure.strain}</b>
                  <small>/{endurance}</small>
                </span>
                {manual && <button onClick={() => adjust({ strain: 1 })} disabled={figure.strain >= endurance} title="受到 1 点疲劳">
                  +
                </button>}
              </>
            )}
            {/* 平时只列身上有的状态；修正时才列全部开关。 */}
            {!manual &&
              figure.conditions.map((id) => {
                const c = pkg.conditions.find((x) => x.id === id);
                return c ? (
                  <span key={id} className="cond on" style={{ ["--c" as string]: c.color }} title={conditionTip(c, true)}>
                    {zhName(c)}
                  </span>
                ) : null;
              })}
            {/* 标记（#276）：名字和数量照服务器给的写，增减只由效果做，这里不给按钮。 */}
            {figure.markers?.map((m) => (
              <span key={m.id} className="cond on marker">
                {markerText(m)}
              </span>
            ))}
          </div>
        )}
        {cardsOn && heroSeat && heroCards.length > 0 && (
          <div className="hero-cards">
            <CardRow kind="play" cards={heroCards} defs={defs} seat={heroSeat} mine={false} onMove={() => {}} onExhaust={() => {}} onRemove={() => {}} />
          </div>
        )}

        {manual && unit && view.you !== null && !figure.defeated && (
          <div className="strain-ops">
            <button className="step" title="少 1 点" disabled={strainN <= 1} onClick={() => setStrainN(strainN - 1)}>
              −
            </button>
            <b>{strainN}</b>
            <button className="step" title="多 1 点" disabled={strainN >= 9} onClick={() => setStrainN(strainN + 1)}>
              +
            </button>
            {hero && endurance !== null && (
              <button title="为能力付出疲劳，不能超过耐力" disabled={strainN > endurance - figure.strain} onClick={() => strain("pay")}>
                支付疲劳
              </button>
            )}
            <button title={hero ? "受到疲劳，超出耐力的部分变成伤害" : "受到疲劳，这个棋子没有耐力，全部变成伤害"} onClick={() => strain("suffer")}>
              承受疲劳
            </button>
            {hero && (
              <button title="先清疲劳，多出来的治伤" disabled={figure.strain === 0 && figure.damage === 0} onClick={() => strain("recover")}>
                恢复疲劳
              </button>
            )}
          </div>
        )}
        {unit && <UnitStats unit={unit} pkg={pkg} health={false} speed={figure.speed} />}
        {unit?.attributes && <AttributeDice attributes={unit.attributes} pkg={pkg} />}
        {unit && <UnitAbilities unit={unit} />}
        {manual && own && !withdrawn && !noOwnActivation(own) && (
          <div className="act-tokens" title="这一组每回合能激活几次">
            <small>激活标记</small>
            <button className="step" title="少一个激活标记" disabled={tokens <= 1} onClick={() => setTokens(tokens - 1)}>
              −
            </button>
            <b>{tokens}</b>
            <button className="step" title="多一个激活标记" disabled={tokens >= 3} onClick={() => setTokens(tokens + 1)}>
              +
            </button>
            {!view.freeSetup && (
              <>
                <small>已用</small>
                <button className="step" title="恢复一个用过的激活标记" disabled={used === 0} onClick={() => setUsed(false)}>
                  −
                </button>
                <b>{used}</b>
                <button className="step" title="用掉一个激活标记" disabled={used >= tokens} onClick={() => setUsed(true)}>
                  +
                </button>
              </>
            )}
          </div>
        )}
        {manual && <div className="conditions">
          {endurance !== null && (
            <button
              className={wounded ? "cond flag on" : "cond flag"}
              aria-pressed={wounded}
              title="英雄第一次被击败后负伤，点上做个记号"
              onClick={() => adjust({ flags: { wounded: !wounded } })}
            >
              负伤
            </button>
          )}
          {endurance !== null && (wounded || withdrawn) && (
            <button
              className={withdrawn ? "cond flag on" : "cond flag"}
              aria-pressed={withdrawn}
              title="负伤后又被击败，英雄退出这次任务"
              onClick={() => adjust({ flags: { withdrawn: !withdrawn } })}
            >
              退出任务
            </button>
          )}
          {conditions.map(conditionButton)}
          {moreConditions.length > 0 && (
            <details>
              <summary>其他状态</summary>
              {moreConditions.map(conditionButton)}
            </details>
          )}
        </div>}
        <Carrying figure={figure} view={view} pkg={pkg} run={p.run} />
        {p.measure && (
          <div className="measure">
            到 {p.measure.to}：<b>{p.measure.result.distance ?? "—"}</b> 格 · {p.measure.result.los ? "有视线" : "无视线"}
            {p.measure.result.adjacent && " · 相邻"}
          </div>
        )}
        <div className="actions">
          {canStart && group && (
            // 状态条上已有主按钮，这里是次按钮：同屏只留一个信号黄。
            <button title="这一组开始激活，这个棋子先行动，有 2 个行动" onClick={() => void p.run({ type: "activation.start", groupId: group.id, ...(figure.x !== null && !figure.defeated ? { figureId: figure.id } : {}) })}>
              {view.activation ? "换它行动" : "开始激活"}
            </button>
          )}
          {ready && !canStart && (
            <span className="act-wait">
              <button disabled>开始激活</button>
              {startReason}
            </span>
          )}
          {/* 有待选时服务器不给结束激活这一项，点了必被拒，不摆（ZS-035）；旧服务器没有选项列表，照旧能点。 */}
          {busy && !canStart && (endOption || !view.action) && (
            <button
              disabled={endOption ? !endOption.enabled : false}
              title={endOption && !endOption.enabled ? (endOption.reason ?? "") : "正在行动的棋子到此为止；这一组等下次轮到本方时再激活"}
              onClick={() => void p.run({ type: "activation.end" })}
            >
              先结束{busyUnit ? (p.bare ? sayFigure(busy, new Map([[busyUnit.id, busyUnit]]), view) : `${zhName(busyUnit)} ${figureNo(busy)} `) : "正在行动的棋子"}的激活
            </button>
          )}
          {canSwitch && (
            <SwitchButton
              // 换了要看的棋子，就从头确认：放弃余点的确认只算给点过的那一枚（审计 TAU-083）。
              key={`${view.seq}:${figure.id}`}
              view={view}
              free={option(view, "activation.figure")?.reselect}
              className="primary"
              title={view.activation?.figureId ? "正在行动的棋子到此为止，换这个棋子行动" : "组里下一枚由它激活"}
              onSwitch={() => void p.run({ type: "activation.figure", figureId: figure.id })}
            >
              {view.activation?.figureId ? "换它行动" : "让它激活"}
            </SwitchButton>
          )}
          {/* 服务器管行动时，正常攻击在状态条上由正在行动的棋子发起；别的棋子出手（卡牌、能力给的额外攻击）算手动修正。
              旧服务器按组激活、没有“正在行动的棋子”，照旧从这里发起。 */}
          {p.onAttack && !acting && (manual || !view.action) && (
            <button className={p.targeting ? "primary" : ""} title="点了以后再到地图上点要攻击的目标" onClick={p.onAttack} disabled={figure.x === null || figure.defeated}>
              发起攻击
            </button>
          )}
          {/* 备战区的棋子没有移动范围可看，能放上地图时这个位置换成“放到地图”。战役状态阶段平时放整组，手动修正里只放这一枚（#669）。 */}
          {(!acting || (p.canMoveAhead && figure.w * figure.h === 1)) && !roster &&
            (manual && p.onPlaceOne ? (
              <button className={p.placeOneOn ? "on" : ""} aria-pressed={p.placeOneOn} title="只放这一枚，点格子后写理由" onClick={p.onPlaceOne}>
                放到地图
              </button>
            ) : p.onPlace ? (
              <button className={p.placeOn ? "on" : ""} aria-pressed={p.placeOn} title="点了以后再到地图上点要放的格子" onClick={p.onPlace}>
                放到地图
              </button>
            ) : figure.w * figure.h > 1 ? (
              // 大底座能走到哪要连转向一起算，服务器只在它行动时给落点，这里查出来总是空的（ZS-034）。
              <span className="act-wait">
                <button disabled>看移动范围</button>
                大底座激活后看
              </span>
            ) : (
              <button className={p.reachOn ? "on" : ""} title="在地图上标出这一步能走到的格子" onClick={p.onReach} disabled={figure.x === null}>
                {p.reachOn ? "收起移动范围" : "看移动范围"}
              </button>
            ))}
          {manual && (
            <button
              title="从地图上拿下来，之后可以再拖上去"
              onClick={() => p.askReason(`把 ${unit ? zhName(unit) : "棋子"} ${figureNo(figure)}${groupSuffix(figure)} 放回备战区`, { type: "figure.move", figureId: figure.id, x: null, y: null })}
              disabled={figure.x === null}
            >
              放回备战区
            </button>
          )}
          {manual &&
            (withdrawn ? null : figure.defeated ? (
              <button onClick={() => void p.run({ type: "figure.restore", figureId: figure.id })}>取消击败</button>
            ) : (
              <button className="danger" title="这个棋子被击败，移出地图" onClick={() => void p.run({ type: "figure.defeat", figureId: figure.id })}>
                击败
              </button>
            ))}
          {/* 整组一起拿走，点两下才删。鼠标也可以点部署卡头像角上的 ×。 */}
          {manual && group && view.you === figure.owner && (
            <button className="danger" title="这一组的棋子一起拿走" onClick={() => press(`remove:${group.id}`, () => void p.run({ type: "group.remove", groupId: group.id }))}>
              {armed === `remove:${group.id}` ? "确认删掉整组" : "删掉整组"}
            </button>
          )}
          {seated && !settled && (
            <button className={manual ? "manual-toggle on" : "manual-toggle"} aria-expanded={manual} disabled={paused} onClick={() => setManual((v) => !v)}>
              手动修正
            </button>
          )}
        </div>
        {(view.action ? [] : hintsFor(figure, "declare", pkg)).map((h) => (
          <p key={h.condition.id} className="cond-hint">
            <i className="cond-dot" style={{ background: h.condition.color }} />
            <b>{zhName(h.condition)}</b>：{h.text}
          </p>
        ))}
        {manual && <p className="hint muted">按住 Shift 点别的棋子或格子测距离和视线，按住 Alt 点格子给对方标个位置。</p>}
      </div>
    </section>
  );
}

// ---------- 计数器 ----------

/** 一个计数。给了 onStep 才有加减，给了 onRemove 才能删；paused：有待选时服务器只收这次选择，按钮都先灰掉（审计 TAU-021）。 */
function Counter({ name, owner, value, max, paused, onStep, onRemove }: { name: string; owner: Seat | null; value: number; max?: number; paused?: boolean; onStep?: (delta: number) => void; onRemove?: () => void }) {
  const [shown, bind] = useReveal(true);
  return (
    <span className={owner ? `tracker ${owner}` : "tracker"} {...bind}>
      <small>{name}</small>
      {onStep && (
        <button className="step" title={`${name}减 1`} disabled={paused} onClick={() => onStep(-1)}>
          −
        </button>
      )}
      <b>{value}</b>
      {onStep && (
        <button className="step" title={`${name}加 1`} disabled={paused || (max !== undefined && value >= max)} onClick={() => onStep(1)}>
          +
        </button>
      )}
      {onRemove && (
        <button className={shown ? "tracker-remove shown" : "tracker-remove"} title="删掉这个计数器" disabled={paused} onClick={onRemove}>
          ×
        </button>
      )}
    </span>
  );
}

/**
 * 地图旁的随机堆（#1092），放在状态条上，双方抬眼就能看到：堆名，亮着的标记画出来写名字，
 * 暗面的画一枚背面写还剩几枚。同一堆的背面相同，按场景里这堆的标记定义画。
 */
function TokenPools({ view, pkg }: { view: TableView; pkg: ContentPackage }) {
  const pools = view.tokenPools ?? [];
  if (!pools.length) return null;
  const defs = tokenDefMap(pkg.tokens);
  const scenePools = pkg.scenarios.find((s) => s.id === view.scenarioId)?.tokenPools ?? [];
  return (
    <span className="hud-pools">
      {pools.map((pool) => {
        const back = defs.get(scenePools.find((x) => x.id === pool.id)?.defIds[0] ?? pool.faceUp[0] ?? "");
        return (
          <span key={pool.id} className="hud-pool">
            {pool.name}
            {pool.faceUp.map((id, i) => {
              const d = defs.get(id);
              const name = d ? zhName(d) : id;
              return (
                <span key={i} className="pool-token">
                  <span className="token-art mini" style={{ ["--tok" as string]: d?.color ?? "#aaa" }}>
                    {d?.image ? <img src={assetUrl(d.image)} alt="" draggable={false} /> : <b>{name.slice(0, 1)}</b>}
                  </span>
                  {name}
                </span>
              );
            })}
            {pool.faceDown > 0 && (
              <span className="pool-token" title={`暗面 ${pool.faceDown} 枚`}>
                <span className="token-art mini" style={{ ["--tok" as string]: back?.backColor ?? TOKEN_BACK }}>
                  {back?.backImage && <img src={assetUrl(back.backImage)} alt="" draggable={false} />}
                </span>
                ×{pool.faceDown}
              </span>
            )}
          </span>
        );
      })}
    </span>
  );
}

/** 座位自己的计数器：场景声明的由规则加减，只展示；玩家自己建的（比如某种资源）随手加减。预设的胜利分、威胁值在顶栏。 */
function SeatTrackers({ view, pkg, seat, run }: { view: TableView; pkg: ContentPackage; seat: Seat; run: Run }) {
  const [naming, setNaming] = useState(false);
  const mine = view.you === seat;
  const paused = Boolean(view.action?.choice);
  const scenario = pkg.scenarios.find((s) => s.id === view.scenarioId);
  // 额外胜利分（#1107）写在顶栏胜利分旁，这里不重复列。
  const list = view.trackers.filter((t) => t.owner === seat && !PRESET_TRACKERS.has(t.id) && !t.bonus);
  if (!mine && list.length === 0) return null;
  return (
    <div className="trackers">
      {list.map((t) => (
        <Counter
          key={t.id}
          name={t.name}
          owner={t.owner}
          value={t.value}
          paused={paused}
          onStep={freelyCounted(view, t, scenario) ? (delta) => void run({ type: "tracker.adjust", trackerId: t.id, delta }) : undefined}
          onRemove={mine && !settledByRules(t, scenario) ? () => void run({ type: "tracker.remove", trackerId: t.id }) : undefined}
        />
      ))}
      {mine &&
        (naming ? (
          <form
            onSubmit={(e) => {
              e.preventDefault();
              const name = String(new FormData(e.currentTarget).get("name") ?? "").trim();
              if (name) void run({ type: "tracker.create", name, owner: seat, value: 0 });
              setNaming(false);
            }}
          >
            <input name="name" autoFocus maxLength={20} placeholder="名称" onBlur={() => setNaming(false)} />
          </form>
        ) : (
          <button className="ghost add-tracker" title="自己记个数，比如某种资源" disabled={paused} onClick={() => setNaming(true)}>
            + 计数器
          </button>
        ))}
    </div>
  );
}

// ---------- 日志 ----------

/**
 * 一批日志：折叠时只显示结论（每行第一句，过程行不显示），有藏起来的内容就在末尾给展开钮；
 * 展开后整批逐行列出，长行按句号拆开，一句一行。
 */
function LogBatchItem({ batch: b, rolls, open, onToggle, cutting, onCut }: {
  batch: LogBatch;
  rolls: Roll[];
  open: boolean;
  onToggle: () => void;
  /** 正要撤掉的几步里的一步。 */
  cutting: boolean;
  /** 能撤到这一步之前。 */
  onCut?: () => void;
}) {
  return (
    <li className={["log-batch", b.seat ?? "", b.undone ? "undone" : "", open ? "open" : "", cutting ? "cutting" : "", onCut ? "cuttable" : ""].join(" ")}>
      {open ? (
        <ol className="log-detail">
          {b.lines.flatMap((l, i) =>
            sentences(l, rolls).map((s, k) => (
              <li key={`${i}-${k}`} className={[k > 0 ? "cont" : "", l.undone ? "undone" : ""].join(" ")}>
                <Words>{s}</Words>
              </li>
            )),
          )}
        </ol>
      ) : (
        b.summary.map((s, i) => (
          <span key={i}>
            <Words>{s}</Words>
          </span>
        ))
      )}
      {b.folded && (
        <button className="log-more" aria-expanded={open} title={open ? "收起" : "展开这一步的过程和数值"} onClick={onToggle}>
          {open ? "收起" : "明细"}
        </button>
      )}
      {onCut && (
        <button className="log-cut-here" onClick={onCut}>
          撤到这里
        </button>
      )}
    </li>
  );
}

/** 能撤、战报里却没有的一步：只写步号，是谁、做了什么都不补。 */
function LogStep({ seq, cutting, onCut }: { seq: number; cutting: boolean; onCut?: () => void }) {
  return (
    <li className={["log-batch log-step", cutting ? "cutting" : "", onCut ? "cuttable" : ""].join(" ")}>
      <span>第 {seq} 步</span>
      {onCut && (
        <button className="log-cut-here" onClick={onCut}>
          撤到这里
        </button>
      )}
    </li>
  );
}

const LEFT_KEY = "tactable.left";
/**
 * 上次离开（页面藏到后台、关掉、断线）时最后一条记录的时间，日志从它后面画一道线。记在本机，关掉再打开也认得。
 * 回来时没多出东西就不算离开过，免得之后当场看着来的也排在线下面。back 每回来一次加一，日志按它翻到那道线。
 */
function useLeftAt(roomId: string, newest: number, online: boolean) {
  const last = useRef(newest);
  last.current = newest;
  const [left, setLeft] = useState<{ at: number | null; back: number }>(() => {
    const stored = JSON.parse(localStorage.getItem(LEFT_KEY) ?? "null") as { room: string; at: number } | null;
    return { at: stored?.room === roomId && newest > stored.at ? stored.at : null, back: 0 };
  });
  const move = useRef((away: boolean) => {
    if (!away) return setLeft((l) => ({ at: l.at !== null && last.current > l.at ? l.at : null, back: l.back + 1 }));
    localStorage.setItem(LEFT_KEY, JSON.stringify({ room: roomId, at: last.current }));
    setLeft((l) => ({ ...l, at: last.current }));
  });
  useEffect(() => {
    const visible = () => move.current(document.hidden);
    const leave = () => move.current(true);
    document.addEventListener("visibilitychange", visible);
    window.addEventListener("pagehide", leave);
    return () => {
      document.removeEventListener("visibilitychange", visible);
      window.removeEventListener("pagehide", leave);
    };
  }, []);
  const was = useRef(online);
  useEffect(() => {
    if (was.current !== online) move.current(!online);
    was.current = online;
  }, [online]);
  return left;
}

type FeedItem = { key: string; at: number; end: number; mine: boolean; node: ReactNode; /** 旧行滚出去以后补的步号，不算新来的。 */ old?: true };

/**
 * 从上往下排、新的在底下的一栏，日志和聊天各用一份，各滚各的。
 * 只滚自己的框（scrollIntoView 会连整页一起滚）。看着底部时新内容跟着走；往上翻着看时不动，
 * 底部出一个“新 N 条”，点了回到底部（界面检查第 17 条）。
 * tail 是最后一行的样子，变了才算有新内容，不看条数：视图只带最近 200 条日志、50 条聊天，满了以后条数不再涨。
 * 同一批里追加的行（攻击选完电出结果）也算；展开、收起不滚。
 */
function Feed({ className, items, tail, left, onBottom }: { className: string; items: FeedItem[]; tail: string; left: ReturnType<typeof useLeftAt>; /** 往上翻走了、又回到底下时说一声。 */ onBottom?: (at: boolean) => void }) {
  const boxRef = useRef<HTMLOListElement>(null);
  // 离开之后多出来的从哪条开始。自己接着动过手，就算都看过了，不再画线。
  const since = left.at === null ? -1 : items.findIndex((it) => it.end > left.at!);
  const newFrom = since > 0 && !items.slice(since).some((it) => it.mine) ? since : -1;
  // 用 layout effect：满了以后头上的旧行掉出去，浏览器的滚动锚定会把位置往上挪并在下一帧发 scroll 事件，
  // 普通 effect 可能晚于这个事件，那时 stick 已被误判成“人往上翻了”。赶在绘制前滚到底就没有这个先后问题。
  const stick = useRef(true);
  const [unread, setUnread] = useState(0);
  const seen = useRef<{ tail: string; keys: Set<string> }>({ tail: "", keys: new Set() });
  useLayoutEffect(() => {
    const box = boxRef.current;
    const before = seen.current;
    seen.current = { tail, keys: new Set(items.map((it) => it.key)) };
    if (!box || tail === before.tail) return;
    if (stick.current) box.scrollTop = box.scrollHeight;
    else setUnread((n) => n + Math.max(items.filter((it) => !it.old && !before.keys.has(it.key)).length, 1));
  }, [tail]);
  // 回来时翻到那道线：新的一屏放得下就还在底部，放不下就从第一条新的看起。
  const markRef = useRef<HTMLLIElement>(null);
  useLayoutEffect(() => {
    const [box, mark] = [boxRef.current, markRef.current];
    if (box && mark) box.scrollTop += mark.getBoundingClientRect().top - box.getBoundingClientRect().top;
  }, [left.back]);
  const toBottom = () => {
    const box = boxRef.current;
    if (box) box.scrollTop = box.scrollHeight;
  };
  return (
    <ol
      className={className}
      ref={boxRef}
      onScroll={(e) => {
        const box = e.currentTarget;
        // 差不到一行就算在底部，免得小数像素让它以为人在往上翻。
        stick.current = box.scrollHeight - box.scrollTop - box.clientHeight < 24;
        if (stick.current) setUnread(0);
        onBottom?.(stick.current);
      }}
    >
      {items.map((it, i) =>
        i === newFrom ? (
          <Fragment key={it.key}>
            <li ref={markRef} className="log-left">
              离开后
            </li>
            {it.node}
          </Fragment>
        ) : (
          it.node
        ),
      )}
      {unread > 0 && (
        <li className="log-unread">
          <button onClick={toBottom}>新 {unread} 条</button>
        </li>
      )}
    </ol>
  );
}

/** 右栏下半：上面是对局记录，下面是聊天，分成两栏，聊天不会被一串结算冲走。only：指挥舱里两样分开放，各摆各的。 */
function Log({ view, online, onChat, undo, only, onBottom }: { view: TableView; online: boolean; onBottom?: (at: boolean) => void; onChat: (text: string) => void; undo?: (op: Op) => Promise<Result>; only?: "log" | "chat" }) {
  const cut = useUndoCut(view, undo);
  const cutFrom = cut.from ?? view.undoRequest?.seq;
  // 日志按批次折叠：默认只看结果，点开看每一步和数值。
  const [open, setOpen] = useState<Set<string>>(() => new Set());
  const toggle = (key: string) =>
    setOpen((s) => {
      const n = new Set(s);
      if (!n.delete(key)) n.add(key);
      return n;
    });
  const log = useMemo<FeedItem[]>(() => {
    // 整批都是别处说过的，收起时没有字可写。
    const batches = logBatches(view.log, view.rolls).filter((b) => b.summary.length > 0);
    return logRows(batches, cut.points)
      .map(({ seq, at, cut: id, batch: b }) => {
        const cutting = cutFrom !== undefined && !b?.undone && seq >= cutFrom;
        const onCut = cut.canCut && id && cut.id !== id ? () => cut.pick(id) : undefined;
        if (!b) return { key: `step:${seq}`, at, end: at, mine: false, old: true as const, node: <LogStep key={`step:${seq}`} seq={seq} cutting={cutting} onCut={onCut} /> };
        const node = <LogBatchItem key={b.key} batch={b} rolls={view.rolls} open={open.has(b.key)} onToggle={() => toggle(b.key)} cutting={cutting} onCut={onCut} />;
        return { key: b.key, at, end: Date.parse(b.lines.at(-1)!.at), mine: b.seat === view.you, node };
      })
      .sort((a, b) => a.at - b.at);
  }, [view.log, view.rolls, view.you, view.undoPoints, view.undoRequest, view.seq, open, cut.id, cut.from]);
  const chat = useMemo<FeedItem[]>(() => {
    // key 不用下标：视图只带最近 50 条，满了以后下标整体前移。
    const nth = new Map<string, number>();
    return view.chat.map((c) => {
      const n = nth.get(c.at) ?? 0;
      nth.set(c.at, n + 1);
      const key = `${c.at}-${n}`;
      const at = Date.parse(c.at);
      return {
        key,
        at,
        end: at,
        mine: c.seat !== null && c.seat === view.you,
        node: (
          <li key={key} className={c.seat ?? ""}>
            <b>{c.nickname}</b>
            {c.text}
          </li>
        ),
      };
    });
  }, [view.chat, view.you]);
  const left = useLeftAt(view.roomId, Math.max(0, ...log.map((it) => it.end), ...chat.map((it) => it.end)), online);
  const [text, setText] = useState("");
  const lastLine = view.log.at(-1);
  const lastChat = view.chat.at(-1);
  return (
    <>
      {only !== "chat" && (
        <div className="log-box">
          <Feed className="log" items={log} left={left} tail={[view.log.length, lastLine?.seq, lastLine?.at, lastLine?.text].join("|")} onBottom={onBottom} />
          <CutBar cut={cut} />
        </div>
      )}
      {only !== "log" && <div className="chat-box">
        {chat.length > 0 && <Feed className="chat" items={chat} left={left} tail={[view.chat.length, lastChat?.at, lastChat?.text].join("|")} />}
        <form
          onSubmit={(e) => {
            e.preventDefault();
            if (!text.trim()) return;
            onChat(text.trim());
            setText("");
          }}
        >
          <input value={text} maxLength={300} placeholder="聊天" onChange={(e) => setText(e.target.value)} />
        </form>
      </div>}
    </>
  );
}

/** 正在行动的棋子还没用掉的，换过去就作废。 */
function unspent(view: TableView): string {
  const acting = view.activation?.figureId ? view.action : undefined;
  const [actions, moves] = [acting?.actionsLeft ?? 0, acting?.movementPoints ?? 0];
  return [actions > 0 && `${actions} 个行动`, moves > 0 && `${moves} 点移动`].filter(Boolean).join("、");
}

/**
 * 换组里另一枚棋子行动（activation.figure）：正在行动的棋子还有行动或移动点时，换过去这些点就作废。
 * 这时第一下只把按钮换成“放弃几个行动、几点移动”，再点一下才换；没有余点时一下就换。桌面状态一变（key 换成新的 seq）就恢复原样。
 */
function SwitchButton(p: { view: TableView; /** 刚选了人、还没动过：换过去什么都不作废。 */ free?: boolean; className: string; title: string; onSwitch: () => void; children: ReactNode }) {
  const [armed, setArmed] = useState(false);
  const lose = p.free ? "" : unspent(p.view);
  return (
    <button
      className={armed ? `danger ${p.className.replace("primary", "").trim()}` : p.className}
      title={lose ? `${p.title}；正在行动的棋子还剩 ${lose}，换过去就作废` : p.title}
      disabled={Boolean(p.view.action?.choice)}
      onClick={() => {
        if (lose && !armed) return setArmed(true);
        p.onSwitch();
      }}
    >
      {armed ? `放弃 ${lose}` : p.children}
    </button>
  );
}
