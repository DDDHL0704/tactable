// “挑几样”的一屏：左边是要挑几样、已经挑了谁，中间是能挑的，右边是看着的那一样。开局组牌两席都用它。
// 点牌只是看；选上、拿掉在底座的键上。挑够了主键才变成确定，没挑够时按它就带你去还差的那一步。

import { useEffect, useRef, useState, type CSSProperties, type ReactNode } from "react";
import type { CardDef, Seat } from "../api/types";
import { IconCheck } from "../ui/icons";
import { CardArt, wide } from "./CardRack";
import { PageKey, PageShell } from "./PageShell";
import { useArrived } from "./PrepParts";
import "./bridge-prep.css";

/** 能挑的一样东西；art 是牌面上的画，没有画的在 list 写里面有什么，words 是搜得到的字。 */
export type PickOption = { id: string; name: string; art?: CardDef; list?: string; words?: string };
/** 要挑的一步。rival 给出和它不能同时要的那一样：选它就是换过去。detail 画右边那块。 */
export type PickStep = { key: string; title: string; short: (n: number) => string; need: number; options: PickOption[]; rival?: (id: string, picked: string[]) => string | undefined; detail: (id: string) => ReactNode };
/** 每一步挑了哪些，按先后。放在外面存着：回战役页看一眼再进来，不用重挑。 */
export type Picks = Record<string, string[]>;

/** 多于这么多样才给搜索框。 */
const SEARCH_FROM = 12;

/** 选上、换上或拿掉。只要一样的，选别的就是换。 */
export function togglePick(step: PickStep, picked: string[], id: string): string[] {
  if (picked.includes(id)) return picked.filter((x) => x !== id);
  const out = step.need === 1 ? picked[0] : step.rival?.(id, picked);
  if (out) return picked.map((x) => (x === out ? id : x));
  return picked.length < step.need ? [...picked, id] : picked;
}

