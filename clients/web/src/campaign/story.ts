// 战役剧本（故事书）前端用的数据形状，对应 docs/CONTRACT.md 第 11 节。
// 前端只用到展示和操作需要的字段；触发条件、动作、流程由后端执行，这里不建模。

import type { CampaignSide, ItemCategory, LogChange, MapDef, Resource, Seat, Tracker, UnitDef } from "../api/types";
import { zhName } from "../table/labels";

/** 剧情类文字：原文加可选中文，显示中文、悬停看原文，和内容包其他中文字段一样。 */
export type StoryText = { text: string; textZh?: string | null };

/**
 * 书里的一方：叫法，加上可选的阵营颜色、徽记图和背景图（内容包里的资源编号）。
 * 仓库只带通用的科幻军事样式，阵营的“原作味道”靠内容包在这里提供。
 */
export type StorySide = { name: string; nameZh?: string | null; color?: string | null; emblem?: string | null; background?: string | null };

export type StoryMissionKind = "intro" | "story" | "side" | "forced" | "finale";

/** 一本故事书。普通 GET 不发流程（flow）和开场（opening），前端也用不到：下一步能开什么看存档的 story.next。 */
export type Storybook = {
  id: string;
  name: string;
  nameZh?: string | null;
  /** 中文出处名；选英雄时和它同出处的单位排在最前。 */
  source?: string | null;
  intro: StoryText;
  /** p1 固定是指挥官方，p2 是英雄方。 */
  sides: Record<Seat, StorySide>;
  /** 公共背景图：选书卡片用；某一方没有自己的背景时也用它。 */
  background?: string | null;
  /** cardDefId 是这关的任务牌：只有战役自己的包里有，而且只标此刻看得到的几关（见 linkedMissions）。 */
  missions: { id: string; scenarioId: string; kind: StoryMissionKind; cardDefId?: string | null }[];
  /** 战役整备配置（契约第 12 节），没有就是不整备的书。 */
  preparation?: StoryPreparation | null;
};

/**
 * 整备用的牌堆：英雄职业（按单位）、指挥官方职业、商店（按档位）、议程套组。
 * 牌价用卡定义的 cost，单位由牌堆种类定：职业是经验值，商店是信用点，议程是影响力。
 */
export type PreparationDeck = {
  id: string;
  /** 牌堆显示名，可缺省；显示时 nameZh 优先。 */
  name?: string | null;
  nameZh?: string | null;
  kind: "heroClass" | "commanderClass" | "shop" | "agenda";
  currency: Resource;
  cardIds: string[];
  unitDefId?: string | null;
  /** 职业组：每张可买的牌要先有哪些同组的牌（英雄组按同一位英雄算）；缺省就没有前置。 */
  prerequisites?: Record<string, string[]> | null;
  tier?: string | null;
  startingCardIds?: string[] | null;
};
export type StoryPreparation = {
  decks: PreparationDeck[];
  agenda?: { setsToChoose: number; cardsPerSet: number; draw: number } | null;
  shop?: { drawPerTier: number; sellRoundUpTo: number; sellUnpricedFor: number } | null;
  /** 支线牌堆；没有就是英雄方在全部支线里挑的旧做法。 */
  sideDeck?: SideDeckConfig | null;
  /** 按出战英雄人数发的补偿牌（两人、三人队每人一张这类）：建档选人时就能看到，实际发牌由服务器在开局设置时做。 */
  startingAwards?: { heroCount: number; eachHeroCardIds: string[] }[] | null;
  /** 补给牌堆（第 12 节）：每领一个补给箱抽一张，结算时每箱给英雄方 creditsPerCrate 信用点。 */
  supply?: { cardIds: string[]; creditsPerCrate: number } | null;
};

/** 支线牌堆里的一张：哪张卡、对应书里的哪个任务。 */
export type SideDeckCard = { cardDefId: string; missionId: string };
/** 要挑的那组（绿色）的一张：allyKey 相同的是同一个盟友的牌，只能挑一张。 */
export type SideDeckOption = SideDeckCard & { allyKey?: string | null };
/**
 * 书上的支线牌堆配置：出战英雄的个人支线（红）、英雄方挑的（绿）、随机抽的（灰）洗成一堆，
 * 首关结算后翻 drawAfterFirst 张，之后每结算一场翻开的支线再翻 drawAfterSide 张。
 */
