import { useEffect, useRef, useState } from "react";
import type { CardDef, CommandPlay, CommandPlays, TableView } from "../api/types";

/** 遭遇战手牌能不能打，全听服务器的（契约 QueryCommandPlays）。这里只管什么时候问、收到的还算不算数、怎么读。 */

/** 收下的回答，连同问的时候已选的那一批。 */
export type PlaysAnswer = CommandPlays & { plays: CommandPlay[] };
type Ask = { view: TableView; plays: CommandPlay[] };

/**
 * 同时只有一次查询在路上：等的时候又来了新视图或改了已选，只记最新的，回来后再问一次，中间的都跳过。
 * 回来时问的已经不是最新的就丢掉；重连后一定有新视图，旧连接的回答也在这里丢。
 * 查询失败报 null，由提交时判断。ask 传 null 表示现在不用问。
 */
export function playsAsker(send: (plays: CommandPlay[]) => Promise<CommandPlays>, show: (answer: PlaysAnswer | null) => void) {
  let want: Ask | null = null;
  let busy = false;
  const next = async () => {
    if (busy || !want) return;
    const sent = want;
    busy = true;
    let got: CommandPlays | null = null;
    try {
      got = await send(sent.plays);
    } catch (e) {
      console.warn(`[tactable] 出牌查询失败，手牌先全部放行：${e instanceof Error ? e.message : String(e)}`);
    }
    busy = false;
    if (want !== sent) return void next();
    if (!got) show(null);
    // 比手上的视图新：那份视图还在路上，到了会再问，这份先不用。
    else if (got.viewOrder === sent.view.viewOrder) show({ ...got, plays: sent.plays });
  };
  return (ask: Ask | null) => {
    want = ask;
    void next();
  };
}

/** 视图或已选变了就问一次。等回答时照旧给上一次的，免得亮边闪；null 是还没问到或问失败。 */
export function useCommandPlays(on: boolean, view: TableView, plays: CommandPlay[], query: ((plays: CommandPlay[]) => Promise<CommandPlays>) | undefined) {
  const [answer, setAnswer] = useState<PlaysAnswer | null>(null);
  const latest = useRef(query);
  latest.current = query;
  const [ask] = useState(() => playsAsker((p) => latest.current!(p), setAnswer));
  const active = on && query !== undefined;
  useEffect(() => {
    ask(active ? { view, plays } : null);
    return () => ask(null);
  }, [ask, active, view, plays]);
  return answer;
}

/**
 * 一张手牌现在怎么打。lit 是服务器说能打（单独打，或和别的牌合用），描亮边；allowed 是按钮放行，没有回答时也放行。
 * withoutFigure 是不用指定棋子。
 * users 是能选的棋子，其中 direct 的加上这张就能交，其余的还得再配别的牌。
 */
export type CardPlay = { lit: boolean; allowed: boolean; withoutFigure: boolean; users: string[]; direct: string[]; reason: string | null };

/** standing 是本方在场的棋子，只在没有服务器回答时给玩家挑。 */
export function cardPlay(answer: PlaysAnswer | null, queue: CommandPlay[], cardId: string, def: CardDef, standing: string[]): CardPlay {
  const none = { withoutFigure: false, users: [], direct: [] };
  // 已经排上的牌一直亮着，好拿下来；整批交不了时原因写在它这里。
  if (queue.some((q) => q.cardId === cardId)) return { ...none, lit: answer !== null, allowed: true, reason: answer?.plays === queue && !answer.canSubmit ? (answer.reason ?? null) : null };
  // 刚从已选里拿下来的，上一次的回答是按它已经排上算的（同名不能再排），不作数。
  const dropped = answer?.plays.some((q) => q.cardId === cardId) ?? false;
  const option = dropped ? undefined : answer?.cards.find((c) => c.cardId === cardId);
  if (option) {
    const users = [...option.figureIds, ...(option.queueOnlyFigureIds ?? [])];
    const can = option.withoutFigure || users.length > 0;
    return { lit: can, allowed: can, withoutFigure: option.withoutFigure, users, direct: option.figureIds, reason: option.reason ?? null };
  }
  // 一张都没列还带着原因：现在整手都不能打。
  if (answer?.reason && !answer.cards.length) return { ...none, lit: false, allowed: false, reason: answer.reason };
  // 第一次还没回来、查询失败、刚抽到手还没问到：不描边，按钮放行，由服务器在提交时判断。
  const users = def.commandUser ? standing : [];
  return { lit: dropped, allowed: true, withoutFigure: !def.commandUser, users, direct: users, reason: null };
}

/** 排好的这一批能不能交。刚改过已选、回答还没到时先等着；没有回答就放行。 */
export const canSubmit = (answer: PlaysAnswer | null, queue: CommandPlay[]) => !answer || (answer.plays === queue && answer.canSubmit);
