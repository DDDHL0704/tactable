// 前后端契约的前端类型，字段和 docs/CONTRACT.md 一一对应。改契约时两边一起改。

import type { CampaignHero, CampaignStory, OwnedCard, PreparationState, RewardPreview, Storybook, StoryDoor, StoryState } from "../campaign/story";

export type Seat = "p1" | "p2";
/** 部署组和棋子的控制方：剧本可以放中立的组（#211），没有玩家能激活它，互动目标照服务器给的。 */
export type Owner = Seat | "neutral";
export type Mode = "skirmish" | "campaign";

// ---- 内容包（CONTRACT 第 6 节） ----

/** impassable 是不可通行边（#329）：只挡移动和推动，数格、相邻和视线照常跨过。 */
export type EdgeKind = "wall" | "door" | "blocking" | "impassable";
/**
 * 可攻击的物件（CONTRACT 第 12 节）：内容里写生命值，桌面上另发当前的 health、damage。
 * defense.block 是自带的格挡；adjacentBlock 是 seat 那一方有棋子挨着时再加几点，perFigure 时挨着几枚加几份，includeSameSpace 时同一格的也算。
 */
export type Attackable = { health: number; defense?: { block?: number; adjacentBlock?: { seat: Seat; block: number; perFigure?: boolean; includeSameSpace?: boolean } | null } | null };
/**
 * 按单位的地形和通行例外（第 2 节）：seat、unitDefIds 限定发起的棋子，两者都省略就是所有棋子；
 * trackerId 加 minValue 是公开计数器到了阈值才启用。判定全在服务器，前端只拿来在地图上提示。
 */
export type ExceptionScope = { seat?: Seat | null; unitDefIds?: string[] | null; trackerId?: string | null; minValue?: number | null };
/**
 * 边的通行例外：任一条匹配就能穿过这条边。adjacent 要求发起的棋子贴着这条边，带 adjacentGroup 时贴着同组任一段门就行；
 * tokenDefIds 要求边两侧各有一枚同一种（数组里任一种）公开正面标记；movementOnly 只放行移动和推动，数格和视线照挡。
 */
export type EdgePassage = ExceptionScope & { adjacent?: boolean | null; adjacentGroup?: string | null; tokenDefIds?: string[] | null; movementOnly?: boolean | null };
/** 格子的地形覆盖：对匹配的棋子按 terrain 算；movementOnly 只影响移动，不影响数格和视线。 */
export type TerrainOverride = ExceptionScope & { cells: [number, number][]; terrain: "." | "~" | "x" | "#"; movementOnly?: boolean | null };
/**
 * 门边：locked 是锁着（玩家开不了，要按任务规则由剧本解锁）。无组的可攻击门在桌面上直接带 health、damage；
 * 剧本编成一扇的门这些字段在 story.doors 上。openSeats 是哪几方能用互动开这扇门（#179，空数组是谁都不能开），
 * 无组的门在门边上给，编成组的在 story.doors 上给。
 */
export type MapEdge = {
  id: string;
  kind: EdgeKind;
  open?: boolean;
  attackable?: Attackable | null;
  locked?: boolean;
  health?: number | null;
  damage?: number;
  /** 同标记物（#404），只在可攻击的门上出现。 */
  incapacitated?: boolean;
  openSeats?: Seat[] | null;
  passThrough?: EdgePassage[] | null;
};
export type MapBackground = { assetId: string; x: number; y: number; w: number; h: number; opacity?: number };
/** 地图板块贴图：玩家自己的板块扫描图，按格摆放。 */
export type MapImage = MapBackground & { rotation?: 0 | 90 | 180 | 270 };
export type MapDef = {
  id: string;
  name: string;
  nameZh?: string | null;
  width: number;
  height: number;
  /** 每行一个字符串，每个字符一格：. 普通 ~ 困难 # 阻挡 x 不可通行 _ 地图外 */
  terrain: string[];
  edges: MapEdge[];
  terrainOverrides?: TerrainOverride[] | null;
  background?: MapBackground | null;
  images?: MapImage[];
  /** 板块占的格子（#1018）：键是板块实例的显示名，值是 [x, y] 格子。选板块的待选按它在地图上描出这一块。 */
  tileCells?: Record<string, [number, number][]> | null;
  /** 瞭望格：视线或数格的任一端在这里时，忽略墙和沿途棋子；门、阻挡边和阻挡地形照常。 */
  lookoutCells?: [number, number][] | null;
};

