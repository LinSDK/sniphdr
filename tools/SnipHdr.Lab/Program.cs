using System.Diagnostics;
using System.Runtime.InteropServices;
using SnipHdr.Core;
using SnipHdr.Lab;
using SnipHdr.Platform.Capture;
using SnipHdr.Platform.Displays;
using SnipHdr.Platform.Setup;

string command = args.Length > 0 ? args[0] : "help";
switch (command)
{
    case "info":
        Info();
        return 0;
    case "repair":
        return RepairDump(args.Skip(1).ToArray());
    case "dump":
        return Dump(args.Skip(1).ToArray());
    case "residual":        return Residual(args.Skip(1).ToArray());
    case "avifwin":
        return AvifWindows(args.Skip(1).ToArray());
    case "hdrfiles":
        return HdrFilesRoundTrip(args.Skip(1).ToArray());
    case "ab":
        return AbCompare(args.Skip(1).ToArray());
    case "sdr-white":
        return SetSdrWhite(args.Skip(1).ToArray());
    case "register-handler":
        return RegisterHandler(args.Skip(1).ToArray());
    case "unregister-handler":
        ProtocolRegistration.Unregister();
        Console.WriteLine($"Removed. ms-screenclip default is now: {ProtocolRegistration.CurrentDefaultProgId() ?? "(none)"}");
        return 0;
    case "hotkeys":
        HotkeyProbe.Run();
        return 0;
    case "pattern":
        using (new TestPattern(int.TryParse(OptionValue(args, "--x"), out int px) ? px : 200, int.TryParse(OptionValue(args, "--y"), out int py) ? py : 200))
            Thread.Sleep(TimeSpan.FromSeconds(int.TryParse(OptionValue(args, "--seconds"), out int ps) ? ps : 20));
        return 0;
    case "keyhook":
        return KeyHookProbe.Run(int.TryParse(OptionValue(args, "--seconds"), out int seconds) ? seconds : 120);
    default:
        Console.WriteLine("""
            SnipHdr.Lab: measurement tools for the HDR screenshot fix

              info                     List active displays with HDR state and SDR white level.
              residual [--display NAME] [--save]
                                       Capture one display in FP16 and check the composition model.
                                       --save writes the converted SDR image to lab-output\.
              ab [--display NAME]      Show a test pattern, capture with HDR on, switch HDR off, capture
                                       again, switch HDR back on, and report how well they match.
                                       Images and a difference map go to lab-output\.
                 [--label NAME] [--out DIR] [--windows-baseline] [--x X --y Y]
                                       --windows-baseline also presses Win+PrtScn (stock Windows; SnipHDR
                                       must not be running) and scores that file too, then deletes it.
              sdr-white --nits N       Set the SDR content brightness slider (80-480 nits).
              register-handler PATH    Make PATH selectable as the ms-screenclip handler (per user)
                                       and open the Settings page where it can be made the default.
              unregister-handler       Remove that registration; Snipping Tool gets ms-screenclip back.
              hotkeys                  Check which Print Screen shortcuts RegisterHotKey can claim.
              keyhook [--seconds N]    Listen for the Print Screen shortcuts for N seconds (default 120)
                                       and report each press; Win+PrtScn is swallowed by a keyboard hook.
            """);
        return command == "help" ? 0 : 1;
}

static void Info()
{
    foreach (DisplayInfo display in DisplayConfig.GetActiveDisplays())
    {
        PrintDisplay(display);
        if (DesktopDuplication.DescribeOutput(display.GdiDeviceName) is { } output)
            Console.WriteLine($"  DXGI: peak {output.MaxLuminance} nits, full-frame {output.MaxFullFrameLuminance} nits, min {output.MinLuminance} nits, HDR10 signal {output.IsHdr10Signal}");
    }
}

