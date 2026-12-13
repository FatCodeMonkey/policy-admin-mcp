using System.Diagnostics;
using System.Globalization;
using Microsoft.Playwright;

// Renders demo-video/index.html to video, one frame at a time, so motion is perfectly smooth
// regardless of machine speed. Uses the installed Microsoft Edge and ffmpeg (must be on PATH
// or passed with --ffmpeg).
//
//   dotnet run -- video  [--fps 30] [--out ..\mcp-poc-demo.mp4] [--ffmpeg path]
//   dotnet run -- stills 12.5,60,130 [--out ..\stills]          (PNG frames for checking)

var mode = args.ElementAtOrDefault(0) ?? "video";
string Opt(string name, string fallback)
{
    var i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;
}

var here = AppContext.BaseDirectory;
var demoDir = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), ".."));
var page_url = new Uri(Path.Combine(demoDir, "index.html")).AbsoluteUri + "?record=1";

using var pw = await Playwright.CreateAsync();
await using var browser = await pw.Chromium.LaunchAsync(new() { Channel = "msedge", Headless = true });
var page = await browser.NewPageAsync(new() { ViewportSize = new() { Width = 1920, Height = 1080 }, DeviceScaleFactor = 1 });
page.PageError += (_, e) => Console.Error.WriteLine("PAGE ERROR: " + e);
await page.GotoAsync(page_url);
await page.EvaluateAsync("document.fonts.ready");
var duration = await page.EvaluateAsync<double>("window.__duration");
Console.WriteLine($"Timeline length: {TimeSpan.FromSeconds(duration):m\\:ss\\.f}");
Console.WriteLine("Scenes [start, duration]: " + await page.EvaluateAsync<string>("JSON.stringify(window.__scenes)"));

async Task<byte[]> Frame(double t, ScreenshotType type)
{
    await page.EvaluateAsync($"window.__render({t.ToString(CultureInfo.InvariantCulture)})");
    return await page.ScreenshotAsync(new() { Type = type, Quality = type == ScreenshotType.Jpeg ? 94 : null });
}

if (mode == "timeline")   // dumps scene starts and the timing of captions/messages/tool calls (used to align the voiceover)
{
    Console.WriteLine(await page.EvaluateAsync<string>(@"JSON.stringify(window.__scenes.map((s, i) => ({ i, start: s[0], dur: s[1],
      items: [...document.querySelectorAll('section.scene')[i].querySelectorAll('.cap, .msg, .tool, .think')].map(e => ({
        k: e.className, in: +e.dataset.in, out: e.dataset.out ? +e.dataset.out : null,
        text: (e.dataset.text || e.querySelector('[data-text]')?.dataset.text || e.textContent).slice(0, 60) })) })), null, 1)"));
    return;
}

if (mode == "stills")
{
    var outDir = Path.GetFullPath(Opt("--out", Path.Combine(demoDir, "stills")));
    Directory.CreateDirectory(outDir);
    foreach (var s in (args.ElementAtOrDefault(1) ?? "0").Split(','))
    {
        var t = double.Parse(s, CultureInfo.InvariantCulture);
        var file = Path.Combine(outDir, $"t{t:000.0}.png");
        await File.WriteAllBytesAsync(file, await Frame(t, ScreenshotType.Png));
        Console.WriteLine(file);
    }
    return;
}

var fps = int.Parse(Opt("--fps", "30"));
var outFile = Path.GetFullPath(Opt("--out", Path.Combine(demoDir, "mcp-poc-demo.mp4")));
var ffmpeg = Opt("--ffmpeg", "ffmpeg");
var frames = (int)Math.Ceiling(duration * fps);

var psi = new ProcessStartInfo(ffmpeg,
    $"-y -loglevel error -f image2pipe -framerate {fps} -c:v mjpeg -i - " +
    $"-vf scale=out_range=tv,format=yuv420p -c:v libx264 -preset slow -crf 18 -movflags +faststart \"{outFile}\"")
{ RedirectStandardInput = true, UseShellExecute = false };
using var ff = Process.Start(psi)!;
var sw = Stopwatch.StartNew();
for (var i = 0; i < frames; i++)
{
    var jpg = await Frame(i / (double)fps, ScreenshotType.Jpeg);
    await ff.StandardInput.BaseStream.WriteAsync(jpg);
    if (i % (fps * 10) == 0)
        Console.WriteLine($"{i}/{frames} frames ({100.0 * i / frames:0}%) · {sw.Elapsed:mm\\:ss} elapsed");
}
ff.StandardInput.Close();
await ff.WaitForExitAsync();
Console.WriteLine(ff.ExitCode == 0 ? $"Wrote {outFile} in {sw.Elapsed:mm\\:ss}" : $"ffmpeg failed with exit code {ff.ExitCode}");
