"""YRT-GPT. Inventory an already reviewed complete component staging directory."""
from pathlib import Path
import argparse, hashlib, json

parser = argparse.ArgumentParser()
parser.add_argument('--components', required=True)
args = parser.parse_args()
root = Path(args.components).resolve()

def digest(path):
    h = hashlib.sha256()
    with path.open('rb') as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b''): h.update(block)
    return h.hexdigest().upper()

def read(path): return json.loads(path.read_text(encoding='utf-8-sig'))

assert root.is_dir() and (root/'Browser/Component.json').is_file() and (root/'YouTube/component-manifest.json').is_file()
access = read(root/'YouTube/source/source-access-inventory.json')
assert access['verifiedSourceLocationsComplete'] and not access['outstanding']
browser_core = read(root/'Browser/Component.json')
youtube_core = read(root/'YouTube/component-manifest.json')
tools = {entry['name']: entry for entry in youtube_core['files']}
js_name = youtube_core.get('javaScriptRuntime', {}).get('executable', 'deno.exe')
assert js_name in ('deno.exe', 'node.exe')
js_label = 'Deno' if js_name == 'deno.exe' else 'Node.js'
youtube_version = f"yt-dlp {tools['yt-dlp.exe']['version']} / {js_label} {tools[js_name]['version']} / FFmpeg {tools['ffmpeg.exe']['version']}"
browser = {
    'id': 'Browser', 'version': f"{browser_core['runtimeVersion']} / SDK {browser_core['sdkVersion']}",
    'manifestPath': 'Browser/Component.json', 'manifestSha256': digest(root/'Browser/Component.json'),
    'licensePaths': [path.relative_to(root).as_posix() for path in sorted((root/'Browser/Licenses').iterdir()) if path.is_file()],
    'sourceMaterialPaths': ['Browser/SourceRefs.json'],
    'installerTermsPath': 'Browser/Licenses/Runtime-EULA.txt'
}
youtube = {
    'id': 'YouTube', 'version': youtube_version,
    'manifestPath': 'YouTube/component-manifest.json', 'manifestSha256': digest(root/'YouTube/component-manifest.json'),
    'licensePaths': [path.relative_to(root).as_posix() for path in sorted((root/'YouTube/licenses').iterdir()) if path.is_file()],
    'sourceMaterialPaths': [path.relative_to(root).as_posix() for path in sorted((root/'YouTube/source').iterdir()) if path.is_file()],
    'sourceAccessMode': 'network-source', 'sourceMaterialsComplete': False,
    'verifiedSourceLocationsComplete': True, 'sourceAccessInventory': 'YouTube/source/source-access-inventory.json'
}
assert all((root/path).is_file() for item in [browser,youtube] for key in ['licensePaths','sourceMaterialPaths'] for path in item[key])
files = []
for path in sorted(root.rglob('*')):
    if path.is_symlink(): raise ValueError('Linked component entry: '+str(path.relative_to(root)))
    if not path.is_file() or path == root/'Manifest.json': continue
    relative = path.relative_to(root).as_posix()
    if any(part.lower() in ['.cache','data','chrome-profile','qa','downloads'] for part in path.relative_to(root).parts): raise ValueError('Runtime/private component entry: '+relative)
    files.append({'path':relative,'length':path.stat().st_size,'sha256':digest(path)})
manifest = {'schemaVersion':1,'editor':'YRT-GPT','components':[browser,youtube],'files':files,
    'note':'Original third-party payload bytes are inventoried. Only the original YRT browser helper is locally signed by YRT-GPT. Network-source directions do not claim all archives are bundled.'}
(root/'Manifest.json').write_text(json.dumps(manifest,ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
print(json.dumps({'passed':True,'files':len(files),'bytes':sum(item['length'] for item in files),'manifestSha256':digest(root/'Manifest.json')}))