// Offline: writes a dump's FP16 frame (or --region L,T,R,B of it) as each HDR file SnipHDR can save (JPEG XR, AVIF,
// HDR PNG), reads each back, and reports size, time, tags and how exactly the pixels survived.
static int HdrFilesRoundTrip(string[] options)
{
    string dir = OptionValue(options, "--in") ?? throw new ArgumentException("--in DIR");
    string prefix = OptionValue(options, "--display") ?? "DISPLAY1";
    string stem = Path.Combine(OptionValue(options, "--out") ?? dir, OptionValue(options, "--name") ?? prefix);
    var size = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, prefix + "-fp16.json"))).RootElement;
    int fw = size.GetProperty("width").GetInt32(), fh = size.GetProperty("height").GetInt32();
    ReadOnlySpan<ushort> source = MemoryMarshal.Cast<byte, ushort>(File.ReadAllBytes(Path.Combine(dir, prefix + "-fp16.raw")));
    int[] r = (OptionValue(options, "--region") ?? $"0,0,{fw},{fh}").Split(',').Select(int.Parse).ToArray();
    var region = new PixelRect(r[0], r[1], r[2], r[3]);
    int w = region.Width, h = region.Height;

    // The region, opaque, as HdrSnipFile composes it.
    ushort one = BitConverter.HalfToUInt16Bits((Half)1);
    var frame = new ushort[w * h * 4];
    for (int y = 0; y < h; y++)
        source.Slice(((region.Top + y) * fw + region.Left) * 4, w * 4).CopyTo(frame.AsSpan(y * w * 4));
    for (int i = 3; i < frame.Length; i += 4)
        frame[i] = one;
    var whole = PixelRect.FromSize(0, 0, w, h);
    bool ok = true;

    // JPEG XR: must come back bit for bit.
    var timer = Stopwatch.StartNew();
    SnipHdr.Platform.Output.HdrJxr.Write(stem + ".jxr", frame, w, h);
    long jxrMs = timer.ElapsedMilliseconds;
    var jxr = SnipHdr.Platform.Output.HdrJxr.Read(stem + ".jxr");
    long same = 0;
    for (int i = 0; i < frame.Length; i++)
        if (jxr.RgbaHalf[i] == frame[i]) same++;
    bool jxrOk = jxr.Width == w && jxr.Height == h && same == frame.Length;
    ok &= jxrOk;
    Console.WriteLine($"JPEG XR: {new FileInfo(stem + ".jxr").Length / 1024:N0} KB in {jxrMs} ms, stored as {jxr.StoredFormat}, " +
        $"{100.0 * same / frame.Length:0.0000}% of FP16 values identical -> {(jxrOk ? "OK" : "NOT EXACT")}");

    // AVIF (YUV 4:4:4, quality 100): 10-bit PQ / BT.2020 codes back within 1 (RGB to YUV rounding), tagged right.
    timer.Restart();
    Hdr10Pixels.Result ten = Hdr10Pixels.FromScRgb(frame, w, whole, bits: 10);
    byte[] avif = SnipHdr.Platform.Output.HdrAvif.Encode(ten);
    long avifMs = timer.ElapsedMilliseconds;
    File.WriteAllBytes(stem + ".avif", avif);
    var d = SnipHdr.Platform.Output.HdrAvif.Decode(avif);
    int avifWorst = ten.Rgb.Select((v, i) => Math.Abs(v - d.Rgb[i])).Max();
    bool avifOk = avifWorst <= 1 && d.Depth == 10 && d.Primaries == 9 && d.Transfer == 16 && d.Matrix == 9 && d.FullRange
        && d.YuvFormat == 1 && d.MaxCll == ten.MaxCll && d.MaxFall == ten.MaxFall;
    ok &= avifOk;
    Console.WriteLine($"AVIF: {avif.Length / 1024:N0} KB in {avifMs} ms, depth {d.Depth}, primaries {d.Primaries}, transfer {d.Transfer}, " +
        $"matrix {d.Matrix} (9 = BT.2020), full range {d.FullRange}, 4:4:4 {d.YuvFormat == 1}, MaxCLL {d.MaxCll}, MaxFALL {d.MaxFall}, worst code error {avifWorst} -> {(avifOk ? "OK" : "WRONG")}");

    // HDR PNG: 16-bit codes must come back exactly (read by Windows' decoder), with cICP and cLLi present.
    timer.Restart();
    Hdr10Pixels.Result sixteen = Hdr10Pixels.FromScRgb(frame, w, whole, bits: 16);
    byte[] png = PngEncoder.EncodeHdr(sixteen);
    long pngMs = timer.ElapsedMilliseconds;
    File.WriteAllBytes(stem + " HDR.png", png);
    string text = System.Text.Encoding.Latin1.GetString(png, 0, Math.Min(png.Length, 200));
    using var wic = new Vortice.WIC.IWICImagingFactory();
    using var decoder = wic.CreateDecoderFromFileName(stem + " HDR.png");
    using var pngFrame = decoder.GetFrame(0);
    var back = new ushort[w * h * 3];
    unsafe
    {
        fixed (ushort* p = back)
            pngFrame.CopyPixels((uint)(w * 6), (uint)(back.Length * 2), (nint)p);
    }
    int pngWorst = sixteen.Rgb.Select((v, i) => Math.Abs(v - back[i])).Max();
    bool pngOk = pngWorst == 0 && text.Contains("cICP") && text.Contains("cLLi") && pngFrame.PixelFormat == Vortice.WIC.PixelFormat.Format48bppRGB;
    ok &= pngOk;
    Console.WriteLine($"PNG: {png.Length / 1024:N0} KB in {pngMs} ms, cICP {text.Contains("cICP")}, cLLi {text.Contains("cLLi")}, worst code error {pngWorst} -> {(pngOk ? "OK" : "WRONG")}");
    return ok ? 0 : 1;
}

