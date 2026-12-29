# KeyHold

[简体中文](README.md) · English · [Offline guide in Chinese](KeyHold%20功能与使用指南.html)

After extracting the portable ZIP, open **KeyHold 功能与使用指南.html** next to `KeyHold.exe` in a browser to view the key map, examples and timing calculator offline.

A background keyboard and mouse macro tool for **Windows 11**. Map a single key to a position in the game window. Pressing it moves the cursor and holds the left mouse button; releasing it releases the button. Add before-actions and after-actions to customize each key.

KeyHold uses WinForms on .NET Framework 4.8 and a Rust worker for the macro engine, keyboard hook, scheduling and simulated input. **KeyHold always starts paused** and runs without an in-game overlay.

**KeyHold v0.7.0 runs macros only while BlueArchive.exe is in the foreground.** Switching to the game enables a ready profile automatically. Switching away releases inputs. After a manual pause or emergency stop, press F8 in the game to resume. Moving or resizing the window cancels pending actions. After the window settles, KeyHold maps saved percentages to the new client area.

**KeyHold v0.7.0 is the stable release.** The repackaged ZIP updates only the documentation. The tested ABI 9 binaries are unchanged. If you already use ABI 9, you can keep your installation. If you use the original ABI 8 build or an older version, exit KeyHold and extract the full ZIP to a new folder. Keep the EXE and DLL together. To investigate a missed input, pause macros, open **Diagnostics** and enable tracing for this session. Reproduce the issue, pause again and export from the same menu. The worker keeps the last 4,096 macro and control events in memory. Disabling tracing or exiting discards them. The trace excludes ordinary typing, coordinates and window titles. A successful Windows submission cannot confirm that the game processed the input.

## Features

- All 23 [BAauto preset keys](examples/baauto-keys.json) are enabled by default. Record shortcuts and mouse buttons, match modifiers exactly, or import and export BAauto v2 keys and timing. Presets take priority over conflicting custom rows. Clear **Enable battle presets** to keep an older layout. Emergency stop (Ctrl+F9) and point recording (Ctrl+F10) are configured separately.

- Battle macros include fast play, skill repeat, pinned points, click and return, frame pause, play from pause and hand targeting. Import the [example profile](examples/battle.json), review timing and use F6 to capture the hand’s top left and bottom right corners. Capture the release target separately. Fast play uses four stages based on refresh rate with VSync or game FPS plus a 20% frame-time margin without it. Profiles with client coordinates use version 4.

- Named profiles with up to 15 single-key macros and JSON import/export.
- For skills 1–5, tap `Q W E T Y` to select, hold `1 2 3 5 6` to repeat, or tap `A S D F G` to play from pause. Repeat uses 0 / 16 ms gaps. Play from pause uses 10 / 7 / 7 ms gaps. Existing bindings and saved intervals are preserved.
- To adjust the default 1 key only, open **Preset keys**, select **Skill repeat 1**, enable **Custom timing**, and edit **Click to next cycle**. Apply and save the profile.
- A newer macro key takes over a continuous mouse hold by moving the cursor. Releasing the older key does not interrupt it.
- Up to 10 before-actions and 10 after-actions per key: key taps, coordinate clicks and moves, with independent durations and gaps.
- Main action modes: Hold until key release or Single click. A quick tap completes a finite personalized sequence.
- Optional key interception, automatic pause on foreground-window changes, in-game point capture and a system tray menu.
- Native Windows window chrome, Fluent-style controls and system light/dark themes.
- English and Simplified Chinese UI, including customization, tray menus, status messages and validation errors.
- Distinct sound cues for enabled, paused, emergency-stop and error states, with a persistent mute option and safe audition.

![Lightweight main window with the battle example](docs/screenshots/desktop-en.png)

![English key customization](docs/screenshots/editor-en-dark.png)

## Download and use

