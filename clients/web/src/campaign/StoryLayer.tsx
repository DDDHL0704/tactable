import { useEffect, useLayoutEffect, useMemo, useRef, useState } from "react";
import { api, assetUrl } from "../api/rest";
import type { CampaignSides, CampaignTask, ContentPackage, Seat, TableView } from "../api/types";
import { useDeskPages } from "../table/skin";
import type { TableActions } from "../table/Table";
import { underway } from "../table/activation";
import { setupSeat } from "../table/awaiting";
import { endReason, guarded, standing } from "../table/goals";
import { zhName } from "../table/labels";
import { tokenDefMap, tokenIconKind } from "../table/tokenIcons";
import { BridgeEnd } from "./BridgeEnd";
import { flyMs } from "./CardTrips";
import { useHandOut } from "./handOut";
import { askedGrant, heroEnds, payout } from "./payout";
import { cardIndex, GrantList, needsHero } from "./Preparation";
import { scriptFor } from "./scriptText";
import { earnedLines, rewardLines, sideName, storyZh, type CampaignHero } from "./story";
import { useEndTale, type StoryNews } from "./storyNews";
import { mapSwitchOf, MapSwitchPlan, type MapMoves } from "./MapSwitch";
import { ScriptBook } from "./ScriptBook";
import type { Recipients } from "./SettleModal";
import { Briefing, MissionEnd, StoryCommand, StoryComm, type RewardLines } from "./StoryParts";

/** 顶栏要它重新打开简报、结局，或指挥官方要看剧本时传进来；n 每次不同，同一个请求点两次也能再开。 */
export type StoryAsk = { what: "brief" | "end" | "script"; n: number };

/**
 * 战役任务房间里的仪式层，放在地图区域里：进房间的简报、每回合的横幅、剧情通讯、任务结束。
 * 没有剧本数据时只有简报（任务名加备注）和回合横幅。指挥官的剧本控制在侧栏，见 StoryControls。
 * 遭遇战只有简报，而且场景写了备注（计分、特殊规则）才有：首玩时进房就要看到怎么得分。
 * “看过没有”记在本机，刷新和重连不会重放已经读过的简报和剧情。
 */
