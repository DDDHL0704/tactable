import { useEffect, useLayoutEffect, useMemo, useRef, useState, type CSSProperties, type ReactNode } from "react";
import { createPortal } from "react-dom";
import { assetUrl } from "../api/rest";
import type { ContentPackage, Owner } from "../api/types";
import { finger } from "../ui/finger";
import { cardImage, UnitSurges } from "./UnitStats";
import { surgeSets, type Face } from "./weapons";

type Size = { w: number; h: number };

/** 手指在大图上挪出这么多像素才算滑动。有的手机轻点时也会报一点挪动，当成滑动就先把图收了，那一下会落到底下的牌上。 */
const SLIDE_PX = 10;

/** 窗口大小，转屏、缩窗口时跟着变。 */
function useWindowSize(): Size {
  const [size, setSize] = useState({ w: window.innerWidth, h: window.innerHeight });
  useEffect(() => {
    const onResize = () => setSize({ w: window.innerWidth, h: window.innerHeight });
    window.addEventListener("resize", onResize);
    return () => window.removeEventListener("resize", onResize);
  }, []);
  return size;
}

/**
 * 放大层多宽、最多多高。held 是点开的（不是鼠标悬停）：手机横屏（高度不到 500）改成左图右文，wide 是并排时的宽度；
 * 太窄排不下两列的照旧上下排。矮屏上大图会占满高度，旁边至少留出一条，点那里能关掉。
 * over 是上下排比屏幕还高：鼠标悬停的滚不了，也改成并排。
 */
export function peekBox(view: Size, held: boolean, width: number, wide?: number, over = false) {
  const short = held && view.h < 500;
  const side = (short || over) && wide !== undefined && view.w >= 500;
  return { side, width: Math.min(side ? wide : width, view.w - (short ? 96 : 16)), max: view.h - 16 };
}

/** 手指在大图上滑：说明太长、正在滚着看的不收，别处滑动都收起。 */
export const scrolling = (notes: Pick<Element, "scrollHeight" | "clientHeight"> | null) => notes !== null && notes.scrollHeight > notes.clientHeight;

/** 放大层摆在哪：贴着那块往屏幕中间那一侧弹出，四边都收进屏幕。 */
export function peekAt(rect: Pick<DOMRect, "left" | "right" | "top" | "width" | "height">, width: number, height: number, view: Size, pinned: boolean) {
  const inside = (x: number) => Math.max(8, Math.min(x, view.w - width - 8));
  const middle = rect.top + rect.height / 2 - height / 2;
  // 贴着窗口底边的一排（座位条、组军底栏）：放旁边会盖住同一排的邻居，上面放得下就放正上方。
  const above = rect.top - 12 - height;
  // rect 是弹出时量的：竖屏点开再转横屏，那块可能已经在屏幕下面，底边也要收进来（RE-020）。
  if (!pinned && middle + height > view.h - 8 && above >= 8) return { left: inside(rect.left), top: Math.min(above, view.h - height - 8) };
  const toRight = rect.left + rect.width / 2 < view.w / 2;
  return { left: inside(toRight ? rect.right + 12 : rect.left - 12 - width), top: Math.max(8, Math.min(middle, view.h - height - 8)) };
}

/**
 * 悬停放大层：贴在被悬停元素旁边，往屏幕中间那一侧弹出；贴着窗口底边的放正上方。
 * 高度随中文说明长短变化，量出实际高度后再收进屏幕里；左右也收进屏幕，窄屏上不出界。
 * pinned 是点开的大图（里面有按钮）：能点，样式上和悬停的一样；比屏幕还高时在里面滚，按钮一直贴着底边。
 * 没有 pinned 的，触屏点一下也会弹出来：排法和点开的一样，长说明能滚；点它、点别处、滑动都收起，点它不会漏到底下的牌和格子。
 * onClose 是手指收起时告诉外层：滑动收起没有“鼠标移出”，外层不清掉的话，再点同一处不会重新弹。鼠标的收起照旧靠移出。
 */
