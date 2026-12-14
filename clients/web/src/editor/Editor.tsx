import { useEffect, useMemo, useRef, useState, type ReactNode } from "react";
import { api, ApiError, assetUrl } from "../api/rest";
import { MAX_ZIP, peekPackage } from "../api/zip";
import type { CardDef, ConditionDef, ContentPackage, DieDef, DieFace, MapDef, ScenarioDef, Seat, TileDef, TokenDef, UnitDef } from "../api/types";
import { IconHeart, IconMelee, IconRanged, IconShield, IconSpeed } from "../ui/icons";
import { origName, zhName } from "../table/labels";
import { DicePicker, ImageBox, ModelBox, Num, Row, Seg, ZhInput } from "./fields";
import { baseName, filesFromDrop, filesFromInput, imageSize, newId } from "./importFiles";
import { mayLeave, setLeaveGuard } from "../ui/leaveGuard";
import { MapEditor } from "./MapEditor";
import { ScenarioEditor } from "./ScenarioEditor";
import "./editor.css";

type Tab = "units" | "cards" | "tokens" | "tiles" | "maps" | "scenarios" | "dice" | "conditions";
const tabs: [Tab, string][] = [
  ["units", "单位"],
  ["cards", "卡牌"],
  ["tokens", "标记物"],
  ["tiles", "板块"],
  ["maps", "地图"],
  ["scenarios", "场景"],
  ["dice", "骰子"],
  ["conditions", "状态"],
];

type Lists = Pick<ContentPackage, "units" | "cards" | "tokens" | "maps" | "scenarios" | "dice" | "conditions"> & { tiles: TileDef[] };
type ListKey = keyof Lists;

/** 后端可能不返回可选字段，统一补成空列表，编辑时不用处处判空。 */
function normalize(p: ContentPackage): ContentPackage & { tiles: TileDef[] } {
  return { ...p, tiles: p.tiles ?? [], maps: p.maps.map((m) => ({ ...m, images: m.images ?? [] })) };
}

/** 判断有没有改动时不看版本号，存盘会把它加一。 */
const snapshot = (p: ContentPackage) => JSON.stringify({ ...p, version: 0 });

const seatName: Record<Seat, string> = { p1: "红方", p2: "蓝方" };

/** 编辑器底部的提示条；lines 是逐条列出的失败文件和原因，action 是条上的一个按钮（比如重新加载）。 */
type Notice = { text: string; bad?: boolean; lines?: string[]; action?: { label: string; run: () => void } };

/** 别处（另一个标签页、ZIP 导入）先存了：草稿留着，提示重新加载后核对（#662）。 */
const STALE_TEXT = "内容包已被别处更新，重新加载后核对";

