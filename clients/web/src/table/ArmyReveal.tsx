import { useEffect, useMemo, useState } from "react";
import { assetUrl } from "../api/rest";
import type { ContentPackage, Seat, TableView, UnitDef } from "../api/types";
import { CardRow } from "./CardArea";
import { origName, zhName } from "./labels";
import { UnitPeek, usePinned } from "./Peek";
import { armiesOpen, armyPoints, upgradesOf } from "./roster";
import { cardImage } from "./UnitStats";

const SEATS: Seat[] = ["p1", "p2"];
/** 记着哪个房间的阵容公开后还没看：刷新页面照样亮，看过就删。 */
const DUE = "army-reveal";

/**
 * 双方阵容要不要亮出来，和看完收起。服务器在后一方确认的同一步里就接着部署，中间没有停顿，所以由各自的页面停这一下，
 * 只挡自己，不挡对方。组军期里先记下“还没看”，公开的那份桌面一到就亮；撤销部署再来一遍，看过的不重复亮。
 */
export function useArmyReveal(view: TableView): [boolean, () => void] {
  const [due, setDue] = useState(() => sessionStorage.getItem(DUE));
  const hidden = (view.skirmishReadySeats?.length ?? 2) < 2;
  useEffect(() => {
    if (!hidden) return;
    sessionStorage.setItem(DUE, view.roomId);
    setDue(view.roomId);
  }, [hidden, view.roomId]);
  const close = () => {
    sessionStorage.removeItem(DUE);
    setDue(null);
  };
  return [armiesOpen(view, due === view.roomId), close];
}

/** 双方确认后一起亮出的阵容：左右对着摆，部署组、升级牌、合计费用；指令牌不公开，不提。点单位或牌看大图。 */
export function ArmyReveal({ view, pkg, units, onClose }: { view: TableView; pkg: ContentPackage; units: Map<string, UnitDef>; onClose: () => void }) {
  const cards = useMemo(() => new Map(pkg.cards.map((c) => [c.id, c])), [pkg]);
  type Look = { unit: UnitDef; seat: Seat; rect: DOMRect };
  // 鼠标指着就放大；触屏没有悬停，点开看，再点或点别处收起。
  const [hover, setHover] = useState<Look | null>(null);
  const [open, setOpen] = usePinned<Look>();
  const look = open ?? hover;
  return (
    <div className="modal-backdrop">
      <section className="army-reveal" role="dialog" aria-label="双方阵容">
        <div className="reveal-sides">
          {SEATS.map((seat) => {
            // 同一种单位带了几组就合成一行，写 ×N。
            const groups = view.groups.filter((g) => g.owner === seat);
            const kinds = [...new Set(groups.map((g) => g.unitDefId))].flatMap((id) => units.get(id) ?? []);
            const upgrades = upgradesOf(view, seat, cards);
            return (
              <div key={seat} className={`reveal-side ${seat}`}>
                <header>
                  <strong>
                    {view.seats[seat].label}
                    {view.seats[seat].nickname && <small>{view.seats[seat].nickname}</small>}
                  </strong>
                  <b>
                    {armyPoints(view, seat, units, cards)}
                    <small>点</small>
                  </b>
                </header>
                <ul>
                  {kinds
                    .sort((a, b) => b.cost - a.cost)
                    .map((unit) => {
                      const count = groups.filter((g) => g.unitDefId === unit.id).length;
                      return (
                        <li key={unit.id}>
                          <button
                            data-pin
                            aria-expanded={open?.unit === unit && open.seat === seat}
                            onPointerEnter={(e) => e.pointerType === "mouse" && setHover({ unit, seat, rect: e.currentTarget.getBoundingClientRect() })}
                            onPointerLeave={() => setHover(null)}
                            onClick={(e) => setOpen(open?.unit === unit && open.seat === seat ? null : { unit, seat, rect: e.currentTarget.getBoundingClientRect() })}
                          >
                            <span className={`unit-art ${seat} s`}>{unit.image ? <img src={assetUrl(unit.image)} alt="" /> : <span>{zhName(unit).slice(0, 1)}</span>}</span>
                            <span className="reveal-name" title={origName(unit)}>
                              {zhName(unit)}
                              {count > 1 && <b> ×{count}</b>}
                            </span>
                            <span className="unit-cost">{unit.cost * count}</span>
                          </button>
                        </li>
                      );
                    })}
                </ul>
                {upgrades.length > 0 && <CardRow kind="play" cards={upgrades} defs={cards} seat={seat} mine={false} onMove={() => {}} onExhaust={() => {}} onRemove={() => {}} />}
              </div>
            );
          })}
        </div>
        <button className="primary" autoFocus onClick={onClose}>
          进入部署
        </button>
        {look && <UnitPeek unit={look.unit} seat={look.seat} rect={look.rect} art={cardImage(look.unit, pkg)} pinned={open !== null} />}
      </section>
    </div>
  );
}
