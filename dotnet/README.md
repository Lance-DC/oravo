# Oravo developer notes

How Oravo is built, what has been tested and what has been measured. For using it, see the
[main README](../README.md). Oravo replaced an earlier app written in Python, whose last release is
`v0.4.2`.

## Status

| Piece | State |
| --- | --- |
| Model file list, pinned revisions and SHA-256 verification | Done (`ModelCatalog.cs`) |
| Parakeet TDT transcription (preprocessor, encoder, greedy TDT decode) | Done; identical transcripts to Oravo 0.4 on the test clips |
| Device selection (`auto` / `gpu` / `cpu`) and DirectML | Done; `auto` uses the GPU only for non-int8 models |
| Choosing the graphics adapter (NVIDIA first; `gpu` setting, `--gpu`) | Done; tried on a laptop with Intel and NVIDIA graphics |
| Level memory use on the CPU | Done; confirmed on a second machine (see Measurements) |
| `transcribe <file>` command | Done; WAV, plus m4a, mp3 and others through Windows |
| `compare <audio> <text>`: word error rate for int8 and fp32 | Done |
| `download` (pinned revision, SHA-256 checked before a file is kept) | Done; tested with a fake server, and the int8 model downloaded from Hugging Face by the packaged exe |
| Config file (`%APPDATA%\oravo\config.json`, with the keys of Oravo 0.4) | Done |
| `run`: microphone, global hotkey, typing into the focused window | Done; tried by hand, including typing into Notepad |
| Tray mode (default): no console window, tray icon, "Open console", "Quit" | Done (see below) |
| "Edit settings" (Notepad), "Reload settings" and "Reset settings" in the tray menu | Done (see below) |
| "Use graphics card (GPU)" in the tray menu, downloading the model if needed | Done; confirmed on a laptop with an NVIDIA card |
| Offer to download a missing model, as on first start, or to repair a damaged one | Done (see below) |
| Message if the tray app crashes | Done (see below) |
| "Start at login" switch in the tray menu | Done; worked across a reboot on a second machine |
| `devices`, `config [--init]` | Done |
| Recording indicator (pill: pulsing red "Recording", amber "Transcribing…") | Done; never takes focus, click-through, scales with display DPI |
| A window | Not planned; Oravo 0.4 had one, with notes |
| Other Parakeet models | Not supported; only TDT v2 (English) is used and tested |

## Privacy

Oravo's own code sends no audio, text or usage data anywhere; it goes online only to download a model,
after the user asks or agrees. Two Microsoft libraries it ships are a different matter:

- ONNX Runtime's official Windows builds have telemetry on by default (`Privacy.md` in its NuGet
  package). Oravo calls `DisableTelemetryEvents` before using the library. Anything recorded while the
  library starts may not be covered. That the call takes effect has not been verified: tracing Windows
  events needs administrator rights.
- DirectML's license says it may collect data. No switch for that was found.

What Windows sends to Microsoft depends on the user's diagnostic data settings.

## Build and test

Requires the .NET 10 SDK (`global.json` selects it). .NET 10 is a long-term release, supported until
November 2028; Oravo moved to it from .NET 9 when that went out of support. `dotnet test` does not
build the command-line project, so run `dotnet build` first, as below.

```powershell
cd dotnet
dotnet build Oravo.sln -c Release
dotnet test Oravo.sln -c Release
dotnet run --project src/Oravo.Cli -c Release -- transcribe tests/Oravo.Core.Tests/fixtures/clip1.wav
```

```powershell
dotnet run --project src/Oravo.Cli -c Release -- download      # one time
dotnet run --project src/Oravo.Cli -c Release                  # tray icon; hold Right Ctrl to dictate
dotnet run --project src/Oravo.Cli -c Release -- run           # same, in the terminal, Ctrl+C quits
```

The model lives in `%LOCALAPPDATA%\oravo\models\nemo-parakeet-tdt-0.6b-v2`, the folder Oravo 0.4 also
used. Tests that need the model (or a microphone) skip themselves when it is absent.

