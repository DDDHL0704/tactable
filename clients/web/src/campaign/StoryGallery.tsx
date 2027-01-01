import { useEffect, useLayoutEffect, useState } from "react";
import { createPortal } from "react-dom";
import { api } from "../api/rest";
import type { ContentPackage, Figure, Group, Seat, TableView, Token } from "../api/types";
import { Table, type TableActions } from "../table/Table";
import { zhName } from "../table/labels";
import { deskPages, usePages } from "../table/skin";
import { cardIndex, PrepRound, PrepSetup } from "./Preparation";
import { prepRound, prepSetup, type PrepStep } from "./prepFixture";
import { SideDeckChoice, SideDeckStrip } from "./SideDeck";
import { BookPicker, BookSetup, Journey } from "./StoryCampaign";
import { endReason, guarded, standing } from "../table/goals";
import { tokenDefMap } from "../table/tokenIcons";
import { RoundRecap } from "../table/RoundRecap";
import { Briefing, MissionEnd, StoryComm } from "./StoryParts";
import { rewardLines, sideName, storyZh, type CampaignStory, type SideDeckConfig, type SideDeckState, type Storybook } from "./story";
import { SettleModal } from "./SettleModal";
import { BridgeEnd } from "./BridgeEnd";
import { useHandOut } from "./handOut";
import { heroEnds, payout } from "./payout";
import { linkedBook, reserveEffect, samplePay, type SamplePay, sampleCampaignStory, sampleChoiceStory, sampleCrowdedStory, samplePlot, samplePlotStory, sampleReserveStory, sampleNewObjectives, sampleSettlePreview, sampleSides, sampleStory, storybooks, storyPackage, storyView } from "./storyFixture";
import { LoadoutPageSample, LoadoutSample } from "./LoadoutSample";
import { OpeningSample } from "./OpeningSample";
import { MuteButton } from "../ui/sound";
import { MissionPicks } from "./MissionFace";
import { MissionPick } from "./MissionPick";
import { Upgrade } from "./Upgrade";
import { Shop } from "./Shop";

// 本地样例页 #/fixture/story?s=brief&seat=p1：挨个看战役剧本的仪式界面，不连房间。
// 默认用仓库里的占位内容。加 pkg=<内容包> 时改读本机后端里的内容包：地图、标记、棋子都用它的，
// 方便拿玩家自己的内容包看效果。这些参数只在本机用，内容包不进仓库：
//   scenario  任务（默认第一个有中文名的）      u1 / u2  双方摆上桌的单位，逗号分隔
//   e1 / e2   双方徽记的资源编号                c1 / c2  双方阵营色
//   n1 / n2   双方名字                          bn       故事书名      bg  背景图资源编号
//   why=roundLimit / heroesWounded / none  结束页因为哪一条结束（默认 objective）
//   pay=hero / card / later / wait / full / hand / settled / none / failed / manual  结束页看哪一种账，默认 full；
//             card 指定用哪几张卡，逗号分隔；tale=1 从结局剧情那一步看起，tale=long 换成很长的一段
//   choice=1  星图换成“英雄方从两个支线里选”的时候；登记和放宽在本页模拟
//   choice=empty  同上，但已经登记过、登记的都不能打了
//   choice=many  同上，但能选十八个支线，候选列在星图下面
//   choice=main  主线两选一，牌面是书里标的
//   choice=reserve  打完一关当场定下一关：英雄方选，指挥官方在等
//   choice=started  英雄方已经开了其中一个支线，候选撤下
//   choice=plotted  上面那关议程支线已经开了房
//   past=9  前面已经打过九关，看路怎么收
//   choice=plot / threat / forced / skip / stuck / editing  多一关议程支线、有一关是威胁任务、强制任务、能跳过、没有能打的、英雄在整理物品
//   gear=1 / over  关前能整理物品 / 有人带多了（只有选关屏用）
//   以上地址另带 ?pages=bridge 看“指挥舱”的选关屏
//   items=over / fit  星图下面摆关前整理物品：有人带多了、没带多
//   deck=pre     星图下面摆支线牌堆，首关前还没翻牌
//   deck=open    同上，打完首关翻开两张（每次打开本页都重播翻牌）；sd 指定用哪几张卡，逗号分隔
//   deck=choose  英雄方挑放进牌堆的支线（seat=p1 时是指挥官方在等）
//   step=setup / upgrade / trade  整备页看哪一步（默认 upgrade）；地址另带 ?pages=bridge 看“指挥舱”的买卖屏和下面几步，?pages=off 看旧样子
//   step=setup（指挥官方）/ side（英雄方）  开局组牌的两屏，也只有“指挥舱”有
//   step=over / fit / pick  关前整理：有人带多了、正好、正好但有几关可去；只有“指挥舱”有

