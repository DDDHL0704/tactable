// 手机上的详情：从屏幕底部升起，先盖住自己的牌区，地图和状态条留在上面照常能点；往下一划就收走。

import { useLayoutEffect, useRef, type ReactNode } from "react";
import { createPortal } from "react-dom";

/**
 * 划走靠浏览器自己的滚动：详情上面垫一屏空白，开出来时滚到底，手指往下划就滚回空白处，到头就关。
 * 内容比屏幕长时照常滚着看，不用另算手势。挂在 body 上：地图是尺寸容器，在它里面 fixed 定位会跟着它走。
 */
export function DetailSheet({ children, onClose }: { children: ReactNode; onClose: () => void }) {
  const ref = useRef<HTMLDivElement>(null);
  useLayoutEffect(() => {
    const el = ref.current!;
    const body = el.lastElementChild as HTMLElement;
    // 比屏幕高的从头看起，矮的贴着屏幕底。
    el.scrollTop = Math.min(body.offsetHeight, el.clientHeight);
  }, []);
  return createPortal(
    <div className="detail-sheet" ref={ref} onScroll={(e) => e.currentTarget.scrollTop <= 2 && onClose()}>
      <div className="detail-sheet-gap" />
      <div className="detail-sheet-body">{children}</div>
    </div>,
    document.body,
  );
}
