// 关前整理屏：左边是谁，中间是这个人身上的装备位，空着的格子就是还能带几件；底下一条是留下的。
// 点一件才在右边摊开：给谁带、留下、改装。底座主键先说还要少带几件，都合规了才能出发或保存。
// 怎么算合规、交什么方案都在 editLoadout，和旧面板同一份；能不能开房以服务器为准。

import { useLayoutEffect, useRef, useState, type CSSProperties, type ReactNode } from "react";
import type { CardDef, ContentPackage, ItemCategory, UnitDef } from "../api/types";
import { zhName } from "../table/labels";
import { IconLock } from "../ui/icons";
import { BigCard, CardArt, Specs, wide } from "./CardRack";
import { PageKey, PageShell } from "./PageShell";
import { Face, useArrived, WhoPanel, type Who } from "./PrepParts";
import { CATEGORY_NAME, heroName, type editLoadout, type LoadoutDraft } from "./Preparation";
import type { CampaignHero, MissionLoadout } from "./story";
import "./bridge-prep.css";

type Edit = ReturnType<typeof editLoadout>;
type Item = Edit["items"][number];
/** 装备位的顺序。武器最容易带多，放在护甲右边往外长，去掉一件时别的格子都不挪。 */
const SETS: ItemCategory[] = ["armor", "weapon", "equipment"];

type Props = {
  edit: Edit;
  heroes: CampaignHero[];
  cards: Map<string, CardDef>;
  units: UnitDef[];
  pkg: Pick<ContentPackage, "dice"> | null;
  busy: boolean;
  error?: string | null;
  /** 右上角的小键（静音）。 */
  tools?: ReactNode;
  /** 只有一关可去、这一席能开房时才有：主键就是出发，没存的方案跟着一起存。 */
  depart?: { name: string; go: () => void } | null;
  onChange: (draft: LoadoutDraft | null) => void;
  /** 存方案；then 是存好以后接着去下一步。 */
  onSave: (plan: MissionLoadout, then?: boolean) => void;
  /** 没有要存的，离开这一屏。 */
  onDone: () => void;
  /** 左上角回哪儿：从选关屏过来的回选关，不然回战役页。 */
  back?: string;
  onAside: () => void;
};