export type SideDeckConfig = {
  personal: (SideDeckCard & { heroUnitDefId: string })[];
  chosen: SideDeckOption[];
  random: SideDeckCard[];
  chooseCount: number;
  randomCount: number;
  drawAfterFirst: number;
  drawAfterSide: number;
  /** 威胁任务牌堆（#1204）：和支线分开翻，翻开期间指挥官方多一张奖励牌。 */
  threat?: { cards: ThreatCard[]; drawAfterFirst: number; drawAfterMissions?: Record<string, number> | null } | null;
};
/** 威胁任务的一张：没打掉之前 rewardCardDefId 那张牌归指挥官方。 */
export type ThreatCard = SideDeckCard & { rewardCardDefId: string };
/**
 * 存档里的支线牌堆（Campaign.preparation.sideDeck）。revealed 是翻开过的，双方都看得到；没翻的只给张数。
 * needsChoice 时英雄方要先挑绿色的，chooseOptions 只发给英雄方；挑完（或者不用挑）后端建堆，built 变 true。
 */
export type SideDeckState = {
  built: boolean;
  revealed: SideDeckCard[];
  remaining: number;
  needsChoice: boolean;
  chooseOptions?: SideDeckOption[] | null;
  threat?: { revealed: ThreatCard[]; remaining: number } | null;
};

/** 战役里持有的一张牌。英雄个人牌带 heroId，团队牌没有；visibility 为 owner 的只给持有方看（秘密议程）。 */
export type OwnedCard = {
  id: string;
  cardDefId: string;
  seat: Seat;
  heroId?: string | null;
  source: "starting" | "purchase" | "reward" | "manual";
  visibility: "all" | "owner";
  /** 关前整理转交过的物品记着最初持有的英雄（#245），服务器用来查职业牌重复购买，界面不用。 */
  acquiredForHeroId?: string | null;
  /** 改装装在哪件武器上（#274），值是武器的持有实例；开房成功时写入，下一关沿用。 */
  attachedToOwnedCardId?: string | null;
};
export type WeaponAttachment = { modificationOwnedCardId: string; weaponOwnedCardId: string };
/**
 * 关前整理方案（#245）：转交只列换了持有者的物品；留下的本关不上桌。
 * weaponAttachments（#274）是这一关要的完整改装列表：省略沿用存档里还有效的装配，空数组全部卸下。
 */
export type MissionLoadout = { transfers: { ownedCardId: string; heroId: string }[]; leftBehindCardIds: string[]; weaponAttachments?: WeaponAttachment[] | null };
/**
 * 可整理的物品（英雄个人持有的普通物品和带分类的奖励）、已存的方案和各类上限。只给英雄方，开任务前才有。
 * itemLimitGroup（#553）：同一组的物品每名英雄最多带 1 件；requiredForMission（#545）：本关必须由现在的英雄带上。
 */
export type MissionLoadoutView = {
  items: { ownedCardId: string; itemCategory?: ItemCategory | null; itemLimitGroup?: string | null; transferable: boolean; requiredForMission?: boolean }[];
  plan: MissionLoadout | null;
  limits: Record<ItemCategory, number>;
  /** 上一关开房时主动留下、现在仍持有且能留下的物品（#678）；玩家点“沿用上次留存”才填进草稿。没有就不给。 */
  lastLeftBehindCardIds?: string[] | null;
};

/**
 * 存档里的整备状态（Campaign.preparation），按本人座位投影。
 * 开局设置前只有 setupComplete=false，指挥官方另有可选的职业组和议程套组；
 * 整备进行中才有 status、shopOffers 和只给本人的 availableCardIds（职业牌、议程候选、商店里还能买的）。
 */
export type PrepTransaction = { kind: "buy" | "sell" | "undo"; cardDefId: string; ownedCardId: string; resource: Resource; heroId?: string | null; delta: number };
export type PreparationState = {
  setupComplete: boolean;
  commanderDeckIds?: string[] | null;
  agendaSetIds?: string[] | null;
  /** 开局要选几组议程，服务器给的数（只给指挥官方）。 */
  agendaSetsToChoose?: number | null;
  /** 整备按英雄方、指挥官方的顺序：正在整备的是 inProgress，排在后面的是 waiting。 */
  status?: Record<Seat, "waiting" | "inProgress" | "finished"> | null;
  /** searchOnly：任务结果检索单开的档位（#1158），只有检索出来的那一张，不算整档开放；省略即 false。 */
  shopOffers?: { tier: string; cardDefIds: string[]; searchOnly?: boolean }[] | null;
  availableCardIds?: string[] | null;
  /** 轮到本席、还在升级职业（#1252）：这时只能买职业牌，商店和议程还没抽。点“完成职业升级”或没有买得起的牌时变 false。 */
  classUpgradePending?: boolean;
  /** 本席有必须先处理的整备牌待选（story.choice，kind 为 campaign.preparation）：处理完之前买卖、撤销、完成整备都会被拒。 */
  choiceRequired?: boolean | null;
  /** 英雄方本轮第一笔物品购买能减多少信用点（整备牌往商店加牌时给的）；买过物品就不再给，撤销那笔又回来。 */
  firstShopDiscount?: number | null;
  /** 只给商店里某一张物品的减价（#1158），只给轮到自己的英雄方；和首笔减免叠加，最低 0。买下那张就不再给，撤销又回来。 */
  itemDiscount?: { cardDefId: string; amount: number } | null;
  /** 整备流水，不分轮。买、卖、撤销带 transaction：delta 是记入余额的增量（买为负、卖为正，撤销取反）。changes 写牌从哪到哪，旧记录没有。 */
  log?: { at: string; seat: Seat; text: string; transaction?: PrepTransaction | null; changes?: LogChange[] }[] | null;
  /** 书上配了支线牌堆才有。 */
  sideDeck?: SideDeckState | null;
  /** 关前整理物品（#245）：整备完、有任务可开、没有进行中的房间时才给英雄方。 */
  loadout?: MissionLoadoutView | null;
  /**
   * 本席现在能不能撤销上一笔买卖（#670），服务器按交易、待选、强制任务和余额判定。
   * 买卖、撤销、换手后用接口返回的存档，重进页面用读到的存档；旧服务器不给时按能撤处理，被拒照常显示原话。
   */
  canUndo?: boolean;
  /**
   * 商店里在售的改装现在能装在谁的哪件武器上（#679），按改装的牌定义 ID 给 {英雄, 武器持有实例}；只给英雄方。
   * 只列同类型、有空槽、特性不和已装改装重复的武器。候选为空也能买，买了先暂存。
   */
  shopModificationTargets?: Record<string, { heroId: string; weaponOwnedCardIds: string[] }[]> | null;
};

