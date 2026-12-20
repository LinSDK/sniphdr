# Changelog

## v0.0.6 (2026-12-20)

### Fixed
- **Blocky light areas in Auto HDR games.** Auto HDR lifts a game's light backgrounds to just above (or just below) SDR white. SnipHDR fixes HDR content in 16-pixel squares, and in such areas it couldn't tell squares apart, so some were fixed and others stayed clipped to pure white, a visible patchwork of white and grey blocks. Those squares now join the rest of the game, so the whole game window is fixed alike, including its top rows where they share a square with the title bar. Normal windows next to the game, and the title bar itself, are unaffected.

## v0.0.5 (2026-12-13)

### Fixed
- **Text Extractor (OCR) opens Snipping Tool's Text Extractor.** The overlay's Text Extractor button opened Snipping Tool's overlay in screenshot mode, so selecting text took a screenshot instead. Snipping Tool has no link that opens it in Text Extractor mode, so SnipHDR now opens Snipping Tool's overlay and presses its Text Extractor button for you, through Windows' accessibility interface. It doesn't depend on Snipping Tool's Win+Shift+T shortcut, which PowerToys' Text Extractor also uses.
- **Record opens Snipping Tool's recording overlay** instead of the Snipping Tool app window.
- **Windows' Text Extractor and screen recording shortcuts always go to Snipping Tool.** SnipHDR could have taken them for a normal snip.
- **"Win+Shift+S isn't using SnipHDR" is now a message box**, with a button to open Settings. It was a notification, which is easy to miss and doesn't show at all when notifications are turned off for SnipHDR. Windows can reset this choice after an update, and snips would then quietly be washed out again.

### Changed
- **PrtScn copies to the clipboard only by default**, as in Windows. **PrtScn saves file** in the menu also saves it to `Pictures\Screenshots`, named and announced like a Win+Shift+S snip. (Win+PrtScn always saves, as before.)

### Added
- **Hide tray icon.** SnipHDR keeps running without an icon. Its menu is still there: right-click anywhere in the Win+Shift+S overlay, or open SnipHDR from the Start menu.
- **The menu follows Windows' dark or light mode**, like Windows' own context menus.
- **The installed version** is shown at the bottom of the menu.
- **Collect diagnostics...** in the menu saves a zip with SnipHDR's logs, settings and a system report (Windows and Snipping Tool versions, displays, graphics card, shortcut settings, running apps that also use Print Screen), and shows it in File Explorer. The repository has a matching problem-report form.
- **A message box if Text Extractor can't be switched on**, shown once per run. It would most likely mean a Snipping Tool update changed its overlay.

## v0.0.4 (2026-12-06)

### Fixed
- **Check for updates showed nothing.** Its answer was a Windows notification, which Windows drops without a trace when notifications are turned off for SnipHDR. Update messages are now message boxes: **Check for updates** always answers (newer release, up to date, or GitHub not reachable), and at startup a message box says when a newer release is out, with a button to open its download page.
- **Apply SnipHDR Fix can't be switched on while HDR is off.** With no display in HDR there's nothing to fix, so the item is greyed out until HDR is turned on. Your choice comes back when HDR does.

## v0.0.3 (2026-12-06)

### Fixed
- **Snipping Tool opens again while SnipHDR is switched off** (Apply SnipHDR Fix unticked, or HDR off). SnipHDR passed Win+Shift+S on to Snipping Tool, but from the background, where Windows wouldn't let Snipping Tool's overlay come up. Now SnipHDR hands the shortcut back to the small program Windows starts for it, which opens Snipping Tool directly, as Windows would. The same applies to recording and other Snipping Tool tools.

### Added
- **Update check.** Each time SnipHDR starts (and daily while it runs) it asks GitHub whether a newer release is out. If one is, a notification says so, and the tray menu shows **Download SnipHDR x.y.z...**, which opens its release page; running the new installer updates SnipHDR and keeps your settings. Nothing is downloaded or installed automatically.
- **Check for updates** in the tray menu checks on demand and also says when you're up to date. **Check for updates at startup** (on by default) turns the automatic check off.

## v0.0.2 (2026-12-06)

### Fixed
- **Print Screen with "Use the Print Screen key to open screen capture" on.** Windows took PrtScn and Win+PrtScn before SnipHDR could, so they came out without the HDR fix. SnipHDR now takes all three Print Screen shortcuts with one keyboard hook, and renews the hook whenever that setting changes so it stays first.
- **Print Screen follows that setting.** On, PrtScn opens SnipHDR's snip overlay, the same as Win+Shift+S. Off, it saves the whole screen, as before.
- **Print Screen over games and apps running as administrator** (Genshin Impact, Task Manager). Windows hides keys from normal programs while one of those is in front, so PrtScn and Win+PrtScn came out washed out there. A small key helper, `SnipHdr.Keys.exe`, now catches them with UI Access, which Windows allows for signed programs in Program Files (AutoHotkey's UI Access build works the same way). It has no administrator rights. The installer signs it with a certificate made on your PC and then deletes the certificate's private key; uninstalling removes the certificate. PrtScn and Alt+PrtScn are also registered as hotkeys as a fallback.

### Added
- **Start with Windows** in the tray menu. It's on when installed with the default options.
- **Set default screenshot tool...** in the tray menu. It's always there, and opens Settings at SnipHDR's page to choose the app for Win+Shift+S. It replaces "Make Win+Shift+S use SnipHDR...", which only appeared when SnipHDR wasn't the default.
- **The installer recognises an existing install.** Same version: it asks whether to reinstall. Older: it says it will update it. Newer: it asks before replacing it with an older one. Settings and the Win+Shift+S choice are kept.

## v0.0.1 (2026-12-06)

First release.

### Patch for Snipping Tool's HDR screenshots
- Win+Shift+S, Print Screen, Win+Print Screen and Alt+Print Screen produce correctly coloured screenshots with HDR on, instead of washed-out ones.
- The snip overlay copies Snipping Tool's: Rectangle, Window, Full screen and Freeform modes, a colour picker, and Esc to cancel. Recording and Text Extractor are handed to Snipping Tool.
- Same outputs as Windows: the clipboard (including Win+V history), `Pictures\Screenshots`, and a notification that opens the snip in Snipping Tool's editor.
- SDR content matches an HDR-off screenshot on 99.97% or more of pixels at every SDR brightness setting.
- HDR content (HDR video, HDR photos in browsers) and Auto HDR games are mapped back to SDR. The Auto HDR model adapts to the SDR brightness setting and to HDR calibration.
- The mouse pointer is kept out of snips.
- SnipHDR steps aside when no display has HDR on.

### Save HDR File
- An optional HDR copy of each screenshot, in any combination of:
  - JPEG XR: lossless, an exact copy of the screen
  - AVIF: 10-bit HDR10, lossless coding
  - PNG (HDR): 16-bit, `cICP`-tagged

### Tray icon
- Black (white on a dark taskbar) when off, red when fixing, green when also saving HDR files.

### Installer
- Installs to Program Files. The welcome page explains why: only administrators can change files there.
- Explains what choosing SnipHDR for Win+Shift+S means and how to do it, then opens Settings at SnipHDR's page. SnipHDR appears there under its own name and icon.
- Offers to start SnipHDR with Windows.
- Uninstalling returns every shortcut to Windows, including clearing SnipHDR as the Win+Shift+S app.
- Self-contained: .NET 10.0.14 is included.
