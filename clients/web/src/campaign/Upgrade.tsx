// 升级屏：一次看一个人，点牌先看，底座上的键才花经验。没轮到时只看不买。
// 能不能学以服务器为准，这里按 classCards 的口径把原因写在键上；服务器拒绝时照常显示原话。

import { useCallback, useLayoutEffect, useRef, useState, type ReactNode } from "react";
import { assetUrl } from "../api/rest";
import type { Seat, UnitDef } from "../api/types";
import { zhName } from "../table/labels";
import { BigCard, CardArt, CardRack } from "./CardRack";
import { classCards, type ClassCard, type Lack } from "./classCards";
import { PageKey, PageShell } from "./PageShell";
import { balance, commanderDeck, deckTitle, EffectChoice, heroName, type PrepRound } from "./Preparation";
import { useArm } from "./StoryParts";
import { sideName, type OwnedCard, type PreparationDeck, type PreparationState } from "./story";
import "./bridge-prep.css";

/** 这会儿该不该摆升级屏：轮到自己升级，或者对方在整备、自己先看看职业牌。 */
export function upgradeOpen(prep: PreparationState | null, you: Seat | null): boolean {
  const status = prep?.status;
  if (!status || !you) return false;
  if (status[you] === "inProgress") return Boolean(prep.classUpgradePending);
  // 英雄方做完了、指挥官方还没开始：是在等英雄方回应待选，这一步不归升级屏管。
  return status[you] === "waiting" && status[you === "p1" ? "p2" : "p1"] === "inProgress";
}

const lackText = ({ cards, xp }: Lack) => (cards ? `先学 ${cards.join("、")}` : xp ? `差 ${xp} 经验` : "不再提供");

type Person = { id: string; name: string; image?: string | null; deck: PreparationDeck | undefined; heroId: string | null; xp: number; list: ClassCard[]; own: OwnedCard[] };

/** 和上次画的比，多出来的是哪几个；第一次画、换了人看都不算。买到的牌和变了的数字靠它只动一下。 */
function useArrived(who: string, ids: string[]): string[] {
  const key = ids.join("|");
  const last = useRef({ who, key, ids, fresh: [] as string[] });
  if (last.current.who !== who) last.current = { who, key, ids, fresh: [] };
  else if (last.current.key !== key) last.current = { who, key, ids, fresh: ids.filter((id) => !last.current.ids.includes(id)) };
  return last.current.fresh;
}

/** 牌多得要横着滚时，把刚学会的那张带到眼前。 */
const reveal = (el: HTMLElement | null) => el?.scrollIntoView({ block: "nearest", inline: "nearest" });

type Props = Pick<Parameters<typeof PrepRound>[0], "book" | "prep" | "side" | "owned" | "heroes" | "cards" | "units" | "you" | "busy" | "effect" | "onEffect" | "onBuy" | "onUndo" | "onFinishClass"> & {
  error?: string | null;
  /** 右上角的小键（静音）。 */
  tools?: ReactNode;
  /** 去看整张战役页。 */
  onAside: () => void;
};