export function StoryLayer({
  view,
  pkg,
  ask,
  hold,
  news,
  busy,
  behind,
  onStart,
  onBrief,
  onSettle,
  onConfirm,
  onResolveChoice,
  choiceSending,
}: {
  view: TableView;
  pkg: ContentPackage;
  ask: StoryAsk | null;
  /** 正亮着双方阵容：简报等看完再弹，不叠两层。 */
  hold?: boolean;
  news: StoryNews;
  /** 攻击、检定的过程面板还开着：看完结果、点了“继续”再说剧情和结局。 */
  busy?: boolean;
  /** 后面还排着几步没演。剧情通讯不看它：念剧情时那几步正停着等。 */
  behind?: boolean;
  /** 第一次关了简报，开局。 */
  onStart: () => void;
  /** 简报开着没有：要对着任务挑的东西等它关了再问。 */
  onBrief?: (open: boolean) => void;
  onSettle: () => void;
  /** 按最新预填直接结算（见 MissionEnd）；手动宣布的结局带上选好的“奖励给谁”。 */
  onConfirm?: (recipients: Recipients) => Promise<string | null>;
  /** 结局页里的奖励待选和状态条下的待选区共用同一个提交。 */
  onResolveChoice: (optionId: string) => void;
  choiceSending: boolean;
}) {
  const bridge = useDeskPages(view.mode);
  const story = view.story ?? null;
  const book = story ? (pkg.storybooks?.find((b) => b.id === story.storybookId) ?? null) : null;
  const scenario = pkg.scenarios.find((s) => s.id === view.scenarioId);
  const seat: Seat | null = view.you;
  const settled = view.campaignTaskStatus === "settled";
  const key = `${view.roomId}:${story?.missionId ?? view.scenarioId}`;

  const script = scriptFor(view);
  const [scriptOpen, setScriptOpen] = useState(false);
  // 打到一半接回来（换了设备、换了网址）不弹简报，直接到桌面，要看从顶栏翻。
  const begun = underway(view);
  const due = !settled && !begun && !localStorage.getItem(`story-brief:${key}`);
  const [brief, setBrief] = useState(due);
  // 遭遇战标准开场按先手方的任务牌堆抽到任务后，场景编号跟着桌面快照变（#903）：换成新任务的简报，没看过就再弹一次。
  // 撤销回到抽取前，原来那份已经看过，不再弹。
  const lastKey = useRef(key);
  useEffect(() => {
    // 不弹的也记一笔：战役页照样写“回到任务”，之后翻开再关也不当成开局。
    if (!due) localStorage.setItem(`story-brief:${key}`, "1");
    if (key === lastKey.current) return;
    lastKey.current = key;
    setBrief(due);
  }, [key]);

  // 在画出来之前就报，免得别的面板先闪一下。
  useLayoutEffect(() => onBrief?.(brief), [brief]);

  const closeBrief = () => {
    // 第一次关简报就是开局，报一声第几回合、谁先手；之后从顶栏重开简报再关，不再出。
    if (view.mode === "campaign" && !localStorage.getItem(`story-brief:${key}`)) onStart();
    localStorage.setItem(`story-brief:${key}`, "1");
    setBrief(false);
  };

  const { fresh, told, markRead } = news;

  // 任务结束：结果出来就揭晓；关掉后从顶栏“结算任务”再打开。
  const result = story?.result ?? null;
  const [endOpen, setEndOpen] = useState(true);
  useEffect(() => setEndOpen(true), [result?.id]);

  // 揭晓上的奖励：没结算时是预填比存档多出来的，结算后是这一局实际记下的变化。都要读一次存档。
  const preview = result?.rewardPreview ?? null;
  const [attempt, setAttempt] = useState(0);
  const [rewards, setRewards] = useState<{ key: string; lines?: RewardLines; heroes?: CampaignHero[]; before?: CampaignSides; task?: CampaignTask; error?: string } | null>(null);
  // 同一个 seq 下选奖励也会改预填。换了预填或存档版本就重读；读完之前上一份明细照旧摆着（免得每选一项闪一下），
  // 但不能拿它确认结算（ready）。读失败才撤掉明细、写原因。
  const rewardKey = result && view.campaignId && (preview || settled)
    ? JSON.stringify([result.id, settled, view.campaignId, view.roomId, preview?.sides, preview?.earnedVillainUnitDefIds, view.campaignVersion, attempt])
    : null;
  const ready = rewards?.key === rewardKey && Boolean(rewards.lines);
  useEffect(() => {
    if (!rewardKey || !view.campaignId) return;
    let live = true;
    api.campaign(view.campaignId).then(
      (c) => {
        if (!live) return;
        const task = c.tasks.find((t) => t.roomId === view.roomId && t.status === "settled");
        const [before, after] = task ? [task.before, task.after] : preview ? [c.sides, preview.sides] : [null, null];
        if (!before || !after) return setRewards({ key: rewardKey, error: "找不到这次任务的结算记录" });
        // 永久取得的单位不在双方资料里，按结算记录（没结算时按预填）另列在指挥官方那一栏。
        const earned = (task ? task.rewardPreview : preview)?.earnedVillainUnitDefIds;
        const lines = { p1: [...rewardLines(before.p1, after.p1), ...earnedLines(earned, pkg.units)], p2: rewardLines(before.p2, after.p2) };
        setRewards({ key: rewardKey, lines, heroes: c.story?.heroes ?? [], before, task });
      },
      (e) => {
        if (live) setRewards({ key: rewardKey, error: e.message });
      },
    );
    return () => {
      live = false;
    };
  }, [rewardKey]);

  const cards = useMemo(() => cardIndex(pkg.cards), [pkg]);
  const units = useMemo(() => new Map(pkg.units.map((u) => [u.id, u])), [pkg]);
  const terminals = useMemo(() => {
    const defs = tokenDefMap(pkg.tokens);
    return view.tokens
      .filter((t) => t.faceUp && t.defId)
      .map((token) => ({ token, def: defs.get(token.defId!) }))
      .filter(({ def }) => def && tokenIconKind({ ...def, image: null }) === "terminal");
  }, [pkg, view.tokens]);
  const perCrate = book?.preparation?.supply?.creditsPerCrate;
  // 结局页上的奖励待选（campaign.reward：发给哪位英雄、现在领还是延后、几张里选一张）。轮到自己选给选项，否则在底部按钮上写在等谁。
  const choice = view.action?.choice ?? null;
  const picking = Boolean(choice?.id && choice.options?.length);
  // 几张里选一张（#1205）时选项是 card:<牌>：都有牌面就摆牌面，看得到效果再选。
  const faces = (choice?.options ?? []).map((o) => (o.id.startsWith("card:") ? pkg.cards.find((c) => c.id === o.id.slice(5)) : undefined));
  const showFaces = picking && faces.every((c) => c?.image);
  const choiceNode = picking ? (
    <section className={showFaces ? "me-choice faces" : "me-choice"} role="group" aria-label={choice!.prompt}>
      <p>{choice!.prompt}</p>
      <div>
        {choice!.options!.map((o, i) => (
          <button key={o.id} disabled={choiceSending} title={showFaces ? faces[i]!.textZh?.trim() || undefined : undefined} onClick={() => onResolveChoice(o.id)}>
            {showFaces && <img src={assetUrl(faces[i]!.image!)} alt="" draggable={false} />}
            {o.label}
          </button>
        ))}
      </div>
    </section>
  ) : null;
  // 自己正在选时，候选的牌和英雄上面已经摆着，去向列表里不再写一遍，选定了再列。
  const cardGrants = (preview?.cardGrants ?? []).filter((g) => !(picking && (g.options || needsHero(g))));
  const resourceGrants = (preview?.resourceGrants ?? []).filter((g) => !(picking && needsHero(g)));
  // 去向列表只列上面双方奖励里看不出来的：奖励牌（发给谁）和延后的资源。已入账的资源在双方奖励里已经有了，不重复；
  // 补给箱例外：双方奖励里只有信用点合计，这里拆出领了几个、每个多少。
  const shownResources = resourceGrants.filter((g) => g.deferred || (g.id === "supply-crates" && g.amount > 0));
  const grantsNode =
    cardGrants.length + shownResources.length > 0 ? (
      <GrantList
        cardGrants={cardGrants}
        resourceGrants={shownResources}
        heroes={rewards?.heroes ?? null}
        cards={cards}
        seatName={(s: Seat) => sideName(book, s)}
        picks={{}}
        readOnly
        onPick={() => {}}
        perCrate={perCrate}
      />
    ) : null;
  // 还有要手选英雄的条目（手动宣布的结局，服务器不来问）：新结算屏里自己选，旧画面走结算弹窗；都定了才能直接确认。
  const needsPick = [...(preview?.cardGrants ?? []), ...(preview?.resourceGrants ?? [])].some(needsHero);
  const hand = useHandOut({ on: bridge && needsPick && !choice && !settled && seat !== null, resultId: result?.id, preview, heroes: rewards?.heroes });
  const recipients: Recipients | null = needsPick ? hand.recipients : {};
  const pay = useMemo(
    () => (bridge && rewards?.before ? payout({ before: rewards.before, after: rewards.task?.after, preview: rewards.task ? rewards.task.rewardPreview : hand.preview, perCrate }) : null),
    // 读回一份新的才重算，免得桌面每动一下账单都闪。
    [bridge, rewards, hand.preview, perCrate],
  );

  useEffect(() => {
    if (ask?.what === "brief") setBrief(true);
    if (ask?.what === "end") setEndOpen(true);
    if (ask?.what === "script") setScriptOpen(true);
  }, [ask]);

  // 进来时就有的结果算看过；眼前打完的，结局页头一次摆出来时算新的。
  const seenEnd = useRef(result?.id);
  // 整屏的一次只盖一层：简报 → 结局。剧情通讯在地图角上，简报关掉后才弹。
  // 头一次打开要等这一席把最后那一下看完，对方先确认了也一样。打开以后不再让位：领到的牌就在这一屏上飞。
  const veil = brief ? "brief" : result && endOpen && !fresh.length && ((!busy && !behind) || seenEnd.current === result.id) ? "end" : null;
  const tale = useEndTale(result ? `story-end:${key}:${result.id}` : null, settled, bridge && veil === "end");

  useEffect(() => {
    // 撤销了重新打完的，又算新的。
    if (veil === "end" || !result) seenEnd.current = result?.id;
  }, [veil, result?.id]);

  if (view.mode !== "campaign") return brief && !hold && scenario?.notes?.trim() ? <Briefing scenario={scenario} map={view.map} seat={seat} started={begun} onStart={closeBrief} /> : null;

  const prompt = choice?.prompt ?? "";
  const pick = picking ? { id: choice!.id!, prompt, options: choice!.options!, prize: askedGrant(preview, choice!, (id) => zhName(cards.get(id) ?? { name: id })), sending: choiceSending, onPick: onResolveChoice } : hand.pick;
  const campaignHref = view.campaignId ? `#/campaign/${encodeURIComponent(view.campaignId)}` : undefined;
  // 终局打完没有下一次整备了。
  const last = book?.missions.find((m) => m.id === story?.missionId)?.kind === "finale";
  const end = result && {
    result,
    why: endReason(view),
    state: standing(view, tokenDefMap(pkg.tokens), (id) => pkg.units.find((u) => u.id === id)?.strain != null, guarded(view, units)),
    book,
    seat,
    settled,
    lines: rewards?.lines,
    rewardReady: ready,
    rewardError: rewards?.key === rewardKey ? rewards.error : undefined,
    onRetryRewards: rewardKey ? () => setAttempt((n) => n + 1) : undefined,
    notes: preview?.notes,
    calculations: preview?.calculations,
    campaignHref,
    onSettle,
    onClose: () => setEndOpen(false),
    waitingFor: choice && !picking ? sideName(book, view.action?.waitingFor ?? (seat === "p1" ? "p2" : "p1")) : null,
    // 点了结算的这一席办完就走，对方留在这一屏看实收。没成的留在原处说原因。
    onConfirm:
      preview && recipients && seat !== null && onConfirm
        ? async () => {
            const failure = await onConfirm(recipients);
            if (failure || !campaignHref) return failure;
            // 有牌要领的，看它飞到各人手里再走。等不及的，这时键上已经是“回到战役”，点它、按回车都马上走。
            const here = location.hash;
            const wait = bridge ? flyMs(preview.cardGrants?.length ?? 0) : 0;
            if (wait) await new Promise((done) => setTimeout(done, wait));
            if (location.hash === here) location.hash = campaignHref;
            return null;
          }
        : undefined,
    onward: book?.preparation && !last ? "去整备" : "回战役",
  };

  return (
    <>
      {veil === "brief" && (
        <Briefing
          book={book}
          story={story}
          scenario={scenario}
          map={view.map}
          terminals={terminals}
          seat={seat}
          started={begun}
          setup={setupSeat(view)}
          onStart={closeBrief}
        />
      )}
      {veil === "end" && result && end && bridge && (
        <BridgeEnd
          {...end}
          {...tale}
          landing={result.id !== seenEnd.current}
          pay={pay}
          heroes={heroEnds(view, pkg.units)}
          cards={cards}
          units={units}
          log={view.log}
          pick={pick}
          onRedo={hand.onRedo}
        />
      )}
      {veil === "end" && result && end && !bridge && <MissionEnd {...end} scenario={scenario} choice={choiceNode} grants={grantsNode} />}
      {scriptOpen && story && script && !veil && <ScriptBook script={script} story={story} pkg={pkg} book={book} onClose={() => setScriptOpen(false)} />}
      {!brief && !busy && fresh.length > 0 && <StoryComm events={fresh} objectives={news.objectives} book={book} seat={seat} round={view.round} reasons={news.reasons} told={told} onDone={markRead} />}
    </>
  );
}

