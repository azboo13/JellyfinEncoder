# Jellyfin Encoder (C#)

Analyzes a video, test-encodes short samples with x265 and SVT-AV1 using ffmpeg, and writes **one text file** next to the video
(`<movie>.encode-options.txt`) with four options per codec. **ffmpeg commands come first**; HandBrake commands are an optional extra.
No JSON file and no other files are written.

| Option | What it is |
|---|---|
| **Best quality** | Slow preset, lowest CRF that still fits your size budget (default 1.6 GB). |
| **Best size** | Same preset, highest CRF that still scores >= the minimum score (default 7/10) *and* whose hardest scene is not more than 2 points below it. |
| **Fastest** | Fast preset (x265 `veryfast`, SVT-AV1 preset 10), CRF chosen to fit the same size budget. |
| **Smallest 10/10** | The highest CRF that still scores **10/10** (mean 10, and no sampled scene below 9), at the slow preset and the source's own size. It **ignores the size budget**, so it is often the largest of the four. If 10/10 is not reachable (very grainy sources, or AV1 film grain on) the note says so. |

Each option lists: the 1-10 quality score (10 = looks identical to the original) and the worst scene's score; the estimated size
**with and without the audio** (the video, audio and container overhead are broken out); speed on your PC and encode time; the settings
used; and a complete **ffmpeg command** for the whole movie (video, chosen audio tracks, chapters, crop/deinterlace/resize, HDR tags).

**Size maths:** with audio = (video + audio) / 0.99 (about 1% container overhead); without audio = that same file minus the audio tracks you keep
(`--audio-tracks`, default 1). The size budget (default 1.6 GB) is a limit on the *with audio* number.

**Run time:** the fourth option adds a quality search at the slow preset, so a full analysis takes noticeably longer than before. `--quick` helps.

## The window (Teams/Outlook-style, Windows)
Built with WPF (Windows only, no NuGet packages needed), purple accent. A left navigation rail switches between the pages (Analyze, FFmpeg Command Runner, Settings):
- **Analyze:** a drop zone (drag videos or folders anywhere on the window, or use Add files / Add folder), a **queue** that shows the file being
  analyzed at the top with its own progress bar and time left, waiting files below it and finished files at the bottom, an overall progress bar with
  Analyze / Cancel, a **results list** (score, size with and without audio, speed and encode time, resolution; select a row to see its notes and
  full ffmpeg command, then Copy ffmpeg command or Copy HandBrake command), and a collapsible log.
- **Settings:** toggles and number boxes for everything (codecs, size target, GiB, audio tracks, minimum score, downscaling, AV1 film grain, samples,
  quick mode, HandBrake commands in the text file). Settings are remembered in `settings.json` in your app-data folder
  (`%APPDATA%\JellyfinEncoder` on Windows). Film grain is OFF unless you switch it on.

`Assets\icon.ico` is the `.exe` icon; `Assets\icon.png` is embedded and used for the window and the navigation rail. Replace both to change the icon.

## Converter tab

The second nav tab, **Converter**, is the former FFmpeg Command Runner app. It takes an input file, an output file and a command template (for example `-i {input} -c:v libx264 -crf 22 {output}`), then queues and runs ffmpeg with live progress and stats. Its settings (the ffmpeg path) are saved to `%AppData%\FFmpegCommandRunner\settings.json`, separate from the Jellyfin Encoder settings.

