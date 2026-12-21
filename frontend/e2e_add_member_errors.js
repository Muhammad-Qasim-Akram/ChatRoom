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
  const body = { username, email, password, password2: password };
  let r = await api('/auth/register', body);
  if (r.status === 429) {
    const wait = r.data?.retry_after_seconds ?? 60;
    console.log('REGISTER_429_WAIT', wait);
    await new Promise((res) => setTimeout(res, (wait + 2) * 1000));
    r = await api('/auth/register', body);
  }
  if (r.status !== 201) throw new Error(`register ${r.status}: ${JSON.stringify(r.data).slice(0, 200)}`);
  const l = await api('/auth/login', { username, password });
  if (l.status !== 200) throw new Error(`login ${l.status}: ${JSON.stringify(l.data).slice(0, 200)}`);
  const profile = await (await fetch(API + '/auth/profile', { headers: { Authorization: `Bearer ${l.data.access}` } })).json();
  return { username, token: l.data.access, refresh: l.data.refresh, user: profile };
}

async function listMembers(slug, token) {
  const r = await api(`/chat/rooms/${encodeURIComponent(slug)}/members?limit=100`, undefined, token);
  const items = r.data?.items ?? r.data?.members ?? [];
  return { status: r.status, usernames: items.map((m) => m.username) };
}

async function addMembersApi(slug, names, token) {
  return api(`/chat/rooms/${encodeURIComponent(slug)}/members`, { members: names }, token);
}

async function createRoom(name, token) {
  const r = await api('/chat/rooms', { name, type: 'public' }, token);
  if (r.status !== 201 || !r.data?.slug) throw new Error(`create room ${r.status}: ${JSON.stringify(r.data).slice(0, 200)}`);
  return r.data.slug;
}

const BROWSER_PREDICATE = () => !document.querySelector('.rv');

