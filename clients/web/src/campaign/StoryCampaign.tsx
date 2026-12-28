// 战役页上和故事书有关的两块：新建战役时选故事书，存档页上的战役星图。

import { useLayoutEffect, useMemo, useRef, useState, type ReactNode } from "react";
import { assetUrl } from "../api/rest";
import type { CardDef, ContentPackage, Seat, UnitDef } from "../api/types";
import { woundedFace } from "../table/activation";
import { CardPeek } from "../table/CardArea";
import { origName, zhName } from "../table/labels";
import { MapCover } from "../table/MapThumb";
import { usePinned, ZoomArt } from "../table/Peek";
import { AttributeDice, cardImage, UnitStats } from "../table/UnitStats";
import { roomEntry } from "./activeChoices";
import { useCardLook } from "./cardLook";
import { Emblem, Paras, skin, useArm } from "./StoryParts";
import { MissionFace, missionCard } from "./MissionFace";
import { cardIndex } from "./Preparation";
import { bookName, cn, reserving, sideName, storyZh, type CampaignHero, type CampaignStory, type Storybook, type StoryMissionKind } from "./story";
import "./story.css";

export function Sides({ book }: { book: Storybook }) {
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

/** 一关用的地图（换图的任务是第一张）。 */
export const missionMap = (book: Storybook, pkg: ContentPackage | null | undefined, missionId: string | undefined) => {
  const scenario = pkg?.scenarios.find((s) => s.id === book.missions.find((m) => m.id === missionId)?.scenarioId);
  return pkg?.maps.find((m) => m.id === scenario?.mapId);
};

/** 一本书的封面：第一关地图里板块最满的一块。书自己配了背景图也不用它，各本的背景常是同一张，看不出是哪本。 */
function BookCover({ book, pkg }: { book: Storybook; pkg?: ContentPackage | null }) {
  const map = missionMap(book, pkg, (book.missions.find((m) => m.kind === "intro") ?? book.missions[0])?.id);
  return map ? <MapCover className="bk-cover" map={map} w={8} h={5} /> : null;
}

/** 选故事书：每本一张卡，封面是第一关的地图，下面一句简介。两方是谁进去再选，不在每张卡上重复。onFree 给“不按故事书”的自由战役留个口。 */
export function BookPicker({ books, pkg, busy, onPick, onFree }: { books: Storybook[]; pkg?: ContentPackage | null; busy?: boolean; onPick: (bookId: string) => void; onFree?: () => void }) {
  return (
    <div className="book-picker">
      <ul className="bk-shelf">
        {books.map((b) => {
          return (
            <li key={b.id}>
              <button className="bk-card" style={skin(b, null).style} disabled={busy} title={storyZh(b.intro) || undefined} onClick={() => onPick(b.id)}>
                <BookCover book={b} pkg={pkg} />
                <span className="bk-title">{bookName(b)}</span>
              </button>
              {b.intro && <p className="bk-intro">{storyZh(b.intro)}</p>}
            </li>
          );
        })}
        {onFree && (
          <li>
            <button className="bk-card bk-free" disabled={busy} onClick={onFree}>
              不按故事书，自由开任务
            </button>
          </li>
        )}
      </ul>
    </div>
  );
}

/** 一场战役带的英雄人数（规则手册：2～4 名）。 */
const HEROES_MIN = 2;
const HEROES_MAX = 4;

/** 选人时看的牌：小卡图一排，鼠标悬停放大，点一下钉住大图（触屏也能看）；包里没有卡图的只写名字。 */
function StartCards({ ids, cards }: { ids: string[]; cards?: CardDef[] }) {
  const [peek, setPeek] = useState<{ def: CardDef; rect: DOMRect } | null>(null);
  const [pinned, setPinned] = usePinned<{ key: string; def: CardDef; rect: DOMRect }>();
  return (
    <span className="bs-card-row">
      {ids.map((id, i) => {
        const def = cards?.find((c) => c.id === id);
        const key = `${id}-${i}`;
        return (
          <figure
            key={key}
            className="bs-card"
            data-pin
            title={def && !def.image ? def.textZh?.trim() || def.text?.trim() || undefined : undefined}
            onPointerEnter={(e) => e.pointerType === "mouse" && def?.image && setPeek({ def, rect: e.currentTarget.getBoundingClientRect() })}
            onPointerLeave={() => setPeek(null)}
            onClick={(e) => def?.image && setPinned(pinned?.key === key ? null : { key, def, rect: e.currentTarget.getBoundingClientRect() })}
          >
            {def?.image ? <img src={assetUrl(def.image)} alt={zhName(def)} loading="lazy" draggable={false} /> : <figcaption>{def ? zhName(def) : id}</figcaption>}
          </figure>
        );
      })}
      {pinned ? <CardPeek def={pinned.def} rect={pinned.rect} seat="p2" tools={null} /> : peek && <CardPeek def={peek.def} rect={peek.rect} seat="p2" />}
    </span>
  );
}

/** 卡牌的费用按数字排；内容包里有的写成字符串，没写的排最前。 */
const costOf = (c: CardDef | undefined) => Number(c?.cost ?? 0) || 0;

/**
 * 选英雄时看的一位英雄：卡图（有卡面牌用它的图，没有用单位头像；点开看原图）、名字、数值和属性骰、能力原文的中文、负伤面，
 * 再列这名英雄的整组职业牌：起始牌一排在前，其余按经验费用排在后一排。数据里没有的就不画。
 */
function HeroSheet({ unit, pkg, classDeck }: { unit: UnitDef; pkg: ContentPackage; classDeck?: { cardIds: string[]; startingCardIds?: string[] | null } }) {
  const art = cardImage(unit, pkg) ?? unit.image;
  const hurt = woundedFace(unit);
  const start = classDeck?.startingCardIds ?? [];
  const rest = (classDeck?.cardIds ?? [])
    .filter((id) => !start.includes(id))
    .map((id) => pkg.cards.find((c) => c.id === id))
    .filter((c): c is CardDef => Boolean(c))
    .sort((a, b) => costOf(a) - costOf(b))
    .map((c) => c.id);
  return (
    <article className="hero-sheet">
      <div className="hs-top">
        {art && <ZoomArt src={art} className="hs-art" />}
        <div className="hs-face">
          <header>
            <strong>{zhName(unit)}</strong>
            {origName(unit) && <small>{origName(unit)}</small>}
          </header>
          <UnitStats unit={unit} pkg={pkg} />
          {unit.attributes && <AttributeDice attributes={unit.attributes} pkg={pkg} />}
        </div>
      </div>
      {unit.textZh?.trim() && <Paras text={unit.textZh} className="hs-text" />}
      {hurt && (
        <section className="hs-hurt">
          <h5>负伤</h5>
          <UnitStats unit={hurt} pkg={pkg} />
          {hurt.attributes && <AttributeDice attributes={hurt.attributes} pkg={pkg} />}
          {hurt.textZh?.trim() && hurt.textZh !== unit.textZh && <Paras text={hurt.textZh} className="hs-text" />}
        </section>
      )}
      {start.length > 0 && <StartCards ids={start} cards={pkg.cards} />}
      {rest.length > 0 && <StartCards ids={rest} cards={pkg.cards} />}
    </article>
  );
}

/**
 * 选好书之后建战役：自己扮演哪一方（p1 指挥官方、p2 英雄方，另一方由对手第一次入座时占上），
 * 英雄方带哪几位英雄。英雄从英雄方能用的单位里挑（没写阵营的也算），有体力值的单位先列，
 * 存进存档后每个任务开局按场景的部署区自动摆上。
 * 启用整备的书由指挥官方建档，英雄只能选书里配了职业组的单位（契约第 12 节）。
 * 战役按规则带 2～4 名英雄（两人、三人时服务器开任务会发补偿），人数不对时不能建，按钮旁写原因。
 * 英雄名单旁边是正在看的那位的卡面：鼠标指着、键盘停着就看；点一下选上或取消，同时换成看这一位，触屏也只要点一下。
 */
export function BookSetup(props: { book: Storybook; pkg: ContentPackage; busy?: boolean; onBack: () => void; onCreate: (seat: Seat, heroes: CampaignHero[]) => void }) {
  const { book, pkg, busy, onBack, onCreate } = props;
  const { units, cards } = pkg;
  const classes = book.preparation ? new Set(book.preparation.decks.filter((d) => d.kind === "heroClass").map((d) => d.unitDefId)) : null;
  const [seat, setSeat] = useState<Seat>(classes ? "p1" : "p2");
  const [picked, setPicked] = useState<string[]>([]);
  const [everyone, setEveryone] = useState(false);
  const eligible = units.filter((u) => !u.side || u.side === "p2");
  const heroes = eligible.filter((u) => u.strain);
  const pool = classes ? eligible.filter((u) => classes.has(u.id)) : everyone || heroes.length === 0 ? eligible : heroes;
  // 按出处分组：和这本书同出处的一组排第一（基础书就是基础盒的英雄），其余按出现顺序，没标出处的放最后。
  const groups: { source: string | null; units: UnitDef[] }[] = [];
  for (const u of pool) {
    const source = u.source?.trim() || null;
    const g = groups.find((x) => x.source === source);
    if (g) g.units.push(u);
    else groups.push({ source, units: [u] });
  }
  const rank = (source: string | null) => (source === null ? 2 : source === book.source?.trim() ? 0 : 1);
  groups.sort((a, b) => rank(a.source) - rank(b.source));
  const toggle = (id: string) => setPicked((cur) => (cur.includes(id) ? cur.filter((x) => x !== id) : cur.length >= HEROES_MAX ? cur : [...cur, id]));
  // 正在看的英雄：没指过谁时先看已选的第一位，都没选就看名单最上面那位（按分组后的顺序）。
  const [look, setLook] = useState<string | null>(null);
  const listed = groups.flatMap((g) => g.units);
  const shown = listed.find((u) => u.id === look) ?? listed.find((u) => picked.includes(u.id)) ?? listed[0];
  const press = (id: string) => {
    setLook(id);
    toggle(id);
  };
  // 收回到只看英雄时，隐藏的单位也要移出阵容，免得建档时一起送出。
  const togglePool = () => {
    if (everyone) setPicked((cur) => cur.filter((id) => heroes.some((h) => h.id === id)));
    setEveryone(!everyone);
  };
  const why = picked.length < HEROES_MIN ? `至少选 ${HEROES_MIN} 名英雄` : null;
  // 起始牌（审计 TAU-014）：每位已选英雄职业组里的起始牌，加上按这次人数发的补偿牌（全员一样，只列一次）。
  // 都照内容包原文列，人数规则不写死；实际发牌和效果仍由服务器在开局设置时结算。
  const prep = book.preparation;
  const startOf = (id: string) => prep?.decks.find((d) => d.kind === "heroClass" && d.unitDefId === id)?.startingCardIds ?? [];
  const award = prep?.startingAwards?.find((a) => a.heroCount === picked.length)?.eachHeroCardIds ?? [];
  const startRows = picked.map((id) => ({ id, unit: units.find((u) => u.id === id), cardIds: startOf(id) })).filter((r) => r.cardIds.length > 0);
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
      {book.intro && <p className="bk-intro">{storyZh(book.intro)}</p>}
      <h3>你来扮演</h3>
      <div className="bs-seats">
        {(["p1", "p2"] as Seat[]).map((s) => (
          <button
            key={s}
            className={`bs-seat side-${s}`}
            aria-pressed={seat === s}
            onClick={() => setSeat(s)}
          >
            <Emblem book={book} seat={s} className="bs-emblem" />
            {sideName(book, s)}
          </button>
        ))}
      </div>
      <h3>英雄</h3>
      <div className="bs-pick">
        <div className="bs-list">
          {groups.map((g) => (
            <section key={g.source ?? ""} className="bs-group">
              {/* 只有一组时不写出处，和以前一样。 */}
              {groups.length > 1 && <h4>{g.source ?? "其他"}</h4>}
              <ul className="bs-heroes">
                {g.units.map((u) => (
                  <li key={u.id}>
                    {/* 选满了也能指着看，所以不用 disabled（禁用的按钮收不到悬停）。 */}
                    <button
                      aria-pressed={picked.includes(u.id)}
                      aria-disabled={picked.length >= HEROES_MAX && !picked.includes(u.id)}
                      aria-current={shown?.id === u.id}
                      title={origName(u)}
                      onMouseEnter={() => setLook(u.id)}
                      onFocus={() => setLook(u.id)}
                      onClick={() => press(u.id)}
                    >
                      {u.image ? <img src={assetUrl(u.image)} alt="" draggable={false} /> : <i />}
                      <span>{zhName(u)}</span>
                    </button>
                  </li>
                ))}
              </ul>
            </section>
          ))}
        </div>
        {shown && <HeroSheet key={shown.id} unit={shown} pkg={pkg} classDeck={prep?.decks.find((d) => d.kind === "heroClass" && d.unitDefId === shown.id)} />}
      </div>
      {(startRows.length > 0 || award.length > 0) && (
        <details className="bs-cards">
          <summary>起始牌</summary>
          <ul>
            {startRows.map((r) => (
              <li key={r.id}>
                <span>{r.unit ? zhName(r.unit) : r.id}</span>
                <StartCards ids={r.cardIds} cards={cards} />
              </li>
            ))}
            {award.length > 0 && (
              <li>
                <span>每人另得</span>
                <StartCards ids={award} cards={cards} />
              </li>
            )}
          </ul>
        </details>
      )}
      {!classes && heroes.length > 0 && heroes.length < eligible.length && (
        <button className="story-quiet bs-more" onClick={togglePool}>
          {everyone ? "只看英雄" : "列出全部单位"}
        </button>
      )}
      <footer className="bs-foot">
        {why && <span className="bs-why">{why}</span>}
        <button className="story-go" disabled={busy || why !== null} onClick={create}>
          建立战役
        </button>
      </footer>
    </div>
  );
}

