import { useEffect, useRef } from "react";
import { playCue } from "./sound";

const TITLE = "tactable";

/** 标签页图标：一块六角标记；等人时右上角加一个红点。画在这里就不用另放两个图标文件。 */
const icon = (dot: boolean) =>
  `data:image/svg+xml,${encodeURIComponent(
    `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 32 32"><rect width="32" height="32" rx="6" fill="#15181b"/><path d="M16 5 25.5 10.5v11L16 27 6.5 21.5v-11Z" fill="none" stroke="#f2c230" stroke-width="3" stroke-linejoin="round"/>${
      dot ? '<circle cx="24" cy="8" r="7.5" fill="#ff4f45" stroke="#15181b" stroke-width="2"/>' : ""
    }</svg>`,
  )}`;

function setIcon(dot: boolean) {
  let link = document.querySelector<HTMLLinkElement>("link[rel=icon]");
  if (!link) {
    link = document.createElement("link");
    link.rel = "icon";
    document.head.append(link);
  }
  link.href = icon(dot);
}
setIcon(false);

/** 一件等我做的事。key 相同算同一件，只响一次；name 是哪场任务或哪个战役。 */
export type Wait = { key: string; text: string; name: string };

/**
 * 轮到自己时提醒。人不在这一页时，标签页标题写明在等什么、图标加点，回来就还原；多出一件等我的事时响一声。
 * live 为 false（还没读到、断线重连中）时不响，恢复后读到的第一份只当起点：刷新和重连不补响。
 */
export function useAttention(waits: Wait[], live: boolean) {
  const known = useRef<Set<string> | null>(null);
  const keys = waits.map((w) => w.key).join("\n");
  useEffect(() => {
    const before = known.current;
    const now = new Set(keys ? keys.split("\n") : []);
    known.current = live ? now : null;
    if (live && before && [...now].some((k) => !before.has(k))) playCue("turn");
  }, [keys, live]);

  const title = waits.length ? `${waits[0].text} · ${waits[0].name}` : null;
  useEffect(() => {
    const show = () => {
      // 窗口还露着、但人在用别的窗口，也算不在这一页。
      const away = title !== null && (document.hidden || !document.hasFocus());
      document.title = away ? title : TITLE;
      setIcon(away);
    };
    show();
    document.addEventListener("visibilitychange", show);
    window.addEventListener("focus", show);
    window.addEventListener("blur", show);
    return () => {
      document.removeEventListener("visibilitychange", show);
      window.removeEventListener("focus", show);
      window.removeEventListener("blur", show);
      document.title = TITLE;
      setIcon(false);
    };
  }, [title]);
}
