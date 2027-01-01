const base = 'http://127.0.0.1:5277';

async function create(page) {
  await page.goto(base);
  const player = await page.evaluate(() => JSON.parse(localStorage.getItem('tactable.identity')).playerId);
  async function post(path, data) {
    const r = await page.request.post(base + '/api/' + path, { headers: { 'X-Player-Id': player }, data });
    if (!r.ok()) throw Error(path + ' ' + r.status() + ' ' + (await r.text()).slice(0, 350));
    return r.json();
  }
  const side = { items: [], values: [] };
  const { id } = await post('campaigns', {
    name: '仓库演练', packageId: 'walk-demo', storybookId: 'supply-route', seat: 'p1',
    sides: { p1: side, p2: side },
    heroes: ['scout', 'porter'].map((id, i) => ({ id, unitDefId: id, name: ['侦察员','搬运员'][i] })),
  });
  await post('campaigns/' + id + '/preparation/setup', { version: 0, commanderDeckId: 'commander', agendaSetIds: ['agenda'] });
  const { roomId } = await post('rooms', { name: '仓库演练', mode: 'campaign', campaignId: id, missionId: 'recover', version: 1 });
  return { id, roomId };
}

module.exports = async ({ browser, open, desktop, phone, log, shot }) => {
  let i = 0;
  async function record(p, action, expected, wait = 650) {
    await p.waitForTimeout(wait);
    const name = String(++i).padStart(3, '0');
    await shot(p, name);
    const keys = await p.locator('button:visible').evaluateAll(bs =>
      bs.map(b => b.innerText || b.title).filter(Boolean).join(' / ').slice(-240));
    const hits = p.view?.log?.slice(-5).flatMap(l => l.changes || []).filter(c => c.kind === 'damage');
    if (hits?.length) log(name+' 伤害 '+hits.map(c=>[c.reason,c.conditionId,c.amount].join('/')).join(' '));
    log([name, action, expected, p.view?.seq ?? '-', p.view?.action.choice?.kind ?? '-', keys.replaceAll('\n', ' ')].join(' | '));
  }
  async function press(p, button, action, expected, wait) {
    const key = button.filter({ visible: true }).first();
    if (p.viewportSize().width === 390) await key.tap({ timeout: 7000 });
    else await key.click({ timeout: 7000 });
    await record(p, action, expected, wait);
  }
  async function story(p) {
    for (let n = 0; n < 5; n++) {
      const key = p.locator('button.story-go:visible:not(.me-foot *), .foe-beat > button:visible');
      if (!await key.count()) break;
      await press(p, key, '继续', '下段简报或桌面');
    }
  }
  async function switchMap(p, flat) {
    if (!!await p.locator('.map > svg:visible').count() === flat) return;
    await press(p,p.locator('button[title="工具"]'),'工具','切换地图',150);
    await press(p,p.getByRole('button',{name:flat?'切回平面':'3D 桌面'}),'切换地图',flat?'平面':'立体',950);
  }
  async function cell(p, {x,y}, action, wait=850) {
    await switchMap(p,true);
    const at = await p.locator('.map > svg > g[transform]').first().evaluate((g, [x,y]) => {
      const a = new DOMPoint((x+.5)*48, (y+.5)*48).matrixTransform(g.getScreenCTM());
      return [a.x,a.y];
    },[x,y]);
    if (p.viewportSize().width === 390) await p.touchscreen.tap(...at);
    else await p.mouse.click(...at);
    if (action) await record(p,action+' '+x+','+y,'落点与选择一致',wait);
  }
  async function answer(p, option) {
    const c = p.view.action.choice;
    if (option.cell) return cell(p, option.cell, c.kind);
    const cards = p.locator('button.choice-card:visible, .choice-panel.mine .choice-options button:visible');
    const key = await cards.count() ? cards.nth(c.options.findIndex(o=>o.id===option.id))
      : p.locator('.choice-panel.mine button:visible').nth(c.options.findIndex(o=>o.id===option.id));
    await press(p, key, c.kind + '/' + option.id, '进入下一问或完成操作');
  }
  async function place(p) {
    for (let n = 0; n < 6; n++) {
      await story(p);
      const c = p.view?.action.choice;
      if (c?.kind==='campaign.reward' || !c?.options?.length) break;
      log(JSON.stringify(c.options.map(o => o.id)));
      log(JSON.stringify(c.options[0]));
      const before = c.id;
      await answer(p, c.options.find(o => o.cell?.x===1 && o.cell.y===3) ?? c.options[0]);
      if (before === p.view?.action.choice?.id) {
        if (c.options[0].id.startsWith('kit')) await answer(p,c.options[0]);
        break;
      }
    }
  }
  log('图 | 做了什么 | 应见 | 实见步号 | 待选 | 页面上的键');
  const { id, roomId } = await create(desktop);
  function observe(p) {
    p.on('websocket', ws => ws.on('framereceived', ({payload}) => {
      for (const part of payload.toString().split('\x1e').filter(Boolean)) {
        let data;
        try { data = JSON.parse(part); } catch { continue; }
        const v = data.arguments?.[0] ?? data.result;
        if (v?.action) p.view = v;
      }
    }));
  }
  const room = base + '/#/room/' + roomId;
  const camp = base + '/#/campaign/' + id;
  async function changeDevice(old, mobile) {
    await old.goto(camp);
    const code = await old.locator('.seat-code b').first().innerText();
    await record(old, '查看恢复码', '显示本席恢复码');
    const p = await open(browser, mobile);
    observe(p);
    await p.goto(camp + '/join');
    await p.getByPlaceholder('恢复码').fill(code);
    await press(p, p.locator('form.code-entry button'), '新设备坐回', '回到同一间房', 2600);
    await record(old, '查看原设备', '原席已退出');
    await story(p);
    return p;
  }
  for (const p of [desktop, phone]) {
    observe(p);
    await p.goto(room);
    await p.locator('.briefing button.story-go').waitFor();
    await record(p, '打开房间', '开局简报');
    await story(p);
    if (p === phone) await press(p, p.locator('.desk-key.p2, .seat-btn.p2'), '入席', '摆放英雄', 1500);
    log(JSON.stringify(p.view?.action.choice)?.slice(0, 550));
  }
  try {
    await place(phone);
    for (const p of [desktop, phone]) {
      await p.reload();
      await record(p, '刷新', '仍在原席', 2300);
      await story(p);
      await p.context().setOffline(true);
      await record(p, '断网', '正在重连', 2600);
      await p.context().setOffline(false);
      await record(p, '恢复网络', '回到同一步', 4200);
      await story(p);
    }
  } catch (e) {
    log(e.message.slice(0, 350));
    await record(phone, '检查摆位', '应完成摆位');
  }
  async function undo(a,b) {
    await press(a,a.locator('.undo-wrap > button'), '选撤销', '列出上一步');
    await press(a,a.locator('.log-cut .danger'), '请求撤销','等另一席同意');
    await press(b,b.locator('.undo-ask .primary'),'同意撤销','退回上一步',1400);
    await record(a,'查看撤销','两席同一步');
  }
  async function activate(p) {
    await story(p);
    await press(p,p.locator('.desk-pick').filter({hasText:'侦察员'}),'激活侦察员','两次行动',1000);
  }
  async function attempt(p, name, work) {
    try { await work(); }
    catch(e) {
      log(name+' 未完成 '+e.message.slice(0,240));
      await record(p,name,'排查停点');
    }
  }
  await attempt(phone, '撤销和切图',async()=>{
    await activate(phone);
    await undo(desktop,phone);
    await activate(phone);
    await undo(phone,desktop);
    await switchMap(phone,true);
    log('平面编号像素 '+await phone.locator('.figure-tag text').evaluateAll(tags=>tags.map(t=>parseFloat(getComputedStyle(t).fontSize)*t.getScreenCTM().a)));
    await switchMap(phone,false);
    await switchMap(phone,true);
  });
  const officer = await changeDevice(desktop, true);
  const hero = await changeDevice(phone, false);
  async function settle() {
    const pages = [hero, officer];
    const counts = new Map();
    let undoLearn = true;
    let idle = 0;
    for (let turn = 0; turn < 52; turn++) {
      let hit = false;
      for (const p of pages) {
        const candidates = [
          '.prep-warn ~ button.primary', 'a.bt-key.go',
          '.fin .bt-keys button.go:enabled', '.bt-key.go:enabled', '.fin-who:not(.on), .fin-take:not(.on)', '.me-pick button:enabled:not([aria-pressed=true])', '.me-foot .story-go', 'a.bt-key.go', 'a.desk-key.go:not(.end)',
          '[data-row="sell:"] .prep-cards li.open > button:enabled', '.prep-to.ask button.prep-hero', '.prep-cards li.open > button:enabled, .prep-cards li.asking > button:enabled', '.prep-panel .primary,.prep-warn ~ button.primary', '.pick-key', 'button.up-learn:enabled', 'li:not(.on):not(.dim) > .rack-card', 'button.can[aria-pressed=false]', 'button.up-done', 'button.pick-go', 'button.story-go',
        ];
        if (undoLearn && !await p.locator('.up-shelf').count() && await p.locator('.up-room').count() && await p.locator('button.up-undo:enabled').count()) {
          candidates.unshift('button.up-undo');
          undoLearn = false;
        }
        const candidatesOnPage = candidates.map(q => p.locator(q).filter({visible:true}).first());
        candidatesOnPage.push(p.locator('button:visible:enabled,a:visible').filter({hasText:/^(看奖励|结算奖励|确认结算|去整备|开始升级|前往整备|前往升级|继续整备|开始任务|确认开始|进入任务|开始下一关|确认选择|再点一次|完成整备|完成职业升级|这次不能再|回到战役|返回战役|买下|出发|开始下一场|进入下一关|去商店|进入商店|去升级|选择这关|选这一关|开始整备|确认购买|去选任务|下一步|进入房间|去任务|确认出发)/}).first());
        for (const k of candidatesOnPage) {
          if (!await k.count() || !await k.isEnabled()) continue;
          const label = (await k.innerText()).replaceAll('\n',' ');
          const id = pages.indexOf(p) + ':' + label;
          const limit = /买|购买|花费/.test(label) ? 10 : 3;
          if ((counts.get(id) || 0) >= limit) continue;
          counts.set(id, (counts.get(id) || 0) + 1);
          await p.evaluate(() => {
            window.tripCount = 0;
            window.tripObserver = new MutationObserver(rows => {
              for (const row of rows) for (const node of row.addedNodes)
                if (node.matches?.('.card-trip')) window.tripCount++;
            });
            window.tripObserver.observe(document.body,{childList:true,subtree:true});
          });
          await press(p,k,label,'选择生效或需再次确认',180);
          await record(p,'核对结果','显示余额或后续操作',1000);
          const trips = await p.evaluate(() => { window.tripObserver.disconnect(); return window.tripCount; });
          log('飞牌节点 '+label+' '+trips);
          hit = true;
          break;
        }
        if (hit) break;
      }
      if (!hit) {
        if (++idle > 2) {
          for (const q of pages) log(await q.locator('button:enabled:visible, a:visible').evaluateAll(bs=>bs.map(b=>b.className+' '+b.textContent.slice(0,25)).join('/').slice(0,550)));
          break;
        }
        await hero.waitForTimeout(1400);
      } else idle = 0;
    }
    for (const p of pages) await record(p,'查看整备进度','下一关');
  }
  await attempt(hero,'结算和整备',async()=>{
  await place(hero);
  log(JSON.stringify(hero.view?.figures.map(f => [f.unitDefId,f.x,f.y])));
  await record(officer, '对照两席', '等待对方');
  await record(hero, '对照两席', '可以行动');
  if (await hero.locator('.desk-pick:visible').count()) await activate(hero);
  await press(hero,hero.locator('.desk-key.interact'),'开箱','可领一张补给');
  await cell(hero,{x:0,y:1},'领取物资箱');
  await place(hero);
  await press(hero, hero.locator('.desk-key.interact'), '互动', '选择信标');
  await cell(hero,{x:1,y:3},'取回信标',1700);
  await place(hero);
  await story(officer);
  await settle();
  });

  // 每组操作从同一开局走起，互不依赖随机抽到的牌。
  async function scene(title, work) {
    const a = await open(browser, false);
    const p = await open(browser, true);
    await attempt(p,title,async()=>{
      const next = await create(a);
      for (const t of [a,p]) {
        observe(t);
        await t.goto(base+'/#/room/'+next.roomId);
        await t.locator('.briefing button.story-go').waitFor();
        await story(t);
      }
      await press(p,p.locator('.desk-key.p2'),'入席','选择英雄',1200);
      await place(p);
      await activate(p);
      await switchMap(p,true);
      await work(p,a);
    });
    await p.context().close();
    await a.context().close();
  }
  await scene('开箱',async(p,a)=>{
    await press(p,p.locator('.desk-key.interact'),'互动','点选物资箱');
    await cell(p,{x:0,y:1},'开箱',250);
    await record(p,'查看补给','三选一',1300);
    await record(a,'查看对席','不多见暗牌',0);
    await place(p);
    await record(a,'核对去向','仅领取的牌归英雄');
    await press(p,p.getByRole('button',{name:/过载/}),'使用能力','超出耐力的疲劳转为伤害',220);
    await record(p,'核对损失','疲劳满，溢出和流血各扣1生命',1300);
  });
  await scene('移动',async(p,a)=>{
    await press(p,p.locator('.desk-key.move'),'移动','显示可达区域');
    await cell(p,{x:1,y:2},'进入警戒区',280);
    await record(p,'查看路线或事件','伤害格和触发说明');
    const go = p.locator('button:visible').filter({hasText:/^(走过去|确认移动|走到这里|按这条路走)/});
    if(await go.count()) await press(p,go,'确认走过去','扣血并提示原因',220);
    await record(a,'查看地图变化','更新任务进度');
    await record(p,'移动结束','亮弧收起',1600);
    for(let n=0;n<24;n++){
      for (const t of [p,a]) {
        const ok = t.getByRole('button',{name:'收到',exact:true});
        if(await ok.count()) await press(t,ok,'读完事件','回到桌面');
        await story(t);
      }
      if (p.view.round>1) break;
      const t = [p,a].find(t=>t.view?.action.choice?.options?.length);
      if (t) {
        const options = t.view.action.choice.options;
        await answer(t,options.find(o=>['@skip','done','pass'].includes(o.id)) || options[0]);
        continue;
      }
      let acted = false;
      for (const q of [p,a]) {
        const soldier = q.getByRole('button',{name:'步兵 1',exact:true});
        const end = q.locator('button.desk-key.stay:visible,button.hud-end:visible');
        const next = await end.count() ? end : await soldier.count() ? soldier : q.locator('button.desk-pick:enabled:visible,button.desk-key.end:enabled:visible:not([aria-disabled=true]):not(.dim)');
        if (!await next.count()) continue;
        await press(q,next,'推进激活','轮到下一个单位或新一轮',1150);
        acted = true;
        break;
      }
      if (!acted) break;
    }
    await record(p,'查看轮次','进入下一轮');
    await record(a,'查看轮次','两席一致');
  });
  await scene('平地', async p => {
    await press(p,p.locator('.desk-key.move'),'移动','显示可达范围');
    await p.evaluate(() => {
      window.arcs = 0;
      const watch = () => {
        if (document.querySelector('.foot-arc')?.ownerSVGElement.getAnimations({subtree:true})
          .some(a => a.effect?.target?.matches('.foot-arc') && a.playState === 'running')) window.arcs++;
        window.watchArc = requestAnimationFrame(watch);
      };
      watch();
    });
    await cell(p,{x:0,y:4},'点平地',180);
    await record(p,'落脚','不用确认，亮弧已消失',1800);
    log('亮弧 '+await p.evaluate(() => {
      cancelAnimationFrame(window.watchArc);
      return JSON.stringify({ seen:window.arcs>0, visible:[...document.querySelectorAll('.foot-arc')].some(el=>+getComputedStyle(el).opacity>0) });
    }));
  });
  await scene('困难路',async p=>{
    await press(p,p.locator('.desk-key.move'),'移动','显示可达范围');
    await cell(p,{x:1,y:4},'单点困难地形');
    await record(p,'查看代价','说明困难地形额外费用');
  });
  await scene('慢网改点', async p=>{
    await press(p,p.locator('.desk-key.move'),'移动','显示可达范围');
    const net = await p.context().newCDPSession(p);
    await net.send('Network.enable');
    await net.send('Network.emulateNetworkConditions', {
      offline:false,latency:750,downloadThroughput:90000,uploadThroughput:45000,connectionType:'cellular3g'
    });
    const seq=p.view.seq;
    const points = await p.locator('.map > svg > g[transform]').first().evaluate(g =>
      [[2,2],[1,4]].map(([x,y]) => {
        const dot = new DOMPoint((x+.5)*48,(y+.5)*48).matrixTransform(g.getScreenCTM());
        return [dot.x,dot.y];
      }));
    await p.touchscreen.tap(...points[0]);
    log('初次选路步号 '+seq+'，改点前步号 '+p.view.seq);
    await p.touchscreen.tap(...points[1]);
    await record(p,'紧接着改点困难地形','只显示第二段路线',650);
    await record(p,'等待路线','只保留最后一次落点',3300);
  });
  await scene('攻击',async(p,a)=>{
    await press(p,p.locator('.desk-key.attack'),'攻击','选择目标');
    await cell(p,{x:5,y:1},'点隔墙守卫');
    if(!await p.locator('.desk-key.attack.held').count()) await press(p,p.locator('.desk-key.attack'),'攻击','重新选目标');
    await cell(p,{x:1,y:1},'选近处守卫');
    await press(p,p.locator('button:visible').filter({hasText:/掷骰开火|掷骰攻击/}),'掷骰','攻击和防御',300);
    for (let n=0;n<10;n++){
      await p.waitForTimeout(1300);
      const t=[p,a].find(t=>t.view?.action.choice?.options?.length);
      if (!t) break;
      const c=t.view.action.choice;
      log(JSON.stringify(c.options.map(o=>[o.id,o.surgeCost])));
      await record(t,'选择 '+c.kind,'显示可选项',0);
      if (c.kind === 'surge') {
        const opts = t.locator('.duel-options.surge:visible button');
        await press(t,opts.nth(c.options.findIndex(o=>o.surgeCost===1)), '选电','加入结算顺序');
        const remove = t.locator('.duel-order button.slot:visible');
        if (await remove.count()) {
          await press(t,remove,'撤选','恢复电');
          await press(t,opts.nth(c.options.findIndex(o=>o.surgeCost===1)),'重选','加入结算顺序');
        }
        if (await remove.count()) {
          await press(t,opts.nth(c.options.findIndex(o=>o.id==='1')),'加第二项','两项可以对调');
          await press(t,t.locator('.duel-order .swap'),'对调','次序改变');
          await press(t,remove,'撤去一项','保留状态效果');
        }
        await press(t,opts.nth(c.options.findIndex(o=>o.surgeCost==null)),'结束花电','扣血和状态',300);
        break;
      }
      await answer(t,c.options[0]);
    }
    await record(p,'攻击后','命中和伤害来源',1900);
  });
};
