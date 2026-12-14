// 任务内换图（第 11 节扩展书补充）：指挥官方触发换图事件前，先看目标地图，给棋子和标记物定落点。
// 不动的对象默认原地保留，带 offset 时整体平移（滚动地图），限定了来源区域的只平移区域里的（#459）；reset 的换图默认回备战区、收起。
// 新地图放不下的必须挪或收，才能提交。

import { useEffect, useMemo, useRef, useState } from "react";
import type { ContentPackage, MapDef, Owner, TableView, TokenDef, UnitDef } from "../api/types";
import { MapDefs } from "../table/mapDefs";
import { CELL, Edges, isVoid, Terrain, TileBase, TileImage } from "../table/MapView";
import { figureName, figureNo, zhName } from "../table/labels";
import { skin, toBody, useEsc } from "./StoryParts";
import { storyZh, type StoryState, type StoryText, type Storybook } from "./story";

type Cell = [number, number];
export type MapMoves = {
  seq: number;
  figures?: { figureId: string; cell: Cell | null }[];
  tokens?: { tokenId: string; cell: Cell | null }[];
};
/** inRegion：限定了来源区域时，这一格在不在区域里；没限定是 null，所有对象都平移。 */
export type MapSwitch = { stageId: string; reset: boolean; offset: Cell; map: MapDef; inRegion: ((x: number, y: number) => boolean) | null };

/** 这个待触发事件是不是换图：第一个动作是 map.switch。返回目标阶段、整体偏移、平移的来源区域和它的整张地图。 */
export function mapSwitchOf(story: StoryState, eventId: string, pkg: ContentPackage, scenarioId: string): MapSwitch | null {
  const first = story.script?.events?.find((e) => e.id === eventId)?.actions?.[0];
  if (first?.type !== "map.switch" || !first.stageId) return null;
  // 切回开局阶段用场景本身的地图（内容包里有）；后续阶段的地图只在指挥官的剧本里。
  const map =
    first.stageId === "initial"
      ? pkg.maps.find((m) => m.id === pkg.scenarios.find((s) => s.id === scenarioId)?.mapId)
      : story.script?.mapStages?.find((s) => s.id === first.stageId)?.map;
  if (!map) return null;
  // 来源区域按换图前（当前）阶段声明的格子算，和服务器一致；当前阶段没有这个区域时服务器会拒绝，这里就当没有对象在区域里。
  let inRegion: MapSwitch["inRegion"] = null;
  if (first.offsetRegionId) {
    const stageId = story.mapStageId ?? "initial";
    const regions = stageId === "initial" ? story.script?.regions : story.script?.mapStages?.find((s) => s.id === stageId)?.regions;
    const cells = new Set((regions?.find((r) => r.id === first.offsetRegionId)?.cells ?? []).map(([x, y]) => `${x},${y}`));
    inRegion = (x, y) => cells.has(`${x},${y}`);
  }
  return { stageId: first.stageId, reset: Boolean(first.reset), offset: first.offset ?? [0, 0], map, inRegion };
}

type Piece = { key: string; id: string; kind: "figure" | "token"; name: string; label: string; seat: Owner | null; color: string | null; w: number; h: number; from: Cell };

/**
 * 没改过的对象换图后默认落在哪：reset 收起（回备战区）；限定了来源区域时，棋子完整占格、标记物所在格都在区域里才平移，
 * 其余留在原坐标（#459）；没限定就全部平移。
 */
export function defaultCell(target: MapSwitch, p: { from: Cell; w: number; h: number }): Cell | null {
  if (target.reset) return null;
  const { inRegion } = target;
  for (let dx = 0; dx < p.w; dx++) for (let dy = 0; dy < p.h; dy++) if (inRegion && !inRegion(p.from[0] + dx, p.from[1] + dy)) return p.from;
  return [p.from[0] + target.offset[0], p.from[1] + target.offset[1]];
}

/** 落点合法：完整占格都在新地图里，且不是地图外的空格。null（收起、回备战区）总是合法。 */
const fits = (map: MapDef, p: Piece, at: Cell | null) => {
  if (!at) return true;
  for (let dx = 0; dx < p.w; dx++)
    for (let dy = 0; dy < p.h; dy++) {
      const x = at[0] + dx;
      const y = at[1] + dy;
      if (x < 0 || y < 0 || x >= map.width || y >= map.height || isVoid(map, x, y)) return false;
    }
  return true;
};

