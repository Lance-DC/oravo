# Oravo

Push-to-talk dictation for Windows. Hold a key, speak, release, and your words are typed into the
window you are using. Speech recognition is NVIDIA Parakeet running on your own computer.

Oravo runs from an icon in the notification area. It recognizes English.

## Install

1. Download `Oravo-<version>-win-x64.zip` from the
   [latest release](https://github.com/Lance-DC/oravo/releases/latest).
2. Unzip its folder somewhere permanent, such as `%LOCALAPPDATA%\Programs\Oravo`, and keep the files
   together. Nothing else needs to be installed.
3. Double-click `Oravo.exe`. The program is not code-signed, so Windows may warn you: choose
   **More info**, then **Run anyway**.
4. Look for the round icon with a red dot (it may be in the overflow menu). The first time, Oravo asks
   to download the speech model (about 660 MB, once). Choose **Yes**.
5. When the icon's tooltip says it is ready, hold **Right Ctrl**, speak, and release.

To update, quit Oravo from the tray menu and copy the new files over the old ones.

## Using it

Click the tray icon to:

- start Oravo when you sign in
- edit, reload or reset the settings (hotkey, microphone, typing speed and more)
- use a graphics card instead of the processor
- see and remove downloaded models
- open a console that shows what Oravo is doing, or quit

`README.txt` in the zip describes every setting, pasting instead of typing, measuring accuracy and the
commands. The same text is in [dotnet/packaging/README.txt](dotnet/packaging/README.txt).

## Privacy

- Audio is transcribed on your computer. Oravo's own code sends no audio, text or usage data anywhere,
  and there is no account or cloud API.
- Audio is held in memory only and is never written to disk.
- Oravo goes online only to download a speech model, when you ask or agree. The files come from a
  fixed revision on Hugging Face and are checked against known SHA-256 digests.
- ONNX Runtime, which runs the model, has telemetry on by default in its Windows builds. Oravo turns it
  off before using it; anything recorded while the library starts may not be covered.
- DirectML, Microsoft's graphics card library that ships with Oravo, may collect data under its
  license, and Oravo has no switch for that. What Windows sends to Microsoft depends on your diagnostic
  data settings (Settings > Privacy & security > Diagnostics & feedback).

## Requirements

- 64-bit Windows 11. Oravo is tested on Windows 11 only; Windows 10 is not supported.
- A microphone, and permission for apps to use it.
- About 0.7 GB of disk space for the model, plus about 50 MB for the program.
- About 700 MB of memory while running on the processor.

A graphics card is not needed. With a dedicated one, the full-precision model (a further 2.4 GB
download) can be much quicker for long dictations.

## Limitations

- Text is typed one character at a time, about 6 seconds for 200 characters, because the current
  Windows Notepad garbles faster typing. Pasting instead is optional and experimental, and not for
  confidential text.
- Oravo cannot type into programs running as administrator. Do not run Oravo as administrator to get
  around this: everything it loads would then run with full rights.
- If you switch to another window while Oravo is typing, it stops, so the rest does not land in the
  wrong place. **Open console** shows the full text.
- A single recording is at most 120 seconds unless you change `max_seconds`.

## Development

Oravo is written in C#. With the .NET 10 SDK:

```powershell
cd dotnet
dotnet build Oravo.sln -c Release
dotnet test Oravo.sln -c Release
powershell -ExecutionPolicy Bypass -File tools/package.ps1   # the release zip
```

[dotnet/README.md](dotnet/README.md) covers how it works, what has been tested, and measurements.

## License

Oravo is released under the [MIT License](LICENSE), copyright (c) 2026 Lance Taylor.

Third-party components keep their own licenses; see [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
Speech recognition uses NVIDIA's Parakeet model (CC-BY-4.0), converted to ONNX by
[istupakov](https://huggingface.co/istupakov). The model is downloaded separately and is not part of
this repository.