// Offline: encodes a dump as each AVIF variant and decodes it with Windows' own decoder (WIC + AV1 extension, what
// Photos uses), comparing against the code values written. Shows which variants Windows reads correctly.
static int AvifWindows(string[] options)
{
    string dir = OptionValue(options, "--in") ?? throw new ArgumentException("--in DIR");
    string prefix = OptionValue(options, "--display") ?? "DISPLAY1";
    string stem = Path.Combine(OptionValue(options, "--out") ?? dir, OptionValue(options, "--name") ?? prefix);
    var size = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, prefix + "-fp16.json"))).RootElement;
    int w = size.GetProperty("width").GetInt32(), h = size.GetProperty("height").GetInt32();
    var source = MemoryMarshal.Cast<byte, ushort>(File.ReadAllBytes(Path.Combine(dir, prefix + "-fp16.raw"))).ToArray();
    Hdr10Pixels.Result ten = Hdr10Pixels.FromScRgb(source, w, PixelRect.FromSize(0, 0, w, h), bits: 10);
    using var wic = new Vortice.WIC.IWICImagingFactory();
    foreach ((string name, SnipHdr.Platform.Output.HdrAvif.Layout layout, int quality) in new[]
    {
        ("rgb-lossless", SnipHdr.Platform.Output.HdrAvif.Layout.Rgb, 100),
        ("yuv444-q100", SnipHdr.Platform.Output.HdrAvif.Layout.Yuv444, 100),
        ("yuv444-q98", SnipHdr.Platform.Output.HdrAvif.Layout.Yuv444, 98),
        ("yuv420-q100", SnipHdr.Platform.Output.HdrAvif.Layout.Yuv420, 100),
        ("yuv420-q98", SnipHdr.Platform.Output.HdrAvif.Layout.Yuv420, 98),
    })
    {
        string path = $"{stem}-{name}.avif";
        byte[] file = SnipHdr.Platform.Output.HdrAvif.Encode(ten, quality, layout);
        File.WriteAllBytes(path, file);
        try
        {
            using var decoder = wic.CreateDecoderFromFileName(path);
            using var frame = decoder.GetFrame(0);
            Guid stored = frame.PixelFormat;
            using var converter = wic.CreateFormatConverter();
            converter.Initialize(frame, Vortice.WIC.PixelFormat.Format64bppRGBAHalf, Vortice.WIC.BitmapDitherType.None, null, 0, Vortice.WIC.BitmapPaletteType.Custom);
            var back = new ushort[w * h * 4];
            unsafe
            {
                fixed (ushort* p = back)
                    converter.CopyPixels((uint)(w * 8), (uint)(back.Length * 2), (nint)p);
            }

            double sum = 0;
            int worst = 0;
            long within4 = 0;
            var channelBias = new double[3];
            // In nits, against the screen's own FP16 values (BT.709 scRGB); "within 4" = within 4% (or 1 nit for darks).
            long n = 0;
            for (int i = 0; i < back.Length; i++)
            {
                if (i % 4 == 3) continue;
                double want = Math.Max(0, (double)BitConverter.UInt16BitsToHalf(source[i]) * 80), got = (double)BitConverter.UInt16BitsToHalf(back[i]) * 80;
                double diff = got - want;
                sum += Math.Abs(diff);
                worst = Math.Max(worst, (int)Math.Abs(diff));
                if (Math.Abs(diff) <= Math.Max(1, want * 0.04)) within4++;
                channelBias[i % 4] += diff;
                n++;
            }

            Console.WriteLine($"{name,-13} {file.Length / 1024,6:N0} KB  Windows reads {stored}: mean error {sum / n:0.0} nits, " +
                $"{100.0 * within4 / n:0.0}% within 4%, worst {worst} nits, bias R {channelBias[0] / (n / 3):+0.0;-0.0} G {channelBias[1] / (n / 3):+0.0;-0.0} B {channelBias[2] / (n / 3):+0.0;-0.0} nits");
        }
        catch (Exception e)
        {
            Console.WriteLine($"{name,-13} {file.Length / 1024,6:N0} KB  Windows can't read it: {e.Message.Split('\n')[0]}");
        }
    }

    return 0;
}

