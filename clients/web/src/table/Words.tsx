// 游戏里的词点一下给一句话：第一次见“疲劳”“横置”时不用离开桌面去翻规则。

import { createContext, useContext, useState, type CSSProperties, type ReactNode } from "react";
import { createPortal } from "react-dom";
import type { ConditionDef } from "../api/types";
import { useDismiss } from "../ui/dismiss";
import { conditionTip, TERMS, zhName } from "./labels";

/** 内容包里的状态，Words 要认它们的名字。没给的地方只认 TERMS。 */
export const Statuses = createContext<readonly ConditionDef[]>([]);

/** 和 .term-tip 的宽度一致，靠右边的词往左让。 */
const WIDE = 260;

export function Word({ tip, label, className, style, children }: { tip: string; /** 里面只有图标时读出来的名字。 */ label?: string; className?: string; style?: CSSProperties; children: ReactNode }) {
  const [at, setAt] = useState<CSSProperties | null>(null);
  const box = useDismiss<HTMLButtonElement>(at !== null, () => setAt(null));
  return (
    <>
      <button
        ref={box}
        type="button"
        className={className ? `term ${className}` : "term"}
        style={style}
        title={at ? undefined : tip}
        aria-label={label}
        aria-expanded={at !== null}
        onClick={(e) => {
          // 过程面板里点哪儿都算“看下一步”，这一下不是。
          e.stopPropagation();
          const r = e.currentTarget.getBoundingClientRect();
          const left = Math.max(12, Math.min(r.left, window.innerWidth - WIDE - 12));
          setAt(at ? null : r.top > window.innerHeight / 2 ? { left, bottom: window.innerHeight - r.top + 8 } : { left, top: r.bottom + 8 });
        }}
      >
        {children}
      </button>
      {at &&
        createPortal(
          <span className="term-tip" role="status" style={at}>
            {tip}
          </span>,
          document.body,
        )}
    </>
  );
}

/** “距离”“电”在牌面和战报里太常见，又常是别的意思，不自动标，只挂在骰子的标记上。 */
const IN_TEXT = Object.entries(TERMS).filter(([w]) => w !== "电" && w !== "距离");

/** 状态名是内容包里写的，可能带“+”“（”这类在正则里另有意思的字。 */
const literal = (w: string) => w.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");

type Book = { tips: Map<string, string>; split: RegExp };
const books = new WeakMap<readonly ConditionDef[], Book>();
/** 认哪些词、每个词怎么说。战报一行一段，同一份内容包只备一次。 */
function bookOf(statuses: readonly ConditionDef[]): Book {
  let book = books.get(statuses);
  if (!book) {
    const tips = new Map<string, string>([...IN_TEXT, ...statuses.filter((c) => c.category).map((c) => [zhName(c), conditionTip(c, true)] as const)]);
    books.set(statuses, (book = { tips, split: new RegExp(`(${[...tips.keys()].map(literal).join("|")})`) }));
  }
  return book;
}

/** 一段话里认得的词可以点，每个词只标第一次出现的。不能放在按钮里。 */
export function Words({ children: text }: { children: string }) {
  const { tips, split } = bookOf(useContext(Statuses));
  const seen = new Set<string>();
  return text.split(split).map((s, i) =>
    i % 2 && !seen.has(s) && seen.add(s) ? (
      <Word key={i} tip={tips.get(s)!}>
        {s}
      </Word>
    ) : (
      s
    ),
  );
}
