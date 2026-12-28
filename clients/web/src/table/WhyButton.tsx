// 灰着的按钮也点得动：点一下在它下面写出为什么不能用。原因以前只在悬停提示里，手机上看不到。

import { useState, type ReactNode } from "react";
import { useDismiss } from "../ui/dismiss";

export function WhyButton({ on, reason, title, className, onClick, children }: { on: boolean; reason?: string | null; title?: string; className?: string; onClick: () => void; children: ReactNode }) {
  // 往哪边展开：屏幕右半边的按钮往左展开，字不会被挤出屏幕。
  const [open, setOpen] = useState<"" | "left" | "right">("");
  const box = useDismiss<HTMLSpanElement>(open !== "", () => setOpen(""));
  // 能用、或者没有原因可写的，就是普通按钮。
  if (on || !reason)
    return (
      <button className={className} disabled={!on} title={title} onClick={onClick}>
        {children}
      </button>
    );
  return (
    <span className="why-box" ref={box}>
      <button
        className={className}
        aria-disabled
        aria-expanded={open !== ""}
        title={open ? undefined : reason}
        onClick={(e) => setOpen(open ? "" : e.currentTarget.getBoundingClientRect().left > window.innerWidth / 2 ? "left" : "right")}
      >
        {children}
      </button>
      {open && (
        <span className={`why ${open}`} role="status">
          {reason}
        </span>
      )}
    </span>
  );
}
