import { useEffect, useRef, useState, type ReactNode } from "react";
import { api } from "../api/rest";
import { MAX_ZIP, peekPackage } from "../api/zip";
import type { CampaignSummary, ContentPackage, Mode, PackageSummary, ScenarioDef, Seat } from "../api/types";
import { emptySides } from "../campaign/SideEditor";
import { BookPicker, BookSetup, missionMap } from "../campaign/StoryCampaign";
import { choosingIn, useActiveChoices } from "../campaign/activeChoices";
import { goSeat } from "../campaign/recovery";
import { CodeEntry } from "../campaign/SeatCode";
import { toBody, useEsc } from "../campaign/StoryParts";
import { bookName, type CampaignHero, type Storybook } from "../campaign/story";
import { getIdentity, setNickname } from "../identity";
import { origName, zhName } from "../table/labels";
import { MapCover, MapThumb } from "../table/MapThumb";
import { standardOpening } from "../table/roster";
import { useAttention } from "./attention";
import { firstWithBooks } from "./startPackage";
import { MuteButton } from "./sound";

const modeText: Record<Mode, string> = { skirmish: "遭遇战", campaign: "战役" };

// 内容包和战役列表分开重试。没读到战役时不能当成一个存档都没有。
// every 是停留时隔多少毫秒悄悄再读一次：读失败留着上一份，上一次还没回来就等它。
function useLobbyList<T>(read: () => Promise<T[]>, every?: number) {
  const [items, setItems] = useState<T[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [attempt, setAttempt] = useState(0);
  useEffect(() => {
    let live = true;
    setError(null);
    read().then(
      (list) => {
        if (live) setItems(list);
      },
      (e) => {
        if (live) setError(e.message);
      },
    );
    return () => {
      live = false;
    };
  }, [read, attempt]);
  useEffect(() => {
    if (!every) return;
    let busy = false;
    const timer = setInterval(() => {
      if (busy) return;
      busy = true;
      read()
        .then(setItems, () => {})
        .finally(() => (busy = false));
    }, every);
    return () => clearInterval(timer);
  }, [read, every]);
  return { items, error, retry: () => setAttempt((n) => n + 1) };
}

export function Lobby({ onEnter }: { onEnter: (roomId: string) => void }) {
  const [nickname, setNick] = useState(getIdentity().nickname);
  const { items: rooms, error: roomError } = useLobbyList(api.rooms);
  const packageList = useLobbyList(api.packages);
  // 轮到谁整备只有战役列表带着，停留时每半分钟重读一次。
  const campaignList = useLobbyList(api.campaigns, 30_000);
  // 房外待选（#672）：进入、切回、停留时读，顶部那场和下面各行都用这一份。
  const choices = useActiveChoices();
  const choosing = (c: CampaignSummary) => choosingIn(choices, c.id, c.activeRoomId);
  useAttention(
    (campaignList.items ?? []).flatMap((c) =>
      choosing(c)
        ? [{ key: `choice:${c.id}`, text: "等你选择", name: c.name }]
        : !c.activeRoomId && c.preparationTurn === "you"
          ? [{ key: `prep:${c.id}`, text: "轮到你整备", name: c.name }]
          : [],
    ),
    Boolean(campaignList.items && choices),
  );
  const packages = packageList.items ?? [];
  const packageName = (id: string) => {
    const p = packages.find((x) => x.id === id);
    return p ? zhName(p) : id;
  };
  const [failure, setFailure] = useState<string | null>(null);
  const [contentOpen, setContentOpen] = useState(false);

  // 最显眼的是“继续”：正在打任务的战役优先，其次最近动过的。别的战役和房间排在下面。
  const sorted = [...(campaignList.items ?? [])].sort((a, b) => Number(Boolean(b.activeRoomId)) - Number(Boolean(a.activeRoomId)) || b.updatedAt.localeCompare(a.updatedAt));
  const hero = sorted[0];
  const others = sorted.slice(1);
  // 新对局默认用带故事书的内容包（演示包没有，默认选它就看不到战役），有几个时先看最近那场战役用的。
  const recent = hero?.packageId;
  const [start, setStart] = useState<string | null>(null);
  useEffect(() => {
    if (!packageList.items?.length) return;
    let live = true;
    const ids = packageList.items.map((p) => p.id).sort((a, b) => Number(b === recent) - Number(a === recent));
    void firstWithBooks(ids, api.package).then((id) => live && setStart(id));
    return () => {
      live = false;
    };
  }, [recent, packageList.items]);
  // 自己战役正在打的房间，上面的战役那一条已经能直接进，不再列第二遍。
  const mine = new Set(sorted.map((c) => c.activeRoomId));
  // 战役列表没回来前先不列，免得自己的房间闪一下又换成上面那条；读不到战役时照列，还有路进房间。
  // 打完再来一局时新旧房间同名并排，已经打完的排后面。
  const open = (campaignList.items || campaignList.error ? (rooms?.filter((r) => !mine.has(r.roomId)) ?? []) : []).sort((a, b) => Number(Boolean(a.finished)) - Number(Boolean(b.finished)));
  return (
    <div className="lobby">
      <header className="lobby-head">
        <h1>tactable</h1>
        <input
          className="nickname"
          placeholder="你的昵称"
          value={nickname}
          maxLength={16}
          onChange={(e) => {
            setNick(e.target.value);
            setNickname(e.target.value.trim());
          }}
        />
        <MuteButton />
      </header>
      {roomError && <p className="error">连不上服务器：{roomError}</p>}
      {failure && <p className="error">{failure}</p>}
      {campaignList.error && (
        <p className="error">
          读不到战役列表：{campaignList.error} <button className="ghost" onClick={campaignList.retry}>重试</button>
        </p>
      )}
      {/* 存档多时战役列表要读几秒，先占住“继续”的位置。 */}
      {!campaignList.items && !campaignList.error && !roomError && <div className="lobby-continue lc-loading">载入中…</div>}
      {hero && <Continue campaign={hero} packageName={packageName(hero.packageId)} choosing={choosing(hero)} />}
      {others.length > 0 && (
        <ul className="lobby-campaigns">
          {others.map((c) => (
            <li key={c.id}>
              <a href={`#/campaign/${encodeURIComponent(c.id)}`}>
                <strong>{c.name}</strong>
                {packages.length > 1 && <span className="muted">{packageName(c.packageId)}</span>}
                <CampaignState campaign={c} choosing={choosing(c)} />
              </a>
            </li>
          ))}
        </ul>
      )}
      {open.length > 0 && (
        <ul className="rooms">
          {open.map((r) => (
            <li key={r.roomId}>
              <button className={r.finished ? "room finished" : "room"} onClick={() => onEnter(r.roomId)}>
                <strong>{r.name}</strong>
                <span className="muted">{r.finished ? "已打完" : modeText[r.mode]}</span>
                <span className="seats">
                  {(["p1", "p2"] as const).map((s) => (
                    <span key={s} className={`seat ${s} ${r.seats[s].connected ? "on" : ""}`}>
                      {r.seats[s].nickname ?? r.seats[s].label}
                    </span>
                  ))}
                </span>
              </button>
            </li>
          ))}
        </ul>
      )}
      {/* 换了浏览器、换了地址，上面是空的，这一行就在最前面。 */}
      <CodeEntry action="坐回原来的席位" onSeated={goSeat} />
      {/* 新开一局接在“继续”下面，不用再点开；上面什么都没有时不写标题。不等战役列表回来就摆。 */}
      {packages.length > 0 && (
        <section className="lobby-new">
          {!(campaignList.items?.length === 0 && open.length === 0) && <h2>新对局</h2>}
          <NewCampaign packages={packages} start={start} onFailure={setFailure} />
          <CreateRoom packages={packages} start={start} onCreated={onEnter} />
        </section>
      )}
      {/* 内容包是做内容的人用的，收在最下面。 */}
      <footer className="lobby-foot">
        <button className="ghost" aria-expanded={contentOpen} onClick={() => setContentOpen((v) => !v)}>
          内容包
        </button>
        {packageList.error && (
          <p className="error">
            读不到内容包列表：{packageList.error} <button className="ghost" onClick={packageList.retry}>重试</button>
          </p>
        )}
        {contentOpen && (
          <>
            <ul className="packages">
              {packages.map((p) => (
                <li key={p.id}>
                  <a href={`#/content/${encodeURIComponent(p.id)}`}>
                    <strong title={origName(p)}>{zhName(p)}</strong>
                    <span className="muted">v{p.version}</span>
                  </a>
                </li>
              ))}
            </ul>
            <PackageImport packages={packages} onDone={packageList.retry}>
              <button className="ghost" onClick={() => void newPackage(packages).then((id) => (location.hash = `#/content/${encodeURIComponent(id)}`), (e) => setFailure(`新建失败：${e.message}`))}>
                + 新建内容包
              </button>
            </PackageImport>
          </>
        )}
      </footer>
    </div>
  );
}

type ImportLine = { file: string; id?: string; error?: string };

/**
 * 整包导入（审计第 25 条）：一次可以选几个 ZIP，逐个上传，每个文件一行结果，失败的写后端给的原因。
 * 后端按包编号整体替换同编号的内容包，所以先看一眼 ZIP 里是哪个包，会替换已有的就先问一句。
 */
function PackageImport({ packages, onDone, children }: { packages: PackageSummary[]; onDone: () => void; children: ReactNode }) {
  const input = useRef<HTMLInputElement>(null);
  const [busy, setBusy] = useState(false);
  const [lines, setLines] = useState<ImportLine[]>([]);
  const run = async (files: File[]) => {
    const peeks = await Promise.all(files.map(peekPackage));
    const replaced = packages.filter((p) => peeks.some((x) => x.id === p.id)).map((p) => `「${zhName(p)}」`);
    if (replaced.length && !confirm(`会整体替换已有的内容包${replaced.join("")}，继续吗？`)) return;
    setBusy(true);
    const done: ImportLine[] = [];
    for (const [i, file] of files.entries()) {
      try {
        // 这两种后端报的是框架的英文原话，这里先拦下写成中文。
        if (!peeks[i].zip) throw new Error("不是 ZIP 文件");
        if (file.size > MAX_ZIP) throw new Error("超过 24 MiB");
        done.push({ file: file.name, id: (await api.importPackage(file)).id });
      } catch (e) {
        done.push({ file: file.name, error: e instanceof Error ? e.message : String(e) });
      }
      setLines([...done]);
    }
    console.info("[导入] 整包导入", done.map((l) => `${l.file}：${l.id ?? l.error}`).join("；"));
    setBusy(false);
    onDone();
  };
  const name = (id: string) => {
    const p = packages.find((x) => x.id === id);
    return p ? zhName(p) : id;
  };
  return (
    <>
      <div className="pack-btns">
        {children}
        <button className="ghost" disabled={busy} onClick={() => input.current?.click()}>
          {busy ? "导入中…" : "导入 ZIP"}
        </button>
        <input
          ref={input}
          type="file"
          accept=".zip,application/zip"
          multiple
          hidden
          onChange={(e) => {
            const files = [...(e.target.files ?? [])];
            e.target.value = "";
            if (files.length) void run(files);
          }}
        />
      </div>
      {lines.length > 0 && (
        <ul className="import-log">
          {lines.map((l, i) => (
            <li key={i} className={l.error ? "bad" : undefined}>
              <span>{l.file}</span>
              {l.id ? <a href={`#/content/${encodeURIComponent(l.id)}`}>{name(l.id)}</a> : <span>{l.error}</span>}
            </li>
          ))}
        </ul>
      )}
    </>
  );
}

/**
 * 存档行的状态：任务进行中（房间在等本人选择时写“回房选择”，#672）；整备中轮到本人写“去整备”、轮到对方写“等对方整备”（#665）；
 * 其余写上次时间。只换这一处文字，入口还是整行链接。
 */
function CampaignState({ campaign: c, choosing }: { campaign: CampaignSummary; choosing: boolean }) {
  if (c.activeRoomId) return <span className="lc-live">{choosing ? "回房选择" : "任务进行中"}</span>;
  if (c.preparationTurn === "you") return <span className="lc-live">去整备</span>;
  if (c.preparationTurn === "opponent") return <span className="muted">等对方整备</span>;
  return <span className="muted">{when(c.updatedAt)}</span>;
}

/**
 * 顶部这场不在下面的列表里，点战役名总能回存档。“继续”在任务进行中仍直接进房间，房间在等本人选择时写“回房选择”（#672）；
 * 轮到本人整备时按钮写“去整备”，还是进存档页。
 * 按书走的战役再读一次内容包，写明打到哪一关、铺上那一关的地图；没读到就只有名字和状态，不耽误点继续。
 */
function Continue({ campaign: c, packageName, choosing }: { campaign: CampaignSummary; packageName: string; choosing: boolean }) {
  const campaignHref = `#/campaign/${encodeURIComponent(c.id)}`;
  const href = c.activeRoomId ? `#/room/${encodeURIComponent(c.activeRoomId)}` : campaignHref;
  const preparing = !c.activeRoomId && c.preparationTurn === "you";
  const at = useStoryAt(c);
  return (
    <section className="lobby-continue">
      {at?.map && <MapCover className="lc-cover" map={at.map} w={14} h={3} />}
      <div className="lc-text">
        <h2>
          <a href={campaignHref}>{c.name}</a>
        </h2>
        <p>
          {!at ? <span>{packageName}</span> : bookName(at.book) !== c.name && <span>{bookName(at.book)}</span>}
          {at?.scenario && <span>{zhName(at.scenario)}</span>}
          {c.activeRoomId ? (
            <span className="lc-live">任务进行中</span>
          ) : c.preparationTurn === "opponent" ? (
            <span>等对方整备</span>
          ) : (
            <span>{when(c.updatedAt)}</span>
          )}
        </p>
      </div>
      <a className="button primary lc-go" href={href}>
        {choosing ? "回房选择" : preparing ? "去整备" : "继续"}
      </a>
    </section>
  );
}

/** 按书走的战役打到哪一关，列表里直接带着。自由战役和内容包没读到时是空的。 */
function useStoryAt(c: CampaignSummary) {
  const [pkg, setPkg] = useState<ContentPackage | null>(null);
  useEffect(() => {
    let live = true;
    setPkg(null);
    api.package(c.packageId).then((p) => live && setPkg(p), () => {});
    return () => {
      live = false;
    };
  }, [c.packageId]);
  const book = pkg?.storybooks?.find((b) => b.id === c.storybookId);
  if (!pkg || !book) return null;
  const mission = book.missions.find((m) => m.id === c.missionId);
  return { book, scenario: pkg.scenarios.find((s) => s.id === mission?.scenarioId), map: missionMap(book, pkg, mission?.id) };
}

/** “12 月 9 日 18:57”这样的上次时间；今天的只写时间。 */
function when(iso: string): string {
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return "";
  const hm = `${d.getHours()}:${String(d.getMinutes()).padStart(2, "0")}`;
  return d.toDateString() === new Date().toDateString() ? `今天 ${hm}` : `${d.getMonth() + 1} 月 ${d.getDate()} 日 ${hm}`;
}

type StoryChoice = { book: Storybook; seat: Seat; heroes: CampaignHero[] };

/** 建战役，建好直接进战役页。没给名字时，按书建的用书名，不按书的叫“新战役”。 */
function createCampaign(packageId: string, story?: StoryChoice, name?: string) {
  const title = name?.trim() || (story ? story.book.nameZh?.trim() || story.book.name : "新战役");
  const extra = story ? { storybookId: story.book.id, seat: story.seat, heroes: story.heroes } : {};
  return api.createCampaign({ name: title, packageId, sides: emptySides(), ...extra }).then((c) => {
    location.hash = `#/campaign/${encodeURIComponent(c.id)}`;
  });
}

/**
 * 选书、再选扮演哪一方和带哪些英雄的浮层。
 * 给了 initial 就直接进那本书的设置，“换一本”回到 books 列的书架。
 */
function StoryVeil(props: { pkg: ContentPackage; books: Storybook[]; initial?: Storybook; busy: boolean; onClose: () => void; onCreate: (story: StoryChoice) => void; onFree?: () => void }) {
  const { pkg, books, initial, busy, onClose, onCreate, onFree } = props;
  const [book, setBook] = useState<Storybook | null>(initial ?? null);
  const box = useRef<HTMLDivElement>(null);
  useEsc(() => !busy && onClose());
  // 浮层只拦了鼠标：以前按 Tab 会走到背后大厅的“不按故事书，自由开任务”，再按回车就误建一个自由战役（审计 TAU-008）。
  // 浮层挂到 body 上，打开期间把整个页面（#root）设成 inert，Tab 只在浮层里转；关掉后焦点回到打开它的那本书。
  useEffect(() => {
    const root = document.getElementById("root");
    const opener = document.activeElement instanceof HTMLElement ? document.activeElement : null;
    root?.setAttribute("inert", "");
    return () => {
      root?.removeAttribute("inert");
      opener?.focus();
    };
  }, []);
  // 打开时和换书（选书 ↔ 选人）后，焦点放进浮层里的第一个按钮。
  useEffect(() => {
    box.current?.querySelector<HTMLElement>("button:not([disabled]), input, select, textarea, [href]")?.focus();
  }, [book]);
  return toBody(
    <div className="story-veil book-veil" onClick={() => !busy && onClose()}>
      <div ref={box} onClick={(e) => e.stopPropagation()}>
        {book ? (
          <BookSetup book={book} pkg={pkg} busy={busy} onBack={() => setBook(null)} onCreate={(seat, heroes) => onCreate({ book, seat, heroes })} />
        ) : (
          <BookPicker books={books} pkg={pkg} busy={busy} onPick={(id) => setBook(books.find((b) => b.id === id) ?? null)} onFree={onFree} />
        )}
      </div>
    </div>
  );
}

/**
 * 书架和遭遇战各自选的内容包，都要读整包。自己在下拉里选过的优先，记在这个浏览器里，两个下拉分开记；没选过跟着 start，它没定下来前先空着。
 * 换包时马上撤掉旧内容，迟到的结果和报错都不再接收。
 */
function useLobbyPackage(kind: Mode, packages: PackageSummary[], start: string | null) {
  const key = `lobby-package:${kind}`;
  const [picked, setPicked] = useState(() => localStorage.getItem(key));
  // 选过的包可能已经不在了。
  const packageId = packages.some((p) => p.id === picked) ? picked : start;
  const [read, setRead] = useState<{ id: string; pkg?: ContentPackage; error?: string } | null>(null);
  const select = (id: string) => {
    localStorage.setItem(key, id);
    setPicked(id);
  };
  useEffect(() => {
    if (!packageId) return;
    let live = true;
    api.package(packageId).then(
      (pkg) => live && setRead({ id: packageId, pkg }),
      (e) => live && setRead({ id: packageId, error: e.message }),
    );
    return () => {
      live = false;
    };
  }, [packageId]);
  const now = read?.id === packageId ? read : null;
  return { packageId, pkg: now?.pkg ?? null, error: now?.error ?? null, select };
}

/** 选内容包的下拉；默认的还没定下来时先空着。 */
function PackageSelect(props: { packages: PackageSummary[]; packageId: string | null; busy: boolean; onSelect: (id: string) => void }) {
  if (props.packages.length < 2) return null;
  return (
    <select value={props.packageId ?? ""} disabled={props.busy} onChange={(e) => props.onSelect(e.target.value)}>
      {!props.packageId && <option value="" hidden />}
      {props.packages.map((p) => (
        <option key={p.id} value={p.id} title={origName(p)}>
          {zhName(p)}
        </option>
      ))}
    </select>
  );
}

/**
 * 新战役先用默认名字建出来，进战役页再改名、填资料。内容包多于一个时先选。
 * 内容包里有故事书时先选一本（也可以不按故事书），再选自己扮演哪一方、带哪些英雄；战役名默认用书名。
 */
function NewCampaign({ packages, start, onFailure }: { packages: PackageSummary[]; start: string | null; onFailure: (text: string) => void }) {
  const { packageId, pkg, error, select } = useLobbyPackage("campaign", packages, start);
  const [busy, setBusy] = useState(false);
  const [book, setBook] = useState<Storybook | null>(null);
  const create = (story?: StoryChoice) => {
    if (!packageId) return;
    setBusy(true);
    createCampaign(packageId, story).catch((e) => {
      setBusy(false);
      onFailure(`新建失败：${e.message}`);
    });
  };
  const books = pkg?.storybooks ?? [];
  return (
    <div className="new-campaign">
      <PackageSelect packages={packages} packageId={packageId} busy={busy} onSelect={select} />
      {error && <p className="error">读不到内容包：{error}</p>}
      {books.length > 0 ? (
        <BookPicker books={books} pkg={pkg} busy={busy} onPick={(id) => setBook(books.find((b) => b.id === id) ?? null)} onFree={() => create()} />
      ) : pkg ? (
        <button className="primary" disabled={busy} onClick={() => create()}>
          建战役
        </button>
      ) : (
        !error && <p className="muted">载入中…</p>
      )}
      {/* 换了内容包，上一个包的书就不再开着。 */}
      {book && pkg && books.includes(book) && <StoryVeil pkg={pkg} books={books} initial={book} busy={busy} onClose={() => setBook(null)} onCreate={create} />}
    </div>
  );
}

/** 新内容包先存一份空壳（上传图片要求内容包已存在），骰子和状态从第一个内容包抄一份当起点。 */
async function newPackage(packages: PackageSummary[]) {
  const base = packages[0] ? await api.package(packages[0].id) : null;
  const id = `pkg-${Date.now().toString(36)}`;
  const pkg: ContentPackage = {
    id,
    name: "我的内容包",
    version: 1,
    settings: base?.settings,
    dice: base?.dice ?? [],
    conditions: base?.conditions ?? [],
    units: [],
    cards: [],
    tokens: [],
    tiles: [],
    maps: [],
    scenarios: [],
  };
  await api.savePackage(pkg);
  return id;
}

/**
 * 按模式列场景。故事书里用到的场景是战役任务：遭遇战不列它们，战役把它们排在前面。
 * 没编进书的也可能是战役任务（人物包的单页任务）：只给英雄方画了入口区、没有指挥官部署区的，遭遇战也不列。
 * 公开的内容包不带剧本（script），前端只能按区域认。
 * 遭遇战筛完一个不剩（包里只有战役任务）时列全部，不挡着开房。
 */
function scenariosFor(pkg: ContentPackage, mode: Mode): ScenarioDef[] {
  const inBooks = new Set((pkg.storybooks ?? []).flatMap((b) => b.missions.map((m) => m.scenarioId)));
  if (mode === "campaign") return [...pkg.scenarios].sort((a, b) => Number(inBooks.has(b.id)) - Number(inBooks.has(a.id)));
  const heroEntry = (s: ScenarioDef) => (s.zones ?? []).some((z) => z.seat === "p2") && !(s.zones ?? []).some((z) => z.seat === "p1");
  const free = pkg.scenarios.filter((s) => !inBooks.has(s.id) && !heroEntry(s));
  return free.length ? free : pkg.scenarios;
}

function CreateRoom({ packages, start, onCreated }: { packages: PackageSummary[]; start: string | null; onCreated: (roomId: string) => void }) {
  const [name, setName] = useState("");
  // 战役统一从旁边的“建战役”进书架，这里只开遭遇战。
  const mode: Mode = "skirmish";
  const { packageId, pkg, error, select } = useLobbyPackage("skirmish", packages, start);
  const [picked, setPicked] = useState("");
  // 自由桌面：不走组军确认和部署流程，双方自己摆棋子。
  const [free, setFree] = useState(false);
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<string | null>(null);

  // 默认场景只从当前包取。换包时清掉手选项，加载期间就没有能开局的场景。
  const list = pkg ? scenariosFor(pkg, mode) : [];
  // 先摆一张有板块图的，个别场景的地图还没有图，不拿灰格子当门面。
  const mapOf = (s?: ScenarioDef) => pkg?.maps.find((m) => m.id === s?.mapId);
  const scenario = list.find((s) => s.id === picked) ?? list.find((s) => mapOf(s)?.images?.length) ?? list[0];
  const map = mapOf(scenario);

  const create = async () => {
    if (!packageId || !scenario) return;
    setBusy(true);
    try {
      const r = await api.createRoom({ name: name.trim() || "新对局", mode, packageId, scenarioId: scenario.id, ...(free ? { freeSetup: true } : {}) });
      onCreated(r.roomId);
    } catch (e) {
      setFailure(e instanceof Error ? e.message : String(e));
      setBusy(false);
    }
  };

  return (
    <section className="create">
      <div className="create-preview">{map && <MapThumb map={map} />}</div>
      <input placeholder="对局名称" value={name} maxLength={24} onChange={(e) => setName(e.target.value)} />
      <PackageSelect
        packages={packages}
        packageId={packageId}
        busy={busy}
        onSelect={(id) => {
          setPicked("");
          setFailure(null);
          select(id);
        }}
      />
      {pkg && (
        <select value={scenario?.id ?? ""} onChange={(e) => setPicked(e.target.value)}>
          {list.map((s) => (
            <option key={s.id} value={s.id} title={origName(s)}>
              {zhName(s)}
            </option>
          ))}
        </select>
      )}
      {scenario && standardOpening(scenario) && (
        <div className="segmented">
          <button className={free ? "" : "on"} aria-pressed={!free} onClick={() => setFree(false)}>
            标准开场
          </button>
          <button className={free ? "on" : ""} aria-pressed={free} title="不走部署流程，双方自己摆棋子" onClick={() => setFree(true)}>
            自由桌面
          </button>
        </div>
      )}
      {error && <p className="error">读不到内容包：{error}</p>}
      {failure && <p className="error">{failure}</p>}
      <button disabled={busy || !scenario} onClick={() => void create()}>
        开遭遇战
      </button>
    </section>
  );
}
