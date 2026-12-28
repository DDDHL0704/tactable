// 牌桌外面看牌：整备、开局设置、选英雄、支线牌堆都用它，和牌桌上是同一个浮层。

import { useState, type MouseEvent, type PointerEvent } from "react";
import type { CardDef, Seat } from "../api/types";
import { CardPeek } from "../table/CardArea";
import { usePinned } from "../table/Peek";

type Look = { key: string; def: CardDef; rect: DOMRect; note?: string };

/**
 * 电脑上指着就出大图和中文；点一下钉住（手机也是点一下），再点、点别处、按 Esc 收起。
 * look 挂到牌上，key 在这一处里不重样，note 是接在说明后面的一句；内容包里没有这张牌就什么也不挂。
 * layer 放在哪都行，它自己挂到页面最外层。
 */
export function useCardLook(seat: Seat) {
  const [peek, setPeek] = useState<Look | null>(null);
  const [pinned, setPinned] = usePinned<Look>();
  const look = (key: string, def: CardDef | undefined, note?: string) => {
    if (!def) return {};
    const at = (el: HTMLElement): Look => ({ key, def, note, rect: el.getBoundingClientRect() });
    return {
      "data-pin": "",
      onPointerEnter: (e: PointerEvent<HTMLElement>) => e.pointerType === "mouse" && setPeek(at(e.currentTarget)),
      onPointerLeave: () => setPeek(null),
      onClick: (e: MouseEvent<HTMLElement>) => setPinned(pinned?.key === key ? null : at(e.currentTarget)),
    };
  };
  const shown = pinned ?? peek;
  // tools 给了（哪怕是空的）就是点开的那种：能滚、不跟着鼠标收。
  const layer = shown && <CardPeek def={shown.def} rect={shown.rect} seat={seat} reason={shown.note} tools={pinned ? null : undefined} />;
  return { look, layer };
}