// Offline: applies the HDR-surface repair to a dump (DISPLAY1-fp16 + DISPLAY1-wgc8) and writes repaired.png and timing.
static int RepairDump(string[] options)
{
    string dir = OptionValue(options, "--in") ?? throw new ArgumentException("--in DIR");
    double scale = double.Parse(OptionValue(options, "--scale") ?? "3.5", System.Globalization.CultureInfo.InvariantCulture);
    // --peak auto (default): white measured from the HDR regions, as the app does; --peak N: fixed; none: clip.
    string peakText = OptionValue(options, "--peak") ?? "auto";
    string prefix = OptionValue(options, "--display") ?? "DISPLAY1";
    var size = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, prefix + "-fp16.json"))).RootElement;
    int w = size.GetProperty("width").GetInt32(), h = size.GetProperty("height").GetInt32();
    byte[] half = File.ReadAllBytes(Path.Combine(dir, prefix + "-fp16.raw"));
    byte[] bgra = File.ReadAllBytes(Path.Combine(dir, prefix + "-wgc8.raw"));
    var scaled = new ScRgbConverter(scale);
    var unscaled = new ScRgbConverter(1.0);
    // --sdr-only L,T,R,B[;L,T,R,B...]: areas never rebuilt (window frames), in frame pixels.
    PixelRect[] sdrOnly = (OptionValue(options, "--sdr-only") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)
        .Select(r => r.Split(',').Select(int.Parse).ToArray()).Select(v => new PixelRect(v[0], v[1], v[2], v[3])).ToArray();
    Func<double, ScRgbConverter> output = peakText switch
    {
        "auto" => white => new ScRgbConverter(scale, hdrWhite: white),
        "none" => _ => scaled,
        _ => _ => new ScRgbConverter(scale, hdrWhite: double.Parse(peakText, System.Globalization.CultureInfo.InvariantCulture)),
    };
    // --alone: from the FP16 frame only, as the app does without an 8-bit frame of the same moment.
    var timer = Stopwatch.StartNew();
    int rebuilt;
    double? white;
    if (options.Contains("--alone"))
        bgra = HdrSurfaceRepair.ConvertAlone(MemoryMarshal.Cast<byte, ushort>(half), w, h, scaled, output, out white, out rebuilt, sdrOnly);
    else
        rebuilt = HdrSurfaceRepair.Apply(MemoryMarshal.Cast<byte, ushort>(half), bgra, w, h, scaled, unscaled, output, out white, sdrOnly);
    Console.WriteLine($"rebuilt {rebuilt:N0} of {(long)w * h:N0} pixels ({100.0 * rebuilt / ((long)w * h):0.00}%) in {timer.ElapsedMilliseconds} ms, white {peakText} (measured {white:0.##}x SDR white)");
    string name = OptionValue(options, "--name") ?? "repaired";
    File.WriteAllBytes(Path.Combine(dir, name + ".png"), PngEncoder.EncodeBgra(w, h, bgra));
    File.WriteAllBytes(Path.Combine(dir, name + ".raw"), bgra);
    return 0;
}

// Passive: writes raw frames (no input is sent). Monitor: DDA FP16 + Windows' 8-bit Graphics Capture.
// With --process NAME, also that process's main window via Graphics Capture, FP16 and 8-bit.
static int Dump(string[] options)
{
    string outDir = OptionValue(options, "--out") ?? Path.Combine(Environment.CurrentDirectory, "dump");
    Directory.CreateDirectory(outDir);
    void Save(string name, CapturedFrame f)
    {
        File.WriteAllBytes(Path.Combine(outDir, name + ".raw"), f.Pixels);
        File.WriteAllText(Path.Combine(outDir, name + ".json"),
            $"{{\"width\":{f.Width},\"height\":{f.Height},\"format\":\"{f.Format}\",\"left\":{f.Left},\"top\":{f.Top}}}");
        Console.WriteLine($"{name}: {f.Width}x{f.Height} {f.Format}");
    }

    foreach (MonitorCapture m in ScreenSnapshot.CaptureAll(false, Console.WriteLine))
    {
        string id = m.Monitor.GdiDeviceName.Replace("\\", "").Replace(".", "");
        Console.WriteLine($"{id}: SDR white scale {m.SdrWhiteScale:0.###}");
        Save($"{id}-fp16", m.Frame);
        Console.WriteLine($"{id}: frame from {m.Method}, peak {m.Frame.Output.MaxLuminance} nits");
        try
        {
            // Desktop Duplication right after, to compare: differences should be only the pointer and anything moving.
            CapturedFrame dda = DesktopDuplication.Capture(m.Monitor.GdiDeviceName, TimeSpan.FromSeconds(2));
            Save($"{id}-dda", dda);
            if (dda.Format == m.Frame.Format && dda.Width == m.Frame.Width && dda.Height == m.Frame.Height)
            {
                int bpp = dda.BytesPerPixel, w = dda.Width, differ = 0, minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
                for (int p = 0; p < w * dda.Height; p++)
                {
                    if (dda.Pixels.AsSpan(p * bpp, bpp - bpp / 4).SequenceEqual(m.Frame.Pixels.AsSpan(p * bpp, bpp - bpp / 4)))
                        continue;
                    differ++;
                    int x = p % w, y = p / w;
                    minX = Math.Min(minX, x); maxX = Math.Max(maxX, x); minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
                }

                Console.WriteLine($"{id}: Desktop Duplication differs on {differ:N0} pixels" + (differ > 0 ? $", within x {minX}-{maxX}, y {minY}-{maxY}" : ""));
            }
        }
        catch (Exception e)
        {
            Console.WriteLine($"{id}: Desktop Duplication comparison failed: {e.Message}");
        }

        if (m.SdrFrame is { } sdr)
            Save($"{id}-wgc8", sdr);
        var timer = Stopwatch.StartNew();
        MonitorImage image = m.ToMonitorImage();
        Console.WriteLine($"{id}: app output made in {timer.ElapsedMilliseconds} ms, {m.RepairedPixels:N0} HDR pixels rebuilt, measured white {m.HdrWhite:0.###}x SDR white (display reports {m.HdrPeak:0.###}x)");
        if (!image.IsHalfFloat)
            File.WriteAllBytes(Path.Combine(outDir, $"{id}-app.png"), PngEncoder.EncodeBgra(m.Frame.Width, m.Frame.Height, image.Pixels));
    }

    if (OptionValue(options, "--process") is { } process)
    {
        Process p = Process.GetProcessesByName(process).First(x => x.MainWindowHandle != IntPtr.Zero);
        CapturedPair pair = GraphicsCapture.CaptureWindowPair(p.MainWindowHandle, TimeSpan.FromSeconds(3));
        Save("window-fp16", pair.Hdr);
        if (pair.Sdr is { } windowSdr)
            Save("window-bgra8", windowSdr);
        Console.WriteLine($"window: both frames show the same moment: {pair.SameMoment}");
    }

    return 0;
}

