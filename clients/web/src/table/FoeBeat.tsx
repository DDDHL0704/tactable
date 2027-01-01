import { useEffect, useState } from "react";
import type { Figure, Movement } from "../api/types";
import { combatant, type Lookup } from "./attackPlan";
import type { Follower } from "./follow";
import { figureName, sayFigure } from "./labels";
import { isFall, type LogBatch } from "./logBatches";
import { isKind } from "./logKind";
import { MoreKey, Portrait } from "./stageParts";

/** 这一步是哪枚棋子做的：走路的、掷骰的，再不然是战报开头写着名字的；部署、出指挥牌这类没有棋子的就没有。 */
export function actorOf(step: LogBatch, { view, units }: Pick<Lookup, "view" | "units">): Figure | undefined {
  const [first, last] = [step.lines[0].seq, step.lines.at(-1)!.seq];
  const walked = step.lines.find((l) => l.movement?.mode === "move")?.movement!.figureId;
  // 战报写着是哪张骰卡的先认它，再按序号找。
  const theirs = view.rolls.filter((r) => r.seat === step.seat);
  const rolled = (theirs.find((r) => step.lines.some((l) => l.rollId === r.id)) ?? theirs.find((r) => r.seq >= first && r.seq <= last))?.attackerFigureId;
  const id = walked ?? rolled;
  if (id) return view.figures.find((f) => f.id === id);
  // 看原文，不看短句：短句开头常是挨打的那个。
  const text = step.from[0].text;
  // 单枚的单位战报里不写编号，旧战报还写；一个名字是另一个的开头时认长的那个。
  const said = (f: Figure) => Math.max(0, ...[sayFigure(f, units, view), figureName(f, units)].filter((n) => text.startsWith(n) && !/\d/.test(text.charAt(n.length))).map((n) => n.length));
  return view.figures.filter((f) => f.owner === step.seat && said(f)).sort((a, b) => said(b) - said(a))[0];
}

/** 走路写走了几格，路线地图上画着，不写坐标；别的照战报。fell 是有谁倒下、什么被毁。 */
function told(step: LogBatch, { view, units }: Pick<Lookup, "view" | "units">) {
  const walk = (m: Movement | undefined) => {
    const f = m?.mode === "move" && view.figures.find((x) => x.id === m.figureId);
    const cells = new Set(m?.path.map((p) => `${p.x},${p.y}`)).size - 1;
    return f && cells > 0 ? `${sayFigure(f, units, view)} 移动 ${cells} 格` : null;
  };
  // 触发了剧情的，剧情窗口会把带来的变化逐条说，这里只留引出它的那几句。
  const story = step.from.findIndex((l) => isKind(l, "story.trigger"));
  return step.summary.slice(0, Math.max(1, story < 0 ? step.summary.length : story)).map((s, i) => {
    const line = step.from[i];
    // 这一枪打了多少，和枪以外又掉的血（带着是谁的哪个能力）：两句挨着，和血条才对得上。
    const hurt = isKind(line, "attack.result") || (!isKind(line, "attack.primary") && line.changes?.some((c) => c.kind === "damage" && c.amount));
    return { text: walk(line.movement) ?? s, fell: isFall(s, line), hurt: Boolean(hurt) };
  });
}

/** 这一步的几句：倒下的、毁掉的提到最前面，接着是掉血的，不用展开就看得到。 */
export function beatLines(step: LogBatch, look: Pick<Lookup, "view" | "units">): string[] {
  const all = told(step, look);
  return [...all.filter((l) => l.fell), ...all.filter((l) => !l.fell && l.hurt), ...all.filter((l) => !l.fell && !l.hurt)].map((l) => l.text);
}

/** 只留一句时：有倒下的说倒下的，不然说最后那句结果。 */
export function lastLine(step: LogBatch, look: Pick<Lookup, "view" | "units">): string {
  const all = told(step, look);
  return (all.find((l) => l.fell) ?? all.at(-1)!).text;
}

const MOST = 3;

/** 对方刚做的一步：谁，做了什么，带来什么。后面还排着的写在右边，不想看就跳过。自己一动手就收起。 */
export function FoeBeat({ step, look, follow, read }: { step: LogBatch; look: Lookup; follow: Follower | null; /** 摊开的战报里正露着这一步：几句话不再写，只留“跳过”。 */ read?: boolean }) {
  const actor = actorOf(step, look);
  const who = actor && combatant({ kind: "figure", id: actor.id }, look, true);
  const lines = beatLines(step, look);
  const left = follow?.left ?? 0;
  // 只多一句时直接写出来，省得为它点一下。
  const more = lines.length > MOST + 1 ? lines.length - MOST : 0;
  // 展开看的时候后面几步先等着，收起再接着放。
  const [opened, setOpened] = useState<string | null>(null);
  const open = more > 0 && opened === step.key;
  useEffect(() => {
    follow?.hold("beat", open && !read);
    return () => follow?.hold("beat", false);
  }, [follow, open, read]);
  if (read && left === 0) return null;
  return (
    <aside className={`foe-beat ${step.seat}`} role="status">
      {!read && (
        <div key={step.key} className="foe-beat-now">
          {who && <Portrait who={{ ...who, max: 0 }} />}
          <p className={open ? "open" : undefined}>
            <b>{lines[0]}</b>
            {lines.slice(1, more && !open ? MOST : undefined).map((s, i) => (
              <span key={i}>{s}</span>
            ))}
            {more > 0 && <MoreKey more={more} open={open} onToggle={(on) => setOpened(on ? step.key : null)} />}
          </p>
        </div>
      )}
      {left > 0 && (
        <button type="button" onClick={() => follow!.skip()}>
          跳过，还有 {left} 步
        </button>
      )}
    </aside>
  );
}