## ffmpeg and ffprobe (bundled in the build)
The program needs ffmpeg and ffprobe with libx265, libsvtav1 and (recommended) libvmaf. They are **not** stored in the source zip (about 190 MB), but the build
gets them for you:
- **`build.bat`** downloads the newest build once into `tools\` (if `tools\ffmpeg.exe` is missing), then copies `tools\` next to the published `JellyfinEncoder.exe`.
- **`update-ffmpeg.bat`** (or `get-ffmpeg.ps1`) refreshes them any time. BtbN rebuilds its "latest" release daily and swaps the files, so a given
  file can be missing for a while (you may see "404 Not Found" for one line, which is harmless). The script asks GitHub which files exist right now and
  tries the **newest release line (9.0 at the time of writing)**, then older lines, then the development build, checks each download against BtbN's SHA-256
  checksums, and verifies that libx265 and libsvtav1 are present (it warns if libvmaf is missing).
- The program looks in `tools\` next to itself first, then on the PATH, and logs which ffmpeg it is using. Exported ffmpeg commands start with plain `ffmpeg` (no path), so they work with whichever ffmpeg is on your PATH.
- Offline? Copy any suitable `ffmpeg.exe` and `ffprobe.exe` into `tools\` yourself.
- **Keep the `tools` folder with the program** when you copy or share it. Because the static build includes x265 (GPL), it comes with its license text
  (`tools\LICENSE-ffmpeg.txt`) and a `README-ffmpeg.txt` giving the version and where the source is; if you redistribute the program, include those and
  check the GPL and HEVC patent terms (I am not a lawyer).
- For `dotnet run` / `dotnet build`, run `update-ffmpeg.bat` first: files in `tools\` are copied to the output folder automatically.

## Troubleshooting: "ffmpeg failed (exit -1129203192)" or "Encoder not found"
That exit code is ffmpeg's "encoder not found": the ffmpeg being used lacks an encoder this tool needs (`libx265` for x265, `libsvtav1` for AV1, `ffv1` for
the lossless samples). The analysis log's first lines show **which ffmpeg** is used (the `tools` folder next to the program, otherwise the one on your PATH) and
the program now checks the encoders before starting and names what is missing. Fix: run **`update-ffmpeg.bat`** (puts a full build in `tools`, which is used first),
or check by hand with `ffmpeg -encoders` (look for `libx265` and `libsvtav1`) and `where ffmpeg` (which copy runs from the PATH).

## If the program ever crashes or shows "Something went wrong"
Errors in buttons and screen updates are caught and shown in the log instead of closing the window, and anything that still escapes is written to
`crash.log` in `%APPDATA%\JellyfinEncoder` (paste its last entry when reporting a problem).

## Build and run
Needs the .NET 8 SDK. **Easiest on Windows: double-click `build.bat`** (the window always waits for a key so you can read the result; the full output is saved in `build-log.txt`, and any errors are listed at the end) (needs internet the first time: it downloads the .NET runtime pack and ffmpeg). It builds a
single-file, self-contained `JellyfinEncoder.exe` into `publish\win-x64\` with the `tools` folder next to it. It also works from a command prompt.

Or with the dotnet commands:

    dotnet build -c Release
    dotnet run -c Release                              # GUI
    dotnet run -c Release -- "D:\Movies" --size 1.6    # command line
    dotnet run -c Release -- movie.mkv --handbrake     # also list HandBrake commands in the text file
    dotnet run -c Release -- movie.mkv --film-grain 8  # AV1 analysis WITH film grain synthesis (opt-in)

## Resolution and softness
- **Never upscaled, and no soft image to hit a size.** CRF is never pushed past a quality ceiling (28 for x265, 40 for AV1) just to reach
  the size budget. If the budget can't be met at that CRF, the file is simply larger than the budget and the option's note says so.
  (**Best size** is the one exception: it deliberately trades quality down to the minimum score you set, and shows the score.)
- **Downscaling is an option, OFF by default** (`--downscale`, or tick "Allow downscaling to fit the size" in the GUI). When it's on and
  the budget can't be met at the source's own size, the tool steps the *width* down (3840, 2560, 1920, 1600, 1280, 1024, 854) until the budget
  fits without hitting the CRF ceiling. Steps are by width so a widescreen film cropped to 1920x800 goes to 1280x534 (what people call 720p).
- **Smallest size allowed:** `--min-width <px>` (GUI: "no smaller than"), default 1280 ("720p"). It never goes below it, and never goes
  above the source's own width. If it still doesn't fit at the smallest allowed size, the note says so.
- Quality scores for a downscaled option are measured after scaling the encode back up to the original size, so the loss from the smaller picture shows in the score.
- Example: `dotnet run -c Release -- movie.mkv --size 1.6 --downscale --min-width 1280`

## AV1 film grain: OFF by default, optional
- **Default: off.** Every AV1 command and test encode states `film-grain=0` explicitly. Grain in the source is encoded as it is.
- **Opt-in:** `--film-grain <1-50>` (GUI: tick "AV1 film grain synthesis", set the level). The SVT-AV1 guidance found in its docs and
  community notes is about 8 for live action and about 4 for animation. `--film-grain-denoise` (GUI: "denoise first") makes SVT-AV1
  denoise before adding grain; the default when grain is on is **no denoise**, which is the SVT-AV1 documentation's suggested starting point.
- **How the analysis changes:** the test encodes, sizes, speeds and commands all use the grain setting. Two things to know:
  1. The 1-10 score compares against the *original's real grain*, so synthetic grain scores lower than it may look.
  2. SVT-AV1 warns that film grain at presets above 6 is very slow, so with grain on the Fastest AV1 preset is capped at 6.
- **Guard:** `FilmGrainGuard` checks every generated parameter string. With grain off, any non-zero film grain/denoise value throws; with grain on,
  only the exact level you chose is accepted; grain tables are never allowed. It applies to test encodes, ffmpeg and HandBrake output.
- **Check it yourself:** with grain on, ffmpeg's SVT-AV1 log prints `film grain synth / denoising / level : 1 / <denoise> / <level>`; with it off that line is absent.
- x265 has no film grain synthesis, so the option only affects AV1.

## Settings it uses, and why (from the x265, SVT-AV1 and HandBrake docs)
### AV1 (SVT-AV1 via `libsvtav1`), checked against the SVT-AV1 4.3 documentation (Dec 2026)
**Feature detection first.** Older SVT-AV1 builds do not fail on options they don't know: ffmpeg only logs "Error parsing option" and carries on, so
the output silently lacks the feature. At the start of every analysis the tool runs tiny test encodes on *your* ffmpeg, reads the log, and uses
only what is really supported. The report states the detected SVT-AV1 version and which features are on. (Tested here against SVT-AV1 1.7.0: it
correctly reported Variance Boost, AC bias and quarter-step CRF as unsupported.)

What is used, and why:
- **`tune=0` (visual quality)**, always explicit. The SVT-AV1 default is tune 1 (PSNR). Tune 5 (VMAF, new in 4.2) is deliberately *not* used: it optimises for
  the very metric this tool uses to score results, which would flatter the scores.
- **Film grain synthesis OFF**: `film-grain=0` is explicit in every command (the SVT-AV1 default is 0, but it is never left to defaults). Opt-in only; see below.
- **Variance Boost** (`enable-variance-boost=1`, `variance-boost-strength=2` = the documented default strength): the 4.x docs list it as **off by default** in
  mainline SVT-AV1, but it is the feature aimed at flat and dark areas (banding and blocking), which matter at low bitrates such as 1.6 GB per movie.
  Used when supported.
- **Quarter-step CRF** (SVT-AV1 4.x: range 1-70, steps of 0.25): lets the size search land closer to the budget. ffmpeg's own `-crf` is whole numbers only,
  so the value is passed as `crf=` inside `-svtav1-params`. The tool confirms support by checking the encoder's own log line shows the fractional value.
  Without support it uses whole-number CRF as before.
- **HDR10:** colour primaries/transfer/matrix, `mastering-display` and `content-light` in the documented formats, plus `chroma-sample-position` taken from the
  source (ffmpeg does not pass it on by itself).
- **Presets:** quality options use preset 4, Fastest uses 10 (SVT-AV1 caps VOD at 11, and at 9 for 4K).
- **Optional "texture and grain retention"** (Settings, or `--av1-texture`; **off by default**): `ac-bias` is SVT-AV1's own way to keep real grain and texture
  by *encoding* it. Moderate = `ac-bias=1.0`; Strong = `ac-bias=4.0` with temporal filtering and CDEF off (the documented recipe for grainy film).
  It costs bits, and a metric score may even drop while the picture looks better, so it is never switched on automatically.
- **HandBrake lines** only get the always-safe options (`tune=0`, film grain) because HandBrake bundles its own SVT-AV1 whose version this tool cannot see.

Looked at but deliberately not enabled (the docs do not show a clear benefit at equal size that this tool could verify): quantization matrices, `qp-scale-compress-strength`,
`luminance-qp-bias`, `sharpness` (a still-image/MS-SSIM setting), `fast-decode`, `scd` (SVT-AV1 handles scene changes itself).

### x265
- 10-bit (`yuv420p10le`), avoids banding at low bitrates.
- `aq-mode=3` when the bitrate is low (under 0.08 bits per pixel per frame, a heuristic of mine): the x265 docs recommend it for
  low-bitrate 10-bit. Otherwise the default (aq-mode 2). Test encodes use the same setting.
- HDR10 (PQ): `hdr10-opt`, `master-display`, `max-cll`, bt2020 colour tags, `repeat-headers`. HLG: `atc-sei=18`, `pic-struct=0`, no `hdr10-opt`.
- No forced level/keyint/scenecut: preset defaults (scenecut, CU-tree, lookahead) already adapt per scene.
### Per-scene handling
CRF is already adaptive per frame/scene. The test is scene-aware: the whole film is scanned (12+ windows) and ranked with a fast probe encode;
one window from each complexity band is tested (easy and hard scenes both count toward the size estimate) and the hardest scene is added as a stress sample
that guards the quality score.

## Score scale
VMAF 98+ = 10, 95.5 = 9, 92.5 = 8, 89 = 7, 85 = 6, 80 = 5, 73 = 4, 65 = 3, 55 = 2, <= 40 = 1 (SSIM has matching anchors in `Scoring.cs`). A rule of thumb.

## Limits
- I could not compile the C# where this was written. Tested outside it: the ffmpeg command shapes (x265 and SVT-AV1, with and without grain, audio copy,
  chapters), and the film-grain guard rules (ported to Python). Expect to fix a typo or two on the first build.
- Subtitles are not included in the commands (add `-map 0:s? -c:s copy`). Sizes and speeds are projections from short samples (about +/-10%).
- HandBrake lines (opt-in) use HandBrake's own bundled encoders, which can differ slightly from ffmpeg's; HandBrake passes HDR10 metadata through itself.
  To make a GUI preset from one, run the printed `--preset-export` command.
- No automatic x265 `--tune grain`; try it by hand on very grainy sources.
