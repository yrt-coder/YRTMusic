import { createHash } from 'node:crypto';
import { readFile, writeFile } from 'node:fs/promises';
import { join } from 'node:path';
import { setTimeout as sleep } from 'node:timers/promises';

const steps = [
  ['Playlist', 'WorkspaceHeading', '歌单', '01-Playlist'],
  ['Settings', 'SettingsHeading', '设置', '02-Settings'],
  ['Search', 'WorkspaceHeading', '搜索', '03-Search-Returned'],
];

function check(condition, message) {
  if (!condition) throw new Error(message);
}

function tree(state) {
  return String(state.accessibility?.tree ?? '').split('\n');
}

function control(state, id) {
  return tree(state).find(line => /^\s*\d+\s/.test(line) && line.trimEnd().endsWith(`ID: ${id}`));
}

function value(state, id) {
  return control(state, id)?.split(' Value: ')[1]?.split(` ID: ${id}`)[0] ?? '';
}

function focused(state, id) {
  return String(state.accessibility?.focused_element ?? tree(state).find(line => line.startsWith('The focused UI element')))
    .includes(`ID: ${id}`);
}

async function readJson(path, limit = 3000) {
  const deadline = performance.now() + limit;
  while (true) {
    try {
      return JSON.parse(await readFile(path, 'utf8'));
    } catch (error) {
      if (performance.now() >= deadline || (error.code !== 'ENOENT' && !(error instanceof SyntaxError))) throw error;
      await sleep(60);
    }
  }
}

function identical(first, second) {
  return JSON.stringify(first) === JSON.stringify(second);
}