export function PickTable({ seat, steps, picks, done, then, busy, error, tools, onPicks, onDone, onAside }: { seat: Seat; steps: PickStep[]; picks: Picks; done: string; then?: string | null; busy: boolean; error?: string | null; tools?: ReactNode; onPicks: (picks: Picks) => void; onDone: () => void; onAside: () => void }) {
  const of = (s: PickStep) => picks[s.key] ?? [];
  const short = steps.filter((s) => of(s).length < s.need);
  const [at, setAt] = useState(() => (short[0] ?? steps[0]).key);
  const [seen, setSeen] = useState<Record<string, string>>({});
  const [query, setQuery] = useState("");
  const [nudge, setNudge] = useState(0);
  const step = steps.find((s) => s.key === at) ?? steps[0];
  const picked = of(step);
  // 还差的那一步：眼前这步没挑够就先说它。
  const todo = short.includes(step) ? step : short[0];
  const word = query.trim().toLowerCase();
  const shown = word ? step.options.filter((o) => `${o.name} ${o.list ?? ""} ${o.words ?? ""}`.toLowerCase().includes(word)) : step.options;
  // 还没点过时先摊开头一样，右边不空着；手机上地方小，点了才摊开。
  const look = [...shown, ...step.options.filter((o) => picked.includes(o.id))].find((o) => o.id === seen[step.key]) ?? shown[0];
  const nameOf = (id: string) => step.options.find((o) => o.id === id)?.name ?? id;
  const go = (key: string) => (setAt(key), setQuery(""));
  const see = (id: string) => setSeen({ ...seen, [step.key]: id });

  const rack = useRef<HTMLUListElement>(null);
  useEffect(() => {
    rack.current?.querySelector(".gear-cell.on")?.scrollIntoView({ block: "nearest" });
  }, [look?.id]);

  const on = look && picked.includes(look.id);
  const out = look && !on ? (step.need === 1 ? picked[0] : step.rival?.(look.id, picked)) : undefined;
  const full = !on && !out && picked.length >= step.need;
  const cols = shown.length <= 3 ? 3 : 4;

  return (
    <PageShell
      name="up draft"
      seat={seat}
      call={`轮到你挑${step.title}`}
      act={then}
      left={
        <button type="button" onClick={onAside}>
          战役
        </button>
      }
      right={tools}
      error={error}
      dock={
        <>
          {look && (
            <PageKey className="pick-key" go={!on && !full && todo === step} disabled={busy || full} note={out ? `换下「${nameOf(out)}」` : look.name} onClick={() => onPicks({ ...picks, [step.key]: togglePick(step, picked, look.id) })}>
              {on ? "拿掉" : out ? "换上" : full ? "已经挑满" : "选上"}
            </PageKey>
          )}
          <PageKey className="up-learn" go={todo !== step} disabled={busy} onClick={() => (!todo ? onDone() : todo === step ? setNudge(nudge + 1) : go(todo.key))}>
            {todo ? `还要挑${todo.short(todo.need - of(todo).length)}` : done}
          </PageKey>
        </>
      }
    >
      <div className="up-room" inert={busy}>
        <div className={nudge ? "pick-side nudge" : "pick-side"} key={nudge}>
          {steps.map((s) => (
            <Slots key={s.key} step={s} picked={of(s)} on={s === step} alone={steps.length === 1} look={s === step ? look?.id : undefined} onStep={() => go(s.key)} onLook={(id) => (go(s.key), setSeen({ ...seen, [s.key]: id }))} />
          ))}
        </div>
        <div className="pick-mid">
          {step.options.length > SEARCH_FROM && <input type="search" aria-label={`搜${step.title}`} placeholder={`搜${step.title}`} value={query} onChange={(e) => setQuery(e.target.value)} />}
          <ul key={step.key} ref={rack} className={shown.length > cols ? "pick-rack rows" : "pick-rack"} style={{ "--cols": cols, "--rows": Math.max(1, Math.ceil(shown.length / cols)) } as CSSProperties}>
            {shown.map((o) => (
              <li key={o.id} className={["gear-cell atop", o.id === look?.id && "on", picked.includes(o.id) ? "got" : picked.length >= step.need && step.need > 1 && !step.rival?.(o.id, picked) && "dim"].filter(Boolean).join(" ")}>
                <button type="button" aria-pressed={o.id === look?.id} onClick={() => see(o.id)}>
                  <CardArt card={o.art} />
                  {picked.includes(o.id) && (
                    <em aria-label="已选">
                      <IconCheck size={16} />
                    </em>
                  )}
                  <strong style={{ "--len": wide(o.name) } as CSSProperties}>{o.name}</strong>
                  {o.list && <small>{o.list}</small>}
                </button>
              </li>
            ))}
            {!shown.length && <li>没有搜到</li>}
          </ul>
        </div>
        {look ? (
          <div key={`${step.key}/${look.id}`} className={seen[step.key] ? "pick-look" : "pick-look idle"}>
            {step.detail(look.id)}
          </div>
        ) : (
          <div className="gear-rest" aria-hidden />
        )}
      </div>
    </PageShell>
  );
}

/** 左边一步：要挑几样就摆几格，挑了的落进去，点它再看一遍。 */
function Slots({ step, picked, on, alone, look, onStep, onLook }: { step: PickStep; picked: string[]; on: boolean; alone: boolean; look?: string; onStep: () => void; onLook: (id: string) => void }) {
  const fresh = useArrived(step.key, picked);
  return (
    <section className={["pick-step", on && "on", alone && "alone"].filter(Boolean).join(" ")}>
      <button type="button" className="pick-tab" aria-pressed={on} onClick={onStep}>
        {step.title}
        <b>
          {picked.length}/{step.need}
        </b>
      </button>
      <ul>
        {picked.map((id) => {
          const o = step.options.find((x) => x.id === id);
          return (
            <li key={id} className={["gear-cell atop", id === look && "on", fresh.includes(id) && "fresh"].filter(Boolean).join(" ")}>
              <button type="button" onClick={() => onLook(id)}>
                <CardArt card={o?.art} />
                <strong>{o?.name ?? id}</strong>
              </button>
            </li>
          );
        })}
        {Array.from({ length: Math.max(0, step.need - picked.length) }, (_, i) => (
          <li key={i} className="gear-hole" />
        ))}
      </ul>
    </section>
  );
}
