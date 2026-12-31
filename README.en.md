# KeyHold

[简体中文](README.md) · English · [User guide (Chinese)](使用说明.md) · [Changelog](CHANGELOG.md)

KeyHold is a keyboard and mouse macro tool for **Blue Archive on Windows 11 x64**. Use the built-in battle presets or bind a key to a point in the game. By default, holding the key moves the cursor to that point and holds the left mouse button until you release the key.

**[Download v0.7.0 stable for Windows x64](https://github.com/FrancisRi/KeyHold/releases/download/v0.7.0/KeyHold-v0.7.0-win-x64.zip)** · [SHA-256 checksums](https://github.com/FrancisRi/KeyHold/releases/download/v0.7.0/SHA256SUMS.txt) · [Release notes](https://github.com/FrancisRi/KeyHold/releases/tag/v0.7.0)

[Try the v0.7.1 pre-release](https://github.com/FrancisRi/KeyHold/releases/tag/v0.7.1) to test desktop clicks and dragging after the game closes while KeyHold stays open. Input diagnostics remain off by default.

## Quick start

1. **Extract the full ZIP into a new folder** and run `KeyHold.exe`. KeyHold starts paused and uses the system .NET Framework 4.8 or 4.8.1. When upgrading, exit the old instance from the tray first. Keep the EXE, DLLs and configuration files from the same build together.
2. Open **Preset keys** to review the defaults. **Battle presets work even when the grid is empty.** To use only your own bindings, clear **Enable battle presets** and save the profile.
3. Switch to `BlueArchive.exe`. Macros run only while the game window is in the foreground. A ready profile activates automatically. Switching away cancels actions and releases inputs held by KeyHold. Press a macro key again after returning to the game.
4. Press **F12** at any time for an emergency stop. After a manual pause or emergency stop, switching back to the game leaves macros paused. Press **F8** in the game to resume, or start a new three-second countdown in KeyHold.

| Global shortcut | Action |
| --- | --- |
| **F6** or Ctrl+F10 | Pause and capture the cursor position in the game without clicking. Normally this adds a candidate. Hand calibration and action editors receive the point directly when waiting for one. |
| **F8** | Pause macros, or enable them while the game is in the foreground. |
| **F12** or Ctrl+F9 | Stop immediately, cancel pending actions and release keys and mouse buttons held by KeyHold. |

F6, F8 and F12 are reserved. The two Ctrl shortcuts remain available with battle presets off. Change them in **Preset keys**. Double-click the tray icon to pause macros and reopen settings. **Sound cues** distinguish activation, pause, emergency stop and errors without an in-game overlay.

## Default battle controls

The [23 factory presets](examples/baauto-keys.json) include the two Ctrl shortcuts above and the 21 in-game actions below.

| Key | In-game action |
| --- | --- |
| Q, W, E, T, Y | Select skills 1–5 respectively. |
| Hold 1, 2, 3, 5, 6 | Repeatedly select the corresponding skill and click at the cursor. Release to stop. **5 triggers skill 4 and 6 triggers skill 5.** |
| A, S, D, F, G | Play skills 1–5 from pause, once per press. |
| Space | Send Esc once to toggle the in-game pause. |
| ↓ or ↑ | Send Esc twice with a default gap of 16 ms or 50 ms respectively. |
| Back or forward mouse button | Toggle AUTO or speed respectively. |
| Hold the right mouse button | Repeat left clicks at the cursor until released. |

**Presets take priority over custom rows.** For example, E selects skill 3 by default. To use E for a custom macro, rebind or disable that preset first. KeyHold highlights conflicting rows in red and keeps their settings while skipping them. Turning off **Block macro keys in the target app** lets the original keystroke reach the game as well.

<details>
<summary>How to adjust the repeat speed for skill 1 only</summary>

Open **Preset keys**, select **Skill repeat 1** and enable **Custom timing**. Leave **Key to click** at 0 ms and change **Click to next cycle** from 16 ms to 30 ms. Choose **Confirm and apply**, then save the profile. Other skills keep their own intervals.

![Custom timing for skill 1 with a 30 ms wait after each click](docs/screenshots/v0.7.0-presets-en.png)

</details>

## Bind a key to a target

1. In the game, move the cursor over a target and press **F6**. Repeat to collect more points.
2. In KeyHold, choose an empty **Custom** row. Click **Import** in its **Candidates** column and pick the point. When prompted, press an unused key such as **Z**.
3. Make sure the row is on and click **Save profile**. Return to the game, hold Z to test the target and release Z to let go of the left mouse button.

![KeyHold v0.7.0 with percentage coordinates, a captured candidate and the Diagnostics menu](docs/screenshots/v0.7.0-main-en.png)

Z, X and C are sample bindings in this screenshot. **Hold Z, then press X.** The cursor moves from the left target to the center while the left mouse button stays down. Release Z first and X stays in control. Release X first and the left mouse button comes up immediately. To activate Z again, release and press it again.

- **Capture by clicking.** Choose **+ Record** to add a candidate or **Record to row** to update a coordinate row that already has a key. Click inside the game client area within 15 seconds. Press Esc to cancel. A row without a key keeps the point as a candidate. A click on the title bar or another app cancels capture and passes through.
- **Customize actions.** Each profile supports up to 15 custom single-key macros. Select **Edit** in a custom row to choose a hold or a single click, with up to 10 actions before and 10 after it. You can add key taps, clicks and cursor moves. A quick tap lets a finite sequence finish. A newer macro press or an emergency stop cancels it.
- **Battle actions.** For Fast play, open **Review timing** and confirm the refresh rate, game FPS and VSync setting. For Hand target, use **Calibrate hand** to mark the hand area, then capture the destination separately.

## Window changes and older profiles

New points use percentages of the game client area, excluding the title bar and borders. The top left is `(0%, 0%)` and the center is `(50%, 50%)`. Moving or resizing the window or changing fullscreen resolution cancels the current action. Once the window settles, the next trigger uses the new dimensions. Recheck targets and hand calibration if the game adds black bars, rearranges controls or changes UI scale.

**Legacy integer coordinates still use desktop pixels.** Restore the original game window position and size, press F6 in the game, then choose **Convert pixels** in KeyHold. Review the result and save under a new name. Recapture points if you cannot restore the original layout. KeyHold reads v1–v3 profiles. Older releases cannot read v4 profiles containing percentage coordinates.

| File | Where to import it |
| --- | --- |
| [Custom actions](examples/personalized-example.json) or [battle profile](examples/battle.json) | **Import JSON** in the main window. Recapture sample targets before use. The battle example disables the default battle presets. |
| [BAauto v2 presets](examples/baauto-keys.json) | **Preset keys** → **Import keys and timing**. Key assignments are shared across profiles. Save the profile to keep its custom intervals. |

Profiles are stored in `%LOCALAPPDATA%\KeyHoldMacro\Profiles`. Open [KeyHold 功能与使用指南.html](KeyHold%20功能与使用指南.html) next to the EXE for offline examples and a timing calculator in Chinese.

## Troubleshooting and input diagnostics

- **Macros stay paused when you return to the game.** Check that `BlueArchive.exe` is in the foreground and read the status bar. After a manual pause, press F8 in the game. Resolve any profile loading or timing confirmation prompt first. Switching the interface language preserves a manual pause or emergency stop.
- **The game occasionally misses an input.** Pause macros and choose **Diagnostics** → **Enable for this session**. Reproduce the issue, pause promptly, then select **Tracing** → **Export trace**. For ↑, two `KeyPulse key=Esc sent=2/2` entries in one sequence mean Windows accepted both Esc presses and releases. Check the in-game response to see whether both took effect.

Tracing is off by default. When enabled, it keeps the latest 4,096 macro and control events in memory. It excludes ordinary typing, cursor coordinates and window titles. Disabling tracing or exiting clears the buffer. Review the recorded macro keys and timing before sharing an export.

KeyHold uses Windows hooks and `SendInput`. Run KeyHold and the game at the same privilege level. Exclusive fullscreen, mixed-DPI displays and game input handling can affect results. When [reporting an issue](https://github.com/FrancisRi/KeyHold/issues), include the Windows version, display scaling, reproduction steps and a redacted trace if available.

## Build and test

The UI uses WinForms on .NET Framework 4.8. The Rust worker handles input hooks, window checks, action scheduling and input release. Install the x64 .NET 8 SDK and [rustup](https://rustup.rs/). The first dependency restore needs access to NuGet. Run these commands in Windows PowerShell.

```powershell
git clone https://github.com/FrancisRi/KeyHold.git
cd KeyHold
rustup toolchain install stable-x86_64-pc-windows-gnu --profile minimal
.\tools\Build.ps1
.\tools\Build.ps1 -Test
```

- Build output goes to `.build\desktop`. You can also run `Build.cmd` or `Test.cmd`. Exit any running instance before using `Start.cmd` to build incrementally and launch.
- Default tests use simulated input and send no keystrokes or clicks to the game. UI tests need a Windows desktop. See the [test and source notes](使用说明.md#自检与源码) in Chinese.
- `.\tools\Package.ps1` builds a portable ZIP in a clean staging directory and generates a SHA-256 checksum file.

## License

[MIT + NO CLAUDE License (MITNC-1.0)](LICENSE), copyright © 2026 FrancisRi.