export function Editor({ packageId }: { packageId: string }) {
  const [pkg, setPkg] = useState<(ContentPackage & { tiles: TileDef[] }) | null>(null);
  const [saved, setSaved] = useState("");
  const [tab, setTab] = useState<Tab>("units");
  const [selected, setSelected] = useState<Partial<Record<Tab, string>>>({});
  const [progress, setProgress] = useState<{ done: number; total: number } | null>(null);
  const [notice, setNotice] = useState<Notice | null>(null);
  const zipInput = useRef<HTMLInputElement>(null);
  const [saving, setSaving] = useState(false);
  /**
   * 编辑基线（#662）：草稿是从哪个修订改起的，存盘时带给后端核对。只在读包、ZIP 导入后重读和自己保存成功时更新；
   * 保存后回读发现已经是别人的修订，不跟过去，剩下的草稿下次保存会撞 409，由人重新加载核对。
   */
  const revision = useRef<string | null>(null);

  /** 读包并换掉草稿：进编辑器、ZIP 导入后、撞 409 后重新加载都走这里。 */
  const load = async (id: string) => {
    const { pkg: p, revision: r } = await api.packageForEdit(id);
    const n = normalize(p);
    revision.current = r;
    setPkg(n);
    setSaved(snapshot(n));
  };

  useEffect(() => {
    load(packageId).catch((e) => setNotice({ text: `读不到内容包：${e.message}`, bad: true }));
  }, [packageId]);

  const dirty = useMemo(() => (pkg ? snapshot(pkg) !== saved : false), [pkg, saved]);

  // 有没存的改动时离开先问一句：关页、刷新走 beforeunload；左上角返回、浏览器后退和前进走站内的离开确认。
  useEffect(() => {
    if (!dirty) return;
    const warn = (e: BeforeUnloadEvent) => e.preventDefault();
    window.addEventListener("beforeunload", warn);
    setLeaveGuard(() => confirm("还有没保存的改动，确定离开？"));
    return () => {
      window.removeEventListener("beforeunload", warn);
      setLeaveGuard(null);
    };
  }, [dirty]);

  if (!pkg) return <div className="center-note">{notice ? <span className="error">{notice.text}</span> : "加载中…"}</div>;

  const setList = <K extends ListKey>(key: K, fn: (items: Lists[K]) => Lists[K]) =>
    setPkg((p) => (p ? { ...p, [key]: fn((p as unknown as Lists)[key]) } : p));
  const patch = <K extends ListKey>(key: K, id: string, change: Partial<Lists[K][number]>) =>
    setList(key, (items) => items.map((it) => (it.id === id ? { ...it, ...change } : it)) as Lists[K]);
  const select = (t: Tab, id: string | undefined) => setSelected((s) => ({ ...s, [t]: id }));

  const upload = async (file: File) => (await api.uploadAsset(pkg.id, file)).assetId;
  /** 上传 .glb；后端拒收（格式不对、太大）时提示原因，返回 null。 */
  const uploadModel = async (file: File) => {
    try {
      return await upload(file);
    } catch (e) {
      setNotice({ text: `模型上传失败：${e instanceof Error ? e.message : String(e)}`, bad: true });
      return null;
    }
  };

  /** 逐张上传，全部传完再一次性加进列表；失败的跳过，逐个列出文件名和原因（审计第 25 条）。 */
  async function runImport<K extends ListKey>(key: K, tabKey: Tab, files: File[], make: (file: File, assetId: string) => Promise<Lists[K][number]> | Lists[K][number]) {
    if (files.length === 0) {
      setNotice({ text: "没有找到图片（支持 PNG、JPEG、GIF、WebP）", bad: true });
      return;
    }
    setProgress({ done: 0, total: files.length });
    const made: Lists[K][number][] = [];
    const failed: string[] = [];
    for (const [i, file] of files.entries()) {
      try {
        made.push(await make(file, await upload(file)));
      } catch (e) {
        failed.push(`${file.name}：${e instanceof Error ? e.message : String(e)}`);
      }
      setProgress({ done: i + 1, total: files.length });
    }
    setProgress(null);
    setList(key, (items) => [...items, ...made] as Lists[K]);
    if (made[0]) select(tabKey, made[0].id);
    setNotice(failed.length ? { text: `导入 ${made.length} 张，${failed.length} 张失败`, bad: true, lines: failed } : { text: `导入 ${made.length} 张` });
  }

  /**
   * 用 ZIP 更新这个内容包（审计第 25 条）：后端按 ZIP 里的包编号整体替换。
   * 先看一眼 ZIP 里是不是这个包，别的包到大厅导入，免得在这里顺手替换掉别的包；没存的改动会被盖掉，先问一句。
   */
  const importZip = async (file: File) => {
    const inside = await peekPackage(file);
    if (!inside.zip) {
      setNotice({ text: `${file.name}：不是 ZIP 文件`, bad: true });
      return;
    }
    if (inside.id && inside.id !== pkg.id) {
      setNotice({ text: `这个 ZIP 是另一个内容包「${inside.nameZh || inside.name || inside.id}」，到大厅的内容包里导入`, bad: true });
      return;
    }
    if (dirty && !confirm("没保存的改动会被 ZIP 里的内容盖掉，继续吗？")) return;
    if (file.size > MAX_ZIP) {
      setNotice({ text: `${file.name}：超过 24 MiB`, bad: true });
      return;
    }
    setSaving(true);
    setNotice(null);
    try {
      const { id } = await api.importPackage(file);
      // 读不出包编号的 ZIP 照样交给后端，真导成了别的包就照实说。
      if (id !== pkg.id) {
        setNotice({ text: `导入成了另一个内容包（编号 ${id}），这个包没有变`, bad: true });
        return;
      }
      await load(id);
      setNotice({ text: "已用 ZIP 更新" });
    } catch (e) {
      setNotice({ text: `${file.name}：${e instanceof Error ? e.message : String(e)}`, bad: true });
    } finally {
      setSaving(false);
    }
  };

  /** 撞 409 后重新加载：草稿会被换成别处存的版本，有没存的改动先问一句。 */
  const reload = () => {
    if (dirty && !confirm("没保存的改动会丢掉，重新加载？")) return;
    setNotice(null);
    load(pkg.id).catch((e) => setNotice({ text: `读不到内容包：${e.message}`, bad: true }));
  };

  const save = async () => {
    setSaving(true);
    setNotice(null);
    const next = { ...pkg, version: pkg.version + 1 };
    let mine: string | null;
    try {
      mine = (await api.savePackage(next, revision.current)).revision;
    } catch (e) {
      // 409：包在别处被改过，这次没写。草稿和基线都不动，让人重新加载后核对。
      if (e instanceof ApiError && e.status === 409) setNotice({ text: STALE_TEXT, bad: true, action: { label: "重新加载", run: reload } });
      else setNotice({ text: `保存失败：${e instanceof Error ? e.message : String(e)}`, bad: true });
      setSaving(false);
      return;
    }
    revision.current = mine ?? revision.current;
    console.info(`[tactable] 内容包 ${pkg.id} 已保存，版本 ${next.version}，修订 ${mine ?? "（旧服务器没给）"}`);

    // 写入已成功。回读失败时，用刚提交的版本判断还有哪些改动没保存。
    let back = next;
    try {
      const read = await api.packageForEdit(pkg.id);
      if (mine && read.revision && read.revision !== mine) {
        // 回读时别处已经又存了一版：不把草稿接到别人的版本上，基线留在自己刚存的修订，下次保存会撞 409。
        console.info(`[tactable] 内容包 ${pkg.id} 保存后回读已是别处的修订 ${read.revision}`);
        setNotice({ text: STALE_TEXT, bad: true, action: { label: "重新加载", run: reload } });
      } else back = normalize(read.pkg);
    } catch {
      setNotice({ text: "已保存，但刷新失败，请重新打开内容包", bad: true });
    }
    // 每次编辑都会换一个包对象。期间有新改动就只跟进版本号，按钮按草稿和已存版本的差异显示。
    setPkg((current) => (current && current !== pkg ? { ...current, version: back.version } : back));
    setSaved(snapshot(back));
    setSaving(false);
  };

  const counts: Record<Tab, number> = {
    units: pkg.units.length,
    cards: pkg.cards.length,
    tokens: pkg.tokens.length,
    tiles: pkg.tiles.length,
    maps: pkg.maps.length,
    scenarios: pkg.scenarios.length,
    dice: pkg.dice.length,
    conditions: pkg.conditions.length,
  };

  const common = { pkg, selectedId: selected[tab], onSelect: (id: string | undefined) => select(tab, id), patch, setList, runImport, upload, uploadModel, setNotice };

  return (
    <div className="editor">
      <header className="ed-top">
        {/* 和浏览器后退问同一句。先问再改网址：点了取消就不多出一条浏览记录；答了确定就撤掉登记，换页时不再问第二遍。 */}
        <a
          className="ed-back"
          href="#/"
          title="回大厅"
          onClick={(e) => {
            e.preventDefault();
            if (!mayLeave()) return;
            setLeaveGuard(null);
            location.hash = "#/";
          }}
        >
          ←
        </a>
        <input className="ed-name" value={pkg.name} onChange={(e) => setPkg({ ...pkg, name: e.target.value })} />
        <ZhInput className="ed-name zh" value={pkg.nameZh} onChange={(v) => setPkg({ ...pkg, nameZh: v })} />
        <nav className="ed-tabs">
          {tabs.map(([t, label]) => (
            <button key={t} className={tab === t ? "on" : ""} onClick={() => setTab(t)}>
              {label}
              <small>{counts[t]}</small>
            </button>
          ))}
        </nav>
        <span className="spacer" />
        {progress && (
          <span className="ed-progress">
            <i style={{ width: `${(progress.done / progress.total) * 100}%` }} />
            <b>
              {progress.done}/{progress.total}
            </b>
          </span>
        )}
        <button className="ghost" disabled={saving || progress !== null} title="用 ZIP 更新这个内容包" onClick={() => zipInput.current?.click()}>
          导入 ZIP
        </button>
        <input
          ref={zipInput}
          type="file"
          accept=".zip,application/zip"
          hidden
          onChange={(e) => {
            const file = e.target.files?.[0];
            e.target.value = "";
            if (file) void importZip(file);
          }}
        />
        <button className={dirty || saving ? "primary" : undefined} disabled={!dirty || saving || progress !== null} onClick={() => void save()}>
          {saving ? "保存中…" : dirty ? "保存" : "已保存"}
        </button>
      </header>
      {tab === "units" && <UnitsTab {...common} />}
      {tab === "cards" && <CardsTab {...common} />}
      {tab === "tokens" && <TokensTab {...common} />}
      {tab === "tiles" && <TilesTab {...common} />}
      {tab === "maps" && <MapsTab {...common} />}
      {tab === "scenarios" && <ScenariosTab {...common} />}
      {tab === "dice" && <DiceTab {...common} />}
      {tab === "conditions" && <ConditionsTab {...common} />}
      {notice && (
        <div className={notice.bad ? "toast" : "toast ok"} role="status" onClick={() => setNotice(null)}>
          {notice.text}
          {notice.action && (
            <button
              className="toast-action"
              onClick={(e) => {
                e.stopPropagation();
                notice.action!.run();
              }}
            >
              {notice.action.label}
            </button>
          )}
          {notice.lines && (
            <ul>
              {notice.lines.map((l, i) => (
                <li key={i}>{l}</li>
              ))}
            </ul>
          )}
        </div>
      )}
    </div>
  );
}

