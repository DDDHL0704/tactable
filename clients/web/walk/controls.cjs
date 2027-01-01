const base = 'http://127.0.0.1:5277';

async function create(page, storybookId='supply-route', missionId='recover') {
  await page.goto(base);
  const player = await page.evaluate(() => JSON.parse(localStorage.getItem('tactable.identity')).playerId);
  async function post(path, data) {
    const r = await page.request.post(base + '/api/' + path, { headers: { 'X-Player-Id': player }, data });
    if (!r.ok()) throw Error(path + ' ' + r.status() + ' ' + (await r.text()).slice(0, 350));
    return r.json();
  }
  const side = { items: [], values: [] };
  const { id } = await post('campaigns', {
    name: '仓库演练', packageId: 'walk-demo', storybookId, seat: 'p1',
    sides: { p1: side, p2: side },
    heroes: ['scout', 'porter'].map((id, i) => ({ id, unitDefId: id, name: ['侦察员','搬运员'][i] })),
  });
  await post('campaigns/' + id + '/preparation/setup', { version: 0, commanderDeckId: 'commander', agendaSetIds: ['agenda'] });
  const { roomId } = await post('rooms', { name: '仓库演练', mode: 'campaign', campaignId: id, missionId, version: 1 });
  return { id, roomId };
}

function observe(p, inspect) {
  p.on('websocket', ws => ws.on('framereceived', ({payload}) => {
    for (const part of payload.toString().split('\x1e').filter(Boolean)) {
      let data;
      try { data = JSON.parse(part); } catch { continue; }
      const v = data.arguments?.[0] ?? data.result;
      if (v?.action) p.view = v;
      if (v) inspect?.(v);
    }
  }));
}

function controls(record) {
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
  return { press, story, switchMap, cell, answer };
}

module.exports = { base, create, observe, controls };