export function Loadout({ edit, heroes, cards, units, pkg, busy, error, tools, depart, onChange, onSave, onDone, back = "战役", onAside }: Props) {
  const { loadout, draft, items, mods, holder, mountedOn, load, next } = edit;
  const people: Who[] = heroes.map((h) => ({ id: h.id, name: heroName(h), image: units.find((u) => u.id === h.unitDefId)?.image, heroId: h.id }));
  const loads = new Map(heroes.map((h) => [h.id, load(h.id)]));
  const crowded = people.filter((p) => loads.get(p.id)!.over > 0);
  // 一打开先看带多了的那个人，都没超就看第一个有东西的。
  const [who, setWho] = useState(() => (crowded[0] ?? people.find((p) => items.some((i) => holder(i) === p.id)) ?? people[0])?.id ?? "");
  const [picked, setPicked] = useState<string | null>(null);
  // 主键每按一次就让挤着的那几件闪一下：人已经在眼前时，也看得出说的是哪几件。
  const [nudge, setNudge] = useState(0);
  const me = people.find((p) => p.id === who) ?? people[0];
  const pick = items.find((i) => i.ownedCardId === picked);
  const card = (i: Item) => cards.get(i.card.cardDefId);
  const nameOf = (i: Item) => (card(i) ? zhName(card(i)!) : i.card.cardDefId);
  const goods = pkg ?? { dice: [] };

  const root = useRef<HTMLDivElement>(null);
  useLayoutEffect(() => {
    // 手机上详情贴在底座上面，点的那件要是被它盖住就滚上来。
    if (picked) root.current?.querySelector(".gear-cell.on")?.scrollIntoView({ block: "nearest" });
  }, [picked]);

  const show = (id: string) => (setWho(id), setPicked(null));
  // 谁带和留下是同一件事的几个选法：选了人就不算留下，留下的再点一次又带上。
  const give = (id: string, heroId: string) => onChange(edit.hand(id, heroId));
  const leave = (id: string) => onChange({ ...draft, left: draft.left.includes(id) ? draft.left.filter((x) => x !== id) : [...draft.left, id] });
  const mount = (id: string, weaponId: string) => onChange({ ...draft, attach: { ...draft.attach, [id]: weaponId } });

  // 上一关留下的那几件：点了只换留下的，谁带什么、改装都不动。这一关必带的不能跟着留下。
  const last = (loadout.lastLeftBehindCardIds ?? []).filter((id) => items.some((i) => i.ownedCardId === id && !i.requiredForMission));
  const repeat = last.length > 0 && !(last.length === draft.left.length && last.every((id) => draft.left.includes(id)));

  const main = (): { label: string; note?: string; go?: boolean; act: () => void } => {
    const first = crowded.find((p) => p.id === me?.id) ?? crowded[0];
    if (first) {
      const all = crowded.reduce((n, p) => n + loads.get(p.id)!.over, 0);
      return { label: `还要少带 ${all} 件`, note: crowded.map((p) => p.name).join("、"), act: () => (first.id !== me?.id && show(first.id), setNudge((n) => n + 1)) };
    }
    if (depart) return { label: "出发", note: depart.name, go: true, act: depart.go };
    if (next) return { label: "保存方案", go: true, act: () => onSave(next, true) };
    return { label: "整理好了", go: true, act: onDone };
  };
  const key = main();

  return (
    <PageShell
      name="up gear"
      seat="p2"
      call="轮到你整理物品"
      left={
        <button type="button" onClick={onAside}>
          {back}
        </button>
      }
      right={tools}
      error={error}
      dock={
        <>
          {next && (
            <PageKey className="up-undo" disabled={busy} onClick={() => (onChange(null), setPicked(null))}>
              还原
            </PageKey>
          )}
          {!next && loadout.plan && (
            <PageKey className="up-undo" disabled={busy} onClick={() => onSave({ transfers: [], leftBehindCardIds: [] })}>
              清除方案
            </PageKey>
          )}
          {repeat && (
            <PageKey className="up-undo" disabled={busy} note={`留下 ${last.length} 件`} onClick={() => onChange({ ...draft, left: last })}>
              沿用上次
            </PageKey>
          )}
          {/* 出发会顺手存；只想存下来等对方开房的，另给一个键。 */}
          {next && depart && !crowded.length && (
            <PageKey className="up-undo" disabled={busy} onClick={() => onSave(next)}>
              保存方案
            </PageKey>
          )}
          <PageKey className={key.go ? "up-learn" : "up-learn stop"} go={key.go} disabled={busy} note={key.note} onClick={key.act}>
            {key.label}
          </PageKey>
        </>
      }
    >
      {me && (
        <div className="up-room" ref={root} inert={busy}>
          <WhoPanel me={me} team={people.map((p) => ({ who: p, can: items.some((i) => holder(i) === p.id), over: loads.get(p.id)!.over }))} onWho={show} />
          <Bag key={nudge} me={me} nudge={nudge > 0} edit={edit} card={card} goods={goods} on={pick?.ownedCardId ?? null} faceOf={(id) => people.find((p) => p.id === id)} onPick={(id) => setPicked(id === picked ? null : id)} />
          {pick ? (
            <BigCard key={pick.ownedCardId} id={pick.card.cardDefId} card={card(pick)} off goods={goods} slots={null}>
              {acts(pick)}
            </BigCard>
          ) : (
            <div className="gear-rest" aria-hidden />
          )}
        </div>
      )}
    </PageShell>
  );

  /** 点了一件以后能做的事：给谁带、留不留、改装装在哪。锁着的只说为什么。 */
  function acts(item: Item) {
    const id = item.ownedCardId;
    const must = Boolean(item.requiredForMission);
    const lock = must ? "本关必带，留不下，也不能给别人" : item.transferable ? null : "奖励牌，不能给别人";
    const at = holder(item);
    const kind = item.itemCategory;
    const left = draft.left.includes(id);
    return (
      <div className="gear-acts">
        {lock && (
          <p>
            <IconLock size={15} />
            {lock}
          </p>
        )}
        {fits(item)}
        {!must && (
          <div className="up-team gear-to" role="group" aria-label={`${nameOf(item)}给谁带`}>
            {(lock ? people.filter((p) => p.id === at) : people).map((p) => {
              const n = kind && loads.get(p.id)!.count[kind];
              return (
                <button key={p.id} type="button" className="can" aria-pressed={!left && p.id === at} aria-label={`${p.name}带`} onClick={() => (left || p.id !== at) && give(id, p.id)}>
                  <Face who={p} />
                  {kind && (
                    <b className={n! > loadout.limits[kind] ? "over" : undefined}>
                      {n}/{loadout.limits[kind]}
                    </b>
                  )}
                </button>
              );
            })}
            <button type="button" className="gear-leave" aria-pressed={left} onClick={() => leave(id)}>
              留下
            </button>
          </div>
        )}
      </div>
    );
  }

  /** 改装：点武器列能装上的和装着的，点改装件列能装在哪几件武器上；亮着的是装着的，再点一下拆下来。 */
  function fits(item: Item) {
    const mod = card(item)?.modification;
    const slots = card(item)?.weapon ? edit.slotsOf(item) : 0;
    if (!mod && !slots) return null;
    const rows = mod
      ? edit.fits(item).filter((w) => !edit.clash(item, w)).map((w) => ({ key: w.ownedCardId, name: nameOf(w), on: mountedOn(item) === w, act: () => mount(item.ownedCardId, mountedOn(item) === w ? "" : w.ownedCardId) }))
      : mods
          .filter((m) => mountedOn(m) === item || (!mountedOn(m) && edit.fits(m).includes(item) && !edit.clash(m, item)))
          .map((m) => ({ key: m.ownedCardId, name: nameOf(m), on: mountedOn(m) === item, act: () => mount(m.ownedCardId, mountedOn(m) === item ? "" : item.ownedCardId) }));
    return (
      <div className="gear-fits">
        <p>{mod ? (rows.length ? "装在" : `${people.find((p) => p.id === holder(item))?.name}手里没有能装它的武器`) : `改装 ${mods.filter((m) => mountedOn(m) === item).length}/${slots}`}</p>
        {rows.map((r) => (
          <button key={r.key} type="button" aria-pressed={r.on} onClick={r.act}>
            {r.name}
          </button>
        ))}
      </div>
    );
  }
}

