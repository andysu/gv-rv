#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef PublishDir
  #error "PublishDir must be defined via /DPublishDir=..."
#endif
#ifndef LivePublishDir
  #error "LivePublishDir must be defined via /DLivePublishDir=..."
#endif
#ifndef LiteInstaller
  #ifndef DotNetInstaller
    #error "DotNetInstaller must be defined via /DDotNetInstaller=..."
  #endif
  #ifndef VCRedist2008Installer
    #error "VCRedist2008Installer must be defined via /DVCRedist2008Installer=..."
  #endif
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif
#ifndef FullInstallerSha256
  #define FullInstallerSha256 ""
#endif
#define FullInstallerName "gv-rv-setup-v" + AppVersion + "-win-x86.exe"
#define FullInstallerUrl "https://github.com/andysu/gv-rv/releases/download/v" + AppVersion + "/" + FullInstallerName
#ifndef OutputBaseFilename
  #define OutputBaseFilename "gv-rv-setup-v" + AppVersion + "-win-x86"
#endif

[Setup]
AppId={{B7D2D6E4-8F29-4B1C-9E3A-1D5F42A8E901}
AppName=gv-rv
AppVersion={#AppVersion}
AppVerName=gv-rv {#AppVersion}
AppPublisher=gv-rv
VersionInfoVersion={#AppVersion}.0
VersionInfoProductVersion={#AppVersion}
DefaultDirName={autopf32}\gv-rv
DefaultGroupName=gv-rv
DisableProgramGroupPage=yes
UsePreviousAppDir=yes
CloseApplications=yes
CloseApplicationsFilter=*.exe
RestartApplications=no
PrivilegesRequired=admin
ArchitecturesAllowed=x86compatible
OutputDir={#OutputDir}
OutputBaseFilename={#OutputBaseFilename}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
SetupIconFile=..\gv-rv\Resources\gv-rv.ico
UninstallDisplayIcon={app}\gv-rv.exe

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "ukrainian"; MessagesFile: "compiler:Languages\Ukrainian.isl"

[CustomMessages]
english.InstallingDotNet=Installing Microsoft .NET 10 Desktop Runtime (x86)...
ukrainian.InstallingDotNet=Встановлення Microsoft .NET 10 Desktop Runtime (x86)...
english.LiteNeedsRuntime=This update needs Microsoft .NET 10 Desktop Runtime (x86), which is not installed.%n%nDownload and run the full installer gv-rv-setup-v{#AppVersion}-win-x86.exe from the GitHub Releases page: it installs the runtime and the program.
ukrainian.LiteNeedsRuntime=Для цього оновлення потрібен Microsoft .NET 10 Desktop Runtime (x86), а його не встановлено.%n%nЗавантажте й запустіть повний інсталятор gv-rv-setup-v{#AppVersion}-win-x86.exe зі сторінки GitHub Releases: він встановить і середовище, і програму.
english.LiteNeedsFullTitle=Full installer required
ukrainian.LiteNeedsFullTitle=Потрібен повний інсталятор
english.LiteNeedsFullSubtitle=Microsoft .NET 10 Desktop Runtime (x86) is not installed.
ukrainian.LiteNeedsFullSubtitle=Microsoft .NET 10 Desktop Runtime (x86) не встановлено.
english.LiteNeedsFullText=This update contains the programs only. Click Next to download the full installer {#FullInstallerName} (about 70 MB) from GitHub Releases and run it: it installs the runtime and the program.
ukrainian.LiteNeedsFullText=Це оновлення містить лише програми. Натисніть «Далі», щоб завантажити з GitHub Releases повний інсталятор {#FullInstallerName} (близько 70 МБ) і запустити його: він встановить і середовище, і програму.
english.LiteDownloadingFull=Downloading the full installer from GitHub...
ukrainian.LiteDownloadingFull=Завантаження повного інсталятора з GitHub...
english.LiteDownloadFailed=Could not download or start the full installer: %1
ukrainian.LiteDownloadFailed=Не вдалося завантажити або запустити повний інсталятор: %1
english.InstallingVCRedist=Installing Microsoft Visual C++ 2008 Redistributable (x86)...
ukrainian.InstallingVCRedist=Встановлення Microsoft Visual C++ 2008 Redistributable (x86)...
english.InstallingCodecs=Registering GeoVision video/audio codecs...
ukrainian.InstallingCodecs=Реєстрація відео- та аудіокодеків GeoVision...
english.MaintenanceTitle=Existing Installation Detected
ukrainian.MaintenanceTitle=Виявлено встановлену версію
english.MaintenanceSubtitle=gv-rv is already installed on this computer. Choose how to proceed.
ukrainian.MaintenanceSubtitle=Програма gv-rv уже встановлена на цьому комп'ютері. Оберіть дію.
english.MaintenanceDescription=Installed version: %1%nFolder: %2%nNew package version: {#AppVersion}
ukrainian.MaintenanceDescription=Встановлена версія: %1%nТека: %2%nВерсія в пакеті: {#AppVersion}
english.OptionUpgrade=Upgrade / Reinstall gv-rv to version {#AppVersion}
ukrainian.OptionUpgrade=Оновити / перевстановити gv-rv до версії {#AppVersion}
english.OptionUninstall=Uninstall gv-rv from this computer
ukrainian.OptionUninstall=Видалити gv-rv із цього комп'ютера
english.ConfirmUninstall=Are you sure you want to uninstall gv-rv (%1)?
ukrainian.ConfirmUninstall=Ви дійсно бажаєте видалити gv-rv (%1)?
english.UninstallSuccess=gv-rv has been uninstalled successfully.
ukrainian.UninstallSuccess=Програму gv-rv успішно видалено.
english.UninstallFailed=Failed to uninstall existing gv-rv (exit code: %1).
ukrainian.UninstallFailed=Не вдалося видалити встановлену версію gv-rv (код виходу: %1).
english.TypeFull=Both applications (gv-rv + gv-live)
ukrainian.TypeFull=Обидва додатки (gv-rv + gv-live)
english.TypeCustom=Custom selection
ukrainian.TypeCustom=Вибіркове встановлення
english.CompGvRv=gv-rv — Archive Viewer (playback, timeline, motion search)
ukrainian.CompGvRv=gv-rv — Перегляд архіву (відтворення, таймлайн, пошук руху)
english.CompGvLive=gv-live — Live View (real-time cameras 1/4/6/8)
ukrainian.CompGvLive=gv-live — Живий перегляд (камери наживо 1/4/6/8)

[Types]
Name: "full"; Description: "{cm:TypeFull}"
Name: "custom"; Description: "{cm:TypeCustom}"; Flags: iscustom

[Components]
Name: "gvrv"; Description: "{cm:CompGvRv}"; Types: full custom
Name: "gvlive"; Description: "{cm:CompGvLive}"; Types: full custom

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Dirs]
Name: "{app}"; Permissions: users-modify

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Components: gvrv
Source: "{#LivePublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Components: gvlive
#ifndef LiteInstaller
Source: "{#DotNetInstaller}"; DestDir: "{tmp}"; Flags: deleteafterinstall; Check: NeedsDotNet10X86
Source: "{#VCRedist2008Installer}"; DestDir: "{tmp}"; Flags: deleteafterinstall; Check: NeedsVCRedist2008X86
#ifdef CodecDir
Source: "{#CodecDir}\*"; DestDir: "{tmp}\GeoCodecReg"; Flags: ignoreversion recursesubdirs createallsubdirs deleteafterinstall; Check: NeedsGeoCodec
Source: "{#CodecDir}\GeoImageEnhance.dll"; DestDir: "{sys}"; Flags: onlyifdoesntexist uninsneveruninstall; Check: NeedsGeoCodec
Source: "{#CodecDir}\GeoImageEnhance.xml"; DestDir: "{sys}"; Flags: onlyifdoesntexist uninsneveruninstall; Check: NeedsGeoCodec
Source: "{#CodecDir}\HWCodecLoader.dll"; DestDir: "{sys}"; Flags: onlyifdoesntexist uninsneveruninstall; Check: NeedsGeoCodec
Source: "{#CodecDir}\HWCodecLoader_HEVC.dll"; DestDir: "{sys}"; Flags: onlyifdoesntexist uninsneveruninstall; Check: NeedsGeoCodec
Source: "{#CodecDir}\IntelHWCodec.dll"; DestDir: "{sys}"; Flags: onlyifdoesntexist uninsneveruninstall; Check: NeedsGeoCodec
Source: "{#CodecDir}\IntelHWCodecHEVC.dll"; DestDir: "{sys}"; Flags: onlyifdoesntexist uninsneveruninstall; Check: NeedsGeoCodec
Source: "{#CodecDir}\D3DX9_43.dll"; DestDir: "{sys}"; Flags: onlyifdoesntexist uninsneveruninstall; Check: NeedsGeoCodec
Source: "{#CodecDir}\D3dx9d_43.dll"; DestDir: "{sys}"; Flags: onlyifdoesntexist uninsneveruninstall; Check: NeedsGeoCodec
#endif
#endif

[Icons]
Name: "{group}\gv-rv"; Filename: "{app}\gv-rv.exe"; Components: gvrv
Name: "{group}\gv-live"; Filename: "{app}\gv-live.exe"; Components: gvlive
Name: "{group}\{cm:UninstallProgram,gv-rv}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\gv-rv"; Filename: "{app}\gv-rv.exe"; Tasks: desktopicon; Components: gvrv
Name: "{autodesktop}\gv-live"; Filename: "{app}\gv-live.exe"; Tasks: desktopicon; Components: gvlive

[Run]
#ifndef LiteInstaller
Filename: "{tmp}\windowsdesktop-runtime-10-win-x86.exe"; Parameters: "/install /passive /norestart"; StatusMsg: "{cm:InstallingDotNet}"; Check: NeedsDotNet10X86
Filename: "{tmp}\vcredist_2008_x86.exe"; Parameters: "/q"; StatusMsg: "{cm:InstallingVCRedist}"; Check: NeedsVCRedist2008X86
#ifdef CodecDir
Filename: "{sys}\rundll32.exe"; Parameters: "setupapi,InstallHinfSection DefaultInstall.ntx86 132 {tmp}\GeoCodecReg\GEOX.inf"; StatusMsg: "{cm:InstallingCodecs}"; Flags: runhidden; Check: NeedsGeoCodec
Filename: "{sys}\rundll32.exe"; Parameters: "setupapi,InstallHinfSection DefaultInstall.ntx86 132 {tmp}\GeoCodecReg\GMP4.inf"; StatusMsg: "{cm:InstallingCodecs}"; Flags: runhidden; Check: NeedsGeoCodec
Filename: "{sys}\rundll32.exe"; Parameters: "setupapi,InstallHinfSection DefaultInstall.ntx86 132 {tmp}\GeoCodecReg\G264.inf"; StatusMsg: "{cm:InstallingCodecs}"; Flags: runhidden; Check: NeedsGeoCodec
Filename: "{sys}\rundll32.exe"; Parameters: "setupapi,InstallHinfSection DefaultInstall.ntx86 132 {tmp}\GeoCodecReg\GAVC.inf"; StatusMsg: "{cm:InstallingCodecs}"; Flags: runhidden; Check: NeedsGeoCodec
Filename: "{sys}\rundll32.exe"; Parameters: "setupapi,InstallHinfSection DefaultInstall.ntx86 132 {tmp}\GeoCodecReg\GHEC.inf"; StatusMsg: "{cm:InstallingCodecs}"; Flags: runhidden; Check: NeedsGeoCodec
Filename: "{sys}\rundll32.exe"; Parameters: "setupapi,InstallHinfSection DefaultInstall.ntx86 132 {tmp}\GeoCodecReg\GJPG.inf"; StatusMsg: "{cm:InstallingCodecs}"; Flags: runhidden; Check: NeedsGeoCodec
Filename: "{sys}\rundll32.exe"; Parameters: "setupapi,InstallHinfSection DefaultInstall.ntx86 132 {tmp}\GeoCodecReg\GM20.inf"; StatusMsg: "{cm:InstallingCodecs}"; Flags: runhidden; Check: NeedsGeoCodec
Filename: "{sys}\rundll32.exe"; Parameters: "setupapi,InstallHinfSection DefaultInstall.ntx86 132 {tmp}\GeoCodecReg\MJPG.inf"; StatusMsg: "{cm:InstallingCodecs}"; Flags: runhidden; Check: NeedsGeoCodec
Filename: "{sys}\rundll32.exe"; Parameters: "setupapi,InstallHinfSection DefaultInstall.ntx86 132 {tmp}\GeoCodecReg\MXPG.inf"; StatusMsg: "{cm:InstallingCodecs}"; Flags: runhidden; Check: NeedsGeoCodec
Filename: "{sys}\rundll32.exe"; Parameters: "setupapi,InstallHinfSection DefaultInstall.ntx86 132 {tmp}\GeoCodecReg\HEVC.inf"; StatusMsg: "{cm:InstallingCodecs}"; Flags: runhidden; Check: NeedsGeoCodec
Filename: "{sys}\rundll32.exe"; Parameters: "setupapi,InstallHinfSection DefaultInstall.ntx86 132 {tmp}\GeoCodecReg\X264.inf"; StatusMsg: "{cm:InstallingCodecs}"; Flags: runhidden; Check: NeedsGeoCodec
Filename: "{sys}\rundll32.exe"; Parameters: "setupapi,InstallHinfSection DefaultInstall.ntx86 132 {tmp}\GeoCodecReg\X265.inf"; StatusMsg: "{cm:InstallingCodecs}"; Flags: runhidden; Check: NeedsGeoCodec
Filename: "{sys}\rundll32.exe"; Parameters: "setupapi,InstallHinfSection DefaultInstall.ntx86 132 {tmp}\GeoCodecReg\XVID.inf"; StatusMsg: "{cm:InstallingCodecs}"; Flags: runhidden; Check: NeedsGeoCodec
Filename: "{sys}\rundll32.exe"; Parameters: "setupapi,InstallHinfSection DefaultInstall.ntx86 132 {tmp}\GeoCodecReg\GeoADPCM.inf"; StatusMsg: "{cm:InstallingCodecs}"; Flags: runhidden; Check: NeedsGeoCodec
Filename: "{sys}\rundll32.exe"; Parameters: "setupapi,InstallHinfSection DefaultInstall.ntx86 132 {tmp}\GeoCodecReg\GeoAudioEx.inf"; StatusMsg: "{cm:InstallingCodecs}"; Flags: runhidden; Check: NeedsGeoCodec
#endif
#endif
Filename: "{app}\gv-rv.exe"; Description: "{cm:LaunchProgram,gv-rv}"; Flags: nowait postinstall skipifsilent; Components: gvrv
Filename: "{app}\gv-live.exe"; Description: "{cm:LaunchProgram,gv-live}"; Flags: nowait postinstall skipifsilent unchecked; Components: gvlive

[Code]
const
  UninstallRegKey = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{B7D2D6E4-8F29-4B1C-9E3A-1D5F42A8E901}_is1';

var
  GeoCodecNeededCached: Boolean;
  GeoCodecChecked: Boolean;
  IsAlreadyInstalled: Boolean;
  InstalledVersion: String;
  InstalledDir: String;
  UninstallExePath: String;
  MaintenancePage: TInputOptionWizardPage;
  CloseWithoutPrompt: Boolean;
  NeedFullInstaller: Boolean;
  FullInstallerPage: TOutputMsgWizardPage;
  DownloadPage: TDownloadWizardPage;

function StripQuotes(const S: String): String;
begin
  Result := Trim(S);
  if (Length(Result) >= 2) and (Result[1] = '"') and (Result[Length(Result)] = '"') then
    Result := Copy(Result, 2, Length(Result) - 2);
end;

// x86 .NET 10 Desktop Runtime present? (Program Files (x86)\dotnet\shared\Microsoft.WindowsDesktop.App\10.*)
function NeedsDotNet10X86(): Boolean;
var
  BaseDir: String;
  FindRec: TFindRec;
begin
  Result := True;
  BaseDir := ExpandConstant('{commonpf32}\dotnet\shared\Microsoft.WindowsDesktop.App');
  if FindFirst(BaseDir + '\10.*', FindRec) then
  begin
    try
      repeat
        if (FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0 then
        begin
          Result := False;
          Break;
        end;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
end;

procedure DetectExistingInstall();
var
  RawUninstall: String;
begin
  IsAlreadyInstalled := False;
  InstalledVersion := '';
  InstalledDir := '';
  UninstallExePath := '';

  if RegQueryStringValue(HKLM32, UninstallRegKey, 'UninstallString', RawUninstall) then
  begin
    UninstallExePath := StripQuotes(RawUninstall);
    if (UninstallExePath <> '') and FileExists(UninstallExePath) then
    begin
      IsAlreadyInstalled := True;
      RegQueryStringValue(HKLM32, UninstallRegKey, 'DisplayVersion', InstalledVersion);
      RegQueryStringValue(HKLM32, UninstallRegKey, 'InstallLocation', InstalledDir);
      if InstalledVersion = '' then InstalledVersion := '?';
      if InstalledDir = '' then InstalledDir := ExtractFileDir(UninstallExePath);
    end;
  end;
end;

function InitializeSetup(): Boolean;
var
  ResultCode: Integer;
begin
  Result := True;
  CloseWithoutPrompt := False;
  NeedFullInstaller := False;
  DetectExistingInstall();

  if IsAlreadyInstalled and (ExpandConstant('{param:uninstall|0}') = '1') then
  begin
    Exec(UninstallExePath, '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART', '', SW_SHOW, ewWaitUntilTerminated, ResultCode);
    Result := False;
    Exit;
  end;

#ifdef LiteInstaller
  // The lite package has no runtime: installing it without .NET 10 would leave a program that does not start.
  // Interactive runs download the full installer of the same version from GitHub instead (FullInstallerPage).
  if NeedsDotNet10X86() then
  begin
    if WizardSilent() then
    begin
      SuppressibleMsgBox(CustomMessage('LiteNeedsRuntime'), mbError, MB_OK, IDOK);
      Result := False;
    end
    else
      NeedFullInstaller := True;
  end;
#endif
end;

procedure InitializeWizard();
begin
  if NeedFullInstaller then
  begin
    // The only page of this run: Next downloads and starts the full installer, then this setup closes.
    FullInstallerPage := CreateOutputMsgPage(wpWelcome, CustomMessage('LiteNeedsFullTitle'),
      CustomMessage('LiteNeedsFullSubtitle'), CustomMessage('LiteNeedsFullText'));
    DownloadPage := CreateDownloadPage(CustomMessage('LiteNeedsFullTitle'), CustomMessage('LiteDownloadingFull'), nil);
    Exit;
  end;

  if IsAlreadyInstalled then
  begin
    MaintenancePage := CreateInputOptionPage(
      wpWelcome,
      CustomMessage('MaintenanceTitle'),
      CustomMessage('MaintenanceSubtitle'),
      FmtMessage(CustomMessage('MaintenanceDescription'), [InstalledVersion, InstalledDir]),
      True,
      False
    );
    MaintenancePage.Add(CustomMessage('OptionUpgrade'));
    MaintenancePage.Add(CustomMessage('OptionUninstall'));
    MaintenancePage.SelectedValueIndex := 0;
  end;
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := False;
  if IsAlreadyInstalled and (MaintenancePage <> nil) then
  begin
    if (PageID = wpSelectDir) and (MaintenancePage.SelectedValueIndex = 0) then
      Result := True;
  end;
end;

// Downloads the full installer (checked against its SHA-256 when the build supplied it) into {tmp} and runs it
// from there while this setup waits with its window hidden: the verified file is not copied to a shared folder.
function DownloadAndRunFullInstaller(): Boolean;
var
  InstallerPath: String;
  ResultCode: Integer;
begin
  Result := False;
  DownloadPage.Clear;
  DownloadPage.Add('{#FullInstallerUrl}', '{#FullInstallerName}', '{#FullInstallerSha256}');
  DownloadPage.Show;
  try
    try
      DownloadPage.Download;
    except
      MsgBox(FmtMessage(CustomMessage('LiteDownloadFailed'), [GetExceptionMessage]) + #13#10#13#10 +
        CustomMessage('LiteNeedsRuntime'), mbError, MB_OK);
      Exit;
    end;
  finally
    DownloadPage.Hide;
  end;

  InstallerPath := ExpandConstant('{tmp}\{#FullInstallerName}');
  WizardForm.Hide;
  try
    if not Exec(InstallerPath, '', '', SW_SHOW, ewWaitUntilTerminated, ResultCode) then
    begin
      WizardForm.Show;
      MsgBox(FmtMessage(CustomMessage('LiteDownloadFailed'), [SysErrorMessage(ResultCode)]) + #13#10#13#10 +
        CustomMessage('LiteNeedsRuntime'), mbError, MB_OK);
      Exit;
    end;
  except
    WizardForm.Show;
    raise;
  end;
  Result := True;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  ResultCode: Integer;
begin
  Result := True;
  if NeedFullInstaller and (FullInstallerPage <> nil) and (CurPageID = FullInstallerPage.ID) then
  begin
    if DownloadAndRunFullInstaller() then
    begin
      CloseWithoutPrompt := True;
      WizardForm.Close;
    end;
    Result := False;
    Exit;
  end;
  if IsAlreadyInstalled and (MaintenancePage <> nil) and (CurPageID = MaintenancePage.ID) then
  begin
    if MaintenancePage.SelectedValueIndex = 1 then
    begin
      if MsgBox(FmtMessage(CustomMessage('ConfirmUninstall'), [InstalledVersion]), mbConfirmation, MB_YESNO) = IDYES then
      begin
        if Exec(UninstallExePath, '/SILENT /NORESTART', '', SW_SHOW, ewWaitUntilTerminated, ResultCode) and (ResultCode = 0) then
        begin
          MsgBox(CustomMessage('UninstallSuccess'), mbInformation, MB_OK);
          CloseWithoutPrompt := True;
          WizardForm.Close;
        end
        else
        begin
          MsgBox(FmtMessage(CustomMessage('UninstallFailed'), [IntToStr(ResultCode)]), mbError, MB_OK);
        end;
      end;
      Result := False;
    end;
  end;
end;

procedure CancelButtonClick(CurPageID: Integer; var Cancel, Confirm: Boolean);
begin
  if CloseWithoutPrompt then
  begin
    Cancel := True;
    Confirm := False;
  end;
end;

function NeedsVCRedist2008X86(): Boolean;
var
  WinSxSDir: String;
  FindRec: TFindRec;
begin
  Result := True;
  WinSxSDir := ExpandConstant('{win}\WinSxS');
  if FindFirst(WinSxSDir + '\x86_microsoft.vc90.crt_*', FindRec) then
  begin
    try
      repeat
        if (FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0 then
        begin
          Result := False;
          Break;
        end;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
end;

function NeedsGeoCodec(): Boolean;
begin
  if not GeoCodecChecked then
  begin
    GeoCodecNeededCached := not (
      RegValueExists(HKLM32, 'SOFTWARE\Microsoft\Windows NT\CurrentVersion\drivers32', 'vidc.GEOX') and
      RegValueExists(HKLM32, 'SOFTWARE\Microsoft\Windows NT\CurrentVersion\drivers32', 'vidc.GMP4') and
      RegValueExists(HKLM32, 'SOFTWARE\Microsoft\Windows NT\CurrentVersion\drivers32', 'vidc.G264')
    );
    GeoCodecChecked := True;
  end;
  Result := GeoCodecNeededCached;
end;
