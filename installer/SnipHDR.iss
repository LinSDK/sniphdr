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
  #define OutputDir "..\Releases"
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
WelcomeLabel2=This will install SnipHDR {#AppVersion}, a patch for Snipping Tool's HDR screenshots.%n%nWith HDR on, Win+Shift+S, Print Screen, Win+Print Screen and Alt+Print Screen keep working exactly as before, but the screenshots come out with the right colours instead of washed out. SnipHDR doesn't change any Windows or Snipping Tool files, and you can uninstall it at any time.%n%nSnipHDR installs into Program Files, so Windows will ask for administrator approval. SnipHDR sees what's on your screen and responds to Print Screen, so it belongs in a folder only administrators can change, where other programs can't swap out its files.
InfoAfterLabel=Read this to finish setting up SnipHDR.
InfoAfterClickLabel=When you're ready, click Next.

[Tasks]
Name: startup; Description: "Start SnipHDR when I sign in"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\SnipHDR"; Filename: "{app}\SnipHDR.exe"; Parameters: "--resident"; Comment: "HDR-correct screenshots for Win+Shift+S and Print Screen"

[Run]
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

[Code]
// An upgrade replaces SnipHDR.exe, so the running tray app has to stop first (the finish page can restart it).
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/f /im SnipHDR.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Result := '';
end;
