# Changelog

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
