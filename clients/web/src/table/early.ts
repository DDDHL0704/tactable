// 上一步的结果还没看清，键先锁着：哪些等，哪些不等。

import type { Op } from "../api/types";
import type { MapViewProps } from "./MapView";

/** 会改变局面的都等键亮了再交；撤销和答复撤销随时可以。 */
export const tooEarly = (type: Op["type"], early: boolean) => early && !type.startsWith("undo");

/** 早先挑好的落点、骰子，现在替人答这一问吗：同一问只答一次；断着线交不出去，等连回来再答。 */
export const answerNow = (choiceId: string | undefined, met: string | undefined, early: boolean, online: boolean) =>
  choiceId !== undefined && choiceId !== met && !early && online;

/**
 * 锁着时的地图：要点的格子、转向钮先不亮，镜头照样先过去。marks 是锁着时还留着的标记。
 * pressed 是这一下按下去时锁着没有：松手时正好亮了，也不算。
 */
export function lockMap(map: MapViewProps, early: boolean, pressed: { current: boolean }, marks: MapViewProps["marks"]): MapViewProps {
  const act = <A extends unknown[]>(go: ((...a: A) => unknown) | undefined) =>
    go &&
    ((...a: A) => {
      const was = pressed.current;
      pressed.current = false;
      if (!early && !was) go(...a);
    });
  return {
    ...map,
    ...(early ? { reach: null, routeTo: undefined, marks, inRange: [], picked: undefined, landing: undefined, landed: undefined, doorPick: null, aim: undefined, dragLocked: true, rotations: undefined } : undefined),
    onSelectFigure: act(map.onSelectFigure)!,
    onCellClick: act(map.onCellClick)!,
    onFigureDrop: act(map.onFigureDrop)!,
    onTokenDrop: act(map.onTokenDrop),
    onSelectToken: act(map.onSelectToken)!,
    onDoorSlot: act(map.onDoorSlot),
    onDoorClick: act(map.onDoorClick),
    onRotate: act(map.onRotate),
  };
}
