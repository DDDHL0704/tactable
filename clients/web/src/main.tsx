import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import { App } from "./App";
import { installNetworkRetry } from "./api/retry";
import "./fonts/fonts.css";
import "./styles.css";

installNetworkRetry();

createRoot(document.getElementById("root")!).render(
  <StrictMode>
    <App />
  </StrictMode>,
);
