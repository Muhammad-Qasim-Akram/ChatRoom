const puppeteer = require('puppeteer-core');
const fs = require('fs');

const FE = 'http://localhost:3000';
const API = 'http://localhost:5086/api';
const OUT = 'C:\\Users\\Muhammad Qasim Akram\\AppData\\Local\\Temp\\kilo';

function assert(name, cond, extra = '') {
  console.log(`${cond ? 'PASS' : 'FAIL'} ${name}${extra ? ' :: ' + extra : ''}`);
  if (!cond) process.exitCode = 1;
}

async function api(p, body, token, method = body ? 'POST' : 'GET') {
  const r = await fetch(API + p, {
    method,
    headers: {
      'Content-Type': 'application/json',
      ...(token ? { Authorization: `Bearer ${token}` } : {}),
    },
    body: body ? JSON.stringify(body) : undefined,
  });
  return { status: r.status, data: await r.json().catch(() => null) };
}

async function loginKnown(username, password) {
  const r = await api('/auth/login', { username, password });
  if (r.status !== 200) throw new Error(`login ${r.status}: ${JSON.stringify(r.data).slice(0, 200)}`);
  const profile = await (await fetch(API + '/auth/profile', { headers: { Authorization: `Bearer ${r.data.access}` } })).json();
  return { username, token: r.data.access, refresh: r.data.refresh, user: profile };
}

const BROWSER_PREDICATE = () => !document.querySelector('.rv');
const AVATAR_DATA_URL = 'data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=';