type Common = {
  pkg: ContentPackage & { tiles: TileDef[] };
  selectedId: string | undefined;
  onSelect: (id: string | undefined) => void;
  patch: <K extends ListKey>(key: K, id: string, change: Partial<Lists[K][number]>) => void;
  setList: <K extends ListKey>(key: K, fn: (items: Lists[K]) => Lists[K]) => void;
  runImport: <K extends ListKey>(key: K, tab: Tab, files: File[], make: (file: File, assetId: string) => Promise<Lists[K][number]> | Lists[K][number]) => Promise<void>;
  upload: (file: File) => Promise<string>;
  uploadModel: (file: File) => Promise<string | null>;
  setNotice: (n: Notice | null) => void;
};

// ---------- 通用的列表加详情 ----------

type Item = { id: string; name: string; nameZh?: string | null };

/** 左栏检索（审计 TAU-044）：中文名、原名包含这几个字就算，编号要完整写对，免得短编号搜出一大串。不分大小写。 */
const matches = (it: Item, q: string) => {
  const k = q.trim().toLowerCase();
  return !k || it.name.toLowerCase().includes(k) || Boolean(it.nameZh?.toLowerCase().includes(k)) || it.id.toLowerCase() === k;
};

function Pane<T extends Item>(p: {
  items: T[];
  selectedId: string | undefined;
  onSelect: (id: string | undefined) => void;
  thumb: (it: T) => ReactNode;
  meta?: (it: T) => ReactNode;
  head?: ReactNode;
  onImport?: (files: File[]) => void;
  onAdd?: () => void;
  onRemove?: (it: T) => void;
  emptyText?: string;
  /** 左栏顶上加检索框：只筛左栏，右边正在改的那一项不跟着换，清空后列表照旧。 */
  searchable?: boolean;
  children: (it: T) => ReactNode;
}) {
  const [over, setOver] = useState(false);
  const [query, setQuery] = useState("");
  const shown = p.searchable ? p.items.filter((it) => matches(it, query)) : p.items;
  const input = useRef<HTMLInputElement>(null);
  const folder = useRef<HTMLInputElement>(null);
  const current = p.items.find((it) => it.id === p.selectedId) ?? p.items[0];
  const acceptDrop = Boolean(p.onImport);
  return (
    <div
      className={over ? "ed-pane over" : "ed-pane"}
      onDragOver={(e) => {
        if (!acceptDrop || !e.dataTransfer.types.includes("Files")) return;
        e.preventDefault();
        setOver(true);
      }}
      onDragLeave={(e) => {
        if (!e.currentTarget.contains(e.relatedTarget as Node)) setOver(false);
      }}
      onDrop={(e) => {
        if (!acceptDrop || !e.dataTransfer.types.includes("Files")) return;
        e.preventDefault();
        setOver(false);
        void filesFromDrop(e.dataTransfer).then((files) => p.onImport!(files));
      }}
    >
      <aside className="ed-list">
        <div className="ed-list-head">
          {p.head}
          <span className="spacer" />
          {p.onImport && (
            <>
              <button onClick={() => input.current?.click()}>导入图片</button>
              <button onClick={() => folder.current?.click()}>文件夹</button>
              <input ref={input} type="file" multiple accept="image/png,image/jpeg,image/gif,image/webp" hidden onChange={(e) => { p.onImport!(filesFromInput(e.target.files)); e.target.value = ""; }} />
              <input
                ref={(el) => {
                  folder.current = el;
                  el?.setAttribute("webkitdirectory", "");
                }}
                type="file"
                hidden
                onChange={(e) => {
                  p.onImport!(filesFromInput(e.target.files));
                  e.target.value = "";
                }}
              />
            </>
          )}
          {p.onAdd && (
            <button className="icon" title="新建" onClick={p.onAdd}>
              +
            </button>
          )}
          {p.searchable && (
            <input className="ed-search" type="search" placeholder="按中文名、原名或编号找" value={query} onChange={(e) => setQuery(e.target.value)} />
          )}
        </div>
        <ul>
          {query.trim() && shown.length === 0 && <li className="ed-none">没有找到</li>}
          {shown.map((it) => (
            <li key={it.id}>
              <button className={it === current ? "ed-item on" : "ed-item"} onClick={() => p.onSelect(it.id)}>
                {p.thumb(it)}
                <span className="ed-item-name" title={origName(it)}>
                  {zhName(it)}
                </span>
                {p.meta && <span className="ed-item-meta">{p.meta(it)}</span>}
              </button>
            </li>
          ))}
        </ul>
      </aside>
      <section className="ed-detail">
        {current ? (
          <>
            {p.children(current)}
            {p.onRemove && (
              <button className="danger ed-remove" onClick={() => p.onRemove!(current)}>
                删除
              </button>
            )}
          </>
        ) : (
          <div className="ed-empty">{p.emptyText ?? (acceptDrop ? "把图片或整个文件夹拖到这里" : "还没有内容")}</div>
        )}
      </section>
      {over && <div className="ed-drop">松开导入</div>}
    </div>
  );
}

