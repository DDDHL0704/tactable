const { chromium } = require('playwright');
const fs = require('node:fs');
const log = line => fs.appendFileSync('out/result.txt', line + '\n');
const shot = (page, name) => page.screenshot({
  path: 'out/' + name + '.png', mask: [page.locator('code, input, .seat-code, .player-code')],
});

async function open(browser, mobile) {
  const page = await browser.newPage(mobile ? {
    viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true,
  } : { viewport: { width: 1280, height: 800 } });
  page.setDefaultTimeout(20000);
  // 只观察渲染器，不让走查本身留住离开桌面后的场景。
  await page.addInitScript(() => {
    const bus = window.__THREE_DEVTOOLS__ = new EventTarget();
    const refs = [];
    bus.addEventListener('observe', ({ detail }) => {
      if (detail.info) refs.push(new WeakRef(detail));
    });
    window.board = () => refs.map(r => r.deref()).find(r =>
      r && r.domElement === document.querySelector('.map-3d canvas'));
  });
  return page;
}

async function run() {
  const browser = await chromium.launch({ args: ['--use-angle=swiftshader', '--enable-unsafe-swiftshader'] });
  const desktop = await open(browser, false);
  const phone = await open(browser, true);
  try {
    if (process.env.SCRIPT === '牌和部署')
      return await require('./cards.cjs')({ browser, open, desktop, phone, log, shot });
    if (process.env.SCRIPT === '战役')
      return await require('./campaign.cjs')({ browser, open, desktop, phone, log, shot });
    await desktop.goto('http://127.0.0.1:5277/');
    await desktop.getByRole('button', { name: '自由桌面' }).click();
    await desktop.getByRole('button', { name: '开遭遇战' }).click();
    await desktop.waitForURL(/#\/room\//);
    await desktop.getByRole('button', { name: /^(开始|继续)$/ }).first().click();
    await desktop.locator('.seat-btn.p1').click();
    await desktop.locator('.map-3d canvas').waitFor();
    await phone.goto(desktop.url());
    await phone.getByRole('button', { name: /^(开始|继续)$/ }).first().tap();
    await phone.locator('.seat-btn.p2').tap();
    await phone.locator('.seat-btn.p2').waitFor({ state: 'hidden' });
    await phone.locator('.map-3d canvas').waitFor();
    await shot(desktop, 'desktop');
    await shot(phone, 'phone');
    for (const [name, walk] of Object.entries({ idle: require('./idle.cjs'), reenter: require('./reenter.cjs'), route: require('./route.cjs') })) {
      if (process.env.SCRIPT === 'all' || process.env.SCRIPT === name)
        await walk({ desktop, phone, log, shot });
    }
  } catch (error) {
    log(error.message.split('\n')[0]);
    await shot(desktop, 'stop-desktop');
    await shot(phone, 'stop-phone');
    throw error;
  } finally {
    await browser.close();
  }
}
run().catch(error => { console.error(error.message.split('\n')[0]); process.exitCode = 1; });