## Audio files and accuracy

WAV files are read by Oravo itself. Anything else is decoded by Windows (Media Foundation, so no extra
package), which also mixes to mono and resamples to 16 kHz. WAV files at other rates are resampled by
Oravo with linear interpolation, so decoded and WAV versions of the same audio differ slightly.

`compare` transcribes one recording with each downloaded precision, on the CPU unless `--device` is
given, and reports the word error rate against a text file of what was said, listing the differences.
Case and punctuation are ignored, hyphenated words are split, and numbers count as written. The whole
file is transcribed at once, so long recordings need much more memory; two minutes is the longest
tried.

## Tray mode

Starting `Oravo.exe` with no command (double-click, or at login) shows no window, only an icon in the
notification area (Windows may put it in the overflow menu). The tooltip says whether the model is
still loading, ready, or failed to load. A failure also raises a notification, and the app stays in
the tray so the details can be read. Click the icon for the menu:

- **A missing model**: if the settings need a model that is not on this computer, at start or on a
  reload, Oravo asks to download it (Yes or No, with No the default). After Yes it downloads in the
  background, with the same progress and "Cancel model download" item as the graphics card switch,
  then loads it. The settings file is not changed. After No, or a cancelled or failed download,
  **Download speech model** at the top of the menu asks again, as does the next start. The `run` and
  `transcribe` commands do not ask; they say to run `download`. Tested on the published exe with an
  empty temporary models folder: No, the menu item, cancelling, a real int8 download from Hugging
  Face through to ready, being asked again after deleting the folder, and quitting with the question
  open.
- **A damaged model**: the files are checked against their pinned digests at each load. If one does
  not match, Oravo asks to download the damaged files again, and **Repair speech model** stays at the
  top of the menu until a load succeeds. The question names the folder, because the files there are
  replaced, also in a `model_dir` folder.
- **A crash**: the tray app starts a second small `Oravo.exe` (`CrashWatcher`) that waits for it to
  end. If the exit code is that of a crash (highest bit set, which includes unhandled .NET errors and
  native faults, but not Quit, a reported error, ending the process from outside, or Ctrl+C), it
  shows a message with the error or the code. A native fault cannot be caught from inside the process
  it ends, hence the second one. Tested on the published exe by ending it with the exit code of an
  access violation (the message appeared), by Quit and by `Stop-Process` (no message). A damaged
  model was tested by altering `vocab.txt` in a temporary folder: No, then repair from the menu.
- **Open console** shows the output so far (the last 500 lines) and everything after it. Closing that
  window does not quit Oravo. It belongs to a second small `Oravo.exe` process, because closing a
  console window ends the process that owns it. The output includes what you dictate, so it is kept in
  memory only and never written to a log file.
- **Edit settings** opens the config file in Notepad, creating it with the defaults first if needed.
  The settings are described in `packaging/README.txt`, which ships in the zip.
- **Reload settings** applies the saved file without restarting. The settings are checked first (JSON,
  values, hotkey names, model files, graphics adapter and microphone); if a check fails, a
  notification says why and the previous settings stay in use. Otherwise the model is reloaded, which
  takes a few seconds with dictation off. If loading then fails, fix the file and reload again.
  Options given on the command line still override the file.
- **Reset settings** asks for confirmation (No is the default), writes the default settings and
  reloads. The previous file is copied to `config.json.bak` first, unless it was empty or already held
  the defaults. **Edit settings** also fills in the defaults if the file is empty.
- **Use graphics card (GPU)** switches between int8 on the processor and fp32 on the GPU, changing
  only `quantization` and `device` in the config file. It appears when there is a hardware adapter. If
  the model is missing it asks before downloading it, in the background, with progress in the tooltip
  and console and a "Cancel model download" item; complete files are kept, a partial one is removed.
  It also asks first if the adapter has less than 2.5 GB of its own memory. If loading fails after a
  switch, the previous file is written back and reloaded. It is greyed when `--device` or
  `--precision` was given on the command line.
  Tested on the built app on integrated graphics, with a temporary model folder: answering No,
  cancelling a download, a real fp32 download and switch, switching back and forth, and a damaged
  model file putting the previous settings back. The switch was then confirmed by hand with preview.5
  on a laptop with an NVIDIA RTX A1000. With preview.6, the first release on .NET 10, the switch and
  live dictation were both confirmed by hand on that laptop.
