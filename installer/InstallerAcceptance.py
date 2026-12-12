"""YRT-GPT: real per-user Inno wizard/install/uninstall acceptance on Windows.

Uses only Python's standard library and Win32. It never enables Windows features,
restarts Windows, imports certificates, publishes a release or downloads music.
"""
from pathlib import Path
import argparse, ctypes as c, ctypes.wintypes as w, datetime, hashlib, json, os
import struct, subprocess, time, uuid, winreg, zlib
import traceback
import xml.etree.ElementTree as ET

parser=argparse.ArgumentParser()
parser.add_argument('--setup',required=True);parser.add_argument('--evidence',required=True)
parser.add_argument('--test-root',required=True);parser.add_argument('--ui-only',action='store_true')
parser.add_argument('--cleanup-window',type=int)
parser.add_argument('--expected-version',default='1.4.0')
args=parser.parse_args()
setup=Path(args.setup).resolve(); evidence=Path(args.evidence).resolve(); evidence.mkdir(parents=True,exist_ok=True)
build_record=setup.with_suffix('.build.json')
if not build_record.is_file():raise RuntimeError('The exact Setup build record is required before acceptance.')
expected_build=json.loads(build_record.read_text(encoding='utf-8-sig'))
architecture=expected_build.get('targetArchitecture')
app_ids={'x64':'7AEAB1E2-4740-44EA-9EEC-1186AE7647AF'}
if architecture != 'x64':raise RuntimeError('Installer acceptance requires the x64 target.')
default_folder='yrtmusic'

if not expected_build.get('passed') or expected_build.get('version')!=args.expected_version or hashlib.sha256(setup.read_bytes()).hexdigest().upper()!=expected_build.get('installerSha256','').upper():raise RuntimeError('Setup does not match the successful build record for the expected version.')
test_root=Path(args.test_root).resolve()/uuid.uuid4().hex;test_root.mkdir(parents=True)
u=c.windll.user32;g=c.windll.gdi32;k=c.windll.kernel32
try:u.SetProcessDpiAwarenessContext(c.c_void_p(-4))
except AttributeError:pass
u.SendMessageTimeoutW.restype=c.c_ssize_t
u.SendMessageTimeoutW.argtypes=[w.HWND,w.UINT,w.WPARAM,w.LPARAM,w.UINT,w.UINT,c.POINTER(c.c_size_t)]
u.GetWindowThreadProcessId.argtypes=[w.HWND,c.POINTER(w.DWORD)]
u.ShowWindow.argtypes=[w.HWND,c.c_int];u.IsWindowVisible.argtypes=[w.HWND]
u.IsWindowEnabled.argtypes=[w.HWND];u.GetClassNameW.argtypes=[w.HWND,w.LPWSTR,c.c_int]
u.SetForegroundWindow.argtypes=[w.HWND];u.PrintWindow.argtypes=[w.HWND,w.HDC,w.UINT]
u.PostMessageW.argtypes=[w.HWND,w.UINT,w.WPARAM,w.LPARAM]
u.GetWindowRect.argtypes=[w.HWND,c.POINTER(w.RECT)]
k.CreateToolhelp32Snapshot.restype=w.HANDLE;k.CloseHandle.argtypes=[w.HANDLE]
g.CreateCompatibleDC.restype=w.HDC;g.CreateCompatibleDC.argtypes=[w.HDC]
g.CreateDIBSection.restype=w.HANDLE
g.SelectObject.restype=w.HANDLE;g.SelectObject.argtypes=[w.HDC,w.HANDLE]
g.DeleteObject.argtypes=[w.HANDLE];g.DeleteDC.argtypes=[w.HDC]

class ProcessEntry(c.Structure):
    _fields_=[('size',w.DWORD),('usage',w.DWORD),('pid',w.DWORD),('heap',c.c_size_t),('module',w.DWORD),('threads',w.DWORD),('parent',w.DWORD),('priority',w.LONG),('flags',w.DWORD),('file',w.WCHAR*260)]
