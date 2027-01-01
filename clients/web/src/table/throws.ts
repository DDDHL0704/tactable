// 新的演法里哪几张骰卡还等着滚。

import type { Roll } from "../api/types";
import type { RollAnim } from "./DicePanel";
import { landings, type Play } from "./play";

/** 每掷一次加一，同一颗连着重掷也认得出是新的一次。 */
let throws = 0;

/**
 * 新的演法：这份桌面里掷了哪几张骰卡，轮到摆哪张才滚哪张。滚完的、滚到一半换走的（收起来看地图、翻旧记录）都算演过，
 * 再摆出来直接是结果。直接摆出来的桌面没有 play，等着滚的也不要了；骰卡掉出了桌面（自由掷骰没有面板来演它）也不再等。
 */
export class Throws {
  private play: Play | null = null;
  private waiting = new Map<string, RollAnim>();
  private on: RollAnim | null = null;

  show(play: Play | null, roll: string | null, rolls: Pick<Roll, "id">[]): RollAnim | null {
    if (this.play !== play) {
      this.play = play;
      for (const id of this.waiting.keys()) if (!play || !rolls.some((r) => r.id === id)) this.waiting.delete(id);
      for (const t of play?.thrown ?? []) this.waiting.set(t.rollId, { rollId: t.rollId, token: ++throws, land: landings(t), own: false, shot: !t.again && t.dice[0] === 0 ? play!.at : null });
    }
    const anim = (roll && this.waiting.get(roll)) || null;
    if (this.on && this.on !== anim) this.done(this.on);
    return (this.on = anim);
  }

  done(anim: RollAnim) {
    if (this.waiting.get(anim.rollId) === anim) this.waiting.delete(anim.rollId);
  }
}
