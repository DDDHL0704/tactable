module.exports = async ({desktop, log}) => {
  const session = await desktop.context().newCDPSession(desktop);
  const room = desktop.url();
  for (let i = 0; i <= 10; ++i) {
    if (i) {
      await desktop.goto(room.split('#')[0] + '#/');
      await desktop.locator('.map-3d canvas').waitFor({ state: 'detached' });
      await desktop.goto(room);
    }
    await desktop.waitForFunction(() => window.board()?.info.render.frame > 0);
    await desktop.waitForTimeout(1200);
    await session.send('HeapProfiler.collectGarbage');
    const {usedSize} = await session.send('Runtime.getHeapUsage');
    const resources = await desktop.evaluate(() => {
      const {memory, programs} = window.board().info;
      return {...memory, programs: programs.length};
    });
    log('重新进桌 ' + i + ' ' + JSON.stringify({usedSize, ...resources}));
  }
};
