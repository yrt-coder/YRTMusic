"""YRT-GPT: audit actual delivered source and rebuild without running the rebuilt app."""
import argparse
from datetime import datetime, timedelta, timezone
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess


def sha(path):
    h = hashlib.sha256()
    with path.open('rb') as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b''):
            h.update(block)
    return h.hexdigest().upper()


def read(path):
    return json.loads(path.read_text(encoding='utf-8-sig'))


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('--folder', type=Path, required=True)
    p.add_argument('--source', type=Path, required=True)
    p.add_argument('--architecture', choices=['x64'], required=True)
    p.add_argument('--evidence', type=Path, required=True)
    args = p.parse_args()
    folder, source, evidence = [p.resolve() for p in [args.folder, args.source, args.evidence]]
    evidence.mkdir(parents=True, exist_ok=False)
    code = folder / 'Info/Source'
    checks, compared, error = [], 0, None

    def check(name, passed, detail=None):
        checks.append(dict(name=name, passed=bool(passed), detail=detail))
        if not passed:
            raise RuntimeError(name)

    try:
        check('Clean English top-level entries retained', {p.name for p in folder.iterdir()} == {'Components', 'Info', 'README.txt', 'YRTMusic.exe', 'YRTMusic.exe.config'})
        inputs = {p.relative_to(source).as_posix(): p for area in ['src', 'assets'] for p in (source / area).rglob('*') if p.is_file()}
        inputs['build.ps1'] = source / 'build.ps1'
        for relative, item in inputs.items():
            supplied = code / relative
            check('Original production/build input matches: ' + relative, supplied.is_file() and sha(item) == sha(supplied))
            compared += 1
        mapping = read(code / 'SourceMap.json')
        check('Source map identifies exact current application', mapping['applicationSha256'] == sha(folder / 'YRTMusic.exe') and mapping['applicationVersion'] == '1.4.0')
        mapped_inputs = {row['path']: row for row in mapping['currentProductionInputs']}
        check('Production input inventory is complete without fixed file counts', set(mapped_inputs) == set(inputs) and len(mapped_inputs) == mapping['currentProductionInputCount'])
        for relative, row in mapped_inputs.items():
            supplied = code / relative
            check('Production source map length and hash match: ' + relative, supplied.stat().st_size == row['length'] and sha(supplied) == row['sha256'])
        mapped = {row['path']: row for row in mapping['files']}
        actual = {p.relative_to(code).as_posix() for p in code.rglob('*') if p.is_file() and p.name != 'SourceMap.json'}
        check('Full source inventory includes every provided source file once', len(mapped) == len(mapping['files']) and set(mapped) == actual)
        for relative, row in mapped.items():
            supplied = (code / relative).resolve()
            check('Source inventory byte integrity: ' + relative, supplied.is_relative_to(code) and supplied.stat().st_size == row['length'] and sha(supplied) == row['sha256'])
        for relative in ['src/LibraryStore.cs', 'src/LibraryModels.cs', 'src/AudioConversionService.cs', 'browser-component/host/YrtBrowserHost.cs', 'installer/YRTMusic.iss', 'signing/Sign-Release.ps1']:
            check('Product or dependency source retained: ' + relative, relative in mapped)
        for language in ['en', 'zh-CN', 'zh-TW']:
            path = 'Manual.' + language + '.txt'
            check('Current manual matches release support: ' + language, sha(folder / 'Info' / path) == sha(source / 'release-docs' / path))
        history = read(code / 'assets/ChangeLog.json')
        version = history['currentVersion']
        check('Formal date comes from the same version history in source and delivery',
              version == '1.4.0' and len(history['entries']) == 12 and
              history == read(folder / 'Info/VersionHistory.json'))
        current, = [row for row in history['entries'] if row['version'] == version]
        if history['publicationStatus'] == 'published':
            time = datetime.strptime(current['publishedAtUtc'], '%Y-%m-%dT%H:%M:%SZ').replace(tzinfo=timezone.utc)
            check('GitHub formal date agrees with the current entry and Asia/Shanghai publication day',
                  current['status'] == 'published' and current['githubReleaseId'] > 0 and
                  current['source'] == 'https://github.com/yrt-coder/YRTMusic/releases/tag/v1.4.0' and
                  time <= datetime.now(timezone.utc) and
                  history['releaseDate'] == current['date'] == time.astimezone(timezone(timedelta(hours=8))).date().isoformat())
        else:
            check('Unpublished v1.4.0 has no invented release date',
                  history['publicationStatus'] == 'unpublished' and history['releaseDate'] is None and
                  current['status'] == 'candidate' and current['date'] is None)
        check('Current changes include four entries in each language', all(len(history['entries'][0]['changes'][lang]) == 4 for lang in ('en', 'zh-CN', 'zh-TW')))
        dates = {'1.0': ('2026-10-31', '2026-10-31T05:09:48Z'), '1.1': ('2026-11-04', '2026-11-04T09:15:12Z')}
        check('Historical formal publication dates preserved', all((row['date'], row.get('publishedAtUtc')) == dates[row['version']] and row['status'] == 'published' if row['version'] in dates else row['date'] is None and row['status'] == 'candidate' for row in history['entries'] if row['version'] != version))
        private_names = {str(Path.home()).lower(), str(Path(*source.parts[:2])).lower()}
        private_markers = {p.replace('\\', '/').lower() for p in private_names}
        for path in folder.rglob('*'):
            if not path.is_file() or path.is_relative_to(folder / 'Components'):
                continue
            relative = path.relative_to(folder).as_posix()
            check('No personal runtime or fixture file: ' + relative, path.suffix.lower() not in {'.mp3', '.flac', '.wav', '.m4a', '.aac', '.ogg', '.opus', '.zip', '.pfx', '.p12', '.key', '.part', '.pyc', '.yrtc', '.yrti'} and not any(part.lower() in {'.cache', 'data', 'chrome-profile', 'audio-profile', '__pycache__', 'build-tmp', 'signing-evidence'} for part in path.relative_to(folder).parts))
            if path.suffix.lower() in {'.json', '.txt', '.md', '.cs', '.ps1', '.py', '.iss', '.config', '.manifest', '.svg'}:
                text = path.read_text(encoding='utf-8-sig').replace('\\', '/').lower()
                check('Public source text has no personal machine prefix: ' + relative, not any(m in text for m in private_markers) and not re.search(r's-1-5-21-\d+-\d+-\d+|-----begin (?:rsa )?private key-----', text))
        translations = read(code / 'installer/Languages/Sources.json')
        for row in translations['translationFiles']:
            check('Original installer translation bytes retained: ' + row['file'], sha(code / 'installer/Languages' / row['file']) == row['sha256'])
        check('Original installer translation license retained', (code / 'installer/Languages' / translations['licenseFile']).is_file())
        build = evidence / 'Rebuild'
        command = [str(Path(os.environ['WINDIR']) / 'System32/WindowsPowerShell/v1.0/powershell.exe'), '-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', str(code / 'build.ps1'), '-OutputDirectory', str(build), '-TargetArchitecture', args.architecture, '-BrowserComponentDirectory', str(folder / 'Components/Browser'), '-YouTubeComponentDirectory', str(folder / 'Components/YouTube')]
        result = subprocess.run(command, capture_output=True, text=True, errors='replace', timeout=90, creationflags=subprocess.CREATE_NO_WINDOW)
        (evidence / 'Rebuild.stdout.txt').write_text(result.stdout, encoding='utf-8')
        (evidence / 'Rebuild.stderr.txt').write_text(result.stderr, encoding='utf-8')
        check('Delivered source independently compiles for its selected architecture', result.returncode == 0 and (build / 'YRTMusic.exe').is_file(), result.returncode)
        config = (build / 'YRTMusic.exe.config').read_text(encoding='utf-8-sig')
        check('Independent rebuild retains PerMonitorV2', 'PerMonitorV2' in config)
        check('Application MIT license retained', 'MIT License' in (code / 'LICENSE').read_text(encoding='utf-8-sig'))
    except Exception as exc:
        error = repr(exc)
    record = dict(schemaVersion=1, editor='YRT-GPT', passed=error is None, architecture=args.architecture, applicationSha256=sha(folder / 'YRTMusic.exe'), componentManifestSha256=sha(folder / 'Components/Manifest.json'), checks=checks, error=error, originalAppFilesCompared=compared, scope='Exact current source and full source-map inventory, original component helper source, privacy, formal dates and independent x64 compilation. Runtime evidence is recorded separately.')
    (evidence / 'SourceAudit.json').write_text(json.dumps(record, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    print(json.dumps(dict(passed=record['passed'], checks=len(checks), originalAppFilesCompared=compared, error=error), ensure_ascii=False))
    raise SystemExit(0 if record['passed'] else 1)


if __name__ == '__main__':
    main()
