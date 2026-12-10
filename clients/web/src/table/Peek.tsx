import { useLayoutEffect, useRef, useState, type ReactNode } from "react";
import { createPortal } from "react-dom";
import { assetUrl } from "../api/rest";
import type { Owner, UnitDef } from "../api/types";

/**
 * 悬停放大层：贴在被悬停元素旁边，往屏幕中间那一侧弹出。
 * 高度随中文说明长短变化，先按顶端对齐画一次，量出实际高度后再收进屏幕里。
 */
export function Peek({ rect, width, children }: { rect: DOMRect; width: number; children: ReactNode }) {
  const ref = useRef<HTMLDivElement>(null);
  const toRight = rect.left + rect.width / 2 < window.innerWidth / 2;
  const left = toRight ? rect.right + 12 : rect.left - 12 - width;
  const [top, setTop] = useState(rect.top);
  useLayoutEffect(() => {
    const h = ref.current?.offsetHeight ?? 0;
    setTop(Math.max(8, Math.min(rect.top + rect.height / 2 - h / 2, window.innerHeight - h - 8)));
  }, [rect]);
  // 挂到 body 上：检视面板这类带毛玻璃（backdrop-filter）的祖先会让 fixed 定位跟着它走。
  return createPortal(
    <div ref={ref} className="peek" style={{ left, top, width }}>
      {children}
    </div>,
    document.body,
  );
}

/** 放大层下面的中文译文：中文名（原名小字）和中文说明。都没有就不画。 */
export function ZhNote({ name, nameZh, text }: { name: string; nameZh?: string | null; text?: string | null }) {
  const zh = nameZh?.trim();
  const body = text?.trim();
  if (!zh && !body) return null;
  return (
    <div className="peek-zh">
      {zh && (
        <header>
          <strong>{zh}</strong>
          {zh !== name && <small>{name}</small>}
        </header>
      )}
      {body && <p>{body}</p>}
    </div>
  );
}

/** 单位放大层：单位卡图（玩家导入的部署卡）加中文译文。没图也没中文时不弹。 */
export function UnitPeek({ unit, seat, rect }: { unit: UnitDef; seat: Owner; rect: DOMRect }) {
  if (!unit.image && !unit.nameZh?.trim() && !unit.textZh?.trim()) return null;
  return (
    <Peek rect={rect} width={300}>
      {unit.image && (
        <div className={`unit-peek ${seat}`}>
          <img src={assetUrl(unit.image)} alt="" />
        </div>
      )}
      <ZhNote name={unit.name} nameZh={unit.nameZh} text={unit.textZh} />
    </Peek>
  );
}

/** 悬停哪个单位就放大哪个：返回放大层状态和要挂到触发元素上的事件。 */
export function useUnitPeek() {
  const [peek, setPeek] = useState<{ unit: UnitDef; seat: Owner; rect: DOMRect } | null>(null);
  const bind = (unit: UnitDef | undefined, seat: Owner) =>
    unit
      ? {
          onMouseEnter: (e: React.MouseEvent<HTMLElement>) => setPeek({ unit, seat, rect: e.currentTarget.getBoundingClientRect() }),
          onMouseLeave: () => setPeek(null),
        }
      : {};
  const layer = peek && <UnitPeek unit={peek.unit} seat={peek.seat} rect={peek.rect} />;
  return { bind, layer };
}
