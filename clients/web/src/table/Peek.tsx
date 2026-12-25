import { useEffect, useLayoutEffect, useRef, useState, type ReactNode } from "react";
import { createPortal } from "react-dom";
import { assetUrl } from "../api/rest";
import type { ContentPackage, Owner, UnitDef } from "../api/types";
import { cardImage, UnitSurges } from "./UnitStats";

/**
 * 悬停放大层：贴在被悬停元素旁边，往屏幕中间那一侧弹出；贴着窗口底边的放正上方。
 * 高度随中文说明长短变化，先按顶端对齐画一次，量出实际高度后再收进屏幕里；左右也收进屏幕，窄屏上不出界。
 * pinned 是点开的大图（里面有按钮）：能点，样式上和悬停的一样。
 */
export function Peek({ rect, width, pinned, children }: { rect: DOMRect; width: number; pinned?: boolean; children: ReactNode }) {
  const ref = useRef<HTMLDivElement>(null);
  const toRight = rect.left + rect.width / 2 < window.innerWidth / 2;
  const inside = (x: number) => Math.max(8, Math.min(x, window.innerWidth - width - 8));
  const beside = inside(toRight ? rect.right + 12 : rect.left - 12 - width);
  const [at, setAt] = useState({ left: beside, top: rect.top });
  useLayoutEffect(() => {
    const h = ref.current?.offsetHeight ?? 0;
    const middle = rect.top + rect.height / 2 - h / 2;
    // 贴着窗口底边的一排（座位条、组军底栏）：放旁边会盖住同一排的邻居，上面放得下就放正上方。
    const above = rect.top - 12 - h;
    if (!pinned && middle + h > window.innerHeight - 8 && above >= 8) setAt({ left: inside(rect.left), top: above });
    else setAt({ left: beside, top: Math.max(8, Math.min(middle, window.innerHeight - h - 8)) });
  }, [rect]);
  // 悬停的那块在鼠标底下被重画掉时，浏览器不发“离开”，放大层会一直盖在地图上：鼠标出了那块的范围就收，再悬停（换了 rect）才重开。
  const [gone, setGone] = useState<DOMRect | null>(null);
  useEffect(() => {
    if (pinned) return;
    const onMove = (e: PointerEvent) => {
      if (e.clientX < rect.left - 1 || e.clientX > rect.right + 1 || e.clientY < rect.top - 1 || e.clientY > rect.bottom + 1) setGone(rect);
    };
    document.addEventListener("pointermove", onMove);
    return () => document.removeEventListener("pointermove", onMove);
  }, [rect, pinned]);
  if (gone === rect) return null;
  // 挂到 body 上：检视面板这类带毛玻璃（backdrop-filter）的祖先会让 fixed 定位跟着它走。
  return createPortal(
    <div ref={ref} className={pinned ? "peek pinned" : "peek"} style={{ ...at, width }}>
      {children}
    </div>,
    document.body,
  );
}

/** 放大层下面的中文译文：中文名（原名小字）和中文说明，extra 接在说明后面（单位的涌动）。都没有就不画。 */
export function ZhNote({ name, nameZh, text, extra }: { name: string; nameZh?: string | null; text?: string | null; extra?: ReactNode }) {
  const zh = nameZh?.trim();
  const body = text?.trim();
  if (!zh && !body && !extra) return null;
  return (
    <div className="peek-zh">
      {zh && (
        <header>
          <strong>{zh}</strong>
          {zh !== name && <small>{name}</small>}
        </header>
      )}
      {body && <p>{body}</p>}
      {extra}
    </div>
  );
}

/** 单位放大层：有卡面牌（部署卡）用它的图，没有用单位图；下面是中文译文和涌动。什么都没有时不弹。 */
export function UnitPeek({ unit, seat, rect, art }: { unit: UnitDef; seat: Owner; rect: DOMRect; art?: string | null }) {
  const img = art ?? unit.image;
  if (!img && !unit.nameZh?.trim() && !unit.textZh?.trim() && !unit.surges?.length) return null;
  return (
    <Peek rect={rect} width={300}>
      {img && (
        <div className={`unit-peek ${seat}`}>
          <img src={assetUrl(img)} alt="" />
        </div>
      )}
      <ZhNote name={unit.name} nameZh={unit.nameZh} text={unit.textZh} extra={unit.surges?.length ? <UnitSurges surges={unit.surges} /> : null} />
    </Peek>
  );
}

