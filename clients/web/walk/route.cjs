// 在自由桌面的备战区拖出一枚步兵，手机看对方的移动。
module.exports = async ({desktop: p, phone, log, shot}) => {
  const cell = (x, y) => p.locator('.map > svg > g[transform]').first().evaluate((g, [x,y]) => {
    const at = new DOMPoint((x + .5)*48, (y + .5)*48).matrixTransform(g.getScreenCTM());
    return [at.x, at.y];
  }, [x,y]);
  await p.locator('.view-switch:visible').click();
  await p.locator('[title="从单位列表里挑一组放进备战区"]:visible').first().click();
  await p.locator('.roster-item:visible').filter({hasText: '步兵'}).first().click();
  const one = p.locator('[title*="拖到地图上部署"]:visible').first();
  await one.hover();
  await p.mouse.down();
  await p.mouse.move(...await cell(3,2), {steps:15});
  await p.mouse.move(...await cell(3,2));
  await p.mouse.up();
  const piece = p.locator('.map [data-figure]').first();
  await piece.waitFor();
  await p.waitForTimeout(1400);
  await shot(phone,'before-door');
  await p.locator('.door-hit').first().click();
  await p.waitForTimeout(1500);
  await shot(phone,'after-door');
  await piece.click({button:'right'});
  await p.locator('[title^="这一组开始激活"]:visible').first().click();
  await p.locator('.hud-act:visible').filter({hasText:'移动'}).first().click();
  await p.waitForTimeout(700);
  await p.mouse.click(...await cell(4,2));
  await p.waitForTimeout(600);
  await shot(p,'difficult');
};
