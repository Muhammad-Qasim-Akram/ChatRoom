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
      const s = document.querySelector('#dAddMember')?.closest('.rs-scrim');
      return s?.getAttribute('data-state') === 'open';
    }, { timeout: 5000 });
  }

  async function closePopup() {
    await page.waitForFunction(() => {
      const s = document.querySelector('#dAddMember')?.closest('.rs-scrim');
      return !!(s && s.getAttribute('data-state') !== 'open');
    }, { timeout: 5000 });
  }

  async function popupInfo() {
    return page.evaluate(() => {
      const card = document.getElementById('dAddMember');
      const scrim = card?.closest('.rs-scrim');
      const input = document.getElementById('panelAddMember');
      const add = document.getElementById('panelAddMemberConfirm');
      const cancel = document.getElementById('panelAddMemberCancel');
      const visible = (el) => {
        if (!el) return false;
        const r = el.getBoundingClientRect();
        const cs = getComputedStyle(el);
        return r.width > 0 && r.height > 0 && cs.display !== 'none' && cs.visibility !== 'hidden';
      };
      const cs = card ? getComputedStyle(card) : null;
      const icon = document.querySelector('#panelAddMemberBtn svg');
      const iconBox = icon?.getBoundingClientRect();
      const btnBox = document.getElementById('panelAddMemberBtn')?.getBoundingClientRect();
      let iconBBox = null;
      if (icon) {
        try {
          const b = icon.getBBox();
          iconBBox = { x: b.x, y: b.y, w: b.width, h: b.height };
        } catch { iconBBox = null; }
      }
      return {
        text: document.getElementById('panelAddMemberBtn')?.textContent.trim() ?? null,
        hasSvg: !!icon,
        open: scrim?.getAttribute('data-state'),
        scrim: !!scrim,
        scrimBox: scrim ? scrim.getBoundingClientRect().toJSON() : null,
        cardClass: card?.className ?? '',
        header: !!card?.querySelector('.am-head'),
        body: !!card?.querySelector('.am-body'),
        foot: !!card?.querySelector('.am-foot'),
        close: !!card?.querySelector('.rs-x'),
        input: visible(input),
        inputInDialog: !!input && !!card && input.closest('#dAddMember') === card,
        inputClass: input?.className ?? null,
        inputBox: input ? input.getBoundingClientRect().toJSON() : null,
        addVisible: visible(add),
        addDisabled: add ? add.disabled : null,
        addClass: add?.className ?? null,
        cancelVisible: visible(cancel),
        cancelClass: cancel?.className ?? null,
        cardBg: cs?.backgroundColor,
        cardRadius: cs?.borderRadius,
        cardShadow: cs?.boxShadow,
        font: cs?.fontFamily,
        inputRadius: input ? getComputedStyle(input).borderRadius : null,
        inputHeight: input ? input.getBoundingClientRect().height : null,
        addRadius: add ? getComputedStyle(add).borderRadius : null,
        addBg: add ? getComputedStyle(add).backgroundColor : null,
        cancelBg: cancel ? getComputedStyle(cancel).backgroundColor : null,
        iconSvg: !!icon,
        iconViewBox: icon?.getAttribute('viewBox'),
        iconCircle: !!icon?.querySelector('circle'),
        iconLines: icon ? icon.querySelectorAll('line').length : 0,
        iconStroke: icon ? getComputedStyle(icon).stroke : null,
        iconStrokeWidth: icon ? getComputedStyle(icon).strokeWidth : null,
        iconBox: iconBox ? { w: iconBox.width, h: iconBox.height } : null,
        btnBox: btnBox ? { w: btnBox.width, h: btnBox.height } : null,
        iconClipped: !!(iconBox && btnBox && (iconBox.left < btnBox.left - 0.5 || iconBox.top < btnBox.top - 0.5 || iconBox.right > btnBox.right + 0.5 || iconBox.bottom > btnBox.bottom + 0.5)),
        iconBBox,
        focused: document.activeElement === input,
      };
    });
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
    const info = await popupInfo();
    assert('POPUP_OPENS_WITH_FIELD', info.input, JSON.stringify({ open: info.open, input: info.input }));
    assert('POPUP_DESIGN', info.open === 'open' && info.scrim && info.header && info.body && info.foot && info.close, JSON.stringify({
      open: info.open, scrim: info.scrim, header: info.header, body: info.body, foot: info.foot, close: info.close,
    }));
    assert('POPUP_DARK_CARD', !!info.cardBg && info.cardBg !== 'rgba(0, 0, 0, 0)' && parseFloat(info.cardRadius) > 20 && info.cardShadow !== 'none', JSON.stringify({
      bg: info.cardBg, radius: info.cardRadius, shadow: info.cardShadow, font: info.font,
    }));
    assert('POPUP_INPUT_STYLED', info.inputClass === 'am-in' && parseFloat(info.inputRadius) >= 14 && info.inputHeight >= 44, JSON.stringify({
      cls: info.inputClass, radius: info.inputRadius, height: info.inputHeight,
    }));
    assert('POPUP_BUTTONS_STYLED', info.cancelClass.includes('rs-pill') && info.addClass.includes('rs-pill') && parseFloat(info.addRadius) >= 999 && info.addBg !== 'rgba(0, 0, 0, 0)' && info.cancelBg !== 'rgba(0, 0, 0, 0)', JSON.stringify({
      add: info.addClass, cancel: info.cancelClass, addRadius: info.addRadius, addBg: info.addBg, cancelBg: info.cancelBg,
    }));
    assert('POPUP_FOCUSES_INPUT', info.focused === true, JSON.stringify({ focused: info.focused }));
    assert('POPUP_ADD_DISABLED_EMPTY', info.addDisabled === true, JSON.stringify({ disabled: info.addDisabled }));
    assert('POPUP_NOT_PLAIN_HTML', info.header && info.body && info.foot && info.cardBg !== info.addBg, JSON.stringify({
      header: info.header, body: info.body, foot: info.foot, cardBg: info.cardBg, addBg: info.addBg,
    }));

    await fillPopup(invUsername);
    const filled = await popupInfo();
    assert('POPUP_ADD_ENABLED_FILLED', filled.addDisabled === false && filled.input, JSON.stringify({ disabled: filled.addDisabled }));
    await page.click('#panelAddMemberConfirm');
    try {
      await page.waitForFunction(
        (name) => {
          const s = document.querySelector('#dAddMember')?.closest('.rs-scrim');
          const text = document.querySelector('.plist')?.textContent ?? '';
          return !!(s && s.getAttribute('data-state') !== 'open') && text.toLowerCase().includes(name.toLowerCase());
        },
        { timeout: 15000 },
        invUsername
      );
      assert('MEMBER_LIST_SHOWS_INVITE', true);
    } catch {
      const err = await page.$eval('#panelAddMemberError', (el) => el.textContent).catch(() => '');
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
  const btnInfo = await popupInfo();
  assert('ADD_BUTTON_ICON_ONLY', !!addBtn && btnInfo.text === '' && btnInfo.hasSvg, JSON.stringify(btnInfo));
  assert(
    'NO_INLINE_FIELD_IN_PANEL',
    btnInfo.open !== 'open' && !btnInfo.input && btnInfo.inputInDialog,
    JSON.stringify(btnInfo)
  );
  assert(
    'ADD_ICON_USABLE',
    !!btnInfo.iconSvg &&
      btnInfo.iconViewBox === '0 0 24 24' &&
      btnInfo.iconCircle &&
      btnInfo.iconLines >= 2 &&
      !!btnInfo.iconBBox &&
      btnInfo.iconBBox.x >= -0.5 && btnInfo.iconBBox.y >= -0.5 &&
      btnInfo.iconBBox.x + btnInfo.iconBBox.w <= 24.5 && btnInfo.iconBBox.y + btnInfo.iconBBox.h <= 24.5 &&
      !!btnInfo.iconBox && btnInfo.iconBox.w >= 16 && btnInfo.iconBox.h >= 16 &&
      !btnInfo.iconClipped &&
      btnInfo.iconStroke !== 'none' && parseFloat(btnInfo.iconStrokeWidth) > 0,
    JSON.stringify({ viewBox: btnInfo.iconViewBox, circle: btnInfo.iconCircle, lines: btnInfo.iconLines, bbox: btnInfo.iconBBox, box: btnInfo.iconBox, clipped: btnInfo.iconClipped, stroke: btnInfo.iconStroke, sw: btnInfo.iconStrokeWidth })
  );
  assert('ADD_BUTTON_ACCENT', btnInfo.iconStroke !== 'none', String(btnInfo.iconStroke));

  const footOrder = await page.evaluate(() => {
    const foot = [...document.querySelectorAll('.foot')].find((f) => (f.textContent || '').includes('Leave'));
    return foot ? [...foot.children].map((el) => el.getAttribute('aria-label') || (el.textContent || '').trim()) : [];
  });
  assert('FOOTER_ADD_BETWEEN', footOrder[0] === 'Leave' && footOrder[1] === 'Add members' && footOrder[2] === 'Delete', footOrder.join('>'));

  await page.hover('#panelAddMemberBtn');
  await new Promise((r) => setTimeout(r, 350));
  const hoverBg = await page.$eval('#panelAddMemberBtn', (el) => getComputedStyle(el).backgroundColor);
  assert('ADD_MEMBERS_HOVER_RED', hoverBg === 'rgb(196, 69, 47)', hoverBg);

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
  await page.keyboard.press('Escape');
  await closePopup();
  const afterEscape = await listMembers(createdB.data.slug, owner.token);
  assert('ESCAPE_DOES_NOT_ADD', !afterEscape.usernames.includes(invUsername), afterEscape.usernames.join(','));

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
        const s = document.querySelector('#dAddMember')?.closest('.rs-scrim');
        const text = document.querySelector('.plist')?.textContent ?? '';
        return !!(s && s.getAttribute('data-state') !== 'open') && text.toLowerCase().includes(name.toLowerCase());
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