export type DieFace = {
  damage?: number;
  surge?: number;
  accuracy?: number;
  block?: number;
  evade?: number;
  dodge?: number;
  label?: string;
};
export type DieDef = { id: string; name: string; nameZh?: string | null; color: string; pool: "attack" | "defense"; faces: DieFace[] };
export type ConditionDef = {
  id: string;
  name: string;
  nameZh?: string | null;
  textZh?: string | null;
  color: string;
  /** 持有这个状态的棋子临时多出的特性（#999），指令牌使用条件按合并后的特性算；状态移除就没了。 */
  grantedTags?: string[] | null;
  /** 规则书上的状态分有害、有利；卡牌效果记账用的状态不带。 */
  category?: "harmful" | "beneficial" | null;
};
export type SurgeOption = {
  cost: number;
  damage?: number;
  pierce?: number;
  accuracy?: number;
  blast?: number;
  cleave?: number;
  recoverDamage?: number;
  recoverStrain?: number;
  /** 给受击棋子的状态；conditionOnAttacker 时给攻击者自己。 */
  condition?: string | null;
  conditionOnAttacker?: boolean;
  text?: string | null;
  textZh?: string | null;
};
export type UnitDef = {
  id: string;
  name: string;
  nameZh?: string | null;
  /** 单位能力的中文说明，放大预览里显示。 */
  textZh?: string | null;
  side?: Seat | null;
  /** 部署牌阵营编号，和控制座位 side 无关；剧本换图按它挑离场时要受伤的棋子（#619）。 */
  faction?: string | null;
  /** 单位标签：遭遇战指令牌的使用条件按它匹配（#901）。 */
  tags?: string[] | null;
  /** 巨型单位（#505）：能停进普通棋子的占格，把原来的棋子推开；部署时普通棋子占着的格也能选（#886）。 */
  massive?: boolean | null;
  /** 中文出处名（基础盒、某个扩展），和故事书的 source 用同一个字符串。 */
  source?: string | null;
  image?: string | null;
  /** 这名单位的卡面牌（比如英雄面板）的编号：选英雄时放它的卡图看原图；没有就用 image。 */
  cardId?: string | null;
  /** 3D 模型（.glb 资源编号），3D 桌面用；没有就在底座上贴单位图。 */
  model?: string | null;
  figures: number;
  size: { w: number; h: number };
  health: number;
  strain?: number | null;
  speed: number;
  defense: string[];
  /** diceChoice：宣告攻击时自己挑骰子的单位。count 是挑几颗，limits 是每种骰最多几颗，maxPerColor 是同一颜色最多几颗。 */
  attack: { type: "melee" | "ranged"; dice: string[]; diceChoice?: { count: number; limits: Record<string, number>; maxPerColor?: number | null } | null };
  surges?: SurgeOption[];
  cost: number;
  /** 状态阶段补回一枚棋子的威胁费用（#106）；没有就不能增援。 */
  reinforceCost?: number | null;
  /** 独特单位：按 name 认同一角色，全灭后本任务不能再部署。 */
  unique?: boolean | null;
  /** 明确为 false 的单位没有部署牌，遭遇战的附属升级牌不能附给它（#1054）。 */
  hasDeploymentCard?: boolean | null;
  /** 只在哪种房间让玩家自己加（#273）；没填两种都行。剧本布置不受它限制。 */
  mode?: "skirmish" | "campaign" | null;
  notes?: string;
  /** 检定属性：键是属性编号，值是骰子编号列表。 */
  attributes?: Record<string, string[]>;
  /** 负伤面（英雄翻面后）：填了的字段整项替换健康面，没填的照健康面。strain 是耐力。 */
  wounded?: WoundedFace | null;
};
export type WoundedFace = Partial<Pick<UnitDef, "health" | "strain" | "speed" | "attack" | "defense" | "attributes" | "surges" | "textZh" | "notes">>;
export type CardDef = {
  id: string;
  name: string;
  nameZh?: string | null;
  deck: string;
  cost?: number;
  image?: string | null;
  text?: string | null;
  /** 整张卡的中文文字，放大预览里显示。 */
  textZh?: string | null;
  side?: Seat | null;
  /** 战役整备用（契约第 12 节）：能不能卖、议程种类。 */
  preparation?: CardPreparation | null;
  /** 任务牌正面印着的奖励：给哪张牌、哪个单位。 */
  rewardCardDefId?: string | null;
  rewardUnitDefId?: string | null;
  /** 物品分类（#245）：关前整理按它算每名英雄的携带上限。旧卡省略，照常上桌、不计数。 */
  itemCategory?: ItemCategory | null;
  /** 战役武器（#274）：攻击类型和骰池、自带的电能力、改装槽数（缺省 0）。 */
  weapon?: { attack: UnitDef["attack"]; surges?: SurgeOption[] | null; modificationSlots?: number | null } | null;
  /** 改装（#274）：只能装到同类型的武器上，同一件武器上的改装特性不能重复。不计携带上限。 */
  modification?: { weaponType: "melee" | "ranged"; traits: string[] } | null;
  /**
   * 遭遇战指令牌的使用条件（#901、#981、#987）：打出时要指定一枚本方在场、未失能、各项条件都对得上的棋子。
   * tagsAny 命中一项即可；small 只占一格、large 占多格、massive 巨型、unique 独特单位；anyFigure 只要求选一枚棋子；
   * duringActivation 只能由正在激活的那枚棋子打出（#1000）。
   * adjacentTerminal 与公开的终端相邻、adjacentEnemy 与敌方棋子相邻、visibleOpposingPair 看得到敌我各一枚：
   * 要量地图或看视线，只由服务器核对。
   */
  commandUser?: {
    unitName?: string | null;
    faction?: string | null;
    tags?: string[] | null;
    tagsAny?: string[] | null;
    small?: boolean | null;
    large?: boolean | null;
    massive?: boolean | null;
    unique?: boolean | null;
    anyFigure?: boolean | null;
    adjacentTerminal?: boolean | null;
    adjacentEnemy?: boolean | null;
    visibleOpposingPair?: boolean | null;
    duringActivation?: boolean | null;
  } | null;
  /** 只在轮初或状态阶段由服务器私下询问的指令牌（#996），不能主动打出。 */
  commandWindow?: "round.start" | "round.status" | null;
  /** 取消牌（#995）：只能在对方公开指令牌后的询问里用，不能主动打出。 */
  commandCancel?: { maxCost?: number | null; friendlyGroupTag?: string | null; opponentOnly?: boolean | null } | null;
  /**
   * 遭遇战升级牌（#989）：开场正面放在本方场上区，费用计入 40 点部署费；commandCostBonus 加到指令牌的 15 点预算上。
   * requiredUnitId 是专属牌要求部署的单位。填了 attachment（#1054）的要附到本方一个符合条件的部署组，每组至多一张：
   * tagsAny 命中一项特性、unique/massive 要相等，和 requiredUnitId 同时满足。专属牌的 attachment.surges（#1056）整份替换所附组的单位电。
   * attachment.grantedTags（#1058）给所附组和组里每枚棋子加特性，横置也算，组军和开场附属资格仍按原单位判断。
   * allowedArmyUnitIds（#1074）是本方部署组只能用的单位名单，几张都有时取交集；同伴和升级牌不算，标准开场由服务器核对。
   */
  skirmishUpgrade?: {
    faction?: string | null;
    rank?: string | null;
    unique?: boolean | null;
    commandCostBonus?: number | null;
    requiredUnitId?: string | null;
    allowedArmyUnitIds?: string[] | null;
    attachment?: { tagsAny?: string[] | null; unique?: boolean | null; massive?: boolean | null; surges?: SurgeOption[] | null; grantedTags?: string[] | null } | null;
  } | null;
};
export type ItemCategory = "armor" | "weapon" | "equipment";
export type CardPreparation = {
  sellable?: boolean | null;
  sellUnpriced?: boolean | null;
  /** 固定售价（#915）：填了就按它卖，不再按半价或无标价默认值算。 */
  sellFor?: number | null;
  agendaKind?: "secret" | "ongoing" | "sideMission" | "forcedMission" | null;
  missionId?: string | null;
  /** 议程支线买下以后，英雄方先打完别的支线时指挥官方得到什么：一张牌，或一个、几个单位（第 12 节）。 */
  otherSideMissionRewardCardDefId?: string | null;
  otherSideMissionVillainUnitDefId?: string | null;
  otherSideMissionVillainUnitDefIds?: string[] | null;
  /** 只用于部署选择的奖励，开任务时不上桌。 */
  deploymentOnly?: boolean | null;
  /** 英雄持有时的加成（#853）：modificationSlots 给这名英雄的每件武器多开几个改装槽。 */
  heroMods?: { health?: number | null; activation?: "extra" | "rotatingExtra" | null; modificationSlots?: number | null } | null;
};
export type TokenDef = {
  id: string;
  name: string;
  nameZh?: string | null;
  color?: string | null;
  image?: string | null;
  model?: string | null;
  backImage?: string | null;
  backColor?: string | null;
  attackable?: Attackable | null;
  /** 公开正面的标记让所在格多一层地形限制（第 6 节）。 */
  terrain?: "~" | "x" | "#" | null;
  /** 带着的任务标记和终端（#1144）按规则不能主动放下，只按负伤、伤害门槛、剧本掉落；填 true 的才能（#481）。 */
  allowVoluntaryDrop?: boolean;
  /** 两面都公开的标记（#1092）：朝下只表示状态，照常带 defId 和名字，按 backImage、backColor 画另一面。 */
  twoSided?: boolean;
  /** 战役标记的入格费（#1091）：这一方主动花移动点进入时按 points 算；有 attribute 的可先对自己做一次检定减费。 */
  entryCost?: { seat: Seat; points: number; attribute?: string | null } | null;
  /** 数格不能穿过这一格（#1091），可以从这里数起或数到这里。 */
  blocksDistance?: boolean;
};
/** 板块贴图库：玩家导入的板块图，标好占几格，地图编辑器从这里摆到地图上。 */
export type TileDef = { id: string; name: string; assetId: string; w: number; h: number };
export type ScenarioDef = {
  id: string;
  name: string;
  nameZh?: string | null;
  mapId: string;
  tokens?: { defId: string; x: number; y: number; attackable?: Attackable | null }[];
  /** deployCells（#1101）是开局可摆放的格子，比部署区大时才有；部署区本身仍是 cells，计分、控制都按它。 */
  zones?: { seat: Seat; name: string; cells: [number, number][]; deployCells?: [number, number][] | null }[];
  notes?: string;
  /** 场景带剧本（剧本正文不随 GET 返回）。保存时服务器按原样保留它的初始标记物，删场景要走 ZIP（CONTRACT 第 6 节）。 */
  hasScript?: boolean;
  /**
   * 遭遇战按控制标记计分（#949）：tokenDefId 这类标记由服务器轮末自动计分，不能手动翻面或拾取；
   * 能翻面的（backPoints）走行动里的互动。markers 模式下双方的余量记在只读计数器 control-p1、control-p2。
   */
  skirmishControl?: {
    tokenDefId: string;
    points: number;
    backPoints?: number | null;
    markers?: { count: number; initiativeLabel: string; opponentLabel: string } | null;
  } | null;
  /** 遭遇战任务给房间、点位起的名字（#1089），只用来在棋盘上标出范围。 */
  regions?: { id: string; name: string; nameZh?: string | null; cells: [number, number][] }[] | null;
  /** 遭遇战各阵营的任务牌堆（#903）：场景编号的列表，标准开场按先手方的阵营抽一张。 */
  skirmishMissionDecks?: Record<string, string[]> | null;
  /**
   * 场景声明的公开计数器，由规则加减。perSeat 的双方各一份，桌上编号是“编号-座位”。
   * controlledTokenDefIds（控制了几个这类标记）和 bonus.per（按局面给的额外分）每一步都重算。
   */
  trackers?: { id: string; perSeat?: boolean; controlledTokenDefIds?: string[] | null; bonus?: { per?: unknown } | null }[] | null;
  /** 地图旁的随机堆（#1092）。同一堆的标记背面相同，前端拿它画暗面那一摞。 */
  tokenPools?: { id: string; name: string; nameZh?: string | null; defIds: string[] }[] | null;
  /**
   * 剧情改写某个单位的攻击（契约“自动攻击”）：按单位、座位和公开计数器匹配，命中几条用最后一条。
   * unarmed 的只在战役英雄手上没有能用的武器时生效，这时省略 surges 就是没有电。
   */
  attackOverrides?: { unitDefId: string; seat?: Seat | null; tracker?: { id: string; value: number } | null; unarmed?: boolean; attack: UnitDef["attack"]; surges?: SurgeOption[] | null }[] | null;
};
export type ContentPackage = {
  id: string;
  name: string;
  nameZh?: string | null;
  version: number;
  /** geometry.diagonal（契约“几何设置”）：斜走时拐角两条直角路线通一条就行，还是要两条都通；不写按 oneRoute。 */
  settings?: { geometry?: { diagonal?: "oneRoute" | "bothRoutes" | null } | null; [key: string]: unknown };
  dice: DieDef[];
  conditions: ConditionDef[];
  units: UnitDef[];
  cards: CardDef[];
  tokens: TokenDef[];
  tiles?: TileDef[];
  maps: MapDef[];
  scenarios: ScenarioDef[];
  /** 故事书（CONTRACT 第 11 节，见 campaign/story.ts）。 */
  storybooks?: Storybook[];
};
export type PackageSummary = { id: string; name: string; nameZh?: string | null; version: number };

