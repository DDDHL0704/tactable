/**
 * 网络偶发断开时自动重读。
 *
 * 朋友经远程工具的端口映射连进来时，部分请求会在网络层直接断掉，浏览器只报 "Failed to fetch"，
 * 同一个地址单独打开又是好的。这类失败重读一两次就过，所以：
 * - fetch 的 GET、HEAD 遇到网络错误（TypeError）按 DELAYS 等一会再读；写请求不自动重发，免得重复执行；
 *   调用方主动取消（signal 已 aborted）的不重试。
 * - 页面里 /api/assets/ 的 <img> 和 SVG <image> 加载失败时，换个查询参数重新加载。
 *   资源接口不看查询参数；成功后浏览器按 immutable 缓存，后面不会再请求。
 * 业务错误（4xx、5xx）照常交给调用方，这里不管。
 */
const DELAYS = [400, 1000, 2000, 4000];

const wait = (ms: number) => new Promise((r) => setTimeout(r, ms));

export function installNetworkRetry() {
  const raw = window.fetch.bind(window);
  window.fetch = async (input: RequestInfo | URL, init?: RequestInit) => {
    const req = input instanceof Request ? input : null;
    const method = (init?.method ?? req?.method ?? "GET").toUpperCase();
    if (method !== "GET" && method !== "HEAD") return raw(input, init);
    for (let i = 0; ; i++) {
      try {
        return await raw(input, init);
      } catch (e) {
        const aborted = init?.signal?.aborted || req?.signal.aborted;
        if (aborted || !(e instanceof TypeError) || i >= DELAYS.length) throw e;
        console.warn(`读取失败，${DELAYS[i]}ms 后重试（第 ${i + 1} 次）`, req?.url ?? String(input), e.message);
        await wait(DELAYS[i]);
      }
    }
  };

  // error 事件不冒泡，在捕获阶段统一接住页面里所有图片。
  document.addEventListener(
    "error",
    (ev) => {
      const el = ev.target;
      const isImg = el instanceof HTMLImageElement;
      if (!isImg && !(el instanceof SVGImageElement)) return;
      const attr = isImg ? "src" : "href";
      const src = el.getAttribute(attr);
      if (!src?.startsWith("/api/assets/")) return;
      // 次数记在地址里：同一个节点换了图，次数跟着从头算。
      const tries = Number(/\?retry=(\d+)$/.exec(src)?.[1] ?? 0);
      if (tries >= DELAYS.length) return;
      const next = `${src.split("?")[0]}?retry=${tries + 1}`;
      console.warn(`图片加载失败，${DELAYS[tries]}ms 后重试`, src);
      setTimeout(() => {
        // 等的时候这个节点可能已经换了图（撤销换图就会），再写就把旧图贴了回去（ZS-039）。
        if (el.getAttribute(attr) === src) el.setAttribute(attr, next);
      }, DELAYS[tries]);
    },
    true,
  );
}

/** 不在页面里的图片（3D 贴图）用这个重试：失败时等一会再调 load，次数用完交给 onFail。 */
export function retryLater(attempt: number, load: () => void, onFail?: () => void) {
  if (attempt >= DELAYS.length) return onFail?.();
  setTimeout(load, DELAYS[attempt]);
}