const SCREENS = [
  ["shelf", "选书"],
  ["setup", "选英雄"],
  ["journey", "星图"],
  ["prep", "整备"],
  ["brief", "简报"],
  ["round", "回合"],
  ["event", "剧情"],
  ["play", "对局"],
  ["end", "结束"],
] as const;
type Screen = (typeof SCREENS)[number][0];

const readQuery = () => new URLSearchParams(location.hash.split("?")[1] ?? "");

const noop: TableActions = {
  do: async () => ({ ok: true }),
  takeSeat: async () => ({ ok: true }),
  queryReach: async () => ({ cells: [] }),
  queryMeasure: async () => ({ distance: null, adjacent: false, los: false, losLines: null }),
  queryCommandPlays: async () => ({ viewOrder: 0, canSubmit: false, cards: [] }),
  queryAttackPreview: async () => null,
  querySurgePreview: async () => null,
  queryInteractionPreview: async () => null,
  ping: () => {},
  chat: () => {},
};

/** 用真实内容包摆一张战役桌面：任务自带的标记照摆，单位按顺序找空格，指挥官方从右往左、英雄方从左往右。 */
function realView(pkg: ContentPackage, scenarioId: string, units: Record<Seat, string[]>): TableView | null {
  const scenario = pkg.scenarios.find((s) => s.id === scenarioId);
  const map = scenario && pkg.maps.find((m) => m.id === scenario.mapId);
  if (!scenario || !map) return null;
  const tokens: Token[] = (scenario.tokens ?? []).map((t, i) => {
    const def = pkg.tokens.find((d) => d.id === t.defId);
    return { id: `k${i}`, defId: t.defId, label: def ? zhName(def) : t.defId, color: def?.color ?? null, x: t.x, y: t.y, faceUp: true, owner: null };
  });
  const taken = new Set(tokens.map((t) => `${t.x},${t.y}`));
  const fits = (x: number, y: number, w: number, h: number) => {
    for (let dy = 0; dy < h; dy++) for (let dx = 0; dx < w; dx++) if (map.terrain[y + dy]?.[x + dx] !== "." || taken.has(`${x + dx},${y + dy}`)) return false;
    return true;
  };
  const cells: [number, number][] = [];
  for (let y = 0; y < map.height; y++) for (let x = 0; x < map.width; x++) cells.push([x, y]);
  const groups: Group[] = [];
  const figures: Figure[] = [];
  for (const seat of ["p1", "p2"] as Seat[]) {
    const order = seat === "p1" ? [...cells].sort((a, b) => b[0] - a[0] || a[1] - b[1]) : [...cells].sort((a, b) => a[0] - b[0] || b[1] - a[1]);
    for (const id of units[seat]) {
      const u = pkg.units.find((x) => x.id === id);
      if (!u) continue;
      const g: Group = { id: `g${groups.length + 1}`, owner: seat, unitDefId: u.id, label: zhName(u), activated: false, figureIds: [] };
      for (let i = 0; i < u.figures; i++) {
        const spot = order.find(([x, y]) => fits(x, y, u.size.w, u.size.h));
        if (!spot) break;
        const [x, y] = spot;
        for (let dy = 0; dy < u.size.h; dy++) for (let dx = 0; dx < u.size.w; dx++) taken.add(`${x + dx},${y + dy}`);
        const fid = `f${figures.length + 1}`;
        g.figureIds.push(fid);
        figures.push({ id: fid, groupId: g.id, owner: seat, unitDefId: u.id, label: String(i + 1), x, y, w: u.size.w, h: u.size.h, damage: figures.length === 1 ? 3 : 0, strain: 0, conditions: [], flags: {}, defeated: false });
      }
      groups.push(g);
    }
  }
  return {
    ...structuredClone(storyView),
    roomId: "story-gallery",
    packageId: pkg.id,
    scenarioId: scenario.id,
    map,
    groups,
    figures,
    tokens,
    zones: [],
    rolls: [],
    log: [],
    chat: [],
  };
}