static int Residual(string[] options)
{
    IReadOnlyList<DisplayInfo> displays = DisplayConfig.GetActiveDisplays();
    string? name = OptionValue(options, "--display");
    DisplayInfo? display = name is null
        ? displays.FirstOrDefault(d => d.IsHdrActive) ?? displays.FirstOrDefault()
        : displays.FirstOrDefault(d => string.Equals(d.GdiDeviceName, name, StringComparison.OrdinalIgnoreCase));
    if (display is null)
    {
        Console.Error.WriteLine(name is null ? "No active displays." : $"No active display named {name}.");
        return 1;
    }

    PrintDisplay(display);

    var timer = Stopwatch.StartNew();
    CapturedFrame frame = DesktopDuplication.Capture(display.GdiDeviceName, TimeSpan.FromSeconds(2));
    Console.WriteLine($"Captured {frame.Width}x{frame.Height} {frame.Format} in {timer.ElapsedMilliseconds} ms " +
        $"(DXGI: HDR10 signal={frame.Output.IsHdr10Signal}, {frame.Output.BitsPerColor} bpc, " +
        $"max {frame.Output.MaxLuminance:0} nits, full-frame {frame.Output.MaxFullFrameLuminance:0} nits)");

    if (frame.Format != CapturePixelFormat.RgbaHalf)
    {
        Console.WriteLine("The desktop came back as 8-bit, so this display is not composing in HDR. Nothing to check.");
        return 0;
    }

    double scale = display.SdrWhiteScale;
    ChannelHistogram histogram = ResidualAnalysis.Collect(frame, scale);
    long total = (long)frame.Width * frame.Height;
    Console.WriteLine();
    Console.WriteLine($"Pixels: {total:N0}  SDR range: {Percent(histogram.SdrPixels, total)}  " +
        $"above SDR white (HDR content): {Percent(histogram.AboveWhitePixels, total)}  " +
        $"negative (wide gamut): {Percent(histogram.NegativePixels, total)}  NaN: {histogram.NanPixels:N0}");
    Console.WriteLine();
    Console.WriteLine("Leftover after undoing each model, on channels that aren't pure black or white.");
    Console.WriteLine("A correct model puts nearly everything within 0.05 of a whole 8-bit level; chance alone gives about 10%.");
    Console.WriteLine();
    Console.WriteLine($"{"Model",-44} {"samples",12} {"values",7} {"<=0.05",8} {"<=0.10",8} {"<=0.25",8} {"mean",7}");

    PrintFit($"piecewise sRGB, s = {scale:0.###} (Windows setting)",
        ResidualAnalysis.Evaluate(histogram, scale, TransferFunction.SrgbPiecewise));
    ModelFit bestSrgb = ResidualAnalysis.BestScale(histogram, scale, TransferFunction.SrgbPiecewise);
    PrintFit($"piecewise sRGB, best-fit s = {bestSrgb.Scale:0.####}", bestSrgb);
    PrintFit($"gamma 2.2, s = {scale:0.###}",
        ResidualAnalysis.Evaluate(histogram, scale, TransferFunction.Gamma22));
    ModelFit bestGamma = ResidualAnalysis.BestScale(histogram, scale, TransferFunction.Gamma22);
    PrintFit($"gamma 2.2, best-fit s = {bestGamma.Scale:0.####}", bestGamma);

    if (options.Contains("--save"))
    {
        var converter = new ScRgbConverter(scale);
        var bgra = new byte[frame.Width * frame.Height * 4];
        converter.ConvertPixels(MemoryMarshal.Cast<byte, ushort>(frame.Pixels), bgra);

        string directory = Path.Combine(FindRepoRoot(), "lab-output");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, $"residual-{DateTime.Now:yyyyMMdd-HHmmss}-converted.png");
        PngEncoder.WriteBgra(path, frame.Width, frame.Height, bgra);
        Console.WriteLine();
        Console.WriteLine($"Converted screenshot: {path}");
    }

    return 0;
}