// ---- 房间（CONTRACT 第 4 节） ----

export type SeatInfo = { label: string; playerId: string | null; nickname: string | null; connected: boolean };
export type RoomSummary = {
  roomId: string;
  code: string;
  name: string;
  mode: Mode;
  packageId: string;
  seats: Record<Seat, SeatInfo>;
  updatedAt: string;
  campaignId?: string;
  /** 已经分出胜负，还没结算或归档。 */
  finished?: boolean;
};

// ---- 桌面状态（CONTRACT 第 8 节） ----

/**
 * activated 等于“已用次数到了标记总数”。activationTokens、activationsUsed 是第 8 节新加的，
 * 旧服务器不发，前端按 1 个标记、activated 时用掉 1 个来算（见 table/activation.ts）。
 */
export type Group = {
  id: string;
  owner: Owner;
  unitDefId: string;
  label: string;
  /** 同一方有同名组时服务器给的带组号名称（#267），如“某单位（第 2 组）”；不需要组号时没有。 */
  displayLabel?: string;
  activated: boolean;
  activationTokens?: number;
  activationsUsed?: number;
  figureIds: string[];
  /** 战役里已登记的英雄组才有，对应存档里的英雄。 */
  heroId?: string;
  /** 剧本挂到这一组身上的任务标记，本席能看见的枚数（#228）；零枚时省略。 */
  attachedTokenCount?: number;
  /** 部署组身上的标记（#410），本席看得见才发；没有就省略。 */
  markers?: InstanceMarker[];
  /** 遭遇战留组：开场不上场，之后整组部署——附属牌门槛到了（#1065），或任务效果把它部署到指定区域（#1101）；部署完服务器清掉。 */
  setAside?: boolean;
  /** 任务暗放在这一组上的标记（#1098），一枚一项。放的一方看得到 label，对方和旁观者收到空对象，只知道有几枚。 */
  secretMarkers?: { id?: string; label?: string }[];
  /** 跟着这枚棋子的同伴组。 */
  companionOfFigureId?: string;
  /** 座位同伴：由效果放上场，没有自己的激活，不进开始激活的候选。 */
  seatCompanion?: boolean;
  /** 随这些单位定义的组一起激活（见 Activation.companionFigureIds），自己也没有激活标记可用。 */
  sharedActivationWith?: string[];
};
/**
 * 正在激活的部署组，双方都能看到；没有时省略或为 null。
 * 组里每个棋子各做 2 个行动，一个做完再换下一个：figureId 是正在行动的棋子（组里暂时没有能行动的棋子时为 null），
 * actionsLeft 是它剩下的行动，doneFigureIds 是这次激活里已经行动完的棋子。旧服务器没有这两个字段，按整组算。
 * 替换激活（#199）：groupId 是用掉标记的原组，actingGroupId 是实际行动的组，棋子都出自它。
 */
export type Activation = {
  groupId: string;
  seat: Seat;
  actionsLeft: number;
  figureId?: string | null;
  doneFigureIds?: string[];
  actingGroupId?: string | null;
  /** 组开始时登记的共享同伴（#542）：别的部署组里随这一组激活的棋子。 */
  companionFigureIds?: string[] | null;
};
export type Figure = {
  id: string;
  groupId: string;
  owner: Owner;
  unitDefId: string;
  label: string;
  /** 所在组和同一方的同名组重名时，服务器给的带组号名称（#267），如“某单位 2（第 2 组）”。 */
  displayLabel?: string;
  x: number | null;
  y: number | null;
  w: number;
  h: number;
  /** 补偿后的生命上限（两人、三人战役的英雄会加）；缺省用单位定义的 health。 */
  health?: number;
  /** 在场棋子的当前速度（#780）：已算上地图区域、部署组和标记物加成及效果修正，和移动行动发点一致。不在场时没有，用牌面值。 */
  speed?: number;
  /** 英雄现在的实际耐力：按健康或负伤面算，含物品和属性修正。没有耐力的棋子没有。 */
  endurance?: number;
  damage: number;
  strain: number;
  conditions: string[];
  /** wounded 负伤，withdrawn 退出任务，incapacitated 失去行动能力（#192，留在原地，不挡视线，不能被攻击）。 */
  flags: Record<string, boolean>;
  defeated: boolean;
  /** 已撤离（#217）：坐标为空，不能再上地图；evacuatedRound 是撤离那一轮，旧存档没有。 */
  evacuated?: true;
  evacuatedRound?: number;
  /** 身上的标记（#276），没有就省略。 */
  markers?: InstanceMarker[];
  /** 当前有机动（#722），和换图时服务器的判定一致；没有就省略。 */
  mobile?: true;
  /** 部分部署时还没上场的组员（#954）：等增援，不算被击败；没有就省略。 */
  awaitingReinforcement?: true;
};
/** 棋子或牌实例上的一种标记（#276）：每个编号一项，数量是正整数；名字是服务器给的中文。 */
export type InstanceMarker = { id: string; label: string; count: number };
export type Token = {
  id: string;
  defId: string | null;
  label: string;
  color: string | null;
  x: number;
  y: number;
  faceUp: boolean;
  owner: Seat | null;
  /** 内容包给的背面图和颜色（#272），随可见实例返回；faceUp 为 false 时画这一面，两项都没有画默认背面。 */
  backImage?: string | null;
  backColor?: string | null;
  /** 通用补给箱（第 12 节）：启用补给的任务里英雄能领取。objective 是能拾取、携带的任务标记。 */
  kind?: "crate" | "objective";
  /** 任务标记被哪个棋子带着（只在看得见携带者时给）；标记跟着它走。 */
  carrierFigureId?: string | null;
  /** 当前可攻击才有：生命值和已受伤害。 */
  health?: number | null;
  damage?: number;
  /** 打满伤害后留在原地的物件（#404）：不能再被攻击，也不用摧毁，互动照常。 */
  incapacitated?: boolean;
  /** 多格物件的附加格（#1078）：指向主标记，攻击、生命和伤害都按主标记；主标记不在、看不见或没生命时省略。互动和移动仍用自己的编号。 */
  attackTargetId?: string | null;
  /** 身上的标记（#421），没有就省略；和棋子的一样只显示，增减由效果做。 */
  markers?: InstanceMarker[];
};
/** ownedCardId：开任务时按战役持有牌自动摆上的实例，指向存档里那张牌。 */
/** supply：领补给箱抽到的补给牌，只在本任务用，不能交给别人，结算时收回洗进补给牌堆。 */
/** disabled：英雄退出任务后个人牌保留但停用。 */
/** heroId：看得见的牌所属的英雄（#657），暗牌和看不见的牌没有。打出英雄个人牌时按它回这名英雄的区。 */
/** exhaustedForTask：本任务内已用掉，回合和激活开始都不复位，任务结束才恢复。fallback: "manual"：效果要玩家按牌面自己处理。 */
export type CardInstance = {
  id: string;
  defId: string | null;
  faceUp: boolean;
  exhausted: boolean;
  ownedCardId?: string | null;
  supply?: true;
  heroId?: string | null;
  disabled?: boolean;
  exhaustedForTask?: true;
  fallback?: "manual";
  /** 牌上的标记（#276），没有就省略；暗牌的只发给能看见这张牌的座位。 */
  markers?: InstanceMarker[];
  /** 战役改装牌装在哪件武器上：武器牌的 ownedCardId，见 weapons.ts。 */
  attachedToOwnedCardId?: string | null;
  /** 附在哪个部署组上（#288），只发给看得见那一组的座位；解除附属后省略。 */
  attachedToGroupId?: string;
  /** 小组效果拿来的供应附属牌：换和还都由那个效果做，服务器不收挪走、移除。 */
  supplyAttachment?: boolean;
  /** 借来打出的指令牌（#1034）在场上时记着原属方，结算完回那一方的弃牌堆。 */
  commandReturnSeat?: Seat;
  /** 复制别的指令牌打出、还在场上的牌（#1048）：defId 是被复制的那张（按它结算），这里是实体牌原来的定义。弃置后省略。 */
  commandOriginalDefId?: string;
};
export type Zone = {
  id: string;
  owner: Seat | null;
  kind: "deck" | "hand" | "discard" | "play";
  name: string;
  visibility: "none" | "owner" | "all";
  count: number;
  cards: CardInstance[];
  /** 退出任务的英雄的个人卡区：牌照常显示，操作停用。 */
  disabled?: boolean;
  /** 本轮借来的指令牌（#1034）：只在本方手牌区、只发给本人。编号指向对手公开弃牌区里的牌，牌不在手牌里，也不算手牌数。 */
  borrowedCommandIds?: string[];
};
/** bonus（#1107）：这一方的额外胜利分。判胜时和胜利分加在一起算，但不是已得的分，局面变了可能就没了；双方都看得到。 */
export type Tracker = { id: string; name: string; owner: Seat | null; value: number; bonus?: boolean };
/** 攻击目标：门用剧本门组 ID，没有组的用门边 ID。 */
/** region：战役区域互动（#1147），id 是区域编号。 */
export type AttackTarget = { kind: "figure" | "token" | "door" | "region"; id: string };
/** resultRemoved（#1006）：对手在重掷后移除了这颗的结果。骰面和重掷记录照旧保留，不再计入任何图标；缺省为假。 */
export type RollDie = { dieId: string; pool: "attack" | "defense" | "free" | "test"; face: number; rerolled: boolean; rerollCount?: 0 | 1; resultRemoved?: boolean };
/**
 * 属性检定（互动时按剧本要求掷属性骰）：每个电符号算 1 个成功。required 要几个，rolled 这次掷出几个（扣分前），
 * penalty 这次被扣掉几个（发起棋子附近有剧本指定的棋子，#201），total 扣分后再加上同一目标上次留下的和效果修正，
 * retained 没过时留给下次的，passed 过没过。automaticSuccesses 是固定检定（#213，没有这项属性的骰子，不掷骰）的固定成功数，
 * 有这个字段时骰子为空、rolled 为 0，包括固定 0 个。
 * priorRetained 是这次计入的上次累计，successModifier 是效果修正成功数的净值（可正可负，#378）；旧记录没有这两项，以保存的 total 为准。
 */
