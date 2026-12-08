// 战役剧本的仪式界面：任务简报、回合横幅、剧情事件、待触发事件、任务结束。
// 只管展示和本地交互；触发、结算这些操作由调用方接到后端。

import { createContext, useContext, useEffect, useRef, useState } from "react";
import type { CampaignValue, MapDef, ScenarioDef, Seat } from "../api/types";
import { MapThumb } from "../table/MapThumb";
import { origName, zhName } from "../table/labels";
import { bookName, cn, sideName, storyOrig, storyZh, type MissionResult, type PendingEvent, type StoryEvent, type Storybook, type StoryState, type StoryText } from "./story";
import "./story.css";

/** 两版视觉方向（a 军令 / b 书页），给用户挑；选定后去掉另一版。 */
export type Look = "a" | "b";
export const LookContext = createContext<Look>("a");
export const useLook = () => useContext(LookContext);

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

/** Esc / 回车 关掉一层；输入框里不响应。 */
function useKeyClose(onClose: () => void) {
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

/**
 * 任务简报：进入任务房间时盖在桌面上。没有剧本时只有任务名和场景备注。
 * 关掉只影响自己这一侧，随时可以从顶栏再打开。
 */
export function Briefing(props: { book?: Storybook | null; story?: StoryState | null; scenario?: ScenarioDef; map?: MapDef; seat: Seat | null; onStart: () => void }) {
  const { book, story, scenario, map, seat, onStart } = props;
  const look = useLook();
  useKeyClose(onStart);
  const no = story?.missionNo;
  const text = story?.briefing ? storyZh(story.briefing) : scenario?.notes?.trim();
  const objectives = sidesFor(seat).filter((s) => story?.objectives[s]?.length);
  return (
    <div className="story-veil">
      <article className="briefing" role="dialog" aria-labelledby="brief-title">
        <div className="brief-left">
          <header className="brief-head">
            {no ? <p className="brief-no">{look === "b" ? `第${cn(no)}章` : `任务${cn(no)}`}</p> : null}
            <h1 id="brief-title" title={scenario ? origName(scenario) : undefined}>
              {scenario ? zhName(scenario) : "任务"}
            </h1>
            {book && <p className="brief-book">{bookName(book)}</p>}
          </header>
          {map && (
            <figure className="brief-map">
              <MapThumb map={map} />
            </figure>
          )}
        </div>
        <div className="brief-right">
          {text && <Paras className="brief-text" text={text} />}
          {objectives.length > 0 && (
            <section className="brief-objs">
              {objectives.map((s) => (
                <div key={s} className={`brief-obj ${s}`}>
                  <h2>{sideName(book, s)}</h2>
                  {story!.objectives[s]!.map((o, i) => (
                    <p key={i}>
                      <St t={o} />
                    </p>
                  ))}
                </div>
              ))}
            </section>
          )}
          <footer className="brief-foot">
            <button className="story-go" autoFocus onClick={onStart}>
              开始
            </button>
          </footer>
        </div>
      </article>
    </div>
  );
}

/** 回合开始的横幅，几秒后自己淡出（hold 时常驻，给样例页截图用）。 */
export function RoundBanner({ round, threat, hold, onDone }: { round: number; threat?: { from: number; to: number } | null; hold?: boolean; onDone?: () => void }) {
  const look = useLook();
  return (
    <div className={hold ? "round-banner hold" : "round-banner"} role="status" onAnimationEnd={(e) => e.target === e.currentTarget && onDone?.()}>
      <p className="rb-no">{look === "b" ? `第${cn(round)}回合` : `第 ${round} 回合`}</p>
      {threat && threat.to !== threat.from && (
        <p className="rb-threat">
          威胁值 {threat.from} → {threat.to}
        </p>
      )}
    </div>
  );
}

/**
 * 剧情事件：一次触发可能连着几条，逐条读。剧情文字下面列出平台这次自动做了什么，
 * 新公布的目标单独列出来。
 */
export function StoryEventView({ events, book, seat, onDone }: { events: StoryEvent[]; book?: Storybook | null; seat: Seat | null; onDone: () => void }) {
  const [i, setI] = useState(0);
  const e = events[Math.min(i, events.length - 1)];
  const last = i >= events.length - 1;
  const next = () => (last ? onDone() : setI(i + 1));
  useKeyClose(onDone);
  if (!e) return null;
  const objectives = sidesFor(seat).filter((s) => e.objectives?.[s]);
  return (
    <div className="story-veil event-veil">
      <article key={e.id} className="story-event" role="dialog" aria-labelledby="ev-title">
        <h2 id="ev-title">
          <St t={e.title} />
        </h2>
        <Paras className="ev-text" text={storyZh(e.text)} />
        {e.actions.length > 0 && (
          <ul className="ev-actions">
            {e.actions.map((a, k) => (
              <li key={k}>{a}</li>
            ))}
          </ul>
        )}
        {objectives.map((s) => (
          <p key={s} className={`ev-obj ${s}`}>
            <b>{sideName(book, s)}新目标</b>
            <St t={e.objectives![s]!} />
          </p>
        ))}
        <footer className="ev-foot">
          {events.length > 1 && (
            <span className="ev-count">
              {i + 1} / {events.length}
            </span>
          )}
          <button className="story-go" autoFocus onClick={next}>
            继续
          </button>
        </footer>
      </article>
    </div>
  );
}

/**
 * 指挥官方才看得到：平台判断不了的事件，条件满足时点一下触发。
 * 触发后剧情会公开给对方、撤销也收不回已经读到的文字，所以点两下才生效。
 */
export function PendingEvents({ pending, note, onTrigger }: { pending: PendingEvent[]; note?: string | null; onTrigger: (id: string) => void }) {
  const [armed, setArmed] = useState<string | null>(null);
  useEffect(() => {
    if (!armed) return;
    const t = setTimeout(() => setArmed(null), 3000);
    return () => clearTimeout(t);
  }, [armed]);
  if (pending.length === 0) return null;
  return (
    <section className="story-pending">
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

/** 任务结束：揭晓胜方、结局文字、双方奖励。奖励在结算弹窗里预填，双方还能再改。 */
export function MissionEnd(props: { result: MissionResult; book?: Storybook | null; scenario?: ScenarioDef; seat: Seat | null; settled?: boolean; onSettle: () => void; onClose: () => void; campaignHref?: string }) {
  const { result, book, scenario, seat, settled, onSettle, onClose, campaignHref } = props;
  useKeyClose(onClose);
  const verdict = `${sideName(book, result.winner)}胜`;
  return (
    <div className="story-veil end-veil">
      <article className={`mission-end win-${result.winner}`} role="dialog" aria-labelledby="me-verdict">
        <header className="me-head">
          {scenario && <p className="me-mission">{zhName(scenario)}</p>}
          <h1 id="me-verdict" className="me-verdict">
            <span className={[...verdict].length === 4 ? "me-seal seal-4" : "me-seal"}>
              {[...verdict].map((c, i) => (
                <span key={i}>{c}</span>
              ))}
            </span>
          </h1>
        </header>
        <Paras className="me-text" text={storyZh(result.text)} />
        <section className="me-rewards">
          {sidesFor(seat).map((s) => (
            <div key={s} className={`me-side ${s}`}>
              <h2>{sideName(book, s)}</h2>
              {result.rewards[s]?.length ? (
                <ul>
                  {result.rewards[s].map((v, i) => (
                    <li key={i}>
                      <span>{v.group ? `${v.group} ${v.name}` : v.name}</span>
                      <i aria-hidden />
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
    </div>
  );
}
