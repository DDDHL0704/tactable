// 战役剧本的仪式界面：任务简报、回合横幅、剧情通讯、待触发事件、任务结束。
// 只管展示和本地交互；触发、结算这些操作由调用方接到后端。
//
// 样式是一套通用的科幻军事风格，按“谁在看”换皮：指挥官方冷灰、黑、红，规整；英雄方暖橙、沙色、旧化。
// 阵营颜色、徽记、背景图来自内容包（故事书的 sides / background），没有时用默认色、不画徽记。
// 数据形状见 story.ts（CONTRACT 第 11 节）。

import { useEffect, useLayoutEffect, useRef, useState, type ComponentProps, type CSSProperties, type ReactNode } from "react";
import { createPortal } from "react-dom";
import { assetUrl } from "../api/rest";
import type { MapDef, ScenarioDef, Seat } from "../api/types";
import { MapThumb } from "../table/MapThumb";
import { origName, zhName } from "../table/labels";
import {
  bookName,
  resultRewards,
  resultSummaries,
  sideName,
  storyOrig,
  storyZh,
  type MissionResult,
  type MissionScript,
  type Objective,
  type PendingEvent,
  type RewardCalculation,
  type StoryEvent,
  type Storybook,
  type StoryState,
  type StoryText,
} from "./story";
import { isStep } from "./storyNews";
import "./story.css";

/** 换皮用的类名和变量：阵营色、背景图（先用这一方自己的，没有再用书的公共背景）。旁观按英雄方显示。 */
export function skin(book: Storybook | null | undefined, seat: Seat | null, extra = ""): { className: string; style: CSSProperties } {
  const style: Record<string, string> = {};
  const c1 = book?.sides.p1.color?.trim();
  const c2 = book?.sides.p2.color?.trim();
  if (c1) style["--side-p1"] = c1;
  if (c2) style["--side-p2"] = c2;
  const bg = (seat && book?.sides[seat].background) || book?.background;
  if (bg) style["--story-bg"] = `url("${assetUrl(bg)}")`;
  return { className: `story-skin skin-${seat ?? "p2"} ${extra}`.trim(), style: style as CSSProperties };
}

/**
 * 故事书战役里座位色改用阵营色：在根节点覆盖 --p1 / --p2，侧栏、顶栏、地图、弹出层和 3D 底座都跟着变，离开页面还原。
 * 用 layout effect：它在所有子组件的普通 effect 之前跑，3D 桌面第一次建棋子时读到的已经是阵营色。
 * 书里没写颜色的一方保持默认座位色。
 */
export function useSeatPalette(book: Storybook | null | undefined) {
  const c1 = book?.sides.p1.color?.trim() ?? "";
  const c2 = book?.sides.p2.color?.trim() ?? "";
  useLayoutEffect(() => {
    const root = document.documentElement.style;
    const set: [string, string][] = [];
    if (c1) set.push(["p1", c1]);
    if (c2) set.push(["p2", c2]);
    for (const [s, c] of set) {
      root.setProperty(`--${s}`, c);
      root.setProperty(`--${s}-soft`, `color-mix(in srgb, ${c} 12%, transparent)`);
    }
    return () => {
      for (const [s] of set) {
        root.removeProperty(`--${s}`);
        root.removeProperty(`--${s}-soft`);
      }
    };
  }, [c1, c2]);
}

export function Emblem({ book, seat, className }: { book?: Storybook | null; seat: Seat; className: string }) {
  const id = book?.sides[seat].emblem;
  return id ? <img className={className} src={assetUrl(id)} alt="" draggable={false} /> : null;
}

/** 自己这方排前面；旁观按英雄方先。 */
export const sidesFor = (seat: Seat | null): Seat[] => (seat === "p1" ? ["p1", "p2"] : ["p2", "p1"]);