/** 目标：属于哪一方，audience 缺省时只给所属一方看（后端已按座位过滤）。 */
export type Objective = StoryText & { id: string; seat: Seat; audience?: "all" | Seat | null; counts?: ObjectiveCount[] | null };
/** 公开目标里数得出来的一样：现在几个，要到几个。direction 是还要多（up）还是要少（down）；够了 missing 是 0。 */
export type ObjectiveCount = {
  kind: string;
  label: string;
  current: number;
  target: number;
  op: "lte" | "gte" | "eq";
  direction: "up" | "down";
  missing: number;
  seat?: Seat;
  regionLabel?: string;
  trackerId?: string;
  tokenIds?: string[];
  figureIds?: string[];
};

/** 剧本里的门：一扇门可以占几条门边，开关时整扇一起动。可攻击的门带 health、damage，锁着的带 locked。 */
export type StoryDoor = {
  id: string;
  edgeIds: string[];
  name?: string | null;
  nameZh?: string | null;
  locked?: boolean;
  health?: number | null;
  damage?: number;
  /** 打满伤害后留在原地（#404）。 */
  incapacitated?: boolean;
  /** 哪几方能用互动开这扇门（#179），服务器给的是已经按门组和门边合并后的结果。 */
  openSeats?: Seat[] | null;
};

/** 剧本里的区域：有 deployment 的是部署区，seat 是哪一方的，active 是开局时启不启用。 */
export type StoryRegion = {
  id: string;
  name: string;
  nameZh?: string | null;
  cells: [number, number][];
  deployment?: { seat: Seat; active: boolean } | null;
};

/** 一次任务里换上来的整张地图（第 11 节扩展书补充）。开局阶段固定叫 initial，用场景本身的地图。 */
export type StoryMapStage = { id: string; map: MapDef; regions?: StoryRegion[] | null; doors?: StoryDoor[] | null };

/** 剧本里写好的一个结局。rewards 只是这个结局自带的，任务、路线另给的不在里面。 */
export type ScriptResult = { id: string; winner: Seat | null; story: StoryText; when?: ScriptCondition | null; mode?: "auto" | "manual" | null; rewards?: ScriptReward[] | null };

/** 剧本条件（契约第 11 节的 StoryCondition），只列写成文字用到的字段。 */
export type ScriptCondition = {
  type: string;
  conditions?: ScriptCondition[] | null;
  condition?: ScriptCondition | null;
  timing?: string | null;
  rounds?: number[] | null;
  roundOffset?: number | null;
  eventId?: string | null;
  doorId?: string | null;
  state?: string | null;
  count?: number | null;
  refs?: string[] | null;
  adjacentToRefs?: string[] | null;
  defId?: string | null;
  reason?: string | null;
  seat?: string | null;
  passed?: boolean | null;
  minCount?: number | null;
  nearby?: { distance: number; figure?: { seat?: string | null; unitDefId?: string | null } | null } | null;
  regionId?: string | null;
  within?: number | null;
  id?: string | null;
  op?: string | null;
  value?: number | string | null;
  stageId?: string | null;
  target?: { kind: string; ref?: string | null; doorId?: string | null } | null;
  selector?: {
    groupRef?: string | null;
    unitDefId?: string | null;
    seat?: string | null;
    heroes?: boolean | null;
    match?: string | null;
    heroRole?: string | null;
    carryingRef?: string | null;
    claimedRef?: string | null;
    onMap?: boolean | null;
    wounded?: boolean | null;
    mobile?: boolean | null;
  } | null;
};

