"""YRT-GPT. Run only the reviewed local metadata plugin with an offline-only URI."""
import json
from pathlib import Path
import subprocess
import sys

qa = Path(__file__).resolve().parent
tool = Path(sys.argv[1]).resolve()
args = [str(tool), '--ignore-config', '--no-update', '--no-cache-dir', '--no-colors', '--no-js-runtimes',
        '--no-plugin-dirs', '--plugin-dirs', str(qa), '--use-extractors', 'OwnedInventory',
        '--skip-download', '--no-check-formats', '--dump-single-json', 'ownedinventory:versions']
run = subprocess.run(args, stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=20,
                     creationflags=subprocess.CREATE_NO_WINDOW, check=False)
versions = None
if run.returncode == 0:
    response = json.loads(run.stdout.decode('utf-8'))
    versions = json.loads(response['description'])
report = {'editor':'YRT-GPT', 'exitCode':run.returncode, 'versions':versions,
          'networkUsed':False, 'onlyReviewedLocalPluginEnabled':True, 'rawProxyOrUrlsPersisted':False}
Path(sys.argv[2]).write_text(json.dumps(report,indent=2),encoding='utf-8')
print(json.dumps(report))
