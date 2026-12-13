# Demo video

A 5 min 40 s animated walkthrough of the PoC: what the Policy API
is, what the MCP server does, how a question becomes an API call, then five questions run
end to end. There are two versions: a silent one with on-screen captions (for autoplay and
muted viewing), and the same video with a spoken voiceover.

The MP4s and the `stills/` folder are too large to be worth keeping in git, so they're ignored.
Build them with the steps below.

| File | What it is |
|---|---|
| `mcp-poc-demo.mp4` | The rendered video (1920×1080, 30 fps, H.264), silent |
| `mcp-poc-demo-voiceover.mp4` | The same video with a spoken voiceover (AAC audio) |
| `narration.json` | The voiceover script: scene number, seconds into the scene, text |
| `voiceover.ps1` | Speaks `narration.json` (Azure neural voice or built-in Windows voice) and muxes it into the MP4 |
| `index.html` | The animation. Open it in a browser to play live (Space pauses, ←/→ seeks 5 s, `?t=150` starts at 2:30) |
| `capture.ps1` | Records the real MCP traffic shown in the video into `capture.json` / `capture.js` |
| `recorder/` | Renders `index.html` frame by frame to MP4, using Edge and ffmpeg |

## What's real and what's illustrative

- **Real:** every tool call, HTTP request, status code and API response in the demo scenes
  was captured from the running PoC (`capture.json`).
- **Illustrative:** the agent's reply wording, and the SQL lines, which are simplified
  versions of what EF Core runs. The video says so in its footer.

## Regenerate

1. Start an isolated copy of the PoC, so captured writes don't touch your normal database:
   ```powershell
   dotnet run --project src/PolicyAdmin.Api -- --Urls http://localhost:5180 "--ConnectionStrings:PolicyDb=Data Source=$env:TEMP\demo.db"
   ```
   ```powershell
   dotnet run --project src/PolicyAdmin.Mcp -- --Urls http://localhost:5190 --PolicyApi:BaseUrl http://localhost:5180
   ```
2. Capture, then turn the capture into the script the page loads:
   ```powershell
   pwsh demo-video/capture.ps1
   ```
   ```powershell
   "window.CAPTURE = $(Get-Content demo-video/capture.json -Raw);" | Set-Content demo-video/capture.js
   ```
3. Render. Run this from `demo-video/recorder`. It takes about 6 minutes:
   ```powershell
   dotnet run -- video
   ```
   This needs Microsoft Edge, and ffmpeg 8 on your PATH (or pass `--ffmpeg <path to ffmpeg.exe>`).
   To check a few frames first: `dotnet run -- stills 10,60,170` (PNGs go to `demo-video/stills`).

4. Add the voiceover (takes under a minute; the picture isn't re-rendered):
   ```powershell
   az login
   ```
   ```powershell
   pwsh demo-video/voiceover.ps1 -SpeechResource <your-speech-resource> -ResourceGroup <your-resource-group>
   ```
   This uses the Azure AI Speech neural voice `en-GB-RyanNeural` at 5% faster than normal.
   The key is fetched with the Azure CLI. Alternatively, set `AZURE_SPEECH_KEY` and
   `AZURE_SPEECH_REGION` and leave out the two parameters. The narration text is sent to
   Azure. A Speech resource on the free F0 tier is enough.

   Options:
   - `-Voice en-GB-SoniaNeural` uses a different neural voice.
   - `-Engine Windows` uses the offline built-in Windows voice (Microsoft George).
   - `-CheckOnly` only times the lines.
   - `-FfmpegDir <folder>` is needed if ffmpeg and ffprobe aren't on your PATH.

   Some words in `narration.json` are spelled out for the Windows voice ("M C P",
   "C sharp", "dot net"). The Azure path turns "M C P" and "I D" back into acronyms. If you
   edit a line, the script warns when it would run into the next one.

The dates in the questions ("yesterday", "Tuesday", "next Monday") were written for
28 Nov 2026. If you re-capture on another day, update the dates in `capture.ps1` and the
agent replies in `index.html`.