/**
 * 指挥官方的剧本控制：放在指挥官自己的侧栏里，不占地图。
 * 只有绑定在指挥官座位的人收到完整剧本和待触发事件；任务结束或结算后不再显示。
 * 换图事件不直接触发：先打开换图规划，看新地图、定落点，再带 mapMoves 触发。
 */
export function StoryControls({ view, pkg, actions }: { view: TableView; pkg: ContentPackage; actions: TableActions }) {
  const [failure, setFailure] = useState<string | null>(null);
  const [switching, setSwitching] = useState<string | null>(null);
  const units = useMemo(() => new Map(pkg.units.map((u) => [u.id, u])), [pkg]);
  const tokenDefs = useMemo(() => tokenDefMap(pkg.tokens), [pkg]);
  const story = view.story ?? null;
  if (view.mode !== "campaign" || view.you !== "p1" || view.campaignTaskStatus === "settled" || !story || story.result) return null;
  const pending = story.pending ?? [];
  const switches = new Set(pending.filter((p) => mapSwitchOf(story, p.id, pkg, view.scenarioId)).map((p) => p.id));
  const plan = switching ? pending.find((p) => p.id === switching) : undefined;
  const target = plan ? mapSwitchOf(story, plan.id, pkg, view.scenarioId) : null;
  const switchMap = async (eventId: string, mapMoves: MapMoves | undefined) => {
    try {
      const r = await actions.do({ type: "story.trigger", eventId, ...(mapMoves ? { mapMoves } : {}) });
      return r.ok ? null : (r.error ?? "换图没有成功");
    } catch (e) {
      return e instanceof Error ? e.message : String(e);
    }
  };
  const book = pkg.storybooks?.find((b) => b.id === story.storybookId) ?? null;
  const instructions = story.script?.setup?.instructions;
  const notes = [...(instructions ? [storyZh(instructions)] : []), ...(story.setupNotes ?? [])];
  const run = async (op: { type: string } & Record<string, unknown>, fallback: string) => {
    const r = await actions.do(op);
    setFailure(r.ok ? null : (r.error ?? fallback));
  };
  return (
    <>
      <StoryCommand
        book={book}
        notes={notes}
        pending={pending}
        switches={switches}
        results={story.script?.results ?? []}
        rewardsAt={{ storybookId: story.storybookId, heroes: new Set(view.groups.flatMap((g) => g.heroId ?? [])).size, trackers: view.trackers }}
        note={failure}
        onTrigger={(eventId) => void run({ type: "story.trigger", eventId }, "触发没有成功")}
        onSwitch={setSwitching}
        onEnd={(resultId) => void run({ type: "story.end", resultId }, "结束没有成功")}
      />
      {plan && target && (
        <MapSwitchPlan
          book={book}
          title={plan.title}
          target={target}
          view={view}
          units={units}
          tokenDefs={tokenDefs}
          onSubmit={(moves) => switchMap(plan.id, moves)}
          onClose={() => setSwitching(null)}
        />
      )}
    </>
  );
}
