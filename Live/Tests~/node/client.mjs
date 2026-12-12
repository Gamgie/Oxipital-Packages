const sleep = ms => new Promise(r => setTimeout(r, ms));
const ws = new WebSocket('ws://127.0.0.1:9020'); ws.binaryType = 'arraybuffer';
const msgs = []; let bins = 0, lastBin = null;
ws.onmessage = e => { if (typeof e.data === 'string') msgs.push(JSON.parse(e.data)); else { bins++; lastBin = e.data; } };
await new Promise(r => ws.onopen = r);
const send = (c, d) => ws.send(JSON.stringify({ COMMAND: c, DATA: d }));
const take = (c) => { const i = msgs.findIndex(m => m.COMMAND === c); return i < 0 ? null : msgs.splice(i, 1)[0]; };
const ok = (cond, label) => console.log((cond ? 'PASS ' : 'FAIL ') + label);

// HTTP
const tree = await (await fetch('http://127.0.0.1:9020/')).json();
const og = tree.CONTENTS.Ballet.CONTENTS['Orb_Groups'].CONTENTS['Orb_Group_1'];
ok(!!og && og.CONTENTS.FakeOrbGroup.CONTENTS.life.VALUE[0] === 20, 'HTTP tree has /Ballet/Orb_Groups/Orb_Group_1/FakeOrbGroup/life = 20');
ok(!og.CONTENTS.Dancer && !og.CONTENTS['Dancer'], 'dancers left out of the tree');
ok(!og.CONTENTS.FakeOrbGroup.CONTENTS.hidden, 'DoNotExpose field hidden');
ok(og.CONTENTS.FakeOrbGroup.CONTENTS.renderType.OXI_ENUM[1][0] === 'UnlitAdditive', 'enum names');
ok(og.CONTENTS.FakeOrbGroup.CONTENTS.ResetGroup.TYPE === 'N', 'method as trigger');
ok(og.CONTENTS.FakeOrbGroup.CONTENTS.colorOverLife.OXI_KIND === 'gradient', 'gradient kind');
ok(!tree.CONTENTS['Oxipital Live'] && !tree.CONTENTS['Oxipital_Live'] && !!tree.CONTENTS.Cameras, 'root = OSCQuery.rootObject');
const hi = await (await fetch('http://127.0.0.1:9020/?HOST_INFO')).json(); ok(hi.EXTENSIONS.PATH_ADDED === true, 'HOST_INFO');

send('LISTEN', '/');
await sleep(300);
const v = take('VALUES'); ok(v && Object.keys(v.DATA).some(k => k.endsWith('totalParticles')), 'value moved by Unity is pushed: ' + JSON.stringify(v && v.DATA));
const base = '/Ballet/Orb_Groups/Orb_Group_1/FakeOrbGroup/';
send('SET', { [base + 'life']: 42, [base + 'color']: [1, 0, 0, 1], [base + 'renderType']: 2, [base + 'textureName']: 'stars' });
await sleep(200);
send('GET', base + 'life'); await sleep(100);
let t = take('TREE'); ok(t && t.DATA.VALUE[0] === 42, 'SET then GET life = 42');
msgs.length = 0;
// second client sees the SET
const ws2 = new WebSocket('ws://127.0.0.1:9020'); const m2 = []; ws2.onmessage = e => m2.push(JSON.parse(e.data));
await new Promise(r => ws2.onopen = r); ws2.send(JSON.stringify({ COMMAND: 'LISTEN', DATA: '/Ballet' })); await sleep(100);
send('SET', { [base + 'life']: 7 }); await sleep(200);
ok(m2.some(m => m.COMMAND === 'VALUES' && m.DATA[base + 'life'] === 7), 'other client receives the change');
ok(!msgs.some(m => m.COMMAND === 'VALUES' && (base + 'life') in m.DATA), 'no echo to the sender');
ok(!m2.some(m => m.COMMAND === 'VALUES' && Object.keys(m.DATA).some(k => k.startsWith('/Cameras'))), 'LISTEN filter respected');

// structure
msgs.length = 0;
send('ADD', '/Ballet/Orb_Groups'); await sleep(600);
const added = msgs.filter(m => m.COMMAND === 'PATH_ADDED').map(m => m.DATA);
ok(added.includes('/Ballet/Orb_Groups/Orb_Group_2') && added.length === 1, 'ADD -> PATH_ADDED ' + JSON.stringify(added));

// presets
send('SET', { [base + 'life']: 10, '/Cameras/Camera_Controller/CameraController/fov': 30 }); await sleep(100);
send('PRESET_SAVE', { name: 'test A' }); await sleep(200);
ok(take('PRESET_SAVED')?.DATA.values > 0, 'preset saved');
send('SET', { [base + 'life']: 110, [base + 'renderType']: 0, '/Ballet/Orb_Groups/OrbManager/count': 1 }); await sleep(800);
msgs.length = 0;
send('PRESET_LOAD', { name: 'test A', time: 1, ease: 'linear', switchAt: 0.5 }); await sleep(500); console.log(JSON.stringify(msgs.filter(m=>m.COMMAND!=='VALUES')));
send('GET', base + 'life'); await sleep(80); t = take('TREE');
const mid = t.DATA.VALUE[0]; ok(mid < 100 && mid > 20, 'interpolating life mid-way: ' + mid);
await sleep(1200);
send('GET', base.slice(0,-1)); await sleep(100); t = take('TREE');
ok(t.DATA.CONTENTS.life.VALUE[0] === 10 && t.DATA.CONTENTS.renderType.VALUE[0] === 2, 'preset reached: life 10, renderType 2');
send('GET', '/Ballet/Orb_Groups/Orb_Group_2/FakeOrbGroup/life'); await sleep(100);
ok(take('TREE')?.DATA.VALUE[0] === 20, 'group 2 recreated by the preset count');
send('PRESET_LIST'); await sleep(100); ok(take('PRESET_LIST')?.DATA.some(p => !p.folder && p.name === 'test A'), 'preset list');
// group preset onto another group
send('PRESET_SAVE', { name: 'group', scope: '/Ballet/Orb_Groups/Orb_Group_1' }); await sleep(100);
send('PRESET_LOAD', { name: 'group', time: 0, scope: '/Ballet/Orb_Groups/Orb_Group_2' }); await sleep(200);
send('GET', '/Ballet/Orb_Groups/Orb_Group_2/FakeOrbGroup/life'); await sleep(100);
ok(take('TREE')?.DATA.VALUE[0] === 10, 'group preset applied onto another group');

// stream
send('STREAM', 30); await sleep(500);
const layout = take('STREAM_LAYOUT'); ok(layout && layout.DATA.groups.length === 2, 'stream layout ' + JSON.stringify(layout?.DATA));
ok(bins > 5 && lastBin.byteLength === 16 + 6 * 40, 'binary frames: ' + bins + ' of ' + (lastBin && lastBin.byteLength) + ' bytes');
const dv = new DataView(lastBin); ok(String.fromCharCode(dv.getUint8(0),dv.getUint8(1),dv.getUint8(2),dv.getUint8(3)) === 'OXPS' && Math.abs(dv.getFloat32(16+36, true) - 0.5) < 1e-6, 'header + intensity');
send('BOGUS'); await sleep(100); ok(take('ERROR'), 'error reply');
send('CALL', base + 'ResetGroup'); await sleep(150); send('GET', base + 'life'); await sleep(100); ok(take('TREE')?.DATA.VALUE[0] === 1, 'CALL trigger');
process.exit(0);