type Stop = { id: string; kind: StoryMissionKind; done: boolean; winner?: Seat | null; abandoned?: boolean; x: number; y: number; no: string; beside?: boolean; fork?: number; later?: boolean };

/** 下一步的候选多于这个数时，一列排不开（标签会互相压住），改成星图上一个分岔点。 */
const CROWD = 4;
/** 打完上一关时已经定下、还没轮到的剧情关；轮到它就在 next 或 active 里，照常显示。 */
const laterMission = (p: CampaignStory) => (p.reservedMissionId && p.reservedMissionId !== p.active && !p.next.includes(p.reservedMissionId) ? p.reservedMissionId : null);

/** 星图上相邻两列至少隔这么宽（标签 160px 宽，再留点空），两头各留 EDGE，标签不出界。放不下就横着滚（审计第 20 条）。 */
const STEP = 200;
const EDGE = 100;

/**
 * 星图变窄时，x 处的据点是不是被挤出了画面：原来看得到、现在看不到，或者原来整个看得到、现在只剩一部分。
 * 玩家自己滑开、原来就看不到的不算。变宽只会多露出来，挤不掉。
 */
export function pushedOut(x: number, left: number, before: number, after: number) {
  const seen = (width: number, room: number) => x - room >= left && x + room <= left + width;
  return [0, EDGE].some((room) => seen(before, room) && !seen(after, room));
}

