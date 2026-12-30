import { useEffect, useMemo, useRef, useState } from "react";
import type { TableView } from "../api/types";
import { parseReadMark, readMark, unreadEvents } from "./readMark";
import { storyZh, type Objective, type StoryEvent } from "./story";

/**
 * 刚发生、还没读的剧情。told 是有正文、有新目标或只有英雄方看得到的情报，要停下来念；
 * 其余只是流程步骤（改计数、放标记），角上说一声就行。
 */
export type StoryNews = { fresh: StoryEvent[]; objectives: Objective[]; reasons: Record<string, string>; told: boolean; markRead: () => void };

/** 没有正文的流程步骤（改计数器、放标记）。只有英雄方看得到的是情报，不算。 */
export const isStep = (e: StoryEvent) => !e.text && e.onlySeat !== "p2";

export function useStoryNews(view: TableView): StoryNews {
  // 剧情事件：本机没读过的才弹。第一次进房间时，之前发生过的算已读，不补放。
  const story = view.story ?? null;
  const seenKey = `story-seen:${view.roomId}:${story?.missionId ?? view.scenarioId}`;
  const [seen, setSeen] = useState(() => {
    const stored = parseReadMark(localStorage.getItem(seenKey));
    if (stored) return stored;
    const all = readMark(story?.events ?? []);
    localStorage.setItem(seenKey, JSON.stringify(all));
    return all;
  });
  // 同一个人开着两页：在一页读过，另一页的弹窗跟着收起。
  useEffect(() => {
    const sync = (e: StorageEvent) => {
      const mark = e.key === seenKey ? parseReadMark(e.newValue) : null;
      if (mark) setSeen(mark);
    };
    window.addEventListener("storage", sync);
    return () => window.removeEventListener("storage", sync);
  }, [seenKey]);
  const fresh = unreadEvents(story?.events ?? [], seen);
  // 新公布的目标：没有待读通讯时一直跟着当前目标走（入座后才看得到自己的目标），
  // 有新通讯时和那之前比，多出来的跟着这一批通讯一起念。
  // 剧本常沿用原编号换内容，所以连文字一起比。
  const objectiveKey = (o: { id: string; text: string }) => `${o.id}\t${o.text}`;
  const objectiveKeys = (story?.objectives ?? []).map(objectiveKey).join("\0");
  const knownObjectives = useRef(new Set(story?.objectives.map(objectiveKey)));
  useEffect(() => {
    if (!fresh.length) knownObjectives.current = new Set(objectiveKeys.split("\0"));
  }, [fresh.length, objectiveKeys]);
  const newObjectives = fresh.length ? (story?.objectives ?? []).filter((o) => !knownObjectives.current.has(objectiveKey(o))) : [];
  // 触发原因（#260）：服务器在同一批日志里写「原因，触发剧情「名字」。」，通讯头上照着说这条是怎么来的。
  const reasons: Record<string, string> = {};
  for (const e of fresh) {
    const line = view.log.find((l) => l.seq === e.seq && l.text.includes(`触发剧情「${storyZh(e.title)}」`));
    const reason = line?.text.match(/^(.+?)，触发剧情「/)?.[1];
    if (reason) reasons[e.id] = reason;
  }
  const markRead = () => {
    const all = readMark(story?.events ?? []);
    localStorage.setItem(seenKey, JSON.stringify(all));
    setSeen(all);
  };
  return { fresh, objectives: newObjectives, reasons, told: view.mode === "campaign" && (newObjectives.length > 0 || fresh.some((e) => !isStep(e))), markRead };
}

/**
 * 结局剧情每人只放一遍：本机放过的、进来时就已经结算的旧局都不放。key 是哪一局的哪个结局，shown 是结算摆出来了没有。
 * 一摆出来就记下，刷新重进直接到奖励；这一页里没读完就一直摆着，对方先结算了也不抽走。
 */
export function useEndTale(key: string | null, settled: boolean, shown: boolean): { telling: boolean; onTold: () => void } {
  const [told, setTold] = useState<string | null>(null);
  const due = useMemo(() => key !== null && !settled && !localStorage.getItem(key), [key]);
  const telling = due && told !== key;
  useEffect(() => {
    if (key && shown && telling) localStorage.setItem(key, "1");
  }, [key, shown, telling]);
  return { telling, onTold: () => setTold(key) };
}
