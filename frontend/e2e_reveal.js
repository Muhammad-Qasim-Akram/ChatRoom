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

  let session;
  let r = await api('/auth/register', { username, email, password, password2: password });
  if (r.status === 201) {
    r = await api('/auth/login', { username, password });
    if (r.status !== 200) {
      console.log('LOGIN_FAILED', r.status, JSON.stringify(r.data).slice(0, 400));
      process.exit(1);
    }
    const profile = await (
      await fetch(API + '/auth/profile', { headers: { Authorization: `Bearer ${r.data.access}` } })
    ).json();
    session = { access: r.data.access, refresh: r.data.refresh, user: profile, mock: false };
  } else if (r.status === 429) {
    session = {
      access: 'mock-access-token',
      refresh: 'mock-refresh-token',
      user: {
        id: 900000001,
        username: 'reveal_mock',
        email: 'reveal_mock@example.com',
        date_joined: new Date().toISOString(),
        email_verified_at: new Date().toISOString(),
      },
      mock: true,
    };
    console.log('REGISTER_RATE_LIMITED — using mock profile fixture');
  } else {
    console.log('REGISTER_FAILED', r.status, JSON.stringify(r.data).slice(0, 400));
    process.exit(1);
  }

  const browser = await puppeteer.launch({
    executablePath: 'C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe',
    headless: 'new',
    args: ['--no-sandbox', '--disable-dev-shm-usage', '--force-device-scale-factor=1'],
  });
  const page = await browser.newPage();
  await page.setCacheEnabled(false);
  await page.setViewport({ width: 1280, height: 900 });
  await page.evaluateOnNewDocument(() => {
    window.__revealT0 = null;
    const tick = () => {
      const m = document.querySelector('#mark');
      if (window.__revealT0 === null && m && m.style.transform.includes('scale(2.4)')) {
        window.__revealT0 = performance.now();
      }
      requestAnimationFrame(tick);
    };
    requestAnimationFrame(tick);
  });
  const errors = [];
  page.on('pageerror', (e) => errors.push(String(e)));

  await page.goto(FE + '/', { waitUntil: 'networkidle2' });
  if (session.mock) {
    await page.setRequestInterception(true);
    page.on('request', (req) => {
      if (req.url().includes('/api/auth/profile')) {
        req.respond({ status: 200, contentType: 'application/json', body: JSON.stringify(session.user) });
      } else if (req.url().includes('/api/auth/refresh')) {
        req.respond({
          status: 200,
          contentType: 'application/json',
          body: JSON.stringify({ access: session.access, refresh: session.refresh }),
        });
      } else {
        req.continue();
      }
    });
  }
  await page.evaluate(
    ({ access, refresh, user }) => {
      localStorage.setItem('access_token', access);
      localStorage.setItem('refresh_token', refresh);
      localStorage.setItem('user', JSON.stringify(user));
    },
    session
  );
  await page.reload({ waitUntil: 'networkidle2' });

  await page.waitForFunction(() => window.__revealT0 !== null, { timeout: 5000 });
  const { t0: tAnim, now: pageNow } = await page.evaluate(() => ({
    t0: window.__revealT0,
    now: performance.now(),
  }));
  const lag = pageNow - tAnim;
  console.log('REVEAL_START at page t=', Math.round(tAnim), 'lag=', Math.round(lag));
  const fontOk = await page.evaluate(() => document.fonts.check('700 190px "Schibsted Grotesk"'));
  assert('SCHIBSTED_FONT_LOADED', fontOk);

  const waitUntil = (target) => new Promise((res) => setTimeout(res, Math.max(0, target - lag)));
  await waitUntil(2500);
  const markTransform = await page.$eval('#mark', (el) => el.style.transform);
  const letterEarly = await page.$eval('.lt i', (el) => getComputedStyle(el).opacity);
  assert('MARK_BLOOM_AT_2.5S', markTransform.includes('scale(2.4)'), markTransform);
  assert('WORD_HIDDEN_AT_2.5S', letterEarly === '0', `opacity=${letterEarly}`);
  const stage = await page.$eval('#stage', (el) => {
    const r = el.getBoundingClientRect();
    return { left: r.left, top: r.top, right: r.right, bottom: r.bottom, vw: innerWidth, vh: innerHeight };
  });
  assert(
    'NO_LETTERBOX_AT_2.5S',
    stage.left <= 1 && stage.top <= 1 && stage.right >= stage.vw - 1 && stage.bottom >= stage.vh - 1,
    JSON.stringify(stage)
  );

  const samples = await page.evaluate(async () => {
    const t0 = window.__revealT0;
    return await new Promise((resolve) => {
      const out = [];
      const tick = () => {
        const rv = document.querySelector('.rv');
        const app = document.querySelector('.app');
        out.push({
          t: Math.round(performance.now() - t0),
          rv: !!rv,
          lt: rv ? Array.from(document.querySelectorAll('.lt i')).map((el) => getComputedStyle(el).opacity) : [],
          e: rv ? Array.from(document.querySelectorAll('.e')).map((el) => getComputedStyle(el).opacity) : [],
          appT: app ? getComputedStyle(app).transform : null,
          appO: app ? getComputedStyle(app).opacity : null,
        });
        if (performance.now() - t0 < 8500) requestAnimationFrame(tick);
        else resolve(out);
      };
      requestAnimationFrame(tick);
    });
  });
  const finalVisible = samples.find(
    (s) =>
      s.t >= 6200 &&
      s.t <= 7200 &&
      s.rv &&
      s.lt.length === 8 &&
      s.lt.every((o) => o === '1') &&
      s.e.length === 3 &&
      s.e.every((o) => o === '1')
  );
  assert(
    'WORD_AND_DOTS_VISIBLE_BEFORE_END',
    !!finalVisible,
    JSON.stringify(samples.filter((s) => s.t >= 6000 && s.t <= 7400 && s.rv).slice(-3))
  );
  assert('OVERLAY_ENDS', samples[samples.length - 1].rv === false);
  const scrollFrames = samples.filter((s) => s.t >= 7400 && s.t <= 8100 && s.appT && s.appT !== 'none');
  assert('APP_SCROLL_UP_ANIMATES', scrollFrames.length > 0, JSON.stringify(scrollFrames.slice(0, 3)));
  const settledFrames = samples.filter((s) => s.t >= 8300 && s.appT === 'none');
  assert('APP_SCROLL_UP_SETTLES', settledFrames.length > 0, JSON.stringify(settledFrames.slice(-1)));
  console.log('reveal samples', samples.length, 'last', samples[samples.length - 1]);

  await page.waitForFunction(() => !document.querySelector('.rv'), { timeout: 12000 });
  const appVisible = await page.$eval('.app', (el) => {
    const r = el.getBoundingClientRect();
    return r.width > 100 && r.height > 100;
  });
  assert('APP_VISIBLE_AFTER_REVEAL', appVisible);
  await new Promise((res) => setTimeout(res, 1200));
  const appTransform = await page.$eval('.app', (el) => getComputedStyle(el).transform);
  assert('APP_SCROLL_UP_SETTLED', appTransform === 'none', appTransform);
  await page.screenshot({ path: path.join(OUT, 'reveal-after.png') });

  assert('NO_PAGE_ERRORS', errors.length === 0, errors.join(' | '));
  await browser.close();
  console.log('DONE');
})().catch((e) => {
  console.error('E2E_ERROR', e);
  process.exit(1);
});