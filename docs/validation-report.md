# SnipHDR validation report

Measured on 2026-12-05.
- **Machine:** AOC U32V5N at 3840×2160 with HDR on, 8 bpc, 125% scaling.
- **Software:** Windows 11 build 26300 and Snipping Tool 11.2608.41.0.

All numbers come from `SnipHdr.Lab ab`. It runs these steps:
1. Shows a test pattern next to a fixed scene: Edge with colour swatches, gradients, two photos and light/dark text, plus an Explorer window.
2. Takes every candidate screenshot with HDR on.
3. Switches HDR off and captures the screen as the reference ("SDR capture").
4. Switches HDR back on.

The test pattern has 256 grey steps, red, green and blue ramps, and 4,096 random colours.

"Exact" means every channel of the pixel is identical. "±1" means every channel is within one 8-bit level. ΔE is mean CIEDE2000.

## Result

SnipHDR's actual output file (`SnipHDR.exe --screenshot`, the same path as every snip) matches the HDR-off screen on 99.97–99.98% of all pixels at every SDR brightness setting. Mean ΔE is 0.00. The test pattern matches 100%.

The remaining 0.02% is content that changed between captures (the taskbar clock, a caret). The acceptance target was at least 95% of pixels, so the target is met.

| Comparison | 80 nits | 200 nits | 280 nits | 480 nits |
|---|---|---|---|---|
| **SnipHDR app file vs SDR capture (whole screen)** | 99.97% exact, 99.99%+ ±1, ΔE 0.00 | 99.98% exact, 99.99%+ ±1, ΔE 0.00 | 99.98% exact, 99.99%+ ±1, ΔE 0.00 | 99.98% exact, 99.99%+ ±1, ΔE 0.00 |
| SnipHDR app file vs expected (test pattern) | 100.00% exact | 100.00% exact | 100.00% exact | 100.00% exact |
| 8-bit Graphics Capture vs SDR capture (whole screen) | 99.97% exact, ΔE 0.00 | 99.98% exact, ΔE 0.00 | 99.98% exact, ΔE 0.00 | 99.98% exact, ΔE 0.00 |
| LUT conversion of the FP16 frame vs SDR capture (whole screen) | 94.98% exact, 96.05% ±1, ΔE 0.06 | 94.98% exact, 96.06% ±1, ΔE 0.06 | 94.96% exact, 96.03% ±1, ΔE 0.06 | 94.98% exact, 96.05% ±1, ΔE 0.06 |
| LUT conversion vs expected (test pattern) | 100.00% exact | 100.00% exact | 100.00% exact | 100.00% exact |
| No correction vs SDR capture (whole screen) | 94.98%* | 59.77% exact, ΔE 4.04 | 59.77% exact, ΔE 5.33 | 59.77% exact, ΔE 7.37 |
| 8-bit Desktop Duplication vs expected (test pattern) | 100.00%* | 0.26% exact, ΔE 14.07 | 0.26% exact, ΔE 17.96 | 0.26% exact, ΔE 22.99 |
| Windows Win+PrtScn vs SDR capture (whole screen) | 99.98% exact, ΔE 0.00 | 99.98% exact, ΔE 0.00 | 99.98% exact, ΔE 0.00 | 99.98% exact, ΔE 0.00 |

\* At 80 nits, SDR white is 1.0 in scRGB, so these rows involve no conversion at all.