export async function runNavigationDesktop(sky, evidence) {
  const launch = await readJson(join(evidence, 'Launch.json'));
  const initial = await readJson(join(evidence, 'DesktopTarget.json'), 12000);
  const expectedApp = `process:${launch.application}`.toLowerCase();
  const report = { passed: false, checkedAtUtc: new Date().toISOString(), application: launch.application,
    applicationSha256: launch.applicationSha256, pid: initial.pid, hwnd: initial.hwnd, attempts: [], pages: [], screenshots: [] };
  const hash = createHash('sha256').update(await readFile(launch.application)).digest('hex').toUpperCase();
  let window, counter = 0;

  async function guard(label, needForeground = true) {
    const prefix = join(evidence, 'Checks', String(++counter).padStart(3, '0'));
    await writeFile(`${prefix}.request`, label, { flag: 'wx' });
    const status = await readJson(`${prefix}.json`);
    report.attempts.push({ label, ...status });
    check(!status.error, status.error);
    check(status.pid === initial.pid && status.hwnd === initial.hwnd, `Candidate identity changed before ${label}`);
    check(!needForeground || status.foreground, `Candidate is not the foreground window before ${label}`);
    check(identical(status.bounds, initial.bounds), `Candidate window bounds changed before ${label}`);
  }

  function sameWindow(candidate) {
    return candidate.id === initial.hwnd && String(candidate.app).toLowerCase() === expectedApp;
  }

  async function findWindow() {
    const listed = (await sky.list_windows()).filter(sameWindow);
    check(listed.length === 1, 'Computer Use did not find the exact isolated process window');
    window = await sky.get_window({ id: listed[0].id, app: listed[0].app });
    check(sameWindow(window), 'Computer Use resolved a different window');
  }

  async function snapshot(includeScreenshot = true) {
    const state = await sky.get_window_state({ window, include_screenshot: includeScreenshot, include_text: true });
    check(sameWindow(state.window), 'Computer Use returned a different window');
    window = state.window;
    return state;
  }

  async function ready(predicate, description) {
    for (let retry = 0; retry < 8; retry++) {
      const state = await snapshot();
      if (predicate(state)) return state;
      await sleep(160);
    }
    throw new Error(`Window did not show ${description}`);
  }

  async function click(state, id) {
    await guard(`click ${id}`);
    const index = control(state, id)?.trimStart().match(/^\d+/)?.[0];
    check(index !== undefined, `Window is missing ${id}`);
    await sky.click({ window, element_index: Number(index) });
  }

  async function press(key) {
    await guard(`keyboard ${key}`);
    await sky.press_key({ window, key });
  }

  async function scrollLyrics(state) {
    const frame = state.screenshots?.[0];
    check(frame?.id, 'No fresh screenshot to target the lyric surface');
    await guard('scroll lyric text');
    await sky.scroll({ window, screenshotId: frame.id, x: Math.round(frame.width * 0.71),
      y: Math.round(frame.height * 0.50), scrollX: 0, scrollY: 670 });
  }

  async function saveScreenshot(state, label) {
    const frame = state.screenshots?.[0];
    const match = frame?.url?.match(/^data:image\/(png|jpeg);base64,([A-Za-z0-9+/=]+)$/);
    check(match, `No valid main-window screenshot for ${label}`);
    const extension = match[1] === 'jpeg' ? 'jpg' : match[1];
    const file = `${label}.${extension}`;
    const bytes = Buffer.from(match[2], 'base64');
    await writeFile(join(evidence, file), bytes, { flag: 'wx' });
    const bounds = [frame.originX, frame.originY, frame.width, frame.height];
    report.screenshots.push({ file, bounds, sha256: createHash('sha256').update(bytes).digest('hex').toUpperCase() });
    check(identical(bounds, report.screenshots[0].bounds), `Screenshot bounds changed on ${label}`);
  }

  async function checkLyricsWorkspace() {
    const fixture = launch.lyricsFixture;
    let state = await ready(s => Boolean(control(s, 'SidebarLocal')), 'the initial sidebar');
    const preference = control(state, 'SidebarToggle')?.trim().replace(/^\d+\s+/, '');
    await click(state, 'SidebarLocal');
    state = await ready(s => Boolean(control(s, 'LocalPlayAll')), 'the local Play button');
    check(tree(state).join('\n').includes(fixture.title), 'The isolated local recording is missing');
    await click(state, 'LocalPlayAll');
    state = await ready(s => control(s, 'PlayPausePreview')?.includes('暂停'), 'active playback of the local song');
    await click(state, 'PlayPausePreview');
    state = await ready(s => control(s, 'PlayPausePreview')?.includes('播放'), 'paused playback');
    await click(state, 'OpenLyricsDisplay');
    state = await ready(s => Boolean(control(s, 'LyricsDisplayText')), 'loaded timestamped lyrics');
    const expanded = { title: control(state, 'LyricsDisplayTitle')?.trim(), sidebarHidden: !control(state, 'WorkspaceSidebar'),
      playerVisible: Boolean(control(state, 'PlayPausePreview')), returnVisible: Boolean(control(state, 'CloseLyricsDisplay')) };
    check(expanded.title?.includes(fixture.title) && expanded.sidebarHidden && expanded.playerVisible && expanded.returnVisible,
      'Expanded lyric view has unexpected title, sidebar, player or Return state');
    await saveScreenshot(state, '00-Lyrics-Expanded');
    report.lyrics = { expanded };

    state = await snapshot();
    await scrollLyrics(state);
    state = await ready(s => Boolean(control(s, 'SeekToLyricsCue')), 'a manually browsed lyric timestamp');
    const stamp = control(state, 'SeekToLyricsCue')?.match(/(\d{2}:\d{2})/)?.[0];
    const minutes = Number(stamp?.slice(0, 2)), seconds = Number(stamp?.slice(3, 5));
    const target = minutes * 60 + seconds;
    check(target > 3 && fixture.cues[target], `Unexpected browse time ${stamp}`);
    await saveScreenshot(state, '01-Lyrics-Timestamp');
    report.lyrics.browsed = { stamp, target, line: fixture.cues[target] };
    await click(state, 'SeekToLyricsCue');
    const clock = `${minutes}:${String(seconds).padStart(2, '0')}`;
    state = await ready(s => control(s, 'PreviewTime')?.includes(`) ${clock} ID:`) &&
      !control(s, 'SeekToLyricsCue'), `a completed seek to ${clock}`);
    check(control(state, 'PlayPausePreview')?.includes('播放'), 'Seeking did not preserve the paused state');
    await saveScreenshot(state, '02-Lyrics-After-Seek');
    report.lyrics.seeked = { clock, paused: true };

    state = await snapshot();
    await click(state, 'CloseLyricsDisplay');
    state = await ready(s => Boolean(control(s, 'WorkspaceSidebar')) && !control(s, 'LyricsDisplayPage'), 'the restored library sidebar');
    check(control(state, 'SidebarToggle')?.trim().replace(/^\d+\s+/, '') === preference, 'Sidebar preference changed on return');
    await saveScreenshot(state, '03-Lyrics-Returned');
    report.lyrics.restored = { sidebar: true, preference };
    await guard('returned workspace');
  }

  try {
    check(hash === launch.applicationSha256, 'Candidate hash changed after launch');
    await findWindow();
    await guard('initial window', false);
    if (!report.attempts.at(-1).foreground) {
      try {
        await sky.activate_window({ window });
      } catch (error) {
        await findWindow();
        await sky.activate_window({ window });
      }
    }
    await guard('initial Search');
    if (launch.lyricsFixture) {
      await checkLyricsWorkspace();
      report.passed = true;
      return report;
    }
    let state = await snapshot();
    if (!control(state, 'SearchSource')) await click(state, 'SidebarSearch');
    state = await ready(s => Boolean(control(s, 'SearchKeyword') && control(s, 'SearchSource')), 'the Search editor and source');
    const initialSource = value(state, 'SearchSource');
    check(initialSource, 'The initial search source was unavailable');
    if (initialSource === 'gequhai') {
      await click(state, 'SearchKeyword');
      state = await ready(s => focused(s, 'SearchKeyword'), 'keyboard focus on the Search editor');
      await press('Shift_L+Tab');
      state = await snapshot();
      if (!focused(state, 'SearchSource')) {
        await click(state, 'SearchSource');
        await press('Escape');
      }
      await ready(s => focused(s, 'SearchSource'), 'keyboard focus on the Search source selector');
      await press('Down');
      state = await ready(s => value(s, 'SearchSource') === 'YouTube', 'the selected YouTube source');
    }
    const source = value(state, 'SearchSource');
    check(source === 'YouTube', `Expected YouTube as a no-submit source, found ${source}`);
    await click(state, 'SearchKeyword');
    state = await ready(s => focused(s, 'SearchKeyword'), 'keyboard focus on the Search editor');
    const originalQuery = value(state, 'SearchKeyword');
    if (originalQuery) await press('End');
    const suffix = 'Navigation-QA-Local-1114';
    const query = originalQuery + suffix;
    await guard('type test query');
    await sky.type_text({ window, text: suffix });
    state = await ready(s => value(s, 'SearchKeyword') === query, 'the typed query');
    report.search = { query, originalQuery, originalSource: initialSource, source, submitted: false };
    await saveScreenshot(state, '00-Search-Typed');

    for (const [page, headingId, label, file] of steps) {
      state = await snapshot();
      await click(state, `Sidebar${page}`);
      state = await ready(s => control(s, headingId)?.includes(`) ${label} ID:`), `the ${page} heading`);
      await guard(`${page} result`);
      await saveScreenshot(state, file);
      const heading = control(state, headingId)?.trim();
      const searchVisible = Boolean(control(state, 'SearchKeyword'));
      const sourceVisible = Boolean(control(state, 'SearchSource'));
      const actual = { page, heading, searchVisible, sourceVisible, passed: false };
      report.pages.push(actual);
      try {
        check(searchVisible === (page === 'Search') && sourceVisible === (page === 'Search'), `Unexpected toolbar visibility on ${page}`);
        if (page === 'Playlist') {
          const name = value(state, 'PlaylistPicker');
          const shown = tree(state).join('\n');
          const titles = launch.playlist.titles.filter(title => shown.includes(title));
          Object.assign(actual, { rows: titles.length, name, titles });
          check(titles.length === launch.expectedRows.Playlist, 'Unexpected number of expected playlist tracks shown');
          check(name === launch.playlist.name, `Unexpected playlist name ${name}`);
          check(identical(titles, launch.playlist.titles), 'The expected playlist titles are missing');
        } else if (page === 'Settings') {
          check(control(state, 'SettingsPage') && control(state, 'SettingsTabGeneral'), 'Settings General controls are missing');
          check(!control(state, 'SearchResults'), 'Search or library results are still visible on Settings');
        } else {
          Object.assign(actual, { query: value(state, 'SearchKeyword'), source: value(state, 'SearchSource') });
          check(actual.query === query, 'The typed search text did not survive the round trip');
          check(actual.source === source, 'The selected source did not survive the round trip');
        }
        actual.passed = true;
      } catch (error) {
        actual.error = String(error);
      }
    }
    report.passed = report.pages.length === steps.length && report.pages.every(page => page.passed);
  } catch (error) {
    report.error = String(error);
  } finally {
    await writeFile(join(evidence, 'DesktopDone'), '', { flag: 'wx' });
    report.cleanup = await readJson(join(evidence, 'DesktopCleanup.json'), 12000).catch(error => ({ error: String(error) }));
    report.passed &&= report.cleanup.closedNormally === true && report.cleanup.applicationSha256After === hash;
    await writeFile(join(evidence, 'NavigationDesktop.json'), JSON.stringify(report, null, 2) + '\n', { flag: 'wx' });
  }
  return report;
}
