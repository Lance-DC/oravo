Oravo
=====

Push-to-talk dictation that runs on your computer. Hold Right Ctrl, speak, release: the text is
typed into the window you are using.

Requires 64-bit Windows 11 (Windows 10 is not supported). Nothing else needs to be installed.

First run
---------
1. Unzip this whole folder somewhere permanent, for example %LOCALAPPDATA%\Programs\Oravo.
   Keep the files together.
2. Double-click Oravo.exe. There is no window: look for the round icon with a red dot in the
   notification area (it may be in the overflow menu).
3. If the speech model is not on this computer yet, Oravo asks to download it (about 660 MB, one
   time). Choose Yes; the icon's tooltip shows progress. If you chose No, use "Download speech
   model" in the tray menu when ready. A model downloaded by an earlier version of Oravo is reused.
4. Wait until the icon's tooltip says it is ready.

This program is not code-signed, so Windows may warn before running it for the first time: choose
"More info", then "Run anyway".

Tray menu
---------
Download speech model
                shown only while the model is missing. See "First run" above.
Repair speech model
                shown only if a model file is damaged. See "If something goes wrong" below.
Open console    shows what Oravo is doing, including errors. Closing that window leaves Oravo running.
Edit settings   opens the settings file in Notepad (see "Settings" below).
Reload settings applies the saved settings without quitting. It takes a few seconds.
Reset settings  puts every setting back to its default, after asking. The old file is kept.
Use graphics card (GPU)
                switches to the full-precision model on the graphics card, or back. See below.
Models          shows the downloaded models and their sizes, removes one that is not in use, or opens
                the folder. See "Removing models" below.
Start at login  starts Oravo when you sign in. Switch it off and on again if you move the folder.
Quit            stops Oravo.

If you switch to another window while Oravo is typing, it stops, so the rest does not land in the
wrong place; "Open console" shows the full text. Oravo cannot type into programs running as
administrator. Do not run Oravo itself as administrator to get around this: everything it loads
would then run with full rights.

Commands (in a terminal)
------------------------
.\Oravo.exe --help       list the commands and options
.\Oravo.exe run          dictate in the terminal instead of the tray
.\Oravo.exe devices      list microphones and graphics adapters
.\Oravo.exe config --init
                         create the settings file (%APPDATA%\oravo\config.json)
.\Oravo.exe transcribe recording.m4a
                         transcribe a recording (WAV, m4a, mp3 and others Windows can play)
.\Oravo.exe compare recording.m4a script.txt
                         measure accuracy (see below)

Settings
--------
To change a setting: choose "Edit settings" from the tray icon, change the value, save the file,
then choose "Reload settings". If something is wrong, a notification says what, and "Open console"
shows the full message.

The file is JSON. Keep text in double quotes; write true, false, null and numbers without quotes;
and separate the lines with commas, with none after the last one. In a folder path, write each
backslash twice.

To start over, for example after deleting something by mistake, choose "Reset settings". Your
previous file is saved next to it as config.json.bak (in %APPDATA%\oravo), replacing any earlier
backup. No backup is made of an empty file or one that already holds the defaults.
A setting that is missing from the file has its default value.

Setting          Default      Allowed values
---------------  -----------  ------------------------------------------------------------------
"hotkey"         "ctrl_r"     Key or keys to hold while speaking; join several with +, as in
                              "ctrl+shift+space". Names are listed below. The key still reaches
                              the program you are using, so choose one that types nothing.
"input_device"   null         null for the Windows default microphone, or a number or part of a
                              name from ".\Oravo.exe devices", such as "USB".
"quantization"   "int8"       "int8" (smaller, quickest on the processor) or null for the full-
                              precision model, which must be downloaded first (see below).
"device"         "auto"       "auto" (graphics card only with the full-precision model), "cpu",
                              or "gpu".
"gpu"            null         Which graphics adapter: null picks one (NVIDIA first), or a number
                              or part of a name from ".\Oravo.exe devices".
"trailing_space" true         true adds a space after each phrase.
"indicator"      true         true shows the small "Recording" marker at the top of the screen.
"type_delay_ms"  20           Pause after each typed character, 1 to 1000 milliseconds. Lower
                              types faster, but Notepad garbled text at 10 on one test computer.
                              0 pastes instead: see "Typing or pasting" below before using it.
"min_seconds"    0.3          Shorter recordings are ignored.
"max_seconds"    120          Longest single recording; anything after it is dropped.
"model"          "nemo-parakeet-tdt-0.6b-v2"
                              The speech model, for English. Leave it as it is.
