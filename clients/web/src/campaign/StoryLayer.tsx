import { useEffect, useRef, useState } from "react";
import type { ContentPackage, Seat, TableView } from "../api/types";
import type { TableActions } from "../table/Table";
import { Briefing, MissionEnd, PendingEvents, RoundBanner, StoryComm } from "./StoryParts";

/** 顶栏要它重新打开简报或结局时传进来；n 每次不同，同一个请求点两次也能再开。 */
export type StoryAsk = { what: "brief" | "end"; n: number };

/**
 * 战役任务房间里的仪式层，放在地图区域里：进房间的简报、每回合的横幅、剧情通讯、任务结束。
 * 只在战役模式出现；没有剧本数据时只有简报（任务名加备注）和回合横幅。指挥官的待触发事件在侧栏，见 StoryPending。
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
  const closeBrief = () => {
    localStorage.setItem(`story-brief:${key}`, "1");
    setBrief(false);
  };

  // 回合横幅：回合数变大才出（撤销结束回合不出）。威胁值取结束回合前后两次推送的差。
  const threat = view.trackers.find((t) => t.id === "threat")?.value ?? null;
  const last = useRef({ round: view.round, threat });
  const [banner, setBanner] = useState<{ round: number; threat: { from: number; to: number } | null } | null>(null);
  useEffect(() => {
    const prev = last.current;
    if (view.round > prev.round) setBanner({ round: view.round, threat: prev.threat !== null && threat !== null ? { from: prev.threat, to: threat } : null });
    last.current = { round: view.round, threat };
  }, [view.round, threat]);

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
  const markRead = () => {
    localStorage.setItem(seenKey, String(maxSeq));
    setSeen(maxSeq);
  };

  // 任务结束：结果出来就揭晓；关掉后从顶栏“结算任务”再打开。
  const result = story?.result ?? null;
  const [endOpen, setEndOpen] = useState(true);
  useEffect(() => setEndOpen(true), [result?.winner]);

  useEffect(() => {
    if (ask?.what === "brief") setBrief(true);
    if (ask?.what === "end") setEndOpen(true);
  }, [ask]);

  if (view.mode !== "campaign") return null;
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
          campaignHref={view.campaignId ? `#/campaign/${encodeURIComponent(view.campaignId)}` : undefined}
          onSettle={onSettle}
          onClose={() => setEndOpen(false)}
        />
      )}
      {!brief && fresh.length > 0 && <StoryComm events={fresh} book={book} seat={seat} round={view.round} onDone={markRead} />}
      {banner && !veil && <RoundBanner key={banner.round} book={book} seat={seat} round={banner.round} threat={banner.threat} onDone={() => setBanner(null)} />}
    </>
  );
}

/** 指挥官方的待触发事件：放在指挥官自己的侧栏里，不占地图。任务结束或结算后不再显示。 */
export function StoryPending({ view, pkg, actions }: { view: TableView; pkg: ContentPackage; actions: TableActions }) {
  const [failure, setFailure] = useState<string | null>(null);
  const story = view.story ?? null;
  if (view.mode !== "campaign" || view.you !== "p1" || view.campaignTaskStatus === "settled" || story?.result || !story?.pending?.length) return null;
  const book = pkg.storybooks?.find((b) => b.id === story.storybookId) ?? null;
  const trigger = async (eventId: string) => {
    const r = await actions.do({ type: "story.trigger", eventId });
    setFailure(r.ok ? null : (r.error ?? "触发没有成功"));
  };
  return <PendingEvents book={book} pending={story.pending} note={failure} onTrigger={(id) => void trigger(id)} />;
}
