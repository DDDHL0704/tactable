import { useRef, type ReactNode } from "react";
import { assetUrl } from "../api/rest";
import type { DieDef } from "../api/types";

/** 整数输入：清空时先不改值，离开输入框再恢复显示。 */
export function Num(p: { value: number; onChange: (v: number) => void; min?: number; max?: number; title?: string; wide?: boolean }) {
  return (
    <input
      className={p.wide ? "num wide" : "num"}
      type="number"
      title={p.title}
      value={p.value}
      min={p.min ?? 0}
      max={p.max}
      onChange={(e) => {
        const v = Math.trunc(Number(e.target.value));
        if (e.target.value === "" || Number.isNaN(v)) return;
        p.onChange(Math.min(p.max ?? Infinity, Math.max(p.min ?? 0, v)));
      }}
    />
  );
}

export function Seg<T extends string | null>(p: { value: T; options: [T, ReactNode][]; onChange: (v: T) => void }) {
  return (
    <div className="segmented">
      {p.options.map(([v, label]) => (
        <button key={String(v)} className={p.value === v ? "on" : ""} onClick={() => p.onChange(v)}>
          {label}
        </button>
      ))}
    </div>
  );
}

/** 一行字段：左边短名，右边控件。只在控件本身看不出含义时用。 */
export function Row({ label, children }: { label: ReactNode; children: ReactNode }) {
  return (
    <label className="ed-row">
      <span>{label}</span>
      <div>{children}</div>
    </label>
  );
}

/** 骰池：已选的骰子点一下去掉，下面的候选点一下加一颗（同一种可以加多颗）。 */
export function DicePicker({ dice, value, onChange }: { dice: DieDef[]; value: string[]; onChange: (v: string[]) => void }) {
  const byId = new Map(dice.map((d) => [d.id, d]));
  return (
    <div className="dice-picker">
      <div className="dice-chosen">
        {value.map((id, i) => {
          const d = byId.get(id);
          return (
            <button key={i} className="die-chip" style={{ ["--die" as string]: d?.color ?? "#888" }} title="去掉" onClick={() => onChange(value.filter((_, j) => j !== i))}>
              {d?.name ?? id}
            </button>
          );
        })}
      </div>
      <div className="dice-options">
        {dice.map((d) => (
          <button key={d.id} className="die-add" style={{ ["--die" as string]: d.color }} onClick={() => onChange([...value, d.id])}>
            +{d.name}
          </button>
        ))}
      </div>
    </div>
  );
}

/** 大图预览，点一下换图。 */
export function ImageBox(p: { assetId: string | null | undefined; onReplace: (file: File) => void; aspect?: string; grid?: { w: number; h: number } }) {
  const input = useRef<HTMLInputElement>(null);
  return (
    <div className="ed-image" style={{ aspectRatio: p.aspect }} onClick={() => input.current?.click()} title="换图">
      {p.assetId ? <img src={assetUrl(p.assetId)} alt="" /> : <span>+</span>}
      {p.grid && p.assetId && (
        <i
          className="ed-image-grid"
          style={{ backgroundSize: `calc(100% / ${p.grid.w}) calc(100% / ${p.grid.h})` }}
        />
      )}
      <input
        ref={input}
        type="file"
        accept="image/png,image/jpeg,image/gif,image/webp"
        hidden
        onChange={(e) => {
          const f = e.target.files?.[0];
          if (f) p.onReplace(f);
          e.target.value = "";
        }}
      />
    </div>
  );
}
