import { useCallback, useEffect, useRef, useState } from "react";
import { api, ApiError, conflictCampaign, type PrepAction } from "../api/rest";
import type { Campaign, CampaignSides, CampaignTask, ContentPackage, RecoveredSeat, RoomSummary, Seat } from "../api/types";
import { origName, zhName } from "../table/labels";
import { usePages } from "../table/skin";
import { Statuses } from "../table/Words";
import { useAttention } from "../ui/attention";
import { MuteButton } from "../ui/sound";
import { campaignSeatLabel, cleanSides, SideEditor, sideChanges } from "./SideEditor";
import { boughtItemsThisRound, cardIndex, discountedBuys, editLoadout, EffectChoice, heroName, Holdings, LoadoutPanel, plainSide, PrepRound, PrepSetup, withLedger, type AdjustBody, type LoadoutDraft } from "./Preparation";
import { SideDeckChoice, SideDeckStrip } from "./SideDeck";
import { MissionPicks } from "./MissionFace";
import { MissionPick } from "./MissionPick";
import { DROPPED, openingOrder } from "./nextStep";
import { Journey, Sides } from "./StoryCampaign";
import { Paras, skin, SkipTale, useSeatPalette } from "./StoryParts";
import { bookName, earnedLines, linkedMissions, reserving, sideName, storyZh, type MissionLoadout, type SkippedStep, type Storybook } from "./story";
import { Upgrade, upgradeOpen } from "./Upgrade";
import { Loadout } from "./Loadout";
import { mountList, mountsOf, readWish, withWish, writeWish, type Wish } from "./mounts";
import { CommanderOpening, SideDeckOpening } from "./Opening";
import type { Picks } from "./PickTable";
import { CodeEntry, SeatCode, SeatMoved } from "./SeatCode";
import { goSeat, seatHash } from "./recovery";
import { Shop, shopOpen } from "./Shop";
import { onCampaignVersion } from "./versionPing";
import { campaignWaits, choosingIn, type ActiveChoice } from "./activeChoices";

const SEATS: Seat[] = ["p1", "p2"];
/** 两个人各开一页，对方开任务、结算、改资料都要自己冒出来；存档很小，几秒读一次就够。 */
const POLL_MS = 4000;
/** 页面藏着时几次才读一次：轮到自己整备要能提醒，但不用那么勤。 */
const HIDDEN_EVERY = 5;
/** 英雄方正在关前整理物品时，指挥官方那边写的话。 */
const EDITING = "英雄正在整理装备";
/** 断线或代理报 5xx，服务器没给说法：别把一句英文甩给玩家（ZS-041）。 */
const noAnswer = (e: unknown) => e instanceof TypeError || (e instanceof ApiError && e.status >= 500 && !e.body?.error);
const same = (a: unknown, b: unknown) => JSON.stringify(a) === JSON.stringify(b);

/** 草稿和它依据的存档。base 是开始改时存档的样子，用来分清哪部分是自己改的。 */
type Edit = { name: string; sides: CampaignSides; base: { name: string; sides: CampaignSides } };
const fresh = (c: Campaign): Edit => ({ name: c.name, sides: c.sides, base: { name: c.name, sides: c.sides } });
/** 对方在自己改着的那一方上动过的地方（比如结算了任务），按座位记下改了什么。 */
type Clash = Partial<Record<Seat, string[]>>;

/** 自己这一方改没改过：整备的余额行不归草稿管（只有整备接口能改），比较时不算。 */
const sideDirty = (e: Edit, seat: Seat) => !same(plainSide(e.sides[seat]), plainSide(e.base.sides[seat]));

/**
 * 把草稿挪到最新存档上：自己没动的部分跟着最新的走，动过的留着。
 * 动过的一方在存档里也被改了，就记进 clash，草稿照留、base 换成最新的，玩家核对完再存一次就按自己的存。
 * 余额行总跟着最新存档走，自己买卖改了余额不算对方改过。
 */
function rebase(e: Edit, c: Campaign): { edit: Edit; clash: Clash } {
  const clash: Clash = {};
  const sides = { ...e.sides };
  for (const seat of SEATS) {
    if (!sideDirty(e, seat)) sides[seat] = c.sides[seat];
    else {
      sides[seat] = withLedger(plainSide(e.sides[seat]), c.sides[seat]);
      const base = plainSide(e.base.sides[seat]);
      const now = plainSide(c.sides[seat]);
      if (!same(now, base)) clash[seat] = sideChanges(base, now);
    }
  }
  return { edit: { name: e.name === e.base.name ? c.name : e.name, sides, base: { name: c.name, sides: c.sides } }, clash };
}

/**
 * 战役存档页：两方资料（任务之间可以改）、开下一个任务、任务记录。
 * 任务进行中时资料只读，结算在桌面上做。
 * 按故事书走的战役，开任务的地方换成任务旅程，两方用书里的叫法，每人只改自己这一方。
 * 页面开着时几秒读一次存档，对方开了任务或改了资料会自己更新；没存的草稿不被冲掉。
 * 还没入座的人打开链接会被后端挡住（403），这时等对方开任务，房间一出现就给进房间的按钮。
 * 启用整备的书（契约第 12 节）：指挥官方先做开局设置；任务结算后双方各自整备，都完成了才能开下一个任务。
 * 两方资料上面列各自的余额和持有的牌，余额只能通过整备的买卖和修正改。
 * 配了支线牌堆的书：牌堆摆在星图下面；要英雄方挑支线时先挑，建好堆才能开第一关。
 */
/**
 * 回看失败（#664）：LiveTable 进不了已结算的房间时记下原因再跳回存档页，这里在那条任务记录上写出来。
 * 放 sessionStorage 只为跨一次跳转，存档页读到本存档的就删，别的标签页、别的存档不受影响。
 */
const REVIEW_FAILURE = "tactable.review-failure";
export function reviewFailed(campaignId: string, roomId: string, reason: string) {
  sessionStorage.setItem(REVIEW_FAILURE, JSON.stringify({ campaignId, roomId, reason }));
}
function takeReviewFailure(campaignId: string): { roomId: string; reason: string } | null {
  try {
    const v = JSON.parse(sessionStorage.getItem(REVIEW_FAILURE) ?? "null") as { campaignId: string; roomId: string; reason: string } | null;
    if (v?.campaignId !== campaignId) return null;
    sessionStorage.removeItem(REVIEW_FAILURE);
    return v;
  } catch {
    return null;
  }
}

/** 席位换到别的设备后整页卸掉：存档、草稿、轮询都不留。输码坐回来再从头读。 */
export function CampaignPage(props: { campaignId: string; invite?: boolean }) {
  const [moved, setMoved] = useState(false);
  if (moved) return <SeatMoved campaignId={props.campaignId} onSeated={(r) => goSeat(r) || setMoved(false)} />;
  return <SavedCampaign {...props} onMoved={() => setMoved(true)} />;
}