export function Paras({ text, className }: { text: string; className: string }) {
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
export function useEsc(onClose: () => void) {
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
/** 讲规则的一段：提到标记、生命、上锁、检定这些，又没有“你们”和对话。 */
const RULE = /【|任务标记|生命|上锁|上了锁|已锁|锁住|锁定|检定|互动|任务(?:结束|进入|推进)|推进任务|单位|不能|无法|视为|部署|开局|起始|每轮|轮末|第 ?\d+ 轮|板块|棋子|玩家|改为|放到一旁|\d 格|操控|忽略|以下|效果|威胁/;
/**
 * 任务书的简报都是先讲故事、再写规则（哪扇门锁着、终端几点生命），中间没有分界字段。从第一段讲规则的起算规则，其余是故事。
 * 分早分晚只影响两块谁先谁后，内容一段不少。
 */
export function splitBrief(text: string): { tale: string; rules: string } {
  const parts = text.split(/\n+/).filter((p) => p.trim());
  const at = parts.findIndex((p) => RULE.test(p) && !/你们|“/.test(p));
  return at < 0 ? { tale: text, rules: "" } : { tale: parts.slice(0, at).join("\n"), rules: parts.slice(at).join("\n") };
}

export const toBody = (node: ReactNode) => createPortal(node, document.body);

/**
 * 任务简报：进入任务房间时盖在桌面上。先是双方目标，紧跟着规则（门锁、终端生命这些），再往下是故事；左边是全息地图。
 * 没有剧本时只有任务名、地图和场景备注。关掉只影响自己这一侧，顶栏可以再打开。
 */
export function Briefing(props: {
  book?: Storybook | null;
  story?: StoryState | null;
  scenario?: ScenarioDef;
  map?: MapDef;
  /** 摆在明处的终端，画在小地图上：开始以后照着认路。 */
  terminals?: ComponentProps<typeof MapThumb>["marks"];
  seat: Seat | null;
  /** 本局已经有人激活过：重开简报时不再说“先激活一名英雄”，也不写“开始”，免得以为要重开一局。 */
  started?: boolean;
  /** 开打前还有一方要先布置（摆英雄、放开场的单位）。 */
  setup?: Seat | null;
  onStart: () => void;
}) {
  const { book, story, scenario, map, terminals, seat, started, setup, onStart } = props;
  useEsc(onStart);
  const no = story?.missionNo;
  const { tale, rules } = story?.briefing ? splitBrief(storyZh(story.briefing)) : { tale: scenario?.notes?.trim(), rules: "" };
  const objectivesOf = (o: Seat) => story?.objectives.filter((x) => x.seat === o) ?? [];
  const objectives = sidesFor(seat).filter((o) => objectivesOf(o).length);
  // 底栏一句话说第一步：战役每轮英雄方先手（规则参考第 3 页）。只在本局还没人激活过时说，之后重开简报不再提。
  // 点了开始先轮到谁布置，就先写谁，不然看着是英雄方先动、接着却在等对面。
  const first = story && book && !started ? (setup === "p2" ? `${sideName(book, "p2")}先布置，再激活一名英雄。` : `${setup ? `${sideName(book, setup)}先布置，之后` : ""}${sideName(book, "p2")}先手，先激活一名英雄。`) : null;
  const s = skin(book, seat, "story-veil brief-veil");
  return toBody(
    <div className={s.className} style={s.style}>
      <article className="briefing sk-panel" role="dialog" aria-labelledby="brief-title">
        <header className="brief-head">
          <Emblem book={book} seat={seat ?? "p2"} className="brief-emblem" />
          <div className="brief-titles">
            {(no || book) && (
              <p className="brief-meta">
                {no ? <span>{`第 ${no} 场`}</span> : null}
                {book && <span>{bookName(book)}</span>}
              </p>
            )}
            <h1 id="brief-title" title={scenario ? origName(scenario) : undefined}>
              {scenario ? zhName(scenario) : "任务"}
            </h1>
          </div>
        </header>
        <div className="brief-main">
          {/* 双方怎么赢排在最前面，不跟着正文滚走。 */}
          {objectives.length > 0 && (
            <section className="brief-objs">
              {objectives.map((o) => (
                <div key={o} className={`brief-obj side-${o}`}>
                  <h2>
                    <Emblem book={book} seat={o} className="mini-emblem" />
                    {sideName(book, o)}
                  </h2>
                  {objectivesOf(o).map((t) => (
                    <p key={t.id}>
                      <St t={t} />
                    </p>
                  ))}
                </div>
              ))}
            </section>
          )}
          <div className={rules ? "brief-body ruled" : "brief-body"}>
            {rules && <Paras className="brief-text brief-rules" text={rules} />}
            {map && (
              <figure className="brief-holo">
                <MapThumb map={map} marks={terminals} />
              </figure>
            )}
            <div className="brief-copy">
              {story?.opening && <Paras className="brief-text brief-opening" text={storyZh(story.opening)} />}
              {tale && <Paras className="brief-text" text={tale} />}
            </div>
          </div>
        </div>
        <footer className="brief-foot">
          {first && <p className="brief-first">{first}</p>}
          <button className="story-go" autoFocus onClick={onStart}>
            {started ? "继续" : "开始"}
          </button>
        </footer>
      </article>
    </div>,
  );
}

/** 跳过可选任务后读的那段剧情，盖在战役页上。 */
export function SkipTale({ book, seat, story, onDone }: { book?: Storybook | null; seat: Seat | null; story: StoryText; onDone: () => void }) {
  useEsc(onDone);
  const s = skin(book, seat, "story-veil");
  return toBody(
    <div className={s.className} style={s.style}>
      <article className="skip-tale sk-panel" role="dialog" aria-label="跳过任务后的剧情">
        <Paras className="brief-text" text={storyZh(story)} />
        <button className="story-go" autoFocus onClick={onDone}>
          继续
        </button>
      </article>
    </div>,
  );
}

/** 一次触发常连着几条：流程步骤并进后面有正文的那一页，只列它做了什么，不单独占一页让人点。 */
function commPages(events: StoryEvent[]) {
  const pages: { event: StoryEvent; actions: string[] }[] = [];
  let steps: StoryEvent[] = [];
  const done = (list: StoryEvent[]) => list.flatMap((e) => e.actions);
  for (const e of events) {
    if (isStep(e)) steps.push(e);
    else {
      pages.push({ event: e, actions: done([...steps, e]) });
      steps = [];
    }
  }
  if (steps.length && pages.length) pages[pages.length - 1].actions.push(...done(steps));
  else if (steps.length) pages.push({ event: steps.find((e) => e.actions.length) ?? steps[0], actions: done(steps) });
  return pages;
}

/**
 * 剧情通讯：有正文的（told）摆在正中间念，桌面先停住；只是流程步骤的从地图右上角弹出，过几秒自己收。
 * 一次触发可能连着几条，逐条读。先是剧情文字，接着是新目标，再列出平台这次自动做了什么。
 * reasons：按事件编号给出的触发原因（#260，取自同一批日志），没有就只写回合。
 */
export function StoryComm(props: {
  events: StoryEvent[];
  objectives?: Objective[];
  book?: Storybook | null;
  seat: Seat | null;
  round: number;
  reasons?: Record<string, string>;
  told?: boolean;
  onDone: () => void;
}) {
  const { book, seat, round, told, onDone } = props;
  const [i, setI] = useState(0);
  const [held, setHeld] = useState(false);
  useEsc(onDone);
  const pages = commPages(props.events);
  const page = pages[Math.min(i, pages.length - 1)];
  const e = page.event;
  const last = i >= pages.length - 1;
  const next = () => (last ? onDone() : setI(i + 1));
  // 没有正文的只是流程步骤，日志里也有，过几秒自己翻过去，不用双方逐条点。带新目标的、只有英雄方看得到的情报留着等人看。
  const step = isStep(e) && !(last && props.objectives?.length);
  // 对方那边在记账、自己这边什么内容都看不到：不弹空框。
  const empty = pages.length === 1 && step && !page.actions.length;
  const go = useRef(next);
  go.current = next;
  useEffect(() => {
    if (!step || held) return;
    const t = setTimeout(() => go.current(), empty ? 0 : 5000);
    return () => clearTimeout(t);
  }, [step, held, empty, e.id, e.seq]);
  if (empty) return null;
  const fresh = last ? (props.objectives ?? []) : [];
  const objectives = sidesFor(seat).flatMap((o) => fresh.filter((x) => x.seat === o));
  const s = skin(book, seat, "story-comm sk-panel");
  const card = (
    <aside key={`${e.id}:${e.seq}`} className={s.className} style={s.style} role="dialog" aria-modal={told} aria-labelledby="comm-title" onMouseEnter={() => setHeld(true)} onMouseLeave={() => setHeld(false)}>
      <header className="comm-head">
        <i className="comm-signal" aria-hidden>
          <b />
          <b />
          <b />
        </i>
        {/* 回合开始、结束这类原因本身带回合，不再重复写。 */}
        {!props.reasons?.[e.id]?.startsWith("第 ") && <span>第 {round} 回合</span>}
        {props.reasons?.[e.id] && <span>{props.reasons[e.id]}</span>}
        {e.onlySeat && (e.text || e.onlySeat === "p2") && <span className="comm-only">对方看不到</span>}
        {pages.length > 1 && (
          <span className="comm-count">
            {i + 1} / {pages.length}
          </span>
        )}
      </header>
      <div className="comm-body">
        <h2 id="comm-title">
          <St t={e.title} />
        </h2>
        {e.text && <Paras className="comm-text" text={storyZh(e.text)} />}
        {objectives.map((o) => (
          <p key={o.id} className={`comm-obj side-${o.seat}`}>
            <b>{sideName(book, o.seat)}新目标</b>
            <St t={o} />
          </p>
        ))}
        {page.actions.length > 0 && (
          <ul className="comm-actions">
            {page.actions.filter((a, k) => a !== page.actions[k - 1]).map((a, k) => (
              <li key={k} style={{ "--i": k } as CSSProperties}>{a}</li>
            ))}
          </ul>
        )}
      </div>
      <footer className="comm-foot">
        {!last && (
          <button className="story-quiet" onClick={onDone}>
            跳过全部
          </button>
        )}
        <button className="story-go" autoFocus onClick={next}>
          {last ? "收到" : "下一条"}
        </button>
      </footer>
    </aside>
  );
  return told ? toBody(<div className="comm-veil">{card}</div>) : card;
}

/** 奖励怎么算的（#263）：默认收成一行，点开逐条列出。结局页、结算弹窗共用。 */
export function RewardMath({ items, className }: { items?: RewardCalculation[] | null; className?: string }) {
  if (!items?.length) return null;
  return (
    <details className={`reward-math ${className ?? ""}`}>
      <summary>奖励怎么算的</summary>
      <ul>
        {items.map((c, i) => (
          <li key={i}>{c.text}</li>
        ))}
      </ul>
    </details>
  );
}

/**
 * 两下确认：第一下变成“确认…”，再点才生效，点别处就算了。不计时：后果写在问句里，要让人看完（审计二 107～109）。
 * 问句跟着桌面变的（交给谁、结束哪个阶段）把桌面序号传进来：序号一变，第一下就不算数，要从头再点。
 */
export function useArm(seq?: number) {
  const [first, setFirst] = useState<{ id: string; seq?: number } | null>(null);
  useEffect(() => {
    if (!first) return;
    // 在捕获阶段听：点第一下的那次点击已经过了这里，不会当场把自己取消。
    // 等这次点击派发完再清：点的就是这个键，press 已经执行；点的是另一个要确认的键，first 已经换成它，都不用管。
    const away = () => setTimeout(() => setFirst((now) => (now === first ? null : now)));
    document.addEventListener("click", away, true);
    return () => document.removeEventListener("click", away, true);
  }, [first]);
  const armed = first && first.seq === seq ? first.id : null;
  const press = (id: string, go: () => void) => {
    if (armed !== id) return setFirst({ id, seq });
    setFirst(null);
    go();
  };
  return { armed, press };
}

/**
 * 指挥官方才看得到的剧本控制，放在指挥官自己的侧栏里：
 * 开局摆不下要手动处理的提示、平台判断不了要点一下的事件、人工裁定结束任务。
 * 触发和结束都会公开给对方，撤销也收不回已经读到的文字，所以点两下才生效。
 */
export function StoryCommand(props: {
  book?: Storybook | null;
  notes: string[];
  pending: PendingEvent[];
  /** 换图事件：按钮改成“换图”，点了打开换图规划，不用点两下。 */
  switches?: Set<string>;
  results: MissionScript["results"];
  /** 算结局奖励要用的：哪本故事书、几名英雄、现在的计数。 */
  rewardsAt: Parameters<typeof resultRewards>[1];
  note?: string | null;
  onTrigger: (eventId: string) => void;
  onSwitch?: (eventId: string) => void;
  onEnd: (resultId: string) => void;
}) {
  const { book, notes, pending, switches, results, rewardsAt, note, onTrigger, onSwitch, onEnd } = props;
  const { armed, press } = useArm();
  if (!notes.length && !pending.length && !results.length) return null;
  const s = skin(book, "p1", "story-pending sk-panel");
  const summaries = resultSummaries(results);
  return (
    <section className={s.className} style={s.style}>
      {notes.length > 0 && (
        <div className="sp-notes">
          <h3>开局</h3>
          {notes.map((n, i) => (
            <p key={i}>{n}</p>
          ))}
        </div>
      )}
      {pending.length > 0 && (
        <div>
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
                {switches?.has(p.id) && onSwitch ? (
                  <button onClick={() => onSwitch(p.id)}>换图</button>
                ) : (
                  <button className={armed === `e:${p.id}` ? "armed" : undefined} onClick={() => press(`e:${p.id}`, () => onTrigger(p.id))}>
                    {armed === `e:${p.id}` ? "确认触发" : "触发"}
                  </button>
                )}
              </li>
            ))}
          </ul>
        </div>
      )}
      {results.length > 0 && (
        <details className="sp-end">
          <summary>结束任务</summary>
          <ul>
            {results.map((r, i) => {
              const rewards = resultRewards(r.rewards, rewardsAt);
              return (
                <li key={r.id} className={r.winner ? `side-${r.winner}` : undefined}>
                  <div>
                    <b>{r.winner ? `${sideName(book, r.winner)}胜` : "共同结局"}</b>
                    <span title={storyOrig(r.story)}>{summaries[i]}</span>
                    {/* 写“另得”：这里只有结局自带的，任务和路线给的不算在内，合计在结算页。 */}
                    {(["p1", "p2"] as const).map((o) => rewards[o].length > 0 && (
                      <small key={o}>
                        {sideName(book, o)}另得 {rewards[o].join(" · ")}
                      </small>
                    ))}
                  </div>
                  <button className={armed === `r:${r.id}` ? "armed" : undefined} onClick={() => press(`r:${r.id}`, () => onEnd(r.id))}>
                    {armed === `r:${r.id}` ? "确认结束" : "结束"}
                  </button>
                </li>
              );
            })}
          </ul>
        </details>
      )}
      {note && <p className="error">{note}</p>}
    </section>
  );
}