export function MapSwitchPlan(props: {
  book?: Storybook | null;
  title: StoryText;
  target: MapSwitch;
  view: TableView;
  units: Map<string, UnitDef>;
  tokenDefs: Map<string, TokenDef>;
  onSubmit: (moves: MapMoves | undefined) => Promise<string | null>;
  onClose: () => void;
}) {
  const { book, title, target, view, units, tokenDefs, onSubmit, onClose } = props;
  const map = target.map;
  useEsc(onClose);
  // 玩家改过的落点；没改的按默认（原坐标加偏移，reset 时收起、回备战区，偏移不算）。
  const [moves, setMoves] = useState<Map<string, Cell | null>>(new Map());
  const [picked, setPicked] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  // 落点是按哪一刻的桌面定的：提交时带上，桌面变了后端会拒绝，再按最新桌面重选。
  const [baseSeq, setBaseSeq] = useState(view.seq);
  const liveSeq = useRef(view.seq);
  liveSeq.current = view.seq;
  useEffect(() => {
    if (moves.size === 0) setBaseSeq(view.seq);
  }, [view.seq, moves.size]);

  const pieces = useMemo<Piece[]>(
    () => [
      ...view.figures
        .filter((f) => f.x !== null && f.y !== null)
        .map((f) => ({
          key: `f:${f.id}`,
          id: f.id,
          kind: "figure" as const,
          name: figureName(f, units),
          label: figureNo(f, units.get(f.unitDefId)),
          seat: f.owner,
          color: null,
          w: f.w,
          h: f.h,
          from: [f.x!, f.y!] as Cell,
        })),
      ...view.tokens.map((t) => {
        const def = t.defId ? tokenDefs.get(t.defId) : undefined;
        const name = t.label.trim() || (def ? zhName(def) : "标记物");
        return { key: `t:${t.id}`, id: t.id, kind: "token" as const, name, label: name.slice(0, 1), seat: t.owner, color: t.color ?? def?.color ?? null, w: 1, h: 1, from: [t.x, t.y] as Cell };
      }),
    ],
    [view.figures, view.tokens, units, tokenDefs],
  );
  const defaultOf = (p: Piece) => defaultCell(target, p);
  const destOf = (p: Piece): Cell | null => (moves.has(p.key) ? moves.get(p.key)! : defaultOf(p));
  const bad = pieces.filter((p) => !fits(map, p, destOf(p)));
  // 按默认落点放不下的排前面，玩家一眼看到要处理哪些；处理完不挪位置，免得列表在手底下跳。
  const rows = [
    ...pieces.filter((p) => !fits(map, p, defaultOf(p))),
    ...pieces.filter((p) => fits(map, p, defaultOf(p))),
  ];
  const pick = pieces.find((p) => p.key === picked) ?? null;

  const setDest = (p: Piece, at: Cell | null) =>
    setMoves((cur) => {
      const next = new Map(cur);
      // 和默认（平移后的格子）一样就不算指定，提交时不带。
      const def = defaultOf(p);
      if (at === def || (at && def && at[0] === def[0] && at[1] === def[1])) next.delete(p.key);
      else next.set(p.key, at);
      return next;
    });

  const submit = async () => {
    setBusy(true);
    const figures = [...moves].filter(([k]) => k.startsWith("f:")).map(([k, cell]) => ({ figureId: k.slice(2), cell }));
    const tokens = [...moves].filter(([k]) => k.startsWith("t:")).map(([k, cell]) => ({ tokenId: k.slice(2), cell }));
    const err = await onSubmit(moves.size ? { seq: baseSeq, ...(figures.length ? { figures } : {}), ...(tokens.length ? { tokens } : {}) } : undefined);
    setBusy(false);
    if (!err) return onClose();
    // 落点不合法或桌面已经变了：按最新桌面重新选。
    setError(err);
    setMoves(new Map());
    setPicked(null);
    setBaseSeq(liveSeq.current);
  };

  const w = map.width * CELL;
  const h = map.height * CELL;
  const s = skin(book, "p1", "story-veil ms-veil");
  const status = (p: Piece) => {
    const d = destOf(p);
    if (!fits(map, p, d)) return "放不下";
    if (!moves.has(p.key)) return target.reset ? (p.kind === "figure" ? "回备战区" : "收起") : "";
    if (!d) return p.kind === "figure" ? "回备战区" : "收起";
    return "新位置";
  };
  return toBody(
    <div className={s.className} style={s.style}>
      <article className="ms-plan sk-panel" role="dialog" aria-labelledby="ms-title">
        <header className="ms-head">
          <h2 id="ms-title">{storyZh(title)}</h2>
          <p>切换到地图「{zhName(map)}」</p>
        </header>
        <div className="ms-body">
          <svg className={pick ? "ms-map placing" : "ms-map"} viewBox={`${-CELL / 2} ${-CELL / 2} ${w + CELL} ${h + CELL}`} preserveAspectRatio="xMidYMid meet">
            <MapDefs />
            <TileBase map={map} />
            {map.images?.length ? map.images.map((im, i) => <TileImage key={i} image={im} />) : <Terrain map={map} />}
            <Edges map={map} subtle={false} />
            {pick && (
              <g>
                {Array.from({ length: map.height }, (_, y) =>
                  Array.from({ length: map.width }, (_, x) =>
                    isVoid(map, x, y) ? null : (
                      <rect key={`${x},${y}`} className="ms-cell" x={x * CELL} y={y * CELL} width={CELL} height={CELL} onClick={() => (setDest(pick, [x, y]), setPicked(null))} />
                    ),
                  ),
                )}
              </g>
            )}
            {pieces.map((p) => {
              const d = destOf(p);
              if (!d || !fits(map, p, d)) return null;
              const inset = p.kind === "figure" ? 5 : 12;
              const pw = p.w * CELL - inset * 2;
              const ph = p.h * CELL - inset * 2;
              return (
                <g
                  key={p.key}
                  className={["ms-piece", p.kind, p.seat ?? "", p.key === picked ? "picked" : "", moves.has(p.key) ? "moved" : ""].join(" ")}
                  // 选中棋子时点到别的棋子上，就是放到那一格（玩家自己处理重叠），不改选。
                  style={pick && pick.key !== p.key ? { pointerEvents: "none" } : undefined}
                  onClick={() => setPicked(p.key === picked ? null : p.key)}
                >
                  <title>{p.name}</title>
                  <rect
                    x={d[0] * CELL + inset}
                    y={d[1] * CELL + inset}
                    width={pw}
                    height={ph}
                    rx={p.kind === "figure" ? Math.min(pw, ph) / 2 : 4}
                    style={p.kind === "token" && p.color ? { fill: p.color } : undefined}
                  />
                  <text x={d[0] * CELL + (p.w * CELL) / 2} y={d[1] * CELL + (p.h * CELL) / 2}>
                    {p.label}
                  </text>
                </g>
              );
            })}
          </svg>
          <ul className="ms-list">
            {rows.map((p) => {
              const st = status(p);
              return (
                <li key={p.key} className={[p.key === picked ? "picked" : "", st === "放不下" ? "bad" : ""].join(" ")}>
                  <button className={`ms-row ${p.seat ?? ""}`} onClick={() => setPicked(p.key === picked ? null : p.key)}>
                    <i className={p.kind} style={p.kind === "token" && p.color ? { background: p.color } : undefined} />
                    <span>{p.name}</span>
                    {st && <em>{st}</em>}
                  </button>
                  {p.key === picked && (
                    <div className="ms-acts">
                      <span>点地图上的格子放下</span>
                      {!target.reset && fits(map, p, defaultOf(p)) && moves.has(p.key) && (
                        <button className="story-quiet" onClick={() => (setDest(p, defaultOf(p)), setPicked(null))}>
                          原位
                        </button>
                      )}
                      <button className="story-quiet" onClick={() => (setDest(p, null), setPicked(null))}>
                        {p.kind === "figure" ? "回备战区" : "收起"}
                      </button>
                    </div>
                  )}
                </li>
              );
            })}
          </ul>
        </div>
        <footer className="ms-foot">
          {error && <p className="error">{error}</p>}
          <span className="spacer" />
          <button className="story-quiet" onClick={onClose}>
            取消
          </button>
          <button className="story-go" disabled={busy || bad.length > 0} onClick={() => void submit()}>
            {bad.length ? `还有 ${bad.length} 个放不下` : "换图"}
          </button>
        </footer>
      </article>
    </div>,
  );
}
