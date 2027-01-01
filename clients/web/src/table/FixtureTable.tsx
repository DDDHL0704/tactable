import { useEffect, useRef, useState } from "react";
import type { TableView, TargetAsk } from "../api/types";
import type { Ping } from "./MapView";
import { Table, type TableActions } from "./Table";
import { askOp, askView, type AskScene, strikeLanding, whyOf } from "./askFixture";
import { attackMeasure, attackPackage, attackPreview, attackView, type AttackScene } from "./attackFixture";
import { answerBattle, beginBattle, surgePreview } from "./battleFixture";
import { answerCheck, beginCheck, checkPreview, checkView, forcedChecks } from "./checkFixture";
import { foePackage, foeTurn, foeView } from "./foeFixture";
import { applyFixtureOp, fixtureCampaignView, fixtureDeployView, fixtureInsertedView, fixturePackage, fixtureView } from "./fixture";
import { armsView, bigView, goalOp, type GoalStage, goalView, cardSteps, costsView, crowdView, landingOf, landView, missionPackage, missionPurse, missionView, openCrate, openGroupsView, payStrain, pickHero, stepsView, swapView, undoOp, undoView, walkReach, walkView, withRoute } from "./missionFixture";
import { caughtUp, useFollow } from "./useFollow";

/** 以前的服务器：不给逐步明细，等人重掷时合计也还没算出来，待选里只有文字，没写是哪颗骰、花几点；战报也只有文字，没写是哪张骰卡。 */
const plain = (v: TableView): TableView => ({
  ...v,
  action: v.action?.choice
    ? { ...v.action, choice: { ...v.action.choice, purpose: undefined, options: v.action.choice.options?.map(({ dieIndex: _, dieId: __, surgeCost: ___, ...o }) => o) } }
    : v.action,
  log: v.log.map(({ kind: _, rollId: __, undoneSeq: ___, ...l }) => l),
  rolls: v.rolls.map((r) => {
    const open = !r.applied && v.action?.choice?.rollId === r.id && v.action.choice.kind !== "surge";
    return { ...r, steps: undefined, tally: open ? { damage: 0, surge: 0, accuracy: 0, block: 0, evade: 0, dodge: 0, netSurge: 0, netDamage: 0, hit: null } : r.tally };
  }),
});

/** 和服务器一样，待选的选项只发给选择方；另一方只知道有几项。 */
function asSeen(v: TableView): TableView {
  const choice = v.action?.choice;
  return v.action && choice && v.action.waitingFor !== v.you ? { ...v, action: { ...v.action, choice: { optionCount: choice.optionCount, waitText: choice.waitText } } } : v;
}