export function StoryGallery() {
  const [q, setQ] = useState(readQuery);
  const screens = usePages();
  useEffect(() => {
    const onHash = () => setQ(readQuery());
    window.addEventListener("hashchange", onHash);
    return () => window.removeEventListener("hashchange", onHash);
  }, []);
  const go = (patch: Record<string, string>) => {
    const next = new URLSearchParams(q);
    for (const [k, v] of Object.entries(patch)) next.set(k, v);
    location.hash = `#/fixture/story?${next.toString()}`;
  };

  const s = q.get("s");
  const screen = (SCREENS.some(([k]) => k === s) ? s : "brief") as Screen;
  const seat: Seat = q.get("seat") === "p2" ? "p2" : "p1";
  const step = (q.get("step") ?? "upgrade") as PrepStep | "over" | "fit" | "pick" | "side";
  const pkgId = q.get("pkg");
  // 选关样例的登记结果：null 是没登记。和后端一样，登记后 next 只留交集，交集可能为空。
  const [registered, setRegistered] = useState<string[] | null>(() => (readQuery().get("choice") === "empty" ? [] : null));
  const deckMode = q.get("deck");
  const reserve = q.get("choice") === "reserve";
  const choice = q.get("choice");
  const plotted = choice === "plotted";
  const started = choice === "started" || plotted;
  const choiceBase =
    deckMode === "pre" || deckMode === "choose"
      ? { ...sampleCampaignStory, played: [], next: [sampleCampaignStory.played[0].missionId] }
      : deckMode === "open"
        ? sampleChoiceStory
        : q.get("choice") === "many"
          ? sampleCrowdedStory
          : q.get("choice") === "main"
            ? { ...sampleChoiceStory, next: ["broken-bridge", "lighthouse"] }
            : reserve
              ? sampleReserveStory(seat)
              : started
                ? { ...sampleChoiceStory, active: plotted ? "side-1" : "fog-yard", next: [], choicesBy: null }
                : choice === "plot"
                  ? samplePlotStory
                  : choice === "forced"
                    ? { ...sampleCampaignStory, next: ["side-2"], nextKind: "forced" as const, forcedQueue: ["side-2", "side-3"], reservedMissionId: "lighthouse" }
                    : choice === "skip" || choice === "stuck"
                      ? { ...sampleChoiceStory, next: choice === "stuck" ? [] : sampleChoiceStory.next, skippableStepId: seat === "p2" ? "s-optional" : null }
                      : choice === "editing"
                        ? sampleCampaignStory
                : q.get("choice")
                  ? sampleChoiceStory
                  : sampleCampaignStory;
  // 选关时服务器给轮到的一席一句提示，另一席只知道在等谁。
  const asked = choiceBase.choicesBy && choiceBase.next.length
    ? seat === choiceBase.choicesBy
      ? { choice: { id: "campaign:2:pick", prompt: q.get("choice") === "main" ? "请选择下一关" : "请选择支线任务", optionCount: choiceBase.next.length } }
      : { choice: { optionCount: choiceBase.next.length }, waitingFor: choiceBase.choicesBy }
    : null;
  const progress: CampaignStory = registered
    ? { ...choiceBase, ...asked, next: choiceBase.next.filter((id) => registered.includes(id)), sideChoices: registered }
    : { ...choiceBase, ...asked };

  const [bridge] = useState(deskPages);
  // “结束”页点结算：打开结算弹窗，用启用整备的预填（含可改金额的补给箱信用点）。提交只关弹窗。
  const [settling, setSettling] = useState(false);
  // 选关屏点“战役”看整页，再点回来。
  const [aside, setAside] = useState(false);
  const [real, setReal] = useState<ContentPackage | null>(null);
  const [failure, setFailure] = useState<string | null>(null);
  useEffect(() => {
    if (!pkgId) return setReal(null);
    api.package(pkgId).then(setReal, (e: unknown) => setFailure(`读不到内容包 ${pkgId}：${String(e)}`));
  }, [pkgId]);

  // 回合横幅和剧情通讯放进桌面的地图区域里，和真实房间一样。
  const [board, setBoard] = useState<HTMLElement | null>(null);
  useLayoutEffect(() => {
    const el = document.querySelector<HTMLElement>(".story-root .board");
    if (el !== board) setBoard(el);
  });

  if (pkgId && !real) return <div className="story-page">{failure ?? "读取内容包…"}</div>;

  const pkg = real ?? storyPackage;
  // 真实内容包：优先挑有中文名的任务，故事书里的任务按顺序换成它们。
  const named = real ? [...real.scenarios.filter((x) => x.nameZh), ...real.scenarios.filter((x) => !x.nameZh)] : [];
  const chosen = real ? (real.scenarios.find((x) => x.id === q.get("scenario")) ?? named[0]) : null;
  const picks = chosen ? [chosen, ...named.filter((x) => x !== chosen)] : [];
  const list = (k: string) => (q.get(k) ?? "").split(",").filter(Boolean);
  const defaults = (side: Seat, n: number) => real!.units.filter((u) => u.side === side && u.size.w === 1 && u.size.h === 1).slice(0, n).map((u) => u.id);

  const base = storybooks[0];
  const side = (k: Seat, n: string) => ({ ...base.sides[k], name: q.get(`n${n}`) ?? base.sides[k].name, emblem: q.get(`e${n}`), color: q.get(`c${n}`) });
  const book: Storybook = {
    ...base,
    name: q.get("bn") ?? base.name,
    sides: { p1: side("p1", "1"), p2: side("p2", "2") },
    background: q.get("bg"),
    missions: real ? base.missions.map((m, i) => ({ ...m, scenarioId: picks[i % picks.length].id })) : (reserve || q.get("choice") === "main" ? linkedBook : base).missions,
  };
  const walked = Number(q.get("past"));
  const past = walked > 0 && {
    played: Array.from({ length: walked }, (_, i) => ({ missionId: book.missions[i % 5].id, winner: (i % 3 ? "p2" : "p1") as Seat, status: i === 3 ? ("abandoned" as const) : ("settled" as const) })),
  };
  const books = [book, ...storybooks.slice(1)];

  const fromReal = real && chosen ? realView(real, chosen.id, { p1: list("u1").length ? list("u1") : defaults("p1", 2), p2: list("u2").length ? list("u2") : defaults("p2", 4) }) : null;
  const scenario = chosen ?? storyPackage.scenarios.find((x) => x.id === sampleStory.missionId);
  const view: TableView = {
    ...(fromReal ?? storyView),
    you: seat,
    name: `${book.name} · ${scenario ? zhName(scenario) : ""}`,
    seats: {
      p1: { ...storyView.seats.p1, label: book.sides.p1.name },
      p2: { ...storyView.seats.p2, label: book.sides.p2.name },
    },
    // 桌面自带的仪式层只留指挥官侧栏里的剧本控制，其余按样例页的选择单独摆。
    story: ["round", "event", "play"].includes(screen) ? { ...sampleStory, events: [], result: null } : null,
  };
  // 结束页的局面：打完一轮，终端只剩一点生命。
  const why = q.get("why") ?? "objective";
  const over: TableView = {
    ...view, phase: "status", tokens: view.tokens.map((t) => (t.defId === "t-terminal" ? { ...t, health: 4, damage: 3 } : t)),
    story: { ...sampleStory, result: { ...sampleStory.result!, reason: why === "roundLimit" || why === "heroesWounded" || why === "objective" ? why : null } },
  };
  localStorage.setItem(`story-brief:${view.roomId}:${view.story?.missionId ?? view.scenarioId}`, "1");

  // 支线牌堆样例：卡用 sd 指定的，没指定就取内容包里前几张有图的卡（占位包没有图，先取任务牌）。
  const someCards = pkg.cards.some((c) => c.image) ? pkg.cards.filter((c) => c.image) : [...pkg.cards].sort((a, b) => Number(b.deck === "mission") - Number(a.deck === "mission"));
  const sdCards = list("sd").length ? list("sd") : someCards.slice(0, 6).map((c) => c.id);
  // 前两个候选配上任务牌，其余的只有名字，两种格子摆在一起看。
  // 样例里的任务配自己那张牌；真实内容包按顺序借几张。
  const sdCard = (missionId: string, i: number) => (pkg.cards.some((c) => c.id === `m-${missionId}`) ? `m-${missionId}` : sdCards[i % sdCards.length]);
  const sdConfig: SideDeckConfig = { personal: [], chosen: [], random: progress.next.slice(0, 2).map((missionId, i) => ({ cardDefId: sdCard(missionId, i), missionId })), chooseCount: 4, randomCount: 4, drawAfterFirst: 2, drawAfterSide: 1 };
  if (choice === "threat") sdConfig.threat = { cards: [{ cardDefId: "m-fog-yard", missionId: "fog-yard", rewardCardDefId: "c-rush" }], drawAfterFirst: 1 };
  if (choice) sdConfig.personal = [{ cardDefId: "m-old-store", missionId: "old-store", heroUnitDefId: "h-docker" }];
  const sdState: SideDeckState | null =
    deckMode === "pre"
      ? { built: true, revealed: [], remaining: 12, needsChoice: false }
      : deckMode === "open"
        ? {
            built: true,
            revealed: progress.next.map((missionId, i) => ({ cardDefId: sdCard(missionId, i), missionId })),
            remaining: 10,
            needsChoice: false,
            threat: { revealed: [0, 1].map((i) => ({ cardDefId: sdCards[(i + 2) % sdCards.length], missionId: `t${i}`, rewardCardDefId: sdCards[(i + 4) % sdCards.length] })), remaining: 3 },
          }
        : deckMode === "choose"
          ? {
              built: false,
              revealed: [],
              remaining: 0,
              needsChoice: true,
              // 第二、三张算同一个盟友，用来看互斥。
              chooseOptions: sdCards.map((cardDefId, i) => ({ cardDefId, missionId: `m${i}`, allyKey: i === 1 || i === 2 ? "ally" : null })),
            }
          : null;
  // 样例页每次打开都重播翻牌。
  if (deckMode === "open") localStorage.removeItem("side-seen:fixture");

  const page = screen === "shelf" || screen === "setup" || screen === "journey" || screen === "prep";
  const inBoard = (
    <>
      {screen === "round" && <RoundRecap recap={{ at: "start", round: 3, first: "p2", threat: { from: 5, to: 7 }, scores: [], ready: [], arrivals: [{ owner: "p1", unitDefId: "u-assault", n: 3 }] }} pkg={storyPackage} units={new Map(storyPackage.units.map((u) => [u.id, u]))} seat={seat} seatName={(x) => sideName(book, x)} book={book} hold />}
      {screen === "event" && <StoryComm events={Array.from({ length: Number(q.get("n") ?? 1) }, (_, k) => ({ ...sampleStory.events[0], seq: k }))} objectives={sampleNewObjectives} book={book} seat={seat} round={3} told onDone={() => go({ s: "play" })} />}
    </>
  );

  return (
    <div className="story-root">
      {page ? (
        <div className="story-page">
          {screen === "shelf" ? (
            <div className="story-veil book-veil">
              <BookPicker books={books} onPick={() => go({ s: "setup" })} onFree={() => {}} />
            </div>
          ) : screen === "setup" ? (
            <div className="story-veil book-veil">
              <BookSetup book={book} pkg={pkg} onBack={() => go({ s: "shelf" })} onCreate={() => go({ s: "journey" })} />
            </div>
          ) : screen === "prep" && screens.upgrade && step === "upgrade" ? (
            <Upgrade key={seat} {...prepRound(step, seat)} tools={<MuteButton />} onAside={() => {}} />
          ) : screen === "prep" && screens.shop && step === "trade" ? (
            <Shop key={seat} {...prepRound(step, seat)} pkg={pkg} tools={<MuteButton />} onAside={() => {}} />
          ) : screen === "prep" && screens.loadout && (step === "over" || step === "fit" || step === "pick") ? (
            <LoadoutPageSample key={step} step={step} />
          ) : screen === "prep" && screens.loadout && ((step === "setup" && seat === "p1") || step === "side") ? (
            <OpeningSample key={step} side={step === "side"} />
          ) : screen === "prep" ? (
            <div className="campaign-page">
              {step === "setup" ? <PrepSetup {...prepSetup()} you={seat} /> : <PrepRound key={`${step}${seat}`} {...prepRound(step === "trade" ? step : "upgrade", seat)} />}
            </div>
          ) : screens.pick && !aside && (!sdState || sdState.built) ? (
            <MissionPick
              key={`${choice}${progress.next.join()}`}
              book={{ ...book, missions: choice === "forced" ? book.missions.map((m) => (m.id === "side-2" ? { ...m, kind: "forced" as const } : m)) : book.missions, preparation: { decks: [], sideDeck: sdConfig } }}
              progress={{ ...progress, ...past, you: seat }}
              pkg={choice?.startsWith("plot") ? { ...pkg, cards: [...pkg.cards, samplePlot.card] } : pkg}
              owned={choice?.startsWith("plot") ? [samplePlot.owned] : []}
              activeRoomId={started ? "fixture" : null}
              busy={false}
              hold={choice === "editing" && seat === "p1" ? "英雄正在整理装备" : null}
              pile={sdState?.built ? { left: sdState.remaining, view: <SideDeckStrip campaignId="fixture" deck={sdState} config={sdConfig} progress={progress} cards={cardIndex(pkg.cards)} /> } : null}
              gear={seat === "p2" && q.get("gear") ? { over: q.get("gear") === "over" ? ["码头工"] : [], open: () => go({ s: "prep", step: q.get("gear") === "over" ? "over" : "fit" }) } : null}
              paused={choice === "forced"}
              tools={<MuteButton />}
              onStart={() => go({ s: "brief" })}
              onChoose={() => go({ choice: "main" })}
              onAbandon={() => go({ choice: "1" })}
              onChoices={(ids) => setRegistered(ids.length ? ids : null)}
              onSkip={() => go({ choice: "main" })}
              onUndo={() => go({ s: "prep" })}
              onAside={() => setAside(true)}
            />
          ) : (
            <>
              <Journey
                now={screens.pick && (!sdState || sdState.built) && <button className="primary" onClick={() => setAside(false)}>回到选关</button>}
                book={{ ...book, preparation: { decks: [], sideDeck: sdConfig } }}
                progress={{ ...progress, you: seat }}
                pkg={pkg}
                activeRoomId={started ? "fixture" : null}
                onStart={() => go({ s: "brief" })}
                onChoices={(ids) => setRegistered(ids.length ? ids : null)}
                current={reserve && seat === "p2" && <MissionPicks book={book} effect={reserveEffect} cards={cardIndex(pkg.cards)} units={pkg.units} you={seat} busy={false} onPick={() => go({ choice: "main" })} />}
                hold={reserve ? true : sdState && !sdState.built ? (seat === "p2" ? "先挑支线" : `等${book.sides.p2.name}挑支线`) : null}
                sideDeck={Boolean(sdState)}
                deck={sdState?.built && <SideDeckStrip campaignId="fixture" deck={sdState} config={sdConfig} progress={progress} cards={cardIndex(pkg.cards)} />}
              />
              {q.get("items") && <LoadoutSample key={q.get("items")} over={q.get("items") === "over"} />}
              {sdState && !sdState.built && seat === "p2" && (
                <div className="journey">
                  <SideDeckChoice deck={sdState} config={sdConfig} cards={cardIndex(pkg.cards)} busy={false} onChoose={(ids) => alert(`放进牌堆：${ids.join("、")}`)} />
                </div>
              )}
            </>
          )}
        </div>
      ) : (
        <Table view={view} pkg={pkg} actions={noop} connection="online" pings={[]} />
      )}

      {!page && board && createPortal(inBoard, board)}
      {screen === "brief" && <Briefing book={book} story={sampleStory} scenario={scenario} map={view.map} seat={seat} setup={q.get("setup") as Seat | null} onStart={() => go({ s: "round" })} />}
      {screen === "end" && bridge && <SampleEnd kind={(q.get("pay") ?? "full") as SamplePay} tale={q.get("tale")} view={over} pkg={pkg} book={book} seat={seat} cards={list("card")} onSettle={() => setSettling(true)} onClose={() => go({ s: "play" })} onPicked={() => go({ pay: "full" })} />}
      {screen === "end" && !bridge && (
        <MissionEnd
          result={sampleStory.result!}
          why={endReason(over)}
          state={standing(over, tokenDefMap(pkg.tokens), (id) => pkg.units.find((u) => u.id === id)?.strain != null, guarded(over, new Map(pkg.units.map((u) => [u.id, u]))))}
          book={book}
          scenario={scenario}
          seat={seat}
          lines={{ p1: rewardLines(sampleSides.p1, sampleStory.result!.rewardPreview!.sides.p1), p2: rewardLines(sampleSides.p2, sampleStory.result!.rewardPreview!.sides.p2) }}
          notes={sampleStory.result!.rewardPreview!.notes}
          onSettle={() => setSettling(true)}
          onClose={() => go({ s: "play" })}
          onward="去整备"
        />
      )}
      {settling && (
        <SettleModal
          campaignId="sample"
          preview={sampleSettlePreview}
          seatNames={{ p1: book.sides.p1.name, p2: book.sides.p2.name }}
          onSettle={async (_sides, _notes, _version, recipients) => {
            console.info("样例结算", recipients);
            return null;
          }}
          onClose={() => setSettling(false)}
        />
      )}

      <nav className="story-gallery-bar">
        {SCREENS.map(([k, name]) => (
          <button key={k} className={screen === k ? "on" : undefined} onClick={() => go({ s: k })}>
            {name}
          </button>
        ))}
        <span />
        {(["p1", "p2"] as Seat[]).map((x) => (
          <button key={x} className={seat === x ? "on" : undefined} onClick={() => go({ seat: x })}>
            {book.sides[x].name}
          </button>
        ))}
      </nav>
    </div>
  );
}

