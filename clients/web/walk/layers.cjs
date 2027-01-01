module.exports = async ({phone, shot, log}) => {
  for (const mode of ['平面', '立体']) {
    await phone.locator('[title="图层"]').tap();
    await phone.locator('.layer-pop button').filter({hasText:mode}).tap();
    if (mode === '平面') {
      const no = phone.locator('.figure-tag text, .figure-no text').first();
      await no.waitFor();
      await phone.waitForTimeout(800);
      log('手机编号像素 ' + await no.evaluate(el =>
        parseFloat(getComputedStyle(el).fontSize) * Math.hypot(el.getScreenCTM().a, el.getScreenCTM().b)));
    } else {
      await phone.waitForFunction(() => window.board()?.info.render.frame > 0);
      await phone.waitForTimeout(1500);
    }
    await shot(phone, mode === '平面' ? 'flat' : 'solid');
  }
};