const Thumb = ({ assetId, glyph, color }: { assetId?: string | null; glyph: string; color?: string }) => (
  <span className="ed-thumb" style={{ ["--c" as string]: color }}>
    {assetId ? <img src={assetUrl(assetId)} alt="" loading="lazy" /> : glyph.slice(0, 1)}
  </span>
);

/** 模型预览底座用的颜色（three.js 读不了 CSS 变量，和桌面上的本方颜色一致）。 */
const SEAT_HEX: Record<Seat, string> = { p1: "#e3625b", p2: "#5b95ec" };
const seatColor = (s: Seat | null | undefined) => (s === "p1" ? "var(--p1)" : s === "p2" ? "var(--p2)" : "var(--line-2)");

function useSideFilter() {
  return useState<Seat | null>(null);
}

const SideFilter = ({ value, onChange }: { value: Seat | null; onChange: (v: Seat | null) => void }) => (
  <Seg value={value} onChange={onChange} options={[[null, "全部"], ["p1", seatName.p1], ["p2", seatName.p2]]} />
);

// ---------- 单位 ----------

function UnitsTab(c: Common) {
  const [side, setSide] = useSideFilter();
  const items = c.pkg.units.filter((u) => !side || u.side === side);
  const attackDice = c.pkg.dice.filter((d) => d.pool === "attack");
  const defenseDice = c.pkg.dice.filter((d) => d.pool === "defense");
  const make = (file: File, image: string): UnitDef => ({
    id: newId("u"),
    name: baseName(file),
    side: side ?? "p1",
    image,
    figures: 1,
    size: { w: 1, h: 1 },
    health: 5,
    strain: null,
    speed: 4,
    defense: [],
    attack: { type: "ranged", dice: [] },
    surges: [],
    cost: 0,
    notes: "",
  });
  return (
    <Pane
      items={items}
      selectedId={c.selectedId}
      onSelect={c.onSelect}
      head={<SideFilter value={side} onChange={setSide} />}
      searchable
      thumb={(u) => <Thumb assetId={u.image} glyph={zhName(u)} color={seatColor(u.side)} />}
      meta={(u) => <i className="ed-dot" style={{ background: seatColor(u.side) }} />}
      onImport={(files) => void c.runImport("units", "units", files, make)}
      onAdd={() => {
        const u = { ...make(new File([], "新单位"), ""), image: null };
        c.setList("units", (l) => [...l, u]);
        c.onSelect(u.id);
      }}
      onRemove={(u) => c.setList("units", (l) => l.filter((x) => x.id !== u.id))}
    >
      {(u) => {
        const set = (change: Partial<UnitDef>) => c.patch("units", u.id, change);
        return (
          <div className="ed-form two">
            <div className="ed-media">
              <ImageBox assetId={u.image} aspect="5 / 7" onReplace={async (f) => set({ image: await c.upload(f) })} />
              <ModelBox
                assetId={u.model}
                w={u.size.w}
                h={u.size.h}
                color={SEAT_HEX[u.side ?? "p1"]}
                onReplace={(f) => void c.uploadModel(f).then((model) => model && set({ model }))}
                onRemove={() => set({ model: null })}
              />
            </div>
            <div className="ed-fields">
              <input className="ed-title" value={u.name} onChange={(e) => set({ name: e.target.value })} />
              <ZhInput value={u.nameZh} onChange={(v) => set({ nameZh: v })} />
              <Seg value={u.side ?? "p1"} onChange={(v) => set({ side: v })} options={[["p1", seatName.p1], ["p2", seatName.p2]]} />
              <div className="ed-stats">
                <label title="生命">
                  <IconHeart size={14} />
                  <Num value={u.health} min={1} onChange={(v) => set({ health: v })} />
                </label>
                <label title="速度">
                  <IconSpeed size={14} />
                  <Num value={u.speed} onChange={(v) => set({ speed: v })} />
                </label>
                <label title="费用" className="cost">
                  <b>费</b>
                  <Num value={u.cost} onChange={(v) => set({ cost: v })} />
                </label>
              </div>
              <Row label="棋子">
                <Num value={u.figures} min={1} max={200} onChange={(v) => set({ figures: v })} />
                <span className="muted">个，每个占</span>
                <Num value={u.size.w} min={1} max={6} onChange={(v) => set({ size: { ...u.size, w: v } })} />
                <span className="muted">×</span>
                <Num value={u.size.h} min={1} max={6} onChange={(v) => set({ size: { ...u.size, h: v } })} />
              </Row>
              <Row label={u.attack.type === "melee" ? <IconMelee size={15} /> : <IconRanged size={15} />}>
                <Seg value={u.attack.type} onChange={(v) => set({ attack: { ...u.attack, type: v } })} options={[["melee", "近战"], ["ranged", "远程"]]} />
                <DicePicker dice={attackDice} value={u.attack.dice} onChange={(dice) => set({ attack: { ...u.attack, dice } })} />
              </Row>
              <Row label={<IconShield size={15} />}>
                <DicePicker dice={defenseDice} value={u.defense} onChange={(defense) => set({ defense })} />
              </Row>
              <Row label="涌动">
                <div className="surges">
                  {(u.surges ?? []).map((s, i) => {
                    const setS = (ch: Partial<typeof s>) => set({ surges: (u.surges ?? []).map((x, j) => (j === i ? { ...x, ...ch } : x)) });
                    return (
                      <div key={i} className="surge">
                        <Num value={s.cost} min={1} title="花几点涌动" onChange={(v) => setS({ cost: v })} />
                        <span className="muted">→</span>
                        <label title="伤害">
                          伤
                          <Num value={s.damage ?? 0} onChange={(v) => setS({ damage: v })} />
                        </label>
                        <label title="穿透">
                          穿
                          <Num value={s.pierce ?? 0} onChange={(v) => setS({ pierce: v })} />
                        </label>
                        <input placeholder="其他效果" value={s.text ?? ""} onChange={(e) => setS({ text: e.target.value || null })} />
                        <ZhInput className="" placeholder="中文" value={s.textZh} onChange={(v) => setS({ textZh: v })} />
                        <button className="close" onClick={() => set({ surges: (u.surges ?? []).filter((_, j) => j !== i) })}>
                          ×
                        </button>
                      </div>
                    );
                  })}
                  <button className="ghost" onClick={() => set({ surges: [...(u.surges ?? []), { cost: 1, damage: 1 }] })}>
                    + 涌动效果
                  </button>
                </div>
              </Row>
              <ZhInput area placeholder="中文能力说明（放大预览里显示）" value={u.textZh} onChange={(v) => set({ textZh: v })} />
              <textarea placeholder="备注" rows={3} value={u.notes ?? ""} onChange={(e) => set({ notes: e.target.value })} />
            </div>
          </div>
        );
      }}
    </Pane>
  );
}