/**
 * 不连服务器的本地样例，只用来调界面。测量没有几何库，返回空结果；移动范围只有任务样例写死了几格。
 * 默认坐红方；#/fixture/p2 坐蓝方，看英雄方才有的操作（比如领补给箱）。
 * #/fixture/campaign 是战役版（分激活和状态阶段、英雄疲劳），同样可以加 /p2。
 * #/fixture/inserted 是插入行动（移动后接着攻击，#323）；加 /p2 看另一方只剩“等红方选择”。
 * #/fixture/attack 是攻击确认和战斗过程，加 /p2 是英雄方打人；/dice 自己挑骰子，/confirm 效果引出的攻击，/old 服务器没有攻击预览和逐步明细，
 * /watch 是坐着看对方打过来，/wound 是把英雄打到负伤。轮到对方选的，过两秒自己选第一项。
 * #/fixture/check/p2 是检定确认和检定过程，/old 没有互动预览，/watch 是效果逼自己的两枚棋子检定。
 * #/fixture/foe 是对方连着走五步，一口气推过来，看桌面一步步放；/hits 看棋子头上冒的字，/hurt 看掉血的几种来路、改地形、东西拿走和换目标，/story 看触发剧情，/round 看战役换轮，/score 看遭遇战换轮。
 * #/fixture/mission 是有剧本的任务：四名英雄带牌，看常驻状态和指挥官方的剧本。
 * #/fixture/mission/walk 是其中一名英雄正要移动，看每格的花费和沿路走的动画。
 * #/fixture/mission/groups 是开局前指挥官方选开放组。
 * #/fixture/mission/strain 是移动点不够、补疲劳才走得远；走一趟要等一会儿，看没走完时键都按不动，/strain/stuck 是没走成、还能接着走。
 * #/fixture/mission/costs/3 是手里有三个能力可用（1～6），看底座上那排键。
 * #/fixture/mission/crowd/7 是指挥官方有七组（4～7），看手机上那排头像放不下时怎么划；加 /p2 从英雄方看。
 * #/fixture/mission/undo 是对方想撤销，等自己答复；自己点撤销就看等对方那一条。
 * #/fixture/mission/steps 是走了六步，看对局记录里撤到哪一步；/steps/ask 是对方要一次撤四步。
 * #/fixture/mission/crate 是英雄方开出一张当场用掉、亮出对方手牌的情报；/crate/keep 是收进手里的。加 /p2 是开箱的那一席。
 * #/fixture/mission/cards 是牌换地方的几种：抽、打出又弃掉、洗、转交、用完移出、亮一张压底、看不到去向。加 /p2 看另一席。
 * #/fixture/mission/swap 是刚选了人还没动，点别的英雄直接换。
 * #/fixture/mission/arms 是手里两把武器、还没开火；/arms/used 是刚用第二把打过，加 /p2 是他自己那一席。
 * #/fixture/mission/goal/win 是再做一步就赢；/goal/near 是能完成目标但不马上赢，/goal/far 是还差人数和距离。加 /p1 看对方那一席。
 * #/fixture/mission/big 是占四格的单位正要走，看落地占哪四格、从那里打得到谁；big/turn 是占两格、原地能转向的，过几秒斥候走一段。
 * #/fixture/mission/gift、/dash 是两问并成一问：给谁移动点、付费后走到哪；/strike 是插进来走一步再打；/why 是点了打不了、互动不了的几种原因，/why/slow 每走一步都要等一会儿。
 * #/fixture/mission/land 是指挥官方正要放一架占两格的机枪，看整个底座的预览和换朝向；加 /p2 看另一方写着在等什么。
 */
