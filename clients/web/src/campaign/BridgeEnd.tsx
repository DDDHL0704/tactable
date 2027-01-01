import { useEffect, useRef, useState, type CSSProperties, type ReactNode } from "react";
import { assetUrl } from "../api/rest";
import { otherSeat, type CardDef, type LogEntry, type Seat, type UnitDef } from "../api/types";
import { Key } from "../table/BridgeStage";
import { zhName } from "../table/labels";
import { reducedMotion } from "../table/moments";
import { useCardLook } from "./cardLook";
import { CardTrips } from "./CardTrips";
import { extraNotes, summed, tellsMore, type PayPart, type PayRow, type Prize } from "./payout";
import { sideName, storyZh, type MissionResult, type RewardCalculation, type Storybook } from "./story";
import { Emblem, Paras, sidesFor, toBody, useConfirm, useEsc, type RewardLines } from "./StoryParts";
import "./bridge-settle.css";

// “指挥舱”的任务结束。接在战斗画面后面：胜负摆在刚才报伤害的地方，下面还是那台机器，键也在原来的位置。
// 一次只摆一步：要分的先分完，再把双方各得什么摆出来，最后确认。

/** 一名英雄打完是什么样子：负伤翻面后伤害会清掉，也算负伤。 */
export type HeroEnd = { id: string; name: string; image?: string | null; fate: string | null };
/** 轮到自己定的奖励待选：问句、候选，和正在分的是什么。id 每一问不一样。 */
export type RewardPick = { id: string; prompt: string; options: { id: string; label: string }[]; prize: Prize | null; sending: boolean; onPick: (id: string) => void };

type Look = { cards: Map<string, CardDef>; units: Map<string, UnitDef>; heroes: HeroEnd[]; book?: Storybook | null; peek: ReturnType<typeof useCardLook>["look"] };

/** 数目从 0 跳到位，跳一次就停。 */
function Tally({ text }: { text: string }) {
  const [, sign, digits, unit] = /^([+-]?)(\d+)(.*)$/.exec(text) ?? [];
  const goal = Number(digits ?? 0);
  const [n, setN] = useState(() => (reducedMotion() ? goal : 0));
  useEffect(() => {
    if (reducedMotion()) return setN(goal);
    const from = performance.now();
    let frame = requestAnimationFrame(function step(now) {
      const t = Math.min(1, (now - from) / 240);
      setN(Math.round(goal * (1 - (1 - t) ** 2)));
      if (t < 1) frame = requestAnimationFrame(step);
    });
    return () => cancelAnimationFrame(frame);
  }, [goal]);
  if (digits === undefined) return <b>{text}</b>;
  return (
    <b aria-label={text}>
      {sign}
      {n}
      {unit && <i>{unit.trim()}</i>}
    </b>
  );
}

const Portrait = ({ name, image }: { name: string; image?: string | null }) => (image ? <img src={assetUrl(image)} alt="" draggable={false} /> : <b className="bt-initial">{name.slice(0, 1)}</b>);

/** 发给谁：头像挨着名字；人人都有就写每名英雄。 */
function To({ ids, heroes }: { ids: string[]; heroes: HeroEnd[] }) {
  if (!ids.length) return null;
  const who = ids.map((id) => heroes.find((h) => h.id === id)).filter((h) => h !== undefined);
  if (!who.length) return null;
  return (
    <span className="fin-to">
      {who.map((h) => (
        <i key={h.id} data-at={`who:${h.id}`}>
          <Portrait name={h.name} image={h.image} />
        </i>
      ))}
      <span>{who.length > 1 && who.length === heroes.length ? "每名英雄" : who.map((h) => h.name).join("、")}</span>
    </span>
  );
}

function Card({ card, id }: { card?: CardDef; id: string }) {
  const name = card ? zhName(card) : id;
  return card?.image ? <img className="fin-face" src={assetUrl(card.image)} alt={name} draggable={false} /> : <b className="fin-face plain">{name}</b>;
}