export type RollTest = {
  ruleId: string;
  required: number;
  rolled: number;
  penalty?: number;
  automaticSuccesses?: 0 | 1;
  priorRetained?: number;
  successModifier?: number;
  total: number;
  retained: number;
  passed: boolean;
};
export type Roll = {
  id: string;
  seq: number;
  seat: Seat;
  /** test 是属性检定：label 是属性编号，attackerFigureId 是检定的棋子，只发给检定的一方。 */
  kind: "free" | "attack" | "test";
  label: string | null;
  attackerFigureId: string | null;
  /** 目标是标记物或门时为 null，看 target。 */
  targetFigureId: string | null;
  target?: AttackTarget | null;
  /** 服务器的自动攻击（B 包）：骰面、重掷、电都由服务器定，界面只展示。 */
  automatic?: boolean;
  /** 大型目标本次瞄准的格子，距离和视线按它算。 */
  targetCell?: { x: number; y: number } | null;
  /** 出手时的目标名（暗面标记只写“暗面标记”），区域互动检定是当时公开的区域名（#1152）。目标移走、读档后照样在；旧记录没有。英雄只有英雄名，不带单位名。 */
  targetLabel?: string | null;
  /** 目标占多格时为 true，单格和门省略。旧记录没有，看 targetLabel 有没有来区分。 */
  targetMultiCell?: boolean;
  /** 自动攻击结束后给出的十六进制随机种子，可复核。 */
  seed?: string | null;
  /** 战役英雄用武器牌攻击时，这次用的房间牌实例编号（插入攻击也有）；不用武器牌的攻击省略。 */
  weaponCardId?: string | null;
  measure: { distance: number | null; los: boolean; ranged: boolean } | null;
  dice: RollDie[];
  modifiers: {
    damage: number;
    surge: number;
    accuracy: number;
    block: number;
    evade: number;
    pierce: number;
    surgeSpent: number;
    notes: string[];
    /** 手动增减的大防御（#324）；旧存档没有这项。 */
    dodge?: number;
  };
  tally: {
    damage: number;
    surge: number;
    accuracy: number;
    block: number;
    evade: number;
    dodge: number;
    netSurge: number;
    netDamage: number;
    hit: boolean | null;
  } | null;
  /** 还停在重掷、花电的攻击：保留现在的骰子、不再花电会怎样（#1590），数都由服务器算。打完了看 tally；核实不了就没有，不能当成打不中。 */
  estimate?: Roll["tally"];
  test?: RollTest | null;
  /** 自动攻击的中文结算明细，一句一行（#259）。没结算完是按当前骰面的估算，结算完最后一行是主目标实际受到的伤害。 */
  attackDetails?: string[] | null;
  /** 自动攻击结算完主目标实际承受的伤害（#374），包括 0；效果把伤害置零或改成疲劳时和 tally.netDamage 不同。旧记录没有。 */
  damageSuffered?: number | null;
  /** 效果让这次攻击失手（#718），这时 tally.hit 是 false；其他未命中不带这项。 */
  missReason?: "effect";
  /** 效果提高了这次命中要掷出的距离（#765）时，结算用的门槛；没提高就不发，门槛就是 measure.distance。 */
  requiredAccuracy?: number;
  applied: boolean;
  /** 自动攻击一步步怎么算的。待选期间按当前情况给，结算后是最终结果；旧记录没有。 */
  steps?: AttackSteps | null;
};
/** 攻击步骤。dieIndex 是 Roll.dice 的下标。 */
export type AttackSteps = {
  /** 主目标真的负伤、退出、被击败或摧毁了才有；可能在反击之后才补上。被放在一旁时没有，旧记录也没有。 */
  targetOutcome?: "wounded" | "withdrawn" | "defeated";
  /** 额外骰子的来源。 */
  attackSources: { dieIndex: number; source: string }[];
  /** 规则或玩家拿掉、没掷的骰子，和预览里的一样。 */
  removedAttackDice?: SourcedDie[];
  removedDefenseDice?: SourcedDie[];
  modifiers: { field: string; amount: number; source?: string | null }[];
  accuracy: { dice: number; modifiers: number; surge: number; total: number; need: number | null };
  surge: { dice: number; modifiers: number; evaded: number; spent: number; left: number };
  surgesSpent: { label: string; cost: number; damage?: number; pierce?: number; accuracy?: number }[];
  damage: { dice: number; modifiers: number; surge: number; block: number; pierce: number; net: number };
  rerolls: { dieIndex: number; seat: Seat; source?: string | null; fromFace: number; toFace: number }[];
  target: { before: number; after: number; max: number; defeated: boolean } | null;
  others: { figureId?: string | null; label: string; damage: number; reason: "blast" | "cleave" | "effect" }[];
  conditions: { figureId: string; conditionId: string; change: "gained" | "removed" }[];
};
/**
 * 战报这一条带来的一项变化，对象写实例编号。amount 是实际点数，疲劳带正负号，别的都是正数。
 * pathIndex 是走到第几步触发的，离开起点那一步是 1。来源棋子不公开时没有 sourceFigureId。
 */