- **Models** lists each downloaded model and precision with its size. One that neither the running
  nor the saved settings use can be removed, after a question (No is the default). The files both
  precisions share go with the last one, and only files Oravo or the downloader of 0.4 made are
  deleted. Removal is greyed while a model is loading or downloading. Only the usual folders under
  `%LOCALAPPDATA%\oravo\models` are listed; a `model_dir` folder is never changed, but there is an
  item that opens it. **Open models folder** shows the files in Explorer.
  Tested on the built app with a temporary models folder holding int8 and a stand-in for fp32: the
  submenu, answering No, removing the stand-in, and opening the folder.
- **Start at login** adds or removes an `Oravo` value under
  `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` (no administrator rights needed). It
  registers the exe where it is now: after moving it, switch the setting on again. It reads as off if
  you disable Oravo in Task Manager's startup apps. Options such as `--device` are not carried over;
  put lasting settings in the config file.
- **Quit** stops dictation and exits.

Only one dictating Oravo (tray or `run`) runs at a time, so a phrase is never typed twice. The check
does not detect Oravo 0.4, so do not run both.

Started from a terminal, `Oravo.exe` also prints there, and the terminal is busy until you quit.
Windows 11 24H2 and later create no console at all (`app.manifest`). Older Windows creates one that
the app closes at once, so expect a brief flash there; that has not been tested.

Verified with the published exe on Windows 11 25H2, by launching it through Explorer and sending the
menu's messages from a script: no console or visible window; each menu item; the console reopening and
being closed with the app still running; start at login writing and removing the registry value;
`--version`, `devices` and a refused second `run` from a terminal; a missing model; and quitting with
the console open. By hand on a second machine, with fp32 on the GPU, Start at login brought Oravo
back after a reboot. Not verified: the failure notification's appearance and Explorer restarting.

Edit and Reload were tested the same scripted way: the default file created and opened in Notepad; a
valid change applied; invalid JSON, an unknown key name, a missing microphone and a missing model each
refused with the previous settings kept; recovery after starting with a broken file; Reload greyed
while loading; and memory staying near 700 MB across five more reloads. Reset was tested too: No
leaving the file alone, Yes restoring the defaults, the backup, and recovery from an emptied file. The settings-applied and
refused notifications have not been looked at.

## What was and was not verified for `run`

Verified: the dictation loop (record, transcribe, type, in order, with errors and short taps
handled) with a fake recorder, including a real clip through the real model; hotkey parsing;
the key-event translation; the native `INPUT` structure size; `SendInput` accepting a harmless
event; the keyboard hook installing and uninstalling; real microphone capture (twice in a row, and
the length cap); and the published exe starting, loading the model and reporting ready.

Tried by hand: hold the hotkey, speak, release. The text was transcribed correctly; typing into
Notepad failed until the pacing described below was added. The hook ignores injected keystrokes
(so Oravo does not react to its own typing), which also means it cannot be driven by a script and
needs a real key press. A later hand test, with the fix described below, typed into Notepad correctly.

A real run found a typing problem: the current Windows Notepad garbles text sent as one burst of
synthetic keystrokes (seen as only the first word, or a letter repeated many times, here and in
Oravo 0.4). A plain text box was fine. Sending each character
separately with a pause fixes it, so Oravo waits `type_delay_ms` after each character.
Measured by typing the same sentence into a scratch file in Notepad: 10 ms was correct 4 of 4 times
(8 ms 1 of 1), 5 ms dropped a letter in 2 of 3 runs, 1 ms in 1 of 4. A second computer (the laptop)
still garbled at 10 ms and needed 20, so the default is now 20 ms. Pacing is a mitigation, not proof
that every app is safe, and it makes long dictations slower to appear: 30 characters took 0.93 s at
20 ms.