/** 剧本里写的一条奖励（契约第 11 节的 Reward），只列结束任务的列表用到的字段。 */
export type ScriptReward = {
  seat: Seat;
  kind: "value" | "item" | "note" | "agendaDraw" | "earnedVillain";
  name: string;
  nameZh?: string | null;
  amount?: number | null;
  unit?: "fixed" | "perHero" | "eachHero" | "perTrackerStep" | null;
  trackerId?: string | null;
  step?: number | null;
  when?: RewardWhen | null;
  text?: string | null;
  textZh?: string | null;
  optionalAgendaDraw?: boolean | null;
};
type RewardWhen = { type: string; storybookId?: string | null; condition?: RewardWhen | null };

/**
 * 指挥官方收到的完整剧本里，前端用到的部分：结束条件（人工裁定用）、开局提示，
 * 以及换图要用的事件动作和后续地图（第一个动作是 map.switch 的手动事件就是换图事件）。
 */
export type MissionScript = {
  results: ScriptResult[];
  setup?: {
    instructions?: StoryText | null;
    groups?: { ref: string; unitDefId: string }[] | null;
    trackers?: { id: string; name?: string | null; nameZh?: string | null }[] | null;
  } | null;
  /** 开局标记的编号和叫法（后端待办，没进来前触发条件里只写“任务标记”）。 */
  tokens?: { ref: string; defId: string; name?: string | null; nameZh?: string | null }[] | null;
  doors?: StoryDoor[] | null;
  events?: ScriptEvent[] | null;
  /** 开局阶段（initial）的区域；换过图后看 mapStages 里当前阶段的。 */
  regions?: StoryRegion[] | null;
  mapStages?: StoryMapStage[] | null;
};

/** 数字，或按某个计数的几倍算。 */
export type ScriptAmount = number | { trackerId: string; multiplier?: number | null };

/** 事件动作里界面用到的字段。 */
export type ScriptAction = NonNullable<ScriptEvent["actions"]>[number];

/** 剧本里写好的一条事件。audience 是 only:p2 的连指挥官方也要瞒住。 */
export type ScriptEvent = {
  id: string;
  name?: string | null;
  nameZh?: string | null;
  when?: ScriptCondition | null;
  repeat?: "once" | "perRound" | "eachMatch" | null;
  mode?: "auto" | "manual" | null;
  audience?: string | null;
  story?: StoryText | null;
  hint?: StoryText | null;
  choice?: { seat: Seat; options: string[]; optional?: boolean | null } | null;
  /**
   * offsetRegionId（#459）：只平移完整占格都在这个区域里的棋子和格子在区域里的标记物，区域按换图前的阶段算。
   * stowTokensInRegionId：这个区域里没人拿着的标记物换图时收起。departingRegionId + factionAdjustments（#619）：
   * 占格碰到离场区域的棋子按阵营先受伤害和疲劳；ownerAdjustments（#701）改按棋子控制座位，两种只配一种。
   * departingLandingRegionId（#701）：离场棋子的完整底座要落在目标阶段的这个区域里。nearestLanding（#619）：默认落点放不下时就近找格子。
   * offsetRotation（#1144）：和 offsetRegionId、offset 一起用，区域里的对象先转 90 度（正是顺时针）再平移。
   */
  actions?: {
    type: string;
    /** 这个动作给谁看，规则同事件的 audience。 */
    audience?: string | null;
    stageId?: string | null;
    reset?: boolean | null;
    offset?: [number, number] | null;
    offsetRegionId?: string | null;
    offsetRotation?: 90 | -90 | null;
    stowTokensInRegionId?: string | null;
    departingRegionId?: string | null;
    factionAdjustments?: Record<string, { damage: number; strain: number }> | null;
    ownerAdjustments?: Record<string, { damage: number; strain: number }> | null;
    departingLandingRegionId?: string | null;
    nearestLanding?: boolean | null;
    groupRef?: string | null;
    ref?: string | null;
    /** object.set：改标记或门的生命、防御、上锁。 */
    target?: { kind: string; ref?: string | null; doorId?: string | null } | null;
    attackable?: { health?: number | null; defense?: { block?: number | null; dice?: string[] | null } | null } | null;
    healthDelta?: ScriptAmount | null;
    /** door.set、region.setActive。 */
    doorId?: string | null;
    regionId?: string | null;
    active?: boolean | null;
    /** tracker.adjust：id 是哪个计数。 */
    id?: string | null;
    delta?: ScriptAmount | null;
    /** 部署类动作从哪儿上场。 */
    placement?: { origin?: { kind: string; regionIds?: string[] | null; cell?: [number, number] | null; ref?: string | null } | null } | null;
    defId?: string | null;
    name?: string | null;
    nameZh?: string | null;
  }[] | null;
};