export type LogChange = {
  kind: "damage" | "heal" | "strain" | "condition.add" | "condition.remove" | "defeat" | "wound" | "deploy" | "reinforce" | "token.remove" | "token.destroy" | "door.open" | "door.destroy" | "interact"
    | "supply" | "cardMove" | "balance" | "reveal" | "actionTurn" | "ruling";
  figureId?: string;
  tokenId?: string;
  doorId?: string;
  amount?: number;
  conditionId?: string;
  /** 伤害是怎么来的：cleave 顺劈，terrain 地形和陷阱，overflow 疲劳满了改扣的生命；condition 是状态造成的，是哪个写在 conditionId。服务器说不准、这一席不该知道的没有。 */
  reason?: "attack" | "blast" | "cleave" | "condition" | "terrain" | "overflow" | "ability" | "rule";
  sourceFigureId?: string;
  pathIndex?: number;
  order?: number;
  /** 战役里换手的牌归哪一席；归某名英雄时 groupId 是他的战役编号。 */
  seat?: Seat;
  groupId?: string;
  /** supply（开箱）：开出哪张牌（定义编号），当场用掉还是进了手里；让对方亮了部署牌的带上亮出来的单位，亮了但没有就是空的。 */
  cardId?: string;
  used?: boolean;
  revealed?: string[];
  /** cardMove（换区）、reveal（亮牌）从哪个牌区到哪个牌区。owned 是不知道在哪一区，removed 是移出。没有 cardId 就只有 amount 张牌背。 */
  fromZoneId?: string;
  toZoneId?: string;
  event?: "attach" | "detach" | "flipUp" | "flipDown" | "shuffle";
  /** 哪一次亮牌：先亮、答完才知道去哪的，按它认出是同一次。 */
  revealId?: string;
  /** 亮牌以后去哪，还在等人选时没有。 */
  destination?: "top" | "bottom" | "shuffle" | "discard" | "hand" | "stay";
};
/** batchId：一次操作和它引出的剧本连锁共用（契约第 7 节），日志按它折叠成一批。旧日志没有。 */
export type LogEntry = {
  seq: number;
  batchId?: string;
  at: string;
  seat: Seat | null;
  text: string;
  /** 收起时写的短句。空串是同一次执行的结果别的行已经说了，收起时不写；没有就从 text 里认。 */
  summary?: string;
  undone: boolean;
  movement?: Movement;
  /** 只有这几种行带，别的行和旧记录都没有（看 logKind.ts）。 */
  kind?: "attack.result" | "attack.primary" | "check.result" | "undo" | "activation.reselect" | "round.start" | "round.status" | "story.trigger" | "agenda.reveal" | "score.tie";
  /** 这条结论说的是哪张骰卡。骰卡只留最近 20 张，自己看不到那张时也没有。 */
  rollId?: string;
  /** 撤销那一行撤掉的是第几步。被撤的行看 undone。 */
  undoneSeq?: number;
  /** 一次撤了好几步：往回撤到第几步，含这一步；上面那个是其中最新的一步。只撤一步的没有。 */
  undoneToSeq?: number;
  /** 同一批里的先后，和 changes 里的 order 合在一起排；每份视图都从 1 重排。带路线、骰卡的行才有，旧记录没有。 */
  order?: number;
  changes?: LogChange[];
};
/** 正在看的一段演出（#1571）：自己的用 Watching 报，对方的从 WatchingChanged 来。index 是第几次攻击。除了简报和换轮都要带批次，不带服务器当没在看。 */
export type Watching = { kind: "attack" | "check" | "move" | "story" | "briefing" | "round"; batchId?: string; index?: number };
/** 移动点花费：cost 是总数，已经含困难地形和穿过敌方占格多花的。 */
export type MovementCost = { cost: number; difficultExtra: number; enemyExtra: number };
/** 一次位移的路线：从起点开始每步一项，坐标是底座左上格。place（直接放置）只有起点和终点，备战区坐标为 null。 */
export type Movement = MovementCost & { figureId: string; mode: "move" | "push" | "place"; path: { x: number | null; y: number | null; w: number; h: number }[] };
export type ChatEntry = { at: string; seat: Seat | null; nickname: string; text: string };

/** 能部署或增援的一组和它的价钱：cost 是牌上原价，baseCost 是这次窗口的基础价，actualCost 是算完减费真要付的（0 是免费）；costPending 是怎么付还要玩家选，实付没法先算。 */
export type DeploymentOption = { groupId: string; kind: "deploy" | "reinforce"; cost?: number; baseCost?: number; actualCost?: number; costPending?: true };
export type TableView = {
  roomId: string;
  code: string;
  name: string;
  mode: Mode;
  packageId: string;
  scenarioId: string;
  seq: number;
  /** 本连接收到的完整视图顺序（#904）：只认更新的，迟到的旧视图丢掉；重连后重新计数。旧服务器没有。 */
  viewOrder?: number;
  round: number;
  initiative: Seat;
  /** 战役一轮分激活阶段和状态阶段；状态阶段里指挥官方部署和增援，确认后才换轮。旧服务器和遭遇战没有或总是 activation。 */
  phase?: "activation" | "status";
  /** 正在进状态阶段、开头还有待选：服务器选完才改 phase，这段空档里为 true，其余时候没有。 */
  statusStarting?: boolean;
  /** 指挥官方确认部署和增援完成、还没换轮：轮末效果的待选都在这段里，已经不能再部署。其余时候和旧服务器没有。 */
  statusEnding?: boolean;
  you: Seat | null;
  seats: Record<Seat, SeatInfo>;
  map: MapDef;
  groups: Group[];
  activation?: Activation | null;
  /**
   * 剧本的跨区移动连接（#663）：当前可用的每条连接按两个方向各给一项，坐标是两端标记物现在的格子；没有可用连接时省略。
   * 只用来把跨区一步拼进拖动路线，这一步能不能走、能不能停由服务器按棋子判断。
   * 带 seat 的（#1273）只给归这一方的棋子用，看棋子的 owner，不看是谁在操作；不带就是双方通用。
   */
  movementLinks?: { seat?: Seat; from: { x: number; y: number }; to: { x: number; y: number } }[];
  /**
   * 现在点撤销会退回的那一步（#671），只发给入座且有东西可撤的玩家，任务结算后没有。
   * 看得到的一步带发起座位、批次号和序号，用它们在本席日志里找那一步；对方的私有操作和旧操作只有确认用的 id。
   */
  undoTarget?: { id: string; seat?: Seat; batchId?: string; seq?: number };
  /** 能撤到的每一步，从新到旧：撤到它之前，它和后面的一起撤。文字按 seq 到日志里找。旧服务器没有，只能撤最近一步。 */
  undoPoints?: { id: string; seq: number; seat?: Seat }[];
  /** 正等着另一席答复的撤销请求，两席都看得到。答复、收回都不动 seq。旧服务器没有，点撤销就直接撤。 */
  undoRequest?: { requestId: string; requester: Seat; targetId: string; summary: string; /** 一共撤几步，回到第几步之前。旧服务器没有，就是一步。 */ steps?: number; seq?: number };
  /** 上一次请求的结局，只给发起的一席，下一步操作后清掉。 */
  undoResult?: { requestId: string; status: "accepted" | "declined" | "cancelled" | "expired" };
  /** 战役这一轮进状态阶段威胁会涨多少，已算上等级、盟友追加和上限。0 是确定不涨；服务器算不准就不给。 */
  threatPerRound?: number | null;
  /**
   * 两次整组激活之间轮到哪方开始激活（#104）。双方都没有可激活的组、战役状态阶段或任务结束时为 null。
   * 旧服务器不发（undefined），前端按先手和已用标记推算。
   */
  activationTurn?: Seat | null;
  /** 战役状态阶段、剧本部署窗口只发给 p1：付得起、放得下的组，整组部署和补回一枚各算一项。 */
  statusDeployment?: { candidates: DeploymentOption[] } | null;
  /** 现在该谁做什么（自动结算地基 P0a，按座位投影）。旧服务器没有，前端按原来的字段推算。 */
  action?: ActionContext;
  /** 伤害达到生命上限、等玩家确认击败的棋子（当前座位看得到的第一个）。 */
  pendingDefeat?: { figureId: string } | null;
  /** 遭遇战服务器判出的胜负（#889）：全灭对方普通棋子，或胜利分到 40 且领先。撤销会一起撤回。 */
  skirmishResult?: {
    winner: Seat;
    reason: "elimination" | "points";
    /** 双方各自累计击败的部署组费用，含击败时附着的升级牌，同分时比的就是它；旧服务器没有。 */
    defeatedCosts?: Record<Seat, number>;
  } | null;
  /**
   * 遭遇战标准开场的组军期（#1342）：已经确认阵容的座位。没有这个字段是自由桌面、已经开始部署，或者升级前开的旧房间。
   * 期间只发本方的部署组和牌；两席都在表示阵容公开过、部署被撤销，等着重新部署。
   */
  skirmishReadySeats?: Seat[] | null;
  /** 建房时选了自由桌面的遭遇战，不走标准开场。 */
  freeSetup?: boolean;
  figures: Figure[];
  tokens: Token[];
  /** 地图旁的随机堆（#1092）：faceUp 是亮着的标记定义编号，暗面只给枚数。 */
  tokenPools?: { id: string; name: string; faceUp: string[]; faceDown: number }[] | null;
  zones: Zone[];
  trackers: Tracker[];
  rolls: Roll[];
  log: LogEntry[];
  chat: ChatEntry[];
  /** 战役任务房间才有：关联的存档，以及任务是否已结算（结算后桌面只读）。 */
  campaignId?: string;
  campaignTaskStatus?: "active" | "settled";
  /** 存档当前版本，结算时带上，存档被别处改过会被拒（第 12 节）。 */
  campaignVersion?: number;
  /** 按故事书打的任务才有（CONTRACT 第 11 节）：英雄方只收到已揭示的部分，完整剧本和待触发事件只发给指挥官方。 */
  story?: StoryState | null;
  /** 遭遇战场景配的门组（#1093）：字段和剧本的 story.doors 一样，双方都有；成组的门边在 map.edges 上不带生命。打坏的不再列出。 */
  doors?: StoryDoor[] | null;
};