Setting `type_delay_ms` to 0 does not type without a pause; it pastes instead (`ClipboardPaster`): the
text is marked with the formats that keep it out of clipboard history and cloud sync
(`ExcludeClipboardContentFromMonitorProcessing`, `CanIncludeInClipboardHistory`,
`CanUploadToCloudClipboard`), the previous contents are copied first and put back 500 ms after Ctrl+V
unless the clipboard has changed meanwhile, and a busy clipboard falls back to typing at 20 ms.
Pasting is opt-in because the text is readable by other programs for that half second, and Remote
Desktop clipboard sharing may copy it to the client computer. Pasted text was confirmed by hand on two
computers to stay out of clipboard history (Win+V). Cloud clipboard sync and the Remote Desktop
behaviour have not been checked.

## Choosing a GPU

When the model runs on the GPU, an NVIDIA card is used if there is one, otherwise the adapter with
the most dedicated memory.

`devices` lists the adapters with the numbers DirectML uses and marks the automatic choice. Task
Manager's "GPU 0" and "GPU 1" can be in a different order, so go by the name. To override, set `gpu`
in the config file to a number or part of a name (such as `"Intel"`), or pass `--gpu` for one run. A
name keeps working if the numbers change. None of this applies on the CPU, which `auto` uses for int8.

Differences from Oravo 0.4 that matter for settings carried over:

- `input_device` as a **number** means a different thing: 0.4 used PortAudio's device numbers, Oravo
  now uses Windows' own. Run `Oravo devices` and use a part of the name (more portable). Windows
  shortens device names to 31 characters.
- `sample_rate` must be 16000 (the model's rate); other values are rejected.

Other behaviour:

- Typing stops if a different window becomes active while Oravo is typing. With the per-character
  pause, a long dictation takes many seconds to type, so this matters.
- The recording indicator follows the `indicator` setting. It is DPI-aware (sized for the display it
  starts on; it does not follow a window dragged between monitors with different scaling). Checked
  with a real window: hidden until needed, topmost, no-activate and click-through styles, shows and
  hides on state changes, and the foreground window does not change. Screenshots of each state looked
  right at 96 dpi; other scaling is covered by a layout unit test only, because that computer runs at
  100%. The pill also looked right on a second computer, whose scaling was not recorded.
- Some audio devices deliver the first ~0.5 s late. This was measured on a remote-desktop audio
  device and was identical with a PortAudio recorder, so it is the device and not the recorder, but it
  would clip the start of a phrase on such a device.

Packages are pinned with NuGet lock files (`packages.lock.json`). Set `LOCKED_RESTORE=true` to make
restore fail if anything differs from the lock files.

## Package

```powershell
cd dotnet
powershell -ExecutionPolicy Bypass -File tools/package.ps1
```

This publishes a self-contained, trimmed build and writes `dist/Oravo-<version>-win-x64.zip` with
`Oravo.exe`, `onnxruntime.dll`, `DirectML.dll`, short instructions (`packaging/README.txt`),
Oravo's [MIT License](../LICENSE) as `LICENSE.txt` and the third-party license texts (listed in
[THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md)). The native libraries are not folded into the
single file. Restore is locked, so it fails if packages differ from the lock files.

The version is set in `Directory.Build.props`. Releases are tagged `v<version>`; previews are tagged
`v<version>-preview.N`, marked as pre-releases and never as "Latest".

## Test fixtures and the model list

`tests/Oravo.Core.Tests/fixtures` holds two speech clips (made with the Windows speech synthesizer)
and the transcripts Oravo 0.4 produced for them, using another library (onnx-asr) to run the model.
The tests require an exact match, including formatting such as `3:30` and `12`.

`src/Oravo.Core/ModelCatalog.cs` pins each model's Hugging Face revision and the SHA-256 digest of
every file. It is maintained by hand: change a revision and its digests together.