/** 放大层画出来的几项（卡图、名字、中文说明、涌动）一样，就算同一面。 */
const sameFace = (a: UnitDef, b: UnitDef) =>
  a.image === b.image && a.cardId === b.cardId && a.name === b.name && a.nameZh === b.nameZh && a.textZh === b.textZh && a.surges === b.surges;

/**
 * 点开的大图：再点同一处、点别处或按 Esc 关掉。触屏没有悬停，靠点开看。
 * 触发元素带 data-pin，点它不算“点别处”，由它自己的点击来开关。
 * Esc 在捕获阶段先收下并拦住：外面的弹层（建战役、桌面上的选目标）也按 Esc 关，不拦的话一下全关。
 */
export function usePinned<T>() {
  const [pinned, setPinned] = useState<T | null>(null);
  useEffect(() => {
    if (pinned === null) return;
    const onDown = (e: PointerEvent) => {
      const t = e.target instanceof Element ? e.target : null;
      if (t?.closest(".peek.pinned, [data-pin]")) return;
      setPinned(null);
    };
    const onKey = (e: KeyboardEvent) => {
      if (e.key !== "Escape") return;
      e.stopPropagation();
      setPinned(null);
    };
    document.addEventListener("pointerdown", onDown);
    window.addEventListener("keydown", onKey, true);
    return () => {
      document.removeEventListener("pointerdown", onDown);
      window.removeEventListener("keydown", onKey, true);
    };
  }, [pinned]);
  return [pinned, setPinned] as const;
}

/** 卡图小样：点开按原图的像素宽放大（不拉伸发虚，屏幕窄就收进屏幕），再点、点别处或 Esc 收起。 */
export function ZoomArt({ src, className, seat = "p2" }: { src: string; className: string; seat?: Owner }) {
  const [zoom, setZoom] = usePinned<{ rect: DOMRect; width: number }>();
  return (
    <>
      <button
        className={className}
        data-pin
        title="看原图"
        onClick={(e) => setZoom(zoom ? null : { rect: e.currentTarget.getBoundingClientRect(), width: e.currentTarget.querySelector("img")?.naturalWidth || 560 })}
      >
        <img src={assetUrl(src)} alt="" draggable={false} />
      </button>
      {zoom && (
        <Peek rect={zoom.rect} width={Math.min(zoom.width, 720, window.innerWidth - 16)} pinned>
          <div className={`unit-peek ${seat}`}>
            <img src={assetUrl(src)} alt="" />
          </div>
        </Peek>
      )}
    </>
  );
}

/** 悬停哪个单位就放大哪个：返回放大层状态和要挂到触发元素上的事件。给了内容包就按 cardId 放卡面牌的图。 */
export function useUnitPeek(pkg?: ContentPackage) {
  const [peek, setPeek] = useState<{ key: string; unit: UnitDef; seat: Owner; rect: DOMRect } | null>(null);
  // 每次渲染时触发元素按当前这一面登记（负伤的英雄是负伤面）。
  const latest = useRef(new Map<string, UnitDef>());
  const bind = (unit: UnitDef | undefined, seat: Owner) => {
    if (!unit) return {};
    const key = `${seat}:${unit.id}`;
    latest.current.set(key, unit);
    return {
      onMouseEnter: (e: React.MouseEvent<HTMLElement>) => setPeek({ key, unit, seat, rect: e.currentTarget.getBoundingClientRect() }),
      onMouseLeave: () => setPeek(null),
    };
  };
  // 鼠标停着不动时对面确认了负伤（或撤销了），这一面换了：放大层跟着换，不再一直显示移入那一刻的旧面（审计 TAU-105）。
  // 触发元素是子组件，登记发生在这次渲染的子组件里，所以放到 layout effect 里比较；只比画出来的几项，同一面不重设，不会来回渲染。
  useLayoutEffect(() => {
    const now = peek && latest.current.get(peek.key);
    if (peek && now && !sameFace(now, peek.unit)) setPeek({ ...peek, unit: now });
  });
  const layer = peek && <UnitPeek unit={peek.unit} seat={peek.seat} rect={peek.rect} art={pkg && cardImage(peek.unit, pkg)} />;
  return { bind, layer };
}
