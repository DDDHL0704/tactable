// 开局组牌两屏的样例（#/fixture/story?s=prep&step=setup&seat=p1 或 step=side&seat=p2，地址另带 ?pages=bridge）：能挑能换，不连服务器。

import { useState } from "react";
import type { CardDef } from "../api/types";
import { MuteButton } from "../ui/sound";
import { CommanderOpening, SideDeckOpening } from "./Opening";
import type { Picks } from "./PickTable";
import { prepSetup } from "./prepFixture";

const NAMES = ["走私名单", "夜航灯号", "封锁码头", "买通更夫", "断缆", "雾里开船", "旧账本", "空箱计"];
const SIDES = ["灯塔看守", "沉船里的箱子", "失踪的领航员", "码头罢工", "雾中信号", "盐仓失火", "老船长的海图", "第七号泊位", "潮汐表", "暗礁", "夜班医生", "最后一班渡轮", "锈蚀的锚", "空信封"];

export function OpeningSample({ side }: { side: boolean }) {
  const [picks, setPicks] = useState<Picks>({});
  const log = (what: string) => console.info(`样例组牌：${what}`);
  const shell = { busy: false, tools: <MuteButton />, picks, onPicks: setPicks, onAside: () => log("战役页") };
  if (side) {
    const cards = SIDES.map((name, i): CardDef => ({ id: `s${i}`, name, deck: "支线", text: `地点　${i % 2 ? "旧港" : "外海"}。\n奖励　「${NAMES[i % NAMES.length]}」。\n\n传来的消息只有一句话，剩下的得自己去看。` }));
    return (
      <SideDeckOpening
        {...shell}
        cards={new Map(cards.map((c) => [c.id, c]))}
        config={{ personal: [], chosen: [], random: [], chooseCount: 4, randomCount: 4, drawAfterFirst: 2, drawAfterSide: 1 }}
        // 第一张和最后一张是同一名盟友，只能要一张。
        deck={{ built: false, revealed: [], remaining: 0, needsChoice: true, chooseOptions: cards.map((c, i) => ({ cardDefId: c.id, missionId: `m${i}`, allyKey: i === 0 || i === cards.length - 1 ? "看守" : null })) }}
        onChoose={(ids) => log(`放进牌堆 ${ids.join()}`)}
      />
    );
  }
  const { book, cards, prep } = prepSetup();
  const plots = book.preparation!.decks.filter((d) => d.kind === "agenda");
  const agendas = NAMES.map((name, i) => ({ ...plots[i % plots.length], id: `a${i}`, name, nameZh: name }));
  return (
    <CommanderOpening
      {...shell}
      book={{ ...book, preparation: { ...book.preparation!, decks: [...book.preparation!.decks.filter((d) => d.kind !== "agenda"), ...agendas] } }}
      cards={cards}
      prep={{ ...prep, agendaSetIds: agendas.map((d) => d.id), agendaSetsToChoose: 3 }}
      onSetup={(deck, sets) => log(`确定开局 ${deck} ${sets.join()}`)}
    />
  );
}