/**
 * 按打过的任务和下一步排出星图上的据点。主线沿一条起伏的航线往右走，支线挂在航线上下；
 * 下一步有几个可选时，它们在同一列上下均匀排开，标签放到据点左边免得互相压住，都从最后一个打过的据点连过去。
 * 候选太多（首关后翻出十几个支线）时只放一个分岔点（fork 是候选个数），候选本身由 Journey 列在星图下面。
 * 已经定下、还没轮到的剧情关排在它们后面一列（later）。坐标是百分比。
 */
function layout(book: Storybook, progress: CampaignStory, width: number): { stops: Stop[]; lines: [Stop, Stop, boolean][] } {
  const kind = (id: string) => book.missions.find((m) => m.id === id)?.kind ?? "story";
  const next = progress.active ? [progress.active] : [...progress.next].sort((a, b) => Number(kind(a) === "side") - Number(kind(b) === "side"));
  const later = laterMission(progress);
  const columns = progress.played.length + (next.length ? 1 : 0) + (later ? 1 : 0);
  // 量到星图宽度后两头各留 EDGE、中间均分；还没量到时按比例排。
  const xAt = (col: number) =>
    columns <= 1 ? 50 : width > 0 ? ((EDGE + (col * (width - 2 * EDGE)) / (columns - 1)) / width) * 100 : 10 + (col * 80) / (columns - 1);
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
  if (next.length > CROWD) stops.push({ id: "", kind: "story", done: false, x: xAt(col), y: wave(col), no: "", fork: next.length });
  else
    next.forEach((id, i) => {
      const k = kind(id);
      const y = many ? 50 + (i - (next.length - 1) / 2) * gap : wave(col);
      stops.push({ id, kind: k, done: false, x: xAt(col), y, no: k === "side" ? "" : `任务${cn(chapter + 1)}`, beside: many });
    });
  const ahead = stops.filter((s) => !s.done);
  const lines: [Stop, Stop, boolean][] = [];
  const played = stops.filter((s) => s.done);
  for (let i = 1; i < played.length; i++) lines.push([played[i - 1], played[i], false]);
  const from = played[played.length - 1];
  if (from) for (const s of ahead) lines.push([from, s, true]);
  if (later) {
    const at = col + (next.length ? 1 : 0);
    // 中间隔着强制任务时它要占一个号，支线不占。
    const no = `任务${cn(chapter + (next.some((id) => kind(id) !== "side") ? 2 : 1))}`;
    const stop: Stop = { id: later, kind: kind(later), done: false, later: true, x: xAt(at), y: wave(at), no };
    stops.push(stop);
    for (const s of ahead) lines.push([s, stop, true]);
  }
  return { stops, lines };
}