/** 一条已经揭示的剧情事件：标题、剧情文字和这次自动做了什么。 */
export type StoryEvent = {
  id: string;
  /** 触发时的操作序号，用来判断“新触发的”。 */
  seq: number;
  title: StoryText;
  text?: StoryText | null;
  /** 自动动作的中文摘要，一条一行。 */
  actions: string[];
  /** 只有这一方看得到（#1203）；双方都看得到的不带。 */
  onlySeat?: Seat | null;
};

/** 平台判断不了、要指挥官方点一下才触发的事件。只发给指挥官方。 */
/** tokenLandings：手动换图事件里剧本给在场标记物定的落点（#713），键是桌面标记实例 ID；只发给指挥官方，没有就省略。 */
export type PendingEvent = { id: string; title: StoryText; hint: StoryText; tokenLandings?: Record<string, { x: number; y: number }> | null };

/**
 * 结束时后端算好的结算预填：sides 是双方结算后的完整资料，直接放进结算弹窗；
 * notes 是要玩家自己定的事（选谁拿、延后生效之类）的说明文字。
 */
/**
 * campaignVersion 是算这份预填时存档的版本，结算草稿从它出发就带它。
 * 启用整备的存档另有 cardGrants（发牌）和 resourceGrants（加余额）：带 chooseHero 的由提交结算的人选给哪位英雄，
 * 其余的去向已定。不用选人的余额已经算进 sides 里的余额行。
 */
export type RewardPreview = {
  sides: Record<Seat, CampaignSide>;
  notes?: string[] | null;
  /** 奖励从哪来、怎么算的（#263），比如每名英雄多少、几个人；私有的已按座位过滤。 */
  calculations?: RewardCalculation[] | null;
  /** 这次结算要永久加入指挥官方取得名单的单位定义（#862），只发给指挥官方。 */
  earnedVillainUnitDefIds?: string[] | null;
  campaignVersion?: number;
  cardGrants?: CardGrant[] | null;
  resourceGrants?: ResourceGrant[] | null;
  /** 下次整备多抽的议程，一笔一行；私有的已按座位过滤，没有就省略。 */
  agendaDrawGrants?: AgendaDrawGrant[] | null;
};
/** label 是来由的短名，没有就省略；optional 是到时候可以不抽。 */
export type AgendaDrawGrant = { seat: Seat; amount: number; label?: string | null; optional?: boolean | null };
export type RewardCalculation = { text: string };
/** deferred：选了延后，这次不入账，下一场任务结算时再出现；mayDefer：可以延后（服务器在奖励待选里给“延后”）；note：这张牌怎么发的说明，notes 里也有同一句，旧存档没有。 */
export type CardGrant = { id: string; cardDefId: string; count: number; seat: Seat; heroId?: string | null; chooseHero?: boolean | null; deferred?: boolean | null; mayDefer?: boolean | null; options?: string[] | null; note?: string | null };
/** label 是这项奖励的叫法（如“补给箱”）；editable 的金额结算时可以改，用 resourceAmounts 提交。 */
export type ResourceGrant = {
  id: string;
  resource: Resource;
  amount: number;
  seat: Seat;
  heroId?: string | null;
  chooseHero?: boolean | null;
  label?: string | null;
  editable?: boolean;
  deferred?: boolean | null;
  mayDefer?: boolean | null;
  /** 补给箱这一行才有：领了几箱。结算时改金额不改箱数；旧记录没有。 */
  crateCount?: number | null;
};
/** 结算时改过的奖励金额。 */
export type ResourceAmount = { grantId: string; amount: number };
/** 结算时提交的奖励去向。 */
export type RewardRecipient = { grantId: string; heroId: string };

export type SkippedStep = { stepId: string; by: Seat; afterTasks: number; story?: StoryText | null };

/** winner 为 null 是没有单一胜方的共同结局。epilogue 是战役走到这一步的尾声，after 是下一任务前的整备提示。 */
export type MissionResult = {
  id: string;
  winner: Seat | null;
  /** 因为哪一条结束的：到回合上限、英雄全部负伤或退出、达成目标。手动结束、分不清或不能公开时没有。 */
  reason?: "roundLimit" | "heroesWounded" | "objective" | null;
  /** 判定时记下的一句原因，比 reason 具体（谁被击败、哪条没完成）；旧记录、分不清时没有。 */
  reasonText?: string;
  story: StoryText;
  epilogue?: StoryText | null;
  after?: StoryText | null;
  rewardPreview?: RewardPreview | null;
};

