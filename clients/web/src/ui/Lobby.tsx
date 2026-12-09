import { useEffect, useState } from "react";
import { api } from "../api/rest";
import type { CampaignSummary, ContentPackage, Mode, PackageSummary, RoomSummary, ScenarioDef, Seat } from "../api/types";
import { emptySides } from "../campaign/SideEditor";
import { BookPicker, BookSetup } from "../campaign/StoryCampaign";
import type { CampaignHero, Storybook } from "../campaign/story";
import { getIdentity, setNickname } from "../identity";
import { origName, zhName } from "../table/labels";
import { MapThumb } from "../table/MapThumb";

const modeText: Record<Mode, string> = { skirmish: "遭遇战", campaign: "战役" };

export function Lobby({ onEnter }: { onEnter: (roomId: string) => void }) {
  const [nickname, setNick] = useState(getIdentity().nickname);
  const [rooms, setRooms] = useState<RoomSummary[] | null>(null);
  const [packages, setPackages] = useState<PackageSummary[]>([]);
  const packageName = (id: string) => {
    const p = packages.find((x) => x.id === id);
    return p ? zhName(p) : id;
  };
  const [campaigns, setCampaigns] = useState<CampaignSummary[]>([]);
  const [failure, setFailure] = useState<string | null>(null);

  const reload = () => {
    api.rooms().then(setRooms, (e) => setFailure(`连不上服务器：${e.message}`));
    api.packages().then(setPackages, () => undefined);
    api.campaigns().then(setCampaigns, () => undefined);
  };
  useEffect(reload, []);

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
      </header>
      {failure && <p className="error">{failure}</p>}
      <div className="lobby-grid">
        <div className="lobby-main">
          <section>
            <h2>房间</h2>
            {rooms?.length === 0 && <p className="muted">还没有房间，从右边开一局。</p>}
            <ul className="rooms">
              {rooms?.map((r) => (
                <li key={r.roomId}>
                  <button className="room" onClick={() => onEnter(r.roomId)}>
                    <strong>{r.name}</strong>
                    <span className="muted">{modeText[r.mode]}</span>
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
          </section>
          {packages.length > 0 && (
            <section>
              <h2>战役</h2>
              <ul className="packages">
                {campaigns.map((c) => (
                  <li key={c.id}>
                    <a href={`#/campaign/${encodeURIComponent(c.id)}`}>
                      <strong>{c.name}</strong>
                      {c.activeRoomId && <span className="cp-live" title="任务进行中" />}
                      <span className="muted">{packageName(c.packageId)}</span>
                    </a>
                  </li>
                ))}
              </ul>
              <NewCampaign packages={packages} onFailure={setFailure} />
            </section>
          )}
          <section>
            <h2>内容包</h2>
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
            <button className="ghost" onClick={() => void newPackage(packages).then((id) => (location.hash = `#/content/${encodeURIComponent(id)}`), (e) => setFailure(`新建失败：${e.message}`))}>
              + 新建内容包
            </button>
          </section>
        </div>
        {packages.length > 0 && <CreateRoom packages={packages} onCreated={onEnter} />}
      </div>
    </div>
  );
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
  return (
    <div className="story-veil book-veil" onClick={() => !busy && onClose()}>
      <div onClick={(e) => e.stopPropagation()}>
        {book ? (
          <BookSetup book={book} units={pkg.units} busy={busy} onBack={() => setBook(null)} onCreate={(seat, heroes) => onCreate({ book, seat, heroes })} />
        ) : (
          <BookPicker books={books} busy={busy} onPick={(id) => setBook(books.find((b) => b.id === id) ?? null)} onFree={onFree} />
        )}
      </div>
    </div>
  );
}

/**
 * 新战役先用默认名字建出来，进战役页再改名、填资料。内容包多于一个时先选。
 * 内容包里有故事书时先选一本（也可以不按故事书），再选自己扮演哪一方、带哪些英雄；战役名默认用书名。
 */
function NewCampaign({ packages, onFailure }: { packages: PackageSummary[]; onFailure: (text: string) => void }) {
  const [packageId, setPackageId] = useState(packages[0].id);
  const [busy, setBusy] = useState(false);
  const [pkg, setPkg] = useState<ContentPackage | null>(null);
  const create = (story?: StoryChoice) => {
    setBusy(true);
    createCampaign(packageId, story).catch((e) => {
      setBusy(false);
      onFailure(`新建失败：${e.message}`);
    });
  };
  // 列表里的内容包摘要不带故事书，点“新建”时再读整包。
  const begin = () => {
    setBusy(true);
    api.package(packageId).then(
      (p) => {
        setBusy(false);
        if (p.storybooks?.length) setPkg(p);
        else create();
      },
      (e) => {
        setBusy(false);
        onFailure(`读不到内容包：${e.message}`);
      },
    );
  };
  return (
    <div className="new-campaign">
      {packages.length > 1 && (
        <select value={packageId} onChange={(e) => setPackageId(e.target.value)}>
          {packages.map((p) => (
            <option key={p.id} value={p.id} title={origName(p)}>
              {zhName(p)}
            </option>
          ))}
        </select>
      )}
      <button className="ghost" disabled={busy} onClick={begin}>
        + 新建战役
      </button>
      {pkg?.storybooks && <StoryVeil pkg={pkg} books={pkg.storybooks} busy={busy} onClose={() => setPkg(null)} onCreate={create} onFree={() => create()} />}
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

function CreateRoom({ packages, onCreated }: { packages: PackageSummary[]; onCreated: (roomId: string) => void }) {
  const [name, setName] = useState("");
  const [mode, setMode] = useState<Mode>("skirmish");
  const [packageId, setPackageId] = useState(packages[0].id);
  const [pkg, setPkg] = useState<ContentPackage | null>(null);
  const [scenarioId, setScenarioId] = useState("");
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<string | null>(null);
  const [veil, setVeil] = useState(false);

  useEffect(() => {
    api.package(packageId).then(setPkg, (e) => setFailure(e.message));
  }, [packageId]);
  // 换内容包或切模式都重选默认场景：取这个模式下排第一的。
  const list = pkg ? scenariosFor(pkg, mode) : [];
  const first = list[0]?.id ?? "";
  useEffect(() => setScenarioId(first), [first, mode, pkg]);

  const create = async () => {
    setBusy(true);
    try {
      const r = await api.createRoom({ name: name.trim() || "新对局", mode, packageId, scenarioId });
      onCreated(r.roomId);
    } catch (e) {
      setFailure(e instanceof Error ? e.message : String(e));
      setBusy(false);
    }
  };

  // 故事书里的任务要从战役开：直接开房只有一张空地图，没有简报、自动部署和剧情。
  // 同一个任务可能在几本书里（扩展书会复用基础书的支线）：书架只列这几本，只有一本就直接进它的设置。
  const books = mode === "campaign" ? (pkg?.storybooks ?? []).filter((b) => b.missions.some((m) => m.scenarioId === scenarioId)) : [];
  const story = books.length > 0;
  const startCampaign = (choice: StoryChoice) => {
    setBusy(true);
    createCampaign(packageId, choice, name).catch((e) => {
      setBusy(false);
      setFailure(`新建失败：${e.message}`);
    });
  };

  const scenario = pkg?.scenarios.find((s) => s.id === scenarioId);
  const map = pkg?.maps.find((m) => m.id === scenario?.mapId);
  return (
    <section className="create">
      <div className="create-preview">{map && <MapThumb map={map} />}</div>
      <h2>新对局</h2>
      <input placeholder="对局名称" value={name} maxLength={24} onChange={(e) => setName(e.target.value)} />
      <div className="segmented">
        {(Object.keys(modeText) as Mode[]).map((m) => (
          <button key={m} className={mode === m ? "on" : ""} onClick={() => setMode(m)}>
            {modeText[m]}
          </button>
        ))}
      </div>
      {packages.length > 1 && (
        <select value={packageId} onChange={(e) => setPackageId(e.target.value)}>
          {packages.map((p) => (
            <option key={p.id} value={p.id} title={origName(p)}>
              {zhName(p)}
            </option>
          ))}
        </select>
      )}
      {pkg && (
        <select value={scenarioId} onChange={(e) => setScenarioId(e.target.value)}>
          {list.map((s) => (
            <option key={s.id} value={s.id} title={origName(s)}>
              {zhName(s)}
            </option>
          ))}
        </select>
      )}
      {story && <p className="muted">战役任务从战役开始</p>}
      {failure && <p className="error">{failure}</p>}
      <button className="primary" disabled={busy || !scenarioId} onClick={() => (story ? setVeil(true) : void create())}>
        {story ? "新建战役" : "开房间"}
      </button>
      {veil && story && pkg && <StoryVeil pkg={pkg} books={books} initial={books.length === 1 ? books[0] : undefined} busy={busy} onClose={() => setVeil(false)} onCreate={startCampaign} />}
    </section>
  );
}