/** 复制链接，默认是当前页。局域网的 http 地址没有 navigator.clipboard，退回老办法，再不行就弹出来让人自己复制。 */
function CopyLink({ href }: { href?: string }) {
  const [done, setDone] = useState(false);
  const copy = async () => {
    const url = href ?? location.href;
    let ok = false;
    try {
      await navigator.clipboard.writeText(url);
      ok = true;
    } catch {
      const box = document.createElement("textarea");
      box.value = url;
      document.body.append(box);
      box.select();
      ok = document.execCommand("copy");
      box.remove();
    }
    if (!ok) return void prompt("复制这个链接发给对方", url);
    setDone(true);
    setTimeout(() => setDone(false), 2000);
  };
  return (
    <button className="story-quiet jr-copy" onClick={() => void copy()}>
      {done ? "已复制" : "复制链接"}
    </button>
  );
}

/**
 * 战役星图：打过的任务是星图上的据点，标着胜方的颜色（有徽记就用徽记）；
 * 后面只露出下一步能开的任务，还没走到的不剧透。任务进行中时，下一站换成“回到任务”。
 * 选关时只有 choicesBy 那方能开；按牌堆翻支线的书，可以先登记翻开的几个，下一步就只在这几个里选。
 * 登记过以后双方都能放宽回全部（提交空列表）。主线选关（候选全是主线）不登记，直接在候选里选。
 * 可选任务能跳过时，只有有权跳过的那一方看到“跳过这个可选任务”，点两下确认。
 * hold 是暂时不能开任务的原因（整备书没做开局设置、整备没做完）：这时不给开任务和跳过，在下一站写这句话。
 * 指挥官议程加进来的支线（agendaSideMissionIds，#238）到支线选关这一步才出现，和普通支线一起当候选，只有英雄方能开；
 * 它们不是翻出来的牌，不参与登记。强制任务议程买下后就是 next 里唯一的一关，照常显示。
 * 配了支线牌堆的存档（sideDeck）：后端给的候选已经只有翻开的支线，不再登记；牌堆（deck）摆在星图下面。
 * 第一关前就要对方入席时（开局设置、挑支线、首关前整备），invite 是发给对方的入席链接和对方加入后先做的事，
 * 代替“开了任务对方就能进”的说法。
 */
