import { createHash } from 'node:crypto';
import { readFile, writeFile } from 'node:fs/promises';
import { join } from 'node:path';
import { setTimeout as sleep } from 'node:timers/promises';

function check(condition, message) {
  if (!condition) throw new Error(message);
}

async function readJson(path, timeout = 5000) {
  const until = performance.now() + timeout;
  while (true) {
    try {
      return JSON.parse(await readFile(path, 'utf8'));
    } catch (error) {
      if (performance.now() >= until || (error.code !== 'ENOENT' && !(error instanceof SyntaxError))) throw error;
      await sleep(70);
    }
  }
}

function tree(state) {
  return String(state.accessibility?.tree ?? '').split('\n');
}

function named(state, id) {
  return tree(state).find(line => line.trimEnd().endsWith(`ID: ${id}`));
}

function namedValue(state, id) {
  return named(state, id)?.split(' Value: ')[1]?.split(` ID: ${id}`)[0] ?? '';
}

export async function runLocalLayoutDesktop(sky, evidence) {
  const launch = await readJson(join(evidence, 'Launch.json'));
  const initial = await readJson(join(evidence, 'DesktopTarget.json'), 15000);
  const expectedApp = `process:${launch.application}`.toLowerCase();
  const expected = launch.localLayout;
  const report = { passed: false, startedAtUtc: new Date().toISOString(), application: launch.application,
    applicationSha256: launch.applicationSha256, pid: initial.pid, hwnd: initial.hwnd, guards: [], checks: [], screenshots: [] };
  const hash = createHash('sha256').update(await readFile(launch.application)).digest('hex').toUpperCase();
  let window, counter = 0;

  const sameWindow = target => target.id === initial.hwnd && String(target.app).toLowerCase() === expectedApp;
  async function bindWindow() {
    let found;
    for (let retry = 0; retry < 6 && !found; retry++) {
      found = (await sky.list_windows()).find(sameWindow);
      if (!found) await sleep(140);
    }
    window = await sky.get_window({ id: found?.id ?? initial.hwnd, app: found?.app ?? `process:${launch.application}` });
    check(sameWindow(window), 'Computer Use selected a different window');
  }

  async function guard(label, requiresForeground = true) {
    const prefix = join(evidence, 'Checks', String(++counter).padStart(3, '0'));
    await writeFile(`${prefix}.request`, label, { flag: 'wx' });
    const status = await readJson(`${prefix}.json`);
    report.guards.push({ label, ...status });
    check(!status.error, status.error);
    check(status.pid === initial.pid && status.hwnd === initial.hwnd &&
      String(status.bounds) === String(initial.bounds), `Guard found a different window before ${label}`);
    check(!requiresForeground || status.foreground, `The guarded app lost foreground focus before ${label}`);
  }

  async function snapshot(visual = false) {
    try {
      const state = await sky.get_window_state({ window, include_screenshot: visual, include_text: true });
      check(sameWindow(state.window), 'Computer Use captured a different window');
      window = state.window;
      return state;
    } catch {
      await bindWindow();
      await sky.activate_window({ window });
      const state = await sky.get_window_state({ window, include_screenshot: visual, include_text: true });
      check(sameWindow(state.window), 'Computer Use recovery captured a different window');
      window = state.window;
      return state;
    }
  }

  async function ready(predicate, label, tries = 5) {
    for (let turn = 0; turn < tries; turn++) {
      const state = await snapshot();
      if (predicate(state)) return snapshot(true);
      await sleep(140);
    }
    throw new Error(`Computer Use could not verify ${label}`);
  }

  async function click(state, id) {
    const element = named(state, id);
    const index = element?.trimStart().match(/^\d+/)?.[0];
    check(index !== undefined, `Missing control ${id}`);
    await guard(`click ${id}`);
    await sky.click({ window, element_index: Number(index) });
  }

  async function screenshot(label) {
    const state = await snapshot(true);
    const frame = state.screenshots?.[0];
    const match = frame?.url?.match(/^data:image\/(png|jpeg);base64,([A-Za-z0-9+/=]+)$/);
    check(match, `No screenshot captured for ${label}`);
    const file = `${label}.${match[1] === 'jpeg' ? 'jpg' : match[1]}`;
    const bytes = Buffer.from(match[2], 'base64');
    await writeFile(join(evidence, file), bytes, { flag: 'wx' });
    report.screenshots.push({ file, sha256: createHash('sha256').update(bytes).digest('hex').toUpperCase() });
    return state;
  }

  function noDownloadControls(state) {
    const visible = tree(state).join('\n');
    return !named(state, 'SearchKeyword') && !named(state, 'SearchSource') &&
      !named(state, 'DownloadFormatSelector') && !/下载选中/.test(visible);
  }

  try {
    check(expected && hash === launch.applicationSha256, 'Expected an exact local-layout launch and matching hash');
    await bindWindow();
    await guard('before activation', false);
    try {
      await sky.activate_window({ window });
    } catch {
      await bindWindow();
      await sky.activate_window({ window });
    }
    await guard('initial Search');
    let state = await snapshot();
    if (!named(state, 'SearchSource')) await click(state, 'SidebarSearch');
    state = await ready(s => named(s, 'SearchKeyword') && !named(s, 'SearchPlayResults'), 'Search without the standalone Play button');
    const source = namedValue(state, 'SearchSource');
    await click(state, 'SearchKeyword');
    await guard('type test query');
    await sky.type_text({ window, text: 'Local-Layout-Review-QA' });
    state = await ready(s => namedValue(s, 'SearchKeyword') === 'Local-Layout-Review-QA', 'typed pending query');
    await click(state, 'SidebarLocal');
    state = await ready(s => named(s, 'LocalPlayAll') && named(s, 'LocalAdd') && named(s, 'LocalMore') &&
      tree(s).join('\n').includes(expected.album), 'local actions and a real album tag');
    check(noDownloadControls(state), 'Local unexpectedly shows Search or download toolbar controls');
    check(named(state, 'LocalSongsTab').includes(String(expected.local)) &&
      named(state, 'DownloadedTab').includes(String(expected.downloaded)) &&
      named(state, 'DownloadedVideosTab')?.includes('0') &&
      named(state, 'DownloadingTab').includes(String(expected.active)), 'Local tab counts do not match the fixture');
    report.checks.push('Local opens with four tab counts, actions and a real album tag');
    state = await screenshot('01-本地歌曲');

    await click(state, 'DownloadedTab');
    state = await ready(s => tree(s).join('\n').includes(expected.downloadedTitle) &&
      !tree(s).join('\n').includes('本地测试音轨 09'), 'two downloaded rows instead of the local list');
    check(noDownloadControls(state) && tree(state).join('\n').includes(expected.source),
      'Downloaded shows unwanted toolbar controls or does not show the fixture source');
    report.checks.push('Downloaded list shows the isolated saved fixture');
    state = await screenshot('02-下载歌曲');

    await click(state, 'DownloadingTab');
    state = await ready(s => !tree(s).join('\n').includes(expected.downloadedTitle) &&
      Boolean(named(s, 'DownloadingTab')), 'empty active downloads');
    check(noDownloadControls(state), 'Active downloads unexpectedly show Search or download toolbar controls');
    report.checks.push('Active downloads opens empty without download controls');
    state = await screenshot('03-正在下载');

    await click(state, 'SidebarPlaylist');
    state = await ready(s => named(s, 'PlaylistPicker') && launch.playlist.titles.every(title =>
      tree(s).join('\n').includes(title)), 'the populated playlist');
    check(noDownloadControls(state), 'Playlist unexpectedly shows Search or download toolbar controls');
    report.checks.push('Playlist opens with both fixture tracks and no Search or download toolbar');
    state = await screenshot('04-歌单');

    await click(state, 'SidebarSettings');
    state = await ready(s => named(s, 'SettingsTabGeneral') && !named(s, 'SearchResults'), 'Settings General and hidden grid');
    check(noDownloadControls(state), 'Settings unexpectedly shows Search or download toolbar controls');
    report.checks.push('Settings opens with General controls and no list or download toolbar');
    state = await screenshot('05-设置');

    await click(state, 'SidebarSearch');
    state = await ready(s => named(s, 'SearchKeyword') && !named(s, 'SearchPlayResults'), 'Search after return');
    check(!named(state, 'LocalSongsTab') && namedValue(state, 'SearchKeyword') === 'Local-Layout-Review-QA' &&
      namedValue(state, 'SearchSource') === source, 'Search did not restore pending query and original source');
    report.checks.push('Search restores its Play control and original inputs, with no local tabs');
    await screenshot('06-返回搜索');
    report.passed = true;
  } catch (error) {
    report.error = String(error);
  } finally {
    await writeFile(join(evidence, 'DesktopDone'), '', { flag: 'wx' });
    report.cleanup = await readJson(join(evidence, 'DesktopCleanup.json'), 12000).catch(error => ({ error: String(error) }));
    report.passed &&= report.cleanup.closedNormally === true && report.cleanup.applicationSha256After === hash;
    await writeFile(join(evidence, 'LocalLayoutDesktop.json'), JSON.stringify(report, null, 2) + '\n', { flag: 'wx' });
  }
  return report;
}
