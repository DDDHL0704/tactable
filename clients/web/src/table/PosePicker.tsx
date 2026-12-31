import type { Pose } from "./landing";

/** 放占好几格的棋子时待选区里的两样：朝向开关；onPlace 是已经看好位置、等确认时才有，walks 是走过去、不是放下来。 */
export type LandingControl = { pose?: Pose; poses: Pose[]; onPose: (p: Pose) => void; onPlace?: () => void; walks?: boolean };

export function PosePicker({ pose, poses, onPose, onPlace, walks, sending }: LandingControl & { sending: boolean }) {
  return (
    <>
      {poses.length > 0 && (
        <span className="choice-pose" role="group" aria-label="朝向">
          {(["wide", "tall"] as const).map((p) => (
            <button key={p} aria-pressed={pose === p} disabled={!poses.includes(p)} title={poses.includes(p) ? undefined : "这样放不下"} onClick={() => onPose(p)}>
              <i className={p} />
              {p === "wide" ? "横放" : "竖放"}
            </button>
          ))}
        </span>
      )}
      {onPlace && (
        <button className="primary" disabled={sending} onClick={onPlace}>
          {walks ? "走过去" : "放在这里"}
        </button>
      )}
    </>
  );
}
