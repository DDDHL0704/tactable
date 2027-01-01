// 只记录路线请求与触摸的先后，不保存消息内容。
module.exports = async ({p, cell, log, shot}) => {
  const c = await p.context().newCDPSession(p);
  await c.send('Emulation.setTouchEmulationEnabled', {enabled:true});
  await c.send('Emulation.setDeviceMetricsOverride', {width:390,height:844,deviceScaleFactor:1,mobile:true});
  await c.send('Network.enable');
  await c.send('Network.emulateNetworkConditions', {offline:false, latency:250, downloadThroughput:200000, uploadThroughput:90000});
  await p.waitForTimeout(1100);
  const attack = p.locator('.hud-act:visible').filter({hasText:'攻击'}).first();
  await shot(p,'touch-ready');
  if (!await attack.isEnabled()) { log('攻击未开放'); return c.detach(); }
  const box = await attack.boundingBox();
  const tap = async (x,y) => {
    await c.send('Input.dispatchTouchEvent',{type:'touchStart',touchPoints:[{x,y}]});
    await c.send('Input.dispatchTouchEvent',{type:'touchEnd',touchPoints:[]});
  };
  let id;
  c.on('Network.webSocketFrameSent', ({response}) => {
    if (/queryroute/i.test(response.payloadData)) {
      id = response.payloadData.match(/"invocationId":"(\d+)"/)?.[1];
      log('发出路线查询');
    }
  });
  c.on('Network.webSocketFrameReceived', ({response}) => {
    if (id && response.payloadData.includes('"invocationId":"' + id + '"')) log('路线返回');
  });
  await tap(...await cell(3,4));
  log('点攻击');
  await tap(box.x+box.width/2,box.y+box.height/2);
  await p.waitForTimeout(1500);
  await shot(p,'touch-attack');
  await c.detach();
};
