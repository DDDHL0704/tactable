// 只记录路线请求与触摸的先后，不保存消息内容。
module.exports = async ({p, cell, log, shot}) => {
  await p.setViewportSize({width:390,height:844});
  const c = await p.context().newCDPSession(p);
  await c.send('Emulation.setTouchEmulationEnabled', {enabled:true});
  await c.send('Network.enable');
  await c.send('Network.emulateNetworkConditions', {offline:false, latency:250, downloadThroughput:8000, uploadThroughput:1700});
  await p.waitForTimeout(1100);
  const attack = p.locator('.hud-act:visible').filter({hasText:'攻击'}).first();
  await shot(p,'touch-ready');
  if (!await attack.isEnabled()) { log('攻击未开放'); return c.detach(); }
  const box = await attack.boundingBox();
  const tap = async (x,y) => {
    await c.send('Input.dispatchTouchEvent',{type:'touchStart',touchPoints:[{x,y}]});
    await c.send('Input.dispatchTouchEvent',{type:'touchEnd',touchPoints:[]});
  };
  // 用浏览器同一只时钟对齐实际点击和网络帧。触摸开始不代表按钮已收到点击。
  await c.send('Performance.enable');
  const {metrics} = await c.send('Performance.getMetrics');
  const origin = metrics.find(m => m.name === 'NavigationStart').value;
  const events = [];
  const note = (timestamp, name) => events.push([(timestamp - origin)*1000, name]);
  await attack.evaluate(el => {
    window.taps = [];
    for (const type of ['touchstart','click']) {
      el.addEventListener(type, () => window.taps.push([performance.now(), '攻击 ' + type]), {once:true, passive:true});
    }
  });
  let id;
  c.on('Network.webSocketFrameSent', ({response,timestamp}) => {
    if (response.payloadData.includes('figure.move')) note(timestamp, '提交移动');
    if (/queryroute/i.test(response.payloadData)) {
      id = response.payloadData.match(/"invocationId":"(\d+)"/)?.[1];
      note(timestamp,'发出路线查询');
    }
  });
  c.on('Network.webSocketFrameReceived', ({response,timestamp}) => {
    if (id && response.payloadData.includes('"invocationId":"' + id + '"')) note(timestamp,'路线返回');
  });
  await tap(...await cell(3,4));
  await tap(box.x+box.width/2,box.y+box.height/2);
  await p.waitForTimeout(3200);
  events.push(...await p.evaluate(() => window.taps));
  events.sort((a,b) => a[0]-b[0]);
  for (const [time, name] of events) log(Math.round(time-events[0][0]) + ' ms ' + name);
  await shot(p,'touch-attack');
  await c.detach();
};
