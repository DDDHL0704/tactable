import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import { App } from "./App";
import { installNetworkRetry } from "./api/retry";
import "./fonts/fonts.css";
import "./styles.css";

installNetworkRetry();
// 只有 Windows 换成自绘的细滚动条（styles.css 的 .own-bars）；Mac 和手机的本来就细。
if (navigator.platform.startsWith("Win")) document.documentElement.classList.add("own-bars");

createRoot(document.getElementById("root")!).render(
  <StrictMode>
    <App />
  </StrictMode>,
);
