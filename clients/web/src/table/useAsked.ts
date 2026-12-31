// 一问一答的只读查询：问题变了、桌面变了就重问，只认最后一次的回话。

import { useEffect, useState } from "react";

/**
 * scope 是手上这份回话还能不能接着看的范围：范围没变，新的回来之前先留着旧的（stale）；变了就当没有。
 * order 是桌面的版本。没拿到时 answer 是 null，what 写进控制台，说明是哪种查询。
 */
export function useAsked<Q, A>(query: (request: Q) => Promise<A | null>, request: Q | null, scope: string, order: number, what: string): { answer: A | null; stale: boolean } {
  const key = `${order} ${JSON.stringify(request)}`;
  const [got, setGot] = useState<{ scope: string; key: string; answer: A | null } | null>(null);
  useEffect(() => {
    if (!request) return;
    let live = true;
    query(request).then(
      (answer) => live && setGot({ scope, key, answer }),
      (e) => {
        console.info(`[tactable] ${what}没有拿到：${e instanceof Error ? e.message : String(e)}`);
        if (live) setGot({ scope, key, answer: null });
      },
    );
    return () => {
      live = false;
    };
    // key 就是这次提问的全部内容。
  }, [key]);
  return { answer: got?.scope === scope ? got.answer : null, stale: got?.key !== key };
}
