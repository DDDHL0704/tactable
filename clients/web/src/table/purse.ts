// 英雄方的家底：团队信用点、每位英雄的经验，和这一局已经领到、任务结束才换成钱的物资箱。

import { useEffect, useState } from "react";
import { api } from "../api/rest";
import type { Campaign, TableView } from "../api/types";
import type { Storybook } from "../campaign/story";

export type Purse = { credits: number | null; xp: Record<string, number> };

export function purseOf(sides: Campaign["sides"]): Purse {
  const values = sides.p2.values;
  return {
    credits: values.find((v) => v.resource === "credits")?.value ?? null,
    xp: Object.fromEntries(values.flatMap((v) => (v.resource === "xp" && v.heroId ? [[v.heroId, v.value]] : []))),
  };
}

/**
 * 余额在战役存档里，房间视图不带，进房时读一次。任务中花钱、结算都会让 campaignVersion 变，变了就重读。
 * 读不到（旁观者没有权限、断网）就不显示，已经读到的先留着。
 */
export function usePurse(view: TableView | null): Purse | null {
  const id = view?.campaignId ?? null;
  const [purse, setPurse] = useState<Purse | null>(null);
  useEffect(() => {
    if (!id) return;
    let live = true;
    api.campaign(id).then(
      (c) => live && setPurse(purseOf(c.sides)),
      (e) => console.warn(`[tactable] 战役 ${id} 余额读取失败：${e.message}`),
    );
    return () => {
      live = false;
    };
  }, [id, view?.campaignVersion]);
  return purse;
}

/** 还有几个物资箱、任务结束时能换多少信用点。花光了但开过箱的照样给，好翻看开出过什么；没领过、已经结算（钱已经进余额）时是 null。 */
export function cratesOwed(view: TableView, book: Storybook | null): { count: number; credits: number | null } | null {
  const crates = view.story?.supplyCrates;
  const count = crates?.total ?? 0;
  if ((count === 0 && !crates?.opened?.length) || view.campaignTaskStatus === "settled") return null;
  const each = book?.preparation?.supply?.creditsPerCrate;
  return { count, credits: each && count ? count * each : null };
}