export function Upgrade({ book, prep, side, owned, heroes, cards, units, you, busy, effect, error, tools, onEffect, onBuy, onUndo, onFinishClass, onAside }: Props) {
  const { armed, press } = useArm();
  const config = book.preparation!;
  const live = prep.status![you] === "inProgress";
  const acting = live && !prep.choiceRequired;
  const people = roster();
  const [who, setWho] = useState(() => (people.find((p) => p.list.some((c) => c.open)) ?? people[0])?.id ?? "");
  const me = people.find((p) => p.id === who) ?? people[0];
  // 每个人各记着看到哪张；学会以后还停在那张上，不自动跳到下一张，连按两下不会多花经验。
  const [picks, setPicks] = useState<Record<string, string>>({});
  const pick = me && (picks[me.id] ?? (me.list.find((c) => c.open) ?? me.list.find((c) => !c.owned) ?? me.list[0])?.id ?? null);
  const at = me?.id ?? "";
  const choose = useCallback((id: string) => setPicks((p) => ({ ...p, [at]: id })), [at]);
  const learned = useArrived(at, me?.own.map((o) => o.id) ?? []);
  const spent = useArrived(at, [String(me?.xp ?? 0)]).length > 0;
  const root = useRef<HTMLDivElement>(null);
  // 手机上选中的牌会就地变大，推到底座下面去了就滚回来。
  useLayoutEffect(() => {
    if (picks[at]) root.current?.querySelector(".rack li.on, .rack-big.off")?.scrollIntoView({ block: "nearest" });
  }, [picks, at]);

  const chosen = me?.list.find((c) => c.id === pick);
  const def = pick ? cards.get(pick) : undefined;
  const label = def ? zhName(def) : (pick ?? "");
  const rest = me ? me.list.filter((c) => !c.owned) : [];
  const more = people.some((p) => p.list.some((c) => c.open));

  /** 已经有的牌：英雄的排在底座里，指挥官方的写在左边那块屏幕上。 */
  const own = me && (
    <ul className={me.heroId ? "up-own" : "up-list"} aria-label={`${me.name}的牌`}>
      {me.own.map((o) => {
        const card = cards.get(o.cardDefId);
        return (
          <li key={o.id} className={learned.includes(o.id) ? "fresh" : undefined} ref={learned.includes(o.id) ? reveal : undefined}>
            <button type="button" aria-pressed={o.cardDefId === pick} onClick={() => choose(o.cardDefId)}>
              {me.heroId && <CardArt card={card} />}
              <span>{card ? zhName(card) : o.cardDefId}</span>
            </button>
          </li>
        );
      })}
    </ul>
  );

  const learn = () => {
    choose(pick!);
    onBuy(pick!, me!.heroId);
  };

  return (
    <PageShell
      name="up"
      seat={you}
      call={live ? "轮到你升级" : `等${sideName(book, you === "p1" ? "p2" : "p1")}整备`}
      act={!acting ? null : more ? "选一张牌，花经验学会" : "经验不够再学了"}
      wait={!live}
      left={
        <button type="button" onClick={onAside}>
          战役
        </button>
      }
      right={tools}
      error={error}
      // 指挥官方等着的时候既没有键也没有底座里的牌，底座就不摆。
      dock={(acting || me?.heroId) && (
        <>
          {acting && (
            <PageKey className="up-undo" disabled={busy || prep.canUndo === false} onClick={onUndo}>
              撤销
            </PageKey>
          )}
          {me?.heroId && own}
          {acting && (
            <>
              <PageKey className="up-learn" go={chosen?.open} disabled={busy || !chosen?.open} note={chosen?.open ? `经验 ${me!.xp} → ${me!.xp - chosen.cost}` : chosen?.lack && lackText(chosen.lack)} onClick={learn}>
                {chosen && !chosen.owned ? `学会${label}` : "已经会了"}
              </PageKey>
              <PageKey className="up-done" go={!more} disabled={busy} note={armed === "finish-class" ? "这次不能再升级" : null} onClick={() => press("finish-class", onFinishClass)}>
                {armed === "finish-class" ? "再点一次" : "完成升级"}
              </PageKey>
            </>
          )}
        </>
      )}
    >
      {effect ? (
        <EffectChoice effect={effect} owned={owned} cards={cards} units={units} you={you} busy={busy} onPick={onEffect} />
      ) : (
        me && (
          <div className="up-room" ref={root}>
            <aside className="up-who">
              <figure className={me.heroId ? "up-face" : "up-face class"}>
                {me.heroId && (me.image ? <img src={assetUrl(me.image)} alt="" draggable={false} /> : <i aria-hidden>{me.name.slice(0, 1)}</i>)}
                <figcaption>
                  <strong>{me.name}</strong>
                  <span>
                    <b key={me.xp} className={spent ? "tick" : undefined}>
                      {me.xp}
                    </b>
                    经验
                  </span>
                </figcaption>
                {!me.heroId && own}
              </figure>
              {people.length > 1 && (
                <nav className="up-team">
                  {people.map((p) => (
                    <button key={p.id} type="button" aria-pressed={p === me} aria-label={`${p.name}，${p.xp} 经验`} className={p.list.some((c) => c.open) ? "can" : undefined} onClick={() => setWho(p.id)}>
                      {p.image ? <img src={assetUrl(p.image)} alt="" draggable={false} /> : <i aria-hidden>{p.name.slice(0, 1)}</i>}
                      <b>{p.xp}</b>
                    </button>
                  ))}
                </nav>
              )}
            </aside>
            <CardRack list={rest.map((c) => ({ id: c.id, tag: c.lack ? lackText(c.lack) : `${c.cost} 经验`, open: c.open }))} cards={cards} pick={pick} view={!acting} onPick={choose} />
            {pick && <BigCard key={pick} id={pick} card={def} off={!rest.some((c) => c.id === pick)} />}
          </div>
        )
      )}
    </PageShell>
  );

  /** 英雄方一人一份；指挥官方只有自己那套职业，没有立绘。 */
  function roster(): Person[] {
    const ctx = { you, owned, cards, avail: new Set(prep.availableCardIds ?? []), acting };
    const person = (id: string, name: string, image: string | null | undefined, deck: PreparationDeck | undefined, heroId: string | null): Person => {
      const xp = balance(side, "xp", heroId);
      const own = owned.filter((o) => o.seat === you && (o.heroId ?? null) === heroId && deck?.cardIds.includes(o.cardDefId));
      return { id, name, image, deck, heroId, xp, list: classCards(deck, heroId, xp, ctx), own };
    };
    if (you === "p2")
      return heroes.map((h) => person(h.id, heroName(h), units.find((u: UnitDef) => u.id === h.unitDefId)?.image, config.decks.find((d) => d.kind === "heroClass" && d.unitDefId === h.unitDefId), h.id));
    const deck = commanderDeck(config, owned);
    return [person("p1", (deck && deckTitle(deck, config.decks, cards)) ?? sideName(book, "p1"), null, deck, null)];
  }
}

