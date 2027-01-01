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
  const { id, roomId } = await create(desktop);
  for (const p of [desktop, phone]) {
    p.on('websocket', ws => ws.on('framereceived', ({payload}) => {
      for (const part of payload.toString().split('\x1e').filter(Boolean)) {
        let data;
        try { data = JSON.parse(part); } catch { continue; }
        const v = data.arguments?.[0] ?? data.result;
        if (v?.action) p.view = v;
      }
    }));
    await p.goto(base + '/#/room/' + roomId);
    await p.getByRole('button', { name: /^(开始|继续)$/ }).first().click({ timeout: 3000 }).catch(() => {});
    if (p === phone) await p.locator('.seat-btn.p2').tap({ timeout: 5000 });
    await p.waitForTimeout(1200);
    await shot(p, p === desktop ? '01-officer' : '02-hero');
    log('入席，应见任务简报，实见 ' + (await p.locator('button:visible').allTextContents()).join('|').slice(0, 300));
    log(JSON.stringify(p.view?.action.choice)?.slice(0, 400));
  }
};