export function Peek({ rect, width, wide, pinned = false, onClose, children }: { rect: DOMRect; width: number; wide?: number; pinned?: boolean; onClose?: () => void; children: ReactNode }) {
  const ref = useRef<HTMLDivElement>(null);
  const view = useWindowSize();
  // 按弹出那一刻算：开着的时候换用鼠标，排法不跟着变。
  const touch = useMemo(() => !pinned && finger.touching(), [rect, pinned]);
  const held = pinned || touch;
  // 量出来放不下的是哪一次弹出，换一张重新量。
  const [over, setOver] = useState<DOMRect | null>(null);
  const box = peekBox(view, held, width, wide, over === rect);
  const [at, setAt] = useState({ left: 0, top: 0, tall: false });
  const place = () => {
    const h = ref.current?.scrollHeight ?? 0;
    if (!held && h > box.max) setOver(rect);
    const next = { ...peekAt(rect, box.width, Math.min(h, box.max), view, pinned), tall: held && h > box.max };
    setAt((cur) => (cur.left === next.left && cur.top === next.top && cur.tall === next.tall ? cur : next));
  };
  const latest = useRef(place);
  // 每次重画都量一遍：转屏、按钮多出一行都会变高，不重摆就会有一截到屏幕外面。位置没变就不再画。
  useLayoutEffect(() => {
    latest.current = place;
    place();
  });
  // 悬停的那块在鼠标底下被重画掉时，浏览器不发“离开”，放大层会一直盖在地图上：鼠标出了那块的范围就收，再悬停（换了 rect）才重开。
  const [gone, setGone] = useState<DOMRect | null>(null);
  const close = () => {
    setGone(rect);
    if (touch) onClose?.();
  };
  useEffect(() => {
    if (pinned) return;
    // 触屏点别处没有移动，按下也算（走查 13）。
    const onAway = (e: PointerEvent) => {
      // 按在大图身上的由大图自己收（见下面的 onClick、onTouchMove）。
      if (e.target instanceof Node && ref.current?.contains(e.target)) return;
      if (e.clientX < rect.left - 1 || e.clientX > rect.right + 1 || e.clientY < rect.top - 1 || e.clientY > rect.bottom + 1) close();
    };
    document.addEventListener("pointermove", onAway);
    document.addEventListener("pointerdown", onAway);
    return () => {
      document.removeEventListener("pointermove", onAway);
      document.removeEventListener("pointerdown", onAway);
    };
  }, [rect, pinned, touch]);
  const shown = gone !== rect;
  // 手指点开的大图，点开的那一下走完才接手指：早了会把给底下那张牌的点击抢走，晚了紧接着的第二下会漏到底下（RE-018）。
  const [solid, setSolid] = useState<DOMRect | null>(null);
  useLayoutEffect(() => (touch ? finger.afterTap(() => setSolid(rect)) : undefined), [rect, touch]);
  const from = useRef({ x: 0, y: 0 });
  // 图片第一次载入完才把浮层撑高，这时没有重画：盯着浮层自己的高度，变了就再摆一次。
  useEffect(() => {
    if (!ref.current) return;
    const watch = new ResizeObserver(() => latest.current());
    watch.observe(ref.current);
    return () => watch.disconnect();
  }, [shown]);
  if (!shown) return null;
  // 挂到 body 上：检视面板这类带毛玻璃（backdrop-filter）的祖先会让 fixed 定位跟着它走。
  return createPortal(
    <div
      ref={ref}
      className={["peek", pinned && "pinned", solid === rect && "solid", box.side && "side", at.tall && "tall"].filter(Boolean).join(" ")}
      style={{ left: at.left, top: at.top, width: box.width, ...((held || box.side) && { maxHeight: box.max, "--peek-max": `${box.max}px` }) } as CSSProperties}
      {...(touch && {
        onClick: (e: React.MouseEvent) => {
          // 挂在 body 上，但 React 的事件还会冒到开它的那张牌。
          e.stopPropagation();
          close();
        },
        onTouchStart: (e: React.TouchEvent) => (from.current = { x: e.touches[0].clientX, y: e.touches[0].clientY }),
        onTouchMove: (e: React.TouchEvent) => {
          if (Math.hypot(e.touches[0].clientX - from.current.x, e.touches[0].clientY - from.current.y) < SLIDE_PX) return;
          const on = e.target as Element;
          if (!scrolling(on.closest(".peek-notes")) && !scrolling(on.closest(".peek.tall"))) close();
        },
      })}
    >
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

/** 单位放大层：有卡面牌（部署卡）用它的图，没有用单位图；下面是中文译文和涌动，手机横屏时排到右边。什么都没有时不弹。 */
export function UnitPeek({ unit, seat, rect, art, pinned, onClose }: { unit: Face; seat: Owner; rect: DOMRect; art?: string | null; pinned?: boolean; onClose?: () => void }) {
  const img = art ?? unit.image;
  const surges = surgeSets(unit).length > 0;
  if (!img && !unit.nameZh?.trim() && !unit.textZh?.trim() && !surges) return null;
  return (
    <Peek rect={rect} width={300} wide={508} pinned={pinned} onClose={onClose}>
      {img && (
        <div className={`unit-peek ${seat}`}>
          <img src={assetUrl(img)} alt="" />
        </div>
      )}
      <div className="peek-side">
        <div className="peek-notes">
          <ZhNote name={unit.name} nameZh={unit.nameZh} text={unit.textZh} extra={surges ? <UnitSurges unit={unit} /> : null} />
        </div>
      </div>
    </Peek>
  );
}

/** 放大层画出来的几项（卡图、名字、中文说明、涌动）一样，就算同一面。武器每次渲染都新拼一份，按内容比。 */
const sameFace = (a: Face, b: Face) =>
  a.image === b.image &&
  a.cardId === b.cardId &&
  a.name === b.name &&
  a.nameZh === b.nameZh &&
  a.textZh === b.textZh &&
  a.surges === b.surges &&
  JSON.stringify(a.weapons) === JSON.stringify(b.weapons);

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
        <Peek rect={zoom.rect} width={Math.min(zoom.width, 720)} pinned>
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
  const [peek, setPeek] = useState<{ key: string; unit: Face; seat: Owner; rect: DOMRect } | null>(null);
  // 每次渲染时触发元素按当前这一面登记（负伤的英雄是负伤面）。
  const latest = useRef(new Map<string, Face>());
  const bind = (unit: Face | undefined, seat: Owner) => {
    if (!unit) return {};
    const key = `${seat}:${unit.id}`;
    latest.current.set(key, unit);
    const show = (e: React.MouseEvent<HTMLElement>) => setPeek({ key, unit, seat, rect: e.currentTarget.getBoundingClientRect() });
    return {
      onMouseEnter: show,
      // 手指滑动收起后再点同一处，浏览器不再报移入，只报一次移动。
      onMouseMove: (e: React.MouseEvent<HTMLElement>) => peek?.key !== key && show(e),
      onMouseLeave: () => setPeek(null),
    };
  };
  // 鼠标停着不动时对面确认了负伤（或撤销了），这一面换了：放大层跟着换，不再一直显示移入那一刻的旧面（审计 TAU-105）。
  // 触发元素是子组件，登记发生在这次渲染的子组件里，所以放到 layout effect 里比较；只比画出来的几项，同一面不重设，不会来回渲染。
  useLayoutEffect(() => {
    const now = peek && latest.current.get(peek.key);
    if (peek && now && !sameFace(now, peek.unit)) setPeek({ ...peek, unit: now });
  });
  const layer = peek && <UnitPeek unit={peek.unit} seat={peek.seat} rect={peek.rect} art={pkg && cardImage(peek.unit, pkg)} onClose={() => setPeek(null)} />;
  return { bind, layer };
}
