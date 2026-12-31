import { useEffect, useRef, type ReactNode, type RefObject } from "react";
import { assetUrl } from "../api/rest";
import type { DieDef } from "../api/types";
import { IconHeart } from "../ui/icons";
import { useReveal } from "../ui/reveal";
import { dieShort, type BlockPart, type Combatant, type Extra } from "./attackPlan";
import type { Term } from "./battle";
import { FaceView, faceText, isLight } from "./DicePanel";
import { Glyph } from "./glyphs";
import { zhName } from "./labels";
import { SurgeIcon } from "./UnitStats";
import "./stage.css";

/** 攻击面板里一方的头像：图、剩余生命，边上一条阵营色。 */
export function Portrait({ who }: { who: Combatant }) {
  return (
    <span className={`duel-art ${who.seat ?? "neutral"}`} style={who.color ? { ["--seat" as string]: who.color } : undefined}>
      {who.image ? <img src={assetUrl(who.image)} alt="" /> : <b>{who.name.slice(0, 1)}</b>}
      {who.max > 0 && (
        <span className="duel-life" title="生命">
          <IconHeart size={11} />
          {who.left}
          <i>/{who.max}</i>
        </span>
      )}
    </span>
  );
}

const dieStyle = (def: DieDef | undefined) => ({ ["--die" as string]: def?.color ?? "#777" });
const dieClass = (def: DieDef | undefined) => (isLight(def?.color) ? "duel-die light" : "duel-die");

/** 还没掷的一颗骰子：方块里写颜色。指着它（触屏点一下）列出六个面，没玩过的人也看得出大概能掷出什么。 */
export function PoolDie({ def }: { def: DieDef | undefined }) {
  const [shown, bind] = useReveal(true);
  return (
    <span className="duel-die-box" {...bind}>
      <span className={dieClass(def)} style={dieStyle(def)} role="img" aria-label={def ? zhName(def) : "骰子"}>
        {dieShort(def)}
      </span>
      {shown && def && (
        <span className="duel-faces" role="tooltip">
          {def.faces.map((face, i) => (
            <span key={i} className={isLight(def.color) ? "die-face light" : "die-face"} style={dieStyle(def)} title={faceText(face)}>
              <span className="die-symbols">
                <FaceView face={face} />
              </span>
            </span>
          ))}
        </span>
      )}
    </span>
  );
}

/** 挑骰子时能点的一颗；没有 def 是还没挑的空位。 */
export function PickDie({ def, label, disabled, onClick }: { def?: DieDef; label: string; disabled?: boolean; onClick?: () => void }) {
  return (
    <button type="button" className={def ? dieClass(def) : "duel-die empty"} style={dieStyle(def)} aria-label={label} title={label} disabled={disabled} onClick={onClick}>
      {def && dieShort(def)}
    </button>
  );
}

/** 多出来的骰子、固定加成和被拿掉的骰子，写明是谁给的、谁拿的。 */
export function Extras({ items, dice }: { items: Extra[]; dice: DieDef[] }) {
  if (!items.length) return null;
  return (
    <ul className="duel-extras">
      {items.map((x) => {
        const def = dice.find((d) => d.id === x.dieId);
        return (
          <li key={x.key}>
            {x.gone ? (
              <>
                −{x.count}
                <span className={`${dieClass(def)} gone`} style={dieStyle(def)}>
                  {def ? zhName(def) : "骰子"}
                </span>
                {x.text}
              </>
            ) : (
              <>
                {def && <i className="duel-swatch" style={{ background: def.color }} title={zhName(def)} />}
                {x.count > 1 && `${x.count} 颗，`}
                {x.text}
              </>
            )}
          </li>
        );
      })}
    </ul>
  );
}

/** 四行里的一行：左边说是哪一步，中间说明，右边是结果。确认和战斗过程用同一套，前后能对着看。 */
export function StageRow({ name, value, tone, shown, children }: { name: string; value?: ReactNode; tone?: "good" | "bad"; /** 过程面板里演到这一行没有；确认面板不分步，不给。 */ shown?: boolean; children?: ReactNode }) {
  return (
    <div className={shown ? "duel-row in" : "duel-row"}>
      <span className="duel-k">{name}</span>
      <div className="duel-m">{children}</div>
      <div className={["duel-v", tone].filter(Boolean).join(" ")}>{value}</div>
    </div>
  );
}

