// 战役桌面换皮的预览开关。地址带 ?skin=bridge 打开、?skin=off 关掉，记在本机。没打开时和原来完全一样。
// 看过满意后换成默认，这个开关和旧样子一起删掉。

import { useInsertionEffect, useState } from "react";
import type { Mode } from "../api/types";

export type Skin = "bridge";
const KEY = "tactable.skin";

function pickedSkin(): Skin | null {
  const asked = new URLSearchParams(location.search).get("skin");
  if (asked === "bridge") localStorage.setItem(KEY, asked);
  else if (asked) localStorage.removeItem(KEY);
  return localStorage.getItem(KEY) === "bridge" ? "bridge" : null;
}

/** 只管战役桌面，遭遇战和大厅不换。标在 html 上，弹到 body 的层也跟着换；离开桌面就摘掉。 */
export function useSkin(mode: Mode): Skin | null {
  const [picked] = useState(pickedSkin);
  const skin = mode === "campaign" ? picked : null;
  // 赶在桌面各处挂上、量高度之前就标好：晚一步，顶上那句量到的是没样式的高度，地图一直按它让位（手机上被压到屏幕下半边）。
  useInsertionEffect(() => {
    if (!skin) return;
    document.documentElement.dataset.skin = skin;
    return () => void delete document.documentElement.dataset.skin;
  }, [skin]);
  return skin;
}
