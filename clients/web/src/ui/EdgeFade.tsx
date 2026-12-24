import { useCallback, useRef, useState, type ReactNode } from "react";

/**
 * 横着滚的一排放不下时，量出被截断的是哪一边（"left" | "right" | "both" | ""），配合 .edge-fade 让那一边淡出。
 * macOS 的滚动条不滚就不显示，截掉半张卡很容易漏看。
 * 返回回调 ref：元素换了、里面加减了卡、窗口变了都会重新量。
 */
export function useEdgeFade<T extends HTMLElement>() {
  const [more, setMore] = useState("");
  const stop = useRef<(() => void) | null>(null);
  const ref = useCallback((box: T | null) => {
    stop.current?.();
    stop.current = null;
    if (!box) return;
    const update = () => {
      const left = box.scrollLeft > 2;
      const right = box.scrollLeft + box.clientWidth < box.scrollWidth - 2;
      setMore(left && right ? "both" : left ? "left" : right ? "right" : "");
    };
    const ro = new ResizeObserver(update);
    const watch = () => {
      ro.disconnect();
      ro.observe(box);
      for (const c of box.children) ro.observe(c);
      update();
    };
    const mo = new MutationObserver(watch);
    mo.observe(box, { childList: true });
    box.addEventListener("scroll", update, { passive: true });
    watch();
    stop.current = () => {
      ro.disconnect();
      mo.disconnect();
      box.removeEventListener("scroll", update);
    };
  }, []);
  return [ref, more] as const;
}

/** 带截断淡出的横排列表，给在 map 里渲染、不方便直接用 hook 的地方。 */
export function FadeList({ className, children }: { className: string; children: ReactNode }) {
  const [ref, more] = useEdgeFade<HTMLUListElement>();
  return (
    <ul className={`${className} edge-fade`} ref={ref} data-more={more || undefined}>
      {children}
    </ul>
  );
}