(async () => {
  fs.mkdirSync(OUT, { recursive: true });

  let owner;
  try {
    owner = await loginKnown('probe_mxvmuvx1', 'Passw0rd!23');
    console.log('OWNER(probe) INVITE(robot)');
  } catch (e) {
    console.log('probe login unavailable:', e.message);
    process.exit(2);
  }

  const roomName = 'Person Profile ' + Date.now().toString(36);
  const created = await api('/chat/rooms', { name: roomName, type: 'public' }, owner.token);
  if (created.status !== 201 || !created.data?.slug) {
    console.log('CREATE_ROOM_FAILED', created.status, JSON.stringify(created.data).slice(0, 400));
    process.exit(2);
  }
  const slug = created.data.slug;

  const add = await api(`/chat/rooms/${encodeURIComponent(slug)}/members`, { members: ['robot'] }, owner.token);
  const membersAfter = await api(`/chat/rooms/${encodeURIComponent(slug)}/members?limit=100`, undefined, owner.token);
  const usernames = ((membersAfter.data?.items ?? membersAfter.data?.members ?? []) || []).map((m) => m.username);
  assert('INVITE_ADDED_TO_ROOM', add.status === 200 && usernames.includes('robot'), usernames.join(','));

  const browser = await puppeteer.launch({
    executablePath: 'C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe',
    headless: 'new',
    args: ['--no-sandbox', '--disable-dev-shm-usage', '--force-device-scale-factor=1'],
  });
  const page = await browser.newPage();
  await page.setCacheEnabled(false);
  await page.setViewport({ width: 1280, height: 900 });
  const errors = [];
  page.on('pageerror', (e) => errors.push(e.stack || String(e)));

  await page.goto(FE + '/', { waitUntil: 'networkidle2' });
  await page.evaluate(
    ({ access, refresh, user }) => {
      localStorage.setItem('access_token', access);
      localStorage.setItem('refresh_token', refresh);
      localStorage.setItem('user', JSON.stringify(user));
    },
    { access: owner.token, refresh: owner.refresh, user: owner.user }
  );
  await page.goto(FE + '/rooms/' + encodeURIComponent(slug), { waitUntil: 'networkidle2' });
  await page.waitForFunction(BROWSER_PREDICATE, { timeout: 25000 });
  await page.waitForFunction(
    (name) => {
      const h = document.querySelector('#rn');
      return h && h.textContent === name;
    },
    { timeout: 15000 },
    roomName
  );

  // Click the member avatar for robot in the right-panel members list.
  const robotAvatar = () =>
    Array.from(document.querySelectorAll('button.avbtn')).some((b) =>
      /view robot profile/i.test(b.getAttribute('aria-label') || '')
    );
  await page.waitForFunction(robotAvatar, { timeout: 15000 });
  await page.setRequestInterception(true);
  page.on('request', (req) => {
    if (req.method() === 'GET' && req.url().includes('/chat/profile/robot')) {
      req.respond({
        status: 200,
        contentType: 'application/json',
        headers: { 'Access-Control-Allow-Origin': '*' },
        body: JSON.stringify({
          username: 'robot',
          display_name: 'Robot',
          bio: 'MOCKED AVATAR PROFILE',
          avatar_url: AVATAR_DATA_URL,
          is_online: true,
          last_seen: '2026-12-20T11:12:15.535107Z',
        }),
      });
      return;
    }
    req.continue();
  });
  await page.evaluate(() => {
    const b = Array.from(document.querySelectorAll('button.avbtn')).find((x) =>
      /view robot profile/i.test(x.getAttribute('aria-label') || '')
    );
    if (b) b.click();
  });

  const profileCard = () => {
    const c = document.querySelector('.up-card');
    return !!c && c.textContent.includes('@robot');
  };
  await page.waitForFunction(profileCard, { timeout: 15000 });
  assert('PROFILE_CARD_OPENS', true);
  await page.waitForFunction(() => !!document.querySelector('.up-card .up-bio'), { timeout: 5000 });

  const cardInfo = await page.evaluate(() => {
    const c = document.querySelector('.up-card');
    if (!c) return null;
    const actions = Array.from(c.querySelectorAll('.up-pill')).map((b) => b.textContent.trim());
    return {
      heading: c.querySelector('.up-name')?.textContent ?? '',
      text: c.textContent ?? '',
      actions,
      kickIcon: !!c.querySelector('.up-kick'),
      kickText: c.querySelector('.up-kick')?.textContent.trim() ?? '',
      kickSvg: !!c.querySelector('.up-kick svg'),
      oldProfile: !!c.querySelector('.phead'),
      newShell: !!c.querySelector('.up-top') && !!c.querySelector('.up-foot'),
    };
  });
  assert('PROFILE_HEADING', !!cardInfo && cardInfo.heading === 'Robot', cardInfo?.heading);
  assert('PROFILE_SHOWS_USERNAME', !!cardInfo && cardInfo.text.includes('@robot'));

  const layout = await page.evaluate(() => {
    const card = document.querySelector('.up-card');
    const top = card?.querySelector('.up-top');
    const id = card?.querySelector('.up-id');
    const bio = card?.querySelector('.up-bio');
    const name = card?.querySelector('.up-name');
    const handle = card?.querySelector('.up-handle');
    const avatar = card?.querySelector('.up-ava');
    const cs = top ? getComputedStyle(top) : null;
    const broken = card
      ? [...card.querySelectorAll('img')].filter((i) => (i.getAttribute('src') || '').includes('/api/files/avatars')).length
      : 0;
    return {
      avatarClass: avatar?.className ?? null,
      avatarBg: avatar ? getComputedStyle(avatar).backgroundImage : null,
      broken,
      topDirection: cs?.flexDirection,
      topAlign: cs?.alignItems,
      topText: cs?.textAlign,
      hasId: !!id,
      bioAlign: bio ? getComputedStyle(bio).textAlign : null,
      nameAlign: name ? getComputedStyle(name).textAlign : null,
      handleAlign: handle ? getComputedStyle(handle).textAlign : null,
      hasStatus: !!card?.querySelector('.up-status'),
      hasDot: !!card?.querySelector('.up-dot'),
      cardText: card?.textContent ?? '',
    };
  });
  assert(
    'PROFILE_AVATAR_IMAGE',
    !!layout.avatarBg && layout.avatarBg.includes('data:image/png'),
    String(layout.avatarBg).slice(0, 120)
  );
  assert(
    'PROFILE_AVATAR_COMPONENT',
    !!layout.avatarClass && layout.avatarClass.includes('av') && layout.avatarClass.includes('up-ava') && layout.broken === 0,
    JSON.stringify({ avatarClass: layout.avatarClass, broken: layout.broken })
  );
  assert(
    'PROFILE_LEFT_ALIGNED',
    layout.topDirection === 'row' && layout.topAlign === 'flex-start' && layout.topText === 'left' &&
      layout.hasId && layout.bioAlign === 'left' && layout.nameAlign === 'left' && layout.handleAlign === 'left',
    JSON.stringify(layout)
  );
  assert(
    'PROFILE_NO_STATUS',
    !layout.hasStatus && !layout.hasDot && !/online|offline/i.test(layout.cardText),
    JSON.stringify({ hasStatus: layout.hasStatus, hasDot: layout.hasDot, text: layout.cardText.slice(0, 120) })
  );
  assert('PROFILE_NEW_DESIGN', !!cardInfo && cardInfo.newShell && !cardInfo.oldProfile);
  assert(
    'PROFILE_ACTIONS',
    !!cardInfo && cardInfo.actions.includes('Message') && cardInfo.kickIcon && cardInfo.kickText === '' && cardInfo.kickSvg,
    (cardInfo?.actions || []).join(' | ')
  );

  await page.evaluate(() => {
    document.querySelector('.up-card .up-kebab')?.click();
  });
  await page.waitForFunction(() => !!document.querySelector('.up-card .up-menu'), { timeout: 3000 });
  const menuInfo = await page.evaluate(() =>
    [...document.querySelectorAll('.up-card .up-menu button')].map((b) => b.textContent.trim())
  );
  assert(
    'PROFILE_MENU_ACTIONS',
    !!menuInfo && ['Report', 'Block Robot'].every((t) => menuInfo.includes(t)) && !menuInfo.includes('Kick Robot'),
    (menuInfo || []).join(' | ')
  );
  await page.evaluate(() => {
    [...document.querySelectorAll('.up-card .up-menu button')]
      .find((b) => b.textContent === 'Block Robot')
      ?.click();
  });
  await page.waitForFunction(() => !!document.querySelector('.up-card .up-undo'), { timeout: 3000 });
  await page.evaluate(() => {
    [...document.querySelectorAll('.up-card .up-undo button')].find((b) => b.textContent === 'Undo')?.click();
  });
  await page.waitForFunction(() => !document.querySelector('.up-card .up-undo'), { timeout: 3000 });
  assert('PROFILE_BLOCK_UNDO', true);

  // Theme follows [data-theme=dark] / [data-theme=light] on the card.
  const themeBg = () =>
    page.evaluate(() => {
      const c = document.querySelector('.up-card');
      return c ? getComputedStyle(c).backgroundColor : '';
    });
  await page.evaluate(() => document.documentElement.setAttribute('data-theme', 'dark'));
  await new Promise((r) => setTimeout(r, 250));
  const darkBg = await themeBg();
  assert('PROFILE_THEME_DARK', darkBg === 'rgb(33, 29, 30)', darkBg);

  await page.evaluate(() => document.documentElement.setAttribute('data-theme', 'light'));
  await new Promise((r) => setTimeout(r, 250));
  const lightBg = await themeBg();
  assert('PROFILE_THEME_LIGHT', lightBg === 'rgb(251, 252, 251)', lightBg);

  await page.evaluate(() => document.documentElement.removeAttribute('data-theme'));
  await new Promise((r) => setTimeout(r, 250));

  await page.click('button.up-x[aria-label="Close"]');
  await page.waitForFunction(() => !document.querySelector('[data-profile-scrim]'), { timeout: 5000 });
  assert('PROFILE_CLOSES', true);

  assert('NO_PAGE_ERRORS', errors.length === 0, errors.slice(0, 2).join(' | '));

  await browser.close();
  console.log('DONE');
})().catch((e) => {
  console.error('E2E_CRASH', e);
  process.exit(1);
});