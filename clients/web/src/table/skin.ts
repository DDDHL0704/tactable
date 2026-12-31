// 战役的样子。牌桌、升级、结算默认是“指挥舱”；商店、选关、整备还在预览，看过满意再换成默认。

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

/** 牌桌的演法默认是新的：地址带 ?motion=off 退回以前的，?motion=on 换回来，记在本机。 */
export function motionOn(): boolean {
  const asked = new URLSearchParams(location.search).get("motion");
  if (asked === "off") localStorage.setItem("tactable.motion", asked);
  else if (asked) localStorage.removeItem("tactable.motion");
  return localStorage.getItem("tactable.motion") !== "off";
}

/** 现在这张桌面是不是新的演法：给拿不到 follow 的小件用。 */
export const moving = () => document.documentElement.dataset.motion === "on";

/** 牌桌以外的几屏。 */
export type Page = "upgrade" | "shop" | "pick" | "loadout" | "settle";
/** 已经换成默认的；没列在这里的还在预览。 */
const READY: ReadonlySet<Page> = new Set<Page>(["upgrade", "settle"]);

/** 这一屏用不用新画面。地址带 ?pages=bridge 连预览的也打开，?pages=off 全退回旧样子，?pages=on 回到默认，记在本机。 */
export function pageOn(page: Page): boolean {
  const asked = new URLSearchParams(location.search).get("pages");
  if (asked === "bridge" || asked === "off") localStorage.setItem("tactable.pages", asked);
  else if (asked) localStorage.removeItem("tactable.pages");
  const kept = localStorage.getItem("tactable.pages");
  return kept === "bridge" || (kept !== "off" && READY.has(page));
}

/** 标在 html 上，弹到 body 的层也跟着换；离开就摘掉。 */
function useMark(name: "skin" | "pages" | "motion", skin: Skin | "on" | null) {
  // 赶在各处挂上、量高度之前就标好：晚一步，顶上那句量到的是没样式的高度，地图一直按它让位（手机上被压到屏幕下半边）。
  useInsertionEffect(() => {
    if (!skin) return;
    document.documentElement.dataset[name] = skin;
    return () => void delete document.documentElement.dataset[name];
  }, [name, skin]);
}

/** 只管战役桌面，遭遇战和大厅不换。 */
export function useSkin(mode: Mode): Skin | null {
  const [picked] = useState(tableSkin);
  const skin = mode === "campaign" ? picked : null;
  useMark("skin", skin);
  return skin;
}

/** 牌桌用不用新的演法：进房时定下，中途不变。 */
export function useMotion(): boolean {
  const [on] = useState(motionOn);
  useMark("motion", on ? "on" : null);
  return on;
}

/** 战役页上哪几屏用新画面：打开页面时定下，中途不变。 */
export function usePages(): Record<Page, boolean> {
  const [on] = useState(() => ({ upgrade: pageOn("upgrade"), shop: pageOn("shop"), pick: pageOn("pick"), loadout: pageOn("loadout"), settle: pageOn("settle") }));
  return on;
}

/** 样式写在 [data-pages="bridge"] 下面，颜色变量整页都会变：只在新画面露面时标，旧的战役页不受影响。 */
export const usePageMark = () => useMark("pages", "bridge");

/** 盖在牌桌上的结算：牌桌是指挥舱才换，牌桌退回旧样子时它也是旧的。 */
export const deskPages = () => tableSkin() !== null && pageOn("settle");
export function useDeskPages(mode: Mode): boolean {
  const [picked] = useState(deskPages);
  const on = picked && mode === "campaign";
  useMark("pages", on ? "bridge" : null);
  return on;
}
