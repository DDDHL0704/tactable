// 战役页上和故事书有关的两块：新建战役时选故事书，存档页上的战役星图。

import type { ContentPackage, Seat } from "../api/types";
import { origName, zhName } from "../table/labels";
import { Emblem, skin } from "./StoryParts";
import { bookName, cn, sideName, storyZh, type CampaignStory, type Storybook } from "./story";
import "./story.css";

function Sides({ book }: { book: Storybook }) {
  return (
    <p className="story-sides">
      {(["p1", "p2"] as Seat[]).map((s, i) => (
        <span key={s} className={`side-${s}`}>
          {i > 0 && <i className="story-vs">对</i>}
          <Emblem book={book} seat={s} className="mini-emblem" />
          {sideName(book, s)}
        </span>
      ))}
    </p>
  );
}

/** 选故事书：每本一张卡（有背景图就铺上），下面是两方和一句简介。onFree 给“不按故事书”的自由战役留个口。 */
export function BookPicker({ books, busy, onPick, onFree }: { books: Storybook[]; busy?: boolean; onPick: (bookId: string) => void; onFree?: () => void }) {
  return (
    <div className="book-picker">
      <ul className="bk-shelf">
        {books.map((b) => {
          return (
            <li key={b.id}>
              <button className="bk-card" style={skin(b, null).style} disabled={busy} onClick={() => onPick(b.id)}>
                <span className="bk-title">{bookName(b)}</span>
                <Sides book={b} />
              </button>
              {b.intro && <p className="bk-intro">{storyZh(b.intro)}</p>}
            </li>
          );
        })}
      </ul>
      {onFree && (
        <button className="story-quiet bk-free" disabled={busy} onClick={onFree}>
          不按故事书，自由开任务
        </button>
      )}
    </div>
  );
}

type Stop = { id: string; kind: "story" | "side" | "finale"; done: boolean; winner?: Seat | null; abandoned?: boolean; x: number; y: number; no: string };

/**
 * 按打过的任务和下一步排出星图上的据点。主线沿一条起伏的航线往右走，支线挂在航线上下；
 * 下一步有几个可选时，它们排在同一列，都从最后一个打过的据点连过去。坐标是百分比。
 */
function layout(book: Storybook, progress: CampaignStory): { stops: Stop[]; lines: [Stop, Stop, boolean][] } {
  const kind = (id: string) => book.missions.find((m) => m.id === id)?.kind ?? "story";
  const next = progress.active ? [progress.active] : [...progress.next].sort((a, b) => Number(kind(a) === "side") - Number(kind(b) === "side"));
  const columns = progress.played.length + (next.length ? 1 : 0);
  const xAt = (col: number) => (columns <= 1 ? 50 : 10 + (col * 80) / (columns - 1));
  const wave = (col: number) => 46 + Math.sin(col * 1.15) * 12;
  // 主线和终章编号，支线不编号；放弃的任务不占号。
  let chapter = 0;
  const stops: Stop[] = progress.played.map((p, col) => {
    const k = kind(p.missionId);
    const counts = k !== "side" && p.status === "settled";
    if (counts) chapter++;
    return {
      id: p.missionId,
      kind: k,
      done: true,
      winner: p.winner,
      abandoned: p.status === "abandoned",
      x: xAt(col),
      y: k === "side" ? wave(col) + (col % 2 ? 20 : -20) : wave(col),
      no: k === "side" ? "" : `任务${cn(counts ? chapter : chapter + 1)}`,
    };
  });
  const col = progress.played.length;
  next.forEach((id, i) => {
    const k = kind(id);
    const y = i === 0 ? wave(col) : wave(col) + (i % 2 ? 22 : -22) * Math.ceil(i / 2);
    stops.push({ id, kind: k, done: false, x: xAt(col), y, no: k === "side" ? "" : `任务${cn(chapter + 1)}` });
  });
  const lines: [Stop, Stop, boolean][] = [];
  const played = stops.filter((s) => s.done);
  for (let i = 1; i < played.length; i++) lines.push([played[i - 1], played[i], false]);
  const from = played[played.length - 1];
  if (from) for (const s of stops.filter((x) => !x.done)) lines.push([from, s, true]);
  return { stops, lines };
}

/**
 * 战役星图：打过的任务是星图上的据点，标着胜方的颜色（有徽记就用徽记）；
 * 后面只露出下一步能开的任务，还没走到的不剧透。任务进行中时，下一站换成“回到任务”。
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
  const scenario = (id: string) => pkg?.scenarios.find((s) => s.id === book.missions.find((m) => m.id === id)?.scenarioId);
  const title = (id: string) => {
    const s = scenario(id);
    return s ? zhName(s) : id;
  };
  const { stops, lines } = layout(book, progress);
  const finished = progress.next.length === 0 && progress.played.some((p) => p.status === "settled" && book.missions.find((m) => m.id === p.missionId)?.kind === "finale");
  const firstNext = stops.find((st) => !st.done);
  return (
    <section className="journey" style={skin(book, null).style}>
      <header className="jr-head">
        <h2>{bookName(book)}</h2>
        <Sides book={book} />
        {book.intro && <p className="jr-intro">{storyZh(book.intro)}</p>}
      </header>
      <div className="jr-map">
        <svg className="jr-lines" viewBox="0 0 100 100" preserveAspectRatio="none" aria-hidden>
          {lines.map(([a, b, open], i) => (
            <line key={i} x1={a.x} y1={a.y} x2={b.x} y2={b.y} className={open ? "open" : undefined} vectorEffect="non-scaling-stroke" />
          ))}
        </svg>
        <ol className="jr-route">
          {stops.map((st, i) => {
            const cls = ["jr-stop", st.kind, st.done ? "done" : "next", st.abandoned ? "abandoned" : "", st.winner ? `win-${st.winner}` : ""].filter(Boolean).join(" ");
            return (
              <li key={i} className={cls} style={{ left: `${st.x}%`, top: `${st.y}%` }}>
                <span className="jr-dot">{st.done && st.winner && !st.abandoned && <Emblem book={book} seat={st.winner} className="jr-emblem" />}</span>
                <div className="jr-label">
                  {st.no && <span className="jr-no">{st.no}</span>}
                  <span className="jr-name" title={origName(scenario(st.id))}>
                    {title(st.id)}
                  </span>
                  {st.done ? (
                    <span className="jr-result">{st.abandoned ? "放弃" : st.winner ? `${sideName(book, st.winner)}胜` : "结束"}</span>
                  ) : activeRoomId ? (
                    st === firstNext && (
                      <span className="jr-act">
                        <a className="story-go" href={`#/room/${encodeURIComponent(activeRoomId)}`}>
                          回到任务
                        </a>
                        {onAbandon && (
                          <button className="story-quiet" disabled={busy} onClick={onAbandon}>
                            放弃
                          </button>
                        )}
                      </span>
                    )
                  ) : (
                    <span className="jr-act">
                      <button className={st.kind === "side" ? "story-quiet" : "story-go"} disabled={busy || !scenario(st.id)} onClick={() => onStart(st.id)}>
                        开始任务
                      </button>
                    </span>
                  )}
                </div>
              </li>
            );
          })}
        </ol>
        {finished && <p className="jr-end">战役完成</p>}
      </div>
    </section>
  );
}
