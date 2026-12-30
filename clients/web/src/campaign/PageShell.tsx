// 战役各屏（升级、商店、选关、结算、整备）的“指挥舱”外壳：正上一句话，正下一块机壳底座，主键总在底座右边。
// 样式在 bridge-pages.css，只在 html[data-pages="bridge"] 下生效，由外壳自己标上；哪几屏用新画面见 table/skin.ts。

import type { ButtonHTMLAttributes, ReactNode, Ref } from "react";
import type { Seat } from "../api/types";
import { usePageMark } from "../table/skin";
import "./bridge-pages.css";

/** 底座上的按键。go 是这一步该按的那个；note 写在下面一行：花多少、差什么。 */
export function PageKey({ go, note, children, ref, ...rest }: { go?: boolean; note?: ReactNode; children: ReactNode; ref?: Ref<HTMLButtonElement> } & Omit<ButtonHTMLAttributes<HTMLButtonElement>, "type">) {
  return (
    <button {...rest} type="button" ref={ref} className={["pg-key", go && "go", rest.className].filter(Boolean).join(" ")}>
      <span>{children}</span>
      {note && <small>{note}</small>}
    </button>
  );
}

/**
 * call 是轮到谁、做什么，act 是下一步点哪里；wait 时整句转成对方的颜色。
 * left、right 是两个上角的小键，dock 是底座里的东西，没有就不摆底座。error 压在底座上沿，说刚才那一下为什么没成。
 */
export function PageShell({ name, seat, call, act, wait, left, right, dock, error, children }: {
  name: string;
  seat: Seat;
  call: string;
  act?: string | null;
  wait?: boolean;
  left?: ReactNode;
  right?: ReactNode;
  dock: ReactNode;
  error?: string | null;
  children: ReactNode;
}) {
  usePageMark();
  return (
    <main className={`pg ${name} ${seat}`}>
      <div className="pg-corner">{left}</div>
      <header className={wait ? "pg-line wait" : "pg-line"} aria-live="polite">
        <strong>{call}</strong>
        {act && <span>{act}</span>}
      </header>
      <div className="pg-corner right">{right}</div>
      <div className="pg-body">{children}</div>
      {(dock || error) && (
        <footer className="pg-dock">
          {error && (
            <p className="pg-error" role="alert">
              {error}
            </p>
          )}
          {dock && <div className="pg-plate">{dock}</div>}
        </footer>
      )}
    </main>
  );
}
