const puppeteer = require('puppeteer-core');
const fs = require('fs');
const path = require('path');

const FE = 'http://localhost:3000';
const API = 'http://localhost:5086/api';
const OUT = 'C:\\Users\\Muhammad Qasim Akram\\AppData\\Local\\Temp\\kilo';

function assert(name, cond, extra = '') {
  console.log(`${cond ? 'PASS' : 'FAIL'} ${name}${extra ? ' :: ' + extra : ''}`);
  if (!cond) process.exitCode = 1;
}

async function api(p, body) {
  const r = await fetch(API + p, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(body),
  });
  return { status: r.status, data: await r.json().catch(() => null) };
}

(async () => {
  fs.mkdirSync(OUT, { recursive: true });
  const username = 'reveal_' + Date.now();
  const email = username + '@example.com';
  const password = 'Passw0rd!23';

  let r = await api('/auth/register', { username, email, password, password2: password });
  if (r.status !== 201) {
    console.log('REGISTER_FAILED', r.status, JSON.stringify(r.data).slice(0, 400));
    process.exit(1);
  }
  r = await api('/auth/login', { username, password });
  if (r.status !== 200) {
    console.log('LOGIN_FAILED', r.status, JSON.stringify(r.data).slice(0, 400));
    process.exit(1);
  }
  const { access, refresh } = r.data;
  const profile = await (await fetch(API + '/auth/profile', { headers: { Authorization: `Bearer ${access}` } })).json();

  const browser = await puppeteer.launch({
    executablePath: 'C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe',
    headless: 'new',
    args: ['--no-sandbox', '--disable-dev-shm-usage', '--force-device-scale-factor=1'],
  });
  const page = await browser.newPage();
  await page.setViewport({ width: 1280, height: 900 });
  const errors = [];
  page.on('pageerror', (e) => errors.push(String(e)));

  await page.goto(FE + '/', { waitUntil: 'networkidle2' });
  await page.evaluate(
    ({ access, refresh, user }) => {
      localStorage.setItem('access_token', access);
      localStorage.setItem('refresh_token', refresh);
      localStorage.setItem('user', JSON.stringify(user));
    },
    { access, refresh, user: profile }
  );
  await page.reload({ waitUntil: 'networkidle2' });

  await page.waitForSelector('.rv', { timeout: 5000 });
  await page.waitForFunction(
    () => {
      const m = document.querySelector('#mark');
      return !!m && m.style.transform.includes('scale(2.4)');
    },
    { timeout: 5000 }
  );
  const tAnim = Date.now();
  console.log('REVEAL_START measured at', Date.now() - tAnim, 'ms after marker');

  await new Promise((res) => setTimeout(res, 2500));
  const markTransform = await page.$eval('#mark', (el) => el.style.transform);
  const letterEarly = await page.$eval('.lt i', (el) => getComputedStyle(el).opacity);
  assert('MARK_BLOOM_AT_2.5S', markTransform.includes('scale(2.4)'), markTransform);
  assert('WORD_HIDDEN_AT_2.5S', letterEarly === '0', `opacity=${letterEarly}`);

  await new Promise((res) => setTimeout(res, 4000));
  const state = await page.evaluate(() => ({
    rv: !!document.querySelector('.rv'),
    lt: Array.from(document.querySelectorAll('.lt i')).map((el) => getComputedStyle(el).opacity),
    e: Array.from(document.querySelectorAll('.e')).map((el) => getComputedStyle(el).opacity),
  }));
  console.log('at ~6.5s state', state);
  assert('OVERLAY_PRESENT_AT_6.5S', state.rv);
  assert(
    'WORD_RAISED_AT_6.5S',
    state.lt.length === 8 && state.lt.every((o) => o === '1'),
    JSON.stringify(state.lt)
  );
  assert(
    'DOTS_VISIBLE_AT_6.5S',
    state.e.length === 3 && state.e.every((o) => o === '1'),
    JSON.stringify(state.e)
  );

  await page.waitForFunction(() => !document.querySelector('.rv'), { timeout: 12000 });
  const appVisible = await page.$eval('.app', (el) => {
    const r = el.getBoundingClientRect();
    return r.width > 100 && r.height > 100;
  });
  assert('APP_VISIBLE_AFTER_REVEAL', appVisible);
  await new Promise((res) => setTimeout(res, 1200));
  await page.screenshot({ path: path.join(OUT, 'reveal-after.png') });

  assert('NO_PAGE_ERRORS', errors.length === 0, errors.join(' | '));
  await browser.close();
  console.log('DONE');
})().catch((e) => {
  console.error('E2E_ERROR', e);
  process.exit(1);
});