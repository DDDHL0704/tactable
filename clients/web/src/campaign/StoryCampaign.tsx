// 战役页上和故事书有关的两块：新建战役时选故事书，存档页上的战役星图。

import { useState } from "react";
import { assetUrl } from "../api/rest";
import type { ContentPackage, Seat, UnitDef } from "../api/types";
import { origName, zhName } from "../table/labels";
import { Emblem, skin, useArm } from "./StoryParts";
import { bookName, cn, sideName, storyZh, type CampaignHero, type CampaignStory, type Storybook, type StoryMissionKind } from "./story";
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

/**
 * 选好书之后建战役：自己扮演哪一方（p1 指挥官方、p2 英雄方，另一方由对手第一次入座时占上），
 * 英雄方带哪几位英雄。英雄从英雄方能用的单位里挑（没写阵营的也算），有体力值的单位先列，
 * 存进存档后每个任务开局按场景的部署区自动摆上。
 */
export function BookSetup(props: { book: Storybook; units: UnitDef[]; busy?: boolean; onBack: () => void; onCreate: (seat: Seat, heroes: CampaignHero[]) => void }) {
  const { book, units, busy, onBack, onCreate } = props;
  const [seat, setSeat] = useState<Seat>("p2");
  const [picked, setPicked] = useState<string[]>([]);
  const [everyone, setEveryone] = useState(false);
  const eligible = units.filter((u) => !u.side || u.side === "p2");
  const heroes = eligible.filter((u) => u.strain);
  const pool = everyone || heroes.length === 0 ? eligible : heroes;
  const toggle = (id: string) => setPicked((cur) => (cur.includes(id) ? cur.filter((x) => x !== id) : [...cur, id]));
  const create = () =>
    onCreate(
      seat,
      picked.map((id) => {
        const u = units.find((x) => x.id === id)!;
        return { id: u.id, unitDefId: u.id, name: u.name, nameZh: u.nameZh ?? null };
      }),
    );
  // 按选中的一方换皮：按钮颜色、背景跟着变，选的是哪一方一眼就能看出来。
  const sk = skin(book, seat, "book-setup sk-panel");
  return (
    <div className={sk.className} style={sk.style}>
      <header className="bs-head">
        <span className="bk-title">{bookName(book)}</span>
        <button className="story-quiet" disabled={busy} onClick={onBack}>
          换一本
        </button>
      </header>
      <h3>你来扮演</h3>
      <div className="bs-seats">
        {(["p1", "p2"] as Seat[]).map((s) => (
          <button key={s} className={`bs-seat side-${s}`} aria-pressed={seat === s} onClick={() => setSeat(s)}>
            <Emblem book={book} seat={s} className="bs-emblem" />
            {sideName(book, s)}
          </button>
        ))}
      </div>
      <h3>英雄</h3>
      <ul className="bs-heroes">
        {pool.map((u) => (
          <li key={u.id}>
            <button aria-pressed={picked.includes(u.id)} title={origName(u)} onClick={() => toggle(u.id)}>
              {u.image ? <img src={assetUrl(u.image)} alt="" draggable={false} /> : <i />}
              <span>{zhName(u)}</span>
            </button>
          </li>
        ))}
      </ul>
      {heroes.length > 0 && heroes.length < eligible.length && (
        <button className="story-quiet bs-more" onClick={() => setEveryone((v) => !v)}>
          {everyone ? "只看英雄" : "列出全部单位"}
        </button>
      )}
      <footer className="bs-foot">
        <button className="story-go" disabled={busy || picked.length === 0} onClick={create}>
          建立战役
        </button>
      </footer>
    </div>
  );
}

type Stop = { id: string; kind: StoryMissionKind; done: boolean; winner?: Seat | null; abandoned?: boolean; x: number; y: number; no: string; beside?: boolean };

