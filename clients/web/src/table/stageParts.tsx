import type { ReactNode } from "react";
import { assetUrl } from "../api/rest";
import type { DieDef } from "../api/types";
import { IconHeart } from "../ui/icons";
import { useReveal } from "../ui/reveal";
import { dieShort, type Combatant, type Extra } from "./attackPlan";
import { FaceView, faceText, isLight } from "./DicePanel";
import { zhName } from "./labels";
import "./stage.css";

/** 攻击面板里一方的头像：图、剩余生命，边上一条阵营色。 */
export function Portrait({ who }: { who: Combatant }) {
  return (
    <span className={`duel-art ${who.seat ?? "neutral"}`} style={who.color ? { ["--seat" as string]: who.color } : undefined}>
      {who.image ? <img src={assetUrl(who.image)} alt="" /> : <b>{who.name.slice(0, 1)}</b>}
      <span className="duel-life" title="生命">
        <IconHeart size={11} />
        {who.left}
        <i>/{who.max}</i>
      </span>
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

/** 多出来的骰子和固定加成，写明是谁给的。 */
export function Extras({ items, dice }: { items: Extra[]; dice: DieDef[] }) {
  if (!items.length) return null;
  return (
    <ul className="duel-extras">
      {items.map((x) => {
        const def = dice.find((d) => d.id === x.dieId);
        return (
          <li key={x.key}>
            {def && <i className="duel-swatch" style={{ background: def.color }} title={zhName(def)} />}
            {x.count > 1 && `${x.count} 颗，`}
            {x.text}
          </li>
        );
      })}
    </ul>
  );
}

/** 四行里的一行：左边说是哪一步，中间说明，右边是结果。确认和战斗过程用同一套，前后能对着看。 */
export function StageRow({ name, value, tone, children }: { name: string; value?: ReactNode; tone?: "good" | "bad"; children?: ReactNode }) {
  return (
    <div className="duel-row">
      <span className="duel-k">{name}</span>
      <div className="duel-m">{children}</div>
      <div className={["duel-v", tone].filter(Boolean).join(" ")}>{value}</div>
    </div>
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
