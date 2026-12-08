// 战役剧本的仪式界面：任务简报、回合横幅、剧情通讯、待触发事件、任务结束。
// 只管展示和本地交互；触发、结算这些操作由调用方接到后端。
//
// 样式是一套通用的科幻军事风格，按“谁在看”换皮：指挥官方冷灰、黑、红，规整；英雄方暖橙、沙色、旧化。
// 阵营颜色、徽记、背景图来自内容包（故事书的 sides / background），没有时用默认色、不画徽记。

import { useEffect, useRef, useState, type CSSProperties, type ReactNode } from "react";
import { createPortal } from "react-dom";
import { assetUrl } from "../api/rest";
import type { CampaignValue, MapDef, ScenarioDef, Seat } from "../api/types";
import { MapThumb } from "../table/MapThumb";
import { origName, zhName } from "../table/labels";
import { bookName, cn, sideName, storyOrig, storyZh, type MissionResult, type PendingEvent, type StoryEvent, type Storybook, type StoryState, type StoryText } from "./story";
import "./story.css";

/** 换皮用的类名和变量：阵营色、背景图。旁观按英雄方显示。 */
export function skin(book: Storybook | null | undefined, seat: Seat | null, extra = ""): { className: string; style: CSSProperties } {
  const style: Record<string, string> = {};
  const c1 = book?.sides.p1.color?.trim();
  const c2 = book?.sides.p2.color?.trim();
  if (c1) style["--side-p1"] = c1;
  if (c2) style["--side-p2"] = c2;
  if (book?.background) style["--story-bg"] = `url("${assetUrl(book.background)}")`;
  return { className: `story-skin skin-${seat ?? "p2"} ${extra}`.trim(), style: style as CSSProperties };
}

export function Emblem({ book, seat, className }: { book?: Storybook | null; seat: Seat; className: string }) {
  const id = book?.sides[seat].emblem;
  return id ? <img className={className} src={assetUrl(id)} alt="" draggable={false} /> : null;
}

/** 自己这方排前面；旁观按英雄方先。 */
const sidesFor = (seat: Seat | null): Seat[] => (seat === "p1" ? ["p1", "p2"] : ["p2", "p1"]);

function Paras({ text, className }: { text: string; className: string }) {
  const parts = text.split(/\n+/).filter((p) => p.trim());
  return (
    <div className={className}>
      {parts.map((p, i) => (
        <p key={i}>{p}</p>
      ))}
    </div>
  );
}

function St({ t }: { t: StoryText }) {
  return <span title={storyOrig(t)}>{storyZh(t)}</span>;
}

/** Esc 关掉一层；输入框里不响应。 */
function useEsc(onClose: () => void) {
  const ref = useRef(onClose);
  ref.current = onClose;
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.target instanceof HTMLElement && e.target.closest("input, textarea, select")) return;
      if (e.key === "Escape") ref.current();
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, []);
}

/** 盖满整屏的一层挂到 body 上：桌面的地图区域有尺寸隔离，fixed 定位会被限制在地图里。 */
const toBody = (node: ReactNode) => createPortal(node, document.body);

/**
 * 任务简报：进入任务房间时盖在桌面上。左边是全息地图，右边是简报和双方目标。
 * 没有剧本时只有任务名、地图和场景备注。关掉只影响自己这一侧，顶栏可以再打开。
 */