export type RewardLines = Record<Seat, { label: string; delta: string }[]>;

/** 确认结算：点两下才交。结算后桌面只读，点一下先变成确认问句，再点一次才交。问句要看完，不会过几秒自己变回去。 */
export function useConfirm({ lines, rewardReady, onRetryRewards, onConfirm }: { lines?: RewardLines | null; rewardReady?: boolean; onRetryRewards?: () => void; onConfirm?: () => Promise<string | null> }) {
  // 需要对照存档时，这一份明细读完才能结算。换一份明细后上一次点的确认也作废。
  const waiting = !rewardReady && Boolean(onConfirm || onRetryRewards);
  const [armed, setArmed] = useState(false);
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<string | null>(null);
  useEffect(() => setArmed(false), [lines]);
  const confirmNow = async () => {
    if (!onConfirm || waiting) return;
    if (!armed) return setArmed(true);
    setArmed(false);
    setBusy(true);
    setFailure(await onConfirm());
    setBusy(false);
  };
  return { waiting, armed, busy, failure, confirmNow };
}

/**
 * 任务结束：胜方徽记落定、结局和尾声、双方奖励。
 * 奖励是结算预填比存档多出来的部分（已结算的看实际记下的变化）；预填在结算弹窗里双方还能再改。
 * 没有单一胜方时（共同结局）不落徽记，标题写“任务结束”。
 */
