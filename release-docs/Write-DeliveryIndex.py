"""YRT-GPT: write the local x64 delivery index after verified install and uninstall."""
import argparse
from datetime import datetime, timezone
import hashlib
import json
from pathlib import Path


VERSION = '1.4.0'
APP_FOLDER = 'YRTMusic_v' + VERSION + '-x64'
SETUP_NAME = 'YRTMusic-Setup-v' + VERSION + '-x64.exe'
THUMBPRINT = '829F1791163A1EEEF649844EAC79A294CCB7B82A'


def read(path):
    return json.loads(path.read_text(encoding='utf-8-sig'))


def digest(path):
    result = hashlib.sha256()
    with path.open('rb') as source:
        for block in iter(lambda: source.read(1024 * 1024), b''):
            result.update(block)
    return result.hexdigest().upper()


def require(condition, description):
    if not condition:
        raise ValueError(description)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--outputs', type=Path, required=True)
    parser.add_argument('--evidence', type=Path, required=True)
    args = parser.parse_args()
    outputs = args.outputs.resolve(strict=True)
    evidence = args.evidence.resolve(strict=True)
    folder = outputs / APP_FOLDER
    release = outputs / 'Releases' / ('v' + VERSION)
    app = folder / 'YRTMusic.exe'
    setup = release / SETUP_NAME
    app_hash = digest(app)
    setup_hash = digest(setup)
    component_hash = digest(folder / 'Components/Manifest.json')
    info = folder / 'Info/Verification'
    projection = read(info / 'PublicProjection.json')
    review_path = info / 'ReviewApproval.json'
    review = read(review_path)
    require(review.get('applicationVersion') == VERSION and review.get('targetArchitecture') == 'x64'
            and review.get('uiApproved') is True and review.get('featuresApproved') is True
            and review.get('applicationSha256') == app_hash
            and projection.get('userReviewApprovalSha256') == digest(review_path),
            'The user review does not identify these exact application bytes.')
    require(projection.get('passed') is True and projection.get('targetArchitecture') == 'x64'
            and projection.get('exeSha256') == app_hash and projection.get('componentManifestSha256') == component_hash,
            'The folder projection does not match the exact x64 app and components.')

    host = read(info / 'HostSummary.json')
    source_audit_path = evidence / 'Source/SourceAudit.json'
    source_audit = read(source_audit_path)
    require(host.get('passed') is True and host.get('executionScope') == 'ActualWindowsHost'
            and host.get('applicationVersion') == VERSION and host.get('targetArchitecture') == 'x64'
            and host.get('sameArtifactChecksPassed', 0) > 0
            and host.get('applicationSha256') == app_hash and host.get('componentManifestSha256') == component_hash,
            'Missing successful x64 host evidence for the exact application.')
    require(source_audit.get('passed') is True and source_audit.get('architecture') == 'x64'
            and source_audit.get('applicationSha256') == app_hash and source_audit.get('componentManifestSha256') == component_hash
            and source_audit.get('checks') and all(row.get('passed') is True for row in source_audit['checks']),
            'Missing independent x64 source rebuild and audit.')

    history = read(folder / 'Info/VersionHistory.json')
    current, = [row for row in history['entries'] if row['version'] == VERSION]
    build = read(setup.with_suffix('.build.json'))
    require(build.get('passed') is True and build.get('version') == VERSION and build.get('targetArchitecture') == 'x64'
            and build.get('applicationExecutionArchitecture') == 'x64'
            and build.get('publicationStatus') == host.get('publicationStatus') == history['publicationStatus']
            and build.get('formalReleaseDate') == host.get('formalReleaseDate') == history['releaseDate']
            and build.get('githubReleaseId') == host.get('githubReleaseId') == current.get('githubReleaseId')
            and build.get('publishedAtUtc') == host.get('publishedAtUtc') == current.get('publishedAtUtc')
            and build.get('signed') is True and build.get('signedUninstaller') is True
            and build.get('signerThumbprint') == THUMBPRINT and build.get('installerBytes') == setup.stat().st_size
            and build.get('installerSha256') == setup_hash and build.get('applicationSha256') == app_hash
            and build.get('componentManifestSha256') == component_hash,
            'The signed installer build record does not match the reviewed app and exact Setup.')
    acceptance_path = evidence / 'Install/InstallerAcceptance.json'
    acceptance = read(acceptance_path)
    installed = acceptance.get('installed', {})
    required_checks = {
        'Installed app starts and exits normally',
        'Actual deployed uninstaller is signed by YRT-GPT',
        'Own test installation uninstalls successfully',
        'Uninstall removes its own HKCU registration',
    }
    acceptance_checks = acceptance.get('checks', [])
    require(acceptance.get('passed') is True and acceptance.get('targetArchitecture') == 'x64'
            and acceptance.get('setupSha256') == setup_hash and installed.get('exeSha256') == app_hash
            and required_checks.issubset(row['name'] for row in acceptance_checks if row.get('passed') is True)
            and all(row.get('passed') is True for row in acceptance_checks),
            'The exact x64 Setup lacks successful full install, launch and uninstall evidence.')
    for key in ('applicationSignature', 'uninstallerSignature'):
        signature = installed.get(key, {})
        require(signature.get('passed') is True and signature.get('thumbprint') == THUMBPRINT
                and signature.get('cmsSignatureValid') is True and signature.get('peDigestMatches') is True,
                'An installed executable or its uninstaller lacks the expected signature.')

    signed_path = evidence / 'SignedFiles.json'
    signed = read(signed_path)
    expected_signatures = {
        APP_FOLDER + '/YRTMusic.exe': app_hash,
        APP_FOLDER + '/Components/Browser/YrtBrowserHost.exe': digest(folder / 'Components/Browser/YrtBrowserHost.exe'),
        setup.relative_to(outputs).as_posix(): setup_hash,
    }
    signatures = signed.get('checks', [])
    require(signed.get('passed') is True and len(signatures) == len(expected_signatures)
            and {row['file']: row['sha256'] for row in signatures} == expected_signatures
            and all(row.get('passed') is True and row.get('signer') == 'YRT-GPT'
                    and row.get('cmsSignatureValid') is True and row.get('peDigestMatches') is True
                    and row.get('trustedTimestampObtained') is False for row in signatures),
            'Independent signatures do not identify all three exact x64 delivery files.')

    inventory_path = evidence / 'FolderInventory.json'
    inventory = read(inventory_path)
    manifest = read(folder / 'Info/Files.json')['files']
    listed = {entry['path'] for entry in manifest}
    actual = {path.relative_to(folder).as_posix() for path in folder.rglob('*')
              if path.is_file() and path != folder / 'Info/Files.json'}
    require(inventory.get('passed') is True and inventory.get('componentManifestSha256') == component_hash
            and inventory.get('filesChecked') == len(manifest) and len(listed) == len(manifest)
            and actual == listed, 'The full portable folder inventory does not match.')
    for entry in manifest:
        path = (folder / entry['path']).resolve()
        require(path.is_relative_to(folder.resolve()) and path.stat().st_size == entry['length']
                and digest(path) == entry['sha256'], 'A projected file has changed: ' + entry['path'])
    require(digest(setup) == setup_hash, 'Setup changed while being verified.')

    verification = {
        'schemaVersion': 1, 'editor': 'YRT-GPT', 'version': VERSION, 'targetArchitecture': 'x64',
        'publicationStatus': history['publicationStatus'], 'releaseDate': history['releaseDate'],
        'githubReleaseId': current.get('githubReleaseId'), 'publishedAtUtc': current.get('publishedAtUtc'),
        'checkedAtUtc': datetime.now(timezone.utc).isoformat(),
        'folder': APP_FOLDER, 'applicationSha256': app_hash,
        'installer': SETUP_NAME, 'installerSha256': setup_hash, 'installerBytes': setup.stat().st_size,
        'componentManifestSha256': component_hash, 'reviewApprovalSha256': digest(review_path),
        'fileInventoryPassed': True, 'inventoryFilesVerified': len(manifest),
        'sourceAuditSha256': digest(source_audit_path), 'sourceRebuildPassed': True,
        'appHostChecksPassed': host['sameArtifactChecksPassed'], 'sameArtifactReports': host['sameArtifactReports'],
        'networkAcceptanceStatus': host['networkAcceptanceStatus'],
        'networkAcceptancePerformed': host['networkAcceptancePerformed'],
        'requiredNetworkAcceptanceComplete': host['requiredNetworkAcceptanceComplete'],
        'virtualMachineAcceptancePerformed': False, 'installedApplicationExecuted': True,
        'installerHostChecksPassed': len(acceptance_checks),
        'installerAcceptanceReportSha256': digest(acceptance_path), 'hostInstallUninstallPassed': True,
        'signedFilesReportSha256': digest(signed_path), 'ownFileSignaturesVerified': True,
        'preparedArtifactsVerified': True, 'githubPublished': history['publicationStatus'] == 'published',
    }
    verification_path = release / 'Verification.json'
    checksum_path = release / 'SHA256SUMS.txt'
    require(not verification_path.exists() and not checksum_path.exists(),
            'Retain and inspect any existing final index before generating a new one.')
    with verification_path.open('x', encoding='utf-8', newline='\n') as output:
        json.dump(verification, output, ensure_ascii=False, indent=2)
        output.write('\n')
    with checksum_path.open('x', encoding='ascii', newline='\n') as output:
        output.write(setup_hash + '  ' + SETUP_NAME + '\n')
    print(json.dumps({'preparedArtifactsVerified': True, 'installerSha256': setup_hash,
                      'inventoryFilesVerified': len(manifest)}, ensure_ascii=False))


if __name__ == '__main__':
    main()
