import { lazy, Suspense, useRef, useState, type ReactNode } from "react";
import { assetUrl } from "../api/rest";
import type { DieDef } from "../api/types";
import { zhName } from "../table/labels";

const ModelPreview = lazy(() => import("./ModelPreview"));

/**
 * 整数输入：清空时先不改值，离开输入框再恢复显示。
 * commitOnBlur：等输完（离开或回车）才交出去，地图尺寸用，免得输到一半就裁图。其他数字照旧随输随改。
 */
export function Num(p: { value: number; onChange: (v: number) => void; min?: number; max?: number; title?: string; wide?: boolean; commitOnBlur?: boolean }) {
  const [draft, setDraft] = useState<string | null>(null);
  const change = (text: string) => {
    const v = Math.trunc(Number(text));
    if (text === "" || Number.isNaN(v)) return;
    p.onChange(Math.min(p.max ?? Infinity, Math.max(p.min ?? 0, v)));
  };
  return (
    <input
      className={p.wide ? "num wide" : "num"}
      type="number"
      title={p.title}
      value={draft ?? p.value}
      min={p.min ?? 0}
      max={p.max}
      onChange={(e) => (p.commitOnBlur ? setDraft(e.target.value) : change(e.target.value))}
      onKeyDown={(e) => {
        if (p.commitOnBlur && e.key === "Enter") e.currentTarget.blur();
      }}
      onBlur={() => {
        if (draft === null) return;
        // 清空或取消裁图时，重新显示外面传进来的原值。
        setDraft(null);
        change(draft);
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
              {d ? zhName(d) : id}
            </button>
          );
        })}
      </div>
      <div className="dice-options">
        {dice.map((d) => (
          <button key={d.id} className="die-add" style={{ ["--die" as string]: d.color }} onClick={() => onChange([...value, d.id])}>
            +{zhName(d)}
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

/**
 * 3D 模型（.glb）：有模型时转着预览，下面换和去掉；没有时只有一个上传按钮。
 * 预览按桌面同样的规则摆，所以这里看到的大小、朝向就是开局后的样子。
 */
export function ModelBox(p: {
  assetId: string | null | undefined;
  onReplace: (file: File) => void;
  onRemove: () => void;
  w?: number;
  h?: number;
  token?: boolean;
  color: string;
}) {
  const input = useRef<HTMLInputElement>(null);
  const pick = () => input.current?.click();
  return (
    <div className="ed-model">
      {p.assetId ? (
        <>
          <Suspense fallback={<div className="ed-model-view" />}>
            <ModelPreview assetId={p.assetId} w={p.w ?? 1} h={p.h ?? 1} token={p.token} color={p.color} />
          </Suspense>
          <div className="ed-model-tools">
            <button onClick={pick}>换模型</button>
            <button onClick={p.onRemove}>去掉</button>
          </div>
        </>
      ) : (
        <button className="ed-model-add" onClick={pick}>
          + 3D 模型
        </button>
      )}
      <input
        ref={input}
        type="file"
        accept=".glb,model/gltf-binary"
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

/**
 * 中文名、中文说明的输入框。清空就存成 null（后端返回时省略这个字段），
 * 前端显示时有中文用中文、没中文用原名。
 */
export function ZhInput({ value, onChange, area, placeholder, className }: { value?: string | null; onChange: (v: string | null) => void; area?: boolean; placeholder?: string; className?: string }) {
  const set = (v: string) => onChange(v.trim() ? v : null);
  return area ? (
    <textarea className={className} placeholder={placeholder ?? "中文说明"} rows={3} value={value ?? ""} onChange={(e) => set(e.target.value)} />
  ) : (
    <input className={className ?? "ed-zh"} placeholder={placeholder ?? "中文名"} value={value ?? ""} onChange={(e) => set(e.target.value)} />
  );
}