/** 摆着看的牌：指着或点一下出大图和中文。at 在这一屏里不重样。 */
function Seen({ id, at, look }: { id: string; at: string; look: Look }) {
  const card = look.cards.get(id);
  return card ? (
    <button type="button" className="fin-card" data-at={`shelf:${id}`} {...look.peek(at, card)}>
      <Card id={id} card={card} />
    </button>
  ) : (
    <Card id={id} />
  );
}

/** 这个数怎么来的。只有一笔时写它的叫法，几笔合成的每笔写上多少。 */
function From({ row: r }: { row: PayRow & { parts?: PayPart[] } }) {
  const crates = (p: PayPart) => p.crates && `${p.from ?? "物资箱"} ${p.crates.count} 个${p.crates.each ? `，每个 ${p.crates.each}` : ""}`;
  if (!r.parts) return (r.crates || r.from) && <small>{crates(r) ?? r.from}</small>;
  return (
    <small className="fin-from">
      {r.parts.map((p, i) => (
        <span key={i}>
          {p.amount} {crates(p) ?? p.from ?? "任务奖励"}
        </span>
      ))}
    </small>
  );
}

/** 一笔所得：数目、牌或者单位，下面写是什么、给谁。 */
function Pay({ row: r, look, waitingFor }: { row: PayRow & { parts?: PayPart[] }; look: Look; waitingFor?: string | null }) {
  const cls = ["fin-pay", r.state, r.was !== undefined && "hand"].filter(Boolean).join(" ");
  const later = r.state === "later" && <small>延后到下次任务</small>;
  const asking = r.state === "asking" && <small>{waitingFor ? `等${waitingFor}定` : "还没定给谁"}</small>;
  if (r.cardIds)
    return (
      <li className={cls}>
        <div className={r.cardIds.length > 2 ? "fin-faces many" : "fin-faces"}>
          {r.cardIds.map((id) => (
            <Seen key={id} id={id} at={`${r.id}:${id}`} look={look} />
          ))}
          {(r.count ?? 1) > 1 && <em>×{r.count}</em>}
        </div>
        <span>{r.cardIds.length > 2 ? `${r.cardIds.length} 张里选一张` : r.cardIds.map((id) => zhName(look.cards.get(id) ?? { name: id })).join(" 或 ")}</span>
        {r.note && tellsMore(r.note) && <small className="fin-note">{r.note}</small>}
        {later || asking || <To ids={r.heroIds} heroes={look.heroes} />}
      </li>
    );
  if (r.draws)
    return (
      <li className={cls}>
        <div className="fin-faces">
          <b className="fin-face back" aria-hidden>
            {look.book?.sides.p1.emblem ? <Emblem book={look.book} seat="p1" className="fin-back" /> : "议程"}
          </b>
        </div>
        <span className="fin-draw">
          下次整备
          <wbr />
          {`多抽\u00a0${r.draws}\u00a0张议程`}
        </span>
        {r.from && <small>{r.from}</small>}
        {r.optional && <small>到时候可以不抽</small>}
      </li>
    );
  if (r.unitId) {
    const u = look.units.get(r.unitId);
    const name = u ? zhName(u) : r.unitId;
    return (
      <li className={cls}>
        <div className="fin-unit">
          <Portrait name={name} image={u?.image} />
        </div>
        <span>{name}</span>
        <small>以后都能用</small>
      </li>
    );
  }
  return (
    <li className={cls}>
      <Tally text={r.amount ?? ""} />
      <span>{r.label}</span>
      <From row={r} />
      {r.was !== undefined && <small className="fin-hand">{r.was ? `手动改过，原来 ${r.was}` : "手动修正"}</small>}
      {later || asking || <To ids={r.heroIds} heroes={look.heroes} />}
    </li>
  );
}

