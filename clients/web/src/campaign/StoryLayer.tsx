import { useEffect, useMemo, useRef, useState } from "react";
import { api } from "../api/rest";
import type { ContentPackage, Seat, TableView } from "../api/types";
import type { TableActions } from "../table/Table";
import { rewardLines, storyZh } from "./story";
import { mapSwitchOf, MapSwitchPlan, type MapMoves } from "./MapSwitch";
import { Briefing, MissionEnd, RoundBanner, StoryCommand, StoryComm, type RewardLines } from "./StoryParts";

/** 顶栏要它重新打开简报或结局时传进来；n 每次不同，同一个请求点两次也能再开。 */
export type StoryAsk = { what: "brief" | "end"; n: number };

/**
 * 战役任务房间里的仪式层，放在地图区域里：进房间的简报、每回合的横幅、剧情通讯、任务结束。
 * 没有剧本数据时只有简报（任务名加备注）和回合横幅。指挥官的剧本控制在侧栏，见 StoryControls。
 * 遭遇战只有简报，而且场景写了备注（计分、特殊规则）才有：首玩时进房就要看到怎么得分。
 * “看过没有”记在本机，刷新和重连不会重放已经读过的简报和剧情。
 */
export function StoryLayer({ view, pkg, ask, onSettle }: { view: TableView; pkg: ContentPackage; ask: StoryAsk | null; onSettle: () => void }) {
  const story = view.story ?? null;
  const book = story ? (pkg.storybooks?.find((b) => b.id === story.storybookId) ?? null) : null;
  const scenario = pkg.scenarios.find((s) => s.id === view.scenarioId);
  const seat: Seat | null = view.you;
  const settled = view.campaignTaskStatus === "settled";
  const key = `${view.roomId}:${story?.missionId ?? view.scenarioId}`;

  const [brief, setBrief] = useState(() => !settled && !localStorage.getItem(`story-brief:${key}`));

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

  // 剧情事件：比本机读到的最大序号新的才弹。第一次进房间时，之前发生过的算已读，不补放。
  const seenKey = `story-seen:${key}`;
  const maxSeq = Math.max(0, ...(story?.events.map((e) => e.seq) ?? []));
  const [seen, setSeen] = useState(() => {
    const stored = localStorage.getItem(seenKey);
    if (stored !== null) return Number(stored) || 0;
    localStorage.setItem(seenKey, String(maxSeq));
    return maxSeq;
  });
  const fresh = (story?.events ?? []).filter((e) => e.seq > seen).sort((a, b) => a.seq - b.seq);
  // 新公布的目标：没有待读通讯时一直跟着当前目标走（入座后才看得到自己的目标），
  // 有新通讯时和那之前比，多出来的跟着这一批通讯一起念。
  const objectiveIds = (story?.objectives ?? []).map((o) => o.id).join("\n");
  const knownObjectives = useRef(new Set(story?.objectives.map((o) => o.id)));
  useEffect(() => {
    if (!fresh.length) knownObjectives.current = new Set(objectiveIds.split("\n"));
  }, [fresh.length, objectiveIds]);
  const newObjectives = fresh.length ? (story?.objectives ?? []).filter((o) => !knownObjectives.current.has(o.id)) : [];
  const markRead = () => {
    localStorage.setItem(seenKey, String(maxSeq));
    setSeen(maxSeq);
  };

  // 任务结束：结果出来就揭晓；关掉后从顶栏“结算任务”再打开。
  const result = story?.result ?? null;
  const [endOpen, setEndOpen] = useState(true);
  useEffect(() => setEndOpen(true), [result?.id]);

  // 揭晓上的奖励：没结算时是预填比存档多出来的，结算后是这一局实际记下的变化。都要读一次存档。
  const preview = result?.rewardPreview ?? null;
  const [lines, setLines] = useState<RewardLines | null>(null);
  useEffect(() => {
    setLines(null);
    if (!result || !view.campaignId) return;
    let live = true;
    api.campaign(view.campaignId).then(
      (c) => {
        const task = c.tasks.find((t) => t.roomId === view.roomId && t.status === "settled");
        const [before, after] = task ? [task.before, task.after] : preview ? [c.sides, preview.sides] : [null, null];
        if (live && before && after) setLines({ p1: rewardLines(before.p1, after.p1), p2: rewardLines(before.p2, after.p2) });
      },
      () => undefined,
    );
    return () => {
      live = false;
    };
    // 结果、结算状态变了才重读；预填内容随结果一起来。
  }, [result?.id, settled, view.campaignId, view.roomId]);

  useEffect(() => {
    if (ask?.what === "brief") setBrief(true);
    if (ask?.what === "end") setEndOpen(true);
  }, [ask]);

  if (view.mode !== "campaign") return brief && scenario?.notes?.trim() ? <Briefing scenario={scenario} map={view.map} seat={seat} onStart={closeBrief} /> : null;
  // 整屏的一次只盖一层：简报 → 结局。剧情通讯在地图角上，简报关掉后才弹。
  const veil = brief ? "brief" : result && endOpen && !fresh.length ? "end" : null;

  return (
    <>
      {veil === "brief" && <Briefing book={book} story={story} scenario={scenario} map={view.map} seat={seat} onStart={closeBrief} />}
      {veil === "end" && result && (
        <MissionEnd
          result={result}
          book={book}
          scenario={scenario}
          seat={seat}
          settled={settled}
          lines={lines}
          notes={preview?.notes}
          campaignHref={view.campaignId ? `#/campaign/${encodeURIComponent(view.campaignId)}` : undefined}
          onSettle={onSettle}
          onClose={() => setEndOpen(false)}
        />
      )}
      {!brief && fresh.length > 0 && <StoryComm events={fresh} objectives={newObjectives} book={book} seat={seat} round={view.round} onDone={markRead} />}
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
  const tokenDefs = useMemo(() => new Map(pkg.tokens.map((t) => [t.id, t])), [pkg]);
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
