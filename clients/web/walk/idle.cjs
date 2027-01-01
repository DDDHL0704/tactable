module.exports = async ({ desktop, log }) => {
  await desktop.waitForFunction(() => window.board()?.info.render.frame > 0);
  await desktop.waitForTimeout(3000);
  const frame = () => desktop.evaluate(() => window.board().info.render.frame);
  for (let i = 1; i <= 3; ++i) {
    const start = await frame();
    await desktop.waitForTimeout(2000);
    log('静置两秒 ' + i + '，绘制 ' + (await frame() - start) + ' 帧');
  }
};