// ---- 战役存档和开局方案（CONTRACT 第 10 节）----

/**
 * group 是分组名（比如某个角色），null 表示全队共用。
 * 带 resource 的是整备记账的余额行（契约第 12 节）：按座位、resource、heroId 找唯一一行，由整备接口维护，存档 PUT 改不了。
 */
export type Resource = "xp" | "credits" | "influence";
export type CampaignValue = { name: string; value: number; group?: string | null; resource?: Resource; heroId?: string };
export type CampaignItem = { name: string; count: number; cardDefId?: string | null; group?: string | null };
export type CampaignSide = { values: CampaignValue[]; items: CampaignItem[] };
export type CampaignSides = Record<Seat, CampaignSide>;
export type CampaignTask = {
  roomId: string;
  scenarioId: string;
  status: "settled" | "abandoned";
  endedAt: string;
  notes: string | null;
  before: CampaignSides;
  after: CampaignSides;
  /** 按故事书打的任务才有。resultId 是剧情任务按哪个结果结算的，有它的任务记录可以进原房间回看（#664）。 */
  missionId?: string;
  resultId?: string | null;
  winner?: Seat | null;
  /** 结算时的奖励预览（#263）：notes 是要玩家定的事，calculations 是奖励怎么算的，cardGrants、resourceGrants 逐笔列着给了什么。旧记录没有或不全。 */
  rewardPreview?: Partial<RewardPreview> | null;
};
/** preparationTurn（#665）：故事书存档正在整备、没有进行中的任务时，轮到本人是 "you"，轮到对方是 "opponent"；别的时候省略。 */
export type CampaignSummary = {
  id: string;
  name: string;
  packageId: string;
  activeRoomId: string | null;
  updatedAt: string;
  preparationTurn?: "you" | "opponent";
  /** 按书走的战役打到哪一关：正在打的，没有就是刚打完的，还没开打是第一关。自由战役没有。 */
  storybookId?: string | null;
  missionId?: string | null;
};
/** 输恢复码坐回去的结果：哪个战役、哪一席、有没有任务开着。 */
export type RecoveredSeat = { campaignId: string; seat: Seat; activeRoomId: string | null };
/** story：按故事书走的战役进程，只发给绑定了座位的参与者；自由战役没有。 */
/** preparation、ownedCards 只在启用整备的故事书战役里有，按本人座位过滤过。 */
export type Campaign = CampaignSummary & {
  sides: CampaignSides;
  tasks: CampaignTask[];
  story?: CampaignStory | null;
  version?: number;
  preparation?: PreparationState | null;
  ownedCards?: OwnedCard[] | null;
  /** 英雄方正在关前整理物品（#677），到这个时刻为止指挥官方开房会被拒；只给指挥官方，过期或没有就不给。 */
  loadoutEditingUntil?: string | null;
};
export type NewCampaign = { name: string; packageId: string; sides: CampaignSides; storybookId?: string; seat?: Seat; heroes?: CampaignHero[] };

export type Plan = {
  id: string;
  name: string;
  packageId: string;
  groups: { unitDefId: string; count: number; label?: string | null }[];
  cards: { cardDefId: string; count: number }[];
};

// ---- Hub 调用 ----

/** 所有状态改动都是一个带 type 的操作，字段见 CONTRACT 第 7 节。 */
export type Op = { type: string } & Record<string, unknown>;
/** code 为 campaign_version_conflict 时 campaign 是按本人权限过滤的最新存档。 */
export type Result = { ok: boolean; error?: string; seq?: number; code?: string; campaign?: Campaign };
/** previous 是走到这格的上一步，起点没有；旧服务器都不给。 */
export type ReachCell = { x: number; y: number; cost: number; canEnd: boolean; difficultExtra?: number; enemyExtra?: number; previous?: { x: number; y: number } };
export type MeasureTarget = { figureId: string } | { x: number; y: number };
export type Measure = {
  distance: number | null;
  adjacent: boolean;
  los: boolean;
  losLines: [number, number, number, number][] | null;
};

/** 站到某一格能打到谁（QueryLanding）：attackTargetIds 站在那里直接能打，effects 是还得用哪个特殊行动。都按落点算，不看还剩几个行动。 */
export type LandingTargets = { viewOrder: number; attackTargetIds: string[]; effects: { id: string; label: string; targetIds: string[] }[] };

/** 这样走会怎样（QueryRoute）。path 是已经画出来的那条路，不带就按最省点的；strain 是补几点疲劳；插进来走一步的只带 choiceId 和落点。 */
export type RouteAsk = { figureId: string; x: number; y: number; path?: { x: number; y: number }[]; strain?: number; choiceId?: string };
/** 沿途会发生的一件事。possible：要掷骰、要人选，或者能救回来，服务器不替人定，页面也只说可能。targetId 是受伤的那枚。 */
export type RouteEvent = {
  at: { x: number; y: number };
  kind: "reaction" | "damage" | "stop" | "push";
  sourceId?: string | null;
  sourceLabel?: string | null;
  amount?: number | null;
  possible: boolean;
  targetId?: string | null;
  outcome?: "wounded" | "withdrawn" | "defeated" | null;
  count?: number | null;
};
/** 走的一步：x、y 是底座左上格，cost 已经含多花的。skipped：前面一定会停下，这一步走不到。 */
export type RouteStep = { x: number; y: number; rotate: boolean; cost: number; difficultExtra: number; enemyExtra: number; events: RouteEvent[]; skipped: boolean };
export type RouteReply = { viewOrder: number; ok: boolean; steps: RouteStep[] };

/** 花电试排的提问（QuerySurgePreview）：surgeIds 是排好的几项，按先后，不带已经花掉的和“结束”。 */
export type SurgePreviewRequest = { choiceId: string; surgeIds: string[] };
/**
 * 花电试排：estimate 是这一组花完打出去会怎样，options 里每项是再加上它以后的总结果，不能再加的写着原因。只读，不花电。
 * ok 是 false 时（待选过期、正在商量撤销）别的都没有。
 * possible 是结果还说不准，possibleReason 是为什么：pendingChoice 买了还要再选、再掷；response 是对方亮着的能力可能插一手；hidden 是排除不了暗牌，战役里每次都有，说了等于没说。
 */
export type SurgePreview = {
  viewOrder: number;
  ok: boolean;
  estimate: Roll["estimate"];
  possible: boolean;
  possibleReason?: SurgeDoubt;
  options: { id: string; canSelect: boolean; reason: string | null; estimate: Roll["estimate"]; possible: boolean; possibleReason?: SurgeDoubt }[] | null;
};
export type SurgeDoubt = "pendingChoice" | "response" | "hidden" | null;

/** 点到的目标为什么不行（QueryTargetReason）。只看本席看得见的，问了不花什么；行不行仍以真正提交为准。 */
/** 能力正在问选谁时带 choiceId 就够了，是哪条能力由服务器认；还没发动的带 effectId（available 里那一项的 id）。只认眼前这一问，不会建议走过去。 */
export type TargetAsk = { figureId: string; action: "attack" | "interact" | "effect.activate"; target: AttackTarget; weaponId?: string; effectId?: string; choiceId?: string };
export type TargetReason = {
  code: "unavailable" | "waiting" | "used" | "ineligible" | "check" | "protected" | "action" | "movement" | "doorClosed" | "distance" | "sight";
  current?: number | null;
  limit?: number | null;
  /** 差多少：格、行动或移动点。数不清时没有。 */
  missing?: number | null;
  protectorId?: string | null;
  attribute?: string | null;
  /** 看得见的规则名：哪个互动、哪个能力。 */
  sourceLabel?: string | null;
  /** 挡在中间的：棋子和地形说在哪一格，墙和门说是哪条边。 */
  blocker?: { kind: "figure" | "terrain" | "wall" | "door"; id?: string | null; x?: number | null; y?: number | null; edgeId?: string | null } | null;
  positionRelated: boolean;
  /** 换到这里就行，挑的是最省的一处。usesMoveAction：手里的点数不够，得先花一个行动移动。 */
  nearest?: { x: number; y: number; cost: number; usesMoveAction: boolean; path: { x: number; y: number; rotate: boolean }[] } | null;
};
export type TargetReply = { viewOrder: number; ok: boolean; reason?: TargetReason | null };