static int AbCompare(string[] options)
{
    string? name = OptionValue(options, "--display");
    DisplayInfo? display = DisplayConfig.GetActiveDisplays()
        .FirstOrDefault(d => name is null ? d.IsHdrActive : string.Equals(d.GdiDeviceName, name, StringComparison.OrdinalIgnoreCase));
    if (display is null || !display.IsHdrActive)
    {
        Console.Error.WriteLine("Needs a display with HDR turned on.");
        return 1;
    }

    string label = OptionValue(options, "--label") ?? "run";
    bool windowsBaseline = options.Contains("--windows-baseline");
    PrintDisplay(display);
    CapturedFrame hdr, sdr;
    byte[] expected;
    byte[]? stock = null;
    CapturedFrame? dda8 = null, wgc8 = null;
    (byte[] Pixels, int Width, int Height)? snippingTool = null;
    byte[]? snipHdrFile = null;
    int patternX, patternY;
    using (var pattern = new TestPattern(int.TryParse(OptionValue(options, "--x"), out int px) ? px : 200,
               int.TryParse(OptionValue(options, "--y"), out int py) ? py : 200))
    {
        Thread.Sleep(1000);
        expected = pattern.Pixels;
        hdr = DesktopDuplication.Capture(display.GdiDeviceName, TimeSpan.FromSeconds(2));
        patternX = pattern.Left - hdr.Left;
        patternY = pattern.Top - hdr.Top;
        Console.WriteLine($"HDR capture: {hdr.Format}");
        // What Windows itself gives an app that asks for 8-bit on an HDR display.
        try { dda8 = DesktopDuplication.Capture(display.GdiDeviceName, TimeSpan.FromSeconds(2), eightBitOnly: true); }
        catch (Exception e) { Console.WriteLine($"8-bit duplication failed: {e.Message}"); }
        try
        {
            MonitorInfo monitor = Monitors.GetAll().First(m => m.GdiDeviceName == display.GdiDeviceName);
            wgc8 = GraphicsCapture.Capture(monitor.Handle, monitor.GdiDeviceName, monitor.Bounds.Left, monitor.Bounds.Top, false, TimeSpan.FromSeconds(2));
        }
        catch (Exception e) { Console.WriteLine($"8-bit Graphics Capture failed: {e.Message}"); }
        if (OptionValue(options, "--sniphdr") is { } snipHdrExe)
        {
            snipHdrFile = StockScreenshot.SnipHdr(snipHdrExe, hdr.Width, hdr.Height);
            Console.WriteLine(snipHdrFile is null ? "SnipHDR --screenshot: no file" : "SnipHDR --screenshot: captured");
        }

        if (options.Contains("--snipping-tool"))
        {
            snippingTool = StockScreenshot.SnippingTool(hdr.Width, hdr.Height);
            Console.WriteLine(snippingTool is { } st ? $"Snipping Tool snip: {st.Width}x{st.Height}" : "Snipping Tool snip: none");
        }

        if (windowsBaseline)
        {
            stock = StockScreenshot.Take(hdr.Width, hdr.Height);
            Console.WriteLine(stock is null ? "Windows' Win+PrtScn: no file appeared" : "Windows' Win+PrtScn: captured");
        }

        try
        {
            Console.WriteLine("Switching HDR off...");
            DisplayConfig.SetHdr(display.GdiDeviceName, false, TimeSpan.FromSeconds(15));
            Thread.Sleep(3000); // let apps and DWM re-render in SDR
            sdr = DesktopDuplication.Capture(display.GdiDeviceName, TimeSpan.FromSeconds(2));
            Console.WriteLine($"SDR capture: {sdr.Format}");
        }
        finally
        {
            Console.WriteLine("Switching HDR back on...");
            DisplayConfig.SetHdr(display.GdiDeviceName, true, TimeSpan.FromSeconds(15));
        }
    }

    if (hdr.Format != CapturePixelFormat.RgbaHalf || sdr.Format != CapturePixelFormat.Bgra8
        || hdr.Width != sdr.Width || hdr.Height != sdr.Height)
    {
        Console.Error.WriteLine("Captures are not an FP16/8-bit pair of the same size; cannot compare.");
        return 1;
    }

    ReadOnlySpan<ushort> half = MemoryMarshal.Cast<byte, ushort>(hdr.Pixels);
    var corrected = new byte[sdr.Pixels.Length];
    new ScRgbConverter(display.SdrWhiteScale).ConvertPixels(half, corrected);
    var uncorrected = new byte[sdr.Pixels.Length];
    new ScRgbConverter(1.0).ConvertPixels(half, uncorrected);

    int stride = sdr.Stride, w = TestPattern.Width, h = TestPattern.Height;
    var rows = new List<(string Name, MatchResult Result)>
    {
        ("pattern: SDR capture vs expected", MatchMetrics.Compare(sdr.Pixels, stride, patternX, patternY, expected, w * 4, 0, 0, w, h)),
        ("pattern: LUT conversion vs expected", MatchMetrics.Compare(corrected, stride, patternX, patternY, expected, w * 4, 0, 0, w, h)),
        ("pattern: LUT conversion vs SDR capture", MatchMetrics.Compare(corrected, stride, patternX, patternY, sdr.Pixels, stride, patternX, patternY, w, h)),
        ("screen: LUT conversion vs SDR capture", MatchMetrics.Compare(corrected, stride, 0, 0, sdr.Pixels, stride, 0, 0, sdr.Width, sdr.Height)),
        ("screen: no correction vs SDR capture", MatchMetrics.Compare(uncorrected, stride, 0, 0, sdr.Pixels, stride, 0, 0, sdr.Width, sdr.Height)),
    };
    foreach ((string what, CapturedFrame? frame) in new[] { ("8-bit duplication", dda8), ("8-bit Graphics Capture", wgc8) })
    {
        if (frame is { Format: CapturePixelFormat.Bgra8 } f && f.Width == sdr.Width && f.Height == sdr.Height)
        {
            rows.Add(($"pattern: {what} vs expected", MatchMetrics.Compare(f.Pixels, f.Stride, patternX, patternY, expected, w * 4, 0, 0, w, h)));
            rows.Add(($"screen: {what} vs SDR capture", MatchMetrics.Compare(f.Pixels, f.Stride, 0, 0, sdr.Pixels, stride, 0, 0, sdr.Width, sdr.Height)));
        }
    }

    if (snipHdrFile is not null)
    {
        rows.Add(("pattern: SnipHDR app file vs expected", MatchMetrics.Compare(snipHdrFile, stride, patternX, patternY, expected, w * 4, 0, 0, w, h)));
        rows.Add(("screen: SnipHDR app file vs SDR capture", MatchMetrics.Compare(snipHdrFile, stride, 0, 0, sdr.Pixels, stride, 0, 0, sdr.Width, sdr.Height)));
    }

    if (snippingTool is { } snip)
    {
        // The dragged rectangle starts near the screen corner; find its exact placement on a small patch of the
        // test pattern (cheap), then score the whole overlap once.
        (double bestExact, int bx, int by) = (-1, 0, 0);
        for (int dy = 0; dy <= 6; dy++)
            for (int dx = 0; dx <= 6; dx++)
            {
                int sx = patternX + 16, sy = patternY + 16; // screen position of the patch
                if (sx - dx < 0 || sy - dy < 0) continue;
                MatchResult r = MatchMetrics.Compare(snip.Pixels, snip.Width * 4, sx - dx, sy - dy, sdr.Pixels, stride, sx, sy, 256, 256);
                if (r.Within2 > bestExact) (bestExact, bx, by) = (r.Within2, dx, dy);
            }

        int compareW = Math.Min(snip.Width, sdr.Width - bx), compareH = Math.Min(snip.Height, sdr.Height - by);
        MatchResult best = MatchMetrics.Compare(snip.Pixels, snip.Width * 4, 0, 0, sdr.Pixels, stride, bx, by, compareW, compareH);
        Console.WriteLine($"Snipping Tool snip placed at offset {bx},{by}");
        rows.Add(("screen: Snipping Tool snip vs SDR capture", best));
        PngEncoder.WriteBgra(Path.Combine(OptionValue(options, "--out") ?? Path.Combine(FindRepoRoot(), "lab-output"), $"ab-{label}-snippingtool.png"), snip.Width, snip.Height, snip.Pixels);
    }

    if (stock is not null)
    {
        rows.Add(("pattern: Windows Win+PrtScn vs expected", MatchMetrics.Compare(stock, stride, patternX, patternY, expected, w * 4, 0, 0, w, h)));
        rows.Add(("screen: Windows Win+PrtScn vs SDR capture", MatchMetrics.Compare(stock, stride, 0, 0, sdr.Pixels, stride, 0, 0, sdr.Width, sdr.Height)));
    }

    Console.WriteLine();
    Console.WriteLine($"{"Comparison",-46} {"exact",7} {"±1",7} {"±2",7} {"ΔE<1",7} {"meanΔE",7} {"maxΔE",7}");
    foreach ((string rowName, MatchResult result) in rows)
        PrintMatch(rowName, result);

    string directory = OptionValue(options, "--out") ?? Path.Combine(FindRepoRoot(), "lab-output");
    Directory.CreateDirectory(directory);
    string stem = Path.Combine(directory, $"ab-{label}");
    PngEncoder.WriteBgra(stem + "-sdr.png", sdr.Width, sdr.Height, sdr.Pixels);
    PngEncoder.WriteBgra(stem + "-converted.png", sdr.Width, sdr.Height, corrected);
    PngEncoder.WriteBgra(stem + "-diff.png", sdr.Width, sdr.Height, DiffMap(corrected, sdr.Pixels));
    if (stock is not null)
    {
        PngEncoder.WriteBgra(stem + "-windows.png", sdr.Width, sdr.Height, stock);
        PngEncoder.WriteBgra(stem + "-windows-diff.png", sdr.Width, sdr.Height, DiffMap(stock, sdr.Pixels));
    }

    var json = new System.Text.StringBuilder();
    json.Append($"{{\"label\":\"{label}\",\"display\":\"{display.FriendlyName}\",\"sdrWhiteNits\":{display.SdrWhiteNits:0.#},\"rows\":[");
    json.AppendJoin(",", rows.Select(r => System.FormattableString.Invariant(
        $"{{\"name\":\"{r.Name}\",\"pixels\":{r.Result.Pixels},\"exact\":{r.Result.Exact:0.######},\"within1\":{r.Result.Within1:0.######},\"within2\":{r.Result.Within2:0.######},\"deUnder1\":{r.Result.DeltaEUnder1:0.######},\"meanDe\":{r.Result.MeanDeltaE:0.####},\"maxDe\":{r.Result.MaxDeltaE:0.##}}}")));
    json.Append("]}");
    File.WriteAllText(stem + ".json", json.ToString());
    Console.WriteLine();
    Console.WriteLine($"Results: {stem}.json and {stem}-*.png  (diff: gray = identical, yellow = 1-2 levels, red = more)");
    return 0;
}

