/** 刚点的按钮。这次点击处理完就忘掉，免得把快捷键、点地图发的操作算到它头上。 */
let pressed: Element | null = null;

export function watchPresses() {
  const note = (e: MouseEvent) => {
    pressed = e.target instanceof Element ? e.target.closest("button") : null;
    setTimeout(() => (pressed = null));
  };
  window.addEventListener("click", note, true);
  return () => window.removeEventListener("click", note, true);
}

/** 操作过了半秒还没回话，就把点它的按钮变暗；大多数操作很快，一点就暗会闪。 */
export function dimPressed(reply: Promise<unknown>) {
  const button = pressed;
  if (!button) return;
  const timer = setTimeout(() => button.setAttribute("data-waiting", ""), 500);
  const done = () => {
    clearTimeout(timer);
    button.removeAttribute("data-waiting");
  };
  reply.then(done, done);
}