(async () => {
  fs.mkdirSync(OUT, { recursive: true });
  const stamp = Date.now().toString(36);
  const ghost = `no_such_${stamp}_${Math.random().toString(36).slice(2, 6)}`;

  let owner;
  try {
    owner = await loginKnown('probe_mxvmuvx1', 'Passw0rd!23');
    console.log('OWNER(probe)');
  } catch (e) {
    console.log('probe login unavailable, registering fresh owner:', e.message);
    owner = await registerAndLogin('own_');
  }

  const second = await registerAndLogin('sec_');
  console.log('SECOND', second.username);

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

  let intercepted = null;
  await page.setRequestInterception(true);
  page.on('request', (req) => {
    if (intercepted && req.method() === 'POST' && req.url().includes(`/chat/rooms/${intercepted.slug}/members`)) {
      req.respond({
        status: intercepted.status,
        contentType: 'application/json',
        headers: { 'Access-Control-Allow-Origin': '*' },
        body: JSON.stringify(intercepted.body),
      });
      return;
    }
    req.continue();
  });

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
      (name) => document.querySelector('#rn')?.textContent === name,
      { timeout: 15000 },
      roomName
    );
    await page.waitForFunction(() => !!document.getElementById('panelAddMemberBtn'), { timeout: 10000 });
  }

  async function openAndSubmit(value) {
    await page.click('#panelAddMemberBtn');
    await page.waitForFunction(
      () => document.querySelector('#dAddMember')?.closest('.rs-scrim')?.getAttribute('data-state') === 'open',
      { timeout: 5000 }
    );
    await page.click('#panelAddMember');
    await page.type('#panelAddMember', value);
    await page.click('#panelAddMemberConfirm');
    await page.waitForFunction(
      () => {
        const scrim = document.querySelector('#dAddMember')?.closest('.rs-scrim');
        if (!scrim || scrim.getAttribute('data-state') !== 'open') return true;
        return !!document.querySelector('#panelAddMemberIssues') || !!document.querySelector('#panelAddMemberError');
      },
      { timeout: 20000 }
    );
  }

  async function readUI() {
    return page.evaluate(() => {
      const scrim = document.querySelector('#dAddMember')?.closest('.rs-scrim');
      const box = document.querySelector('#panelAddMemberIssues');
      return {
        open: !!scrim && scrim.getAttribute('data-state') === 'open',
        input: document.querySelector('#panelAddMember')?.value ?? '',
        confirmDisabled: document.querySelector('#panelAddMemberConfirm')?.disabled ?? false,
        title: box?.querySelector('.am-issues-title')?.textContent?.trim() ?? '',
        issues: [...(box?.querySelectorAll('li') ?? [])].map((li) => li.textContent.replace(/\s+/g, ' ').trim()),
        error: document.querySelector('#panelAddMemberError')?.textContent.replace(/\s+/g, ' ').trim() ?? '',
        state: document.querySelector('.am-state')?.textContent?.trim() ?? '',
      };
    });
  }

  async function expectIssues(s, needle, label) {
    assert(label, s.open && s.issues.some((t) => t.includes(needle)), s.issues.join(' | '));
  }

  try {
    // 1. Nonexistent username: popup stays, input kept, no member added.
    let slug = await createRoom('Add Err Missing ' + stamp, owner.token);
    await loadRoom(slug, 'Add Err Missing ' + stamp);
    await openAndSubmit(ghost);
    let s = await readUI();
    assert('MISSING_POPUP_STAYS', s.open, JSON.stringify(s));
    expectIssues(s, 'No user with that username.', 'MISSING_REASON');
    assert('MISSING_INPUT_KEPT', s.input.includes(ghost), s.input);
    assert('MISSING_NOT_MEMBER', !(await listMembers(slug, owner.token)).usernames.includes(ghost));

    // 2. Privacy: a fresh contact-only user is hidden from group adds.
    slug = await createRoom('Add Err Privacy ' + stamp, owner.token);
    await loadRoom(slug, 'Add Err Privacy ' + stamp);
    await openAndSubmit(second.username);
    s = await readUI();
    assert('PRIVACY_POPUP_STAYS', s.open, JSON.stringify(s));
    expectIssues(s, "doesn't allow being added to groups", 'PRIVACY_REASON');
    assert('PRIVACY_INPUT_KEPT', s.input.includes(second.username), s.input);
    assert('PRIVACY_NOT_MEMBER', !(await listMembers(slug, owner.token)).usernames.includes(second.username));

    // 3. Blocked: blocked users are reported and not added.
    const blocked = await api(`/chat/blocks/${encodeURIComponent(second.username)}`, null, owner.token, 'POST');
    assert('BLOCK_API', blocked.status === 201 || blocked.status === 200, String(blocked.status));
    slug = await createRoom('Add Err Blocked ' + stamp, owner.token);
    await loadRoom(slug, 'Add Err Blocked ' + stamp);
    await openAndSubmit(second.username);
    s = await readUI();
    assert('BLOCKED_POPUP_STAYS', s.open, JSON.stringify(s));
    expectIssues(s, 'blocked', 'BLOCKED_REASON');
    assert('BLOCKED_INPUT_KEPT', s.input.includes(second.username), s.input);
    assert('BLOCKED_NOT_MEMBER', !(await listMembers(slug, owner.token)).usernames.includes(second.username));
    await api(`/chat/blocks/${encodeURIComponent(second.username)}`, null, owner.token, 'DELETE');

    // Make the second user addable for the remaining partial/duplicate cases.
    const settings = await api('/chat/settings', { add_to_groups: 'everyone' }, second.token, 'PUT');
    assert('SECOND_SETTINGS_EVERYONE', settings.status === 200 && settings.data?.add_to_groups === 'everyone', JSON.stringify(settings.data).slice(0, 200));

    // 4. All valid: popup closes and member is added.
    slug = await createRoom('Add Err All ' + stamp, owner.token);
    await loadRoom(slug, 'Add Err All ' + stamp);
    await openAndSubmit(second.username);
    s = await readUI();
    assert('ALL_ADDED_CLOSES', !s.open, JSON.stringify(s));
    assert('ALL_ADDED_MEMBER', (await listMembers(slug, owner.token)).usernames.includes(second.username));

    // 5. Partial: one valid, one nonexistent; popup stays with a clear split.
    slug = await createRoom('Add Err Partial ' + stamp, owner.token);
    await loadRoom(slug, 'Add Err Partial ' + stamp);
    await openAndSubmit(`${second.username}, ${ghost}`);
    s = await readUI();
    assert('PARTIAL_POPUP_STAYS', s.open, JSON.stringify(s));
    assert('PARTIAL_TITLE_ADDED_ONE', s.title === 'Added 1', s.title);
    expectIssues(s, 'No user with that username.', 'PARTIAL_MISSING_REASON');
    assert('PARTIAL_INPUT_CLEARED', s.input === '', JSON.stringify(s.input));
    assert('PARTIAL_ADD_DISABLED', s.confirmDisabled === true, String(s.confirmDisabled));
    const partialMembers = (await listMembers(slug, owner.token)).usernames;
    assert('PARTIAL_VALID_ADDED', partialMembers.includes(second.username), partialMembers.join(','));
    assert('PARTIAL_INVALID_NOT_ADDED', !partialMembers.includes(ghost), partialMembers.join(','));

    // 6. Duplicate in the same request: first adds, duplicate is reported.
    slug = await createRoom('Add Err Duplicate ' + stamp, owner.token);
    await loadRoom(slug, 'Add Err Duplicate ' + stamp);
    await openAndSubmit(`${second.username}, ${second.username}`);
    s = await readUI();
    assert('DUPLICATE_POPUP_STAYS', s.open, JSON.stringify(s));
    assert('DUPLICATE_TITLE_ADDED_ONE', s.title === 'Added 1', s.title);
    expectIssues(s, 'submitted more than once', 'DUPLICATE_REASON');
    assert('DUPLICATE_INPUT_CLEARED', s.input === '', JSON.stringify(s.input));
    const dupMembers = (await listMembers(slug, owner.token)).usernames;
    assert('DUPLICATE_ADDED_ONCE', dupMembers.filter((u) => u === second.username).length === 1, dupMembers.join(','));

    // 7. Already a member: reported, popup stays, nothing duplicated.
    slug = await createRoom('Add Err Already ' + stamp, owner.token);
    const pre = await addMembersApi(slug, [second.username], owner.token);
    assert('ALREADY_PREADD', pre.status === 200 && pre.data?.added?.includes(second.username), JSON.stringify(pre.data).slice(0, 200));
    await loadRoom(slug, 'Add Err Already ' + stamp);
    await openAndSubmit(second.username);
    s = await readUI();
    assert('ALREADY_POPUP_STAYS', s.open, JSON.stringify(s));
    expectIssues(s, 'Already a member of this room.', 'ALREADY_REASON');
    assert('ALREADY_INPUT_KEPT', s.input.includes(second.username), s.input);
    assert('ALREADY_ONE_MEMBER', (await listMembers(slug, owner.token)).usernames.filter((u) => u === second.username).length === 1);

    // 8. Non-owner gets 403 and cannot add.
    slug = await createRoom('Add Err NonOwner ' + stamp, owner.token);
    const denied = await addMembersApi(slug, [second.username], second.token);
    assert('NONOWNER_403', denied.status === 403, JSON.stringify(denied.data).slice(0, 200));
    assert('NONOWNER_NOT_ADDED', !(await listMembers(slug, owner.token)).usernames.includes(second.username));

    // 9. Direct rooms reject adds with 400.
    const direct = await api(
      '/chat/rooms',
      { name: 'Add Err Direct ' + stamp, type: 'public', members: [second.username] },
      owner.token
    );
    assert('DIRECT_CREATED', direct.status === 201 && direct.data?.type === 'direct', JSON.stringify(direct.data).slice(0, 200));
    if (direct.status === 201 && direct.data?.slug) {
      const directAdd = await addMembersApi(direct.data.slug, [second.username], owner.token);
      assert('DIRECT_400', directAdd.status === 400, JSON.stringify(directAdd.data).slice(0, 200));
    }

    // 10. Fatal UI errors stay in the popup with readable messages.
    const fatalCases = [
      { status: 403, body: { error: 'only the creator can add members' }, needle: 'Only the room creator can add members.', label: 'UI_403' },
      { status: 400, body: { error: 'cannot add members to a direct room' }, needle: "You can't add members to a direct message.", label: 'UI_400' },
      { status: 409, body: { error: 'room_full' }, needle: 'The room is full.', label: 'UI_409' },
    ];
    for (const c of fatalCases) {
      const rs = await createRoom(`Add Err Fatal ${c.status} ${stamp}`, owner.token);
      await loadRoom(rs, `Add Err Fatal ${c.status} ${stamp}`);
      intercepted = { slug: rs, status: c.status, body: c.body };
      await openAndSubmit(ghost);
      s = await readUI();
      assert(c.label, s.open && s.error.includes(c.needle), s.error);
      intercepted = null;
    }

    assert('NO_PAGE_ERRORS', errors.length === 0, errors.slice(0, 2).join(' | '));
  } finally {
    await browser.close();
    console.log('DONE');
  }
})().catch((e) => {
  console.error('E2E_CRASH', e);
  process.exit(1);
});