/** 攻击预览的提问（QueryAttackPreview）：cell 是大型目标瞄准的那一格，attackDice 是要自己挑骰时已经挑好的。 */
export type AttackPreviewRequest = { attackerFigureId: string; target: AttackTarget; weaponCardId?: string; cell?: { x: number; y: number }; attackDice?: string[] };
/** 骰子和修正来自哪里：source 是专注、改装、技能这些的名字，单位和武器本身的不带。 */
export type SourcedDie = { dieId: string; source?: string | null };
export type SourcedModifier = { field: "damage" | "surge" | "accuracy" | "block" | "evade" | "pierce" | "dodge"; amount: number; source?: string | null };
/**
 * 攻击预览：没出手之前服务器按现在的桌面算的骰池、命中率和伤害分布。只读，不花行动。
 * requiredAccuracy 是要掷出的距离，近战没有门槛时是 null。odds 在还没挑骰子、或者算不出来时是 null。
 */
export type AttackPreview = {
  viewOrder: number;
  canSubmit: boolean;
  reason?: string | null;
  weapon: { cardId?: string | null; name?: string | null; type: "melee" | "ranged"; reach?: number | null };
  distance: number | null;
  requiredAccuracy: number | null;
  attackDice: SourcedDie[];
  defenseDice: SourcedDie[];
  /** 规则拿掉、这次不掷的骰子，不在上面两个里。没有就不给，对方看不到来源时不带 source。 */
  removedAttackDice?: SourcedDie[];
  removedDefenseDice?: SourcedDie[];
  modifiers: SourcedModifier[];
  surges: { cost: number; label: string }[];
  targetHealth: { left: number; max: number } | null;
  odds: {
    hit: number;
    fullDodge: number;
    accuracyMean: number;
    surgeMean: number;
    damageRolledMean: number;
    blockMean: number;
    damageMean: number;
    damage: { value: number; p: number }[];
    defeat: number | null;
  } | null;
  /** 这次要自己挑骰子才有：挑几颗、下一颗能挑哪几种、整组里每种最多几颗、同一颜色最多几颗。效果临时换了规则时说的是换过的。 */
  needsDiceChoice?: { count: number; options: string[]; limits: Record<string, number>; maxPerColor?: number } | null;
  /** 开火后还有人必须选一项的能力，数字先按 option 算的。选什么不公开时不带 option。没有就不给。 */
  assumed?: { source: string; option?: string | null; seat: Seat }[] | null;
  notes: string[];
};
/** 互动预览的提问（QueryInteractionPreview）：谁对什么互动。 */
export type InteractionPreviewRequest = { figureId: string; target: AttackTarget };
/**
 * 一种做法。label 和提交后“请选择要进行的互动”里的选项文字一样，result 是通过（没有检定时是做完）以后会怎样。
 * check.required 是总共要几个成功，priorRetained 是同一目标上次留下的，modifiers 是别的加减，扣分是负数。
 * odds 里的成功数都是加上留下的和修正以后、拿去和 required 比的那个数。keeps 是没过时留不留到下次。
 */
export type InteractionOptionPreview = {
  /** 真要多选时才有，就是随后 interact.choose 的选项编号。只在同一个 viewOrder 下有效，用之前核对收到的候选。旧服务器没有。 */
  optionId?: string | null;
  label: string;
  /** 要检定的才有：做什么，不带费用和“（某某检定）”。旧服务器没有。 */
  actionLabel?: string;
  result?: string | null;
  check?: {
    attribute: string;
    dice: SourcedDie[];
    automaticSuccesses?: 0 | 1 | null;
    required: number;
    priorRetained: number;
    modifiers: { amount: number; source?: string | null }[];
    keeps: boolean;
    odds: { pass: number; successMean: number; successes: { value: number; p: number }[] } | null;
  } | null;
};
/**
 * 互动预览：没互动之前服务器按现在的桌面算的。只读，不花行动。notes 是没算进概率的（付疲劳重掷、对方能花威胁）。
 * undecided：标记还盖着，几项是可能的检定，考哪一项由正面决定，玩家不能挑。
 */
export type InteractionPreview = { viewOrder: number; canSubmit: boolean; reason?: string | null; options: InteractionOptionPreview[]; notes: string[]; undecided?: true };
/** 正在进行、还没掷骰的攻击：谁打谁，已经定下来的才有。 */
export type PendingAttack = { attackerFigureId: string; target?: AttackTarget | null; weaponCardId?: string | null; cell?: { x: number; y: number } | null };

/** 遭遇战打出指令牌（#901）：一条是一张牌，有使用条件的带上用它的棋子。 */
export type CommandPlay = { cardId: string; figureId?: string };
/** 主动出牌预览（QueryCommandPlays）：在已选的那一批上，再加哪张牌还行。只给本席。 */
export type CommandPlays = {
  viewOrder: number;
  /** 已选的整批能不能提交；一张没选时是 false。 */
  canSubmit: boolean;
  reason?: string | null;
  cards: {
    cardId: string;
    playable: boolean;
    /** 加上这张就能提交的棋子。 */
    figureIds: string[];
    /** 不用指定棋子。 */
    withoutFigure: boolean;
    reason?: string | null;
    /** 还要再配别的牌才能提交的棋子。 */
    queueOnlyFigureIds?: string[] | null;
  }[];
};

export const otherSeat = (s: Seat): Seat => (s === "p1" ? "p2" : "p1");

// ---- 现在该谁做什么（契约 TableView.action，自动结算地基） ----

export type ActionPhase = "setup" | "activation" | "status" | "resolution" | "ended";
/** 目标互动还差的一样。current、limit、missing 是现值、要求和缺口。 */
export type Shortfall = {
  kind: "distance" | "unreachable" | "count" | "nearby" | "adjacentEnemy" | "adjacent" | "action" | "movement" | "activate" | "activationSpent" | "waiting" | "blocked";
  current?: number | null;
  limit?: number | null;
  missing?: number | null;
  regionId?: string | null;
  regionLabel?: string | null;
  seat?: Seat | null;
};
/** 一枚棋子对一个物件的目标互动，两席都发。distance 按整个物件占的格算。 */
export type ObjectiveInteraction = {
  objective: true;
  wins?: true;
  enabled: boolean;
  objectiveId: string;
  seat: Seat;
  figureId: string;
  label: string;
  target: { kind: "token" | "figure" | "region" | "door"; id: string };
  distance?: number | null;
  shortfalls: Shortfall[];
};
/** 这个座位现在能做的一件事；禁用的也发，reason 写为什么不能做。targetIds 只含本座位看得见的实例。 */
export type ActionOption = {
  id: string;
  type: string;
  label: string;
  enabled: boolean;
  reason?: string | null;
  /** 互动项灰着时才有：range 是附近没有合适目标，blocked 是费用、条件或行动受限。判断看它，不比对 reason 的原文。 */
  reasonKind?: "range" | "blocked";
  targetIds?: string[] | null;
  /** 开始激活项按组编号给的按钮名（#249），同一单位的几组带“第 N 组”；互动项按目标编号给的互动名和费用（#1202）。 */
  targetLabels?: Record<string, string> | null;
  cellOptions?: [number, number][] | null;
  /** 刚选了人、还什么都没做：点一下直接换，不作废什么。换到别的组是 activation.start，组内是 activation.figure，两项都带。 */
  reselect?: true;
  /** 互动项：能完成任务目标的那几处；wins 是做了马上就赢。都没有就是没有提示，不自己推。 */
  objective?: true;
  wins?: true;
  objectiveTargetIds?: string[] | null;
  winningTargetIds?: string[] | null;
  /** 走到上面每个格子的花费，下标一一对应。旧服务器没有。 */
  moveCosts?: MovementCost[] | null;
  /** 走到每一格的上一步 [x, y, 上一步x, 上一步y]，含只能路过的格子；大型棋子按底座左上格。旧服务器没有。 */
  moveLinks?: [number, number, number, number][] | null;
  /** 花费移动点项里大型棋子能一步转向的落点（#252），坐标是转向后的左上格。 */
  rotationOptions?: [number, number][] | null;
  /** 上面每个落点要花的移动点，下标一一对应；检定减费后可能是 0。旧服务器没有。 */
  rotationCosts?: number[] | null;
  rotationDetails?: MovementCost[] | null;
  /** 战役英雄攻击项按武器分的合法目标（#274），cardId 是房间里的武器牌实例；targetIds 是各武器的汇总。 */
  weapons?: { cardId: string; label: string; targetIds: string[] }[] | null;
  /** effect.activate 的费用文字（“1 个行动、1 疲劳”）和任务效果的说明（#1203）。 */
  cost?: string | null;
  /** effect.activate 的来源牌实例；不是牌给的能力没有，旧服务器也不发。 */
  cardId?: string | null;
  description?: string | null;
  /** 互动项里能选的区域（#1147）：点区域任一格都提交 target {kind: "region", id}。没有区域时不带。 */
  targetRegions?: TargetRegion[] | null;
  /** 互动项里已经站进去、只差移动点的区域（#1536）：只是提示，不能提交。没有差额时不带。 */
  regionShortfalls?: { id: string; label: string; cost: number; missing: number }[] | null;
};
/** 互动能选的一块区域（#1147），格子是当前地图阶段公开的。 */
/** actionLabel 是做什么（没加费用），movementPointCost 是要花几点移动，0 是免费。同一块地有几种做法时只写在各选项上；没写不等于免费。 */
export type TargetRegion = { id: string; label: string; cells: { x: number; y: number }[]; actionLabel?: string; movementPointCost?: number };
/**
 * 待玩家选择（P0b 接入）：所属座位有 id、kind、prompt 和选项，其他座位只有 optionCount。
 * 选项带 `cell`（零基）时地图准星画在那格（目标改向，#251）；逐枚放置另给 `placement`，已选格按选取顺序排。
 */