function SavedCampaign({ campaignId, invite, onMoved }: { campaignId: string; invite?: boolean; onMoved: () => void }) {
  const [campaign, setCampaign] = useState<Campaign | null>(null);
  const [reviewFailure] = useState(() => takeReviewFailure(campaignId));
  const [edit, setEdit] = useState<Edit | null>(null);
  const [loadoutDraft, setLoadoutDraft] = useState<LoadoutDraft | null>(null);
  const [clash, setClash] = useState<Clash>({});
  // 读存档被挡住时是这个战役正开着的房间（可能还没有），否则是 null。
  const [waiting, setWaiting] = useState<RoomSummary[] | null>(null);
  const [pkg, setPkg] = useState<ContentPackage | null>(null);
  // 内容包没读到的原因，和 notice 分开放：补读到了只清这一条。pkgLost 给轮询看，补读一次就放下，再失败再记。
  const [pkgError, setPkgError] = useState<string | null>(null);
  const [pkgTry, setPkgTry] = useState(0);
  const pkgLost = useRef(false);
  const [scenarioId, setScenarioId] = useState("");
  const [busy, setBusy] = useState(false);
  // 连点"开始任务"会建出两个房间；busy 要等重渲染，用 ref 当场挡住。
  const lock = useRef(false);
  // 本页每写一次加一；写之前发出的轮询结果作废，免得把刚存的又盖回旧的。
  const epoch = useRef(0);
  // 轮询在定时器里跑，读当前的存档和草稿要走 ref。
  const now = useRef({ campaign, edit });
  now.current = { campaign, edit };
  // 只放出错信息；保存成功看按钮上的"已保存"。
  const [notice, setNotice] = useState<string | null>(null);
  // 存档一次都没读到的原因，单独放：读到了就清，不碰别的提示。
  const [readError, setReadError] = useState<string | null>(null);
  const [joining, setJoining] = useState(false);
  const screens = usePages();
  // 从升级屏、选关屏回来看整张战役页：记着是在哪一步离开的，走到下一步又会自己摆出来。
  const [aside, setAside] = useState<string | null>(null);
  // 关前整理屏：null 是还没碰过（有人带多了就自己摆出来），离开这一步又归零。
  const [gearing, setGearing] = useState<boolean | null>(null);
  // 开局组牌挑到一半的：回战役页看一眼再进来还在。
  const [picks, setPicks] = useState<Picks>({});
  const [, setSkipsRead] = useState(0);

  /** 收下一份最新存档：草稿按 rebase 跟上，对方动了自己正改着的那一方就标出来。 */
  const adopt = (c: Campaign) => {
    const cur = now.current;
    setWaiting(null);
    // 轮询、切回窗口、别的标签页报版本都会读一次，几次读取可能乱序回来：比手上旧的那份不收（界面检查第 27 条）。
    if (cur.campaign && ((c.version ?? 0) < (cur.campaign.version ?? 0) || same(c, cur.campaign))) return;
    setCampaign(c);
    if (!cur.edit) return setEdit(fresh(c));
    const r = rebase(cur.edit, c);
    setEdit(r.edit);
    if (Object.keys(r.clash).length) setClash((k) => ({ ...k, ...r.clash }));
  };
  const adoptRef = useRef(adopt);
  adoptRef.current = adopt;
  // 房外待选（#672）：任务房间在等本人选择时，回房间的入口写“回房选择”。跟存档一起按轮询节奏读，页面藏着时读得慢一些。
  const [choices, setChoices] = useState<ActiveChoice[] | null>(null);

  useEffect(() => {
    let live = true;
    let skipped = 0;
    const tick = async () => {
      if (document.hidden && ++skipped % HIDDEN_EVERY) return;
      // 上次没读到内容包（多半是断网），跟着轮询和切回窗口补读，不然星图和整备台一直出不来（ZS-136）。
      if (pkgLost.current) {
        pkgLost.current = false;
        setPkgTry((n) => n + 1);
      }
      // 只读、不碰草稿，存档锁着（正在提交）时照读。读失败留着上一份。
      api.activeChoices().then(
        (l) => live && setChoices(l),
        () => {},
      );
      if (lock.current) return;
      const at = epoch.current;
      try {
        const c = await api.campaign(campaignId);
        if (live && at === epoch.current && !lock.current) {
          setReadError(null);
          adoptRef.current(c);
        }
      } catch (e) {
        if (!live) return;
        if (e instanceof ApiError && e.status === 403) {
          setReadError(null);
          // 刚才还坐着，现在不让读了：本席用恢复码在别的设备上打开了。
          if (now.current.campaign?.story?.you) return void (at === epoch.current && onMoved());
          // 还没入座：首次绑定发生在对方开的任务房间里入座时（契约第 11 节），这里只能等房间出现。
          const rooms = await api.rooms().catch(() => null);
          if (live && at === epoch.current) setWaiting((w) => (rooms ? rooms.filter((r) => r.campaignId === campaignId) : (w ?? [])));
        } else if (!now.current.campaign) setReadError(`读不到战役：${e instanceof Error ? e.message : String(e)}`);
        // 读到过以后偶尔读不到（断网一下）不提示，下一轮再读。
      }
    };
    void tick();
    const timer = setInterval(() => void tick(), POLL_MS);
    const wake = () => void tick();
    document.addEventListener("visibilitychange", wake);
    window.addEventListener("focus", wake);
    // 别的标签页里的任务桌面报了更新的存档版本（#293），马上重读，不等轮询。
    const unsubscribe = onCampaignVersion((ping) => {
      if (ping.campaignId === campaignId && ping.version > (now.current.campaign?.version ?? -1)) void tick();
    });
    return () => {
      live = false;
      clearInterval(timer);
      document.removeEventListener("visibilitychange", wake);
      window.removeEventListener("focus", wake);
      unsubscribe();
    };
  }, [campaignId]);

  const packageId = campaign?.packageId;
  const storied = Boolean(campaign?.story);
  // 任务牌只标在此刻看得到的几关上，选关走一步就重读一次；包的版本没变也要读。
  const linked = campaign?.story ? linkedMissions(campaign.story) : "";
  useEffect(() => {
    if (!packageId) return;
    let live = true;
    // 按书走的读建档时存下的那份（ZS-030）；自由战役每关现开，用现在安装的包。
    (storied ? api.campaignPackage(campaignId) : api.package(packageId)).then(
      (p) => {
        if (!live) return;
        setPkg(p);
        setPkgError(null);
        setScenarioId(p.scenarios[0]?.id ?? "");
      },
      (e) => {
        if (!live) return;
        pkgLost.current = true;
        // 手上已经有一份时不报错：只是新一关的牌面晚一点出来，跟着轮询补读。
        if (!pkg) setPkgError(noAnswer(e) ? "没连上服务器，战役内容还没读到，连上后会自动补读" : e.message);
      },
    );
    return () => {
      live = false;
    };
  }, [campaignId, packageId, storied, linked, pkgTry]);

  const book = campaign?.story ? (pkg?.storybooks?.find((b) => b.id === campaign.story!.storybookId) ?? null) : null;
  useSeatPalette(book);

  const you = campaign?.story?.you ?? null;
  const prep = campaign?.preparation ?? null;
  useAttention(
    campaign ? campaignWaits(campaign, Boolean(book?.preparation), choosingIn(choices, campaign.id, campaign.activeRoomId)) : [],
    // 有没有整备写在内容包里：故事书没读到以前先不算，免得一打开就当成新来的事响一声。
    Boolean(campaign && (!campaign.story || book) && choices),
  );
  // 换了一步（谁做完了、对方把任务开了）：长长的台子一收，人会被留在下面。下一步要按的都在最上面，回到那里；正打着字的不动他。
  const step = campaign && JSON.stringify([prep?.setupComplete, prep?.sideDeck?.built, prep?.status, campaign.activeRoomId]);
  const lastStep = useRef(step);
  useEffect(() => {
    if (lastStep.current && lastStep.current !== step && !document.activeElement?.matches("input, textarea")) window.scrollTo({ top: 0 });
    lastStep.current = step;
  }, [step]);
  const config = book?.preparation ?? null;
  const cards = cardIndex(pkg?.cards);
  const owned = campaign?.ownedCards ?? [];
  const loadout = config && prep?.loadout && you === "p2" ? editLoadout(prep.loadout, owned, cards, loadoutDraft) : null;
  // 等着的时候对方把任务开了：手上没有没存的、没在打字，就直接过去，第一眼是新任务的简报，看完点一下就上桌。
  // 人不在这一页时照旧响一声、亮标签，等他回来再过去。打开这一页以前就开着的房不动他：多半是自己从房里出来的。
  const drafting = useRef(false);
  const room = campaign?.activeRoomId ?? null;
  const roomWas = useRef<string | null | undefined>(undefined);
  useEffect(() => {
    if (!campaign) return;
    const was = roomWas.current;
    roomWas.current = room;
    if (was !== null || !room || !you) return;
    const go = () => {
      if (!document.hidden && !drafting.current && !document.activeElement?.matches("input, textarea")) location.hash = `#/room/${encodeURIComponent(room)}`;
    };
    go();
    document.addEventListener("visibilitychange", go);
    return () => document.removeEventListener("visibilitychange", go);
  }, [campaign !== null, room]);
  // 整备时就选好的改装装法，先记在本机；能存方案了就合进去存上。带多了存不进去，留在草稿里，等他理完一起存。
  // 真存上了才从本机抹掉：没存成、半路刷新，选过的都还在。
  const [wish, setWish] = useState<Wish>(() => readWish(campaignId));
  const wishNow = useRef(wish);
  wishNow.current = wish;
  /** 已经合进草稿的那一份。一份只合一次，之后怎么改都听他的。 */
  const merged = useRef<Wish | null>(null);
  const autoSave = useRef<(plan: MissionLoadout, draft: LoadoutDraft) => void>(() => {});
  const keepWish = (w: Wish) => {
    writeWish(campaignId, w);
    setWish(w);
  };
  const mounts = you !== "p2" ? [] : loadout ? mountList(loadout) : mountsOf(owned, cards, wish);
  useEffect(() => {
    if (!campaign || !loadout || loadoutDraft || lock.current || merged.current === wish || !Object.keys(wish).length) return;
    const draft = withWish(prep!.loadout!, owned, cards, wish);
    if (!draft) return keepWish({});
    merged.current = wish;
    setLoadoutDraft(draft);
    const edit = editLoadout(prep!.loadout!, owned, cards, draft);
    if ((campaign.story?.heroes ?? []).some((h) => edit.load(h.id).over > 0)) return;
    autoSave.current(edit.next!, draft);
  }, [campaign, loadout, loadoutDraft, wish]);
  const loadoutDirty = Boolean(loadout?.next);
  const gear = Boolean(screens.loadout && loadout?.items.length);
  useEffect(() => {
    if (!gear) setGearing(null);
  }, [gear]);
  // 手动改回原样或这关已经开了，就不再拿旧草稿覆盖轮询读到的方案。
  useEffect(() => {
    if (!loadoutDirty) setLoadoutDraft(null);
  }, [loadoutDirty]);
  // 正改到一半任务就开了（对方开的，或者自己另一台设备开的）：服务器只认存过的方案，草稿作废，要说一声。
  const unsaved = useRef(false);
  const started = Boolean(campaign?.activeRoomId);
  useEffect(() => {
    if (screens.loadout && started && unsaved.current) setNotice("任务已经开了，没存的整理没带上");
    unsaved.current = loadoutDirty;
  }, [screens.loadout, started, loadoutDirty]);
  // 关前整理有没保存的改动时告诉服务器（#677）：指挥官方那边先别开房。服务器留 30 秒，这里 20 秒续一次；
  // 改回原样、还原或离开页面时清掉（保存方案、开房成功服务器自己会清，这里再发一次也无妨）。
  // 请求排成一串按顺序发，免得迟到的续期盖掉清除；版本取发送时最新的，都不提示。
  // 版本刚变（409 版本冲突）、断网照常下一次续期再报；别的拒绝（下一步是选支线不是固定任务、已开房、座位不对）就停止续期，
  // 等草稿再改一次才重新报，免得每 20 秒白发一次。
  const editingChain = useRef<Promise<unknown>>(Promise.resolve());
  const editingSent = useRef(false);
  const editingRefused = useRef(false);
  const versionNow = useRef(0);
  versionNow.current = campaign?.version ?? 0;
  const reportEditing = useCallback(
    (editing: boolean) => {
      editingChain.current = editingChain.current.then(() =>
        api.loadoutEditing(campaignId, { version: versionNow.current, editing }).then(
          () => {
            editingRefused.current = false;
            console.info(`[tactable] 战役 ${campaignId} 关前整理${editing ? "进行中" : "结束"}`);
          },
          (e) => {
            if (e instanceof ApiError && e.status >= 400 && e.status < 500 && e.body?.code !== "campaign_version_conflict") {
              editingRefused.current = true;
              console.info(`[tactable] 战役 ${campaignId} 关前整理状态被拒，停止续期：${e.message}`);
            }
          },
        ),
      );
    },
    [campaignId],
  );
  useEffect(() => {
    if (!loadoutDirty) {
      // 被拒过的服务器那边没有整理状态，不用再清。
      if (editingSent.current && !editingRefused.current) reportEditing(false);
      editingSent.current = false;
      editingRefused.current = false;
      return;
    }
    // 草稿每改一次（loadoutDraft 换了一份）都重新报，被拒过也从这次改动重新开始续期。
    editingRefused.current = false;
    editingSent.current = true;
    reportEditing(true);
    const timer = setInterval(() => {
      if (!editingRefused.current) reportEditing(true);
    }, 20_000);
    return () => clearInterval(timer);
  }, [loadoutDirty, loadoutDraft, reportEditing]);
  useEffect(
    () => () => {
      if (editingSent.current && !editingRefused.current) reportEditing(false);
    },
    [reportEditing],
  );

  /** 打开入席邀请的一方：入席成功就直接收下存档，地址换回普通的战役页。 */
  const join = async () => {
    setJoining(true);
    epoch.current++;
    try {
      const c = await api.joinCampaign(campaignId);
      // 本函数下面有个叫 history 的任务记录，这里要用 window 上的。
      window.history.replaceState(null, "", `#/campaign/${encodeURIComponent(campaignId)}`);
      setNotice(null);
      adopt(c);
    } catch (e) {
      setNotice(e instanceof Error ? e.message : String(e));
    } finally {
      setJoining(false);
    }
  };

  /** 输恢复码坐回来：任务开着就进房，没有就留在这一页把存档读出来。 */
  const seated = (r: RecoveredSeat) => {
    epoch.current++;
    if (r.activeRoomId) return void goSeat(r);
    window.history.replaceState(null, "", seatHash(r));
    // 读不到就等下一轮轮询。
    api.campaign(campaignId).then(adopt, () => {});
  };

  if (waiting) return <JoinWait campaignId={campaignId} onSeated={seated} rooms={waiting} onJoin={invite ? () => void join() : undefined} busy={joining} error={notice ?? readError ?? undefined} hint={invite ? inviteHint() : null} />;
  // 故事书的名字、星图和整备都在内容包里：没读到之前不先画朴素版，免得打开时闪一下。读不到（有提示）时才退回去。
  if (campaign?.story && !pkg && !pkgError) return <div className="campaign-page"><p className="muted">载入中…</p></div>;
  if (!campaign || !edit) return <div className="campaign-page">{readError ? <p className="error">{readError}</p> : <p className="muted">载入中…</p>}</div>;

  const active = campaign.activeRoomId !== null;
  const seatName = (seat: Seat) => (book ? sideName(book, seat) : campaignSeatLabel[seat]);
  const profileDirty = edit.name !== edit.base.name || SEATS.some((seat) => sideDirty(edit, seat));
  const dirty = profileDirty || loadoutDirty;
  drafting.current = dirty;
  // 整备：有配置的书才有。开局没设置完、或整备没做完时星图上不给开任务。
  const heroes = campaign.story?.heroes ?? [];
  const foe: Seat = you === "p1" ? "p2" : "p1";
  // 对方入席了没有：没入席时等待的话要写上“入席”，免得两边都以为在等对方开房（TAU-007）。
  const joined = campaign.story?.seats[foe] ?? true;
  const deck = prep?.sideDeck ?? null;
  const hold =
    !prep || !config || !you
      ? null
      : !prep.setupComplete
        ? you === "p1"
          ? "先完成开局设置"
          : campaign.story?.seats.p1
            ? `等${seatName("p1")}做开局设置`
            : `等${seatName("p1")}入席并完成开局设置`
        : deck?.needsChoice && !deck.built
          ? you === "p2"
            ? "先挑支线"
            : `等${seatName("p2")}${joined ? "" : "入席并"}挑支线`
          : // 开局发的牌带的待选（#826 取得单位）：没有整备轮，选项摆在星图上面，选完才能开任务；站点上不再写一遍。
            !prep.status && prep.choiceRequired
            ? true
            : // 英雄方看不到对方选什么，只知道在等谁；选下一关的分支待选由星图自己写。
              !prep.status && campaign.story?.waitingFor === foe && campaign.story.nextKind !== "choice"
              ? `等${seatName(foe)}选择`
          : prep.status
          ? // 在等对方整备：整备区的标题已经写了在等谁，星图上只锁住不再重复（审计第 23 条）；对方没入席时整备区不说，这里照旧写。
            prep.status[you] !== "inProgress"
            ? joined
              ? true
              : `等${seatName(foe)}入席并整备`
            : "整备完再开下一个任务"
          : // 英雄方正在关前整理物品（#677）：指挥官方先不开房，轮询读到整理结束后再点开始。
            you === "p1" && campaign.loadoutEditingUntil
            ? EDITING
            : null;
  // 先卖后买（#237）：英雄方本轮买了物品就不能再卖，撤销完本轮买的物品才恢复。一轮从最近一次任务结束后算起。
  const lastEnded = campaign.tasks.reduce<string | null>((m, t) => (!m || Date.parse(t.endedAt) > Date.parse(m) ? t.endedAt : m), null);
  const sellBlock =
    you === "p2" && prep?.status?.p2 === "inProgress"
      ? prep.choiceRequired
        ? "先处理整备牌的选择"
        : boughtItemsThisRound(prep.log, lastEnded)
          ? "本轮已开始买物品，撤销买的物品后才能卖"
          : null
      : null;
  // 指挥官方整备时买了强制任务议程（#238）：整备暂停（服务器不再发整备轮次），先打这关，结算后回到原来的整备。
  // 打之前指挥官方还能撤销这笔购买，开房以后就不行了。
  const forcedNext = campaign.story?.forcedQueue?.[0];
  const paused =
    Boolean(config && prep?.setupComplete && !prep.status && !active && forcedNext) &&
    owned.some((o) => o.seat === "p1" && cards.get(o.cardDefId)?.preparation?.agendaKind === "forcedMission" && cards.get(o.cardDefId)?.preparation?.missionId === forcedNext);
  // 任务记录：最新的在上面。跳过的可选任务按 afterTasks（跳过时已有几条记录）插到对应位置。
  type HistoryItem = { kind: "task"; task: CampaignTask } | ({ kind: "skip" } & SkippedStep);
  const history: HistoryItem[] = [];
  const skipped = campaign.story?.skipped ?? [];
  campaign.tasks.forEach((task, i) => {
    for (const k of skipped) if (k.afterTasks === i) history.push({ kind: "skip", ...k });
    history.push({ kind: "task", task });
  });
  for (const k of skipped) if (k.afterTasks >= campaign.tasks.length) history.push({ kind: "skip", ...k });
  history.reverse();
  // 跳过才有的那段剧情：双方各弹一次，读过记在本机；接着又打了任务的就是旧事，不再弹。
  const skipKey = (stepId: string) => `story-skip:${campaign.id}:${stepId}`;
  const skipTale = skipped.find((k) => k.story && k.afterTasks >= campaign.tasks.length && !localStorage.getItem(skipKey(k.stepId)));
  const scenarioName = (id: string) => {
    const s = pkg?.scenarios.find((x) => x.id === id);
    return s ? zhName(s) : id;
  };

  const guard = async (f: () => Promise<unknown>) => {
    if (lock.current) return;
    lock.current = true;
    epoch.current++;
    setBusy(true);
    const room = campaign.activeRoomId;
    try {
      await f();
    } catch (e) {
      // 版本冲突的回应里带着最新存档，先收下再提示后端的原话。
      const latest = conflictCampaign(e);
      if (latest) adopt(latest);
      // 两人同时开任务，慢的这一方：旁边的按钮已经换成“进房”，说清楚是对方开的就行。
      if (latest?.activeRoomId && !room) return setNotice("对方已开局");
      // 没等到服务器回话，这一步可能成了也可能没成。
      setNotice(noAnswer(e) ? "没连上服务器，刚才这一步可能没成，连上后先核对" : e instanceof Error ? e.message : String(e));
    } finally {
      lock.current = false;
      setBusy(false);
    }
  };
  /**
   * 存草稿：先读一次最新存档，只把自己动过的部分换上去，带上读到的版本（契约第 12 节）。
   * 对方刚好也动了自己改着的那一方就先不存，标出来让玩家核对；读完到写入之间又被改了（409）就按新的再合一次。
   */
  const persist = async (): Promise<Campaign | null> => {
    let e = now.current.edit!;
    let latest = await api.campaign(campaign.id);
    for (let tries = 0; tries < 3; tries++) {
      const r = rebase(e, latest);
      if (Object.keys(r.clash).length) {
        setCampaign(latest);
        setEdit(r.edit);
        setClash((k) => ({ ...k, ...r.clash }));
        setNotice("存档刚被改过，核对后再保存");
        return null;
      }
      try {
        return await api.saveCampaign(campaign.id, { name: r.edit.name.trim() || latest.name, sides: cleanSides(r.edit.sides), version: latest.version });
      } catch (err) {
        const fresher = conflictCampaign(err);
        if (!fresher) throw err;
        e = r.edit;
        latest = fresher;
      }
    }
    throw new Error("存档一直在变，稍后再存");
  };
  // 面板单独保存方案时，资料可能还没存。沿用 adopt 保留那份草稿。
  // 只收走存上的那一份：等回话时又改过的草稿、又选过的装法留着。
  const saveLoadout = async (c: Campaign, plan: MissionLoadout, sent = loadoutDraft) => {
    const latest = await api.loadout(c.id, { ...plan, version: c.version });
    adopt(latest);
    setLoadoutDraft((d) => (d === sent ? null : d));
    if (merged.current === wishNow.current) keepWish({});
    setNotice(null);
    return latest;
  };
  autoSave.current = (plan, draft) =>
    void guard(() =>
      saveLoadout(campaign, plan, draft).catch((e) => {
        const latest = conflictCampaign(e);
        if (latest) adopt(latest);
        setNotice("改装还没存上，点“保存方案”再试一次");
      }),
    );
  // 顶部保存和所有开任务入口共用。每步成功就收下新版本，下一步失败时只需重试没存的部分。
  const saveChanges = async () => {
    let latest = campaign;
    if (profileDirty) {
      const c = await persist();
      if (!c) return null;
      latest = c;
      // 紧跟着存方案时，adopt 也要以刚存好的资料为准。
      const clean = fresh(c);
      now.current = { campaign: c, edit: clean };
      setCampaign(c);
      setEdit(clean);
      setClash({});
      setNotice(null);
    }
    return loadout?.next ? saveLoadout(latest, loadout.next) : latest;
  };
  const start = (sid: string, missionId?: string) =>
    guard(async () => {
      const c = await saveChanges();
      if (!c) return;
      const name = `${c.name} · ${scenarioName(sid)}`;
      try {
        const r = await api.createRoom({ name, mode: "campaign", packageId: c.packageId, scenarioId: sid, campaignId: c.id, missionId, version: c.version });
        location.hash = `#/room/${encodeURIComponent(r.roomId)}`;
      } catch (e) {
        // 英雄方刚开始整理物品（#677）：重读存档，星图上换成“英雄正在整理装备”，等整理结束再点开始。
        if (e instanceof ApiError && e.body?.code === "campaign_loadout_editing") adopt(await api.campaign(c.id));
        throw e;
      }
    });
  /**
   * 回答服务器的分支待选（E2）：选任务直接开房并进房间；关末选关只是定下任务，和跳过一样收下更新后的存档，留在本页。
   * 版本过期（别处先动了存档）时重读存档、提示后端原话，再选一次。
   */
  const choose = (optionId: string) =>
    void guard(async () => {
      // 要开房的才先存草稿。保存后待选编号也会变，不能沿用点击时的编号。
      const latest = optionId.startsWith("mission:") && !reserving(campaign.story) ? await saveChanges() : campaign;
      if (!latest) return;
      const choice = latest.story?.choice;
      if (!choice?.id || !choice.options?.some((o) => o.id === optionId)) throw new Error("选项已变，请重新选择");
      try {
        const r = await api.storyChoice(latest.id, latest.version, choice.id, optionId);
        if ("roomId" in r) {
          location.hash = `#/room/${encodeURIComponent(r.roomId)}`;
          return;
        }
        adopt(r);
        setNotice(null);
      } catch (e) {
        // 补读也失败时，仍显示选关失败的原因。存档等下一轮轮询再读。
        if (e instanceof ApiError && !conflictCampaign(e)) {
          const current = await api.campaign(campaign.id).catch(() => null);
          if (current) adopt(current);
        }
        throw e;
      }
    });
  // 服务器有分支待选、而且选项里有这一关时，走待选；没有待选（固定下一关、强制任务、旧服务器）照旧开房。
  const startMission = (missionId: string) => {
    if (campaign.story?.choice?.options?.some((o) => o.id === `mission:${missionId}`)) return choose(`mission:${missionId}`);
    const sid = book?.missions.find((m) => m.id === missionId)?.scenarioId;
    if (sid) void start(sid, missionId);
  };
  // 后端 #580：任务里得到的战役资源和牌退回开局，带理由的手动修正保留。
  const drop = () =>
    void guard(async () => {
      await api.archiveRoom(campaign.activeRoomId!);
      adopt(await api.campaign(campaign.id));
    });
  const abandon = () => confirm(`放弃这次任务？${DROPPED}。`) && drop();
  // 跳过失败（409 流程已推进、有房间在打、强制任务没清完；403 座位不对）：提示后端的原话，再按最新存档重画。
  const skip = (stepId: string) =>
    campaign.story?.choice?.options?.some((o) => o.id === "skip") ? choose("skip") : void guard(async () => {
      try {
        adopt(await api.skipStep(campaign.id, stepId, campaign.version));
        setNotice(null);
      } catch (e) {
        if (!conflictCampaign(e)) adopt(await api.campaign(campaign.id));
        throw e;
      }
    });
  /**
   * 整备接口：带当前版本，成功就收下返回的存档。失败照 guard 的做法（冲突时收下最新存档、显示后端原话）；
   * 返回成没成，修正草稿据此决定留不留。
   */
  const prepare = async (action: PrepAction, body: Record<string, unknown> = {}) => {
    let ok = false;
    await guard(async () => {
      adopt(await api.prepare(campaign.id, action, { ...body, version: campaign.version }));
      setNotice(null);
      ok = true;
    });
    return ok;
  };
  const registerChoices = (missionIds: string[]) =>
    void guard(async () => {
      adopt(await api.sideChoices(campaign.id, missionIds, campaign.version));
    });
  const remove = () => {
    if (!confirm(`删除战役「${campaign.name}」和全部任务记录？删掉后找不回来。`)) return;
    void guard(async () => {
      await api.deleteCampaign(campaign.id, campaign.version);
      location.hash = "#/";
    });
  };
  // 放弃自己这一方的改动，换回现在存的。
  const takeSaved = (seat: Seat) => {
    setEdit({ ...edit, sides: { ...edit.sides, [seat]: edit.base.sides[seat] } });
    setClash(({ [seat]: _, ...rest }) => rest);
  };

  // 指挥官方的议程待选：整备时买议程、开局时选套组，都在 story.choice 里，按 kind 分。
  const storyChoice = campaign.story?.choice ?? null;
  const agendaChoice = storyChoice?.kind === "campaign.agenda" && storyChoice.id ? { id: storyChoice.id, options: storyChoice.options ?? [] } : null;
  // 整备牌效果（#333）的待选：双方都可能有，轮到谁谁收到；必须先处理的会带 preparation.choiceRequired。
  const asked =
    storyChoice?.kind === "campaign.preparation" && storyChoice.id
      ? { id: storyChoice.id, prompt: storyChoice.prompt ?? "", options: storyChoice.options ?? [], order: storyChoice.agendaReturnOrder ?? [] }
      : null;
  // 打完一关当场定下一关：有任务牌的摆牌面，一张都没有时和别的待选一样列名字。
  const nextMission = reserving(campaign.story) && book?.missions.some((m) => m.cardDefId && asked?.options.some((o) => o.id === `mission:${m.id}`)) ? asked : null;
  const effectChoice = nextMission ? null : asked;
  const round = book && config && prep?.status && you && {
    book,
    prep,
    side: campaign.sides[you],
    owned,
    heroes,
    cards,
    units: pkg?.units ?? [],
    you,
    busy,
    agenda: agendaChoice,
    effect: effectChoice,
    discounted: you === "p2" ? discountedBuys(prep.log, lastEnded, cards) : [],
    sellBlock,
    mounts,
    onMount: (modId: string, weaponId: string) => keepWish({ ...wish, [modId]: weaponId }),
    onEffect: choose,
    onBuy: (cardDefId: string, heroId: string | null) => void prepare("buy", heroId ? { cardDefId, heroId } : { cardDefId }),
    onSell: (ownedCardId: string) => void prepare("sell", { ownedCardId }),
    onAgenda: choose,
    onUndo: () => void prepare("undo"),
    onFinishClass: () => void prepare("finish-class"),
    // 轮到指挥官方时议程待选里有“完成整备”选项，走待选完成（服务器洗回没买的议程）；否则走整备接口。
    onFinish: () => (agendaChoice?.options.some((o) => o.id === "finish") ? choose("finish") : void prepare("finish")),
  };
  // 对方还没入席时留在战役页：邀请链接在那里。
  const stage = !round || !joined ? null : screens.upgrade && upgradeOpen(round.prep, you) ? "upgrade" : screens.shop && shopOpen(round.prep, you) ? "shop" : null;
  // 整理到不超了也留在这一屏，等玩家自己出发或保存。
  const story = campaign.story;
  if (gear && !effectChoice && gearing === null && heroes.some((h) => loadout!.load(h.id).over > 0)) setGearing(true);
  // 只有一关可去、这一席开得了房：整理完直接出发。
  const only = story && !hold && !story.choicesBy && story.next.length === 1 ? book?.missions.find((m) => m.id === story.next[0] && pkg?.scenarios.some((x) => x.id === m.scenarioId)) : undefined;
  const setup = (commanderDeckId: string, agendaSetIds: string[]) => void prepare("setup", { commanderDeckId, agendaSetIds, ...(storyChoice?.kind === "campaign.agendaSetup" && storyChoice.id ? { choiceId: storyChoice.id } : {}) });
  const chooseSide = (chosenCardDefIds: string[]) => void prepare("side-deck", { chosenCardDefIds });
  const settingUp = Boolean(book && config && prep && you === "p1" && !prep.setupComplete), choosingSide = Boolean(book && prep?.setupComplete && deck?.needsChoice && !deck.built && you === "p2");
  const order = openingOrder(prep);
  const opening = !screens.loadout ? null : settingUp ? "setup" : choosingSide ? "side" : null;
  // 对方还没入席时先留在战役页，邀请链接在那里；自己点进来的照样开。
  const opened = opening && (joined ? aside !== opening : aside === `in:${opening}`);
  const strip = deck?.built && story && <SideDeckStrip campaignId={campaign.id} deck={deck} config={config?.sideDeck ?? null} progress={story} cards={cards} />;
  // 选关屏：有任务在打、本席当场定下一关、整备都做完了只等出发。当场定时另一席看不到候选，战役页上写着在等谁。
  const deciding = reserving(story) && asked ? asked.options.flatMap((o) => (o.id.startsWith("mission:") ? [o.id] : [])) : [];
  const leaving = Boolean(story && (story.next.length || story.choicesBy)) && !effectChoice && (hold === null || hold === EDITING);
  const picking = screens.pick && book && story && joined && !stage && (campaign.activeRoomId || deciding.length || leaving) ? `pick:${story.played.length}:${campaign.activeRoomId ?? [...deciding, ...story.next].join()}` : null;
  // 现在要做的那一步（开局设置、挑支线、整备买卖）排在书名下面、星图上面，打开页面第一眼就看到，不用往下翻。
  const current = (
    <>
      {stage && (
        <button className="primary" onClick={() => setAside(null)}>
          {stage === "upgrade" ? "回到升级" : you === "p2" ? "回到买卖" : "回到买议程"}
        </button>
      )}
      {opening && (
        <button className="primary" onClick={() => setAside(joined ? null : `in:${opening}`)}>
          {opening === "setup" ? "挑职业和议程" : "挑支线"}
        </button>
      )}
      {/* 开局设置只有指挥官方做；英雄方等的那句话已经写在星图的下一站上，这里不再重复。 */}
      {settingUp && !opening && <PrepSetup book={book!} prep={prep!} cards={cards} you="p1" busy={busy} onSetup={setup} />}
      {/* 挑支线只有英雄方做；指挥官方等的那句话写在星图的下一站上，这里同样不再重复。 */}
      {choosingSide && !opening && <SideDeckChoice deck={deck!} config={config?.sideDeck ?? null} cards={cards} busy={busy} onChoose={chooseSide} />}
      {book && you && nextMission && !(picking && deciding.length) && <MissionPicks book={book} effect={nextMission} cards={cards} units={pkg?.units ?? []} you={you} busy={busy} onPick={choose} />}
      {/* 整备轮里的待选摆在整备台里；没有整备轮时（开局发的牌带的待选，#826）单独摆在这里。 */}
      {prep?.setupComplete && !prep.status && effectChoice && !(picking && deciding.length) && (
        <EffectChoice effect={effectChoice} owned={owned} cards={cards} units={pkg?.units ?? []} you={you ?? "p2"} busy={busy} onPick={choose} />
      )}
      {paused && (
        <section className="prep-panel prep-paused">
          <p className="prep-wait">整备暂停，打完强制任务接着整备</p>
          {you === "p1" && (
            <button className="ghost" disabled={busy || prep?.canUndo === false} title="开房前可以退回这张议程，回到整备" onClick={() => void prepare("undo")}>
              撤销购买
            </button>
          )}
        </section>
      )}
      {gear ? (
        <button className="primary" onClick={() => setGearing(true)}>
          整理物品
        </button>
      ) : (
        loadout && <LoadoutPanel edit={loadout} heroes={heroes} cards={cards} busy={busy} onChange={setLoadoutDraft} onSave={(plan) => void guard(() => saveLoadout(campaign, plan))} />
      )}
      {round && <PrepRound {...round} />}
    </>
  );
  const tale = skipTale && (
    <SkipTale
      key={skipTale.stepId}
      book={book}
      seat={you}
      story={skipTale.story!}
      onDone={() => {
        localStorage.setItem(skipKey(skipTale.stepId), "1");
        setSkipsRead((n) => n + 1);
      }}
    />
  );
  const statuses = pkg?.conditions ?? [];
  if (stage && aside !== round!.prep.status![you!]) {
    const shell = { ...round!, error: notice, tools: <MuteButton />, onAside: () => setAside(round!.prep.status![you!]) };
    return (
      <Statuses.Provider value={statuses}>
        {stage === "upgrade" ? <Upgrade {...shell} /> : <Shop {...shell} pkg={pkg ?? null} />}
        {tale}
      </Statuses.Provider>
    );
  }
  if (opened) {
    const after = order?.[order.findIndex((s) => s.state === "inProgress") + 1];
    const then = after && `接着${after.seat ? seatName(after.seat) : ""}${after.text}`;
    const shell = { cards, busy, then, error: notice, tools: <MuteButton />, picks, onPicks: setPicks, onAside: () => setAside(joined ? opening : null) };
    return (
      <Statuses.Provider value={statuses}>
        {opening === "setup" ? <CommanderOpening {...shell} book={book!} prep={prep!} onSetup={setup} /> : <SideDeckOpening {...shell} deck={deck!} config={config?.sideDeck ?? null} onChoose={chooseSide} />}
        {tale}
      </Statuses.Provider>
    );
  }

  if (gear && !effectChoice && gearing)
    return (
      <Statuses.Provider value={statuses}>
        <Loadout
          edit={loadout!}
          heroes={heroes}
          cards={cards}
          units={pkg?.units ?? []}
          pkg={pkg ?? null}
          busy={busy}
          error={notice}
          tools={<MuteButton />}
          depart={only && { name: scenarioName(only.scenarioId), go: () => startMission(only.id) }}
          onChange={setLoadoutDraft}
          onSave={(plan, then) =>
            void guard(async () => {
              await saveLoadout(campaign, plan);
              if (then) setGearing(false);
            })
          }
          onDone={() => setGearing(false)}
          back={picking && aside !== picking ? "选关" : "战役"}
          onAside={() => setGearing(false)}
        />
        {tale}
      </Statuses.Provider>
    );

  if (picking && aside !== picking)
    return (
      <>
        <MissionPick
          key={picking}
          book={book!}
          progress={story!}
          pkg={pkg}
          owned={owned}
          activeRoomId={campaign.activeRoomId}
          choosing={choosingIn(choices, campaign.id, campaign.activeRoomId)}
          busy={busy}
          error={notice}
          hold={hold}
          pile={strip ? { left: deck!.remaining, view: strip } : null}
          // 整备屏没打开时，整理物品还在战役页上。
          gear={loadout?.items.length ? { over: heroes.filter((h) => loadout.load(h.id).over > 0).map(heroName), open: () => (gear ? setGearing(true) : setAside(picking)) } : null}
          paused={paused}
          tools={<MuteButton />}
          onStart={startMission}
          onChoose={choose}
          onAbandon={drop}
          onChoices={registerChoices}
          onSkip={skip}
          onUndo={() => void prepare("undo")}
          onAside={() => setAside(picking)}
        />
        {tale}
      </>
    );

  return (
    <div className="campaign-page">
      <header className="cp-bar">
        <a className="ed-back" href="#/" title="回大厅" onClick={(e) => dirty && !confirm("还有没保存的改动，确定离开？") && e.preventDefault()}>
          ←
        </a>
        {/* 按故事书走的战役：名字在星图上面的大标题里改，顶栏不再重复一遍。 */}
        {!campaign.story && <input className="ed-title" value={edit.name} maxLength={40} disabled={active || busy} onChange={(e) => setEdit({ ...edit, name: e.target.value })} />}
        <span className="spacer" />
        {/* 浮在窗口上：页面长，滚到下面点按钮时失败了也看得见（ZS-041）。内容包没读到的那条点不掉，它就是页面空着的原因，补读到了自己消失。 */}
        {(notice ?? pkgError) && (
          <div className="toast" role="alert" onClick={() => setNotice(null)}>
            {notice ?? pkgError}
          </div>
        )}
        {campaign.story?.you && <SeatCode campaignId={campaign.id} />}
        <MuteButton />
        {!active && (
          // 没有改动时“已保存”只是个状态，不占信号黄。
          <button className={dirty ? "primary" : undefined} disabled={!dirty || busy} onClick={() => void guard(saveChanges)}>
            {dirty ? "保存" : "已保存"}
          </button>
        )}
      </header>

      {/* 按故事书走的战役等内容包读到再画星图，免得先闪出自由开任务的选择框。 */}
      {campaign.story ? (
        book && (
        <Journey
          book={book}
          progress={campaign.story}
          pkg={pkg}
          activeRoomId={campaign.activeRoomId}
          choosing={choosingIn(choices, campaign.id, campaign.activeRoomId)}
          busy={busy}
          onStart={startMission}
          onAbandon={abandon}
          onChoices={registerChoices}
          onSkip={skip}
          hold={hold}
          order={order}
          sideDeck={Boolean(deck)}
          deck={strip}
          now={
            picking && !campaign.activeRoomId && (
              <button className="primary" onClick={() => setAside(null)}>
                回到选关
              </button>
            )
          }
          current={current}
          // 战役名默认就是书名：只留这一个能改名的大标题，改成别的名字时下面再补一行书名（审计第 23 条）。
          title={
            <>
              <h2>
                <input className="jr-title" aria-label="战役名" value={edit.name} maxLength={40} disabled={active || busy} onChange={(e) => setEdit({ ...edit, name: e.target.value })} />
              </h2>
              {edit.name.trim() !== bookName(book) && <p className="jr-book">{bookName(book)}</p>}
            </>
          }
          invite={
            // 入席邀请：第一关前对方就有事要做时（开局设置、挑支线、首关前整备），对方得先入席，不能等开了房间再进。
            // 整备书不论谁建档都要这样；只看对方座位空不空，不再按建档的一方区分（TAU-007）。
            !campaign.story.seats[foe] && (prep || deck?.needsChoice)
              ? {
                  href: `${location.origin}${location.pathname}#/campaign/${encodeURIComponent(campaign.id)}/join?${new URLSearchParams({ pkg: campaign.packageId, book: campaign.story.storybookId, seat: foe })}`,
                }
              : undefined
          }
        />
        )
      ) : (
        <section className="cp-mission">
          {active ? (
            <>
              <span className="cp-live" />
              <span>任务进行中</span>
              <span className="spacer" />
              <button className="ghost" disabled={busy} onClick={abandon}>
                放弃任务
              </button>
              <a className="button primary" href={`#/room/${encodeURIComponent(campaign.activeRoomId!)}`}>
                {choosingIn(choices, campaign.id, campaign.activeRoomId) ? "回房选择" : "回到任务"}
              </a>
            </>
          ) : (
            <>
              {pkg && pkg.scenarios.length > 0 ? (
                <select value={scenarioId} onChange={(e) => setScenarioId(e.target.value)}>
                  {pkg.scenarios.map((s) => (
                    <option key={s.id} value={s.id} title={origName(s)}>
                      {zhName(s)}
                    </option>
                  ))}
                </select>
              ) : (
                <span className="muted">内容包里还没有场景</span>
              )}
              <button className="primary" disabled={busy || !scenarioId} onClick={() => void start(scenarioId)}>
                开始任务
              </button>
            </>
          )}
        </section>
      )}

      {/* 写入期间先不让继续改，免得返回的存档盖掉刚输入的内容。 */}
      <div className="cp-sides" inert={busy}>
        {SEATS.map((seat) => {
          // 自己改着的这一方在存档里也被改了：写出改了什么，草稿照留，可以换回现在存的。
          const changed = clash[seat] && sideDirty(edit, seat) ? clash[seat] : null;
          return (
            <section key={seat} className={`cp-side ${seat}`}>
              <h3>{seatName(seat)}</h3>
              {changed && (
                <p className="cp-clash">
                  <span>刚被改过：{changed.length ? changed.join("，") : "资料有变"}</span>
                  <button className="ghost" onClick={() => takeSaved(seat)}>
                    用现在存的
                  </button>
                </p>
              )}
              {config && prep?.setupComplete && (
                <Holdings
                  seat={seat}
                  side={campaign.sides[seat]}
                  owned={owned}
                  heroes={heroes}
                  config={config}
                  cards={cards}
                  editable={seat === you}
                  // 修正和补登记也走整备接口，关末选关没选完时服务器一律拒绝。
                  busy={busy || reserving(campaign.story)}
                  onAdjust={(body: AdjustBody) => prepare("adjust", body)}
                  mounts={mounts}
                  resolved={campaign.story?.resolvedAgendaCardIds}
                  onResolve={seat === "p1" && you === "p1" && !active && !campaign.story?.campaignWinner ? (ownedCardId) => void prepare("resolve-agenda", { ownedCardId }) : undefined}
                />
              )}
              <SideEditor
                side={plainSide(edit.sides[seat])}
                readOnly={active || (you !== null && seat !== you)}
                onChange={(s) => setEdit({ ...edit, sides: { ...edit.sides, [seat]: withLedger(s, edit.sides[seat]) } })}
              />
            </section>
          );
        })}
      </div>

      {history.length > 0 && (
        <section className="cp-history">
          <h3>任务记录</h3>
          <ol>
            {history.map((h) =>
              h.kind === "skip" ? (
                <li key={`skip:${h.stepId}`} className="skipped">
                  <header>
                    <strong>{seatName(h.by)}跳过可选任务</strong>
                  </header>
                  {h.story && (
                    <details className="reward-math">
                      <summary>剧情</summary>
                      <Paras className="cp-tale" text={storyZh(h.story)} />
                    </details>
                  )}
                </li>
              ) : (
                <li key={h.task.roomId} className={h.task.status} ref={reviewFailure?.roomId === h.task.roomId ? (el) => el?.scrollIntoView({ block: "center" }) : undefined}>
                  <header>
                    <strong>{scenarioName(h.task.scenarioId)}</strong>
                    <span className="muted">{new Date(h.task.endedAt).toLocaleString("zh-CN", { month: "numeric", day: "numeric", hour: "2-digit", minute: "2-digit" })}</span>
                    {h.task.status === "abandoned" && <span className="cp-tag">放弃</span>}
                    {h.task.status === "settled" && h.task.winner && <span className={`cp-tag ${h.task.winner}`}>{seatName(h.task.winner)}胜</span>}
                    {/* 按剧情结果结算的任务能进原房间回看（#664），座位照旧、桌上的结局有“回到战役”。 */}
                    {h.task.status === "settled" && h.task.resultId && (
                      <a className="button cp-review" href={`#/room/${encodeURIComponent(h.task.roomId)}/review/${encodeURIComponent(campaign.id)}`}>
                        回看
                      </a>
                    )}
                  </header>
                  {reviewFailure?.roomId === h.task.roomId && (
                    <p className="error" role="alert">
                      回看没有打开：{reviewFailure.reason}
                    </p>
                  )}
                  {h.task.notes && <p>{h.task.notes}</p>}
                  {h.task.status === "settled" &&
                    (["p1", "p2"] as Seat[]).map((seat) => {
                      // 永久取得的单位（#862）不在双方资料里，按结算记录补在指挥官方后面。
                      const earned = seat === "p1" ? earnedLines(h.task.rewardPreview?.earnedVillainUnitDefIds, pkg?.units ?? []) : [];
                      const changes = [...sideChanges(h.task.before[seat], h.task.after[seat]), ...earned.map((e) => `${e.delta} ${e.label}`)];
                      return changes.length ? (
                        <p key={seat} className={`cp-changes ${seat}`}>
                          <b>{seatName(seat)}</b>
                          {changes.join("，")}
                        </p>
                      ) : null;
                    })}
                  {/* 结算时的奖励计算和说明（#263），默认收着。 */}
                  {h.task.status === "settled" && ((h.task.rewardPreview?.calculations?.length ?? 0) > 0 || (h.task.rewardPreview?.notes?.length ?? 0) > 0) && (
                    <details className="reward-math">
                      <summary>奖励怎么算的</summary>
                      <ul>
                        {h.task.rewardPreview!.calculations?.map((c, i) => <li key={`c${i}`}>{c.text}</li>)}
                        {h.task.rewardPreview!.notes?.map((n, i) => (
                          <li key={`n${i}`} className="muted">
                            {n}
                          </li>
                        ))}
                      </ul>
                    </details>
                  )}
                </li>
              ),
            )}
          </ol>
        </section>
      )}

      {!active && (
        <button className="ghost cp-delete" disabled={busy} onClick={remove}>
          删除战役
        </button>
      )}
      {tale}
    </div>
  );
}