/** 任务房间里的剧本状态（TableView.story）。英雄方只收到已揭示的部分；script 往下几项只有指挥官方有。 */
export type StoryState = {
  storybookId: string;
  missionId: string;
  /** 这场战役打到第几场（从 1 数，支线也算），简报上用。星图上的“任务几”只数剧情关，两个数对不上，所以叫法分开。 */
  missionNo: number;
  briefing: StoryText;
  /** 故事书的开场，只在第一个任务有。 */
  opening?: StoryText | null;
  /** 当前能看到的目标，含后来事件公布的。 */
  objectives: Objective[];
  /** 这一关最晚打到第几轮结束；本席按目标可见范围不该知道时没有。 */
  roundLimit?: number | null;
  /** 英雄全部负伤本身会不会让指挥官方赢。false 时负伤几位和胜负无关；旧服务器不带。 */
  hasAllHeroesWoundedEnding?: boolean;
  /** 倒下就输的那枚棋子，双方都看得见且只有一枚时才有。 */
  protectedFigureId?: string;
  /**
   * 各方离赢还差多少，服务器按结局条件算；算不成数量的、本席看不到的不发。
   * 数计数器的带 trackerId。数标记的带 tokenIds，只有还在地上的几个，全没了是空的；还认不出是哪几个时不带。
   */
  progress?: { objectiveId?: string | null; seat: Seat; label: StoryText; done: number; total: number; trackerId?: string; tokenIds?: string[] }[] | null;
  events: StoryEvent[];
  /** 指挥官方用效果提前公开的事件（#705）：text 是写给双方的触发条件和规则，事件本身照常等自己的触发条件。 */
  revealedEvents?: { id: string; seq: number; title: StoryText; text: StoryText }[] | null;
  doors: StoryDoor[];
  result?: MissionResult | null;
  script?: MissionScript | null;
  pending?: PendingEvent[] | null;
  /** 这一局领到的物资箱：总数和各英雄领的；任务结束才换成信用点。一箱没领过就没有，旧房间只有总数。 */
  supplyCrates?: { total: number; byHero: Record<string, number>; /** 每一箱开出了什么，按先后；旧服务器没有。 */ opened?: { heroId: string; cardId: string; used?: boolean }[] } | null;
  /** 开局摆不下、要指挥官方手动处理的说明。 */
  setupNotes?: string[] | null;
  /** 当前启用的区域 ID，只发给指挥官方。 */
  activeRegions?: string[] | null;
  /** 本任务这一方不能自己加进阵容的单位定义编号（#215），只发自己座位的；剧本布置和剧情部署不受它限制。 */
  rosterExclusions?: string[] | null;
  /** 当前地图阶段里启用的部署区，双方都发（后端待办，没进来前为空）。 */
  deployRegions?: StoryRegion[] | null;
  /** 有地图阶段的任务才发：当前是哪个阶段，双方都有。 */
  mapStageId?: string | null;
  /**
   * 激活中的英雄这时能放门或开门才发，只给英雄方（#768）。edgeIds 是能放门的起始边，一扇门从起始边往右（h）或往下（v）
   * 连 edgeCount 条边；doorIds 是能打开收回的已放置门（在 doors 里）。放门、开门各受 strainCost 点疲劳，每次激活限一次。
   */
  doorPlacement?: { edgeCount: number; strainCost: number; edgeIds: string[]; doorIds: string[] } | null;
};

export type CampaignHero = { id: string; unitDefId: string; name: string; nameZh?: string | null };

/** 战役存档里和故事书有关的部分（Campaign.story），只发给已绑定座位的参与者。 */
export type CampaignStory = {
  storybookId: string;
  /** 正在打的任务（有进行中的房间时）。 */
  active: string | null;
  /** 打过的任务，按顺序。 */
  played: { missionId: string; winner: Seat | null; status: "settled" | "abandoned" }[];
  /** 下一步能开的任务；选关时是几个，由 choicesBy 那方开。 */
  next: string[];
  choicesBy?: Seat | null;
  /**
   * 登记过的支线候选：没登记时不发；登记了 next 就只剩这几个。
   * 登记的都不能打了时是空数组，和“没登记”不一样，要能放宽回全部。
   */
  sideChoices?: string[] | null;
  /**
   * 跳过的可选任务，按发生顺序；没跳过时不发。by 是跳过的一方，
   * afterTasks 是跳过时已有几条任务记录（含放弃的），任务记录里按它插进去。story 是跳过了才读的那段剧情。
   */
  skipped?: SkippedStep[] | null;
  /** 当前能跳过的节点：只发给有权跳过的那一方，提交 story/skip 时原样带上。 */
  skippableStepId?: string | null;
  campaignWinner?: Seat | null;
  /** 两个座位有没有人绑定。 */
  seats: Record<Seat, boolean>;
  /** 自己绑定的座位。 */
  you: Seat;
  packageVersion: number;
  heroes: CampaignHero[];
  /** 指挥官议程加进来的支线：也在 next 里，但由英雄方（p2）开房；没有时不发。 */
  agendaSideMissionIds?: string[] | null;
  /** 已确认加入任务的议程牌（持有牌实例 ID），只含本座位看得到的。 */
  resolvedAgendaCardIds?: string[] | null;
  /**
   * 没有进行中的房间时下一步是什么（E2）：mission 固定下一关、forced 强制任务、choice 分支、epilogue 战役结束。
   * 固定和强制任务照旧用 next[0] 开房。
   */
  nextKind?: "mission" | "forced" | "choice" | "epilogue" | null;
  /** 分支待选（整备完成后，或打完一关当场定下一关）：指定座位收到提示和选项（mission:<任务> 或 skip），另一方只有 optionCount。 */
  choice?: {
    id?: string;
    kind?: string;
    prompt?: string;
    optionCount: number;
    options?: { id: string; label: string }[];
    /** 议程排序待选（#338）时已选好的放回顺序，第一项在牌堆最上面；只给指挥官方，只在排序期间有。 */
    agendaReturnOrder?: { cardDefId: string; label: string }[] | null;
  } | null;
  /** 另一方在选时，是哪一方。 */
  waitingFor?: Seat | null;
  /** 打完上一关时已经定下、还没轮到的剧情关：双方都有，轮到它时在 next 里。 */
  reservedMissionId?: string | null;
  /** 还要先打的强制任务，按顺序。 */
  forcedQueue?: string[] | null;
  /** 战役结束的尾声。 */
  epilogue?: StoryText | null;
};