/**
 * 待选从哪来（#1169）：kind 是 card、unit、condition 或 mission，id 是内容编号，label 直接显示（同种单位带编号）。
 * ability 是棋子那个能力的名字（#1454），能力没名字、来源不是棋子时没有。
 */
export type ChoiceSource = { kind: "card" | "unit" | "condition" | "mission"; id: string; label: string; ability?: string | null };
/**
 * 开局选开放组（#1480）：count 是要占满的名额；remaining 是还能带几份，total 是这种牌一共几张；shared 的几份合起来只占一个名额。
 * unavailable 是牌被本关的初始组、预备组用完了的，reason 写给人看。旧服务器没有 total 和 unavailable。
 */
export type OpenGroupChoice = {
  count: number;
  candidates: { unitDefId: string; cost: number; remaining: number; total?: number; shared: boolean }[];
  unavailable?: { unitDefId: string; cost: number; total: number; reason: string }[];
};
export type ChoiceView = {
  /** 插入行动：选了移动格以后还会接着攻击；false 是只走这一步。旧待选没有。 */
  attackAfterMove?: boolean;
  optionCount: number;
  /** 发给不选的一方：对方在选什么，一句能公开的话；牵涉暗牌、手牌时没有。 */
  waitText?: string | null;
  id?: string;
  kind?: string;
  /** 通用待选（kind 是 effect）在骰子上选来做什么，别的 kind 自己就说明了。后三种是掷骰前移走、换掉一颗。只发给选择方，旧待选没有。 */
  purpose?: "reroll" | "setFace" | "defense" | "removeDie" | "replaceFrom" | "replaceTo" | null;
  /** 分奖励时问的是哪一笔，对应 rewardPreview 里 cardGrants 或 resourceGrants 的 id。旧待选没有。 */
  grantId?: string | null;
  prompt?: string;
  /** preview：电待选里按当前骰面估算选这一项后的结果（#267），可缺省。 */
  /** w、h：棋子放在 cell（左上格）时占几列几行（#1414）；同一格可能横竖两项，按 id 提交。旧待选没有。 */
  /** tokenId：剧情检定选目标标记（#666）时选项对应的那枚标记实例，同格有几枚时按它分开画准星、分开点。 */
  /** cardId：要打的指令牌（#1125）的手牌实例编号，借来的牌是对手公开弃牌区里的编号；“都不打”“重新选牌”不带。 */
  /** region：选项对应一块区域（#1147 区域互动的多项待选），地图上整块标出来，点任一格都回这个选项编号。 */
  /** source：这一项自己的来源（#1169），先结算哪个效果、打哪张牌这类逐项不同的待选才有。 */
  /** dieIndex：rollId 那张骰卡里的第几颗，从 0 数；同一颗可能有几种重掷法。dieId：骰子种类，骰子还没掷、选的是骰面、要换成别的骰时给。face：改成第几面，从 0 数。旧待选没有。 */
  /** surgeUsesLeft：这次攻击里这一项还能买几次，买不买得起另看余电。旧待选没有，只能一项一项问。 */
  /** surgeCost：花几点电，0 是免费；结束花费那一项没有。surgeLabel：得到什么，不带费用。surgeOnly：只加距离、只穿透或只有这两样时才有，别的不能当成白花。旧待选没有。 */
  /** noEffect：这一项现在买了白花，noEffectReason 是为什么；照样能买。没标的不保证有用。 */
  /** target：说的是哪扇门。 */
  /** 攻击里问要不要用能力（#1476）：maxDamage 是照现在的骰面花完电最多几点净伤害，blastTargets、cleaveTargets 是现在会波及、能顺劈到的。空数组是没有目标，缺字段是说不上，不写。 */
  options?: { id: string; label: string; preview?: string; cell?: { x: number; y: number } | null; w?: number; h?: number; moveCost?: MovementCost | null; tokenId?: string | null; cardId?: string | null; region?: TargetRegion | null; source?: ChoiceSource | null; dieIndex?: number | null; dieId?: string | null; face?: number | null; surgeCost?: number | null; surgeUsesLeft?: number | null; surgeLabel?: string | null; noEffect?: boolean; noEffectReason?: string | null; surgeOnly?: "accuracy" | "pierce" | "accuracyPierce" | null; target?: { kind: string; id: string } | null; maxDamage?: number | null; blastTargets?: AttackTarget[] | null; cleaveTargets?: AttackTarget[] | null }[];
  /** 整个待选的来源（#1169）。等待方只在来源公开时收到；规则本身的询问（选武器、选攻击格）和旧存档没有。 */
  source?: ChoiceSource | null;
  placement?: { figureId: string; figureLabel: string; index: number; total: number; selectedCells: { x: number; y: number }[] } | null;
  /** 这个待选对应的攻击骰卡（#330），只发给选择方、且该方看得到这张卡时才有；嵌套攻击后可能指向更早的卡。 */
  rollId?: string;
  /** 轮末逐枚移动危险标记（#1060）时正在挪的那枚（tokens[].id），只发给选择方；换下一枚时更新，增援选格时没有。 */
  movingTokenId?: string | null;
  /** 这次选择是替哪枚棋子做的（#1215），只发给选择方；同名的有几枚时靠它在图上标出来。 */
  figureId?: string | null;
  /** 掷骰前的待选（攻击确认、选武器、选目标这些）说的是哪一次攻击。 */
  attack?: PendingAttack | null;
  /** 花电排了一组、买到一半有一项不能用了才重问（#1598）：从那一项起还没买的，按原来的先后。 */
  nextSurgeIds?: string[] | null;
  /** 这一问和紧跟着的那一问能一次答完（#1599），交的时候带 combined。只发给选择方，旧存档没有，照原来的问。 */
  combined?: { kind: "giveMovement" | "moveNow" | "counterattack" | "attackTarget"; prompt: string; options: NonNullable<ChoiceView["options"]>; figureId?: string | null; attack?: PendingAttack | null } | null;
  /** 开局选开放组时才有，只发给指挥官方；选项里只有一个“确认”，不能替玩家点。 */
  openGroups?: OpenGroupChoice | null;
};
export type ActionContext = {
  phase: ActionPhase;
  activeSeat: Seat | null;
  activationId: string | null;
  groupId: string | null;
  figureId: string | null;
  actionIndex: number;
  /** 开始激活时的基础行动数（含失去行动能力和任务限制，不含激活中追加的）；旧服务器没有。 */
  baseActions?: number;
  actionsLeft: number;
  movementPoints: number;
  strainMoveUses: number;
  /** 现在还能用疲劳补几点移动（次数、耐力、禁止移动都算过）；不能补是 0。 */
  strainMoveRemaining?: number;
  available: ActionOption[];
  /** 公开的目标互动，做得了做不了的都有。旧服务器没有。 */
  objectiveInteractions?: ObjectiveInteraction[] | null;
  /** 正在行动的棋子到每枚公开标记的格距，按整个物件占的格算。旧服务器没有。 */
  targetDistances?: Record<string, number> | null;
  waitingFor: Seat | null;
  /** 剧本部署窗口开着时由哪一方部署（#373，目前总是 p1），关窗时为 null；激活途中开的窗口也有。旧服务器没有。 */
  deploymentWindowSeat?: Seat | null;
  choice?: ChoiceView | null;
  /** 移动走到一半停下来等人选：从起点到现在走过的整条路，两席都有。没迈步、走完了、自己看不到时没有。 */
  pendingMovement?: Movement;
  /** 效果运行时发给控制方的提醒（如“需手动处理：……”），按 id 去重；只提醒，不挡操作。 */
  notices?: { id: string; text: string }[] | null;
};
