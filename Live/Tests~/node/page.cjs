const { chromium } = require('playwright');
(async () => {
  const b = await chromium.launch(); const p = await b.newPage({ viewport: { width: 1300, height: 800 } });
  const errors = []; p.on('pageerror', e => errors.push(e.message)); p.on('console', m => { if (m.type() === 'error') errors.push(m.text()); });
  await p.goto('file://' + require('path').resolve(__dirname, '../../Tools~/test-console.html') + '');
  await p.waitForTimeout(1500);
  await p.click('details[data-path="/Ballet"] > summary');
  await p.click('details[data-path="/Ballet/Orb_Groups"] > summary');
  await p.click('details[data-path="/Ballet/Orb_Groups"] > summary .tools button'); // +
  await p.waitForTimeout(800);
  await p.click('details[data-path="/Ballet/Orb_Groups/Orb_Group_2"] > summary');
  await p.click('details[data-path="/Ballet/Orb_Groups/Orb_Group_2/FakeOrbGroup"] > summary');
  await p.fill('#presetName', 'scene 1'); await p.click('#presetSave'); await p.waitForTimeout(400);
  const life = await p.$('.param[data-path="/Ballet/Orb_Groups/Orb_Group_2/FakeOrbGroup/life"] input[type=number]');
  await life.fill('77'); await life.press('Enter'); await p.waitForTimeout(300);
  await p.click('body'); await p.waitForTimeout(300);
  const tp = await p.inputValue('.param[data-path="/Ballet/Orb_Groups/Orb_Group_2/FakeOrbGroup/totalParticles"] input[type=number]');
  console.log('totalParticles live value in page:', tp, 'presets:', await p.textContent('#presetList'));
  await p.screenshot({ path: 'page.png' });
  console.log('errors:', JSON.stringify(errors)); await b.close();
})();