/** 指挥舱的结束页：账是编的，画面和真房间同一个组件。 */
function SampleEnd({ kind, tale, view, pkg, book, seat, cards, onSettle, onClose, onPicked }: { kind: SamplePay; tale: string | null; view: TableView; pkg: ContentPackage; book: Storybook; seat: Seat; cards: string[]; onSettle: () => void; onClose: () => void; onPicked: () => void }) {
  const [telling, setTelling] = useState(Boolean(tale));
  const index = cardIndex(pkg.cards);
  // 样例桌面上几名英雄同组同名，这里给各自的名字和编号，才看得出奖励给了谁。
  const heroes = heroEnds(view, pkg.units).map((h, i) => ({ ...h, id: `h${i + 1}`, name: pkg.id === storyPackage.id ? (["码头工", "随船医生", "领航员", "老水手"][i] ?? h.name) : h.name }));
  const faces = pkg.cards.filter((c) => c.image);
  const picked = cards.length ? cards : (faces.length > 2 ? faces : pkg.cards).slice(0, 3).map((c) => c.id);
  const units = new Map(pkg.units.map((u) => [u.id, u]));
  const p = samplePay(kind, picked, heroes, pkg.units);
  const hand = useHandOut({ on: kind === "manual", preview: p.preview, heroes: heroes.map((h) => ({ id: h.id, unitDefId: "", name: h.name })) });
  const label = (id: string) => zhName(index.get(id) ?? { name: id });
  return (
    <BridgeEnd
      result={tale === "long" ? { ...sampleStory.result!, story: { text: Array(5).fill(storyZh(sampleStory.result!.story).repeat(2)).join("\n") } } : sampleStory.result!}
      why={endReason(view)}
      state={standing(view, tokenDefMap(pkg.tokens), (id) => units.get(id)?.strain != null, guarded(view, units))}
      book={book}
      seat={seat}
      settled={p.settled}
      landing
      telling={telling}
      onTold={() => setTelling(false)}
      pay={kind === "failed" ? null : payout({ before: p.before, after: p.after, preview: hand.preview, perCrate: 50 })}
      lines={null}
      rewardReady={kind !== "failed"}
      rewardError={kind === "failed" ? "连不上服务器" : undefined}
      onRetryRewards={() => {}}
      notes={p.preview.notes}
      calculations={p.preview.calculations}
      heroes={heroes}
      cards={index}
      units={units}
      pick={hand.pick ?? (p.options && { id: kind, prompt: p.prizeId ? `确认奖励「${label(p.prizeId)}」` : "选择一张奖励牌", options: p.options.map((o) => ({ ...o, label: o.id.startsWith("card:") ? label(o.label) : o.label })), prize: p.prizeId ? { cardId: p.prizeId } : null, sending: false, onPick: onPicked })}
      onRedo={hand.onRedo}
      waitingFor={kind === "wait" ? book.sides[seat === "p1" ? "p2" : "p1"].name : null}
      onSettle={onSettle}
      onClose={onClose}
      campaignHref="#/fixture/story?s=journey"
      onward="去整备"
      onConfirm={
        kind === "manual" && !hand.recipients
          ? undefined
          : async () => {
              if (hand.recipients) console.info("样例结算", hand.recipients);
              return null;
            }
      }
    />
  );
}
