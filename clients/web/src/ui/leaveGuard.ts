/**
 * 站内换页前要先问一句的页面在这里登记（编辑器有没保存的改动时）。
 * 浏览器后退、前进只改网址片段，页面不会卸载，beforeunload 管不到，所以由 App 在 hashchange 时来问（审计 TAU-036）。
 * 同一时间只有一个页面，登记一个就够。
 */
let guard: (() => boolean) | null = null;

export function setLeaveGuard(g: (() => boolean) | null) {
  guard = g;
}

/** 能不能离开当前页：没人登记就能；登记了就让它问，答“取消”就留下。 */
export const mayLeave = () => !guard || guard();