// ---------- 卡牌 ----------

function CardsTab(c: Common) {
  const [side, setSide] = useSideFilter();
  const items = c.pkg.cards.filter((x) => !side || x.side === side);
  const decks = [...new Set(c.pkg.cards.map((x) => x.deck))];
  const make = (file: File, image: string): CardDef => ({ id: newId("c"), name: baseName(file), deck: decks[0] ?? "command", cost: 0, image, text: null, side });
  return (
    <Pane
      items={items}
      selectedId={c.selectedId}
      onSelect={c.onSelect}
      head={<SideFilter value={side} onChange={setSide} />}
      searchable
      thumb={(x) => <Thumb assetId={x.image} glyph={zhName(x)} color={seatColor(x.side)} />}
      meta={(x) => x.deck}
      onImport={(files) => void c.runImport("cards", "cards", files, make)}
      onAdd={() => {
        const x = { ...make(new File([], "新卡牌"), ""), image: null };
        c.setList("cards", (l) => [...l, x]);
        c.onSelect(x.id);
      }}
      onRemove={(x) => c.setList("cards", (l) => l.filter((y) => y.id !== x.id))}
    >
      {(x) => {
        const set = (change: Partial<CardDef>) => c.patch("cards", x.id, change);
        return (
          <div className="ed-form two">
            <ImageBox assetId={x.image} aspect="5 / 7" onReplace={async (f) => set({ image: await c.upload(f) })} />
            <div className="ed-fields">
              <input className="ed-title" value={x.name} onChange={(e) => set({ name: e.target.value })} />
              <ZhInput value={x.nameZh} onChange={(v) => set({ nameZh: v })} />
              <Seg value={x.side ?? null} onChange={(v) => set({ side: v })} options={[[null, "通用"], ["p1", seatName.p1], ["p2", seatName.p2]]} />
              <Row label="牌堆">
                <input list="ed-decks" value={x.deck} onChange={(e) => set({ deck: e.target.value })} />
                <datalist id="ed-decks">
                  {decks.map((d) => (
                    <option key={d} value={d} />
                  ))}
                </datalist>
              </Row>
              <Row label="费用">
                <Num value={x.cost ?? 0} onChange={(v) => set({ cost: v })} />
              </Row>
              <textarea placeholder="卡面文字（可不填，卡图上有）" rows={5} value={x.text ?? ""} onChange={(e) => set({ text: e.target.value || null })} />
              <ZhInput area placeholder="中文卡面文字（放大预览里显示）" value={x.textZh} onChange={(v) => set({ textZh: v })} />
            </div>
          </div>
        );
      }}
    </Pane>
  );
}