static int SetSdrWhite(string[] options)
{
    string? name = OptionValue(options, "--display");
    DisplayInfo? display = DisplayConfig.GetActiveDisplays()
        .FirstOrDefault(d => name is null ? d.IsHdrActive : string.Equals(d.GdiDeviceName, name, StringComparison.OrdinalIgnoreCase));
    if (display is null || !double.TryParse(OptionValue(options, "--nits"), System.Globalization.CultureInfo.InvariantCulture, out double nits))
    {
        Console.Error.WriteLine("Usage: sdr-white --nits N [--display NAME] (needs an HDR display)");
        return 1;
    }

    DisplayConfig.SetSdrWhiteNits(display.GdiDeviceName, nits, TimeSpan.FromSeconds(10));
    PrintDisplay(DisplayConfig.GetActiveDisplays().First(d => d.GdiDeviceName == display.GdiDeviceName));
    return 0;
}

static int RegisterHandler(string[] options)
{
    if (options.Length == 0 || !File.Exists(options[0]))
    {
        Console.Error.WriteLine("Give the full path of the handler exe.");
        return 1;
    }

    ProtocolRegistration.Register(Path.GetFullPath(options[0]));
    Console.WriteLine($"Registered. Current ms-screenclip default: {ProtocolRegistration.CurrentDefaultProgId() ?? "(none)"}");
    Process.Start(new ProcessStartInfo(ProtocolRegistration.DefaultAppsSettingsUri) { UseShellExecute = true });
    return 0;
}