/** 固定加的格挡从哪来，写在挨打那张牌上。是哪枚守卫给的，指着（手机上点）它，地图上那一枚就亮起来。 */
export function BlockFrom({ parts, onPoint }: { parts: BlockPart[]; onPoint: (figureIds: string[] | null) => void }) {
  // 收起画面时鼠标不会再“移开”，正亮着的一起放下。
  const lit = useRef(false);
  const point = (ids: string[] | null) => {
    lit.current = ids !== null;
    onPoint(ids);
  };
  useEffect(() => () => void (lit.current && onPoint(null)), []);
  if (!parts.length) return null;
  return (
    <span className="bt-from">
      {parts.map((b, i) => {
        const body = (
          <>
            <Glyph kind="block" />
            <b>
              {b.amount > 0 ? "+" : "−"}
              {Math.abs(b.amount)}
            </b>
            {b.text}
          </>
        );
        if (!b.figures.length) return <span key={i}>{body}</span>;
        const show = () => point(b.figures);
        return (
          <button
            key={i}
            type="button"
            onMouseEnter={show}
            onFocus={show}
            onMouseLeave={() => point(null)}
            onBlur={() => point(null)}
            onClick={(e) => {
              // 过程面板里点哪儿都算“看下一步”，这一下不是。
              e.stopPropagation();
              show();
            }}
          >
            {body}
          </button>
        );
      })}
    </span>
  );
}

/** 折起来的几句：点一下就地展开，再点收起。 */
export function MoreKey({ more, open, onToggle }: { more: number; open: boolean; onToggle: (open: boolean) => void }) {
  return (
    <button
      type="button"
      className="more-key"
      aria-expanded={open}
      onClick={(e) => {
        // 过程面板里点哪儿都算“看下一步”，这一下不是。
        e.stopPropagation();
        onToggle(!open);
      }}
    >
      {open ? "收起" : `还有 ${more} 条`}
    </button>
  );
}

/** 算式：一项一项排开，后面写是什么。 */
export function Sum({ terms }: { terms: Term[] }) {
  return (
    <span className="duel-sum">
      {terms.map((t, i) => (
        <span key={i}>
          {t.sign && <i>{t.sign}</i>}
          <b>{t.n}</b>
          {t.text}
        </span>
      ))}
    </span>
  );
}

/** 要几个成功就排几个空位，有了的点亮。 */
export function Pips({ need, have }: { need: number; have: number }) {
  return (
    <span className="duel-pips" role="img" aria-label={`要 ${need} 个，有 ${have} 个`}>
      {Array.from({ length: need }, (_, i) => (
        <i key={i} className={i < have ? "on" : undefined}>
          <SurgeIcon />
        </i>
      ))}
    </span>
  );
}

/** 目标的生命条。after 是打完平均还剩多少，少掉的那段画斜纹。 */
export function LifeBar({ left, max, after }: { left: number; max: number; after?: number }) {
  const pct = (n: number) => `${max > 0 ? Math.min(100, Math.max(0, (n / max) * 100)) : 0}%`;
  const keep = after ?? left;
  return (
    <span className={`duel-bar ${left / max > 0.6 ? "high" : left / max > 0.3 ? "mid" : "low"}`} aria-hidden>
      <i className="lose" style={{ width: pct(left) }} />
      <i className="keep" style={{ width: pct(keep) }} />
    </span>
  );
}

/** 面板正中间是不是被别的窗口盖住了。 */
export function covered(box: HTMLElement | null) {
  if (!box) return false;
  const r = box.getBoundingClientRect();
  const top = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2);
  return top !== null && !box.contains(top);
}

/** Tab 在面板里转圈，不跑到后面的桌面上。 */
function keepInside(box: HTMLElement | null, e: KeyboardEvent) {
  const stops = [...(box?.querySelectorAll<HTMLElement>("button:not(:disabled), input, summary") ?? [])];
  const at = stops.indexOf(document.activeElement as HTMLElement);
  if (!stops.length) return;
  const next = e.shiftKey ? (at <= 0 ? stops.length - 1 : at - 1) : at === stops.length - 1 ? 0 : at + 1;
  e.preventDefault();
  stops[next].focus();
}

/**
 * 攻击面板的键盘：回车走主按钮（main 那个），Esc 退一步。在捕获阶段截住，桌面自己的 Esc 会把选目标也一起取消。
 */
export function useDuelKeys(panel: RefObject<HTMLElement | null>, main: RefObject<HTMLElement | null>, on: { enter: () => void; escape: () => void }) {
  const keys = useRef(on);
  keys.current = on;
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      const box = panel.current;
      if (!box) return;
      const focused = document.activeElement;
      // 剧情、设置这些窗口盖在上面时按键归它们，别让回车点到底下的主按钮。
      if (covered(box)) {
        if ((e.key === "Enter" || e.key === " ") && box.contains(focused)) e.preventDefault();
        return;
      }
      if (e.key === "Escape") {
        e.preventDefault();
        e.stopImmediatePropagation();
        return keys.current.escape();
      }
      if (e.key === "Tab") return keepInside(box, e);
      if (e.key !== "Enter") return;
      // 用键盘点目标时手指还按着回车，连发的不算。
      if (e.repeat) return e.preventDefault();
      // 停在别的按钮上（换武器、挑骰子、花电）时，回车就是点那个按钮。
      if (focused instanceof HTMLElement && focused !== main.current && focused !== box && box.contains(focused)) return;
      e.preventDefault();
      keys.current.enter();
    };
    window.addEventListener("keydown", onKey, true);
    return () => window.removeEventListener("keydown", onKey, true);
  }, []);
}