export function Journey(props: {
  book: Storybook;
  progress: CampaignStory;
  pkg: ContentPackage | null;
  activeRoomId?: string | null;
  /** 任务房间在等本人选择（#672），按钮上写出来（roomEntry）。 */
  choosing?: boolean;
  busy?: boolean;
  onStart: (missionId: string) => void;
  onAbandon?: () => void;
  onChoices?: (missionIds: string[]) => void;
  onSkip?: (stepId: string) => void;
  /** 暂时不能开任务：给一句话就写在下一站上；true 是上面的整备区已经写了在等谁，星图上不再重复。 */
  hold?: string | true | null;
  sideDeck?: boolean;
  deck?: ReactNode;
  invite?: { href: string; then: string };
  /** 现在要做的那一步（开局设置、挑支线、整备），放在书名下面、星图上面。 */
  current?: ReactNode;
  /** 换掉书名大标题（战役页放可改名的战役名）；不给就写书名。 */
  title?: ReactNode;
}) {
  const { book, progress, pkg, activeRoomId, busy, onStart, onAbandon, onChoices, onSkip, hold, sideDeck, deck, invite } = props;
  const agendaSides = new Set(progress.agendaSideMissionIds ?? []);
  const { armed, press } = useArm();
  // 登记翻开的支线：null 是没在登记，否则是勾上的任务。
  const [picking, setPicking] = useState<Set<string> | null>(null);
  const scenario = (id: string) => pkg?.scenarios.find((s) => s.id === book.missions.find((m) => m.id === id)?.scenarioId);
  const title = (id: string) => {
    const s = scenario(id);
    return s ? zhName(s) : id;
  };
  // 星图按列排，列多了（或屏幕窄）就横着滚，打开时滚到当前这一站（审计第 20 条）。
  const mapRef = useRef<HTMLDivElement>(null);
  const [mapWidth, setMapWidth] = useState(0);
  useLayoutEffect(() => {
    const el = mapRef.current;
    if (!el) return;
    const ro = new ResizeObserver(() => setMapWidth(el.clientWidth));
    ro.observe(el);
    setMapWidth(el.clientWidth);
    return () => ro.disconnect();
  }, []);
  const columns = progress.played.length + (progress.active || progress.next.length ? 1 : 0) + (laterMission(progress) ? 1 : 0);
  const fieldWidth = mapWidth && Math.max(mapWidth, columns > 1 ? (columns - 1) * STEP + 2 * EDGE : 0);
  const { stops, lines } = layout(book, progress, fieldWidth);
  // 登记的支线都不能打了时 next 也是空的，那不是战役打完了。
  const registered = progress.sideChoices ?? null;
  const chooser = progress.choicesBy ?? null;
  // 选关这一步可打的都没了（登记的打不了、或者能跳过的可选任务没有候选）也还没打完：还有人要选或跳过。
  // 终局还有延后的奖励没领（#905）：服务器领完才公布胜方和尾声，这期间不算打完，等的一方在星图上面写在等谁。
  // 打完一关当场定下一关时也是这个样子，只是等的是对方选关。
  const claiming = !activeRoomId && !chooser && progress.next.length === 0 && Boolean(progress.waitingFor || progress.choice);
  const finished = !activeRoomId && !chooser && !claiming && progress.next.length === 0 && progress.played.some((p) => p.status === "settled");
  const firstNext = stops.find((st) => !st.done);
  // 当前这一站：下一站（或进行中的任务），战役打完了就是最后打的那站。
  const here = firstNext ?? stops[stops.length - 1];
  // 星图的底：正在打或刚打完那一关的地图。还没开打的不用，免得提前看到地形；首关除外，书架封面上已经是它。
  const backdrop = missionMap(book, pkg, progress.active ?? progress.played[progress.played.length - 1]?.missionId ?? (progress.next.length === 1 ? progress.next[0] : undefined));
  const hereX = here && fieldWidth ? (here.x / 100) * fieldWidth : null;
  const toHere = () => {
    const el = mapRef.current;
    if (el && hereX !== null) el.scrollLeft = Math.max(0, hereX - el.clientWidth / 2);
  };
  useLayoutEffect(toHere, [hereX]);
  // 转屏、缩窗口把当前这一站挤出去了，也滚回来；玩家自己滑到哪就留在哪。
  const lastWidth = useRef(0);
  useLayoutEffect(() => {
    if (hereX !== null && pushedOut(hereX, mapRef.current!.scrollLeft, lastWidth.current, mapWidth)) toHere();
    lastWidth.current = mapWidth;
  }, [mapWidth]);
  const mayStart = (!chooser || chooser === progress.you) && !hold;
  // 不能开任务时下一站写的话：整备没做完优先，其次是等对方选关。
  const waitText = typeof hold === "string" ? hold : hold ? null : chooser ? `等${sideName(book, chooser)}选择` : null;
  // 登记和放宽都是选关这一步、没有进行中的任务时，任一方都能做。
  const choosing = Boolean(onChoices) && !activeRoomId && Boolean(chooser);
  // 登记只用于支线选关；主线选关的候选全是主线，书上没有翻牌这一步。
  const sideChoice = progress.next.every((id) => book.missions.find((m) => m.id === id)?.kind === "side");
  const canRegister = choosing && !sideDeck && !registered && sideChoice && progress.next.filter((id) => !agendaSides.has(id)).length > 1;
  const skipId = onSkip && !activeRoomId && !picking && !hold ? (progress.skippableStepId ?? null) : null;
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
  /**
   * 战役现在走到哪、接下来是什么、轮到谁选（E2 的 nextKind、choice、waitingFor、forcedQueue）：星图上面一行说清。
   * 真正的按钮还在星图的站点上（开始任务、跳过），这里只说一句话。任务进行中、整备没做完时不说（站点上已经写了）。
   */
  const forced = progress.forcedQueue ?? [];
  const nowText = claiming
    ? progress.waitingFor && `等${sideName(book, progress.waitingFor)}${reserving(progress) ? "选择下一个任务" : "领取奖励"}`
    : activeRoomId || hold
      ? null
      : progress.choice?.id && progress.choice.prompt
        ? progress.choice.prompt
        : progress.waitingFor
          ? `等${sideName(book, progress.waitingFor)}选择下一个任务`
          : progress.nextKind === "forced" && progress.next[0]
            ? `强制任务：${title(progress.next[0])}${forced.length > 1 ? `，之后还有 ${forced.length - 1} 个` : ""}`
            : // 普通的下一关不另写一行：星图上这一站已经亮着、写着任务名（审计第 23 条）。
              null;

  const missionKind = (id: string) => book.missions.find((m) => m.id === id)?.kind ?? "story";
  const candidates = activeRoomId ? [] : [...progress.next].sort((a, b) => Number(missionKind(a) === "side") - Number(missionKind(b) === "side"));
  /** 一个候选下面的按钮：登记时是翻开，能开任务的一方是开始任务，否则不放。 */
  const choiceAct = (id: string, kind: StoryMissionKind) =>
    agendaSides.has(id) ? (
      // 议程支线不翻牌，只有英雄方开房。
      progress.you === "p2" && !hold && !picking ? (
        <button className="story-quiet" disabled={busy || !scenario(id)} onClick={() => onStart(id)}>
          开始任务
        </button>
      ) : null
    ) : picking ? (
      <button className={picking.has(id) ? "story-go" : "story-quiet"} aria-pressed={picking.has(id)} onClick={() => toggle(id)}>
        {picking.has(id) ? "已翻开" : "翻开"}
      </button>
    ) : mayStart ? (
      <button className={kind === "side" ? "story-quiet" : "story-go"} disabled={busy || !scenario(id)} onClick={() => onStart(id)}>
        开始任务
      </button>
    ) : null;
  // 按钮都放在星图上面固定的地方，星图只管看（审计第 20 条）：只有一个候选时就是一个按钮；
  // 几个候选时逐个列出名字和按钮。分岔点（候选太多）在星图上只写个数，名字一直列出来，没按钮的一方也看得到。
  const single = candidates.length === 1 ? choiceAct(candidates[0], missionKind(candidates[0])) : null;
  // 每个候选配上自己的任务牌，两席都看得到在挑什么。整备没做完时只是预告，照旧只写名字。
  const { look, layer } = useCardLook("p2");
  const cards = useMemo(() => cardIndex(pkg?.cards), [pkg]);
  const faces = new Map(
    hold ? [] : candidates.flatMap((id) => {
      const card = missionCard(book, id, agendaSides.has(id) || missionKind(id) === "forced", cards, pkg?.units ?? []);
      return card ? [[id, <MissionFace id={id} name={title(id)} orig={origName(scenario(id))} card={card} look={look} />] as const] : [];
    }),
  );
  const listed = candidates.length > 1 && (faces.size > 0 || stops.some((st) => st.fork) || candidates.some((id) => choiceAct(id, missionKind(id)))) ? candidates : null;
  const tools = waiting || skipId || canWiden || canRegister;
  // 现在要做的事一条说清：左边是哪一关（或在等谁、要选什么），右边是按钮。放在最上面，打开页面第一眼就是它。
  const acts = activeRoomId || single || tools;
  const lead = nowText || (activeRoomId && progress.active ? title(progress.active) : single ? title(candidates[0]) : null);
  const mine = Boolean(activeRoomId || single || progress.choice?.id);
  // 只有一关可打：牌面直接摆在这一条里，上面写的就是任务名时不写两遍。
  const face = candidates.length === 1 ? faces.get(candidates[0]) : undefined;
  const now = (lead || acts || face) && (
    <div className={mine ? "jr-now mine" : progress.waitingFor ? "jr-now wait" : "jr-now"}>
      {lead && !(face && lead === title(candidates[0])) && <p>{lead}</p>}
      {face}
      {acts && (
        <div className="jr-acts">
          {activeRoomId ? (
            <>
              <a className="story-go" href={`#/room/${encodeURIComponent(activeRoomId)}`}>
                {roomEntry(activeRoomId, progress.active, Boolean(props.choosing))}
              </a>
              {onAbandon && (
                <button className="story-quiet" disabled={busy} onClick={onAbandon}>
                  放弃
                </button>
              )}
            </>
          ) : (
            single
          )}
          {tools && (
            <>
              {waiting && (chooser === progress.you || !nowText) && <span className="jr-note">{chooser === progress.you ? "没有能打的可选任务" : `等${sideName(book, chooser!)}选择`}</span>}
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
                // 确认认的是这个任务：对方抢先跳过了，换成下一个可选任务时要从头再点。
                <button className="story-quiet" disabled={busy} onClick={() => press(`skip:${skipId}`, () => onSkip!(skipId))}>
                  {armed === `skip:${skipId}` ? "再点一次确认跳过" : "跳过这个可选任务"}
                </button>
              )}
            </>
          )}
        </div>
      )}
    </div>
  );
  // 能选的时候名单跟着上面那句“选什么”；整备期间只是预告，留在星图下面，不把整备台往下挤。
  const list = listed && (
    <ul className={faces.size ? "jr-choices faced" : "jr-choices"}>
      {listed.map((id) => {
        const k = missionKind(id);
        const act = choiceAct(id, k);
        return (
          <li key={id} className={`jr-choice ${k}${picking?.has(id) ? " picked" : ""}${faces.has(id) ? " faced" : ""}`}>
            {faces.get(id) ?? (
              <span className="jr-name" title={origName(scenario(id))}>
                {title(id)}
              </span>
            )}
            {act && <span className="jr-act">{act}</span>}
          </li>
        );
      })}
    </ul>
  );
  return (
    <section className="journey" style={skin(book, progress.you).style}>
      <header className="jr-head">
        {props.title ?? <h2>{bookName(book)}</h2>}
        {/* 简介是开场白，打过一关就不再占地方。双方名字在下面各自的资料块上。 */}
        {book.intro && progress.played.length === 0 && <p className="jr-intro">{storyZh(book.intro)}</p>}
        {!progress.seats[foe] && (
          <p className="jr-hint">
            {invite
              ? `${sideName(book, foe)}还没加入：把这个链接发给对方，对方加入后${invite.then}。`
              : `${sideName(book, foe)}还没加入：把这页的链接发给对方，你开了任务，对方那页就会出现进房间的按钮。`}
            <CopyLink href={invite?.href} />
          </p>
        )}
      </header>
      {finished || progress.nextKind === "epilogue" ? <Finale book={book} progress={progress} title={title} /> : now}
      {!hold && list}
      {props.current}
      <div className={backdrop ? "jr-view mapped" : "jr-view"}>
        {backdrop && <MapCover className="jr-backdrop" map={backdrop} w={15} h={5} />}
        <div className="jr-map" ref={mapRef}>
          <div className="jr-field" style={fieldWidth ? { width: fieldWidth } : undefined}>
            <svg className="jr-lines" viewBox="0 0 100 100" preserveAspectRatio="none" aria-hidden>
              {lines.map(([a, b, open], i) => (
                <line key={i} x1={a.x} y1={a.y} x2={b.x} y2={b.y} className={open ? "open" : undefined} vectorEffect="non-scaling-stroke" />
              ))}
            </svg>
            <ol className="jr-route">
              {stops.map((st, i) => {
                const cls = ["jr-stop", st.kind, st.done ? "done" : st.later ? "later" : "next", st.abandoned ? "abandoned" : "", st.winner ? `win-${st.winner}` : "", st.beside ? "beside" : ""]
                  .filter(Boolean)
                  .join(" ");
                return (
                  <li key={i} className={cls} style={{ left: `${st.x}%`, top: `${st.y}%` }}>
                    <span className="jr-dot">{st.done && st.winner && !st.abandoned && <Emblem book={book} seat={st.winner} className="jr-emblem" />}</span>
                    <div className="jr-label">
                      {st.no && <span className="jr-no">{st.no}</span>}
                      {st.fork ? (
                        <>
                          <span className="jr-name">{st.fork} 个可选任务</span>
                          {!mayStart && !picking && waitText && <span className="jr-result">{waitText}</span>}
                        </>
                      ) : (
                        <span className="jr-name" title={origName(scenario(st.id))}>
                          {title(st.id)}
                        </span>
                      )}
                      {st.fork ? null : st.done ? (
                        <span className="jr-result">{st.abandoned ? "放弃" : st.winner ? `${sideName(book, st.winner)}胜` : "结束"}</span>
                      ) : (
                        !activeRoomId && !picking && !mayStart && st === firstNext && waitText && <span className="jr-result">{waitText}</span>
                      )}
                    </div>
                  </li>
                );
              })}
            </ol>
          </div>
        </div>
      </div>
      {deck}
      {hold && list}
      {layer}
    </section>
  );
}

