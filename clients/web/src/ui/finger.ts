// 在捕获阶段听：有的按钮会拦住点击，不让它往上冒。写成对象是因为 Node 移除监听时不认单写一个 true，单元测试会移不掉。
const CAPTURE = { capture: true };

/** 等不到点击时（长按、浏览器没派发），最多等这么久就当手指这一下走完了。 */
const TAP_MS = 400;

/**
 * 盯着手指。触屏点一下，浏览器会补发一套鼠标事件，光看“鼠标移入”分不出是谁；指针事件只发真的那一种。
 * touching：最近碰页面的是不是手指。
 * afterTap：手指这一下走完（点击派发完，或变成了滑动）就调 done，已经走完的当场调；返回的函数用来取消。
 */
export function watchFinger(target: EventTarget) {
  let touching = false;
  let tapping = false;
  const isTouch = (e: Event) => (e as PointerEvent).pointerType !== "mouse";
  target.addEventListener("pointerover", (e) => (touching = isTouch(e)), CAPTURE);
  target.addEventListener("pointerdown", (e) => (tapping = isTouch(e)), CAPTURE);
  const ends = ["click", "pointercancel"];
  for (const end of ends) target.addEventListener(end, () => (tapping = false), CAPTURE);
  return {
    touching: () => touching,
    afterTap: (done: () => void) => {
      if (!tapping) {
        done();
        return () => {};
      }
      const stop = () => {
        clearTimeout(timer);
        for (const end of ends) target.removeEventListener(end, finish, CAPTURE);
      };
      const finish = () => {
        stop();
        done();
      };
      const timer = setTimeout(finish, TAP_MS);
      for (const end of ends) target.addEventListener(end, finish, CAPTURE);
      return stop;
    },
  };
}

/** 整个页面共用的一个。单元测试里没有 document。 */
export const finger = watchFinger(globalThis.document ?? new EventTarget());
