import type { Figure, Movement } from "../api/types";
import { combatant, type Lookup } from "./attackPlan";
import type { Follower } from "./follow";
import { figureName, pieceName } from "./labels";
import type { LogBatch } from "./logBatches";
import { isKind } from "./logKind";
import { Portrait } from "./stageParts";

/** 这一步是哪枚棋子做的：走路的、掷骰的，再不然是战报开头写着名字的；部署、出指挥牌这类没有棋子的就没有。 */
export function actorOf(step: LogBatch, { view, units }: Pick<Lookup, "view" | "units">): Figure | undefined {
  const [first, last] = [step.lines[0].seq, step.lines.at(-1)!.seq];
  const walked = step.lines.find((l) => l.movement?.mode === "move")?.movement!.figureId;
  // 战报写着是哪张骰卡的先认它，再按序号找。
  const theirs = view.rolls.filter((r) => r.seat === step.seat);
  const rolled = (theirs.find((r) => step.lines.some((l) => l.rollId === r.id)) ?? theirs.find((r) => r.seq >= first && r.seq <= last))?.attackerFigureId;
  const id = walked ?? rolled;
  return view.figures.find((f) => (id ? f.id === id : f.owner === step.seat && step.summary[0].startsWith(`${figureName(f, units)} `)));
}

/** 走路写走了几格，路线地图上画着，不写坐标；别的照战报。 */
export function beatLines(step: LogBatch, { view, units }: Pick<Lookup, "view" | "units">): string[] {
  const walk = (m: Movement | undefined) => {
    const f = m?.mode === "move" && view.figures.find((x) => x.id === m.figureId);
    const cells = new Set(m?.path.map((p) => `${p.x},${p.y}`)).size - 1;
    return f && cells > 0 ? `${pieceName(f, units, view.groups)} 移动 ${cells} 格` : null;
  };
  // 触发了剧情的，剧情窗口会把带来的变化逐条说，这里只留引出它的那几句。
  const story = step.from.findIndex((l) => isKind(l, "story.trigger"));
  return step.summary.slice(0, Math.max(1, story < 0 ? step.summary.length : story)).map((s, i) => walk(step.from[i].movement) ?? s);
}

const MOST = 3;

/** 对方刚做的一步：谁，做了什么，带来什么。后面还排着的写在右边，不想看就跳过。自己一动手就收起。 */
export function FoeBeat({ step, look, follow }: { step: LogBatch; look: Lookup; follow: Follower | null }) {
  const actor = actorOf(step, look);
  const who = actor && combatant({ kind: "figure", id: actor.id }, look, true);
  const lines = beatLines(step, look);
  const left = follow?.left ?? 0;
  return (
    <aside className={`foe-beat ${step.seat}`} role="status">
      <div key={step.key} className="foe-beat-now">
        {who && <Portrait who={{ ...who, max: 0 }} />}
        <p>
          <b>{lines[0]}</b>
          {lines.slice(1, lines.length > MOST + 1 ? MOST : undefined).map((s, i) => (
            <span key={i}>{s}</span>
          ))}
          {lines.length > MOST + 1 && <span className="more">战报里还有 {lines.length - MOST} 条</span>}
        </p>
      </div>
      {left > 0 && (
        <button type="button" onClick={() => follow!.skip()}>
          跳过，还有 {left} 步
        </button>
      )}
    </aside>
  );
}