export function MissionEnd(props: {
  result: MissionResult;
  /** 因为哪一条结束、结束时的局面（见 goals.ts 的 endReason 和 standing）。 */
  why: string | null;
  state: string;
  book?: Storybook | null;
  scenario?: ScenarioDef;
  seat: Seat | null;
  settled?: boolean;
  lines?: RewardLines | null;
  /** 明细是按当前预填和存档版本读出来的；没对上时照样显示上一份，但不让确认。 */
  rewardReady?: boolean;
  rewardError?: string;
  onRetryRewards?: () => void;
  notes?: string[] | null;
  /** 奖励怎么算的（#263），默认收着。 */
  calculations?: RewardCalculation[] | null;
  /** 打开结算弹窗：要手选英雄（手动结束的任务）或想改预填时用。 */
  onSettle: () => void;
  onClose: () => void;
  campaignHref?: string;
  /** 结算成了接着去哪，写在第二下的键上。 */
  onward: string;
  /** 轮到自己定的奖励待选（campaign.reward）：提示和选项。没选完不能结算。 */
  choice?: ReactNode;
  /** 奖励待选在等哪一方（阵营名）：底部按钮写明在等谁，也不能结算。 */
  waitingFor?: string | null;
  /** 奖励牌和资源的去向（已选的英雄、延后的条目）。 */
  grants?: ReactNode;
  /** 服务器自动结束、去向都定了：直接按最新预填结算，不再开弹窗。返回错误文字，成功返回 null。 */
  onConfirm?: () => Promise<string | null>;
}) {
  const { result, why, state, book, scenario, seat, settled, lines, rewardReady, rewardError, onRetryRewards, notes, calculations, onSettle, onClose, campaignHref, choice, waitingFor, grants, onConfirm } = props;
  const { waiting, armed, busy, failure, confirmNow } = useConfirm({ lines, rewardReady, onRetryRewards, onConfirm });
  // 结局文字长时选项在很下面：底部按钮写“先选奖励”，点了滚过去。
  const choiceBox = useRef<HTMLDivElement>(null);
  useEsc(onClose);
  const w = result.winner;
  const s = skin(book, seat, `story-veil end-veil win-${w ?? "none"}`);
  const emblem = w ? book?.sides[w].emblem : null;
  return toBody(
    <div className={s.className} style={s.style}>
      <article className="mission-end sk-panel" role="dialog" aria-labelledby="me-verdict">
        <div className={emblem ? "me-mark" : "me-mark bare"} aria-hidden>
          {emblem ? <img src={assetUrl(emblem)} alt="" draggable={false} /> : <i />}
        </div>
        {scenario && <p className="me-mission">{zhName(scenario)}</p>}
        <h1 id="me-verdict" className="me-verdict">
          {w ? `${sideName(book, w)}胜利` : "任务结束"}
        </h1>
        {why && <p className="me-why">{why}</p>}
        {state && <p className="me-state">{state}</p>}
        <Paras className="me-text" text={storyZh(result.story)} />
        {/* 全书最后一关，任务结局和全书尾声常是同一段，只放一遍。 */}
        {result.epilogue && storyZh(result.epilogue) !== storyZh(result.story) && <Paras className="me-text me-epilogue" text={storyZh(result.epilogue)} />}
        {rewardError && (
          <p className="me-failure">
            读不到奖励明细：{rewardError} <button className="story-quiet" onClick={onRetryRewards}>重试</button>
          </p>
        )}
        {lines && (
          <section className="me-rewards">
            {sidesFor(seat).map((o) => (
              <div key={o} className={`me-side side-${o}`}>
                {/* 胜方徽记顶上已有一个，这里只写阵营名、用阵营色（方向问题 4）。 */}
                <h2>{sideName(book, o)}</h2>
                {lines[o].length ? (
                  <ul>
                    {lines[o].map((v, i) => (
                      <li key={i}>
                        <span>{v.label}</span>
                        <b>{v.delta}</b>
                      </li>
                    ))}
                  </ul>
                ) : (
                  <p className="me-none">没有奖励</p>
                )}
              </div>
            ))}
          </section>
        )}
        <RewardMath items={calculations} className="me-calc" />
        {!settled && choice && (
          <div className="me-pick" ref={choiceBox}>
            {choice}
          </div>
        )}
        {grants}
        {result.after && <Paras className="me-text me-after" text={storyZh(result.after)} />}
        {!settled && notes && notes.length > 0 && (
          <ul className="me-notes">
            {notes.map((n, i) => (
              <li key={i}>{n}</li>
            ))}
          </ul>
        )}
        <footer className="me-foot">
          <button className="story-quiet" onClick={onClose}>
            看看桌面
          </button>
          {failure && <span className="me-failure">{failure}</span>}
          {settled ? (
            campaignHref && (
              <a className="story-go" href={campaignHref}>
                回到战役
              </a>
            )
          ) : waitingFor ? (
            <button className="story-go" disabled>
              等{waitingFor}选奖励
            </button>
          ) : choice ? (
            <button className="story-go" autoFocus onClick={() => choiceBox.current?.scrollIntoView({ behavior: "smooth", block: "center" })}>
              先选奖励
            </button>
          ) : onConfirm ? (
            <>
              <button className="story-quiet" disabled={busy || waiting} onClick={onSettle}>
                手动修正
              </button>
              <button className="story-go" autoFocus disabled={busy || waiting} onClick={() => void confirmNow()}>
                {armed ? `双方结算后不能再动，结算并${props.onward}` : "确认结算"}
              </button>
            </>
          ) : (
            <button className="story-go" autoFocus disabled={waiting} onClick={onSettle}>
              结算奖励
            </button>
          )}
        </footer>
      </article>
    </div>,
  );
}