// ---------- 标记物 ----------

function TokensTab(c: Common) {
  const make = (file: File, image: string): TokenDef => ({ id: newId("t"), name: baseName(file), color: "#e8b14a", image });
  return (
    <Pane
      items={c.pkg.tokens}
      selectedId={c.selectedId}
      onSelect={c.onSelect}
      thumb={(t) => <Thumb assetId={t.image} glyph={zhName(t)} color={t.color ?? undefined} />}
      onImport={(files) => void c.runImport("tokens", "tokens", files, make)}
      onAdd={() => {
        const t = { ...make(new File([], "新标记物"), ""), image: null };
        c.setList("tokens", (l) => [...l, t]);
        c.onSelect(t.id);
      }}
      onRemove={(t) => {
        // 带剧本的场景，初始标记物保存时按原样保留，删了定义那边就悬空了，服务器会拒绝保存。
        const scripted = c.pkg.scenarios.filter((s) => s.hasScript && s.tokens?.some((x) => x.defId === t.id));
        if (scripted.length) return c.setNotice({ text: `剧本场景「${scripted.map(zhName).join("、")}」摆着这个标记物，删不掉`, bad: true });
        c.setList("tokens", (l) => l.filter((x) => x.id !== t.id));
        c.setList("scenarios", (l) => l.map((s) => ({ ...s, tokens: (s.tokens ?? []).filter((x) => x.defId !== t.id) })));
      }}
    >
      {(t) => {
        const set = (change: Partial<TokenDef>) => c.patch("tokens", t.id, change);
        return (
          <div className="ed-form two">
            <div className="ed-media">
              <ImageBox assetId={t.image} aspect="1" onReplace={async (f) => set({ image: await c.upload(f) })} />
              <ModelBox
                assetId={t.model}
                token
                color={t.color ?? "#e8b14a"}
                onReplace={(f) => void c.uploadModel(f).then((model) => model && set({ model }))}
                onRemove={() => set({ model: null })}
              />
            </div>
            <div className="ed-fields">
              <input className="ed-title" value={t.name} onChange={(e) => set({ name: e.target.value })} />
              <ZhInput value={t.nameZh} onChange={(v) => set({ nameZh: v })} />
              <Row label="颜色">
                <input type="color" value={t.color ?? "#e8b14a"} onChange={(e) => set({ color: e.target.value })} />
              </Row>
            </div>
          </div>
        );
      }}
    </Pane>
  );
}