Download the [stable v0.7.0 release for Windows x64](https://github.com/FrancisRi/KeyHold/releases/download/v0.7.0/KeyHold-v0.7.0-win-x64.zip). To roll back, download the [KeyHold v0.6.1 portable ZIP for Windows x64](https://github.com/FrancisRi/KeyHold/releases/download/v0.6.1/KeyHold-v0.6.1-win-x64.zip). Release notes and SHA-256 checksums are available in [Releases](https://github.com/FrancisRi/KeyHold/releases).

Requires Windows 11 x64. Extract the complete ZIP and run `KeyHold.exe` from that folder. The lightweight edition uses the system .NET Framework 4.8 or 4.8.1. Use a new directory so the old runtimes do not take up space.

1. Review **Preset keys**. For custom macros, enter a profile name and choose an unused key.
2. Position the cursor and press **F6** for each candidate. Click **Import** in the target row's **Candidates** column and select a point.
3. Save the profile. Switch to BlueArchive.exe to start automatically.
4. Hold the macro key to hold the left mouse button at its coordinate. Release the key to release the button.
5. Press **F12** for an emergency stop and release.

| Hotkey | Action |
| --- | --- |
| F6 | Pause and add a candidate without clicking. Explicit hand calibration and action capture still receive coordinates directly. |
| Ctrl+F10 | Alternate shortcut for F6. Change or disable it in Preset keys. |
| F8 | Start / pause |
| F12 | Emergency stop and release |

F6, F8 and F12 are reserved. If F6 still writes directly to a row, extract the new version into a new folder. Double-click the tray icon to reopen settings and pause macros.

**+ Record** also starts capture. Each recording intercepts one left click. Press Esc or F12 to cancel. Candidates stay in the current window until applied or removed. Closing the app or switching languages clears them. **Record to row** updates the selected coordinate row directly. Save the profile to keep applied points.

Sound cues are enabled by default: two ascending notes confirm a successful start, two descending notes announce a pause, and distinct three-note cues identify emergency stops and errors. A failed or canceled start never announces success. F6 and ordinary settings operations stay silent when macros are already paused. The **Sound cues** switch remembers your choice across profiles and restarts. **Test sound** cycles through all four cues without enabling macros; this explicit preview also works when automatic sounds are muted. Volume follows KeyHold's application volume in Windows. Verify that the cues are audible through your chosen output device in the target fullscreen application.

Choose **English** or **简体中文** in the upper-right language selector. On first launch, Chinese Windows UI cultures select Simplified Chinese; other cultures select English. Your choice is saved for later launches. Changing language pauses macros, prompts for unsaved changes, then updates the main window. Profile names and notes retain their original text. Native file dialogs follow the Windows language.

## Behavior and timing

For two keys E and F: E down moves to E and presses the left button; F down moves to F without releasing or pressing again; E up does nothing to the mouse; F up releases the button. Releasing the current key never restores an older key that is still held. Release and press that older key again to activate it.

Customization runs **before-actions → main action → after-actions** on key-down. Main Hold mode supports key taps and move actions afterward; independent after-clicks require main Single click mode.

A physical key release lets a finite sequence finish. If a before-action delayed the main Hold, releasing the trigger early turns that Hold into one timed click. An already-active persistent Hold still releases immediately on key-up. A newer macro press, pause, F6/F12, reconfiguration or focus-loss pause cancels the previous sequence immediately. Keyboard auto-repeat does not restart sequences.

The startup preset uses 160 Hz, 60 FPS and VSync on. Each fast play stage starts at **7 ms**. Enter your actual settings before use. New key taps use the first two phases. New clicks use the last two. Moves use the pin interval, initially 16 ms. Existing explicit timings stay unchanged. Skill repeat and mouse repeat have separate intervals. Custom durations accept 1–60,000 ms and gaps accept 0–60,000 ms. Gaps start when the previous action finishes. Macros without customization remain immediate.

New points use percentages of the game client area, excluding borders and the title bar. They follow moves, resizes and fullscreen resolution changes. Check targets after changes to letterboxing or the in-game layout.

Legacy integers still use desktop pixels. Restore the original game window position and size, press F6 inside the game, then choose **Convert pixels**. Check the captured dimensions and save the profile. Conversion leaves the profile untouched if any old point falls outside the sampled area. If the original layout is unknown, capture new points instead.

## Build and test

Install the x64 .NET 8 SDK and [rustup](https://rustup.rs/), then run in native Windows PowerShell:

```powershell
git clone https://github.com/FrancisRi/KeyHold.git
cd KeyHold
rustup toolchain install stable-x86_64-pc-windows-gnu --profile minimal
.\Build.cmd
.\Test.cmd
.\Start.cmd
```

The build publishes the WinForms app, JSON dependencies and Rust worker to `.build\desktop`. The first build restores packages from NuGet. Save and exit any running instance before using `Start.cmd`. It runs an incremental build and launches only on success. You can also run `KeyHold.exe` in that directory directly. Keep the entire output folder together for portable use. Invoke `tools/Build.ps1` directly for an unattended build, or pass `-Test` for the suite. Run `tools/Package.ps1` to build a portable ZIP with a SHA-256 checksum.

The default suites run **97 Rust tests** and **1,983 C# checks** (338 reference engine and profile/feedback checks, 32 reference worker checks, 1,613 production UI and bridge checks). The old C# engine and worker are test references only. Tests use simulated input to check key releases during skill repeat, rapid switching, paired key interception and emergency stops. UI checks need a Windows desktop. Existing version 1/2/3 JSON profiles remain compatible.

Run `tests/DesktopStartup.ps1` while the new configuration window is open and paused to check the paused state, live cursor coordinates and runtime modules.

Optional desktop checks are separate from `Test.cmd`: `ScrollInteractionTests.cs` moves the real cursor only inside its own preview; `StartupPaintTests.cs` displays preview windows and captures startup and restore/hover frames after key selection and a borderless fullscreen cover (not an exclusive display-mode switch). Both use previews without macro listeners.

Profiles remain in `%LOCALAPPDATA%\KeyHoldMacro\Profiles` for compatibility. The language choice is stored separately in `%LOCALAPPDATA%\KeyHoldMacro\language.txt`; automatic sound preferences use `sound-enabled.txt` in the same directory. The `KeyHoldMacro` source namespace and single-instance mutex are also preserved.

## Limitations and verification

Windows may reject simulated input when privilege levels differ. Some target applications ignore simulated input or use input paths that keyboard hooks cannot fully intercept. Exclusive-fullscreen compatibility and recognition of real input must be tested in the specific target application. No driver or process injection is used.

Automated checks do not establish universal compatibility. Real keyboard interception, mouse hold/release and F12 behavior in the target app, tray interactions, lock/sleep transitions, multiple monitors, negative coordinates, and DPI scaling still need manual verification. Start with an ordinary window before using an exclusive-fullscreen application.

See the [Chinese usage guide](使用说明.md) for the detailed verification history. Report problems through [GitHub Issues](https://github.com/FrancisRi/KeyHold/issues), including Windows version, display scaling and reproduction steps.

## License

[MIT + NO CLAUDE License (MITNC-1.0)](LICENSE), copyright © 2026 FrancisRi.
