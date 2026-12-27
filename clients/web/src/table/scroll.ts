type Span = { top: number; bottom: number };

/** el 要在滚动框 box 里露全还差多少：正数往下滚，负数往上滚，已经露全就是 0。比框还高时对齐上沿。 */
export function scrollOffset(el: Span, box: Span): number {
  if (el.top < box.top || el.bottom - el.top > box.bottom - box.top) return el.top - box.top;
  return Math.max(0, el.bottom - box.bottom);
}
