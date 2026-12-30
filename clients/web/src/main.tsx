import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import { App } from "./App";
import { installNetworkRetry } from "./api/retry";
import "./fonts/fonts.css";
import "./styles.css";

installNetworkRetry();
// 系统滚动条占地方的（Windows、插着鼠标的 Mac）换成自绘的细条（styles.css 的 .own-bars）；浮在内容上面的那种本来就细，不动。
const probe = document.createElement("div");
probe.style.cssText = "position:absolute;top:-99px;width:50px;height:50px;overflow:scroll";
document.body.append(probe);
document.documentElement.classList.toggle("own-bars", probe.offsetWidth > probe.clientWidth);
probe.remove();

createRoot(document.getElementById("root")!).render(
  <StrictMode>
    <App />
  </StrictMode>,
);