/** 一个人的装备位：三类各占几格，超出来的接在后面标红；散着的改装和留下的各收成一条。装着的改装不单占地方，画在武器的槽上。 */
function Bag({ me, nudge, edit, card, goods, on, faceOf, onPick }: { me: Who; nudge: boolean; edit: Edit; card: (i: Item) => CardDef | undefined; goods: Pick<ContentPackage, "dice">; on: string | null; faceOf: (heroId: string) => Who | undefined; onPick: (id: string) => void }) {
  const { loadout, items, mods, holder, mountedOn, carried, load } = edit;
  const mine = items.filter((i) => holder(i) === me.id && !mountedOn(i));
  const { count, crowd } = load(me.id);
  const taken = mine.filter((i) => carried(i.ownedCardId));
  const left = mine.filter((i) => !carried(i.ownedCardId));
  const loose = taken.filter((i) => !i.itemCategory);
  // 四格一行，各类挨着排，排几行由件数定：行多了格子矮一点，不用滚。
  const [rows] = SETS.map((c) => Math.max(loadout.limits[c], taken.filter((i) => i.itemCategory === c).length)).reduce(([r, room], n) => (n <= room ? [r, room - n] : [r + Math.ceil(n / 4), (4 - (n % 4)) % 4]), [0, 0]);
  const fresh = useArrived(me.id, [...taken.map((i) => i.ownedCardId), ...left.map((i) => `-${i.ownedCardId}`)]);

  const cell = (i: Item) => {
    const c = card(i);
    const name = c ? zhName(c) : i.card.cardDefId;
    const id = i.ownedCardId;
    const away = !carried(id);
    const from = i.from !== me.id ? faceOf(i.from) : undefined;
    const slots = c?.weapon ? edit.slotsOf(i) : 0;
    const fitted = slots ? mods.filter((m) => mountedOn(m) === i) : [];
    return (
      <li key={id} className={["gear-cell", id === on && "on", crowd.includes(id) && !i.requiredForMission && "over", fresh.includes(away ? `-${id}` : id) && "fresh", c?.modification && "atop", !away && c?.modification && edit.fits(i).some((w) => !edit.clash(i, w)) && "unfit"].filter(Boolean).join(" ")}>
        <button type="button" aria-pressed={id === on} onClick={() => onPick(id)}>
          <CardArt card={c} />
          {i.requiredForMission && (
            <em aria-label="本关必带">
              <IconLock size={16} />
            </em>
          )}
          {from && (
            <span className="gear-from" title={`${from.name}给的`}>
              <Face who={from} />
            </span>
          )}
          <strong style={{ "--len": wide(name) } as CSSProperties}>{name}</strong>
          {slots > 0 && (
            <span className="gear-slots" role="img" aria-label={`改装 ${fitted.length}/${slots}`}>
              {Array.from({ length: slots }, (_, k) => (
                <i key={k} className={k < fitted.length ? "full" : undefined} />
              ))}
            </span>
          )}
          <Specs card={c} pkg={goods} children={null} />
        </button>
      </li>
    );
  };
  return (
    <div className={nudge ? "bag nudge" : "bag"} style={{ "--rows": rows } as CSSProperties}>
      <div className="bag-on">
        {SETS.map((c) => {
          const list = taken.filter((i) => i.itemCategory === c), limit = loadout.limits[c];
          return (
            <section key={c} className={count[c] > limit ? `bag-set ${c} over` : `bag-set ${c}`}>
              <h4>
                {CATEGORY_NAME[c]}
                <b>
                  {count[c]}/{limit}
                </b>
              </h4>
              <ul>
                {list.map(cell)}
                {Array.from({ length: Math.max(0, limit - list.length) }, (_, k) => (
                  <li key={k} className="gear-hole" />
                ))}
              </ul>
            </section>
          );
        })}
      </div>
      {loose.length > 0 && (
        <section className="bag-row">
          <h4>{loose.every((i) => mods.includes(i)) ? "改装" : "其他"}</h4>
          <ul>{loose.map(cell)}</ul>
        </section>
      )}
      <section className="bag-row left">
        <h4>留下</h4>
        <ul>{left.map(cell)}</ul>
      </section>
    </div>
  );
}