/**
 * 按打过的任务和下一步排出星图上的据点。主线沿一条起伏的航线往右走，支线挂在航线上下；
 * 下一步有几个可选时，它们在同一列上下均匀排开，标签放到据点左边免得互相压住，都从最后一个打过的据点连过去。坐标是百分比。
 */
function layout(book: Storybook, progress: CampaignStory): { stops: Stop[]; lines: [Stop, Stop, boolean][] } {
  const kind = (id: string) => book.missions.find((m) => m.id === id)?.kind ?? "story";
  const next = progress.active ? [progress.active] : [...progress.next].sort((a, b) => Number(kind(a) === "side") - Number(kind(b) === "side"));
  const columns = progress.played.length + (next.length ? 1 : 0);
  const xAt = (col: number) => (columns <= 1 ? 50 : 10 + (col * 80) / (columns - 1));
  const wave = (col: number) => 46 + Math.sin(col * 1.15) * 12;
  // 主线、强制任务和终章编号，支线不编号；放弃的任务不占号。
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
  const many = next.length > 1;
  const gap = many ? Math.min(30, 76 / (next.length - 1)) : 0;
  next.forEach((id, i) => {
    const k = kind(id);
    const y = many ? 50 + (i - (next.length - 1) / 2) * gap : wave(col);
    stops.push({ id, kind: k, done: false, x: xAt(col), y, no: k === "side" ? "" : `任务${cn(chapter + 1)}`, beside: many });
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
 * 选关时只有 choicesBy 那方能开；按牌堆翻支线的书，可以先登记翻开的几个，下一步就只在这几个里选。
 * 登记过以后双方都能放宽回全部（提交空列表）。主线选关（候选全是主线）不登记，直接在候选里选。
 * 可选任务能跳过时，只有有权跳过的那一方看到“跳过这个可选任务”，点两下确认。
 */
export function Journey(props: {
  book: Storybook;
  progress: CampaignStory;
  pkg: ContentPackage | null;
  activeRoomId?: string | null;
  busy?: boolean;
  onStart: (missionId: string) => void;
  onAbandon?: () => void;
  onChoices?: (missionIds: string[]) => void;
  onSkip?: (stepId: string) => void;
}) {
  const { book, progress, pkg, activeRoomId, busy, onStart, onAbandon, onChoices, onSkip } = props;
  const { armed, press } = useArm();
  // 登记翻开的支线：null 是没在登记，否则是勾上的任务。
  const [picking, setPicking] = useState<Set<string> | null>(null);
  const scenario = (id: string) => pkg?.scenarios.find((s) => s.id === book.missions.find((m) => m.id === id)?.scenarioId);
  const title = (id: string) => {
    const s = scenario(id);
    return s ? zhName(s) : id;
  };
  const { stops, lines } = layout(book, progress);
  // 登记的支线都不能打了时 next 也是空的，那不是战役打完了。
  const registered = progress.sideChoices ?? null;
  const chooser = progress.choicesBy ?? null;
  // 选关这一步可打的都没了（登记的打不了、或者能跳过的可选任务没有候选）也还没打完：还有人要选或跳过。
  const finished = !activeRoomId && !chooser && progress.next.length === 0 && progress.played.some((p) => p.status === "settled");
  const firstNext = stops.find((st) => !st.done);
  const mayStart = !chooser || chooser === progress.you;
  // 登记和放宽都是选关这一步、没有进行中的任务时，任一方都能做。
  const choosing = Boolean(onChoices) && !activeRoomId && Boolean(chooser);
  // 登记只用于支线选关；主线选关的候选全是主线，书上没有翻牌这一步。
  const sideChoice = progress.next.every((id) => book.missions.find((m) => m.id === id)?.kind === "side");
  const canRegister = choosing && !registered && sideChoice && progress.next.length > 1;
  const skipId = onSkip && !activeRoomId && !picking ? (progress.skippableStepId ?? null) : null;
  // 选关这一步一个能打的都没有（也没登记过）：轮到谁处理就提示谁。
  const waiting = Boolean(chooser) && !activeRoomId && progress.next.length === 0 && !registered;
  const canWiden = choosing && Boolean(registered);
  const foe: Seat = progress.you === "p1" ? "p2" : "p1";
  const toggle = (id: string) =>
    setPicking((cur) => {
      const next = new Set(cur);
      if (next.has(id)) next.delete(id);
      else next.add(id);
      return next;
    });
  return (
    <section className="journey" style={skin(book, progress.you).style}>
      <header className="jr-head">
        <h2>{bookName(book)}</h2>
        <Sides book={book} />
        {book.intro && <p className="jr-intro">{storyZh(book.intro)}</p>}
        {!progress.seats[foe] && <p className="jr-hint">{sideName(book, foe)}还没加入：开任务后把房间号发给对方，对方入座就会加入这个战役。</p>}
      </header>
      <div className="jr-map">
        <svg className="jr-lines" viewBox="0 0 100 100" preserveAspectRatio="none" aria-hidden>
          {lines.map(([a, b, open], i) => (
            <line key={i} x1={a.x} y1={a.y} x2={b.x} y2={b.y} className={open ? "open" : undefined} vectorEffect="non-scaling-stroke" />
          ))}
        </svg>
        <ol className="jr-route">
          {stops.map((st, i) => {
            const cls = ["jr-stop", st.kind, st.done ? "done" : "next", st.abandoned ? "abandoned" : "", st.winner ? `win-${st.winner}` : "", st.beside ? "beside" : ""]
              .filter(Boolean)
              .join(" ");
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
                  ) : picking ? (
                    <span className="jr-act">
                      <button className={picking.has(st.id) ? "story-go" : "story-quiet"} aria-pressed={picking.has(st.id)} onClick={() => toggle(st.id)}>
                        {picking.has(st.id) ? "已翻开" : "翻开"}
                      </button>
                    </span>
                  ) : mayStart ? (
                    <span className="jr-act">
                      <button className={st.kind === "side" ? "story-quiet" : "story-go"} disabled={busy || !scenario(st.id)} onClick={() => onStart(st.id)}>
                        开始任务
                      </button>
                    </span>
                  ) : (
                    st === firstNext && <span className="jr-result">等{sideName(book, chooser!)}选择</span>
                  )}
                </div>
              </li>
            );
          })}
        </ol>
        {(waiting || skipId || canWiden || canRegister) && (
          <div className="jr-tools">
            {waiting && <span className="jr-note">{chooser === progress.you ? "没有能打的可选任务" : `等${sideName(book, chooser!)}选择`}</span>}
            {canWiden && progress.next.length === 0 && <span className="jr-note">登记的支线都不能打了</span>}
            {canWiden && (
              <button className="story-quiet" disabled={busy} onClick={() => onChoices!([])}>
                放宽回全部
              </button>
            )}
            {canRegister &&
              (picking ? (
                <>
                  <button className="story-go" disabled={busy || picking.size === 0} onClick={() => (onChoices!([...picking]), setPicking(null))}>
                    只在翻开的里选
                  </button>
                  <button className="story-quiet" onClick={() => setPicking(null)}>
                    取消
                  </button>
                </>
              ) : (
                <button className="story-quiet" disabled={busy} onClick={() => setPicking(new Set())}>
                  登记翻开的支线
                </button>
              ))}
            {skipId && (
              <button className="story-quiet" disabled={busy} onClick={() => press("skip", () => onSkip!(skipId))}>
                {armed === "skip" ? "再点一次确认跳过" : "跳过这个可选任务"}
              </button>
            )}
          </div>
        )}
      </div>
      {finished && <p className="jr-end">{progress.campaignWinner ? `战役结束，${sideName(book, progress.campaignWinner)}胜利` : "战役完成"}</p>}
    </section>
  );
}
