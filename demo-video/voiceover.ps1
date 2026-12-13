<#
  Adds a spoken voiceover to the rendered video, without re-rendering the picture.
  1. Reads narration.json (scene index, seconds into the scene, text).
  2. Gets each scene's start time from the animation (recorder "timeline" mode).
  3. Speaks each line, and warns if a line runs into the next:
       -Engine Azure    Azure AI Speech neural voice (default en-GB-RyanNeural). Needs a Speech key:
                        $env:AZURE_SPEECH_KEY + $env:AZURE_SPEECH_REGION, or -SpeechResource/-ResourceGroup
                        to fetch the key with the Azure CLI (az login first). The text is sent to Azure.
       -Engine Windows  Built-in Windows voice (default Microsoft George). Runs offline.
  4. Mixes the clips into one track and muxes it into the MP4 (video stream copied untouched).

    pwsh demo-video/voiceover.ps1 [-Engine Azure|Windows] [-Voice name] [-Rate 0] [-CheckOnly]
#>
param(
    [ValidateSet('Azure', 'Windows')] [string]$Engine = 'Azure',
    [string]$Voice,
    [int]$Rate = 0,                                         # percent faster (+) or slower (-); Windows: -10..10
    [string]$SpeechResource, [string]$ResourceGroup,
    [string]$Video = "$PSScriptRoot\mcp-poc-demo.mp4",
    [string]$Out = "$PSScriptRoot\mcp-poc-demo-voiceover.mp4",
    [string]$FfmpegDir,                                    # folder with ffmpeg and ffprobe; default: found on PATH
    [switch]$CheckOnly                                      # generate + time the clips, don't build the video
)
$ErrorActionPreference = 'Stop'
$ffmpeg, $ffprobe = 'ffmpeg', 'ffprobe' | ForEach-Object { if ($FfmpegDir) { Join-Path $FfmpegDir $_ } else { $_ } }
$work = Join-Path $env:TEMP "pap-voiceover-$Engine"; New-Item -ItemType Directory -Force $work | Out-Null

# Scene start times, straight from the animation so they can't drift
Push-Location "$PSScriptRoot\recorder"
try { $raw = (dotnet run -- timeline) -join "`n" } finally { Pop-Location }
$scenes = $raw.Substring($raw.IndexOf("`n[") + 1) | ConvertFrom-Json

if ($Engine -eq 'Azure') {
    if (-not $Voice) { $Voice = 'en-GB-RyanNeural' }
    if (-not $PSBoundParameters.ContainsKey('Rate')) { $Rate = 5 }   # Ryan at +5% fits every slot
    $key = $env:AZURE_SPEECH_KEY; $region = $env:AZURE_SPEECH_REGION
    if (-not $key -and $SpeechResource) {
        $key = az cognitiveservices account keys list -n $SpeechResource -g $ResourceGroup --query key1 -o tsv
        $region = az cognitiveservices account show -n $SpeechResource -g $ResourceGroup --query location -o tsv
    }
    if (-not $key -or -not $region) { throw 'Set AZURE_SPEECH_KEY and AZURE_SPEECH_REGION, or pass -SpeechResource and -ResourceGroup.' }
    $speak = {
        param($text, $wav)
        # Neural voices read acronyms properly, so undo the spelled-out forms used for the Windows voice
        $t = [Security.SecurityElement]::Escape(($text -replace 'M C P', 'MCP' -replace '\bI D\b', 'ID'))
        $ssml = "<speak version='1.0' xml:lang='en-GB'><voice name='$Voice'><prosody rate='$Rate%'>$t</prosody></voice></speak>"
        Invoke-RestMethod "https://$region.tts.speech.microsoft.com/cognitiveservices/v1" -Method Post -Body $ssml -OutFile $wav `
            -Headers @{ 'Ocp-Apim-Subscription-Key' = $key; 'X-Microsoft-OutputFormat' = 'riff-24khz-16bit-mono-pcm'; 'User-Agent' = 'voiceover-script' } `
            -ContentType 'application/ssml+xml; charset=utf-8'
    }
} else {
    if (-not $Voice) { $Voice = 'Microsoft George' }
    Add-Type -AssemblyName System.Speech
    $synth = New-Object System.Speech.Synthesis.SpeechSynthesizer
    $synth.SelectVoice($Voice); $synth.Rate = $Rate
    $fmt = New-Object System.Speech.AudioFormat.SpeechAudioFormatInfo 24000, ([System.Speech.AudioFormat.AudioBitsPerSample]::Sixteen), ([System.Speech.AudioFormat.AudioChannel]::Mono)
    $speak = { param($text, $wav) $synth.SetOutputToWaveFile($wav, $fmt); $synth.Speak($text); $synth.SetOutputToNull() }
}
"Voice: $Voice ($Engine)"

$lines = Get-Content "$PSScriptRoot\narration.json" -Raw | ConvertFrom-Json
$clips = for ($i = 0; $i -lt $lines.Count; $i++) {
    $l = $lines[$i]; $wav = Join-Path $work ('line{0:00}.wav' -f $i)
    & $speak $l.text $wav
    $len = [double](& $ffprobe -v error -show_entries format=duration -of csv=p=0 $wav)
    [pscustomobject]@{ i = $i; start = $scenes[$l.scene].start + $l.at; len = $len; wav = $wav; text = $l.text }
}
if ($synth) { $synth.Dispose() }

$problems = 0
for ($i = 0; $i -lt $clips.Count; $i++) {
    $c = $clips[$i]; $end = $c.start + $c.len
    $limit = if ($i + 1 -lt $clips.Count) { $clips[$i + 1].start - 0.15 } else { $scenes[-1].start + $scenes[-1].dur }
    $flag = if ($end -gt $limit) { $problems++; ' <-- overruns by {0:0.0}s' -f ($end - $limit) } else { '' }
    '{0,6:0.0}s  {1,4:0.0}s  {2}{3}' -f $c.start, $c.len, $c.text.Substring(0, [Math]::Min(60, $c.text.Length)), $flag
}
"$($clips.Count) lines, $problems overrun(s)"
if ($CheckOnly) { return }
if ($problems) { throw 'Fix the overruns first (shorten the text, move "at", or raise -Rate).' }

# One input per clip, each delayed to its start, mixed without level normalisation
$inputs = $clips | ForEach-Object { '-i', $_.wav }
$filter = (($clips | ForEach-Object { "[$($_.i + 1):a]adelay=$([int]($_.start * 1000)):all=1[a$($_.i)]" }) -join ';') +
    ';' + (($clips | ForEach-Object { "[a$($_.i)]" }) -join '') +
    "amix=inputs=$($clips.Count):normalize=0,loudnorm=I=-16:TP=-1.5:LRA=11,aresample=48000,apad[vo]"
$filterFile = Join-Path $work 'filter.txt'; Set-Content $filterFile $filter -NoNewline
& $ffmpeg -y -loglevel error -i $Video @inputs -/filter_complex $filterFile `
    -map 0:v -map '[vo]' -c:v copy -c:a aac -b:a 160k -ac 2 -shortest -movflags +faststart $Out
if ($LASTEXITCODE) { throw "ffmpeg failed ($LASTEXITCODE)" }
"Wrote $Out"