/**
 * 正在当场定下一关（关末选关）：选完才开始整备，这期间整备接口一律 409。
 * 选的一方看待选编号；另一方只拿到选项数，靠“下一步是空的、也没有 nextKind”和整备完成后的选关分开。
 */
export const reserving = (story: CampaignStory | null | undefined) =>
  Boolean(story?.choice && (story.choice.id ? story.choice.id.startsWith("reserve:") : !story.nextKind && story.next.length === 0));

/** 服务器此刻会给哪几关标上任务牌：正在打的、已经定下的下一关、本席能选的。一变就要重读战役的包，牌面才跟得上。 */
export const linkedMissions = (story: CampaignStory): string =>
  [story.active, ...(story.choicesBy ? [] : story.next), ...(story.choice?.options ?? []).map((o) => /^mission:(.+)$/.exec(o.id)?.[1])].filter(Boolean).join();

/**
 * 桌面上要标出的部署区：当前地图阶段里启用的。后端发了 deployRegions 就用它；
 * 没发时指挥官方能从剧本和 activeRegions 自己算，英雄方算不出来返回 null。
 */
export function openDeployRegions(story: StoryState): StoryRegion[] | null {
  if (story.deployRegions) return story.deployRegions;
  if (!story.script || !story.activeRegions) return null;
  const active = new Set(story.activeRegions);
  return stageRegions(story).filter((r) => r.deployment && active.has(r.id));
}

/** 当前地图阶段的全部剧本区域：没换过图就是开局那张图的。 */
export function stageRegions(story: StoryState): StoryRegion[] {
  const script = story.script;
  const stageId = story.mapStageId ?? "initial";
  return (stageId === "initial" ? script?.regions : script?.mapStages?.find((m) => m.id === stageId)?.regions) ?? [];
}

/** 剧情文字的显示：有中文用中文。 */
export const storyZh = (t: StoryText | null | undefined) => t?.textZh?.trim() || t?.text || "";
/** 认一条目标：剧本常沿用原编号换内容，连文字一起比。 */
export const goalKey = (o: Objective) => `${o.id}\t${storyZh(o)}`;
/** 悬停提示原文：显示的是中文时才有。 */
export const storyOrig = (t: StoryText | null | undefined) => (t?.textZh?.trim() && t.textZh.trim() !== t.text ? t.text : undefined);

const DIGITS = "零一二三四五六七八九";
/** 1～99 写成中文数字（第三章、第十二回合）；超出范围照写阿拉伯数字。 */
export function cn(n: number): string {
  if (!Number.isInteger(n) || n <= 0 || n >= 100) return String(n);
  if (n < 10) return DIGITS[n];
  const tens = Math.floor(n / 10);
  const ones = n % 10;
  return (tens > 1 ? DIGITS[tens] : "") + "十" + (ones ? DIGITS[ones] : "");
}

/** 一方在这本书里的名字；没有故事书时用战役座位名。 */
export const sideName = (book: Storybook | null | undefined, seat: Seat) =>
  book ? book.sides[seat].nameZh?.trim() || book.sides[seat].name : seat === "p1" ? "指挥官" : "英雄方";

export const bookName = (book: Storybook) => book.nameZh?.trim() || book.name;

/** 结算预填比存档当前资料多了什么：数值写增减（+20），物品写件数变化。任务结束的揭晓上用。 */
/** 结算奖励里永久取得的单位（#862）：和数值、物品写在同一张明细里，一个单位一行。内容包里没有的按编号写。 */
export function earnedLines(unitDefIds: string[] | null | undefined, units: UnitDef[]): { label: string; delta: string }[] {
  return (unitDefIds ?? []).map((id) => {
    const u = units.find((x) => x.id === id);
    return { label: u ? zhName(u) : id, delta: "永久取得" };
  });
}

