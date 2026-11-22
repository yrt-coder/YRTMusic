#ifndef PayloadRoot
  #error PayloadRoot must name the complete prepared application folder.
#endif
#ifndef ReleaseOutput
  #error ReleaseOutput must name an explicit build output folder.
#endif
#ifndef AppVersion
  #error AppVersion must be supplied from assets/ChangeLog.json.
#endif
#ifndef BrowserTermsPath
  #error BrowserTermsPath must name the reviewed fixed WebView2 runtime terms.
#endif
#ifndef BrowserRuntimeRelativePath
  #error BrowserRuntimeRelativePath must name the reviewed app-local fixed runtime directory.
#endif
#ifndef OutputBase
  #define OutputBase "YRTMusic-Setup-v" + AppVersion
#endif

#ifndef TargetArchitecture
  #define TargetArchitecture "x64"
#endif

[Setup]
#if TargetArchitecture == "x86"
AppId={{C08E81B9-A200-505E-A0F2-37BF6837AF73}
AppName=YRT Music (x86)
DefaultDirName={localappdata}\Programs\YRTMusic-x86
DefaultGroupName=YRT Music (x86)
#elif TargetArchitecture == "arm64"
AppId={{659B9860-B62D-560F-A988-FE20F588BFB3}
AppName=YRT Music (ARM64)
DefaultDirName={localappdata}\Programs\YRTMusic-arm64
DefaultGroupName=YRT Music (ARM64)
#else
AppId={{7AEAB1E2-4740-44EA-9EEC-1186AE7647AF}
AppName=YRT Music
DefaultDirName={localappdata}\Programs\YRTMusic
DefaultGroupName=YRT Music
#endif
AppVersion={#AppVersion}
AppVerName=YRT Music {#AppVersion}
AppPublisher=YRT-GPT
AppCopyright=Copyright (c) 2026 YRT-GPT
PrivilegesRequired=lowest
#if TargetArchitecture == "x86"
ArchitecturesAllowed=x86compatible
MinVersion=10.0.17763
#elif TargetArchitecture == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
MinVersion=10.0.22621
#else
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
#endif
DisableDirPage=no
AlwaysShowDirOnReadyPage=yes
UsePreviousAppDir=yes
UsePreviousLanguage=no
ShowLanguageDialog=yes
DisableWelcomePage=no
DisableProgramGroupPage=yes
AllowNoIcons=yes
WizardStyle=modern dynamic
WizardSizePercent=110,110
WizardResizable=yes
SetupIconFile=..\assets\app.ico
UninstallDisplayIcon={app}\YRTMusic.exe
UninstallFilesDir={app}\Info\Uninstall
OutputDir={#ReleaseOutput}
OutputBaseFilename={#OutputBase}
Compression=lzma2
SolidCompression=yes
SetupLogging=yes
UninstallLogging=yes
CloseApplications=no
RestartApplications=no
ChangesAssociations=no
ChangesEnvironment=no
LicenseFile=..\release-docs\LICENSE
#ifdef SignedBuild
SignTool=yrtgpt
SignToolRunMinimized=yes
SignedUninstaller=yes
#else
SignedUninstaller=no
#endif
VersionInfoVersion={#AppVersion}
VersionInfoCompany=YRT-GPT
VersionInfoDescription=YRT Music {#TargetArchitecture} per-user installer
VersionInfoProductName=YRT Music
VersionInfoProductVersion={#AppVersion}

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"; InfoBeforeFile: "Disclaimer.en.txt"
Name: "zhcn"; MessagesFile: "Languages\ChineseSimplified.isl"; InfoBeforeFile: "Disclaimer.zh-CN.txt"
Name: "zhtw"; MessagesFile: "Languages\ChineseTraditional.isl"; InfoBeforeFile: "Disclaimer.zh-TW.txt"

[LangOptions]
en.DialogFontSize=12
zhcn.DialogFontSize=12
zhtw.DialogFontSize=12

[Messages]
en.WizardInfoBefore=Music Rights and Installation Notice
zhcn.WizardInfoBefore=音乐权利与安装说明
zhtw.WizardInfoBefore=音樂權利與安裝說明
en.InfoBeforeLabel=Read the music rights and installation notice before continuing.
zhcn.InfoBeforeLabel=继续前请阅读音乐内容权利与安装说明。
zhtw.InfoBeforeLabel=繼續前請閱讀音樂內容權利與安裝說明。

[CustomMessages]
en.RightsAccepted=I have read and accept the music rights notice.
zhcn.RightsAccepted=我已阅读并同意上述音乐权利说明。
zhtw.RightsAccepted=我已閱讀並同意上述音樂權利說明。
en.RightsRequired=Read and accept the music rights notice before installing.
zhcn.RightsRequired=请先阅读并同意音乐权利说明，再继续安装。
zhtw.RightsRequired=請先閱讀並同意音樂權利說明，再繼續安裝。
en.BrowserTermsTitle=Bundled Browser Runtime Terms
zhcn.BrowserTermsTitle=随附浏览器运行时条款
zhtw.BrowserTermsTitle=隨附瀏覽器執行階段條款
en.BrowserTermsDescription=Read the Microsoft WebView2 Fixed Version Runtime terms. They are separate from the application's MIT License and the music rights notice.
zhcn.BrowserTermsDescription=请阅读 Microsoft WebView2 固定版本运行时条款。它们与本程序的 MIT 许可及音乐权利说明分别适用。
zhtw.BrowserTermsDescription=請閱讀 Microsoft WebView2 固定版本執行階段條款。它們與本程式的 MIT 授權及音樂權利說明分別適用。
en.BrowserTermsAccepted=I have read and accept the bundled browser runtime terms.
zhcn.BrowserTermsAccepted=我已阅读并同意随附浏览器运行时条款。
zhtw.BrowserTermsAccepted=我已閱讀並同意隨附瀏覽器執行階段條款。
en.BrowserTermsRequired=Read and accept the bundled browser runtime terms before installing.
zhcn.BrowserTermsRequired=请先阅读并同意随附浏览器运行时条款。
zhtw.BrowserTermsRequired=請先閱讀並同意隨附瀏覽器執行階段條款。

en.ArchitectureCandidateNotice=ARM64 candidate: this package was built and checked for file integrity and architecture. It has not yet been run on an ARM64 device.
zhcn.ArchitectureCandidateNotice=ARM64 候选包：已构建并核对文件和架构，尚未在 ARM64 设备上运行验收。
zhtw.ArchitectureCandidateNotice=ARM64 候選套件：已建置並核對檔案與架構，尚未在 ARM64 裝置上執行驗收。

en.OtherArchitectureDirectory=This folder contains another YRT Music architecture. Choose a different installation folder.
zhcn.OtherArchitectureDirectory=此目录已有其他架构的 YRT Music。请选择不同的安装目录。
zhtw.OtherArchitectureDirectory=此資料夾已有其他架構的 YRT Music。請選擇不同的安裝資料夾。

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PayloadRoot}\YRTMusic.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PayloadRoot}\YRTMusic.exe.config"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PayloadRoot}\README.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PayloadRoot}\Info\*"; DestDir: "{app}\Info"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "*.mp3,*.wav,*.aac,*.m4a,*.flac,*.ogg,*.pfx,*.p12,*.key,*.zip,*.yrtc,*.yrti,*.part,.cache\*,data\*,chrome-profile\*"
Source: "{#PayloadRoot}\Components\*"; DestDir: "{app}\Components"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#BrowserTermsPath}"; DestName: "BrowserRuntimeTerms.txt"; Flags: dontcopy

[Dirs]
Name: "{app}\data"; Flags: uninsneveruninstall
Name: "{app}\.cache"; Flags: uninsneveruninstall

[Icons]
Name: "{group}\YRT Music ({#TargetArchitecture})"; Filename: "{app}\YRTMusic.exe"; WorkingDir: "{app}"
Name: "{autodesktop}\YRT Music ({#TargetArchitecture})"; Filename: "{app}\YRTMusic.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Code]
var
  RightsCheck: TNewCheckBox;
  BrowserTermsPage: TWizardPage;
  BrowserTermsMemo: TNewMemo;
  BrowserTermsCheck: TNewCheckBox;

function InitializeSetup: Boolean;
begin
  Result := True;
  if WizardSilent and ((ExpandConstant('{param:ACCEPTRIGHTS|}') <> 'YES') or
     (ExpandConstant('{param:ACCEPTCOMPONENTTERMS|}') <> 'YES')) then
  begin
    Log('Silent installation requires /ACCEPTRIGHTS=YES and /ACCEPTCOMPONENTTERMS=YES.');
    Result := False;
  end;
end;

procedure RightsChanged(Sender: TObject);
begin
  if WizardForm.CurPageID = wpInfoBefore then
    WizardForm.NextButton.Enabled := RightsCheck.Checked;
end;

procedure BrowserTermsChanged(Sender: TObject);
begin
  if WizardForm.CurPageID = BrowserTermsPage.ID then
    WizardForm.NextButton.Enabled := BrowserTermsCheck.Checked;
end;

procedure InitializeWizard;
var
  RuntimeTermsText: AnsiString;
begin
#ifdef ArchitectureCandidate
  WizardForm.WelcomeLabel2.Caption := WizardForm.WelcomeLabel2.Caption + #13#10 + #13#10 + CustomMessage('ArchitectureCandidateNotice');
#endif
  WizardForm.InfoBeforeMemo.Height := WizardForm.InfoBeforeMemo.Height - ScaleY(36);
  RightsCheck := TNewCheckBox.Create(WizardForm);
  RightsCheck.Parent := WizardForm.InfoBeforePage;
  RightsCheck.Left := WizardForm.InfoBeforeMemo.Left;
  RightsCheck.Top := WizardForm.InfoBeforeMemo.Top + WizardForm.InfoBeforeMemo.Height + ScaleY(8);
  RightsCheck.Width := WizardForm.InfoBeforeMemo.Width;
  RightsCheck.Height := ScaleY(28);
  RightsCheck.Caption := CustomMessage('RightsAccepted');
  RightsCheck.Checked := ExpandConstant('{param:ACCEPTRIGHTS|}') = 'YES';
  RightsCheck.OnClick := @RightsChanged;
  BrowserTermsPage := CreateCustomPage(wpLicense, CustomMessage('BrowserTermsTitle'),
    CustomMessage('BrowserTermsDescription'));
  BrowserTermsMemo := TNewMemo.Create(WizardForm);
  BrowserTermsMemo.Parent := BrowserTermsPage.Surface;
  BrowserTermsMemo.SetBounds(0, 0, BrowserTermsPage.SurfaceWidth,
    BrowserTermsPage.SurfaceHeight - ScaleY(44));
  BrowserTermsMemo.ReadOnly := True;
  BrowserTermsMemo.ScrollBars := ssVertical;
  BrowserTermsMemo.WordWrap := True;
  ExtractTemporaryFile('BrowserRuntimeTerms.txt');
  if not LoadStringFromFile(ExpandConstant('{tmp}\BrowserRuntimeTerms.txt'), RuntimeTermsText) then
    RaiseException('The bundled browser runtime terms could not be loaded.');
  BrowserTermsMemo.Text := UTF8Decode(RuntimeTermsText);
  BrowserTermsCheck := TNewCheckBox.Create(WizardForm);
  BrowserTermsCheck.Parent := BrowserTermsPage.Surface;
  BrowserTermsCheck.SetBounds(0, BrowserTermsMemo.Height + ScaleY(10),
    BrowserTermsPage.SurfaceWidth, ScaleY(28));
  BrowserTermsCheck.Caption := CustomMessage('BrowserTermsAccepted');
  BrowserTermsCheck.Checked := ExpandConstant('{param:ACCEPTCOMPONENTTERMS|}') = 'YES';
  BrowserTermsCheck.OnClick := @BrowserTermsChanged;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = wpInfoBefore then
    WizardForm.NextButton.Enabled := RightsCheck.Checked;
  if CurPageID = BrowserTermsPage.ID then
    WizardForm.NextButton.Enabled := BrowserTermsCheck.Checked;
end;

function ExistingArchitectureMatches: Boolean;
var
  ManifestPath, ApplicationPath, Compact: String;
  Contents: AnsiString;
begin
  ManifestPath := ExpandConstant('{app}\Components\Browser\Component.json');
  ApplicationPath := ExpandConstant('{app}\YRTMusic.exe');
  Result := True;
  if FileExists(ManifestPath) then
  begin
    if not LoadStringFromFile(ManifestPath, Contents) then
    begin
      Result := False;
      Exit;
    end;
    Compact := UTF8Decode(Contents);
    StringChangeEx(Compact, ' ', '', True);
    StringChangeEx(Compact, #9, '', True);
    StringChangeEx(Compact, #13, '', True);
    StringChangeEx(Compact, #10, '', True);
    Result := Pos('"architecture":"{#TargetArchitecture}"', Compact) > 0;
  end
#if TargetArchitecture != "x64"
  else if FileExists(ApplicationPath) then
    Result := False;
#endif
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if (CurPageID = wpSelectDir) and not ExistingArchitectureMatches then
  begin
    SuppressibleMsgBox(CustomMessage('OtherArchitectureDirectory'), mbInformation, MB_OK, IDOK);
    Result := False;
    Exit;
  end;
  if (CurPageID = wpInfoBefore) and not RightsCheck.Checked then
  begin
    SuppressibleMsgBox(CustomMessage('RightsRequired'), mbInformation, MB_OK, IDOK);
    Result := False;
  end;
  if (CurPageID = BrowserTermsPage.ID) and not BrowserTermsCheck.Checked then
  begin
    SuppressibleMsgBox(CustomMessage('BrowserTermsRequired'), mbInformation, MB_OK, IDOK);
    Result := False;
  end;
end;

function InitialAppLanguage: String;
begin
  if ActiveLanguage = 'zhcn' then Result := 'zh-CN'
  else if ActiveLanguage = 'zhtw' then Result := 'zh-TW'
  else Result := 'en';
end;

function RuntimeFileAttributes(FileName: String): LongWord;
  external 'GetFileAttributesW@kernel32.dll stdcall';

function ReviewedRuntimeDirectory: String;
var
  AppDirectory, RuntimeParent, Candidate, PathToCheck: String;
  I: Integer;
begin
  AppDirectory := ExpandFileName(ExpandConstant('{app}'));
  RuntimeParent := AddBackslash(AppDirectory) + 'Components\Browser\Runtime\';
  Candidate := ExpandFileName(AddBackslash(AppDirectory) + '{#BrowserRuntimeRelativePath}');
  if (CompareText(Copy(Candidate, 1, Length(RuntimeParent)), RuntimeParent) <> 0) or
     (Length(Candidate) <= Length(RuntimeParent)) then
    RaiseException('The reviewed browser runtime path must stay inside this app Components\Browser\Runtime directory.');
  for I := 0 to 4 do
  begin
    case I of
      0: PathToCheck := AppDirectory;
      1: PathToCheck := AddBackslash(AppDirectory) + 'Components';
      2: PathToCheck := AddBackslash(AppDirectory) + 'Components\Browser';
      3: PathToCheck := AddBackslash(AppDirectory) + 'Components\Browser\Runtime';
      4: PathToCheck := Candidate;
    end;
    if DirExists(PathToCheck) and ((RuntimeFileAttributes(PathToCheck) and $400) <> 0) then
      RaiseException('The installed browser runtime path cannot use a directory reparse point.');
  end;
  Result := Candidate;
end;

procedure ConfigureWindows10RuntimeAccess;
var
  Version: TWindowsVersion;
  RuntimeDirectory, Arguments: String;
  ExitCode: Integer;
begin
  GetWindowsVersionEx(Version);
  if (Version.Major = 10) and (Version.Build < 22000) then
  begin
    RuntimeDirectory := ReviewedRuntimeDirectory;
    Arguments := '"' + RuntimeDirectory + '" /grant "*S-1-15-2-1:(OI)(CI)(RX)" "*S-1-15-2-2:(OI)(CI)(RX)"';
    if not Exec(ExpandConstant('{sys}\icacls.exe'), Arguments, '', SW_HIDE,
      ewWaitUntilTerminated, ExitCode) or (ExitCode <> 0) then
      RaiseException('Windows could not configure read/execute access for the app-local browser runtime.');
    Log('Configured the Microsoft-required Windows 10 AppContainer read/execute grants on the fixed browser runtime only.');
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  SettingsFile, CheckedRuntimeDirectory: String;
begin
  if CurStep = ssInstall then
  begin
    if not ExistingArchitectureMatches then
      RaiseException(CustomMessage('OtherArchitectureDirectory'));
    CheckedRuntimeDirectory := ReviewedRuntimeDirectory;
  end;
  if CurStep = ssPostInstall then
  begin
    ConfigureWindows10RuntimeAccess;
    SettingsFile := ExpandConstant('{app}\data\settings.json');
    if not FileExists(SettingsFile) then
    begin
      if not SaveStringToFile(SettingsFile,
        '{"Language":"' + InitialAppLanguage + '"}' + #13#10, False) then
        Log('Initial language preference could not be saved; application defaults will apply.');
    end;
  end;
end;
