import { useEffect, useMemo, useRef, useState } from "react";
import { api, assetUrl } from "../api/rest";
import type { ContentPackage, Seat, TableView } from "../api/types";
import type { TableActions } from "../table/Table";
import { tokenDefMap } from "../table/tokenIcons";
import { cardIndex, GrantList, needsHero } from "./Preparation";
import { scriptFor } from "./scriptText";
import { parseReadMark, readMark, unreadEvents } from "./readMark";
import { earnedLines, rewardLines, sideName, storyZh, type CampaignHero } from "./story";
import { mapSwitchOf, MapSwitchPlan, type MapMoves } from "./MapSwitch";
import { ScriptBook } from "./ScriptBook";
import { Briefing, MissionEnd, RoundBanner, StoryCommand, StoryComm, type RewardLines } from "./StoryParts";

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
  onSettle: () => void;
  /** 服务器自动结束的任务：按最新预填直接结算（见 MissionEnd）。 */
  onConfirm?: () => Promise<string | null>;
  /** 结局页里的奖励待选和状态条下的待选区共用同一个提交。 */
  onResolveChoice: (optionId: string) => void;
  choiceSending: boolean;
}) {
  const story = view.story ?? null;
  const book = story ? (pkg.storybooks?.find((b) => b.id === story.storybookId) ?? null) : null;
  const scenario = pkg.scenarios.find((s) => s.id === view.scenarioId);
  const seat: Seat | null = view.you;
  const settled = view.campaignTaskStatus === "settled";
  const key = `${view.roomId}:${story?.missionId ?? view.scenarioId}`;

  const script = scriptFor(view);
  const [scriptOpen, setScriptOpen] = useState(false);
  const [brief, setBrief] = useState(() => !settled && !localStorage.getItem(`story-brief:${key}`));
  // 遭遇战标准开场按先手方的任务牌堆抽到任务后，场景编号跟着桌面快照变（#903）：换成新任务的简报，没看过就再弹一次。
  // 撤销回到抽取前，原来那份已经看过，不再弹。
  const lastKey = useRef(key);
  useEffect(() => {
    if (key === lastKey.current) return;
    lastKey.current = key;
    setBrief(!settled && !localStorage.getItem(`story-brief:${key}`));
  }, [key, settled]);

  // 回合横幅：回合数变大才出（撤销结束回合不出），开局那一回合在关简报时出。威胁值取结束回合前后两次推送的差。
  const threat = view.trackers.find((t) => t.id === "threat")?.value ?? null;
  const last = useRef({ round: view.round, threat });
  const [banner, setBanner] = useState<{ round: number; threat: { from: number; to: number } | null } | null>(null);
  useEffect(() => {
    const prev = last.current;
    if (view.round > prev.round) setBanner({ round: view.round, threat: prev.threat !== null && threat !== null ? { from: prev.threat, to: threat } : null });
    last.current = { round: view.round, threat };
  }, [view.round, threat]);

  const closeBrief = () => {
    // 第一次关简报就是开局，补出当前回合的横幅；之后从顶栏重开简报再关，不再出。
    if (!localStorage.getItem(`story-brief:${key}`)) setBanner({ round: view.round, threat: null });
    localStorage.setItem(`story-brief:${key}`, "1");
    setBrief(false);
  };

  // 剧情事件：本机没读过的才弹。第一次进房间时，之前发生过的算已读，不补放。
  const seenKey = `story-seen:${key}`;
  const [seen, setSeen] = useState(() => {
    const stored = parseReadMark(localStorage.getItem(seenKey));
    if (stored) return stored;
    const all = readMark(story?.events ?? []);
    localStorage.setItem(seenKey, JSON.stringify(all));
    return all;
  });
  // 同一个人开着两页：在一页读过，另一页的弹窗跟着收起。
  useEffect(() => {
    const sync = (e: StorageEvent) => {
      const mark = e.key === seenKey ? parseReadMark(e.newValue) : null;
      if (mark) setSeen(mark);
    };
    window.addEventListener("storage", sync);
    return () => window.removeEventListener("storage", sync);
  }, [seenKey]);
  const fresh = unreadEvents(story?.events ?? [], seen);
  // 新公布的目标：没有待读通讯时一直跟着当前目标走（入座后才看得到自己的目标），
  // 有新通讯时和那之前比，多出来的跟着这一批通讯一起念。
  // 剧本常沿用原编号换内容，所以连文字一起比。
  const objectiveKey = (o: { id: string; text: string }) => `${o.id}\t${o.text}`;
  const objectiveKeys = (story?.objectives ?? []).map(objectiveKey).join("\0");
  const knownObjectives = useRef(new Set(story?.objectives.map(objectiveKey)));
  useEffect(() => {
    if (!fresh.length) knownObjectives.current = new Set(objectiveKeys.split("\0"));
  }, [fresh.length, objectiveKeys]);
  const newObjectives = fresh.length ? (story?.objectives ?? []).filter((o) => !knownObjectives.current.has(objectiveKey(o))) : [];
  // 触发原因（#260）：服务器在同一批日志里写「原因，触发剧情「名字」。」，通讯头上照着说这条是怎么来的。
  const reasons: Record<string, string> = {};
  for (const e of fresh) {
    const line = view.log.find((l) => l.seq === e.seq && l.text.includes(`触发剧情「${storyZh(e.title)}」`));
    const reason = line?.text.match(/^(.+?)，触发剧情「/)?.[1];
    if (reason) reasons[e.id] = reason;
  }
  const markRead = () => {
    const all = readMark(story?.events ?? []);
    localStorage.setItem(seenKey, JSON.stringify(all));
    setSeen(all);
  };

  // 任务结束：结果出来就揭晓；关掉后从顶栏“结算任务”再打开。
  const result = story?.result ?? null;
  const [endOpen, setEndOpen] = useState(true);
  useEffect(() => setEndOpen(true), [result?.id]);

  // 揭晓上的奖励：没结算时是预填比存档多出来的，结算后是这一局实际记下的变化。都要读一次存档。
  const preview = result?.rewardPreview ?? null;
  const [attempt, setAttempt] = useState(0);
  const [rewards, setRewards] = useState<{ key: string; lines?: RewardLines; heroes?: CampaignHero[]; error?: string } | null>(null);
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
        setRewards({ key: rewardKey, lines, heroes: c.story?.heroes ?? [] });
      },
      (e) => {
        if (live) setRewards({ key: rewardKey, error: e.message });
      },
    );
    return () => {
      live = false;
    };
  }, [rewardKey]);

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
        cards={cardIndex(pkg.cards)}
        seatName={(s: Seat) => sideName(book, s)}
        picks={{}}
        readOnly
        onPick={() => {}}
        perCrate={book?.preparation?.supply?.creditsPerCrate}
      />
    ) : null;
  // 还有要手选英雄的条目（手动结束的任务）：走结算弹窗；都定了才能在结局页直接确认。
  const needsPick = [...(preview?.cardGrants ?? []), ...(preview?.resourceGrants ?? [])].some(needsHero);

  useEffect(() => {
    if (ask?.what === "brief") setBrief(true);
    if (ask?.what === "end") setEndOpen(true);
    if (ask?.what === "script") setScriptOpen(true);
  }, [ask]);

  if (view.mode !== "campaign") return brief && !hold && scenario?.notes?.trim() ? <Briefing scenario={scenario} map={view.map} seat={seat} onStart={closeBrief} /> : null;
  // 整屏的一次只盖一层：简报 → 结局。剧情通讯在地图角上，简报关掉后才弹。
  const veil = brief ? "brief" : result && endOpen && !fresh.length ? "end" : null;

  return (
    <>
      {veil === "brief" && (
        <Briefing
          book={book}
          story={story}
          scenario={scenario}
          map={view.map}
          seat={seat}
          started={view.round > 1 || Boolean(view.activation) || view.groups.some((g) => g.activated || (g.activationsUsed ?? 0) > 0)}
          onStart={closeBrief}
        />
      )}
      {veil === "end" && result && (
        <MissionEnd
          result={result}
          book={book}
          scenario={scenario}
          seat={seat}
          settled={settled}
          lines={rewards?.lines}
          rewardReady={ready}
          rewardError={rewards?.key === rewardKey ? rewards.error : undefined}
          onRetryRewards={rewardKey ? () => setAttempt((n) => n + 1) : undefined}
          notes={preview?.notes}
          calculations={preview?.calculations}
          campaignHref={view.campaignId ? `#/campaign/${encodeURIComponent(view.campaignId)}` : undefined}
          onSettle={onSettle}
          onClose={() => setEndOpen(false)}
          choice={choiceNode}
          waitingFor={choice && !picking ? sideName(book, view.action?.waitingFor ?? (seat === "p1" ? "p2" : "p1")) : null}
          grants={grantsNode}
          onConfirm={preview && !needsPick && seat !== null ? onConfirm : undefined}
        />
      )}
      {scriptOpen && story && script && !veil && <ScriptBook script={script} story={story} pkg={pkg} book={book} onClose={() => setScriptOpen(false)} />}
      {!brief && fresh.length > 0 && <StoryComm events={fresh} objectives={newObjectives} book={book} seat={seat} round={view.round} reasons={reasons} onDone={markRead} />}
      {banner && !veil && <RoundBanner key={banner.round} book={book} seat={seat} round={banner.round} threat={banner.threat} onDone={() => setBanner(null)} />}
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
