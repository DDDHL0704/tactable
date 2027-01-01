// 在自由桌面的备战区拖出一枚步兵，手机看对方的移动。
module.exports = async ({desktop: p, phone, log, shot}) => {
  const cell = (x, y, page = p) => page.locator('.map > svg > g[transform]').first().evaluate((g, [x,y]) => {
    const at = new DOMPoint((x + .5)*48, (y + .5)*48).matrixTransform(g.getScreenCTM());
    return [at.x, at.y];
  }, [x,y]);
  async function deploy(page, x, y) {
    await page.locator('[title="从单位列表里挑一组放进备战区"]:visible').first().click();
    await page.locator('.roster-item:visible').filter({hasText: '步兵'}).first().click();
    const one = page.locator('[draggable="true"][title*="拖到地图上部署"]:visible').first();
    await one.hover();
    await page.mouse.down();
    await page.mouse.move(...await cell(x,y,page), {steps:15});
    await page.mouse.move(...await cell(x,y,page));
    await page.mouse.up();
  }
  await p.locator('.view-switch:visible').click();
  await deploy(p, 3, 2);
  const piece = p.locator('.map [data-figure]').first();
  await piece.waitFor();
  await p.waitForTimeout(1400);
  await phone.setViewportSize({width:1280, height:800});
  await phone.locator('.view-switch:visible').click();
  await deploy(phone, 5, 5);
  await p.waitForTimeout(1000);
  await phone.locator('.view-switch:visible').click();
  await phone.setViewportSize({width:390, height:844});
  await phone.locator('.map-3d canvas').waitFor();
  await p.waitForTimeout(1000);
  await shot(phone,'before-door');
  await p.mouse.click(...await cell(5.5,4));
  await p.waitForTimeout(1500);
  await shot(phone,'after-door');
  await p.mouse.click(...await cell(3,2), {button:'right'});
  await p.locator('[title^="这一组开始激活"]:visible').first().click();
  await p.locator('.hud-act:visible').filter({hasText:'移动'}).first().click();
  await p.waitForTimeout(700);
  await p.mouse.move(...await cell(4,2));
  await p.waitForTimeout(600);
  await shot(p,'difficult');
  await p.mouse.move(...await cell(3,5));
  await p.waitForTimeout(800);
  const frames = phone.evaluate(async () => {
    const start = board().info.render.frame, samples = [];
    for (let i = 0; i < 35; ++i) {
      await new Promise(r => setTimeout(r, 100));
      samples.push(board().info.render.frame - start);
    }
    return samples;
  });
  await p.mouse.click(...await cell(3,5));
  log('手机移动期间每 100ms 累计绘制 ' + (await frames).join(','));
  await shot(p, 'destination');
  await shot(phone, 'arrival');

  await require('./layers.cjs')({phone, shot, log});
  await require('./cancel.cjs')({p, cell, shot, log});
  await p.setViewportSize({width:1280, height:800});
  await p.reload();
  await p.locator('.unit-card.p1').first().waitFor();
  await piece.waitFor();
  await p.waitForTimeout(1200);
  await p.locator('.unit-card.p1 button[title*="正在行动"]:visible').first().click();
  await p.locator('.inspector.p1 .manual-toggle:visible').click();
  await p.locator('[title="这个棋子被击败，移出地图"]:visible').first().click();
  await p.waitForTimeout(2300);
  await shot(phone, 'defeat');
  await shot(p, 'removed');

};