class BitmapHeader(c.Structure):
    _fields_=[('size',w.DWORD),('width',w.LONG),('height',w.LONG),('planes',w.WORD),('bits',w.WORD),('compression',w.DWORD),('imageSize',w.DWORD),('xppm',w.LONG),('yppm',w.LONG),('used',w.DWORD),('important',w.DWORD)]

checks=[]; captures=[];current_pids=set();children=set();active=None
report={'schemaVersion':1,'editor':'YRT-GPT','startedAtUtc':datetime.datetime.now(datetime.timezone.utc).isoformat(),'setup':str(setup),'setupSha256':hashlib.sha256(setup.read_bytes()).hexdigest().upper(),'targetArchitecture':architecture,'passed':False,'scope':'Actual Windows host installer acceptance. Not Windows virtual-machine evidence. Default path is inspected in the UI; actual installation uses an isolated workspace custom path.','defaultInstallationOutsidePackagedHostTested':False,'administratorRequested':False,'restartPerformed':False,'musicDownloaded':False,'rootCertificatesImported':False,'githubPublished':False}
report['testProcessElevated']=bool(c.windll.shell32.IsUserAnAdmin())
def check(name,passed,detail=None):
    checks.append({'name':name,'passed':bool(passed),'detail':detail})
    if not passed:raise RuntimeError('Acceptance failed: '+name+'; '+str(detail))
def wait(ready,seconds,label):
    end=time.monotonic()+seconds
    while True:
        value=ready()
        if value:return value
        if time.monotonic()>end:raise TimeoutError(label)
        time.sleep(.06)
def send(hwnd,message,wp=0,lp=0):
    out=c.c_size_t();ok=u.SendMessageTimeoutW(hwnd,message,wp,lp,2,1500,c.byref(out))
    if not ok:raise RuntimeError('Window message timed out: '+str(message))
    return out.value
def text(hwnd):
    size=min(32767,send(hwnd,0x0E));buf=c.create_unicode_buffer(size+1)
    send(hwnd,0x0D,len(buf),c.cast(buf,c.c_void_p).value);return buf.value
def cls(hwnd):
    buf=c.create_unicode_buffer(256);u.GetClassNameW(hwnd,buf,256);return buf.value
def norm(value):return value.replace('&','').replace(' ','').replace('>','').replace('<','').strip().lower()
def all_processes():
    snapshot=k.CreateToolhelp32Snapshot(2,0);entry=ProcessEntry();entry.size=c.sizeof(entry);result={}
    try:
        more=k.Process32FirstW(snapshot,c.byref(entry))
        while more:result[entry.pid]=entry.parent;more=k.Process32NextW(snapshot,c.byref(entry))
    finally:k.CloseHandle(snapshot)
    return result
def update_pids():
    global current_pids
    processes=all_processes();changed=True
    while changed:
        changed=False
        for pid,parent in processes.items():
            if parent in children and pid not in children:children.add(pid);changed=True
    current_pids=set(processes)&children
def windows():
    update_pids();found=[]
    @c.WINFUNCTYPE(w.BOOL,w.HWND,w.LPARAM)
    def callback(hwnd,param):
        pid=w.DWORD();u.GetWindowThreadProcessId(hwnd,c.byref(pid))
        if pid.value in children:found.append(hwnd)
        return True
    u.EnumWindows(callback,0);return found
def find_window(class_name):return next((h for h in windows() if cls(h)==class_name and u.IsWindowVisible(h)),None)
def find_app_window():
    names=('YRT Music v','YRT音乐 v','YRT音樂 v','YRT 音乐下载 v','YRT 音樂下載 v')
    return next((h for h in windows() if u.IsWindowVisible(h) and cls(h).startswith('WindowsForms10.Window') and text(h).startswith(names)),None)
