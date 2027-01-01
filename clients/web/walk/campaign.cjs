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
      const key = p.locator('.story-go:visible, .foe-beat > button:visible');
      if (!await key.count()) break;
      await press(p, key, '继续', '下段简报或桌面');
    }
  }
  async function answer(p, option) {
    const c = p.view.action.choice;
    const key = p.locator('button:visible').filter({ hasText: option.label });
    await press(p, key, c.kind + '/' + option.id, '进入下一问或完成操作');
  }
  async function place(p) {
    for (let n = 0; n < 6; n++) {
      await story(p);
      const c = p.view?.action.choice;
      if (!c?.options?.length) break;
      log(JSON.stringify(c.options.map(o => o.id)));
      log(JSON.stringify(c.options[0]));
      await answer(p, c.options[0]);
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
  const officer = await changeDevice(desktop, true);
  const hero = await changeDevice(phone, false);
  try {
  await place(hero);
  log(JSON.stringify(hero.view?.figures.map(f => [f.unitDefId,f.x,f.y])));
  await record(officer, '对照两席', '等待对方');
  await record(hero, '对照两席', '可以行动');
  await press(hero, hero.locator('.desk-pick'), '激活', '两次行动');
  await press(hero, hero.locator('.desk-key.interact'), '互动', '选择信标');
  await place(hero);
  } catch (e) {
    log(e.message.slice(0,400));
    await record(hero, '查看进度', '能继续');
    throw e;
  }
};
