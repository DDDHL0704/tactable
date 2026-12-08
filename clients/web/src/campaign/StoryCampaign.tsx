// 战役页上和故事书有关的两块：新建战役时选故事书，存档页上的任务旅程。

import type { ContentPackage, Seat } from "../api/types";
import { origName, zhName } from "../table/labels";
import { LookContext, type Look } from "./StoryParts";
import { bookName, cn, sideName, storyZh, type CampaignStory, type Storybook } from "./story";
import { useContext } from "react";
import "./story.css";

function Sides({ book }: { book: Storybook }) {
  return (
    <p className="story-sides">
      <span className="p1">{sideName(book, "p1")}</span>
      <span className="story-vs">对</span>
      <span className="p2">{sideName(book, "p2")}</span>
    </p>
  );
}

/** 选故事书：每本一个封面，下面是两方和一句简介。onFree 给“不按故事书”的自由战役留个口。 */
export function BookPicker({ books, busy, onPick, onFree }: { books: Storybook[]; busy?: boolean; onPick: (bookId: string) => void; onFree?: () => void }) {
  return (
    <div className="book-picker">
      <ul className="bk-shelf">
        {books.map((b) => (
          <li key={b.id}>
            <button className="bk-cover" disabled={busy} onClick={() => onPick(b.id)}>
              <span className="bk-title">{bookName(b)}</span>
            </button>
            <Sides book={b} />
            {b.intro && <p className="bk-intro">{storyZh(b.intro)}</p>}
          </li>
        ))}
      </ul>
      {onFree && (
        <button className="story-quiet bk-free" disabled={busy} onClick={onFree}>
          不按故事书，自由开任务
        </button>
      )}
    </div>
  );
}

/**
 * 战役旅程：打过的任务按顺序排开，带胜负；后面只露出下一步能开的任务（主线一个，可能带几条支线），
 * 还没走到的不剧透。任务进行中时，下一站换成“回到任务”。
 */
export function Journey(props: {
  book: Storybook;
  progress: CampaignStory;
  pkg: ContentPackage | null;
  activeRoomId?: string | null;
  busy?: boolean;
  onStart: (missionId: string) => void;
  onAbandon?: () => void;
}) {
  const { book, progress, pkg, activeRoomId, busy, onStart, onAbandon } = props;
  const look: Look = useContext(LookContext);
  const mission = (id: string) => book.missions.find((m) => m.id === id);
  const scenario = (id: string) => pkg?.scenarios.find((s) => s.id === mission(id)?.scenarioId);
  const title = (id: string) => {
    const s = scenario(id);
    return s ? zhName(s) : id;
  };
  // 主线和终章编章节号，支线不编号；放弃的任务不占号。
  let chapter = 0;
  const no = (id: string, counts: boolean) => {
    if (mission(id)?.kind === "side") return "";
    const n = counts ? ++chapter : chapter + 1;
    return look === "b" ? `第${cn(n)}章` : `任务${cn(n)}`;
  };
  const verdict = (w: Seat | null) => (w ? `${sideName(book, w)}胜` : "结束");
  const finished = progress.next.length === 0 && progress.played.some((p) => mission(p.missionId)?.kind === "finale" && p.status === "settled");
  // 主线排在支线前面。
  const next = progress.active ? [progress.active] : [...progress.next].sort((a, b) => Number(mission(a)?.kind === "side") - Number(mission(b)?.kind === "side"));

  return (
    <section className="journey">
      <header className="jr-head">
        <h2>{bookName(book)}</h2>
        <Sides book={book} />
        {book.intro && <p className="jr-intro">{storyZh(book.intro)}</p>}
      </header>
      <ol className="jr-route">
        {progress.played.map((p, i) => {
          const settled = p.status === "settled";
          const kind = mission(p.missionId)?.kind ?? "story";
          return (
            <li key={i} className={`jr-stop done ${kind} ${p.status} ${p.winner ? `win-${p.winner}` : ""}`}>
              <span className="jr-no">{no(p.missionId, settled)}</span>
              <span className="jr-name" title={origName(scenario(p.missionId))}>
                {title(p.missionId)}
              </span>
              <i className="jr-lead" aria-hidden />
              <span className="jr-result">{settled ? verdict(p.winner) : "放弃"}</span>
            </li>
          );
        })}
        {next.map((id, i) => {
          const side = mission(id)?.kind === "side";
          return (
            <li key={id} className={`jr-stop next ${mission(id)?.kind ?? "story"}`}>
              <span className="jr-no">{no(id, false)}</span>
              <span className="jr-name" title={origName(scenario(id))}>
                {title(id)}
              </span>
              <i className="jr-lead" aria-hidden />
              <span className="jr-act">
                {activeRoomId ? (
                  i === 0 && (
                    <>
                      {onAbandon && (
                        <button className="story-quiet" disabled={busy} onClick={onAbandon}>
                          放弃任务
                        </button>
                      )}
                      <a className="story-go" href={`#/room/${encodeURIComponent(activeRoomId)}`}>
                        回到任务
                      </a>
                    </>
                  )
                ) : (
                  <button className={side ? "story-quiet" : "story-go"} disabled={busy || !scenario(id)} onClick={() => onStart(id)}>
                    开始任务
                  </button>
                )}
              </span>
            </li>
          );
        })}
        {finished && <li className="jr-stop end">全书完</li>}
      </ol>
    </section>
  );
}
