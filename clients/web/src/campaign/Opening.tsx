// 开局组牌的两屏：指挥官方选职业和几套议程，英雄方挑自选支线。挑法和画面都在 PickTable，这里只说各有什么可挑。
// 能选哪些、选几样由服务器给；提交的内容和旧面板一样。

import type { ReactNode } from "react";
import type { CardDef } from "../api/types";
import { zhName } from "../table/labels";
import { BigCard, CardText } from "./CardRack";
import { PickTable, type Picks, type PickStep } from "./PickTable";
import { deckTitle } from "./Preparation";
import type { PreparationState, SideDeckConfig, SideDeckState, Storybook } from "./story";

type Cards = Map<string, CardDef>;
/** then 是自己这一步做完轮到谁做什么。 */
type Shell = { then?: string | null; busy: boolean; error?: string | null; tools?: ReactNode; picks: Picks; onPicks: (picks: Picks) => void; onAside: () => void };

/** 能选的几套牌：一套里逐张列名字、价钱和效果；起始牌不用买。 */
function deckStep(key: "commander" | "agenda", ids: string[] | null | undefined, need: number, book: Storybook, cards: Cards): PickStep {
  const all = book.preparation?.decks ?? [];
  const decks = (ids ?? []).flatMap((id) => all.find((d) => d.id === id) ?? []);
  const name = (id: string) => (cards.get(id) ? zhName(cards.get(id)!) : id);
  const title = key === "commander" ? "职业" : "议程";
  return {
    key,
    title,
    need,
    short: (n) => (key === "commander" ? title : ` ${n} 套${title}`),
    options: decks.map((d, i) => ({ id: d.id, name: deckTitle(d, all, cards) ?? `${title} ${i + 1}`, list: d.cardIds.map(name).join("、") })),
    detail: (id) => {
      const d = decks.find((x) => x.id === id);
      return (
        <article className="rack-big off pick-deck">
          <h3>{d && (deckTitle(d, all, cards) ?? title)}</h3>
          <ul>
            {d?.cardIds.map((c) => (
              <li key={c}>
                <h4>
                  {name(c)}
                  {d.startingCardIds?.includes(c) ? <span>起始</span> : <b>{cards.get(c)?.cost ?? "?"}</b>}
                </h4>
                <CardText words card={cards.get(c)} />
              </li>
            ))}
          </ul>
        </article>
      );
    },
  };
}

/** 没得挑的先替玩家选上：只有一个职业，或者议程要全拿。 */
export function openingPicks(prep: PreparationState, need: number): Picks {
  const commanders = prep.commanderDeckIds ?? [], sets = prep.agendaSetIds ?? [];
  return { commander: commanders.length === 1 ? commanders : [], agenda: need > 0 && need >= sets.length ? sets : [] };
}

export function CommanderOpening({ book, prep, cards, picks, onSetup, ...shell }: Shell & { book: Storybook; prep: PreparationState; cards: Cards; onSetup: (deckId: string, setIds: string[]) => void }) {
  const need = prep.agendaSetsToChoose ?? book.preparation?.agenda?.setsToChoose ?? 0;
  const mine = { ...openingPicks(prep, need), ...picks };
  const steps = [deckStep("commander", prep.commanderDeckIds, 1, book, cards), ...(need > 0 ? [deckStep("agenda", prep.agendaSetIds, need, book, cards)] : [])];
  return <PickTable {...shell} seat="p1" steps={steps} picks={mine} done="确定开局" onDone={() => onSetup(mine.commander[0], mine.agenda)} />;
}

export function SideDeckOpening({ deck, config, cards, onChoose, ...shell }: Shell & { deck: SideDeckState; config: SideDeckConfig | null; cards: Cards; onChoose: (cardDefIds: string[]) => void }) {
  const all = deck.chooseOptions ?? [];
  const ally = (id: string) => all.find((o) => o.cardDefId === id)?.allyKey ?? null;
  // 同一个盟友的几张排在一起，好比较。
  const first = (o: (typeof all)[number]) => (o.allyKey ? all.findIndex((x) => x.allyKey === o.allyKey) : all.indexOf(o));
  const step: PickStep = {
    key: "side",
    title: "支线",
    need: config?.chooseCount ?? 0,
    short: (n) => ` ${n} 张支线`,
    options: [...all]
      .sort((a, b) => first(a) - first(b))
      .map((o) => {
        const c = cards.get(o.cardDefId);
        return { id: o.cardDefId, name: c ? zhName(c) : (o.missionId ?? o.cardDefId), art: c, words: `${c?.name ?? ""} ${c?.textZh ?? c?.text ?? ""}` };
      }),
    // 同一名盟友只能要一张：选另一张就是换过去，挑满了也能换。
    rival: (id, picked) => (ally(id) ? picked.find((x) => x !== id && ally(x) === ally(id)) : undefined),
    detail: (id) => <BigCard id={id} card={cards.get(id)} off />,
  };
  return <PickTable {...shell} seat="p2" steps={[step]} done="放进牌堆" onDone={() => onChoose(shell.picks.side ?? [])} />;
}