type InviteHint = { pkg: string; book: string; seat: Seat };

/** 入席邀请链接上的 ?pkg=&book=&seat=；缺一个就当没带。 */
function inviteHint(): InviteHint | null {
  const q = new URLSearchParams(location.hash.split("?")[1] ?? "");
  const pkg = q.get("pkg");
  const book = q.get("book");
  const seat = q.get("seat");
  return pkg && book && (seat === "p1" || seat === "p2") ? { pkg, book, seat } : null;
}

/**
 * 还没入座的人打开战役链接：后端只给入座的两个人看存档，第二个人要在对方开的任务房间里入座才算加入。
 * 所以这里等房间出现（外面几秒读一次），出现了就给进房间的按钮；入座以后这页自己就能打开。
 * 打开的是入席邀请（onJoin）时不用等房间：点“加入战役”就入席，接着挑支线或做开局设置。
 */
function JoinWait(props: { campaignId: string; rooms: RoomSummary[]; onJoin?: () => void; onSeated: (r: RecoveredSeat) => void; busy?: boolean; error?: string; hint: InviteHint | null }) {
  const { campaignId, rooms, onJoin, onSeated, busy, error, hint } = props;
  // 邀请链接带着内容包和故事书：读一次内容包（服务器给 ETag，入席后战役页再读是 304），画出书名、两方和以哪方加入。
  // 旧链接没带、或内容包读不到，就退回只有一个“加入战役”按钮。
  const [book, setBook] = useState<Storybook | null>(null);
  useEffect(() => {
    if (!hint) return;
    let live = true;
    api.package(hint.pkg).then(
      (p) => live && setBook(p.storybooks?.find((b) => b.id === hint.book) ?? null),
      () => undefined,
    );
    return () => {
      live = false;
    };
  }, [hint?.pkg, hint?.book]);
  const seat = book && hint ? hint.seat : null;
  return (
    <div className="campaign-page">
      <header className="cp-bar">
        <a className="ed-back" href="#/" title="回大厅">
          ←
        </a>
      </header>
      <section className="cp-join">
        {onJoin && rooms.length === 0 ? (
          <>
            {book && (
              <div className="cp-invite" style={skin(book, seat).style}>
                <h2>{bookName(book)}</h2>
                <Sides book={book} />
                {book.intro && <p>{storyZh(book.intro)}</p>}
              </div>
            )}
            <button className="primary" disabled={busy} onClick={onJoin}>
              {book && seat ? `以${sideName(book, seat)}加入` : "加入战役"}
            </button>
            {error && <p className="error">{error}</p>}
          </>
        ) : rooms.length === 0 ? (
          <p>
            <span className="cp-live" />
            这个战役还没有你的座位。对方开了任务，这里会出现房间，进去入座就加入了。
          </p>
        ) : (
          rooms.map((r) => (
            <a key={r.roomId} className="button primary" href={`#/room/${encodeURIComponent(r.roomId)}`}>
              进房间入座：{r.name}
            </a>
          ))
        )}
        {/* 坐过这一席、换了浏览器或地址的人，也会走到这里。 */}
        <CodeEntry campaignId={campaignId} action="坐回原来的席位" onSeated={onSeated} />
      </section>
    </div>
  );
}
