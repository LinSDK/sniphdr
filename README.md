# SnipHDR

**A patch for Snipping Tool's HDR screenshots.**

With HDR turned on in Windows 11, screenshots from Win+Shift+S come out washed out: white turns grey, shadows lift and colours fade. SnipHDR fixes that. Win+Shift+S, Print Screen, Win+Print Screen and Alt+Print Screen keep working as before, with the same overlay and the same results, but the screenshots look like your screen.

> SnipHDR is a separate app, not a modification. It doesn't change any Windows or Snipping Tool files, and it registers only for your user account. Uninstall it and everything is back to stock. SnipHDR is not made by or affiliated with Microsoft; "Snipping Tool" and "Windows" are Microsoft's trademarks.

![Snipping Tool vs SnipHDR with HDR on](docs/edge-hdr-video-before-after.png)

## Showcase

The same scene in Genshin Impact, screenshotted four ways on a 4K HDR monitor:

| HDR off (what it should look like) | HDR on, no correction |
|---|---|
| ![HDR off](docs/samples/hdr-off.jpg) | ![HDR on, no correction: blown out](docs/samples/no-correction.jpg) |
| **HDR on, Snipping Tool's HDR correction** | **HDR on, SnipHDR** |
| ![Snipping Tool's correction: hazy and pink](docs/samples/snipping-tool.jpg) | ![SnipHDR: matches HDR off](docs/samples/sniphdr.jpg) |

- **No correction:** the HDR frame squeezed into an ordinary image. The sky, the character and the water blow out to white.
- **Snipping Tool's correction:** tone-maps the frame. Nothing blows out, but the whole image turns hazy, pink and low-contrast.
- **SnipHDR:** rebuilds the picture from the HDR frame. The sun, sky, water and character come out as they do with HDR off.

The scene moved slightly between shots. Click an image for a larger view.

## What it does

- **Same shortcuts, same overlay.** Win+Shift+S opens a snipping overlay that copies Snipping Tool's: Rectangle, Window, Full screen and Freeform, plus the colour picker. Esc cancels. Recording and Text Extractor are passed to Snipping Tool.
- **Same results.** Snips go to the clipboard and to `Pictures\Screenshots`, and a notification opens the snip in Snipping Tool's editor. Win+Print Screen saves the whole screen and Alt+Print Screen copies the active window. Print Screen follows Windows' **Use the Print Screen key to open screen capture** setting: on, it opens the snip overlay like Win+Shift+S; off, it copies the whole screen to the clipboard, and also saves it if **PrtScn saves file** is ticked. In the overlay, **Text Extractor** opens Snipping Tool's own Text Extractor (SnipHDR presses its button for you), and **Record** opens Snipping Tool's recording overlay.
- **Correct colours.**
  - Normal (SDR) content comes out the way it looks with HDR off: in testing, 99.97% or more of pixels were identical to an HDR-off screenshot, at every SDR brightness setting.
  - HDR content (HDR video, HDR photos in browsers, games) is mapped back to SDR from the HDR frame.
  - Auto HDR games come out close to HDR-off, though not identical, since Auto HDR isn't exactly reversible.
- **Only when needed.** If no display has HDR on, SnipHDR steps aside and Windows handles every shortcut.
- **Optional HDR files.** Besides the normal PNG, SnipHDR can save the screenshot with its full HDR brightness:

  | Format | File | Notes |
  |---|---|---|
  | JPEG XR | `.jxr` | Exact copy of what Windows drew (16-bit float, lossless). Opens as HDR in the Windows Photos app. The format Xbox Game Bar uses for HDR captures. |
  | AVIF | `.avif` | 10-bit HDR10 (PQ, BT.2020), full colour resolution, lossless coding. Smallest. Photos, Edge and Chrome. |
  | PNG (HDR) | ` HDR.png` | 16-bit HDR10 PNG with a `cICP` tag, lossless. Edge and Chrome. Apps that don't read the tag, including Photos, show it grey. |

  Viewers that don't support HDR (Firefox, most image viewers) show HDR files too dark or grey; that's the viewer, not the file.

### Tray icon

| Icon | Meaning |
|---|---|
| Black (white on a dark taskbar) | Off, or HDR is off: Windows handles every shortcut |
| Red | On: fixing HDR screenshots |
| Green | On, and saving HDR files too |

Right-click the icon for SnipHDR's menu. It follows Windows' dark or light mode.
- **Apply SnipHDR Fix**, to turn it on or off. Greyed out while no display has HDR on, since there's nothing to fix.
- **Save HDR File**, to tick JPEG XR, AVIF and/or PNG (HDR).
- **PrtScn saves file** (off by default): PrtScn also saves the screenshot to `Pictures\Screenshots`, like a Win+Shift+S snip, instead of only copying it. Greyed out while Windows' **Use the Print Screen key to open screen capture** is on, since PrtScn then opens the overlay.
- **Start with Windows**.
- **Hide tray icon**: SnipHDR keeps running without an icon. To reach the menu then, **right-click anywhere in the Win+Shift+S overlay**, or **open SnipHDR from the Start menu**.
- **Set default screenshot tool...**, which opens Settings at SnipHDR's page so you can choose SnipHDR (or Snipping Tool again) for Win+Shift+S.
- **Download SnipHDR x.y.z...**, when a newer release is out. It opens the release page; run the new installer to update.
- **Check for updates**, which checks now and answers in a message box.
- **Check for updates at startup** (on by default): checks each time SnipHDR starts, and daily while it runs, and shows a message box when a newer release is out. A check is one request to GitHub's public release list; SnipHDR sends nothing else and never downloads anything by itself.
- **Collect diagnostics...**: see [Reporting a problem](#reporting-a-problem).
- **Exit**.
- The installed version, at the bottom.

Turning **Apply SnipHDR Fix** off hands every shortcut back to Windows: Win+Shift+S and Print Screen open Snipping Tool, with its own HDR correction.

## Install

1. Download `SnipHDR-<version>-Setup.exe` from the [latest release](https://github.com/LinSDK/sniphdr/releases/latest) and run it. To update later, run the newer installer the same way; it keeps your settings.
   - It installs to Program Files, so Windows asks for administrator approval.
   - SnipHDR sees your screen and responds to Print Screen. Installing it where only administrators can change files means other programs can't swap it out.
   - So that Print Screen also works while a game running as administrator is in front, setup signs SnipHDR's small key helper (`SnipHdr.Keys.exe`) for UI Access with a certificate it creates on your PC, then deletes the certificate's private key so nothing else can be signed with it. AutoHotkey's UI Access build is set up the same way. The helper has no administrator rights; uninstalling removes the certificate.
2. **Choose SnipHDR for Win+Shift+S.** On the last page, leave **Choose SnipHDR for Win+Shift+S** ticked. Settings opens at SnipHDR's page: click the app shown for `ms-screenclip` (Snipping Tool) and pick **SnipHDR**.
3. That's it. SnipHDR starts with Windows unless you untick that option.

### What choosing SnipHDR for Win+Shift+S means

Win+Shift+S doesn't start Snipping Tool directly. Windows opens an `ms-screenclip` link, and whichever app is chosen for that link takes the screenshot. Windows only lets you make that choice yourself, in Settings.

- **When you choose SnipHDR:** Win+Shift+S opens SnipHDR's overlay instead of Snipping Tool's.
- **Still Snipping Tool's:** screen recording, Text Extractor, and everything else while HDR is off or SnipHDR is switched off.
- **Not affected:** Snipping Tool itself isn't changed or removed. The Print Screen keys work through SnipHDR either way. To change the choice later, use **Set default screenshot tool...** in SnipHDR's tray menu.
- **To undo:** pick Snipping Tool again in Settings > Apps > Default apps > SnipHDR, or uninstall SnipHDR.

**Requirements:** Windows 11 (or Windows 10 1903 or later), 64-bit, and an HDR display to make a difference. .NET is included.

**Uninstall:** Settings > Apps > Installed apps > SnipHDR. Uninstalling also clears SnipHDR as the Win+Shift+S app, so Win+Shift+S goes back to Snipping Tool. Your settings and log stay in `%LOCALAPPDATA%\SnipHDR`; delete that folder if you want them gone.

## Known limitations

- Tested on one 4K HDR monitor. Multiple monitors, and mixes of HDR and SDR monitors, should work but haven't been tested yet.
- Auto HDR games come out close to HDR-off, not identical.
- HDR files are saved only for snips entirely on HDR displays.
- Print Screen over apps running as administrator (some games) relies on the key helper. If its signing failed during setup, the log (`%LOCALAPPDATA%\SnipHDRpp.log`) says "Print Screen over administrator windows: off", and those shortcuts go to Windows unfixed while such an app is in front; reinstalling retries.

## Reporting a problem

1. Right-click the SnipHDR icon (or right-click in the Win+Shift+S overlay if the icon is hidden) and choose **Collect diagnostics...**. SnipHDR saves a zip to `%LOCALAPPDATA%\SnipHDR\Diagnostics` and shows it in File Explorer. It has SnipHDR's logs and settings and a `system.txt` with your Windows and Snipping Tool versions, displays (resolution, scaling, HDR, SDR brightness), graphics card, shortcut settings, and which apps that also use Print Screen are running. It has no screenshots.
2. Look inside before sharing: the logs include your Windows user name (in file paths) and the titles of windows you snipped.
3. [Open an issue](https://github.com/LinSDK/sniphdr/issues/new/choose), describe what happened, and attach the zip. For colour problems, attach the screenshot too (and its `.jxr` if **Save HDR File** was on).

## Building from source

The source is laid out like this:

| Folder | Contents |
|---|---|
| `src/SnipHdr.App` | The tray app, overlay and outputs (C#, .NET 10) |
| `src/SnipHdr.Handler` | The tiny native-code program Windows starts for Win+Shift+S |
| `src/SnipHdr.Keys` | The Print Screen key helper (UI Access, native code), for administrator windows |
| `src/SnipHdr.Core` | Colour conversion and HDR repair, unit-tested |
| `src/SnipHdr.Platform` | Screen capture, displays, encoders |
| `native/` | libavif + libaom (built from source via vcpkg) and the AVIF shim |
| `installer/` | Inno Setup script and the release build |
| `tests/`, `tools/` | Unit tests, capture and overlay tests (they use the graphics card; nothing appears on screen); the measurement lab used for the validation report |
| `docs/` | [Validation report](docs/validation-report.md) and comparison images |

You need:
- .NET 10 SDK
- Visual Studio 2022 Build Tools with the C++ workload and vcpkg
- Inno Setup 6, for the installer

Then run:

```powershell
installer\build-release.ps1
```

It builds the native libraries on the first run, then runs the tests, publishes the app and writes `SnipHDR-<version>-Setup.exe` to a `Releases` folder next to the repository (pass `-OutputDir <folder>` to write it elsewhere). The version number lives in `Directory.Build.props`.

## Changelog

See [CHANGELOG.md](CHANGELOG.md).
