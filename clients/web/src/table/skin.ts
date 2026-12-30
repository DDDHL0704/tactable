// 战役的样子。牌桌默认是“指挥舱”；升级、商店、选关、结算、整备这几屏还在预览，看过满意再换成默认。

import { useInsertionEffect, useState } from "react";
import type { Mode } from "../api/types";

export type Skin = "bridge";

/** 牌桌：地址带 ?skin=off 退回旧样子，?skin=bridge 换回来，记在本机。 */
function tableSkin(): Skin | null {
  const asked = new URLSearchParams(location.search).get("skin");
  if (asked === "off") localStorage.setItem("tactable.skin", asked);
  else if (asked) localStorage.removeItem("tactable.skin");
  return localStorage.getItem("tactable.skin") === "off" ? null : "bridge";
}

/** 其余几屏：地址带 ?pages=bridge 打开，?pages=off 关掉，记在本机。没打开时和原来完全一样。 */
function pagesSkin(): Skin | null {
  const asked = new URLSearchParams(location.search).get("pages");
  if (asked === "bridge") localStorage.setItem("tactable.pages", asked);
  else if (asked) localStorage.removeItem("tactable.pages");
  return localStorage.getItem("tactable.pages") === "bridge" ? "bridge" : null;
}

/** 标在 html 上，弹到 body 的层也跟着换；离开就摘掉。 */
function useMark(name: "skin" | "pages", skin: Skin | null) {
  // 赶在各处挂上、量高度之前就标好：晚一步，顶上那句量到的是没样式的高度，地图一直按它让位（手机上被压到屏幕下半边）。
  useInsertionEffect(() => {
    if (!skin) return;
    document.documentElement.dataset[name] = skin;
    return () => void delete document.documentElement.dataset[name];
  }, [name, skin]);
  return skin;
}

/** 只管战役桌面，遭遇战和大厅不换。 */
export function useSkin(mode: Mode): Skin | null {
  const [picked] = useState(tableSkin);
  return useMark("skin", mode === "campaign" ? picked : null);
}

/** 还在预览的几屏用这个，样式写在 [data-pages="bridge"] 下面。 */
export function usePagesSkin(): Skin | null {
  const [picked] = useState(pagesSkin);
  return useMark("pages", picked);
}

/** 盖在牌桌上的那几屏（结算）：牌桌是指挥舱、预览也开着才换，牌桌退回旧样子时它们也是旧的。 */
export const deskPages = () => tableSkin() !== null && pagesSkin() !== null;
export function useDeskPages(mode: Mode): boolean {
  const [picked] = useState(deskPages);
  const on = picked && mode === "campaign";
  useMark("pages", on ? "bridge" : null);
  return on;
}