export function Briefing(props: { book?: Storybook | null; story?: StoryState | null; scenario?: ScenarioDef; map?: MapDef; seat: Seat | null; onStart: () => void }) {
  const { book, story, scenario, map, seat, onStart } = props;
  useEsc(onStart);
  const no = story?.missionNo;
  const text = story?.briefing ? storyZh(story.briefing) : scenario?.notes?.trim();
  const objectives = sidesFor(seat).filter((s) => story?.objectives[s]?.length);
  const s = skin(book, seat, "story-veil brief-veil");
  return toBody(
    <div className={s.className} style={s.style}>
      <article className="briefing sk-panel" role="dialog" aria-labelledby="brief-title">
        <header className="brief-head">
          <Emblem book={book} seat={seat ?? "p2"} className="brief-emblem" />
          <div className="brief-titles">
            {(no || book) && (
              <p className="brief-meta">
                {no ? <span>任务{cn(no)}</span> : null}
                {book && <span>{bookName(book)}</span>}
              </p>
            )}
            <h1 id="brief-title" title={scenario ? origName(scenario) : undefined}>
              {scenario ? zhName(scenario) : "任务"}
            </h1>
          </div>
        </header>
        <div className="brief-body">
          {map && (
            <figure className="brief-holo">
              <MapThumb map={map} />
            </figure>
          )}
          <div className="brief-copy">
            {text && <Paras className="brief-text" text={text} />}
            {objectives.length > 0 && (
              <section className="brief-objs">
                {objectives.map((o) => (
                  <div key={o} className={`brief-obj side-${o}`}>
                    <h2>
                      <Emblem book={book} seat={o} className="mini-emblem" />
                      {sideName(book, o)}
                    </h2>
                    {story!.objectives[o]!.map((t, i) => (
                      <p key={i}>
                        <St t={t} />
                      </p>
                    ))}
                  </div>
                ))}
              </section>
            )}
          </div>
        </div>
        <footer className="brief-foot">
          <button className="story-go" autoFocus onClick={onStart}>
            开始
          </button>
        </footer>
      </article>
    </div>,
  );
}

/** 回合开始的横幅，几秒后自己淡出（hold 时常驻，给样例页截图用）。放在地图区域里。 */
export function RoundBanner(props: { book?: Storybook | null; seat: Seat | null; round: number; threat?: { from: number; to: number } | null; hold?: boolean; onDone?: () => void }) {
  const { book, seat, round, threat, hold, onDone } = props;
  const s = skin(book, seat, hold ? "round-banner hold" : "round-banner");
  return (
    <div className={s.className} style={s.style} role="status" onAnimationEnd={(e) => e.target === e.currentTarget && onDone?.()}>
      <p className="rb-no">
        第 <b>{round}</b> 回合
      </p>
      {threat && threat.to !== threat.from && (
        <p className="rb-threat">
          威胁值 <b>{threat.from}</b> → <b>{threat.to}</b>
        </p>
      )}
    </div>
  );
}

/**
 * 剧情通讯：从地图右上角弹出，不挡战场中间。一次触发可能连着几条，逐条读。
 * 剧情文字下面列出平台这次自动做了什么，新公布的目标单独列出来。
 */
export function StoryComm(props: { events: StoryEvent[]; book?: Storybook | null; seat: Seat | null; round: number; onDone: () => void }) {
  const { events, book, seat, round, onDone } = props;
  const [i, setI] = useState(0);
  useEsc(onDone);
  const e = events[Math.min(i, events.length - 1)];
  if (!e) return null;
  const last = i >= events.length - 1;
  const objectives = sidesFor(seat).filter((o) => e.objectives?.[o]);
  const s = skin(book, seat, "story-comm sk-panel");
  return (
    <aside key={e.id} className={s.className} style={s.style} role="dialog" aria-labelledby="comm-title">
      <header className="comm-head">
        <i className="comm-signal" aria-hidden>
          <b />
          <b />
          <b />
        </i>
        <span>第 {round} 回合</span>
        {events.length > 1 && (
          <span className="comm-count">
            {i + 1} / {events.length}
          </span>
        )}
      </header>
      <h2 id="comm-title">
        <St t={e.title} />
      </h2>
      <Paras className="comm-text" text={storyZh(e.text)} />
      {e.actions.length > 0 && (
        <ul className="comm-actions">
          {e.actions.map((a, k) => (
            <li key={k}>{a}</li>
          ))}
        </ul>
      )}
      {objectives.map((o) => (
        <p key={o} className={`comm-obj side-${o}`}>
          <b>{sideName(book, o)}新目标</b>
          <St t={e.objectives![o]!} />
        </p>
      ))}
      <footer className="comm-foot">
        <button className="story-go" autoFocus onClick={() => (last ? onDone() : setI(i + 1))}>
          {last ? "收到" : "下一条"}
        </button>
      </footer>
    </aside>
  );
}

