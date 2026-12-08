import { useEffect, useRef, useState } from "react";
import type { CampaignSides, ContentPackage, Seat, TableView } from "../api/types";
import type { TableActions } from "../table/Table";
import { SettleModal } from "./SettleModal";
import { Briefing, MissionEnd, PendingEvents, RoundBanner, StoryEventView, useLook } from "./StoryParts";
import { sideName } from "./story";

/**
 * 战役任务房间里的仪式层，盖在桌面上：进房间的简报、每回合的横幅、剧情事件、
 * 指挥官方的待触发事件、任务结束和结算。只在战役模式出现；没有剧本数据时只有简报（任务名加备注）和回合横幅。
 * “看过没有”记在本机，刷新和重连不会重放已经读过的简报和剧情。
 */
export function StoryLayer({ view, pkg, actions }: { view: TableView; pkg: ContentPackage; actions: TableActions }) {
  const look = useLook();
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

  // 任务结束：结果出来就揭晓；关掉后可以从“结局”再打开。
  const result = story?.result ?? null;
  const [endOpen, setEndOpen] = useState(true);
  useEffect(() => setEndOpen(true), [result?.winner]);
  const [settling, setSettling] = useState(false);
  const [failure, setFailure] = useState<string | null>(null);

  const trigger = async (eventId: string) => {
    const r = await actions.do({ type: "story.trigger", eventId });
    setFailure(r.ok ? null : (r.error ?? "触发没有成功"));
  };
  const settle = async (sides: CampaignSides, notes: string | null) => {
    try {
      const r = await actions.do({ type: "campaign.settle", sides, notes });
      return r.ok ? null : (r.error ?? "结算没有成功");
    } catch (e) {
      return e instanceof Error ? e.message : String(e);
    }
  };

  if (view.mode !== "campaign") return null;
  const seatNames = book ? { p1: sideName(book, "p1"), p2: sideName(book, "p2") } : undefined;
  // 一次只盖一层：简报 → 剧情 → 结局。
  const layer = brief ? "brief" : fresh.length ? "event" : result && endOpen ? "end" : null;

  return (
    <div className={`story-scope look-${look}`}>
      {layer === "brief" && <Briefing book={book} story={story} scenario={scenario} map={view.map} seat={seat} onStart={closeBrief} />}
      {layer === "event" && <StoryEventView events={fresh} book={book} seat={seat} onDone={markRead} />}
      {layer === "end" && result && (
        <MissionEnd
          result={result}
          book={book}
          scenario={scenario}
          seat={seat}
          settled={settled}
          campaignHref={view.campaignId ? `#/campaign/${encodeURIComponent(view.campaignId)}` : undefined}
          onSettle={() => setSettling(true)}
          onClose={() => setEndOpen(false)}
        />
      )}
      {banner && !layer && <RoundBanner key={banner.round} round={banner.round} threat={banner.threat} onDone={() => setBanner(null)} />}
      {seat === "p1" && !settled && !result && story?.pending?.length ? <PendingEvents pending={story.pending} note={failure} onTrigger={(id) => void trigger(id)} /> : null}
      {!layer && (
        <nav className="story-chips">
          <button onClick={() => setBrief(true)}>简报</button>
          {result && <button onClick={() => setEndOpen(true)}>结局</button>}
        </nav>
      )}
      {settling && view.campaignId && <SettleModal campaignId={view.campaignId} rewards={result?.rewards} seatNames={seatNames} onSettle={settle} onClose={() => setSettling(false)} />}
    </div>
  );
}