def controls(hwnd):
    found=[]
    @c.WINFUNCTYPE(w.BOOL,w.HWND,w.LPARAM)
    def callback(child,param):
        if u.IsWindowVisible(child):found.append({'handle':child,'class':cls(child),'text':text(child),'enabled':bool(u.IsWindowEnabled(child))})
        return True
    u.EnumChildWindows(hwnd,callback,0);return found
def button(hwnd,words,enabled=True):
    for item in controls(hwnd):
        if item['class'] not in ('TNewButton','Button','TButton','TNewRadioButton','TNewCheckBox'):continue
        if enabled and not item['enabled']:continue
        if any(norm(item['text']).startswith(norm(word)) for word in words):return item['handle']
    raise RuntimeError('Button not found: '+str(words)+'; '+str([(x['class'],x['text'][:80],x['enabled']) for x in controls(hwnd)]))
def click(hwnd,modal=False):
    if modal:
        if not u.PostMessageW(hwnd,0xF5,0,0):raise RuntimeError('Could not queue an installer control click.')
    else:send(hwnd,0xF5)
    time.sleep(.15)
def show(hwnd):u.ShowWindow(hwnd,1);u.ShowWindow(hwnd,9);u.SetForegroundWindow(hwnd);time.sleep(.15)
def chunk(kind,data):return struct.pack('>I',len(data))+kind+data+struct.pack('>I',zlib.crc32(kind+data)&0xffffffff)
def capture(hwnd,name):
    show(hwnd);check('Native installer window is visible: '+name,u.IsWindowVisible(hwnd))
    rectangle=w.RECT();check('Installer window rectangle: '+name,u.GetWindowRect(hwnd,c.byref(rectangle)))
    width=rectangle.right-rectangle.left;height=rectangle.bottom-rectangle.top
    header=BitmapHeader(c.sizeof(BitmapHeader),width,-height,1,32,0,width*height*4,0,0,0,0)
    bits=c.c_void_p();dc=g.CreateCompatibleDC(0)
    g.CreateDIBSection.argtypes=[w.HDC,c.POINTER(BitmapHeader),w.UINT,c.POINTER(c.c_void_p),w.HANDLE,w.DWORD]
    bitmap=g.CreateDIBSection(dc,c.byref(header),0,c.byref(bits),None,0);old=g.SelectObject(dc,bitmap)
    try:
        printed=u.PrintWindow(hwnd,dc,2);raw=c.string_at(bits,width*height*4)
        samples={raw[(y*width+x)*4:(y*width+x)*4+3] for y in range(0,height,max(1,height//80)) for x in range(0,width,max(1,width//80))}
        check('Installer capture has real nonuniform pixels: '+name,printed and len(samples)>=12,{'colors':len(samples),'width':width,'height':height})
        rgb=bytearray(width*height*3);rgb[0::3]=raw[2::4];rgb[1::3]=raw[1::4];rgb[2::3]=raw[0::4]
        filtered=b''.join(b'\0'+rgb[y*width*3:(y+1)*width*3] for y in range(height))
        png=b'\x89PNG\r\n\x1a\n'+chunk(b'IHDR',struct.pack('>IIBBBBB',width,height,8,2,0,0,0))+chunk(b'IDAT',zlib.compress(filtered))+chunk(b'IEND',b'')
        (evidence/name).write_bytes(png);captures.append({'file':name,'colors':len(samples),'nativeVisible':True,'width':width,'height':height})
    finally:g.SelectObject(dc,old);g.DeleteObject(bitmap);g.DeleteDC(dc)
def start(arguments):
    global active,children
    temp=test_root/('Temp-'+uuid.uuid4().hex);temp.mkdir();env=os.environ.copy();env['TEMP']=str(temp);env['TMP']=str(temp)
    active=subprocess.Popen([str(setup)]+arguments,env=env);children={active.pid};return active
def next_page(wizard):click(button(wizard,('Next','下一步')))
def cancel_wizard(wizard):
    click(button(wizard,('Cancel','取消')),modal=True)
    def confirmation():
        for h in windows():
            if h==wizard or not u.IsWindowVisible(h):continue
            try:return button(h,('Yes','是'))
            except RuntimeError:pass
        return None
    click(wait(confirmation,5,'Exit confirmation'),modal=True)
    wait(lambda:not windows(),12,'Installer UI closes')
    if active:active.wait(timeout=5)
def registry_entry(hive=winreg.HKEY_CURRENT_USER):
    path='Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\{'+app_ids[architecture]+'}_is1'
    for view in (winreg.KEY_WOW64_64KEY,winreg.KEY_WOW64_32KEY):
        try:
            with winreg.OpenKey(hive,path,0,winreg.KEY_READ|view) as key:
                result={'scope':'HKCU' if hive==winreg.HKEY_CURRENT_USER else 'HKLM','registryView':view}
                for name in ('InstallLocation','DisplayVersion','UninstallString'):result[name]=winreg.QueryValueEx(key,name)[0]
                return result
        except FileNotFoundError:pass
    return None
def await_exit(process,seconds):process.wait(timeout=seconds);return process.returncode
def signature(path):
    # Python may inherit PS7 module paths; WinPS5.1 requires its own built-ins.
    # Limit this read-only inspection child only; never alter host configuration.
    powershell=Path(os.environ['SystemRoot'])/'System32/WindowsPowerShell/v1.0/powershell.exe'
    environment=os.environ.copy();environment['PSModulePath']=str(powershell.parent/'Modules')
    inspection=subprocess.run([str(powershell),'-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-File',str(Path(__file__).with_name('Inspect-InstalledSignature.ps1')),'-FilePath',str(path)],env=environment,capture_output=True,text=True,encoding='utf-8-sig')
    if inspection.returncode:raise RuntimeError('Installed signature inspection failed: '+inspection.stderr+inspection.stdout)
    return json.loads(inspection.stdout)
def resolved_file(path):
    k.CreateFileW.restype=w.HANDLE;k.CreateFileW.argtypes=[w.LPCWSTR,w.DWORD,w.DWORD,c.c_void_p,w.DWORD,w.DWORD,w.HANDLE]
    k.GetFinalPathNameByHandleW.argtypes=[w.HANDLE,w.LPWSTR,w.DWORD,w.DWORD]
    handle=k.CreateFileW(str(path),0,7,None,3,0x02000000,None)
    if handle==c.c_void_p(-1).value:raise OSError('Could not open the installed path for resolution.')
    buffer=c.create_unicode_buffer(32768)
    try:size=k.GetFinalPathNameByHandleW(handle,buffer,len(buffer),0)
    finally:k.CloseHandle(handle)
    if not size:raise OSError('The installed physical path could not be resolved.')
    return buffer.value

if args.cleanup_window:
    candidates=[]
    @c.WINFUNCTYPE(w.BOOL,w.HWND,w.LPARAM)
    def candidate_callback(hwnd,param):
        if cls(hwnd)=='TWizardForm' and 'YRT Music' in text(hwnd):candidates.append(hwnd)
        return True
    if args.cleanup_window<0:u.EnumWindows(candidate_callback,0)
    else:candidates=[args.cleanup_window]
    verified=[];observed=[]
    k.OpenProcess.restype=w.HANDLE;k.OpenProcess.argtypes=[w.DWORD,w.BOOL,w.DWORD]
    k.QueryFullProcessImageNameW.argtypes=[w.HANDLE,w.DWORD,w.LPWSTR,c.POINTER(w.DWORD)]
    for candidate in candidates:
        pid=w.DWORD();u.GetWindowThreadProcessId(candidate,c.byref(pid));handle=k.OpenProcess(0x1000,False,pid.value)
        path=c.create_unicode_buffer(32768);size=w.DWORD(len(path))
        try:ok=k.QueryFullProcessImageNameW(handle,0,path,c.byref(size))
        finally:k.CloseHandle(handle)
        owned=ok and Path(path.value).resolve().is_relative_to(Path(args.test_root).resolve())
        observed.append({'handle':candidate,'pid':pid.value,'path':path.value,'insideNamedTestTree':owned})
        if cls(candidate)=='TWizardForm' and 'YRT Music' in text(candidate) and owned:verified.append((candidate,pid.value))
    if len(verified)!=1:raise RuntimeError('Refusing to close an unverified or ambiguous test window: '+repr(observed))
    hwnd,pid=verified[0];children={pid}
    cancel_wizard(hwnd);print('Closed the verified installer test window normally.');raise SystemExit(0)

try:
    check('No prior product installation will be overwritten',registry_entry() is None and registry_entry(winreg.HKEY_LOCAL_MACHINE) is None,{'perUser':registry_entry(),'machine':registry_entry(winreg.HKEY_LOCAL_MACHINE)})
    language_results=[]
    for code,label in (('en','English'),('zhcn','简体中文'),('zhtw','繁體中文')):
        start(['/NORESTART','/NOICONS','/TASKS='])
        def language_choices():
            live=find_window('TSelectLanguageForm')
            if not live:return None
            combo=next((x['handle'] for x in controls(live) if x['class'] in ('TNewComboBox','ComboBox')),None)
            return (live,combo) if combo and send(combo,0x146)==3 else None
        chooser,combo=wait(language_choices,15,'Visible language choices are ready')
        show(chooser)
        chooser,combo=wait(language_choices,5,'Language window remains ready after display scaling')
        count=send(combo,0x146);labels=[]
        for index in range(count):
            buf=c.create_unicode_buffer(send(combo,0x149,index)+1);send(combo,0x148,index,c.cast(buf,c.c_void_p).value);labels.append(buf.value)
        check('All three installer languages are available: '+code,count==3 and all(any(label in name for name in labels) for label in ('English','简体中文','繁體中文')),labels)
        selection=next(i for i,name in enumerate(labels) if label in name);send(combo,0x14E,selection)
        capture(chooser,code+'-Language.png');click(button(chooser,('OK','确定','確定')))
        wizard=wait(lambda:find_window('TWizardForm'),15,'Installer wizard');show(wizard)
        capture(wizard,code+'-Welcome.png');next_page(wizard)
        license_controls=controls(wizard)
        check('MIT software license is present: '+code,any('MIT License' in x['text'] for x in license_controls))
        accept=button(wizard,('I accept','我同意此协议','我同意'))
        click(accept);next_page(wizard)
        runtime_terms=next(x['handle'] for x in controls(wizard) if x['class']=='TNewCheckBox' and any(word in x['text'] for word in ('browser runtime','浏览器运行时','瀏覽器執行階段')))
        terms_next=button(wizard,('Next','下一步'),False)
        check('Bundled browser terms are a separate initially unchecked page: '+code,send(runtime_terms,0xF0)==0 and not u.IsWindowEnabled(terms_next))
        check('Original Microsoft runtime terms are displayed: '+code,any('MICROSOFT' in x['text'].upper() and len(x['text'])>1000 for x in controls(wizard)))
        capture(wizard,code+'-BrowserTerms.png');click(runtime_terms)
        check('Explicit browser runtime agreement enables continuation: '+code,send(runtime_terms,0xF0)==1 and u.IsWindowEnabled(terms_next))
        next_page(wizard)
        rights=next(x['handle'] for x in controls(wizard) if x['class']=='TNewCheckBox' and any(word in x['text'] for word in ('music rights','音乐权利','音樂權利')))
        disabled_next=button(wizard,('Next','下一步'),False)
        check('Music rights agreement is initially unchecked: '+code,send(rights,0xF0)==0)
        check('Cannot continue without music rights agreement: '+code,not u.IsWindowEnabled(disabled_next))
        capture(wizard,code+'-Rights.png');click(rights)
        check('Explicit rights agreement enables continuation: '+code,send(rights,0xF0)==1 and u.IsWindowEnabled(disabled_next))
        next_page(wizard)
        edits=[x for x in controls(wizard) if x['class'] in ('TNewEdit','TNewPathEdit','Edit')]
        directory=next(x for x in edits if ':\\' in x['text'])
        default=directory['text'];check('Default destination is the personal Programs folder: '+code,default.lower().endswith('\\programs\\'+default_folder))
        capture(wizard,code+'-Directory.png')
        custom=test_root/('Custom '+code+' Folder');buf=c.create_unicode_buffer(str(custom));send(directory['handle'],0xC,0,c.cast(buf,c.c_void_p).value)
        check('Destination can be customized: '+code,text(directory['handle'])==str(custom))
        language_results.append({'language':code,'chooserLanguages':labels,'defaultDirectory':default,'customDirectory':str(custom),'rightsRequired':True})
        cancel_wizard(wizard)
    report['languages']=language_results
    check('Cancelled wizard tests did not register an installation',registry_entry() is None)
    if not args.ui_only:
        target=test_root/'Installed Program With Spaces';music=test_root/'Music';music.mkdir()
        process=start(['/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/NOICONS','/TASKS=','/LANG=zhcn','/ACCEPTRIGHTS=YES','/ACCEPTCOMPONENTTERMS=YES','/DIR='+str(target),'/LOG='+str(evidence/'Install.log')])
        check('Per-user full-component custom installation completes',await_exit(process,240)==0)
        installed=target/'YRTMusic.exe';check('Installed executable exists',installed.is_file())
        app_signature=signature(installed)
        check('Installed application retains the YRT-GPT signature',app_signature['passed'],app_signature)
        expected=expected_build['applicationSha256']
        check('Installed application bytes match the exact installer payload',app_signature['sha256']==expected)
        configuration=target/'YRTMusic.exe.config'
        dpi=ET.fromstring(configuration.read_text(encoding='utf-8-sig')).find('./System.Windows.Forms.ApplicationConfigurationSection/add[@key="DpiAwareness"]')
        check('Installed required configuration preserves PerMonitorV2',dpi is not None and dpi.attrib.get('value')=='PerMonitorV2')
        component_root=target/'Components';manifest_file=component_root/'Manifest.json'
        check('Installed aggregate matches the exact full-bundle payload',hashlib.sha256(manifest_file.read_bytes()).hexdigest().upper()==expected_build['componentManifestSha256'].upper())
        component_manifest=json.loads(manifest_file.read_text(encoding='utf-8-sig'));component_hashes={}
        for item in component_manifest['files']:
            component_file=(component_root/item['path']).resolve()
            if not component_file.is_relative_to(component_root.resolve()):raise RuntimeError('Installed component inventory escapes its directory.')
            digest=hashlib.sha256(component_file.read_bytes()).hexdigest().upper()
            if component_file.stat().st_size!=item['length'] or digest!=item['sha256'].upper():raise RuntimeError('Installed component differs: '+item['path'])
            component_hashes[item['path']]=digest
        check('All reviewed Browser and YouTube files install byte for byte',bool(component_hashes) and len(component_hashes)==expected_build['componentFileCount'],{'files':len(component_hashes)})
        youtube_manifest=json.loads((component_root/'YouTube/component-manifest.json').read_text(encoding='utf-8-sig'))
        javascript_executable=youtube_manifest.get('javaScriptRuntime',{}).get('executable','deno.exe')
        check('All four tools and the fixed browser host are included',all((component_root/'YouTube'/name).is_file() for name in ('yt-dlp.exe',javascript_executable,'ffmpeg.exe','ffprobe.exe')) and (component_root/'Browser/YrtBrowserHost.exe').is_file())
        record=registry_entry();check('Installation registered in HKCU for the exact test path',record and Path(record['InstallLocation']).resolve()==target.resolve(),record)
        check('Per-user installation creates no machine registration',registry_entry(winreg.HKEY_LOCAL_MACHINE) is None)
        settings=target/'data/settings.json';check('First-run language follows the installer',json.loads(settings.read_text(encoding='utf-8-sig'))['Language']=='zh-CN')
        first_settings=json.loads(settings.read_text(encoding='utf-8-sig'))
        check('First-run settings retain the default tray behavior',first_settings.get('MinimizeOnClose',True) is True)
        first_settings['MinimizeOnClose']=False
        settings.write_text(json.dumps(first_settings,ensure_ascii=False),encoding='utf-8')
        report['installed']={'requestedDirectory':str(target),'resolvedExePath':resolved_file(installed),'exeSha256':hashlib.sha256(installed.read_bytes()).hexdigest().upper(),'registry':record}
        app=subprocess.Popen([str(installed),'--output-dir='+str(music)]);children={app.pid}
        window=wait(find_app_window,20,'Installed actual app window')
        show(window);capture(window,'InstalledApp.png');send(window,0x10)
        check('Installed app starts and exits normally',await_exit(app,20)==0)
        check('Launching the app leaves all vendor component bytes unchanged',all(hashlib.sha256((component_root/name).read_bytes()).hexdigest().upper()==digest for name,digest in component_hashes.items()))
        cache_directory=target/'.cache'
        check('Installed app creates its ordinary cache directory without a new cache key',cache_directory.is_dir() and not (cache_directory/'cache.key').exists())
        cache_sentinel=cache_directory/'KeepCache.txt';cache_sentinel.write_text('YRT-GPT local cache retention fixture',encoding='utf-8')
        cache_files={str(path.relative_to(cache_directory)):hashlib.sha256(path.read_bytes()).hexdigest() for path in cache_directory.rglob('*') if path.is_file()}
        custom_cache=test_root/'Custom Cache Location';custom_cache.mkdir()
        chosen=json.loads(settings.read_text(encoding='utf-8-sig'));chosen['CacheDirectory']=str(custom_cache)
        settings.write_text(json.dumps(chosen,ensure_ascii=False),encoding='utf-8')
        app=subprocess.Popen([str(installed),'--output-dir='+str(music)]);children={app.pid}
        window=wait(find_app_window,20,'Installed app with custom cache')
        show(window);capture(window,'InstalledCustomCache.png');send(window,0x10)
        check('Installed app reopens with a custom external cache location',await_exit(app,20)==0 and (custom_cache/'objects').is_dir() and not (custom_cache/'cache.key').exists())
        custom_sentinel=custom_cache/'KeepExternalCache.txt';custom_sentinel.write_text('YRT-GPT external cache retention fixture',encoding='utf-8')
        custom_cache_files={str(path.relative_to(custom_cache)):hashlib.sha256(path.read_bytes()).hexdigest() for path in custom_cache.rglob('*') if path.is_file()}
        preferences=settings.read_bytes();user_data=target/'data/KeepUserData.txt';user_data.write_text('YRT-GPT user data preservation fixture',encoding='utf-8')
        user_music=music/'KeepUserMusic.txt';user_music.write_text('YRT-GPT user music-folder preservation fixture',encoding='utf-8')
        music_hash=hashlib.sha256(user_music.read_bytes()).hexdigest();data_hash=hashlib.sha256(user_data.read_bytes()).hexdigest()
        recycle_directory=target/'data/RecycleBin'
        check('Installed app initializes its private recycle directory',recycle_directory.is_dir())
        recycle_sentinel=recycle_directory/'KeepRecycledFixture.txt'
        recycle_sentinel.write_text('YRT-GPT disposable recycle retention fixture',encoding='utf-8')
        recycle_hash=hashlib.sha256(recycle_sentinel.read_bytes()).hexdigest()
        library_files={name:hashlib.sha256((target/'data'/name).read_bytes()).hexdigest() for name in ['library.json','library.lock'] if (target/'data'/name).is_file()}
        private_music_state={}
        for name in ('playlists.json','playback-queue.json'):
            state=target/'data'/name
            if not state.exists():
                state.write_text(json.dumps({'fixture':'Preserve personal music data on uninstall'}),encoding='utf-8')
            private_music_state[name]=hashlib.sha256(state.read_bytes()).hexdigest()
        report['libraryFilesBeforeUninstall']=list(library_files)
        uninstaller=next((target/'Info/Uninstall').glob('unins*.exe'))
        uninstall_signature=signature(uninstaller)
        check('Actual deployed uninstaller is signed by YRT-GPT',uninstall_signature['passed'],uninstall_signature)
        report['installed']['applicationSignature']=app_signature;report['installed']['uninstallerSignature']=uninstall_signature
        uninstall=subprocess.Popen([str(uninstaller),'/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/LOG='+str(evidence/'Uninstall.log')]);children={uninstall.pid}
        check('Own test installation uninstalls successfully',await_exit(uninstall,120)==0)
        check('Uninstall removes the installed application',not installed.exists())
        check('Uninstall removes installed components and executable configuration',not component_root.exists() and not configuration.exists())
        check('Uninstall keeps saved settings',settings.read_bytes()==preferences)
        check('Uninstall keeps untracked app user data',hashlib.sha256(user_data.read_bytes()).hexdigest()==data_hash)
        check('Uninstall keeps the external music folder',hashlib.sha256(user_music.read_bytes()).hexdigest()==music_hash)
        check('Uninstall preserves personal-library files created by the app',bool(library_files) and all((target/'data'/name).is_file() and hashlib.sha256((target/'data'/name).read_bytes()).hexdigest()==digest for name,digest in library_files.items()))
        check('Uninstall preserves playlists and the playback queue',all((target/'data'/name).is_file() and hashlib.sha256((target/'data'/name).read_bytes()).hexdigest()==digest for name,digest in private_music_state.items()))
        check('Uninstall preserves app recycle contents',recycle_sentinel.is_file() and hashlib.sha256(recycle_sentinel.read_bytes()).hexdigest()==recycle_hash)
        check('Uninstall preserves the existing local cache unchanged',all((cache_directory/name).is_file() and hashlib.sha256((cache_directory/name).read_bytes()).hexdigest()==digest for name,digest in cache_files.items()))
        check('Uninstall preserves the custom external cache unchanged',all((custom_cache/name).is_file() and hashlib.sha256((custom_cache/name).read_bytes()).hexdigest()==digest for name,digest in custom_cache_files.items()))
        check('Uninstall removes its own HKCU registration',registry_entry() is None)
    report['passed']=True
except Exception as error:
    report['error']=repr(error)
    report['errorTraceback']=traceback.format_exc()
    try:report['visibleWindowsAtFailure']=[{'class':cls(h),'title':text(h),'controls':controls(h)} for h in windows() if u.IsWindowVisible(h)]
    except Exception as nested:report['inspectionError']=repr(nested)
finally:
    if not report['passed']:
        try:
            pending=find_window('TWizardForm')
            if pending:cancel_wizard(pending)
        except Exception as cleanup:report['cleanupError']=repr(cleanup)
    report['completedAtUtc']=datetime.datetime.now(datetime.timezone.utc).isoformat();report['checks']=checks;report['captures']=captures
    (evidence/'InstallerAcceptance.json').write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding='utf-8')
print(json.dumps({'passed':report['passed'],'checks':len(checks),'error':report.get('error')},ensure_ascii=False))
raise SystemExit(0 if report['passed'] else 1)
