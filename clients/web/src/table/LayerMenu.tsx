import { useState } from "react";
import { useDismiss } from "../ui/dismiss";
import { IconLayers } from "../ui/icons";

/** 手机上的图层菜单：顶栏放不下 3D 开关，和地形标注一起收在这里（宽屏由样式表藏起来，用顶栏上的两个按钮）。选完就收起，好看地图。 */
export function LayerMenu(p: { canThreeD: boolean; threeD: boolean; onThreeD: () => void; artMode: boolean; overlay: boolean; onOverlay: () => void }) {
  const [open, setOpen] = useState(false);
  const ref = useDismiss<HTMLDivElement>(open, () => setOpen(false));
  const pick = (act: () => void) => () => {
    setOpen(false);
    act();
  };
  return (
    <div className="layer-menu" ref={ref}>
      <button className={open ? "icon on" : "icon"} title="图层" aria-expanded={open} onClick={() => setOpen((v) => !v)}>
        <IconLayers size={16} />
      </button>
      {open && (
        <div className="layer-pop">
          {p.canThreeD &&
            [false, true].map((solid) => (
              <button key={String(solid)} aria-pressed={p.threeD === solid} onClick={pick(() => p.threeD !== solid && p.onThreeD())}>
                {solid ? "立体" : "平面"}
              </button>
            ))}
          {p.artMode && (
            <button aria-pressed={p.overlay} onClick={pick(p.onOverlay)}>
              地形标注
            </button>
          )}
        </div>
      )}
    </div>
  );
}
