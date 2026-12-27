import { useEffect, useRef } from "react";

/** 弹层开着时，点到 ref 那块外面或按 Esc 就收起。返回的 ref 挂在按钮和弹层共同的外框上。 */
export function useDismiss<T extends HTMLElement>(open: boolean, close: () => void) {
  const ref = useRef<T>(null);
  const done = useRef(close);
  done.current = close;
  useEffect(() => {
    if (!open) return;
    const away = (e: PointerEvent) => {
      if (!ref.current?.contains(e.target as Node)) done.current();
    };
    const esc = (e: KeyboardEvent) => {
      if (e.key === "Escape") done.current();
    };
    document.addEventListener("pointerdown", away);
    document.addEventListener("keydown", esc);
    return () => {
      document.removeEventListener("pointerdown", away);
      document.removeEventListener("keydown", esc);
    };
  }, [open]);
  return ref;
}