/** 英雄各得多少：一人一张立绘，得了什么写在下面，谁多谁少一眼看得出。 */
function Team({ rows, look }: { rows: PayRow[]; look: Look }) {
  return (
    <ul className="fin-heroes">
      {look.heroes.map((h) => {
        const mine = summed(rows.filter((r) => r.heroIds.includes(h.id)).map((r) => ({ ...r, heroIds: [h.id] })));
        return (
          mine.length > 0 && (
            <li key={h.id}>
              <div className="fin-unit" data-at={`who:${h.id}`}>
                <Portrait name={h.name} image={h.image} />
                <strong>{h.name}</strong>
              </div>
              {mine.map((r) => (
                <span key={r.id}>
                  <Tally text={r.amount!} />
                  {r.label}
                  <From row={r} />
                </span>
              ))}
            </li>
          )
        );
      })}
    </ul>
  );
}

/** 一方的所得：归全队的数目排一排，英雄各自的排一排，牌和单位排一排，地方够就并在一行。 */
function Pays({ rows, look, waitingFor }: { rows: PayRow[]; look: Look; waitingFor?: string | null }) {
  const goods = rows.filter((r) => r.cardIds || r.draws || r.unitId);
  // 还没定的、手动改过的单独摆，旁边那句话不能丢。
  const own = rows.filter((r) => !goods.includes(r) && !r.state && r.was === undefined && r.heroIds.some((id) => look.heroes.some((h) => h.id === id)));
  const money = summed(rows.filter((r) => !goods.includes(r) && !own.includes(r)));
  const line = (list: PayRow[], name?: string) =>
    list.length > 0 && (
      <ul className={name}>
        {list.map((r) => (
          <Pay key={r.id} row={r} look={look} waitingFor={waitingFor} />
        ))}
      </ul>
    );
  return (
    <div className="fin-pays">
      {line(money)}
      {own.length > 0 && <Team rows={own} look={look} />}
      {line(goods, "fin-goods")}
    </div>
  );
}

/** 双方所得一屏摆不下时换紧凑的排法（.tight）：牌缩小，字挪到牌右边。先按大的量一遍，摆得下就不换；多 1 像素也算摆不下，不然冒出一条滚动条。 */
function tighten(el: HTMLDivElement | null) {
  if (!el) return;
  const fit = () => {
    el.classList.remove("tight");
    el.classList.toggle("tight", el.scrollHeight > el.clientHeight);
  };
  fit();
  const watch = new ResizeObserver(fit);
  for (const e of [el, ...el.children]) watch.observe(e);
  return () => watch.disconnect();
}

/** 一方占多宽：要摆的东西明显比对面多，就占六成。多抽的议程窄，和别的牌并排，不算进来。 */
function share(pay: Record<Seat, PayRow[]> | null, seat: Seat): string {
  const size = (rows: PayRow[]) => rows.reduce((n, r) => n + (r.draws ? 0 : 1) * Math.max(1, r.cardIds?.length ?? r.heroIds.length), 0);
  return pay && size(pay[seat]) > size(pay[otherSeat(seat)]) + 2 ? "1.5fr" : "1fr";
}

const isFace = (o: { id: string }) => o.id.startsWith("card:") || o.id.startsWith("hero:");