/**
 * 指挥官方才看得到：平台判断不了的事件，条件满足时点一下触发。
 * 触发后剧情会公开给对方，撤销也收不回已经读到的文字，所以点两下才生效。
 */
export function PendingEvents({ book, pending, note, onTrigger }: { book?: Storybook | null; pending: PendingEvent[]; note?: string | null; onTrigger: (id: string) => void }) {
  const [armed, setArmed] = useState<string | null>(null);
  useEffect(() => {
    if (!armed) return;
    const t = setTimeout(() => setArmed(null), 3000);
    return () => clearTimeout(t);
  }, [armed]);
  if (pending.length === 0) return null;
  const s = skin(book, "p1", "story-pending sk-panel");
  return (
    <section className={s.className} style={s.style}>
      <h3>待触发</h3>
      <ul>
        {pending.map((p) => (
          <li key={p.id}>
            <div>
              <b>
                <St t={p.title} />
              </b>
              <span>
                <St t={p.hint} />
              </span>
            </div>
            <button
              className={armed === p.id ? "armed" : undefined}
              onClick={() => {
                if (armed !== p.id) return setArmed(p.id);
                setArmed(null);
                onTrigger(p.id);
              }}
            >
              {armed === p.id ? "确认触发" : "触发"}
            </button>
          </li>
        ))}
      </ul>
      {note && <p className="error">{note}</p>}
    </section>
  );
}

const valueText = (v: CampaignValue) => `${v.value > 0 ? "+" : ""}${v.value}`;

/** 任务结束：胜方徽记落定、结局文字、双方奖励。奖励在结算弹窗里预填，双方还能再改。 */
export function MissionEnd(props: { result: MissionResult; book?: Storybook | null; scenario?: ScenarioDef; seat: Seat | null; settled?: boolean; onSettle: () => void; onClose: () => void; campaignHref?: string }) {
  const { result, book, scenario, seat, settled, onSettle, onClose, campaignHref } = props;
  useEsc(onClose);
  const w = result.winner;
  const s = skin(book, seat, `story-veil end-veil win-${w}`);
  const emblem = book?.sides[w].emblem;
  return toBody(
    <div className={s.className} style={s.style}>
      <article className="mission-end sk-panel" role="dialog" aria-labelledby="me-verdict">
        <div className={emblem ? "me-mark" : "me-mark bare"} aria-hidden>
          {emblem ? <img src={assetUrl(emblem)} alt="" draggable={false} /> : <i />}
        </div>
        {scenario && <p className="me-mission">{zhName(scenario)}</p>}
        <h1 id="me-verdict" className="me-verdict">
          {sideName(book, w)}胜利
        </h1>
        <Paras className="me-text" text={storyZh(result.text)} />
        <section className="me-rewards">
          {sidesFor(seat).map((o) => (
            <div key={o} className={`me-side side-${o}`}>
              <h2>
                <Emblem book={book} seat={o} className="mini-emblem" />
                {sideName(book, o)}
              </h2>
              {result.rewards[o]?.length ? (
                <ul>
                  {result.rewards[o].map((v, i) => (
                    <li key={i}>
                      <span>{v.group ? `${v.group} ${v.name}` : v.name}</span>
                      <b>{valueText(v)}</b>
                    </li>
                  ))}
                </ul>
              ) : (
                <p className="me-none">没有奖励</p>
              )}
            </div>
          ))}
        </section>
        <footer className="me-foot">
          <button className="story-quiet" onClick={onClose}>
            看看桌面
          </button>
          {settled ? (
            campaignHref && (
              <a className="story-go" href={campaignHref}>
                回到战役
              </a>
            )
          ) : (
            <button className="story-go" autoFocus onClick={onSettle}>
              结算奖励
            </button>
          )}
        </footer>
      </article>
    </div>,
  );
}
