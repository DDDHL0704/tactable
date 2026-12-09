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
  const [creating, setCreating] = useState(false);
  const [contentOpen, setContentOpen] = useState(false);

  const reload = () => {
    api.rooms().then(setRooms, (e) => setFailure(`连不上服务器：${e.message}`));
    api.packages().then(setPackages, () => undefined);
    api.campaigns().then(setCampaigns, () => undefined);
  };
  useEffect(reload, []);

  // 最显眼的是“继续”：正在打任务的战役优先，其次最近动过的。别的战役和房间排在下面。
  const sorted = [...campaigns].sort((a, b) => Number(Boolean(b.activeRoomId)) - Number(Boolean(a.activeRoomId)) || b.updatedAt.localeCompare(a.updatedAt));
  const hero = sorted[0];
  const others = sorted.slice(1);
  const empty = rooms !== null && rooms.length === 0 && campaigns.length === 0;
  const showNew = creating || empty;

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
        {packages.length > 0 && !empty && (
          <button className={showNew ? "on" : ""} aria-expanded={showNew} onClick={() => setCreating((v) => !v)}>
            新对局
          </button>
        )}
      </header>
      {failure && <p className="error">{failure}</p>}
      {showNew && packages.length > 0 && (
        <section className="lobby-new">
          <NewCampaign packages={packages} preferred={hero?.packageId} onFailure={setFailure} />
          <CreateRoom packages={packages} onCreated={onEnter} />
        </section>
      )}
      {hero && <Continue campaign={hero} packageName={packageName(hero.packageId)} />}
      {others.length > 0 && (
        <ul className="lobby-campaigns">
          {others.map((c) => (
            <li key={c.id}>
              <a href={`#/campaign/${encodeURIComponent(c.id)}`}>
                <strong>{c.name}</strong>
                <span className="muted">{packageName(c.packageId)}</span>
                {c.activeRoomId ? <span className="lc-live">任务进行中</span> : <span className="muted">{when(c.updatedAt)}</span>}
              </a>
            </li>
          ))}
        </ul>
      )}
      {rooms && rooms.length > 0 && (
        <ul className="rooms">
          {rooms.map((r) => (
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
      )}
      {/* 内容包是做内容的人用的，收在最下面。 */}
      <footer className="lobby-foot">
        <button className="ghost" aria-expanded={contentOpen} onClick={() => setContentOpen((v) => !v)}>
          内容包
        </button>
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
            <button className="ghost" onClick={() => void newPackage(packages).then((id) => (location.hash = `#/content/${encodeURIComponent(id)}`), (e) => setFailure(`新建失败：${e.message}`))}>
              + 新建内容包
            </button>
          </>
        )}
      </footer>
    </div>
  );
}

/** 最近的一场战役：大字战役名、内容包和状态，一个“继续”。正在打任务就直接进房间。 */
function Continue({ campaign: c, packageName }: { campaign: CampaignSummary; packageName: string }) {
  const href = c.activeRoomId ? `#/room/${encodeURIComponent(c.activeRoomId)}` : `#/campaign/${encodeURIComponent(c.id)}`;
  return (
    <section className="lobby-continue">
      <div className="lc-text">
        <h2>{c.name}</h2>
        <p>
          <span>{packageName}</span>
          {c.activeRoomId ? <span className="lc-live">任务进行中</span> : <span>{when(c.updatedAt)}</span>}
        </p>
      </div>
      <a className="button primary lc-go" href={href}>
        继续
      </a>
    </section>
  );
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
function NewCampaign({ packages, preferred, onFailure }: { packages: PackageSummary[]; preferred?: string; onFailure: (text: string) => void }) {
  // 默认选最近那场战役用的内容包（多半就是要接着开新战役的那一个）。
  const [packageId, setPackageId] = useState(() => packages.find((p) => p.id === preferred)?.id ?? packages[0].id);
  const [busy, setBusy] = useState(false);
  const [pkg, setPkg] = useState<ContentPackage | null>(null);
  const [book, setBook] = useState<Storybook | null>(null);
  // 列表里的内容包摘要不带故事书：选中哪个就读哪个整包，书架直接摆在这里。
  useEffect(() => {
    setPkg(null);
    api.package(packageId).then(setPkg, (e) => onFailure(`读不到内容包：${e.message}`));
    // onFailure 每次渲染都是新函数，只按内容包重读。
  }, [packageId]);
  const create = (story?: StoryChoice) => {
    setBusy(true);
    createCampaign(packageId, story).catch((e) => {
      setBusy(false);
      onFailure(`新建失败：${e.message}`);
    });
  };
  const books = pkg?.storybooks ?? [];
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
      {books.length > 0 ? (
        <BookPicker books={books} busy={busy} onPick={(id) => setBook(books.find((b) => b.id === id) ?? null)} onFree={() => create()} />
      ) : (
        <button className="primary" disabled={busy || !pkg} onClick={() => create()}>
          建战役
        </button>
      )}
      {book && pkg && <StoryVeil pkg={pkg} books={books} initial={book} busy={busy} onClose={() => setBook(null)} onCreate={create} />}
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
  // 战役统一从旁边的“建战役”进书架，这里只开遭遇战。
  const mode: Mode = "skirmish";
  const [packageId, setPackageId] = useState(packages[0].id);
  const [pkg, setPkg] = useState<ContentPackage | null>(null);
  const [scenarioId, setScenarioId] = useState("");
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<string | null>(null);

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

  const scenario = pkg?.scenarios.find((s) => s.id === scenarioId);
  const map = pkg?.maps.find((m) => m.id === scenario?.mapId);
  return (
    <section className="create">
      <div className="create-preview">{map && <MapThumb map={map} />}</div>
      <input placeholder="对局名称" value={name} maxLength={24} onChange={(e) => setName(e.target.value)} />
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
      {failure && <p className="error">{failure}</p>}
      <button disabled={busy || !scenarioId} onClick={() => void create()}>
        开遭遇战
      </button>
    </section>
  );
}