// ---------- 板块 ----------

/** 没标格数前先按长宽比猜：短边算 2 格。 */
function guessCells(size: { w: number; h: number } | null) {
  if (!size) return { w: 2, h: 2 };
  const r = size.w / size.h;
  return r >= 1 ? { w: Math.max(1, Math.round(2 * r)), h: 2 } : { w: 2, h: Math.max(1, Math.round(2 / r)) };
}

const naturalSize = (assetId: string) =>
  new Promise<{ w: number; h: number } | null>((resolve) => {
    const img = new Image();
    img.onload = () => resolve({ w: img.naturalWidth, h: img.naturalHeight });
    img.onerror = () => resolve(null);
    img.src = assetUrl(assetId);
  });

function TilesTab(c: Common) {
  const make = async (file: File, assetId: string): Promise<TileDef> => ({ id: newId("tile"), name: baseName(file), assetId, ...guessCells(await imageSize(file)) });
  // 扫描的分辨率一致时，量准一块就能推出每格多少像素，其余板块照此换算。
  const calibrate = async (base: TileDef) => {
    const size = await naturalSize(base.assetId);
    if (!size) return;
    const px = (size.w / base.w + size.h / base.h) / 2;
    const others = await Promise.all(c.pkg.tiles.filter((t) => t.id !== base.id).map(async (t) => [t.id, await naturalSize(t.assetId)] as const));
    const next = new Map(others.filter(([, s]) => s).map(([id, s]) => [id, { w: Math.max(1, Math.round(s!.w / px)), h: Math.max(1, Math.round(s!.h / px)) }]));
    c.setList("tiles", (l) => l.map((t) => (next.has(t.id) ? { ...t, ...next.get(t.id)! } : t)));
    c.setNotice({ text: `按每格约 ${Math.round(px)} 像素换算了 ${next.size} 块` });
  };
  return (
    <Pane
      items={c.pkg.tiles}
      selectedId={c.selectedId}
      onSelect={c.onSelect}
      thumb={(t) => <Thumb assetId={t.assetId} glyph={t.name} />}
      meta={(t) => `${t.w}×${t.h}`}
      onImport={(files) => void c.runImport("tiles", "tiles", files, make)}
      onRemove={(t) => c.setList("tiles", (l) => l.filter((x) => x.id !== t.id))}
    >
      {(t) => {
        const set = (change: Partial<TileDef>) => c.patch("tiles", t.id, change);
        return (
          <div className="ed-form tile">
            <ImageBox assetId={t.assetId} aspect={`${t.w} / ${t.h}`} grid={t} onReplace={async (f) => set({ assetId: await c.upload(f) })} />
            <div className="ed-fields">
              <input className="ed-title" value={t.name} onChange={(e) => set({ name: e.target.value })} />
              <Row label="占格">
                <Num value={t.w} min={1} max={40} onChange={(v) => set({ w: v })} />
                <span className="muted">×</span>
                <Num value={t.h} min={1} max={40} onChange={(v) => set({ h: v })} />
              </Row>
              {c.pkg.tiles.length > 1 && (
                <button onClick={() => void calibrate(t)} title="网格对准这张图的格子后再点">
                  其余板块按这张的格子大小换算
                </button>
              )}
            </div>
          </div>
        );
      }}
    </Pane>
  );
}

// ---------- 地图和场景 ----------

function MapsTab(c: Common) {
  return (
    <Pane
      items={c.pkg.maps}
      selectedId={c.selectedId}
      onSelect={c.onSelect}
      thumb={(m) => <Thumb glyph={zhName(m)} />}
      meta={(m) => `${m.width}×${m.height}`}
      onAdd={() => {
        const m: MapDef = { id: newId("m"), name: "新地图", width: 20, height: 14, terrain: Array.from({ length: 14 }, () => ".".repeat(20)), edges: [], background: null, images: [] };
        c.setList("maps", (l) => [...l, m]);
        c.onSelect(m.id);
      }}
      onRemove={(m) => {
        const used = c.pkg.scenarios.filter((s) => s.mapId === m.id);
        if (used.length) c.setNotice({ text: `场景「${used.map(zhName).join("、")}」在用这张地图，先改场景`, bad: true });
        else c.setList("maps", (l) => l.filter((x) => x.id !== m.id));
      }}
      emptyText="还没有地图"
    >
      {(m) => <MapEditor key={m.id} map={m} tiles={c.pkg.tiles} scenarios={c.pkg.scenarios.filter((s) => s.mapId === m.id)} onChange={(next) => c.setList("maps", (l) => l.map((x) => (x.id === m.id ? next : x)))} />}
    </Pane>
  );
}

