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

async function listMembers(slug, token) {
  const r = await api(`/chat/rooms/${encodeURIComponent(slug)}/members?limit=100`, undefined, token);
  const items = r.data?.items ?? r.data?.members ?? [];
  return { status: r.status, usernames: items.map((m) => m.username), names: items.map((m) => m.display_name || m.username) };
}

const BROWSER_PREDICATE = () => !document.querySelector('.rv');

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

  async function loadRoom(slug, roomName) {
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
    await page.waitForFunction(() => !!document.querySelector('.plist .row'), { timeout: 10000 });
  }

  async function clickMemberAvatar(displayName) {
    const ok = await page.evaluate((name) => {
      const rows = [...document.querySelectorAll('.plist .row')];
      const row = rows.find((el) => (el.textContent || '').toLowerCase().includes(name.toLowerCase()));
      if (!row) return false;
      const av = row.querySelector('button.avbtn');
      if (!av) return false;
      av.click();
      return true;
    }, displayName);
    assert('PROFILE_TARGET_OPENED', ok, displayName);
  }

  async function kickViaList(username, displayName) {
    const before = await listMembers(currentSlug, owner.token);
    assert('LIST_MEMBER_PRESENT', before.usernames.includes(username), before.usernames.join(','));

    const kickBtn = await page.evaluate((name) => {
      const buttons = [...document.querySelectorAll('.plist .row button[aria-label^="Kick "]')];
      const btn = buttons.find((b) => (b.getAttribute('aria-label') || '').toLowerCase().includes(name.toLowerCase()));
      if (!btn) return false;
      btn.click();
      return true;
    }, displayName);
    assert('KICK_BUTTON_CLICKED', kickBtn);

    await page.waitForFunction(() => {
      const d = document.getElementById('dDel');
      return !!(d && d.open);
    }, { timeout: 5000 });
    const title = await page.$eval('#dDel-t', (el) => el.textContent);
    assert('KICK_CONFIRM_TITLE', /^Kick .+\?$/i.test(title || ''), title);
    const okInfo = await page.$$eval('#dDel button', (btns) => ({
      texts: btns.map((b) => b.textContent),
      found: btns.some((b) => (b.textContent || '').trim() === 'Kick'),
    }));
    assert('KICK_CONFIRM_OK', okInfo.found, JSON.stringify(okInfo.texts));
    await page.click('#dDel button.x');
    await page.waitForFunction(() => {
      const d = document.getElementById('dDel');
      return !!(d && !d.open);
    }, { timeout: 5000 });
    await page.waitForFunction(
      (name) => ![...document.querySelectorAll('.plist .row')].some((el) => (el.textContent || '').toLowerCase().includes(name.toLowerCase())),
      { timeout: 10000 },
      displayName
    );
    const after = await listMembers(currentSlug, owner.token);
    assert('LIST_MEMBER_REMOVED', !after.usernames.includes(username), after.usernames.join(','));
    return true;
  }

  async function kickViaProfile(username, displayName) {
    await clickMemberAvatar(displayName);
    await page.waitForSelector('.up-card', { state: 'visible', timeout: 5000 });
    const profileKick = await page.evaluate(() => {
      const card = document.querySelector('.up-card');
      const btn = [...(card?.querySelectorAll('button') ?? [])].find((b) => (b.textContent || '').trim() === 'Kick');
      if (!btn) return false;
      btn.click();
      return true;
    });
    assert('PROFILE_KICK_BUTTON', profileKick);
    await page.waitForFunction(() => {
      const d = document.getElementById('dDel');
      return !!(d && d.open);
    }, { timeout: 5000 });
    await page.click('#dDel button.x');
    await page.waitForFunction(() => {
      const d = document.getElementById('dDel');
      return !!(d && !d.open);
    }, { timeout: 5000 });
    await page.waitForFunction(
      (name) => ![...document.querySelectorAll('.plist .row')].some((el) => (el.textContent || '').toLowerCase().includes(name.toLowerCase())),
      { timeout: 10000 },
      displayName
    );
    const after = await listMembers(currentSlug, owner.token);
    assert('PROFILE_MEMBER_REMOVED', !after.usernames.includes(username), after.usernames.join(','));
    return true;
  }

  // Room: owner adds robot via API, then kicks via the member list and profile.
  const roomName = 'Kick Ui ' + Date.now().toString(36);
  const created = await api('/chat/rooms', { name: roomName, type: 'public' }, owner.token);
  if (created.status !== 201 || !created.data?.slug) {
    console.log('CREATE_ROOM_FAILED', created.status, JSON.stringify(created.data).slice(0, 400));
    process.exit(2);
  }
  const currentSlug = created.data.slug;
  console.log('ROOM', currentSlug);

  const add = await api(`/chat/rooms/${encodeURIComponent(currentSlug)}/members`, { members: ['robot'] }, owner.token);
  assert('API_ADD_ROBOT', add.status === 200, JSON.stringify(add.data).slice(0, 200));

  await loadRoom(currentSlug, roomName);

  const listKick = await page.evaluate(() => {
    const btn = document.querySelector('.plist .row button[aria-label^="Kick "]');
    if (!btn) return null;
    const r = btn.getBoundingClientRect();
    const cs = getComputedStyle(btn);
    return { label: btn.getAttribute('aria-label'), visible: r.width > 0 && r.height > 0 && cs.opacity !== '0', opacity: cs.opacity };
  });
  assert('LIST_KICK_BUTTON', !!listKick && listKick.visible, JSON.stringify(listKick));

  const kicked = await kickViaList('robot', 'Robot');
  if (kicked) {
    const addBack = await api(`/chat/rooms/${encodeURIComponent(currentSlug)}/members`, { members: ['robot'] }, owner.token);
    assert('API_READD_ROBOT', addBack.status === 200, JSON.stringify(addBack.data).slice(0, 200));
    await page.reload({ waitUntil: 'networkidle2' });
    await page.waitForFunction(BROWSER_PREDICATE, { timeout: 25000 });
    await page.waitForFunction(
      (name) => {
        const h = document.querySelector('#rn');
        return h && h.textContent === name;
      },
      { timeout: 15000 },
      roomName
    );
    await page.waitForFunction(() => !!document.querySelector('.plist .row'), { timeout: 10000 });

    const profileKicked = await kickViaProfile('robot', 'Robot');
    assert('PROFILE_KICK_ENDS', profileKicked);
  }

  assert('NO_PAGE_ERRORS', errors.length === 0, errors.slice(0, 2).join(' | '));

  await browser.close();
  console.log('DONE');
})().catch((e) => {
  console.error('E2E_CRASH', e);
  process.exit(1);
});