export function rewardLines(before: CampaignSide, after: CampaignSide): { label: string; delta: string }[] {
  const key = (e: { name: string; group?: string | null }) => `${e.group ?? ""}\u0000${e.name}`;
  const label = (e: { name: string; group?: string | null }) => (e.group ? `${e.group} ${e.name}` : e.name);
  const sign = (n: number) => (n > 0 ? `+${n}` : String(n));
  const out: { label: string; delta: string }[] = [];
  const values = new Map(before.values.map((v) => [key(v), v.value]));
  const gain = (v: { name: string; group?: string | null; value: number }) => v.value - (values.get(key(v)) ?? 0);
  const shared = new Set<string>();
  for (const v of after.values) {
    const d = gain(v);
    if (!d) continue;
    // 每名英雄同一项拿得一样多时只写一行：四名英雄各写一行会把确认按钮上面的明细挤出屏幕。
    const same = v.heroId ? after.values.filter((x) => x.heroId && x.name === v.name) : [];
    if (same.length > 1 && same.every((x) => gain(x) === d)) {
      if (!shared.has(v.name)) out.push({ label: `每名英雄 ${v.name}`, delta: sign(d) });
      shared.add(v.name);
    } else out.push({ label: label(v), delta: sign(d) });
  }
  const items = new Map(before.items.map((v) => [key(v), v.count]));
  for (const v of after.items) {
    const d = v.count - (items.get(key(v)) ?? 0);
    if (d) out.push({ label: label(v), delta: d > 0 ? `+${d} 件` : `${d} 件` });
  }
  return out;
}

/** 奖励的条件：是哪本故事书的，前端就能判断；别的（谁还在场、救出几个）要等服务器结算，返回 null。 */
function rewardApplies(when: RewardWhen, storybookId: string): boolean | null {
  if (when.type === "storybook") return when.storybookId === storybookId;
  if (when.type !== "not" || !when.condition) return null;
  const inner = rewardApplies(when.condition, storybookId);
  return inner === null ? null : !inner;
}

/**
 * 结局自带的奖励写成短句，叫法和单位跟结算页的明细（rewardLines、earnedLines）一样，数量按现在的英雄人数和计数算。
 * 服务器结算时才知道给不给的写“最多”；同一项分几条按条件给的加成一句。
 */
export function resultRewards(rewards: ScriptReward[] | null | undefined, at: { storybookId: string; heroes: number; trackers: Tracker[] }): Record<Seat, string[]> {
  const rows: { seat: Seat; label: string; maybe: boolean; amount: number; unit: string }[] = [];
  const out: Record<Seat, string[]> = { p1: [], p2: [] };
  for (const r of rewards ?? []) {
    const applies = r.when ? rewardApplies(r.when, at.storybookId) : true;
    if (applies === false) continue;
    const maybe = applies === null || r.optionalAgendaDraw === true;
    if (r.kind === "note") {
      out[r.seat].push(r.textZh?.trim() || r.text || zhName(r));
      continue;
    }
    if (r.kind === "earnedVillain") {
      out[r.seat].push(`${zhName(r)} ${maybe ? "可能" : ""}永久取得`);
      continue;
    }
    const tracker = Math.max(0, at.trackers.find((t) => t.id === r.trackerId)?.value ?? 0);
    const times = r.unit === "perHero" ? at.heroes : r.unit === "perTrackerStep" ? Math.floor(tracker / (r.step ?? 1)) : 1;
    const amount = (r.amount ?? 0) * times;
    if (!amount) continue;
    const label = r.unit === "eachHero" ? `每名英雄 ${zhName(r)}` : zhName(r);
    const unit = r.kind === "item" ? " 件" : r.kind === "agendaDraw" ? " 张" : "";
    const row = rows.find((x) => x.seat === r.seat && x.label === label && x.maybe === maybe && x.unit === unit);
    if (row) row.amount += amount;
    else rows.push({ seat: r.seat, label, maybe, amount, unit });
  }
  for (const x of rows) out[x.seat].push(`${x.label} ${x.maybe ? "最多 " : ""}${x.amount > 0 ? "+" : ""}${x.amount}${x.unit}`);
  return out;
}

/** 每个结局的摘要：平时用第一段。同一方有几项第一段相同时，改用第一处不同的那一段；没有不同的段就还是第一段（RE-027）。 */
export function resultSummaries(results: ScriptResult[]): string[] {
  const texts = results.map((r) => storyZh(r.story).split(/\n+/));
  return texts.map((mine, i) => {
    const same = texts.filter((t, j) => results[j].winner === results[i].winner && t[0] === mine[0]);
    return mine.find((p, n) => same.some((t) => t[n] !== p)) ?? mine[0];
  });
}