Raw results (JSON, captures and difference maps) are in the session scratchpad under `ab\results\`. To regenerate them, run `SnipHdr.Lab ab --label NAME --out DIR --windows-baseline --sniphdr <SnipHDR.exe> [--snipping-tool]` at each brightness. Use `SnipHdr.Lab sdr-white --nits N` to set the brightness.

## Baselines: what Windows does by itself on this build

| Path | vs HDR-off screen | Verdict |
|---|---|---|
| Snipping Tool snip (Win+Shift+S, 280 nits) | 0.2% exact, mean ΔE 7.43 | Wrong. White comes out as 224 and shadows are lifted (32 → 47, 64 → 72): the washed-out look. |
| Win+PrtScn | 99.98% exact | Correct. |
| PrtScn (legacy clipboard copy, `PrintScreenKeyForSnippingEnabled` = 0) | 99.99% exact | Correct. |
| Alt+PrtScn | 100.00% exact | Correct. |

So on build 26300 only Snipping Tool's snips (Win+Shift+S) are wrong. This changed two design decisions:

1. **SnipHDR saves from Windows' own 8-bit rendering.** Every snip now uses a Windows Graphics Capture frame requested as B8G8R8A8, taken at the same moment as the FP16 frame. On an HDR display, Windows renders that frame the way the screen looks with HDR off.
   - That includes translucent system surfaces: Mica title bars, the taskbar, acrylic and window borders. Windows blends these differently in HDR, so no per-pixel conversion can reproduce them. That is why the conversion alone tops out at about 95% on a real desktop.
   - The FP16 frame is still used to show the frozen screen in the overlay, which stays pixel-exact.
   - The exact LUT conversion remains the fallback if the 8-bit capture fails. It is logged as "output converted from HDR".
   - Desktop Duplication asked for 8-bit is *not* a substitute: it is washed out (0.26% exact).
2. **SnipHDR leaves Win+PrtScn and Alt+PrtScn to Windows by default.** Windows already handles them correctly, so taking them over only adds a keyboard hook. The tray menu has "Take over Win+PrtScn" and "Take over Alt+PrtScn" for builds where that changes.
   - PrtScn stays with SnipHDR because the requested behaviour is different: save to Pictures\Screenshots plus clipboard, instead of clipboard only.

## HDR content: Auto HDR games and HDR video (found after the first validation)

The validation above used only SDR content. Genshin Impact running under Auto HDR, in a window next to ordinary windows, showed the following.

- **The flaw.** Windows' 8-bit rendering, which is also what Win+PrtScn saves, renders HDR surfaces *as if SDR white were 80 nits*. It undoes the SDR brightness scale for ordinary windows but not for FP16 swap chains.
  - At 280 nits the game comes out 3.5× too bright.
  - In stock Win+PrtScn files, 61–81% of the game's pixels have a channel at 255.
  - Inside the game, Windows' 8-bit pixels match "converted with scale 1" (61% exact, mean error 1.5 levels). They match the correct scale on only 2%.
- **Mixed screens.** The flaw is per surface, so one screenshot has correct windows next to an over-bright game.
- **The fix (`HdrSurfaceRepair`).** Each pixel is checked against both explanations, using the FP16 frame from the same moment.
  - Votes are pooled into 16-pixel tiles, because games animate between the two captures.
  - Tiles where "unscaled" wins are rebuilt from the FP16 frame with the exact conversion.
  - At the edges of those tiles, each pixel follows its own vote, so window edges stay sharp.
  - Everything else keeps Windows' rendering, so the SDR results above still hold.
- **Matching the game's SDR look.** The reference was Genshin restarted with HDR off on the same screen.
  - Auto HDR leaves shadows alone, lifts mid-tones by about 1.25× and puts SDR white at the display's peak: 418 nits, so 1.49× SDR white at 280 nits.
  - That fits `hdr = sdr + (P − 1)·sdr²`. Rebuilt pixels are passed through its inverse (`ScRgbConverter.UndoAutoHdr`), with `P` = the display's peak (from DXGI) ÷ SDR white.
  - If the peak is unknown, rebuilt pixels use the exact conversion and clip above white.
  - Restarting matters: a game left running when HDR is switched off keeps sending HDR values, so it is no reference.

| Game area vs Genshin restarted with HDR off | Mean ΔE76 | Static grey button (R, G, B bias) |
|---|---|---|
| Windows' 8-bit rendering / Win+PrtScn | 33.5 | +34, +45, +55 |
| Rebuilt, exact conversion (clip) | 9.9 | about +15 |
| **Rebuilt with Auto HDR undone (shipped)** | **7.9** | **0, 0, −1** |

  The remaining ΔE is mostly the game itself: the character's idle pose and particles differ between the two sessions.
- **Measured on the live screen.**
  - Outside the game, the output is 100.0000% identical to Windows' rendering.
  - The repair takes 35–50 ms for a 4K monitor (parallel, Release).
- **Consequence.** Win+PrtScn and Alt+PrtScn are now taken over by default.
- **Not verified.**
  - Other Auto HDR games. The curve was fitted on one game at one brightness setting.
  - Native HDR games and HDR video. There is no SDR truth for these; they get the same curve.
  - Alt+PrtScn's stock behaviour with HDR content.
  - A display with a different peak, or one changed by the HDR Calibration app.
### SDR content inside an HDR surface (browsers)

A browser showing HDR video or images can draw its whole window as one HDR surface, with the page's SDR text and UI inside it. Windows renders the entire window unscaled, so it comes out too bright.

- **The tool.** `tools/SnipHdr.HdrPattern --mode scrgb` reproduces this with known pixels. It is an FP16 swap chain showing the lab test pattern the way DWM encodes SDR content, plus a strip from 1× to 8× SDR white. It runs next to the SDR GDI test pattern.
- **How the repair tells them apart.** SDR content inside an HDR surface lands exactly on the 256 SDR levels, within 0.06 of a level, while Auto HDR output and HDR media mostly don't.
  - Rebuilt 16-pixel tiles where most pixels sit on SDR levels get the exact conversion.
  - So do groups of other tiles that never go above SDR white and touch such tiles: an SDR image the browser has scaled lands between levels but is still SDR.
  - Everything else (Auto HDR games, HDR media) gets the Auto HDR undo.

| Pattern in an HDR surface, SDR rows vs truth | Exact | ±1 |
|---|---|---|
| Windows' 8-bit rendering / Win+PrtScn | 0.28% | 0.43% |
| SnipHDR, Auto HDR undo applied to everything (previous build) | 8.77% | 14.31% |
| **SnipHDR with SDR-level detection** | **99.71%** | **99.85%** |

- **The rest of the screen** stayed 100.0000% identical to Windows' rendering, and the SDR test pattern next to the HDR one was 100% exact.
- **Genshin is unchanged** at ΔE 7.9 against the HDR-off reference: the game's tiles are not taken for SDR.
- **What's left.** The 0.3% is the 16-pixel band where SDR rows meet the HDR strip.
- **Auto HDR on the test pattern.** Windows didn't apply Auto HDR to the 8-bit mode, even with the per-app Auto HDR entry and running borderless full-screen alone. So the Auto HDR curve still comes from Genshin.
- **Real browser (Edge, 2026-12-05).** A page with an HDR10 video (AV1, PQ, BT.2020, mastered at 1000 nits), paused on a bright frame, sat next to canvas swatches with known sRGB values. It ran in a throwaway Edge profile in a normal window.
  - Edge turned its **whole window** into one HDR surface: page, title bar and video. Windows rendered all of it unscaled, so a grey 128 came out as 225 and only 22% of page pixels were right.
  - SnipHDR's grey ramp, colour ramps and all eight fixed colours were exact.
  - 98.6% of the page outside the video matched the exact conversion. The rest is Windows' own 1-pixel window border, which SnipHDR correctly leaves as Windows rendered it, plus video edge pixels.
  - The video (up to 5.4× SDR white, about 1,500 nits) got the HDR conversion.
  - Everything outside Edge stayed 100.0000% identical to Windows' rendering.
  - See `docs/edge-hdr-video-before-after.png` (top: Windows, bottom: SnipHDR).
- **Regression found by the user (Facebook in a browser, 2026-12-05).** Pure-white tiles next to scaled photos were treated as HDR, so white came out light grey in 16-pixel blocks. Now the exact conversion is the default, and a region gets the HDR conversion only when at least 0.1% of its pixels (32 or more) are over 1.05× SDR white. After the fix: the user's retest looks right, the Edge page is 99.5% exact, and Genshin and the pattern are unchanged.
- **Not verified:** Chrome; HDR still images (AVIF/JPEG XL with gain maps); a full-screen video player app.

## Behaviour checks (live, guarded, 2026-12-05)

| Check | Result |
|---|---|
| Win+Shift+S → handler → running app | Passed in 8 ms over the pipe; overlay in front. |
| Win+Shift+S → overlay on screen | 160–215 ms (target under 250 ms), including the first press after start thanks to the start-up warm-up. It was 513 ms before the warm-up. |
| Rectangle snip | Copied as PNG plus CF_DIBV5 (pastes as PNG, DIB and Bitmap); saved as `Screenshot yyyy-MM-dd HHmmss.png`; notification with thumbnail. |
| Notification click link (`ms-screensketch:edit?...&filePath=`) | Opens the snip in Snipping Tool's editor. |
| PrtScn | All screens to clipboard and `Screenshot (N).png`, continuing Explorer's numbering. |
| Win+PrtScn when taken over (tested before it became opt-in) | Swallowed by the hook, Start menu did not open, about 37% dim flash for 0.35 s, numbered file plus clipboard. |
| Alt+PrtScn when taken over (tested before it became opt-in) | Active window's visible frame to the clipboard. |
| HDR switched off | Win+Shift+S forwarded to Snipping Tool's own overlay; taken back when HDR returned. |
| Borderless Graphics Capture | Windows answered "Allowed": no yellow capture border. |
| Colour picker (tested by the user) | Picks copied to the clipboard in HEX and RGB. |

## Not verified

- **Second monitor, and mixed scaling or HDR/SDR mixes.** Only one display is connected. The code composes per monitor, but this is untested.
- **An elevated window (e.g. Task Manager) in front.** Injected test keys can't reach an elevated window, so this needs a manual test. Win+Shift+S goes through Windows' link handler and PrtScn is a registered hotkey, so both should still work.
- **The default-handler watchdog firing.** Testing it would mean changing the protected Win+Shift+S default. The code checks it every 5 s and shows a notification with a link to Settings.
- **Clean uninstall** (`SnipHDR.exe --uninstall`). It was not run, because it removes the Win+Shift+S default, and only the Settings app can restore that.
- **Explorer restart re-adding the tray icon.** The code re-adds it on TaskbarCreated; not exercised.
- **Light theme** for the overlay after the dark-mode tuning.

## Mouse pointer kept out of the snapshot

Under HDR, Windows can draw the pointer into the desktop image that Desktop Duplication returns, so it showed in the
frozen overlay and in regions rebuilt from the HDR frame. The snapshot now comes from Graphics Capture with pointer
capture off (as Snipping Tool's does), with Desktop Duplication only as a fallback; the display's peak brightness is
read from DXGI so the Auto HDR undo still has it.

- Passive comparison: the two capture methods agree on every pixel except content animating between the two grabs
  (taskbar and an app's spinner, bottom 300 rows); peak reported 417.7 nits.
- User test: Win+Shift+S with the pointer over HDR content: no pointer in the overlay or the saved snip.
  Log: capture 108–121 ms, overlay on screen 195–219 ms after the key press.

## ClearType text next to an HDR photo (grey blocks, second case)

On a page of HDR photos in Edge, blocks of body text came out light grey (white 222). ClearType text drawn into the
FP16 surface overshoots SDR white in single channels (measured 1.09, 0.58, 0.26 x SDR white), which counted as HDR
highlights. "Bright" now means luminance above 1.05 x SDR white. Edge tiles of an HDR region also keep page white
(within 0.5% of SDR white, Edge draws it as 1.000, 0.999, 0.999) white, removing a grey strip beside the photo.
Re-run on the captured page: 0 pixels outside the photo differ from the exact conversion (was 96,540 in the text);
the photo is rebuilt with the HDR conversion as before.

## Any SDR brightness, any calibration (Auto HDR model)

At the lowest SDR brightness (80 nits) the two explanations SnipHDR compares are the same conversion, so the
repair was skipped and Auto HDR games came out blown out (as in Windows' own screenshot). Three changes:

- **Detection at 80 nits.** HDR regions are found from their own evidence: mostly off SDR levels, with pixels
  brighter overall than SDR white. Window title bars and borders (listed at capture time) are never rebuilt;
  Windows' translucent title bar otherwise joined the game's region.
- **White measured from the frame.** Auto HDR's target isn't always the peak Windows reports (calibrated to 420:
  game white 422 nits; later Windows reported 1200 while game white was about 1010). SnipHDR now uses the
  99.9th percentile of the HDR regions' brightness, which game UI white sets.
- **A model fitted across settings.** Genshin's UI against the same screen with HDR off, at 80, 120, 200, 280
  and 400 nits, white 420 and ~1000 nits, plus the earlier 280-nit/418-nit pair. Auto HDR lifts shadows by a
  gain that depends on white and the brightness setting (about 2.2-3x at 80 nits, none at 280 nits with 418-nit
  white), then bends highlights up to white: `hdr = a*sdr*(1 + (W/a - 1)*sdr^2)`, `a = clamp(1.6*W^0.2*s^-0.3, 1, W)`.

Mean ΔE against HDR off, Genshin UI (static parts; captures are from different sessions, so some animation remains):

| Setting | Windows (stock) | Previous SnipHDR curve | New model |
|---|---|---|---|
| 80 nits, white 420 | 27.6 | 8.8 | 6.5 |
| 80 nits, white ~1000 | 26.7 | 10.0 | 5.6 |
| 120 nits, white ~1000 | 29.3 | 8.8 | 5.7 |
| 200 nits, white ~1000 | 32.9 | 7.6 | 6.7 |
| 280 nits, white ~1000 | 36.0 | 8.4 | 8.2 |
| 400 nits, white ~1000 | 37.8 | 9.1 | 9.2 |
| 280 nits, white 418 (earlier data) | 33.6 | 7.5 | 7.7 |

Limits: one game; the Game Bar "Auto HDR intensity" slider was at its default; a frame with no white in it
underestimates white (result then stays somewhat too bright, still far better than stock). SDR content is
unaffected by all of this and stays exact. Regression: the HDR photo page still has 0 non-exact pixels outside
the photo.

## Over-white areas in a game (blocks on a white dress)

At 380 nits with the calibration maxed (Windows reports 10,000 nits; game white measured at 2.77x SDR white,
about 1050 nits), tiles made only of pixels above SDR white had no votes (both explanations give 255) and stayed
clipped while the tiles around them were rebuilt: white blocks on the dress, hair and button corners. A pixel
brighter overall than SDR white (luminance) can only be an HDR surface, so it now votes for rebuilding. Confirmed
fixed by the user; earlier captures unchanged (photo page text exact; Genshin at 80 nits identical).

## HDR AVIF ("Also save HDR AVIF")

When the toggle is on and HDR is active, each snip and full-screen capture also saves `<same name>.avif` next to the PNG. The PNG stays the main result. The AVIF is built from the FP16 frame Windows composed, so it keeps light above SDR white.

- **Encoder:** libavif 1.4.2 with libaom, built from the official sources by `native\build.ps1` through vcpkg. `native\ports\libavif` is vcpkg's recipe plus a libjpeg-turbo dependency; the stock recipe fails its own pkg-config check at this baseline.
- **Format:** BT.2020 primaries, PQ transfer, BT.2020 NCL matrix, full range, 10-bit, YUV 4:4:4, MaxCLL/MaxFALL from the pixels.
- **Round trip** (`SnipHdr.Lab avif`), on 4K captures. Every tag came back exactly as written.

| Capture | Quality | Size | Code values within 4 (of 1023) | Worst | Mean light error |
|---|---|---|---|---|---|
| Game at 80 nits (MaxCLL 423) | 90 | 326 KB | 97.7% | 188 | 0.67% |
| Desktop with text | 90 | 353 KB | 95.7% | 160 | 0.71% |
| Desktop with text | 95 | 589 KB | 98.1% | 70 | 0.42% |
| Desktop with text | **98 (default)** | 933 KB | 99.3% | 29 | 0.28% |
| Desktop with text | 100 (lossless) | 2.1 MB | 100% | 1 | 0.07% |

Speed: about 0.2 s to convert and 0.5 s to encode a 4K frame. This happens after the PNG and clipboard are done.

## Save HDR File: JPEG XR, AVIF, HDR PNG (replaces "Also save HDR AVIF")

The tray menu's **Save HDR File** submenu has one tick per format, and a file is saved for each format ticked, next to the SDR PNG.

- **JPEG XR** (`.jxr`): written by Windows' own encoder (WIC), lossless (`ImageQuality` 1.0). It holds the screen's FP16 scRGB pixels exactly as Windows composed them.
- **AVIF** (`.avif`): now lossless. The 10-bit PQ / BT.2020 values are stored as RGB (identity matrix, 4:4:4), so they don't get rounded through YUV.
- **HDR PNG** (`<name> HDR.png`): 16-bit PQ / BT.2020, with a `cICP` chunk (9, 16, 0, 1) and `cLLi`, row filter "Up".

Round trip (`SnipHdr.Lab hdrfiles`) on 4K captures. Every format came back exactly:

| Capture | JPEG XR | AVIF (lossless) | HDR PNG |
|---|---|---|---|
| Game at 80 nits | 8.3 MB, 0.3 s, 100% of FP16 values identical | 3.2 MB, 1.2 s, worst error 0, tags right | 9.8 MB, 0.5 s, worst error 0, cICP and cLLi present |
| Desktop with text | 6.9 MB, 0.2 s, identical | 2.8 MB, 1.0 s, worst error 0 | 7.8 MB, 0.4 s, worst error 0 |

Lossless AVIF with an RGB (identity) matrix may still fail in decoders that only support AV1 Main profile.

### AVIF fix: Photos showed lossless-RGB AVIF red

Windows' AV1 decoder ignores the identity-matrix (RGB) tag. Photos showed the image red, while Edge's decoder read it correctly. Each AVIF variant was decoded through WIC, as Photos does (`SnipHdr.Lab avifwin`), and compared in nits with the original FP16 capture:

| Variant | Size (desktop 4K) | Windows' decode, values within 4% | Mean error | Per-channel bias |
|---|---|---|---|---|
| RGB lossless (identity) | 2.8 MB | 8.9% | 218 nits | R +151, G -262, B -237 (red) |
| **YUV 4:4:4, quality 100 (now the default)** | 2.1 MB | 99.8% | 0.6 nits | under 1 nit |
| YUV 4:4:4, quality 98 | 0.9 MB | 99.1% | 0.8 nits | under 1 nit |
| YUV 4:2:0, quality 100 | 1.2 MB | 97.3% | 1.4 nits | under 1 nit (colour edges up to 1255 nits off) |

YUV 4:4:4 at quality 100 codes the YUV losslessly. libavif reads it back within 1 code value of 1023, the RGB-to-YUV rounding.

HDR PNG appears gray in Photos because Photos ignores `cICP`, and Windows' PNG decoder returns the raw PQ values. Edge and Chrome read the tag.

## Same-moment capture and memory (v0.0.7)

**The report.** A snip of an Auto HDR game showed a character with open eyes over closed ones, a second copy of a hair lock, and hot pink patches on her clothes. The still parts of the scene were fine.

**The cause.** The HDR (FP16) frame and Windows' 8-bit rendering came from two capture sessions, and SnipHDR used the first frame of each. Where the character had moved in between, the 8-bit frame matched neither explanation of the HDR repair, so some 16-pixel squares were rebuilt from one moment and others kept the other moment, with Windows' too-bright colours.

Measured on a 3840x2160 test window, far outside the screen, that shows a new number 60 times a second:

| Capture | Both frames show the same number | Time, median (90%) |
|---|---|---|
| v0.0.6: first frame of each session | 6 of 25 | 102 ms (118 ms) |
| **v0.0.7: frames with the same composition time** | **25 of 25** | 114 ms (134 ms) |
| v0.0.7, 30 new pictures a second | 25 of 25 | 103 ms (153 ms) |
| v0.0.6, still picture | 15 of 15 | 97 ms (110 ms) |
| v0.0.7, still picture | 15 of 15 | 86 ms (97 ms) |

- Frames with the same `SystemRelativeTime` showed the same number in 475 of 475 pairs.
- On a still screen each session delivers one frame and no more, so 50 ms without a new frame also means both are up to date.
- **Simulation.** Two moments of the reported scene, the character moved by 12 pixels: v0.0.6's method left 16,880 wrong pixels (more than 8 levels off). The new fallback, which uses the HDR frame alone, gives the same picture whether or not anything moved.
- Capturing in pairs changes nothing else: for frames of the same moment, the output was byte-identical to v0.0.6's until the fix for white squares below.
- **Real game** (Umamusume under Auto HDR, 3840x2160, which draws a new picture 30 times a second), captured through its own window:
  - Its two captures started about 20 ms apart in v0.0.6, so a new game picture often fell in between. In a test program that only captures, with 2.4 seconds in between, 9 of 18 came out with ghosting (roughly 4,000 to 21,000 pixels more than 16 levels off): the same pink patches and doubled hair, eyes and tail as in the report.
  - One game picture (33 ms) apart is enough: 20 of 20 pairs combined that way had ghosting (median 13,168 wrong pixels). Pairs of the same moment had none, 20 of 20.
  - **v0.0.7 got the same moment in 70 of 70 captures**, 12 of them with the processor kept busy. With the fix below, the last 12 had no wrong pixels at all.
- **Real screen**, whether both pictures show the same screen update (60 a second):

  | In front | v0.0.6's method | v0.0.7 |
  |---|---|---|
  | The desktop | 1 of 10 | **10 of 10** |
  | The game, full-screen | 1 of 12 | **12 of 12** |

- **The installed app** (v0.0.7, game full-screen in front, its character moving): 18 snips with Win+PrtScn, PrtScn and Win+Shift+S. All 18 used two pictures of the same moment, and none had ghosting or white squares.
- **Why v0.0.6 rarely ghosted on this PC.** Seventeen full-screen snips taken with the v0.0.6 app were clean. In the test program, its two captures started about 20 ms apart only when nothing had been done since the previous one (0 of 12 matched). After making a snip's picture, as the app does every time, they started together (10 of 10 matched). So it depended on timing, which can differ from PC to PC. v0.0.7 compares the pictures' own times instead.

**White squares in a game's light areas.** Found in the same captures: 7 to 9 clearly visible 16-pixel squares per picture, and about 12 more that were 8 levels off. Those squares were taken for SDR content inside the game and got the exact conversion, which clips the game's light colours to white. There were three causes:

- One pixel exactly on an SDR level decided a square whose other pixels were all above SDR white. Pixels above SDR white now count against that.
- A light lavender (0.997, 0.998, 1.06 x SDR white) is above white in blue only, so it counted as neither. It now counts as above white. ClearType fringes don't, because their other channels are far below white.
- A flat grey can land exactly on an SDR level (about one in eight does). Small patches entirely inside an HDR region now join it, unless they hold exact SDR white.

| Squares with the wrong conversion | Before | After |
|---|---|---|
| Six captures of the game (32,400 squares each) | 19 to 21 | **0** |

Two 3840x2160 test pages, drawn as a browser draws an HDR surface (ClearType text with fringes, scaled photos, an HDR photo with a white label on it; light and dark), are unchanged outside the HDR photo, and the label stays white.

**Where a selection starts and ends.** In the live test, a script pressed the mouse button and moved the mouse in the same instant. Four of its five selections started one mouse step late (about 165 pixels), because the overlay asked where the pointer was when it handled the click. It now uses the point stored in each mouse message. New tests send a hidden overlay the messages of such a drag while the real pointer is elsewhere. Rectangles, freeform lines and toolbar clicks all use the exact points, also on a monitor to the left of the main one. With the fix installed, five quick drags on the real overlay, in different directions and with the mouse still moving at both ends, gave exactly the intended area each time.

**Memory.** One drawing effect's output was never released, once per redraw of the overlay on an HDR display. Each one kept the overlay's whole graphics device alive.

| Overlay opened and closed on a 3840x2160 HDR picture | Threads | Private memory |
|---|---|---|
| v0.0.6 | +23 each time | +240 MB each time |
| **v0.0.7** | no growth | no growth |

After whole snips (capture, overlay, picture, PNG) the process returns to about 70 MB within 25 seconds (86 MB after the 18 live snips above).