static byte[] DiffMap(byte[] image, byte[] reference)
{
    var map = new byte[image.Length];
    for (int i = 0; i < image.Length; i += 4)
    {
        int diff = Math.Max(Math.Abs(image[i] - reference[i]),
            Math.Max(Math.Abs(image[i + 1] - reference[i + 1]), Math.Abs(image[i + 2] - reference[i + 2])));
        (byte b, byte g, byte r) = diff switch
        {
            0 => ((byte)(reference[i + 1] / 3), (byte)(reference[i + 1] / 3), (byte)(reference[i + 1] / 3)),
            <= 2 => ((byte)0, (byte)220, (byte)255),
            _ => ((byte)0, (byte)0, (byte)255),
        };
        map[i] = b;
        map[i + 1] = g;
        map[i + 2] = r;
        map[i + 3] = 255;
    }

    return map;
}

static void PrintMatch(string label, MatchResult result)
{
    Console.WriteLine($"{label,-46} {result.Exact,7:P1} {result.Within1,7:P1} {result.Within2,7:P1} " +
        $"{result.DeltaEUnder1,7:P1} {result.MeanDeltaE,7:0.00} {result.MaxDeltaE,7:0.0}");
}

static void PrintDisplay(DisplayInfo display)
{
    Console.WriteLine($"{display.GdiDeviceName}  \"{display.FriendlyName}\"  mode={display.ColorMode}  " +
        $"HDR supported={display.HdrSupported}  {display.BitsPerColorChannel} bpc  " +
        $"SDR white={display.SdrWhiteNits:0.#} nits (s={display.SdrWhiteScale:0.###})");
}

static void PrintFit(string label, ModelFit fit)
{
    Console.WriteLine($"{label,-44} {fit.Samples,12:N0} {fit.DistinctValues,7:N0} " +
        $"{fit.Within005,8:P1} {fit.Within010,8:P1} {fit.Within025,8:P1} {fit.MeanAbsResidual,7:0.0000}");
}

static string Percent(long part, long whole) => $"{(double)part / whole:P2}";

static string? OptionValue(string[] options, string name)
{
    int index = Array.IndexOf(options, name);
    return index >= 0 && index + 1 < options.Length ? options[index + 1] : null;
}

static string FindRepoRoot()
{
    for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
    {
        if (File.Exists(Path.Combine(directory.FullName, "SnipHdr.slnx")))
            return directory.FullName;
    }

    return Directory.GetCurrentDirectory();
}
