import { useEffect, useRef, useState, type MouseEvent, type PointerEvent } from "react";

/** 按钮现在是被什么露出来的，没露出来是 null。 */
type Shown = "mouse" | "touch" | null;

/**
 * 指针动一下以后按钮露不露。mouse 是不是真鼠标，button 是不是点在露出来的按钮上。
 * 鼠标：移上去露出，移开收起。触屏：tap 为真时第一下只露出来，第二下点到按钮后收起；为假时一直不给，鼠标露出来的也先撤掉。
 */
export function nextShown(now: Shown, on: "enter" | "leave" | "down" | "click", tap: boolean, mouse: boolean, button = false): Shown {
  if (mouse) return on === "enter" ? "mouse" : on === "leave" ? null : now;
  if (on === "down") return tap ? now : null;
  if (on === "click") return tap && !button ? "touch" : null;
  return now;
}

/**
 * 平时藏着、指着才露出来的按钮：返回露没露出来，和要挂到外层元素上的事件。tap 为假时只给鼠标用。
 * 不用 CSS 的 :hover：触屏轻点会先补一次悬停，按钮在同一下里冒出来又被点中（走查 11）。
 */
export function useReveal(tap: boolean) {
  const [shown, setShown] = useState<Shown>(null);
  const box = useRef<Element | null>(null);
  // 点击事件里不一定带指针类型，按下时记住。
  const mouse = useRef(true);
  // 触屏没有“移开”，点别处就收起。
  useEffect(() => {
    if (shown !== "touch") return;
    const onDown = (e: globalThis.PointerEvent) => {
      if (!(e.target instanceof Node && box.current?.contains(e.target))) setShown(null);
    };
    document.addEventListener("pointerdown", onDown);
    return () => document.removeEventListener("pointerdown", onDown);
  }, [shown]);
  const bind = {
    onPointerEnter: (e: PointerEvent) => setShown((now) => nextShown(now, "enter", tap, e.pointerType === "mouse")),
    onPointerLeave: (e: PointerEvent) => setShown((now) => nextShown(now, "leave", tap, e.pointerType === "mouse")),
    onPointerDown: (e: PointerEvent) => {
      box.current = e.currentTarget;
      mouse.current = e.pointerType === "mouse";
      setShown((now) => nextShown(now, "down", tap, mouse.current));
    },
    onClick: (e: MouseEvent) => {
      const button = e.target instanceof Element && Boolean(e.target.closest("button"));
      setShown((now) => nextShown(now, "click", tap, mouse.current, button));
    },
  };
  return [shown, bind] as const;
}
