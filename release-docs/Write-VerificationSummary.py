"""YRT-GPT: compact same-artifact host evidence, without private raw reports.

The spec is a JSON array of {name, path, applicationHashField?}. Every input
must be successful and bind the actual application bytes. Paths stay private;
only the raw report's filename and digest are written to the public summary.
This does not convert component-only tests or host tests into guest evidence.
"""
import argparse
import datetime
import hashlib
import json
from pathlib import Path


def digest(path):
    h = hashlib.sha256()
    with path.open('rb') as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b''):
            h.update(block)
    return h.hexdigest().upper()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--application', required=True)
    parser.add_argument('--components-manifest', required=True)
    parser.add_argument('--spec', required=True)
    parser.add_argument('--output', required=True)
    parser.add_argument('--architecture', choices=('x64',), default='x64')
    parser.add_argument('--network-status', choices=('NotPerformed', 'DeferredByUserNetworkCheck', 'Running', 'AllResultsNotVerified', 'PassedForListedHostScope'), default='NotPerformed')
    parser.add_argument('--network-performed', action='store_true', help='Records that source testing actually ran; does not claim success or add passed checks.')
    parser.add_argument("--release-history", type=Path)
    args = parser.parse_args()
    application = Path(args.application).resolve(strict=True)
    components = Path(args.components_manifest).resolve(strict=True)
    spec = json.loads(Path(args.spec).read_text(encoding='utf-8-sig'))
    if not isinstance(spec, list) or not spec:
        raise ValueError('A nonempty array of actual same-application reports is required.')
    app_hash = digest(application)
    component_hash = digest(components)
    checks = []
    reports = []
    names = set()
    for item in spec:
        name = item['name']
        if not isinstance(name, str) or not name.strip() or name in names:
            raise ValueError('Report names must be nonempty and unique.')
        names.add(name)
        path = Path(item['path']).resolve(strict=True)
        report = json.loads(path.read_text(encoding='utf-8-sig'))
        if report.get('passed') is not True:
            raise ValueError('Actual report did not pass: ' + path.name)
        if report.get('storeCompiledIntoHarness') is True or report.get('productionSourceCompiledIntoHarness') is True:
            raise ValueError('Source-compiled fixtures cannot count as final-app execution: ' + path.name)
        if report.get('applicationVersion') and report['applicationVersion'] not in ('1.4.0', '1.4.0.0'):
            raise ValueError('Report identifies a different application version: ' + path.name)
        if report.get('componentManifestSha256') and str(report['componentManifestSha256']).upper() != component_hash:
            raise ValueError('Report binds a different component bundle: ' + path.name)
        hash_field = item.get('applicationHashField', 'applicationSha256')
        if str(report.get(hash_field, '')).upper() != app_hash:
            raise ValueError('Report does not bind the exact application: ' + path.name)
        execution_scope = report.get('executionScope', item.get('executionScope'))
        if execution_scope not in ('ActualWindowsHost', 'WindowsHostOffscreen'):
            raise ValueError('Host summary only accepts actual host reports: ' + path.name)
        if item.get('executionScope') is not None and report.get('executionScope') is None:
            if report.get('unchanged') is not True or report.get('fixtureOnly') is not True:
                raise ValueError('Host scope override needs an unchanged fixture-bound run: ' + path.name)
        checks_field = item.get('checksField', 'checks')
        if checks_field not in ('checks', 'stages'):
            raise ValueError('Only executed checks or stages can be summarized.')
        subchecks = report.get(checks_field, [])
        if not isinstance(subchecks, list) or not subchecks:
            raise ValueError('A nonempty list of executed checks is required: ' + path.name)
        # Some production probes append labels only after an assertion succeeds.
        # Their top-level passed flag and exact app hash have already been checked.
        if any(not ((isinstance(c, str) and bool(c.strip())) or
                    (isinstance(c, dict) and (c.get('passed') is True or c.get('skipped')))) for c in subchecks):
            raise ValueError('At least one executed check failed: ' + path.name)
        executed = [c for c in subchecks if not isinstance(c, dict) or not c.get('skipped')]
        if not executed:
            raise ValueError('An entirely skipped suite cannot count as execution: ' + path.name)
        if checks_field == 'stages':
            if any(not isinstance(c, dict) or str(c.get('applicationSha256', '')).upper() != app_hash or c.get('failedChecks') != 0
                   or not isinstance(c.get('checks'), int) or c['checks'] <= 0 for c in subchecks):
                raise ValueError('A stage is failed, empty or not bound to this application: ' + path.name)
            count = sum(c['checks'] for c in subchecks)
        else:
            count = len(executed)
        report_hash = digest(path)
        checks.append({'name': name, 'passed': True,
                       'evidence': path.name + ' / SHA-256 ' + report_hash})
        reports.append({'name': name, 'suite': item.get('suite'), 'report': path.name, 'reportSha256': report_hash,
                        'applicationHashField': hash_field, 'checksField': checks_field, 'checksPassed': count,
                        'skippedChecksNotCounted': len(subchecks) - len(executed),
                        'networkAcceptance': item.get('networkAcceptance') is True, 'executionScope': execution_scope,
                        'checkRepresentation': 'AssertionLabels' if all(isinstance(c, str) for c in subchecks) else 'ExplicitPassedRecords'})
    network_evidence_passed = any(r['networkAcceptance'] for r in reports)
    network_performed = args.network_performed or network_evidence_passed
    network_complete = args.network_status == 'PassedForListedHostScope'
    if network_complete and not network_evidence_passed:
        raise ValueError('A passed network status requires at least one explicitly marked, successful same-app network report.')
    history = json.loads(args.release_history.read_text(encoding="utf-8-sig")) if args.release_history else {}
    current = next((row for row in history.get("entries", []) if row["version"] == "1.4.0"), {})
    result = {
        'schemaVersion': 1, 'editor': 'YRT-GPT', 'applicationVersion': '1.4.0',
        'publicationStatus': history.get('publicationStatus', 'unpublished'), 'formalReleaseDate': history.get('releaseDate'),
        'githubReleaseId': current.get('githubReleaseId'), 'publishedAtUtc': current.get('publishedAtUtc'),
        'applicationSha256': app_hash, 'componentManifestSha256': component_hash,
        'targetArchitecture': args.architecture, 'passed': True,
        'verifiedAtUtc': datetime.datetime.now(datetime.timezone.utc).isoformat(),
        'executionScope': 'ActualWindowsHost',
        'scopeDetails': 'Actual listed checks of this exact application on the Windows host. '
                        'Offline provider fixtures do not establish live-site or catalog acceptance. '
                        'Offscreen icon render fixtures are counted separately. '
                        'A selected complete recording does not prove that every source result is a complete original recording.',
        'virtualMachineAcceptancePerformed': False, 'virtualMachineAcceptancePassed': False,
        'networkAcceptanceStatus': args.network_status, 'networkAcceptancePerformed': network_performed,
        'requiredNetworkAcceptanceComplete': network_complete, 'finalAcceptanceComplete': network_complete,
        'checks': checks, 'sameArtifactReports': reports,
        'sameArtifactChecksPassed': sum(r['checksPassed'] for r in reports),
        'rawReportsIncluded': False,
        'componentOnlyChecksAddedToSameArtifactCount': False,
        'privacyNote': 'Raw local test reports remain private. Only report names, counts and '
                       'digests are included here; temporary playback URLs and local paths are omitted.'
    }
    if digest(application) != app_hash or digest(components) != component_hash:
        raise ValueError('Release inputs changed while creating the summary.')
    output = Path(args.output).resolve()
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(result, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    print(json.dumps({'passed': True, 'sameArtifactChecksPassed': result['sameArtifactChecksPassed'],
                      'applicationSha256': app_hash, 'output': output.name}))


if __name__ == '__main__':
    main()