/**
 * 战役结局：放在星图上面，和任务结算一个版式——胜方徽记、胜负大字、双方各赢了几关、一路每关的胜负、尾声。
 * 每关一个小方块按打的顺序排，胜方的阵营色；放弃的画空心。名字放在提示里，完整路线在下面的星图上。
 */
function Finale({ book, progress, title }: { book: Storybook; progress: CampaignStory; title: (id: string) => string }) {
  const w = progress.campaignWinner ?? null;
  const won = (s: Seat) => progress.played.filter((p) => p.status === "settled" && p.winner === s).length;
  return (
    <section className={`jr-finale win-${w ?? "none"}`}>
      {w && <Emblem book={book} seat={w} className="jf-mark" />}
      <p className="jf-kicker">战役结束</p>
      <h3 className="jf-verdict">{w ? `${sideName(book, w)}胜利` : "战役完成"}</h3>
      <div className="jf-tally">
        {(["p1", "p2"] as const).map((s, i) => [
          i === 1 && (
            <span key="colon" className="jf-colon">
              :
            </span>
          ),
          <div key={s} className={`jf-side side-${s}${w && s !== w ? " lost" : ""}`}>
            <span>{sideName(book, s)}</span>
            <b>{won(s)}</b>
          </div>,
        ])}
      </div>
      <ol className="jf-run">
        {progress.played.map((p, i) => (
          <li
            key={i}
            className={p.status === "abandoned" ? "abandoned" : p.winner ? `side-${p.winner}` : undefined}
            title={`${title(p.missionId)}：${p.status === "abandoned" ? "放弃" : p.winner ? `${sideName(book, p.winner)}胜` : "结束"}`}
          />
        ))}
      </ol>
      {progress.epilogue && <Paras className="jf-epilogue" text={storyZh(progress.epilogue)} />}
    </section>
  );
}

