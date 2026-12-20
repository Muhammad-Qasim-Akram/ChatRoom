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

async function registerAndLogin(prefix) {
  const username = prefix + Date.now().toString(36) + Math.random().toString(36).slice(2, 6);
  const email = username + '@example.com';
  const password = 'Passw0rd!23';
  let r = await api('/auth/register', { username, email, password, password2: password });
  if (r.status !== 201) throw new Error(`register ${r.status}`);
  r = await api('/auth/login', { username, password });
  if (r.status !== 200) throw new Error(`login ${r.status}`);
  const profile = await (await fetch(API + '/auth/profile', { headers: { Authorization: `Bearer ${r.data.access}` } })).json();
  return { username, token: r.data.access, refresh: r.data.refresh, user: profile };
}

async function listMembers(slug, token) {
  const r = await api(`/chat/rooms/${encodeURIComponent(slug)}/members?limit=100`, undefined, token);
  const items = r.data?.items ?? r.data?.members ?? [];
  return { status: r.status, usernames: items.map((m) => m.username) };
}

const BROWSER_PREDICATE = () => !document.querySelector('.rv');

(async () => {
  fs.mkdirSync(OUT, { recursive: true });

  // Registration is rate-limited (5/hour/IP), so prefer known accounts:
  // owner probe_mxvmuvx1 (creates rooms) and invitee robot (known addable,
  // lowercase; "ROBOT" is not a user and is silently skipped).
  let owner;
  let invUsername = 'robot';
  try {
    owner = await loginKnown('probe_mxvmuvx1', 'Passw0rd!23');
    console.log('OWNER(probe) INVITE(robot)');
  } catch (e) {
    console.log('probe login unavailable, registering fresh:', e.message);
    owner = await registerAndLogin('own_');
    const inv = await registerAndLogin('inv_');
    invUsername = inv.username;
    console.log('OWNER', owner.username, 'INVITE', invUsername);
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
    await page.waitForFunction(() => !!document.getElementById('panelAddMemberBtn'), { timeout: 10000 });
  }

  async function openPopup() {
    await page.click('#panelAddMemberBtn');
    await page.waitForFunction(() => {
      const d = document.getElementById('dAddMember');
      return !!(d && d.open);
    }, { timeout: 5000 });
  }

  async function closePopup() {
    await page.waitForFunction(() => {
      const d = document.getElementById('dAddMember');
      return !!(d && !d.open);
    }, { timeout: 5000 });
  }

  async function fillPopup(value) {
    await page.$eval('#panelAddMember', (el, v) => {
      const setter = Object.getOwnPropertyDescriptor(window.HTMLInputElement.prototype, 'value').set;
      setter.call(el, v);
      el.dispatchEvent(new Event('input', { bubbles: true }));
    }, value);
  }

  async function addViaConfirm() {
    await openPopup();
    // The text field lives only inside the popup, never in the panel.
    assert('POPUP_OPENS_WITH_FIELD', !!(await page.$('#panelAddMember')));
    await fillPopup(invUsername);
    await page.click('#panelAddMemberConfirm');
    try {
      await page.waitForFunction(
        (name) => {
          const d = document.getElementById('dAddMember');
          const text = document.querySelector('.plist')?.textContent ?? '';
          return !!(d && !d.open) && text.toLowerCase().includes(name.toLowerCase());
        },
        { timeout: 15000 },
        invUsername
      );
      assert('MEMBER_LIST_SHOWS_INVITE', true);
    } catch {
      const err = await page.$eval('#dAddMember .err', (el) => el.textContent).catch(() => '');
      assert('MEMBER_LIST_SHOWS_INVITE', false, `err=${err || 'timeout'}`);
    }
  }

  // Room A: icon button opens popup; Add persists the member.
  const roomA = 'Add Popup ' + Date.now().toString(36);
  const createdA = await api('/chat/rooms', { name: roomA, type: 'public' }, owner.token);
  if (createdA.status !== 201 || !createdA.data?.slug) {
    console.log('CREATE_ROOM_A_FAILED', createdA.status, JSON.stringify(createdA.data).slice(0, 400));
    process.exit(2);
  }
  console.log('ROOM_A', createdA.data.slug);
  await loadRoom(createdA.data.slug, roomA);

  const addBtn = await page.$('#panelAddMemberBtn');
  const btnInfo = await page.evaluate(() => {
    const b = document.getElementById('panelAddMemberBtn');
    const input = document.getElementById('panelAddMember');
    const dialog = document.getElementById('dAddMember');
    const visible = (el) => {
      if (!el) return false;
      const r = el.getBoundingClientRect();
      const cs = getComputedStyle(el);
      return r.width > 0 && r.height > 0 && cs.display !== 'none' && cs.visibility !== 'hidden';
    };
    return {
      text: b ? b.textContent.trim() : null,
      hasSvg: !!(b && b.querySelector('svg')),
      dialogOpen: !!(dialog && dialog.open),
      inputVisible: visible(input),
      inputInDialog: !!input && input.closest('#dAddMember') === dialog,
    };
  });
  assert('ADD_BUTTON_ICON_ONLY', !!addBtn && btnInfo.text === '' && btnInfo.hasSvg, JSON.stringify(btnInfo));
  assert(
    'NO_INLINE_FIELD_IN_PANEL',
    !btnInfo.dialogOpen && !btnInfo.inputVisible && btnInfo.inputInDialog,
    JSON.stringify(btnInfo)
  );

  const beforeA = await listMembers(createdA.data.slug, owner.token);
  assert('NOT_YET_MEMBER', !beforeA.usernames.includes(invUsername), beforeA.usernames.join(','));

  await addViaConfirm();

  const afterA = await listMembers(createdA.data.slug, owner.token);
  assert('API_MEMBER_ADDED', afterA.usernames.includes(invUsername), afterA.usernames.join(','));

  // Room B: Cancel must not add; Enter must add.
  const roomB = 'Add Cancel ' + Date.now().toString(36);
  const createdB = await api('/chat/rooms', { name: roomB, type: 'public' }, owner.token);
  if (createdB.status !== 201 || !createdB.data?.slug) {
    console.log('CREATE_ROOM_B_FAILED', createdB.status, JSON.stringify(createdB.data).slice(0, 400));
    process.exit(2);
  }
  console.log('ROOM_B', createdB.data.slug);
  await loadRoom(createdB.data.slug, roomB);

  await openPopup();
  await fillPopup(invUsername);
  await page.click('#panelAddMemberCancel');
  await closePopup();
  const afterCancel = await listMembers(createdB.data.slug, owner.token);
  assert('CANCEL_DOES_NOT_ADD', !afterCancel.usernames.includes(invUsername), afterCancel.usernames.join(','));

  await openPopup();
  await fillPopup(invUsername);
  await page.focus('#panelAddMember');
  await page.keyboard.press('Enter');
  try {
    await page.waitForFunction(
      (name) => {
        const d = document.getElementById('dAddMember');
        const text = document.querySelector('.plist')?.textContent ?? '';
        return !!(d && !d.open) && text.toLowerCase().includes(name.toLowerCase());
      },
      { timeout: 15000 },
      invUsername
    );
    assert('ENTER_ADD_PERSISTS', true);
  } catch {
    assert('ENTER_ADD_PERSISTS', false, 'timeout');
  }

  const afterB = await listMembers(createdB.data.slug, owner.token);
  assert('API_ENTER_ADDED', afterB.usernames.includes(invUsername), afterB.usernames.join(','));

  assert('NO_PAGE_ERRORS', errors.length === 0, errors.slice(0, 2).join(' | '));

  await browser.close();
  console.log('DONE');
})().catch((e) => {
  console.error('E2E_CRASH', e);
  process.exit(1);
});