export function FixtureTable() {
  const scene = /^#\/fixture\/attack(?:\/(dice|confirm|old|watch|wound|push))?/.exec(location.hash);
  const check = /^#\/fixture\/check(?:\/(old|watch))?/.exec(location.hash);
  const mission = location.hash.startsWith("#/fixture/mission");
  const asks = /\/mission\/(gift|dash|strike|why)/.test(location.hash);
  const foe = /^#\/fixture\/foe(?:\/(hits|hurt|story|round|score))?/.exec(location.hash);
  const [first] = useState(() => {
    const hash = location.hash;
    if (foe) return foeView(hash.endsWith("/p2") ? "p2" : "p1", foe[1]);
    if (hash.endsWith("/walk")) return walkView();
    if (hash.endsWith("/groups")) return openGroupsView();
    if (hash.endsWith("/deploy")) return fixtureDeployView;
    if (hash.includes("/strain")) return walkView(5);
    const costs = /\/mission\/costs\/(\d)$/.exec(hash);
    if (costs) return costsView(Number(costs[1]));
    const crowd = /\/mission\/crowd\/(\d)/.exec(hash);
    if (crowd) return crowdView(hash.endsWith("/p2") ? "p2" : "p1", Number(crowd[1]));
    if (hash.includes("/steps")) return stepsView(hash.endsWith("/p2") ? "p2" : "p1", hash.includes("/steps/ask"));
    if (hash.includes("/swap")) return swapView();
    if (hash.includes("/arms")) return armsView(hash.endsWith("/p2") ? "p2" : "p1", hash.includes("/arms/used"));
    if (hash.includes("/big")) return bigView(hash.endsWith("/turn"));
    const ask = /\/mission\/(gift|dash|strike|why)/.exec(hash);
    if (ask) return askView(ask[1] as AskScene);
    const goal = /\/goal\/(far|near|win)/.exec(hash);
    if (goal) return goalView(hash.endsWith("/p1") ? "p1" : "p2", goal[1] as GoalStage);
    if (hash.includes("/undo")) return undoView(hash.endsWith("/p2") ? "p2" : "p1");
    if (hash.includes("/land")) return { ...landView(), you: hash.endsWith("/p2") ? ("p2" as const) : ("p1" as const) };
    if (check) return checkView(check[1], hash.endsWith("/p2") ? "p2" : "p1");
    if (scene) return attackView((scene[1] ?? "attack") as AttackScene, hash.endsWith("/p2") ? "p2" : "p1");
    if (mission) return missionView(hash.endsWith("/p2") ? "p2" : "p1");
    const base = hash.startsWith("#/fixture/campaign") ? fixtureCampaignView : hash.startsWith("#/fixture/inserted") ? fixtureInsertedView : fixtureView;
    return location.hash.endsWith("/p2") ? { ...base, you: "p2" as const } : base;
  });
  const [pings, setPings] = useState<Ping[]>([]);
  // 连着发的操作（比如攻击后自动扣行动）要接在上一步的结果上，不能用渲染时的旧桌面。
  const latest = useRef(first);
  const { follow, push } = useFollow(asSeen(first));
  const put = (next: TableView) => {
    latest.current = next;
    push(asSeen(next));
  };
  const view = follow!.live;
  const past = useRef<TableView[]>([]);
  const show = (next: TableView) => {
    past.current.push(latest.current);
    put(scene?.[1] === "old" ? plain(next) : next);
    return { ok: true, seq: latest.current.seq };
  };
  // 对方那一边没有人，替他点：看戏的那一场先等两秒半再打过来。
  const asked = latest.current.action;
  const waiting = asked?.choice && asked.waitingFor !== view.you ? asked.choice.id : null;
  useEffect(() => {
    if (!scene || !waiting) return;
    const t = setTimeout(() => show(answerBattle(latest.current, latest.current.action!.choice!.options![0].id)), 4500);
    return () => clearTimeout(t);
  }, [waiting]);
  useEffect(() => {
    if (scene?.[1] !== "watch") return;
    const t = setTimeout(() => show(beginBattle(latest.current, { attackerFigureId: "f9", target: { kind: "figure", id: "f4" }, weaponCardId: "w1" })), 2500);
    return () => clearTimeout(t);
  }, []);
  useEffect(() => {
    if (check?.[1] !== "watch") return;
    const t = setTimeout(() => show(forcedChecks(latest.current)), 2500);
    return () => clearTimeout(t);
  }, []);
  useEffect(() => {
    if (!location.hash.includes("/mission/crate")) return;
    const t = setTimeout(() => put(openCrate(latest.current, !location.hash.includes("/keep"))), 1200);
    return () => clearTimeout(t);
  }, []);
  useEffect(() => {
    if (!location.hash.includes("/mission/cards")) return;
    const timers = cardSteps(first).map((step, i) => setTimeout(() => put(step), 2500 + i * 3500));
    return () => timers.forEach(clearTimeout);
  }, []);
  useEffect(() => {
    if (!location.hash.endsWith("/big/turn")) return;
    const op = { type: "figure.move", figureId: "mf0", x: 4, y: 8 } as const;
    const t = setTimeout(() => {
      const v = latest.current;
      const gone = withRoute(v, applyFixtureOp(v, op).view, op);
      put({ ...gone, action: v.action, log: gone.log.map((l, i) => (i === gone.log.length - 1 ? { ...l, seat: "p2" } : l)) });
    }, 8000);
    return () => clearTimeout(t);
  }, []);
  useEffect(() => {
    if (!foe) return;
    // 轮到自己做的那几步（红方自己增援）要看完上一步才会去点，隔几秒再走。掉血那组一步步隔开，攒着来会直接跳到最新一步。
    let at = 2500;
    const timers = foeTurn(first, foe[1]).map((step) => {
      if (step.log.at(-1)!.seat === step.you) at += 6000;
      if (foe[1] === "hurt") at += 1600;
      return setTimeout(() => put(step), at);
    });
    return () => timers.forEach(clearTimeout);
  }, []);
  const actions: TableActions = {
    do: caughtUp(follow, async (raw) => {
      if ((location.hash.includes("/strain") && raw.type === "figure.move" && raw.strain) || (location.hash.includes("/slow") && /move$/.test(raw.type))) {
        await new Promise((done) => setTimeout(done, 1800));
        if (location.hash.endsWith("/stuck")) return { ok: false, error: "那一格走不过去" };
      }
      if (check && raw.type === "interact") return show(beginCheck(latest.current, raw as unknown as Parameters<typeof beginCheck>[1]));
      if (check && raw.type === "choice.resolve") return show(answerCheck(latest.current, raw.optionId as string));
      if (scene && raw.type === "attack.declare") return show(beginBattle(latest.current, raw as unknown as Parameters<typeof beginBattle>[1]));
      if (scene && raw.type === "choice.resolve") {
        const choice = latest.current.action?.choice;
        if (choice?.kind !== "attack.confirm") return show(answerBattle(latest.current, raw.optionId as string, raw.nextSurgeIds as string[] | undefined));
        const a = choice.attack!;
        return raw.optionId === "attack"
          ? show(beginBattle({ ...latest.current, action: { ...latest.current.action!, choice: undefined } }, { attackerFigureId: a.attackerFigureId, target: a.target!, weaponCardId: a.weaponCardId ?? undefined }))
          : show({ ...latest.current, seq: latest.current.seq + 1, action: { ...latest.current.action!, waitingFor: null, choice: undefined } });
      }
      if ((scene || check) && raw.type === "undo" && past.current.length) {
        const back = past.current.pop()!;
        put({ ...back, seq: latest.current.seq + 1 });
        return { ok: true, seq: latest.current.seq };
      }
      if (location.hash.includes("/swap") && raw.type === "activation.start") return show(pickHero(latest.current, raw.groupId as string));
      const done = location.hash.includes("/goal/") ? goalOp(latest.current, raw) : asks && askOp(latest.current, raw);
      if (done) return show(done);
      if (mission && raw.type === "action.strainMove") return show(payStrain(latest.current));
      const talk = mission && undoOp(latest.current, raw);
      if (talk) {
        put(talk);
        // 对面没有人：替他想两秒半，不同意。
        if (raw.type === "undo") setTimeout(() => latest.current.undoRequest && put(undoOp(latest.current, { type: "undo.answer", accept: false })!), 2500);
        return { ok: true, seq: latest.current.seq };
      }
      // 补疲劳走过去是一步：付完不单独占一个步骤号。
      const from = mission && raw.type === "figure.move" && raw.strain ? { ...payStrain(latest.current, raw.strain as number), seq: latest.current.seq } : latest.current;
      const r = applyFixtureOp(from, raw);
      put(mission && r.result.ok ? withRoute(from, r.view, raw) : r.view);
      return r.result;
    }),
    takeSeat: async () => ({ ok: true }),
    queryReach: async (_, mp) => ({ cells: mission ? walkReach(mp) : [] }),
    queryLanding: async (_, x, y) => (location.hash.includes("/strike") ? strikeLanding : landingOf)(latest.current, x, y),
    ...(asks ? { queryTargetReason: async (ask: TargetAsk) => whyOf(latest.current, ask) } : {}),
    queryMeasure: async (from, to) => (scene ? attackMeasure(latest.current, from, to) : { distance: null, adjacent: false, los: false, losLines: null }),
    queryCommandPlays: async () => ({ viewOrder: 0, canSubmit: false, cards: [] }),
    queryAttackPreview: async (request) => (scene && scene[1] !== "old" ? attackPreview(latest.current, request) : null),
    querySurgePreview: async (request) => surgePreview(latest.current, request),
    queryInteractionPreview: async (request) => (check && check[1] !== "old" ? checkPreview(latest.current, request) : null),
    ping: (x, y) => {
      const id = Date.now();
      setPings((list) => [...list, { id, x, y, seat: view.you }]);
      setTimeout(() => setPings((list) => list.filter((p) => p.id !== id)), 2200);
    },
    chat: (text) => put({ ...latest.current, chat: [...latest.current.chat, { at: new Date().toISOString(), seat: view.you, nickname: "我", text }] }),
  };
  return <Table view={follow!.view} follow={follow} pkg={foe ? foePackage : scene || check ? attackPackage : mission ? missionPackage : fixturePackage} actions={actions} connection="online" pings={pings} purse={mission ? missionPurse : null} />;
}