/** 分奖励：正在分的摆左边，候选摆右边。发出去收不回来，所以点只是选中，底座上的键才交。现在领还是延后这类没有图的直接在底座上当键。 */
function Pick({ pick, chosen, onChoose, look }: { pick: RewardPick; chosen: string | null; onChoose: (id: string) => void; look: Look }) {
  const { prize } = pick;
  const faces = pick.options.filter(isFace);
  // 牌面多半是英文，正在分的、选中的那张把中文写在下面。
  const reading = look.cards.get(prize && "cardId" in prize ? prize.cardId : chosen?.startsWith("card:") ? chosen.slice(5) : "");
  return (
    <div className={["bt-screen fin-pick", faces[0]?.id.startsWith("hero:") && "whom", pick.sending && "sent"].filter(Boolean).join(" ")}>
      <p>{prize && faces.length > 0 ? "奖励给谁" : pick.prompt}</p>
      <div>
        {prize && (
          <div className={faces.length ? "fin-prize" : "fin-prize alone"}>
            {"cardId" in prize ? (
              <Seen id={prize.cardId} at={`prize:${prize.cardId}`} look={look} />
            ) : (
              <div className="fin-pay">
                <Tally text={prize.amount} />
                <span>{prize.label}</span>
              </div>
            )}
          </div>
        )}
        {faces.map((o) => {
          const [kind, id] = [o.id.slice(0, 4), o.id.slice(5)];
          const hero = kind === "hero" ? look.heroes.find((h) => h.id === id) : undefined;
          const card = look.cards.get(id);
          return (
            <button key={o.id} type="button" className={[kind === "hero" ? "fin-who" : "fin-take", chosen === o.id && "on"].filter(Boolean).join(" ")} aria-pressed={chosen === o.id} disabled={pick.sending} onClick={() => onChoose(o.id)}>
              {kind === "hero" ? (
                <>
                  <Portrait name={o.label} image={hero?.image} />
                  <strong>{o.label}</strong>
                </>
              ) : (
                <>
                  <Card id={id} card={card} />
                  {card?.image && <strong>{zhName(card)}</strong>}
                </>
              )}
            </button>
          );
        })}
      </div>
      {reading?.textZh?.trim() && (
        <aside className="fin-read">
          <strong>{zhName(reading)}</strong>
          <p>{reading.textZh.trim()}</p>
        </aside>
      )}
    </div>
  );
}