function ScenariosTab(c: Common) {
  return (
    <Pane
      items={c.pkg.scenarios}
      selectedId={c.selectedId}
      onSelect={c.onSelect}
      thumb={(s) => <Thumb glyph={zhName(s)} />}
      onAdd={() => {
        const map = c.pkg.maps[0];
        if (!map) return c.setNotice({ text: "先建一张地图", bad: true });
        const s: ScenarioDef = { id: newId("s"), name: "新场景", mapId: map.id, tokens: [], zones: [], notes: "" };
        c.setList("scenarios", (l) => [...l, s]);
        c.onSelect(s.id);
      }}
      onRemove={(s) =>
        // 服务器不让在这里删带剧本的场景，提前说，免得改了一堆最后存不住。
        s.hasScript
          ? c.setNotice({ text: "带剧本的场景只能导出 ZIP 删掉后再导入", bad: true })
          : c.setList("scenarios", (l) => l.filter((x) => x.id !== s.id))
      }
      emptyText="还没有场景，开房间时要选一个"
    >
      {(s) => <ScenarioEditor key={s.id} scenario={s} pkg={c.pkg} onChange={(next) => c.setList("scenarios", (l) => l.map((x) => (x.id === s.id ? next : x)))} />}
    </Pane>
  );
}

// ---------- 骰子和状态 ----------

const faceKeys = { attack: ["damage", "surge", "accuracy"], defense: ["block", "evade", "dodge"] } as const;
const faceName: Record<keyof Omit<DieFace, "label">, string> = { damage: "伤害", surge: "涌动", accuracy: "精度", block: "格挡", evade: "闪避", dodge: "躲开" };

function DiceTab(c: Common) {
  return (
    <Pane
      items={c.pkg.dice}
      selectedId={c.selectedId}
      onSelect={c.onSelect}
      thumb={(d) => <span className="ed-die" style={{ background: d.color }} />}
      meta={(d) => (d.pool === "attack" ? "攻" : "防")}
      onAdd={() => {
        const d: DieDef = { id: newId("d"), name: "新骰子", color: "#c0392b", pool: "attack", faces: Array.from({ length: 6 }, () => ({})) };
        c.setList("dice", (l) => [...l, d]);
        c.onSelect(d.id);
      }}
      onRemove={(d) => {
        c.setList("dice", (l) => l.filter((x) => x.id !== d.id));
        c.setList("units", (l) => l.map((u) => ({ ...u, defense: u.defense.filter((x) => x !== d.id), attack: { ...u.attack, dice: u.attack.dice.filter((x) => x !== d.id) } })));
      }}
    >
      {(d) => {
        const set = (change: Partial<DieDef>) => c.patch("dice", d.id, change);
        const keys = faceKeys[d.pool];
        return (
          <div className="ed-fields narrow">
            <input className="ed-title" value={d.name} onChange={(e) => set({ name: e.target.value })} />
            <ZhInput value={d.nameZh} onChange={(v) => set({ nameZh: v })} />
            <div className="ed-inline">
              <Seg value={d.pool} onChange={(v) => set({ pool: v })} options={[["attack", "攻击骰"], ["defense", "防御骰"]]} />
              <input type="color" value={d.color} onChange={(e) => set({ color: e.target.value })} />
            </div>
            <table className="faces">
              <thead>
                <tr>
                  <th />
                  {keys.map((k) => (
                    <th key={k}>{faceName[k]}</th>
                  ))}
                  <th>显示</th>
                </tr>
              </thead>
              <tbody>
                {d.faces.map((f, i) => {
                  const setF = (ch: Partial<DieFace>) => set({ faces: d.faces.map((x, j) => (j === i ? { ...x, ...ch } : x)) });
                  return (
                    <tr key={i}>
                      <td className="muted">{i + 1}</td>
                      {keys.map((k) => (
                        <td key={k}>
                          <Num value={f[k] ?? 0} max={9} onChange={(v) => setF({ [k]: v || undefined })} />
                        </td>
                      ))}
                      <td>
                        <input className="face-label" value={f.label ?? ""} placeholder="—" onChange={(e) => setF({ label: e.target.value || undefined })} />
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        );
      }}
    </Pane>
  );
}

function ConditionsTab(c: Common) {
  return (
    <Pane
      items={c.pkg.conditions}
      selectedId={c.selectedId}
      onSelect={c.onSelect}
      thumb={(x) => <span className="ed-die round" style={{ background: x.color }} />}
      onAdd={() => {
        const x: ConditionDef = { id: newId("cond"), name: "新状态", color: "#8e44ad" };
        c.setList("conditions", (l) => [...l, x]);
        c.onSelect(x.id);
      }}
      onRemove={(x) => c.setList("conditions", (l) => l.filter((y) => y.id !== x.id))}
    >
      {(x) => (
        <div className="ed-fields narrow">
          <input className="ed-title" value={x.name} onChange={(e) => c.patch("conditions", x.id, { name: e.target.value })} />
          <ZhInput value={x.nameZh} onChange={(v) => c.patch("conditions", x.id, { nameZh: v })} />
          <Row label="颜色">
            <input type="color" value={x.color} onChange={(e) => c.patch("conditions", x.id, { color: e.target.value })} />
          </Row>
          <ZhInput area value={x.textZh} onChange={(v) => c.patch("conditions", x.id, { textZh: v })} />
        </div>
      )}
    </Pane>
  );
}
