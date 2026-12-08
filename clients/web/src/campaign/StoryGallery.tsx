import { useEffect, useState } from "react";
import type { Seat } from "../api/types";
import { Table, type TableActions } from "../table/Table";
import { BookPicker, Journey } from "./StoryCampaign";
import { Briefing, LookContext, MissionEnd, PendingEvents, RoundBanner, StoryEventView, type Look } from "./StoryParts";
import { sampleCampaignStory, sampleStory, storybooks, storyPackage, storyView } from "./storyFixture";

// 本地样例页 #/fixture/story?s=brief&look=a&seat=p1：不连后端，挨个看战役剧本的仪式界面。
// 两版视觉方向（a 军令 / b 书页）先都留着给用户挑。

const SCREENS = [
  ["shelf", "选书"],
  ["journey", "旅程"],
  ["brief", "简报"],
  ["round", "回合"],
  ["event", "剧情"],
  ["play", "对局"],
  ["end", "结束"],
] as const;
type Screen = (typeof SCREENS)[number][0];

function readParams() {
  const q = new URLSearchParams(location.hash.split("?")[1] ?? "");
  const s = q.get("s");
  return {
    screen: (SCREENS.some(([k]) => k === s) ? s : "brief") as Screen,
    look: (q.get("look") === "b" ? "b" : "a") as Look,
    seat: (q.get("seat") === "p2" ? "p2" : "p1") as Seat,
  };
}

const noop: TableActions = {
  do: async () => ({ ok: true }),
  takeSeat: async () => ({ ok: true }),
  queryReach: async () => ({ cells: [] }),
  queryMeasure: async () => ({ distance: null, adjacent: false, los: false, losLines: null }),
  ping: () => {},
  chat: () => {},
};

export function StoryGallery() {
  const [p, setP] = useState(readParams);
  useEffect(() => {
    const onHash = () => setP(readParams());
    window.addEventListener("hashchange", onHash);
    return () => window.removeEventListener("hashchange", onHash);
  }, []);
  const go = (next: Partial<typeof p>) => {
    const v = { ...p, ...next };
    location.hash = `#/fixture/story?s=${v.screen}&look=${v.look}&seat=${v.seat}`;
  };

  const book = storybooks[0];
  const scenario = storyPackage.scenarios.find((s) => s.id === sampleStory.missionId);
  const view = { ...storyView, you: p.seat };
  const page = p.screen === "shelf" || p.screen === "journey";

  return (
    <LookContext.Provider value={p.look}>
      <div className={`story-root look-${p.look}`}>
        {page ? (
          <div className="story-page">
            {p.screen === "shelf" ? (
              <BookPicker books={storybooks} onPick={() => go({ screen: "journey" })} onFree={() => {}} />
            ) : (
              <Journey book={book} progress={sampleCampaignStory} pkg={storyPackage} onStart={() => go({ screen: "brief" })} />
            )}
          </div>
        ) : (
          <Table view={view} pkg={storyPackage} actions={noop} connection="online" pings={[]} />
        )}

        {p.screen === "brief" && <Briefing book={book} story={sampleStory} scenario={scenario} map={storyView.map} seat={p.seat} onStart={() => go({ screen: "round" })} />}
        {p.screen === "round" && <RoundBanner round={3} threat={{ from: 5, to: 7 }} hold />}
        {p.screen === "event" && <StoryEventView events={sampleStory.events} book={book} seat={p.seat} onDone={() => go({ screen: "play" })} />}
        {(p.screen === "play" || p.screen === "round") && p.seat === "p1" && <PendingEvents pending={sampleStory.pending ?? []} onTrigger={() => go({ screen: "event" })} />}
        {p.screen === "end" && <MissionEnd result={sampleStory.result!} book={book} scenario={scenario} seat={p.seat} onSettle={() => {}} onClose={() => go({ screen: "play" })} />}

        <nav className="story-gallery-bar">
          {SCREENS.map(([k, name]) => (
            <button key={k} className={p.screen === k ? "on" : undefined} onClick={() => go({ screen: k })}>
              {name}
            </button>
          ))}
          <span />
          {(["a", "b"] as Look[]).map((l) => (
            <button key={l} className={p.look === l ? "on" : undefined} onClick={() => go({ look: l })}>
              {l === "a" ? "军令" : "书页"}
            </button>
          ))}
          <span />
          {(["p1", "p2"] as Seat[]).map((s) => (
            <button key={s} className={p.seat === s ? "on" : undefined} onClick={() => go({ seat: s })}>
              {s === "p1" ? "指挥官" : "英雄方"}
            </button>
          ))}
        </nav>
      </div>
    </LookContext.Provider>
  );
}
