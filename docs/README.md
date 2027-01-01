# G-Helper Extra Buttons

A personal, Windows-first fork of **[G-Helper](https://github.com/seerge/g-helper)**, originally developed and maintained by **[seerge](https://github.com/seerge)** and the G-Helper contributors.

This repository documents **only the additions and changes made in this fork**. All original functionality, credit, and copyright remain with the upstream project and its respective contributors. This is not an official G-Helper or ASUS release.

<p align="center">
  <a href="https://github.com/ahmedmo811v-coder/g-helper-extra-buttons/releases/latest">
    <img src="https://img.shields.io/github/v/release/ahmedmo811v-coder/g-helper-extra-buttons?label=Latest%20Version&style=for-the-badge&color=2ea44f" alt="Latest Version" />
  </a>
  <br />
  <br />
  <a href="https://github.com/ahmedmo811v-coder/g-helper-extra-buttons/releases/latest/download/GHelper.exe">
    <img src="Download.png" alt="Download Latest Release" width="240" />
  </a>
  <br />
  <strong>
    <a href="https://github.com/ahmedmo811v-coder/g-helper-extra-buttons/releases/latest/download/GHelper.exe">Direct GHelper.exe</a>
    ·
    <a href="https://github.com/ahmedmo811v-coder/g-helper-extra-buttons/releases/latest/download/GHelper.zip">Portable GHelper.zip</a>
    ·
    <a href="https://github.com/ahmedmo811v-coder/g-helper-extra-buttons/releases/tag/v0.295.5">Release notes &amp; checksums</a>
    ·
    <a href="https://github.com/ahmedmo811v-coder/g-helper-extra-buttons/releases">All releases</a>
  </strong>
</p>

## Fork changelog

### [v0.295.5](https://github.com/ahmedmo811v-coder/g-helper-extra-buttons/releases/tag/v0.295.5) — Fix Daxi app-linking freeze, menu crash and restore one-click updates

- Fixed an application hang when opening the file picker via **+ Add .exe...** (**Linked apps**) or **Browse...** (**App / URL / Text**). Because `Program.Main` runs on an MTA thread, file pickers in Daxi settings now run on a dedicated STA thread (with a local owner inheriting always-on-top state) via `PickFileAsync`, keeping the UI thread responsive.
- Fixed an unhandled `ObjectDisposedException` when clicking items in or closing `CustomContextMenu` (**Running apps...**, **More ⋯**, and main-window **More devices...**) by deferring menu disposal with `BeginInvoke` instead of disposing synchronously inside `Closed`.
- Restored upstream G-Helper's one-click self-update on the footer version/update link (and update prompt), targeting this fork's GitHub releases (`GHelper.zip`) and waiting on the exiting process ID before extracting and relaunching `GHelper.exe`.
- Added regression tests covering deferred menu disposal and invoking `PickFileAsync` from an MTA thread.

### [v0.295.4](https://github.com/ahmedmo811v-coder/g-helper-extra-buttons/releases/tag/v0.295.4) — Daxi settings redesign and dialog fix

- Reorganized Daxi settings into compact device/profile controls above a two-column button list and action editor. Button names and assigned actions appear on the same row, with full-value tooltips and cyan selection highlighting.
- Moved profile copy, rename, reset and delete into **More**. **Linked apps** now opens a separate dialog with application icons, full executable paths and a Remove button for each application.
- Moved Standard Mouse Mode and connection details into **Advanced**, with diagnostics prepared on demand. All four action categories, shortcut recording, presets and custom assignments remain available.
- Position the mouse window beside G-Helper where space permits, save its size and position, and recover saved positions after display changes. The layout supports both themes and display scaling.
- Fixed **Linked apps** and **Advanced** opening behind the mouse window when **Always on top** was enabled. Ownership and the always-on-top state are set before the native dialog is created. Nested diagnostics and profile naming dialogs use the same setup.

Profiles, saved assignments, pointer-speed restoration and hardware routing retain their existing behavior. Selecting an editing profile does not select the active mouse profile.

Local UI validation covers native 125% scaling, a simulated 175% DPI change, saved window bounds, application unlinking and repeated disposal with stable USER/GDI resources. Actual modal tests verify native ownership, relative window order, enabled states and return of control with Always on top both enabled and disabled, including nested diagnostics. The original hidden-dialog failure was reproduced before the fix. Physical-device acceptance testing remains separate from these isolated checks.

To check modal behavior specifically, run from an interactive Windows desktop:

```powershell
$env:GITHUB_ACTIONS = 'true'
dotnet run --project tests/DaxiIntegrationTests -c Release -- --modal-only --output=build/modal-checks
dotnet run --project tests/DaxiIntegrationTests -c Release -- --modal-only --dark --simulate175 --output=build/modal-checks/dark-175
```

### [v0.295.2](https://github.com/ahmedmo811v-coder/g-helper-extra-buttons/releases/tag/v0.295.2) — Daxi MX Pro 1 integration

Daxi Control v0.6.0 functionality is integrated into G-Helper's process. Connect the Daxi receiver or Bluetooth mouse and open **Daxi MX Pro 1** under **Peripherals**. The tray menu also has **Daxi mouse settings...**, including when the device is disconnected. More than three peripherals are accessible through **More devices...**.

- Direct Daxi HID redirection, Extra / Show Desktop, wheel tilt and the side wheel use the existing Daxi protocol, independently of ASUS mouse commands. Primary left/right clicks stay native. Normal vertical scrolling is separate from side-wheel input.
- Assign shortcuts (including single keys and modifiers), clicks, scroll, media/system actions, applications, websites or text. Presets and shortcuts save immediately; custom targets use **Apply**. **Identify Button on Mouse**, **Replace original button action**, **Test action** and reset are available.
- Create, copy, rename, reset or delete profiles and link full `.exe` paths using a file picker or **Running...**. The mouse follows the window under the cursor, even when another app has keyboard focus. Selecting an **Editing profile** changes only the editor. Desktop, Taskbar and unlinked apps use permanent **Default**.
- A profile can set **Windows pointer speed** from 1–20. This affects all pointing devices and is separate from hardware DPI. Pause, disconnect, lock/suspend and exit restore the previous speed, preserving changes made outside G-Helper.
- Closing the settings window releases its UI and leaves enabled assignments running. No second executable, tray icon, service, runtime, database or plugin framework is included. Without a connected mouse, enabled fallback or active assignments, the component has no input registration, hooks or profile polling. Cursor movement is throttled and cached; an 800 ms check runs only when linked profiles need it, covering windows changing beneath a stationary cursor. Conflict checks run while the mouse editor is open and at device refresh.
- Direct mode accepts only identified Daxi endpoints. **Use Standard Mouse Mode (all mice)** explicitly enables global mouse fallback if direct hardware is unavailable. Keyboard suppression remains disabled; imported `Key:` actions accept Daxi-origin raw input and leave ordinary keyboards native. Raw input alone cannot suppress an original standard input action. In direct mode a replacement requiring hardware takes effect after the mouse confirms the mask.
- The editor uses G-Helper's existing controls and light/dark themes, with resizing and scrolling. Tests cover native 125% display DPI and simulated 175% DPI changes.

On first use, all profiles, app links, button bindings, pointer speeds and active/paused state are imported from `%LOCALAPPDATA%\DaxiControl\`. Older `bindings.json` / `profile.json` also migrate. The original files are preserved. The new `daxi-profiles.json` lives beside G-Helper's selected `config.json`; `daxi_active` and `daxi_standard_fallback` are stored in that configuration. An existing destination is never imported again. Unreadable data is preserved and editing is blocked until it is recovered.

Close standalone **Daxi Control** and **Mouse Assistant**, then select **Refresh** before enabling the integrated controls. Detection of either application keeps G-Helper's Daxi actions paused to avoid competing device writes. Mouse Assistant has an explicit **Stop Mouse Assistant** control; no competing program is stopped automatically. G-Helper retains its own startup and tray lifecycle.

Build and verify with the .NET 10 SDK:

```powershell
$env:GITHUB_ACTIONS = 'true' # Skip the existing build target that closes a running G-Helper
dotnet build app/GHelper.csproj -c Release
dotnet run --project tests/DaxiIntegrationTests -c Release -- --output=build/daxi-tests
dotnet run --project tests/DaxiIntegrationTests -c Release -- --output=build/daxi-tests/dark-175 --dark --simulate175
dotnet run --project tests/AdrenalinButtonSmoke -c Release
```

The tests reuse Daxi's protocol/profile/shortcut/pointer-speed checks and add one-time import, corrupt-file preservation, independent runtime/view lifecycle, cursor-based resolution, action dispatch, light/dark layout, DPI changes and idle-resource checks. Pointer-speed tests use an in-memory controller and do not change Windows speed. Optional `--inspect-device` verifies the user's import into a temporary destination and performs read-only discovery while the standalone app provides an ownership guard. The test harness does not run G-Helper's laptop hardware/startup routines.

Physical Extra/side-wheel behavior, USB/Bluetooth reconnect and whole-application CPU/RAM under real input still require live acceptance testing. The existing Z13 input dispatcher and upstream license/attribution are retained. The standalone Daxi repository and its uncommitted cursor-resolver changes remain untouched; the local resolver implementation was reused.

### [v0.295.1](https://github.com/ahmedmo811v-coder/g-helper-extra-buttons/releases/tag/v0.295.1) — AMD Adrenalin launcher

- Added an **AMD Adrenalin** button above the main window's footer controls.
- The button appears only when AMD Software is installed and opens the existing application on demand.
- No additional background process or continuous polling.
- Version checks point to this fork; v0.295.5 restores one-click self-updates from the footer version/update link.

## Requirements

Windows x64 with the .NET 10 Desktop Runtime. Custom releases are unsigned and include a SHA-256 checksum file. Review the release notes before installing; close your running G-Helper before starting the new build.

## Upstream project and license

- [Original G-Helper repository and documentation](https://github.com/seerge/g-helper)
- [Original developer: seerge](https://github.com/seerge)
- [Upstream contributors](https://github.com/seerge/g-helper/graphs/contributors)
- [Original project support](https://g-helper.com/support)
- [GNU GPL-3.0 license](../LICENSE)

This fork retains the upstream license and copyright notices. It does not claim ownership of original G-Helper features or upstream code signing.

## Release convention

Each future fork release has a matching version tag, downloadable build, checksum file and a changelog entry describing **only new or changed fork-specific features**. Credit upstream fixes and contributors when integrating them; refer readers to the original project's documentation for inherited functionality.

The fork's release workflow validates that the tag matches `AssemblyVersion`, builds the source, runs the isolated Daxi core checks, and publishes unsigned Windows x64 `GHelper.exe`, its `GHelper.dll.config` sidecar, `GHelper.zip` and `SHA256SUMS.txt` assets. The ZIP includes the executable and sidecar. Desktop UI and physical-device checks are recorded separately; CI does not claim live hardware coverage.
