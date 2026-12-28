import { useEffect, useMemo, useRef, type ReactNode } from "react";
import type { ContentPackage } from "../api/types";
import { deploysText, scriptProse, scriptRows, scriptWords, triggerText, type ScriptWords } from "./scriptText";
import { skin, toBody, useEsc } from "./StoryParts";
import { sideName, storyZh, type MissionScript, type ScriptEvent, type Storybook, type StoryState } from "./story";

/**
 * 指挥官方的整份剧本：每条事件什么时候触发、写了什么、已经触发过没有。
 * 只由 StoryLayer 给指挥官方打开，能不能看由 scriptFor 定。
 */
export function ScriptBook({ script, story, pkg, book, onClose }: { script: MissionScript; story: StoryState; pkg: ContentPackage; book: Storybook | null; onClose: () => void }) {
  const words = useMemo(() => scriptWords(script, pkg, book), [script, pkg, book]);
  const sheet = useRef<HTMLElement>(null);
  useEsc(onClose);
  // 打开后方向键、空格直接翻页。
  useEffect(() => sheet.current?.focus(), []);
  const times = new Map<string, number>();
  for (const e of story.events ?? []) times.set(e.id, (times.get(e.id) ?? 0) + 1);
  const opening = [storyZh(script.setup?.instructions), ...(story.setupNotes ?? [])].filter(Boolean);
  const s = skin(book, "p1", "story-veil");
  return toBody(
    <div className={s.className} style={s.style} onClick={(e) => e.target === e.currentTarget && onClose()}>
      <article className="script-book sk-panel" role="dialog" aria-label="剧本" ref={sheet} tabIndex={-1}>
        <header>
          <h2>剧本</h2>
          <button className="ghost" onClick={onClose}>
            关闭
          </button>
        </header>
        {opening.length > 0 && (
          <div className="sb-open">
            <Prose text={opening.join("\n")} />
          </div>
        )}
        <ol>
          {scriptRows(script).map(({ event, options }) => (
            <Row key={event.id} event={event} words={words} times={times.get(event.id) ?? 0}>
              {options.length > 0 && (
                <>
                  <p className="sb-ask">{sideName(book, event.choice!.seat)}选一项</p>
                  <ul>
                    {options.map((o) => (
                      <Row key={o.id} event={o} words={words} parent={event} times={times.get(o.id) ?? 0} />
                    ))}
                  </ul>
                </>
              )}
            </Row>
          ))}
          {(script.results ?? []).map((r) => (
            <li key={`r:${r.id}`} className={r.winner ? `sb-result side-${r.winner}` : "sb-result"}>
              <p className="sb-when">{triggerText({ when: r.when }, words)}</p>
              <div>
                <h3>{r.winner ? `${sideName(book, r.winner)}胜` : "共同结局"}</h3>
                <Prose text={storyZh(r.story)} />
              </div>
            </li>
          ))}
        </ol>
      </article>
    </div>,
  );
}

function Row({ event, words, parent, times, children }: { event: ScriptEvent; words: ScriptWords; parent?: ScriptEvent; times: number; children?: ReactNode }) {
  const { title, story, hint } = scriptProse(event);
  const when = triggerText(event, words, parent);
  const groups = deploysText(event, words);
  return (
    <li className={times ? "done" : undefined}>
      {when && <p className="sb-when">{when}</p>}
      <div>
        <h3>
          {title}
          {times > 0 && <em>{times > 1 ? `已触发 ${times} 次` : "已触发"}</em>}
        </h3>
        {story && <Prose text={story} />}
        {hint && <Prose text={hint} />}
        {groups && <p className="sb-groups">部署 {groups}</p>}
        {children}
      </div>
    </li>
  );
}

function Prose({ text }: { text: string }) {
  return (
    <>
      {text.split(/\n+/).filter((p) => p.trim()).map((p, i) => (
        <p key={i}>{p}</p>
      ))}
    </>
  );
}
