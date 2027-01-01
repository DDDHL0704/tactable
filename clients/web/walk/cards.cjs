const { base, create, observe, controls } = require('./controls.cjs');

module.exports = async ({ browser, open, log, shot }) => {
  let step = 0;
  for (const task of ['部署', '目标', '号令', '转交', '弃牌', '亮牌']) {
    const a = await open(browser, true);
    const b = await open(browser, false);
    const seats = [a, b];
    const alerts = new Set();
    const privateInfo = q => q===b ? /后门警铃|"openGroups":\{/
      : ['转交','弃牌'].includes(task) ? /修理包|急救包|kit[12]/ : null;
    function inspect(q, value, where) {
      const hit = value.match(privateInfo(q) ?? /(?!)/);
      if (hit) alerts.add([task, q===b?'英雄':'守卫', where, hit[0]].join(' '));
    }
    const { press, story, cell, answer, switchMap } = controls(record);
    async function record(p, action, expected, wait = 850) {
      await p.waitForTimeout(wait);
      const tag = String(++step).padStart(3, '0');
      log([tag, task, action, expected].join(' | '));
      for (const [i, q] of seats.entries()) {
        if (!q.view) continue;
        inspect(q, await q.locator('body').innerText(), tag);
        await shot(q, tag+'-'+(i+1));
        const c = q.view.action.choice;
        const keys = await q.locator('button:visible').evaluateAll(bs =>
          bs.map(k=>k.innerText || k.title).filter(Boolean).join(' / ').slice(-230));
        const changes = q.view.log.slice(-3).flatMap(l=>l.changes||[]);
        log(JSON.stringify([i+1,q.view.seq,q.view.round,q.view.trackers?.find(t=>t.id==="threat")?.value,c?.kind,c?.options?.map(o=>o.id),changes,keys]));
      }
    }
    async function click(p, selector, what, expect, wait) {
      await press(p,p.locator(selector),what,expect,wait);
    }
    async function resolve(n=8) {
      for (let j=0;j<n;j++) {
        for (const q of seats) await story(q);
        const q = seats.find(t=>t.view?.action.choice?.options?.length);
        if (!q || q.view.action.choice.kind==='campaign.reward' || q.view.action.choice.openGroups) return;
        const c = q.view.action.choice;
        const pick = c.options.find(o=>o.id===(task==='亮牌'?'bottom':'kit0')) ?? c.options[0];
        await answer(q,pick);
        if (c.id===q.view.action.choice?.id) {
          await answer(q,pick);
          if (c.id===q.view.action.choice?.id) return;
        }
      }
    }
    async function explainGrey() {
      const key = b.locator('.why-box button[aria-disabled=true]:visible').first();
      if (!await key.count()) return;
      // 灰键仍接收指针事件，按页面上的实际坐标点。
      const box = await key.boundingBox();
      if (!box) return;
      const tap = () => b.mouse.click(box.x+box.width/2,box.y+box.height/2);
      const label = await key.innerText();
      await tap();
      await record(b,'点灰键 '+label,'说明当前不可用的原因');
      if (await key.getAttribute('aria-expanded')==='true') await tap();
    }
    async function attack() {
      await click(b,'.desk-key.attack','攻击','选择守卫');
      await cell(b,{x:1,y:1},'选近处守卫');
      await press(b,b.getByRole('button',{name:/掷骰开火|掷骰攻击/}),'掷骰','两席显示攻击过程',2500);
      const c = b.view.action.choice;
      if (c?.kind==='surge') {
        const opts = b.locator('.duel-options.surge:visible button');
        await press(b,opts.nth(c.options.findIndex(o=>o.id==='1')),'选择加伤','电计入伤害');
        await press(b,opts.nth(c.options.findIndex(o=>o.surgeCost==null)),'结束花电','伤害和击败',2800);
      }
      for (const q of seats) {
        const calc = q.getByRole('button',{name:/怎么算的/});
        if (await calc.count()) {
          await press(q,calc,'展开算式','显示明细');
          await press(q,calc,'收起算式','回到结果');
        }
        await press(q,q.getByRole('button',{name:'继续',exact:true}),'收起本席结果','不替对席确认');
      }
      await explainGrey();
      const last = b.locator('button.desk-last:visible');
      if (await last.count()) await press(b,last,'看战报','显示本批战报');
      const more = b.locator('.log-more:visible');
      if (await more.count()) await press(b,more.last(),'展开战报','显示攻击细节');
      if (await last.count() && await last.first().getAttribute('aria-expanded')==='true')
        await press(b,last,'收起战报','可继续行动');
    }
    async function round() {
      for (let n=0;n<30 && b.view.round===1;n++) {
        await resolve();
        if (b.view.round!==1) break;
        let acted = false;
        for (const q of seats) {
          const keys = [
            'button:text-is("巡兵 1")', 'button:text-is("巡兵 2")',
            '.deploy-where button.primary', '.deploy-list:has(small:text("补 1 枚")) button', '.deploy-list button',
            'button.desk-key.stay', 'button.hud-end', 'button.desk-key.end', 'button.desk-pick',
          ];
          for (const selector of keys) {
            const key = q.locator(selector+':enabled:visible:not(.dim):not([aria-disabled=true])');
            if (!await key.count()) continue;
            await press(q,key,'推进轮次 '+await key.first().innerText(),'结算所选动作，核对威胁或轮次',1150);
            acted = true;
            break;
          }
          if (acted) break;
        }
        if (!acted) break;
      }
      await record(b,'轮末','出现新一轮横幅');
    }
    try {
      const { roomId } = await create(a,'watch-route','watch');
      for (const q of seats) {
        observe(q, v => {
          if (v?.reason?.code) log('目标原因 '+JSON.stringify(v.reason));
          if (v?.log) inspect(q, JSON.stringify(v), '推送 '+v.seq);
          if (task==='转交' && Array.isArray(v?.log)) {
            for (const row of v.log.filter(l=>l.operation==='campaign.settle' ||
              l.changes?.some(c=>c.toZoneId==='supply-deck' && c.fromZoneId?.startsWith('p2-hero-'))))
              log('归还 '+(q===a?'守卫':'英雄')+' '+JSON.stringify(row.changes));
          }
        });
        await q.goto(base+'/#/room/'+roomId);
        await q.locator('.briefing button.story-go').waitFor();
        await story(q);
      }
      await click(b,'.desk-key.p2, .seat-btn.p2','入席','等待暗选',1400);
      await resolve();
      await click(a,'.og-more[aria-label="带上巡兵"]','带巡兵','已选一组');
      if (task==='部署') {
        await click(a,'.og-more[aria-label="再带一份巡兵"]','再加一份','两组巡兵');
        await click(a,'.og-seat button[title="拿掉一份"]','拿掉一份','还剩一组');
      }
      await click(a,'.og-more[aria-label="带上重装兵"]','加重装兵','两个名额选满');
      await click(a,'.og-acts .primary','确认暗选','对方不知道组别',1400);
      await resolve();
      await press(b,b.locator('.desk-pick').filter({hasText:'侦察员'}),'激活侦察员','两次行动',1100);
      await switchMap(b,true);
      if (task==='部署') {
        await attack();
        await round();
      } else if (task==='亮牌') {
        await press(b,b.getByRole('button',{name:/展示补给/}),'展示补给','两席能看到顶牌，只有本人决定放回哪端',1600);
        await resolve();
        await record(b,'放回后','只有操作席知道放回哪端');
        // 两次行动都已花完，才有明确因行动不足而变灰的键。
        await explainGrey();
      } else if (task==='目标') {
        await explainGrey();
        await press(b,b.getByRole('button',{name:/短距照射/}),'发动能力','进入选目标');
        await cell(b,{x:5,y:1},'点远处守卫');
        await b.reload();
        await b.waitForTimeout(2600);
        await story(b);
        await cell(b,{x:5,y:1},'刷新后点远处守卫');
      } else if (task==='号令') {
        await press(b,b.getByRole('button',{name:/引导队友/}),'号令','选择落点');
        await cell(b,{x:2,y:2},'经过警戒区',350);
        await record(a,'核对损失','两席扣血相同，只有一席看到事件',2000);
      } else {
        await click(b,'.desk-key.interact','互动','选择物资箱');
        await cell(b,{x:0,y:1},'开箱',1500);
        await resolve();
        if (task==='弃牌') {
          await press(b,b.getByRole('button',{name:/读完弃掉地图册/}),'使用补给','进入英雄弃牌堆');
          continue;
        }
        await press(b,b.getByRole('button',{name:/递交地图册/}),'转交补给','交给另一名英雄');
        await click(b,'.desk-key.interact','互动','选择信标');
        await cell(b,{x:1,y:3},'取回信标',1700);
        await resolve();
        for (let n=0;n<8;n++) {
          if (await b.locator('.fin a.bt-key.go:visible').count()) break;
          const submit = b.locator('.fin .bt-keys button.go:enabled:visible, .me-foot .story-go:enabled:visible');
          const next = await submit.count() ? submit : b.locator('.me-pick button:enabled:not([aria-pressed=true]), .fin-who:not(.on), .fin-take:not(.on)').filter({visible:true});
          if (!await next.count()) break;
          await press(b,next,'查看结算','没用的补给归还');
        }
      }
    } catch (e) {
      log(task+' 未走完 '+e.message.slice(0,400));
      await record(b,'停在此处','检查画面');
    } finally {
      log(task+' 推送和画面命中 '+JSON.stringify([...alerts]));
      for (const q of seats) await q.context().close();
    }
  }
};
