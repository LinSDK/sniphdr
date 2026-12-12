; SnipHDR installer (Inno Setup 6). Build with build-release.ps1, which publishes the app and passes:
;   /DAppVersion=x.y.z  /DPublishDir=<published files>  /DOutputDir=<Releases folder>
; Installs to Program Files only (an admin prompt): SnipHDR sees the screen and catches Print Screen, so its files
; belong where only administrators can change them.
; Everything SnipHDR registers is per user, so those steps run as the signed-in user, not as the admin account.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef PublishDir
  #define PublishDir "publish"
#endif
#ifndef OutputDir
  #define OutputDir "..\..\Releases"
#endif

[Setup]
AppId={{6F1C2B7E-4E8A-4C55-9D7B-5A1E0C3F8B21}
AppName=SnipHDR
AppVersion={#AppVersion}
AppVerName=SnipHDR {#AppVersion}
AppPublisher=SnipHDR
AppComments=A patch for Snipping Tool's HDR screenshots: same shortcuts, same overlay, correct colours.
VersionInfoDescription=SnipHDR Setup
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\SnipHDR
DisableProgramGroupPage=yes
DisableDirPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Windows 10 1903 or later (XAML hosting); tested on Windows 11.
MinVersion=10.0.18362
OutputDir={#OutputDir}
OutputBaseFilename=SnipHDR-{#AppVersion}-Setup
SetupIconFile=..\src\SnipHdr.App\SnipHDR.ico
UninstallDisplayIcon={app}\SnipHDR.exe
UninstallDisplayName=SnipHDR
WizardStyle=modern
; Shown after installing, before the finish page: what choosing SnipHDR for Win+Shift+S means, and how.
InfoAfterFile=default-app.txt
Compression=lzma2/max
SolidCompression=yes
CloseApplications=no
UsedUserAreasWarning=no

[Messages]
WelcomeLabel2=This will install SnipHDR {#AppVersion}, a patch for Snipping Tool's HDR screenshots.%n%nWith HDR on, Win+Shift+S, Print Screen, Win+Print Screen and Alt+Print Screen keep working exactly as before, but the screenshots come out with the right colours instead of washed out. SnipHDR doesn't change any Windows or Snipping Tool files, and you can uninstall it at any time.%n%nSnipHDR installs into Program Files, so Windows will ask for administrator approval. SnipHDR sees what's on your screen and responds to Print Screen, so it belongs in a folder only administrators can change, where other programs can't swap out its files.%n%nSo that Print Screen also works while a game running as administrator is in front, Setup signs SnipHDR's small key helper with a certificate it makes on this PC, then discards the certificate's private key, as AutoHotkey does. Uninstalling removes the certificate.
InfoAfterLabel=Read this to finish setting up SnipHDR.
InfoAfterClickLabel=When you're ready, click Next.

[Tasks]
Name: startup; Description: "Start SnipHDR when I sign in"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "uiaccess.ps1"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\SnipHDR"; Filename: "{app}\SnipHDR.exe"; Parameters: "--resident"; Comment: "HDR-correct screenshots for Win+Shift+S and Print Screen"

[Run]
; As administrator: sign the key helper so Windows runs it with UI Access (Print Screen over administrator windows).
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\uiaccess.ps1"" -Target ""{app}\SnipHdr.Keys.exe"""; Flags: runhidden waituntilterminated; StatusMsg: "Setting up Print Screen for games run as administrator..."
; Per-user registration, as the signed-in user: make SnipHDR selectable for Win+Shift+S, and autostart.
Filename: "{app}\SnipHDR.exe"; Parameters: "--install ""{app}\SnipHdr.Handler.exe"" --quiet"; Flags: runasoriginaluser runhidden waituntilterminated; StatusMsg: "Registering SnipHDR for Win+Shift+S..."
Filename: "{app}\SnipHDR.exe"; Parameters: "--autostart on"; Tasks: startup; Flags: runasoriginaluser runhidden waituntilterminated
Filename: "{app}\SnipHDR.exe"; Parameters: "--autostart off"; Tasks: not startup; Flags: runasoriginaluser runhidden waituntilterminated
; Finish page. Windows only lets the user choose the default for Win+Shift+S, in Settings.
Filename: "ms-settings:defaultapps?registeredAppUser=SnipHDR"; Description: "Choose SnipHDR for Win+Shift+S (opens Settings)"; Flags: postinstall shellexec runasoriginaluser skipifsilent
Filename: "{app}\SnipHDR.exe"; Parameters: "--resident"; Description: "Start SnipHDR now"; Flags: postinstall nowait runasoriginaluser skipifsilent

[UninstallRun]
; Stops SnipHDR and removes everything it registered, so Win+Shift+S goes back to Snipping Tool.
Filename: "{app}\SnipHDR.exe"; Parameters: "--uninstall"; Flags: runhidden waituntilterminated; RunOnceId: "SnipHDRUnregister"
; Removes the certificate trusted for the key helper.
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\uiaccess.ps1"" -Remove"; Flags: runhidden waituntilterminated; RunOnceId: "SnipHDRUiAccess"

[Code]
const
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{6F1C2B7E-4E8A-4C55-9D7B-5A1E0C3F8B21}_is1';

// Already installed? Same version: offer to reinstall. Older: say it will be updated. Newer: warn before going back.
// Settings and the Win+Shift+S choice are kept either way. Silent installs skip the questions.
function InitializeSetup(): Boolean;
var
  Installed: String;
  InstalledVersion, ThisVersion: Int64;
  Answer: Integer;
begin
  Result := True;
  if WizardSilent or not RegQueryStringValue(HKA, UninstallKey, 'DisplayVersion', Installed) then
    exit;

  if not (StrToVersion(Installed, InstalledVersion) and StrToVersion('{#AppVersion}', ThisVersion)) then
    Answer := MsgBox('SnipHDR ' + Installed + ' is already installed.' + #13#10#13#10 +
      'Do you want to replace it with SnipHDR {#AppVersion}? Your settings are kept.', mbConfirmation, MB_YESNO)
  else if ComparePackedVersion(InstalledVersion, ThisVersion) = 0 then
    Answer := MsgBox('SnipHDR {#AppVersion} is already installed.' + #13#10#13#10 +
      'Do you want to reinstall it? Your settings are kept.', mbConfirmation, MB_YESNO)
  else if ComparePackedVersion(InstalledVersion, ThisVersion) < 0 then
  begin
    Answer := MsgBox('SnipHDR ' + Installed + ' is installed. Setup will update it to SnipHDR {#AppVersion}.' + #13#10#13#10 +
      'Your settings and your Win+Shift+S choice are kept. SnipHDR closes while it updates.', mbInformation, MB_OKCANCEL);
    if Answer = IDOK then
      Answer := IDYES;
  end
  else
    Answer := MsgBox('A newer version, SnipHDR ' + Installed + ', is already installed.' + #13#10#13#10 +
      'Do you want to replace it with the older SnipHDR {#AppVersion}?', mbConfirmation, MB_YESNO or MB_DEFBUTTON2);

  Result := Answer = IDYES;
end;

// An upgrade replaces SnipHDR.exe and SnipHdr.Keys.exe, so the tray app and key helper have to stop first (the
// finish page can restart them).
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/f /im SnipHDR.exe /im SnipHdr.Keys.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Result := '';
end;