## Measurements so far

Every dictation prints how long the model took, for example `8.2 s of audio transcribed in 0.90 s`
(illustrative figures). The time covers transcription only, not typing. Use it to compare `device`
and `quantization` settings in everyday use.

### CPU and GPU

Taken on a laptop with an NVIDIA RTX A1000 (4 GB). Times are whole `transcribe` runs (file check,
model load, warm-up and decode), averaged over three runs after dropping the first. The clips are
synthesized speech of 1 and 12 sentences.

| Setup | 1 sentence | 12 sentences | Private RAM, tray app | Dedicated GPU memory |
| --- | --- | --- | --- | --- |
| int8 on CPU (default) | 4.7 s | 6.9 s | 708 MB | 0 MB |
| fp32 on CPU | 9.3 s | 11.7 s | not measured | not measured |
| fp32 on the NVIDIA GPU | 8.4 s | 11.9 s | 172 MB (plus 47 MB shared GPU memory) | 1,946 MB |

So int8 on the CPU was quickest, and soon after starting the GPU used about 540 MB less private
RAM. That saving did not last: see [Memory on the graphics card](#memory-on-the-graphics-card). Each
run was a new process, and DirectML may do extra work the first time it sees a clip length, so these
times do not show how fast the GPU is once the app is running.

### Memory on the CPU

By default ONNX Runtime's CPU memory arena keeps what the longest clip so far needed, so the app grows
as longer phrases come along and does not shrink again. On the CPU, Oravo switches the arena off.

Measured with the int8 model: 120 dictations of 1 to 30 seconds, then one of 120 seconds and five of
3 seconds, on one Windows 11 computer, using repeated synthesized speech. Memory is private bytes read
after each dictation, so brief peaks during a transcription are not included.

| | Arena on (before) | Arena off (now) |
| --- | --- | --- |
| After loading | 703 MB | 693 MB |
| Median over the 120 dictations | about 1,305 MB | about 700 MB |
| Highest over the 120 dictations | about 1,325 MB | about 720 MB |
| After the 120-second clip | about 2,975 MB | about 720 MB |
| After five short clips more | about 2,975 MB | about 720 MB |
| Time for the 120 dictations (one run of each) | 128.6 s | 142.3 s (about 11% slower) |

The cost is about 0.1 s per dictation here. Releasing the extra memory after each run (arena
shrinkage) was also tried. It was faster than switching the arena off in all three alternating runs
(126.2 s against 135.3 s on average) but rose to about 1,020 MB after long clips. Level memory was
preferred.

The GPU setup is unchanged: the arena stays on there.

### Memory on the graphics card

Read on the NVIDIA laptop (Windows 11 24H2) with `preview.8`, fp32 on the card, during real use, on
1 December 2026. The first row is an earlier reading from another build, for comparison. The second
row is a process that had run for 1.5 days. The rest are one new process, started that day.

| Reading | Private memory | Working set (peak) | Dedicated GPU memory |
| --- | --- | --- | --- |
| `preview.1`, soon after starting | 172 MB | 173 MB (212) | 1,946 MB |
| `preview.8`, after 1.5 days of use | 3,457 MB | 138 MB (603) | 3,036 MB |
| New process, just loaded | 2,816 MB | 396 MB (405) | 2,468 MB |
| After one 2-minute dictation | 3,510 MB | 436 MB (440) | 3,037 MB |
| Before a 10-minute sleep | 3,511 MB | 234 MB (440) | 3,034 MB |
| Just after waking | 3,511 MB | 3,265 MB (3,265) | 0 MB |
| After one short phrase | 3,515 MB | 3,202 MB (3,288) | 3,041 MB |
| About 10 minutes later | about 3,515 MB | 257 MB (3,289) | about 3,040 MB |

Memory is far above the early figures, but it is not a leak. About 2.8 GB private and 2.5 GB on the
card are in use as soon as the model has loaded, and the first 2-minute dictation raises them to about
3.5 GB and 3 GB. That is the level the 1.5-day process had reached, and later dictations, of mixed
lengths, added almost nothing. The CPU memory arena, or buffers that DirectML keeps, may explain why
the longest dictation sets the level; neither has been tested. Use over more than a day and a half
was not checked.

Sleep temporarily moves the card's memory into main memory. Just after waking, the card's memory read
0 MB and the working set (physical memory in use) read about 3.3 GB. After one short phrase the card
had its memory back, and Windows then trimmed the working set to about 250 MB over several minutes.
Private memory did not change. So for a few minutes after waking, a computer with little memory may
be short of it. Whether main memory is then truly used twice, or the figures overlap, was not
checked.

### Accuracy and speed with the model loaded

One 126-second recording of a 283-word technical script, one speaker, on the laptop, with `compare`:

| Setup | Transcribed in | Errors reported | Of which formatting | Likely misheard |
| --- | --- | --- | --- | --- |
| int8 on CPU | 14.55 s | 7 (2.5%) | 4 | 2, and "hosts" heard as "host" |
| fp32 on CPU | 17.16 s | 5 (1.8%) | 4 | "hosts" only |
| fp32 on the NVIDIA GPU | 5.84 s | 5 (1.8%) | 4 | "hosts" only |

Both technical terms int8 missed were right with fp32. One recording is too few to rank accuracy.
Speed here excludes loading, unlike the whole-run table above, and shows the GPU to be much faster
for a long clip. Short clips have not been compared this way.

### Real dictation on the laptop

CPU int8 with the arena off, reading a prepared script aloud:

| Audio | Transcribed in |
| --- | --- |
| 22.7 s | 1.90 s |
| 109.4 s | 11.97 s |

Afterwards the app held 730 MB of private RAM (708 MB was read soon after startup on the earlier
build). Physical memory had peaked at 1,449 MB, which includes the transcriptions themselves. This is
one reading, so slow growth over a day of use is not ruled out.

Across about 280 words there was one clear error (a product name cut short), besides differences in
capitals, punctuation and how numbers were written. One speaker, one script, int8 only.

### int8 on the GPU

int8 also runs on the GPU path (it initializes and gives the right text), but it is the slow
combination on DirectML, so `auto` keeps int8 on the CPU.

## Compared with Oravo 0.4

Measured on 29 November 2026: the `v0.4.2` release exe (Python) against Oravo on .NET 10 (a local
build made before `preview.6`). One Windows 11 computer (Intel Core i5-1145G7), int8 on the CPU, ONNX
Runtime 1.24.4 in both. The audio is the synthesized speech in the test fixtures, repeated for the
longer clips.

| Measure (lower is better) | 0.4.2 | C# |
| --- | --- | --- |
| Startup (`--version`) | 3.56 s | 0.24 s |
| Cold start to transcript, 6.7 s clip | 8.6 s | 4.9 s |
| Model load | 4.4 s | 3.5-3.6 s |
| Transcribe 6.7 s of audio, model loaded | 0.37-0.44 s | 0.48 s |
| Transcribe 29 s of audio, model loaded | 1.7-1.9 s | 2.1 s |
| Transcribe 73 s of audio, model loaded | 6.5-6.7 s | 6.7-7.0 s |
| Private memory, idle 30 s after starting `run` | 975 MB (two processes) | 691 MB |
| Download | 72 MB exe | 23 MB zip (52 MB unzipped) |

Both gave identical transcripts for the three clips. The tray app's second process, which reports
crashes, was added later and used about 10 MB.

- Startup and cold start are medians of five runs of each exe, alternating, after one run that was
  not counted.
- Model load and the model-loaded times come from small test programs (not in the repository) that
  call each app's transcription code: the Python source of `v0.4.2`, and `Oravo.Core`. Each time is
  the median of five runs after one warm-up; ranges cover two alternating rounds. They are not
  timings of live dictation.
- Memory was the same to within 1 MB in two rounds.