export function BridgeEnd(props: {
  result: MissionResult;
  why: string | null;
  state: string;
  book?: Storybook | null;
  seat: Seat | null;
  settled?: boolean;
  /** 先放结局剧情，按“看奖励”或者关掉就算放过（见 storyNews.ts 的 useEndTale）。 */
  telling?: boolean;
  onTold?: () => void;
  /** 双方各得什么；还没读到存档时没有。 */
  pay: Record<Seat, PayRow[]> | null;
  lines?: RewardLines | null;
  rewardReady?: boolean;
  rewardError?: string;
  onRetryRewards?: () => void;
  notes?: string[] | null;
  calculations?: RewardCalculation[] | null;
  heroes: HeroEnd[];
  cards: Map<string, CardDef>;
  units: Map<string, UnitDef>;
  /** 房间战报：结算那一下写着谁领了哪张牌，照它演，不照预计的演。 */
  log?: LogEntry[];
  pick: RewardPick | null;
  /** 手动宣布的结局：选过的还没交，可以从头再分。 */
  onRedo?: () => void;
  waitingFor?: string | null;
  onSettle: () => void;
  onClose: () => void;
  campaignHref?: string;
  onConfirm?: () => Promise<string | null>;
}) {
  const { result, why, state, book, seat, settled, pay, rewardError, onRetryRewards, calculations, heroes, cards, units, waitingFor, onSettle, campaignHref } = props;
  const story = storyZh(result.story);
  const epilogue = result.epilogue ? storyZh(result.epilogue) : "";
  const plot = [story, epilogue !== story ? epilogue : ""].filter((t) => t.trim());
  const telling = Boolean(props.telling) && plot.length > 0;
  const pick = settled || telling ? null : props.pick;
  const onClose = () => {
    props.onTold?.();
    props.onClose();
  };
  // 结算完两席都留在这一屏，奖励看够了自己点“回到战役”。
  const { onConfirm } = props;
  const { waiting, armed, busy, failure, confirmNow } = useConfirm(props);
  const [open, setOpen] = useState<"math" | "tale" | null>(null);
  const box = useRef<HTMLElement>(null);
  // 键自己要了焦点就留给键，读屏和回车都从那里开始。
  useEffect(() => {
    if (!box.current?.contains(document.activeElement)) box.current?.focus({ preventScroll: true });
  }, [telling]);
  useEsc(() => (open ? setOpen(null) : onClose()));
  const { look: peek, layer } = useCardLook(seat ?? "p2");
  const look: Look = { cards, units, heroes, book, peek };
  // 选中的跟着这一问走，换了下一问就作废。
  const asked = pick?.id ?? "";
  const [chosen, setChosen] = useState<{ asked: string; id: string } | null>(null);
  const taken = pick?.options.find((o) => chosen?.asked === asked && o.id === chosen.id);

  const w = result.winner;
  const [near, far] = sidesFor(seat);
  const mood = !w || !seat ? "" : w === seat ? "won" : "lost";
  const colors = Object.fromEntries((["p1", "p2"] as Seat[]).flatMap((s) => (book?.sides[s].color?.trim() ? [[`--${s}`, book.sides[s].color!.trim()]] : [])));
  const tale = [...plot, result.after ? storyZh(result.after) : ""].filter((t) => t.trim());
  const rows = pay ? [...pay.p1, ...pay.p2] : [];
  const listed = rows.flatMap((r) => r.cardIds ?? []).map((id) => zhName(cards.get(id) ?? { name: id }));
  const notes = settled || pick || telling ? [] : extraNotes(props.notes ?? [], listed, rows.flatMap((r) => r.note ?? []));
  const fold = (what: "math" | "tale", name: string) => (
    <button type="button" className="bt-switch" aria-expanded={open === what} onClick={() => setOpen(open === what ? null : what)}>
      {name}
    </button>
  );

  let say: ReactNode = null;
  let keys: ReactNode;
  if (telling) {
    keys = (
      <Key tone="go" autoFocus onClick={props.onTold}>
        看奖励
      </Key>
    );
  } else if (settled) {
    // 一席确认，两席就都结算了：没点的那一席也要看得出已经办完，不用再等谁。
    say = <p>两边都结算好了</p>;
    keys = campaignHref && (
      <a className="bt-key go" href={campaignHref}>
        <span>回到战役</span>
      </a>
    );
  } else if (waitingFor) {
    keys = (
      <Key disabled>
        <span className="bt-wait">等{waitingFor}选奖励</span>
      </Key>
    );
  } else if (pick) {
    const face = pick.options.find(isFace);
    const hero = face?.id.startsWith("hero:");
    keys = (
      <>
        {face && (
          <Key tone="go" disabled={pick.sending || !taken} onClick={() => pick.onPick(taken!.id)}>
            {taken ? (hero ? `给${taken.label}` : `拿「${taken.label}」`) : hero ? "先选一名英雄" : "先选一张牌"}
          </Key>
        )}
        {pick.options
          .filter((o) => !isFace(o))
          .map((o) => (
            <Key key={o.id} tone={o.id === "accept" ? "go" : undefined} disabled={pick.sending} onClick={() => pick.onPick(o.id)}>
              {o.label}
            </Key>
          ))}
      </>
    );
  } else if (!seat) {
    keys = <Key onClick={onClose}>看看桌面</Key>;
  } else if (onConfirm) {
    say = failure ? <p className="bad">{failure}</p> : armed && <p>两边一起结算，结算后桌面就不能再动了</p>;
    keys = (
      <Key tone="go" autoFocus disabled={busy || waiting} onClick={() => void confirmNow()}>
        {armed ? "再点一次，结算" : "确认结算"}
      </Key>
    );
  } else {
    keys = (
      <Key tone="go" autoFocus disabled={waiting} onClick={onSettle}>
        {props.pay && Object.values(props.pay).flat().some((r) => r.state === "asking") ? "分奖励" : "结算奖励"}
      </Key>
    );
  }
  if (rewardError && !telling)
    say = (
      <p className="bad">
        读不到奖励明细：{rewardError}
        <button type="button" className="fin-retry" onClick={onRetryRewards}>
          重试
        </button>
      </p>
    );

  return toBody(
    <div className={["modal-backdrop duel-backdrop bt-backdrop fin-veil", mood].filter(Boolean).join(" ")} style={colors as CSSProperties}>
      <section className={["bt fin", pick && "asking"].filter(Boolean).join(" ")} role="dialog" aria-modal="true" aria-labelledby="fin-verdict" tabIndex={-1} ref={box}>
        <div className="bt-mid">
          <header className="fin-head">
            <h1 id="fin-verdict">{w ? `${sideName(book, w)}胜利` : "任务结束"}</h1>
            {why && <p>{why}</p>}
          </header>
          {notes.length > 0 && (
            <div className="fin-notes">
              {notes.map((n, i) => (
                <p key={i}>{n}</p>
              ))}
            </div>
          )}
          <div className="bt-tray">
            {telling ? (
              <div className="bt-screen fin-more fin-plot">
                {plot.map((t, i) => (
                  <Paras key={i} className="fin-tale" text={t} />
                ))}
              </div>
            ) : open ? (
              <div className="bt-screen fin-more">
                {open === "math" ? (
                  <ul>
                    {calculations!.map((c, i) => (
                      <li key={i}>{c.text}</li>
                    ))}
                  </ul>
                ) : (
                  <>
                    {tale.map((t, i) => (
                      <Paras key={i} className="fin-tale" text={t} />
                    ))}
                    {state && <p className="fin-state">{state}</p>}
                    {heroes.length > 0 && (
                      <div className="fin-team">
                        {heroes.map((h) => (
                          <figure key={h.id} className={h.fate ? "hurt" : undefined}>
                            <Portrait name={h.name} image={h.image} />
                            {h.fate && <b>{h.fate}</b>}
                            <figcaption>{h.name}</figcaption>
                          </figure>
                        ))}
                      </div>
                    )}
                  </>
                )}
              </div>
            ) : pick ? (
              <Pick key={asked} pick={pick} chosen={taken?.id ?? null} onChoose={(id) => setChosen({ asked, id })} look={look} />
            ) : (
              <div className="fin-sides" ref={tighten} style={{ "--near": share(pay, near), "--far": share(pay, far) } as CSSProperties}>
                {[near, far].map((s) => (
                  <section key={s} className={`bt-screen fin-side ${s}`}>
                    <h2 data-at={`who:${s}`}>
                      {sideName(book, s)}
                      {settled ? "所得" : "预计所得"}
                    </h2>
                    {pay && !rewardError && (pay[s].length ? <Pays rows={pay[s]} look={look} waitingFor={waitingFor} /> : <p>没有奖励</p>)}
                  </section>
                ))}
              </div>
            )}
            <div className="bt-lip">
              <span className="fin-folds">
                {!telling && calculations && calculations.length > 0 && fold("math", "怎么算的")}
                {!telling && tale.length > 0 && fold("tale", "剧情与终场")}
                {!telling && !settled && props.onRedo && (
                  <button type="button" className="bt-switch" disabled={busy} onClick={props.onRedo}>
                    重新分
                  </button>
                )}
                {!telling && !settled && !pick && !waitingFor && props.onConfirm && (
                  <button type="button" className="bt-switch" disabled={busy || waiting} onClick={onSettle}>
                    手动修正
                  </button>
                )}
              </span>
              <button type="button" className="bt-switch" onClick={onClose}>
                看看桌面
              </button>
            </div>
          </div>
          <div className="bt-ctl">
            <div className="bt-say">{say}</div>
            <div className="bt-keys">{keys}</div>
          </div>
        </div>
      </section>
      {layer}
      <CardTrips log={props.log} cards={cards} />
    </div>,
  );
}