"model_dir"      null         null for the usual model folder, or another folder.
"sample_rate"    16000        Must stay 16000.
"offline"        true         Has no effect; left over from Oravo 0.4.

Key names:  ctrl ctrl_l ctrl_r  shift shift_l shift_r  alt alt_l alt_r alt_gr  cmd cmd_l cmd_r
            (cmd is the Windows key)  f1 to f24  a to z  0 to 9  space enter tab esc backspace
            insert delete home end page_up page_down up down left right menu pause
            print_screen caps_lock num_lock scroll_lock

Measuring accuracy
------------------
Record yourself, ideally with your usual microphone, for up to about two minutes. Put exactly what
you said in a text file, then run:

    .\Oravo.exe compare recording.m4a script.txt

It transcribes the recording with each model you have downloaded (the default int8 and, if present,
full precision), shows each one's word error rate, and lists where it differs from your text.
Capitals and punctuation are ignored; numbers count as written, so "two" and "2" differ. It uses the
processor unless you add --device, so that only the model differs. Use several recordings before
drawing conclusions.

Typing or pasting
-----------------
Oravo types what you dictate, one character at a time, and never uses the clipboard. A long
dictation takes a while to appear: about 30 ms per character.

Setting "type_delay_ms" to 0 makes Oravo paste instead, which is instant. It puts the text on the
clipboard, presses Ctrl+V, and half a second later puts back what was there before (or clears it).
The text is marked so that Windows leaves it out of clipboard history (Win+V) and cloud clipboard
sync. But for that half second other programs can read it, and some may ignore the marking: other
clipboard managers, and Remote Desktop, which copies the clipboard to the computer you connect from.
Do not use pasting for confidential dictation. Ctrl+V also does not paste everywhere, such as in some
terminals and games.

Using the graphics card
-----------------------
Choose "Use graphics card (GPU)" from the tray icon. If the full-precision model (about 2.4 GB) is
not on this computer, Oravo asks and then downloads it; dictation keeps working meanwhile, the icon's
tooltip shows progress, and "Cancel model download" stops it. Oravo then switches over. Choose the
item again to go back to the processor. If it cannot start on the graphics card, it puts your
previous settings back.

With a dedicated graphics card this can be much faster: on a laptop with an NVIDIA RTX A1000, a two-
minute recording took 6 seconds on the card against 15 on the processor, with fewer recognition
errors. It needs more memory, though. On that laptop Oravo used about 2.5 GB of graphics memory as
soon as the model had loaded, and about 3 GB after the first two-minute dictation; it stayed there
over a day and a half of use. Windows had then also set aside about 3.5 GB of main memory for it,
against about 0.7 GB on the processor. Usually only a small part of that was physically in use. But
after the computer woke from sleep, about 3.3 GB was in use for a few minutes before Windows trimmed
it. With integrated graphics the card was slower and used more memory than the processor.

By hand, the same is: run ".\Oravo.exe download --precision fp32", set "quantization": null in the
settings file, then reload.

Removing models
---------------
Under "Models" in the tray menu, each downloaded model is listed with its size. Choosing one removes
it, after asking; the one in use cannot be removed. Nothing is lost for good: Oravo offers to
download it again when it is needed. A folder you named in "model_dir" is not listed or changed.

If something goes wrong
-----------------------
Damaged speech model: Oravo checks the model files each time it loads them. If one is damaged, it asks
to download it again. If you choose No, use "Repair speech model" in the tray menu later.

If Oravo stops because of an error, a message says so; start it again. More details may be in Windows
Event Viewer, under Windows Logs > Application. To do this, a second small Oravo process runs
alongside the first, so Task Manager shows two.

Privacy
-------
Your speech is turned into text on this computer. Oravo's own code sends no audio, text or usage data
anywhere. It goes online only to download a speech model, when you ask or agree.

ONNX Runtime, the Microsoft library that runs the model, has telemetry on by default; Oravo turns it
off, though anything recorded while the library starts may not be covered. DirectML, the Microsoft
graphics card library included here, may collect data under its license, and Oravo has no switch for
that. What Windows sends to Microsoft depends on your settings under Settings > Privacy & security >
Diagnostics & feedback.

License and credits
-------------------
Oravo is released under the MIT License, copyright (c) 2026 Lance Taylor; see LICENSE.txt.
Third-party software licenses are in the "licenses" folder.

Speech recognition uses NVIDIA's Parakeet model, converted to ONNX by istupakov. The model is not
part of this download. It is licensed under Creative Commons Attribution 4.0 (CC-BY-4.0):
https://creativecommons.org/licenses/by/4.0/
https://huggingface.co/nvidia/parakeet-tdt-0.6b-v2
