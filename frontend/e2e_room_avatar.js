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

async function api(p, body, token) {
  const r = await fetch(API + p, {
    method: body ? 'POST' : 'GET',
    headers: {
      'Content-Type': 'application/json',
      ...(token ? { Authorization: `Bearer ${token}` } : {}),
    },
    body: body ? JSON.stringify(body) : undefined,
  });
  return { status: r.status, data: await r.json().catch(() => null) };
}

const PNG_BUF = Buffer.from(
  'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=',
  'base64'
);

(async () => {
  fs.mkdirSync(OUT, { recursive: true });
  const pngPath = path.join(OUT, 'room-avatar.png');
  fs.writeFileSync(pngPath, PNG_BUF);

  const username0 = 'probe_mxvmuvx1';
  const password = 'Passw0rd!23';

  let token;
  let refresh;
  let profile;

  // Prefer a known account: registration is rate-limited (5/hour/IP) and
  // repeated e2e runs exhaust the quota.
  let lr = await api('/auth/login', { username: username0, password });
  if (lr.status === 200) {
    token = lr.data.access;
    refresh = lr.data.refresh;
    profile = await (await fetch(API + '/auth/profile', { headers: { Authorization: `Bearer ${token}` } })).json();
  } else {
    const username = 'rav_' + Date.now().toString(36);
    const email = username + '@example.com';
    let reg = await api('/auth/register', { username, email, password, password2: password });
    if (reg.status !== 201) {
      console.log('REGISTER_FAILED', reg.status, JSON.stringify(reg.data).slice(0, 400));
      process.exit(2);
    }
    let login = await api('/auth/login', { username, password });
    if (login.status !== 200) {
      console.log('LOGIN_FAILED', login.status, JSON.stringify(login.data).slice(0, 400));
      process.exit(2);
    }
    token = login.data.access;
    refresh = login.data.refresh;
    profile = await (await fetch(API + '/auth/profile', { headers: { Authorization: `Bearer ${token}` } })).json();
  }

  const roomName = 'Room Avatar ' + Date.now().toString(36);
  const created = await api('/chat/rooms', { name: roomName, type: 'public' }, token);
  if (created.status !== 201 || !created.data?.slug) {
    console.log('CREATE_ROOM_FAILED', created.status, JSON.stringify(created.data).slice(0, 400));
    process.exit(2);
  }
  const slug = created.data.slug;
  console.log('ROOM', slug);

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
  page.on('request', (req) => {
    if (req.method() === 'PATCH' && req.url().includes('/chat/rooms/')) console.log('PATCH_BODY', req.postData());
  });

  await page.goto(FE + '/', { waitUntil: 'networkidle2' });
  await page.evaluate(
    ({ access, refresh, user }) => {
      localStorage.setItem('access_token', access);
      localStorage.setItem('refresh_token', refresh);
      localStorage.setItem('user', JSON.stringify(user));
    },
    { access: token, refresh, user: profile }
  );
  await page.goto(FE + '/rooms/' + encodeURIComponent(slug), { waitUntil: 'networkidle2' });

  // Logo reveal overlay covers the UI on every authenticated load; let it finish.
  await page.waitForFunction(() => !document.querySelector('.rv'), { timeout: 25000 });

  await page.waitForFunction(
    (name) => {
      const h = document.querySelector('#rn');
      return h && h.textContent === name;
    },
    { timeout: 15000 },
    roomName
  );

  const headerAvatar = '.mainhd button.avbtn';
  const settingsOpenBrowser = () => !!document.querySelector('#rs-name');
  const openSettings = async () => {
    for (let i = 0; i < 6; i += 1) {
      await page.click(headerAvatar).catch(() => {});
      try {
        await page.waitForFunction(settingsOpenBrowser, { timeout: 3000 });
        return true;
      } catch {
        await new Promise((r) => setTimeout(r, 600));
      }
    }
    return false;
  };

  assert('ROOM_SETTINGS_OPENS_ON_HEADER_AVATAR', await openSettings());

  const initialName = await page.$eval('#rs-name', (el) => el.value);
  assert('RS_SHOWS_ROOM_NAME', initialName === roomName, initialName);
  const initialAbout = await page.$eval('#rs-about', (el) => el.value);
  assert('RS_SHOWS_EMPTY_DESCRIPTION', initialAbout === '', JSON.stringify(initialAbout));

  // Set a description (native setter so React's controlled input picks it up).
  await page.$eval('#rs-about', (el, v) => {
    const setter = Object.getOwnPropertyDescriptor(window.HTMLTextAreaElement.prototype, 'value').set;
    setter.call(el, v);
    el.dispatchEvent(new Event('input', { bubbles: true }));
  }, 'Automated room description for avatar test.');

  const input = await page.$('#rs-photo-input');
  assert('RS_PHOTO_INPUT_PRESENT', !!input);
  await input.uploadFile(pngPath);

  await page.waitForFunction(
    () => {
      const btn = document.getElementById('rs-remove');
      return !!btn && !btn.disabled;
    },
    { timeout: 8000 }
  );
  assert('RS_PREVIEW_READY', true);
  const blobImg = await page.$eval('.rs-ava img', (el) => el.src.startsWith('blob:')).catch(() => false);
  assert('RS_PREVIEW_USES_BLOB', blobImg);

  await page.click('#rs-save');
  let closed = false;
  try {
    await page.waitForFunction(() => !document.querySelector('[data-room-settings-scrim]'), { timeout: 20000 });
    closed = true;
  } catch {}
  assert('RS_CLOSES_AFTER_SAVE', closed);

  // Verify persisted state via API.
  const fresh = await (await fetch(API + '/chat/rooms/' + encodeURIComponent(slug), {
    headers: { Authorization: `Bearer ${token}` },
  })).json();
  assert('API_DESCRIPTION_PERSISTED', fresh.description === 'Automated room description for avatar test.', fresh.description);
  assert('API_ROOM_AVATAR_PERSISTED', !!fresh.avatar_url, fresh.avatar_url);
  assert('API_AVATAR_URL_SHAPE', /^\/api\/files\/avatars\/\d+$/.test(fresh.avatar_url || ''), fresh.avatar_url);

  // Reopen and verify the UI shows the persisted description and the SERVER avatar (not a stale blob).
  await new Promise((r) => setTimeout(r, 800));
  let reopened = false;
  for (let i = 0; i < 5 && !reopened; i += 1) {
    await page.click(headerAvatar).catch(() => {});
    try {
      await page.waitForFunction(settingsOpenBrowser, { timeout: 4000 });
      reopened = true;
    } catch {
      await new Promise((r) => setTimeout(r, 500));
    }
  }
  assert('ROOM_SETTINGS_REOPENS_AFTER_SAVE', reopened);
  const descValue = await page.$eval('#rs-about', (el) => el.value);
  assert('RS_UI_DESCRIPTION_SHOWN', descValue === 'Automated room description for avatar test.', descValue);

  const avatarImg = await page.$('.rs-ava img').catch(() => null);
  const avatarSrc = avatarImg ? await page.evaluate((el) => el.src, avatarImg) : '';
  assert('RS_UI_ROOM_AVATAR_RENDERED', !!avatarImg && avatarSrc.startsWith('http'), avatarSrc.slice(0, 120));
  assert('RS_SHOWS_SERVER_AVATAR_NOT_BLOB', !avatarSrc.includes('blob:'), avatarSrc.slice(0, 120));

  const removeEnabled = await page.evaluate(() => {
    const b = document.getElementById('rs-remove');
    return !!b && !b.disabled;
  });
  assert('RS_REMOVE_AVAILABLE', removeEnabled);

  // Sidebar reflects the new avatar after the in-settings save (list refreshed).
  const sideAvatar = await page.evaluate((roomName) => {
    const btns = Array.from(document.querySelectorAll('button'));
    const row = btns.find((b) => b.textContent && b.textContent.includes(roomName));
    if (!row) return null;
    const av = row.querySelector('.av');
    return av ? getComputedStyle(av).backgroundImage : null;
  }, roomName);
  assert('SIDEBAR_SHOWS_ROOM_AVATAR', !!sideAvatar && /url\(/.test(sideAvatar) && !sideAvatar.includes('none'), sideAvatar);

  // The sidebar list DTO must carry the avatar on its own (not only via the
  // in-memory update from the save), so check the preview API and a reload.
  const preview = await api('/chat/rooms/preview?limit=50', undefined, token);
  const previewItem = (preview.data?.items ?? []).find((r) => r.slug === slug);
  assert(
    'API_LIST_ITEM_HAS_AVATAR',
    !!previewItem && previewItem.avatar_url === fresh.avatar_url,
    previewItem?.avatar_url ?? 'missing'
  );

  await page.reload({ waitUntil: 'networkidle2' });
  await page.waitForFunction(() => !document.querySelector('.rv'), { timeout: 25000 });
  await page.waitForFunction(
    (name) => {
      const h = document.querySelector('#rn');
      return h && h.textContent === name;
    },
    { timeout: 15000 },
    roomName
  );
  const sideAvatarAfterReload = await page.evaluate((roomName) => {
    const btns = Array.from(document.querySelectorAll('button'));
    const row = btns.find((b) => b.textContent && b.textContent.includes(roomName));
    if (!row) return null;
    const av = row.querySelector('.av');
    return av ? getComputedStyle(av).backgroundImage : null;
  }, roomName);
  assert(
    'SIDEBAR_AVATAR_AFTER_RELOAD',
    !!sideAvatarAfterReload && /url\(/.test(sideAvatarAfterReload) && !sideAvatarAfterReload.includes('none'),
    sideAvatarAfterReload
  );

  assert('NO_PAGE_ERRORS', errors.length === 0, errors.slice(0, 2).join(' | '));

  await browser.close();
  console.log('DONE');
})().catch((e) => {
  console.error('E2E_CRASH', e);
  process.exit(1);
});