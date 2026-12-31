# QuickMPV

QuickMPV is a Windows front end for [mpv](https://mpv.io/) with a compact playback overlay, timeline previews, selectable themes, and support for NVIDIA RTX video processing.

## Get started

These instructions cover QuickMPV 1.2.0. QuickMPV requires Windows 10 or 11 x64. You need an internet connection for the first mpv engine download.

1. On the [QuickMPV releases page](https://github.com/technicallyalex/QuickMPV/releases), choose your version and run its Windows x64 setup file. For this build, run `QuickMPV-1.2.0-Windows-x64-Setup.exe`.
2. Choose your optional setup settings and select **Install**. Setup installs for your Windows account and adds a Start menu shortcut.
3. If setup offers to open Windows Default apps, choose your file associations, then start QuickMPV from the Start menu. Otherwise, select **Yes** to open QuickMPV.
4. Select **Yes** to download and install mpv. QuickMPV checks the published SHA-256 digest. If you decline, launch QuickMPV again to retry. [mpv Windows builds](https://github.com/shinchiro/mpv-winbuild-cmake/releases)
5. Drop a file into the player or press **Ctrl+O**. Press **Ctrl+,** for Preferences or **Ctrl+I** for playback stats.

Upgrades keep your engine, preferences, and `mpv.conf`. For shortcuts, cache settings, screen reader controls, and troubleshooting, see the [player guide](portable/README.txt).

## Default player

To register QuickMPV for common media file types, check **Register QuickMPV for audio and video files** during setup. Setup then offers to open **Windows Settings → Apps → Default apps**. Choose **QuickMPV** and select **Set default** if Windows offers it, or select the file types you want QuickMPV to open. [Windows default app settings](https://learn.microsoft.com/en-us/windows/apps/develop/launch/launch-default-apps-settings)

For managed Windows PCs, check **Export default associations XML for managed Windows PCs** to save the policy entries for all 23 types. An administrator can merge those entries into the device's existing policy and deploy them through Group Policy on domain-joined PCs or MDM on Microsoft Entra-joined PCs. Install QuickMPV with media registration enabled for each affected account before deploying the policy. Windows applies the associations at sign-in. [Microsoft's default associations policy](https://learn.microsoft.com/en-us/windows/client-management/mdm/policy-csp-applicationdefaults)

## Browse and preview media

Press **Ctrl+B** or choose **Browse Media…**. If the browser opens without a folder, select **Choose folder…**. Use **Find files** to filter the library and **View** to switch between Gallery, Details, and List.

Move across a Gallery thumbnail to scrub. Hover over the filename or preview title to see the full name. Select a file and press **Space** for **Quick Preview**. Press **Space** in the preview to pause or resume, or **Esc** to close it.

Choose **Open selected** to play the selection in one window. Enable **Separate windows** to open one player per file. To build a playlist, select files and choose **Add to queue**, then **Play queue**.

![QuickMPV Media Browser with Gallery, preview and playback queue](docs/screenshots/media-browser.png)

## Customize QuickMPV

Open **Preferences → Appearance → Interface theme** to preview one of 16 presets or select **Custom colors**. Pick a background and accent or enter hex values, then choose **Apply theme**. QuickMPV keeps your last custom colors when you switch presets.

![Appearance preferences with Interface theme and Player control scale](docs/screenshots/appearance-preferences.png)

Press **F6** from QuickMPV to open **Accessible Controls**. Press **Ctrl+,** to jump to Preferences. Use **Open** for actions such as Interface theme and **Apply** for settings with a value.

Under **Preferences → Video**, set RTX upscaling, RTX HDR, and display output independently. Restart QuickMPV after changing these settings. See the [player guide](portable/README.txt) for hardware requirements.

## Build from source

On Windows, install 7-Zip in its default location and set up stable Rust for `x86_64-pc-windows-msvc` with the Visual Studio C++ build tools. Run these commands in PowerShell from the repository root. [7-Zip](https://www.7-zip.org/) · [Rust installation](https://rust-lang.org/tools/install/)

```powershell
cargo fetch --locked --target x86_64-pc-windows-msvc --manifest-path browser/Cargo.toml
.\build.ps1
.\build-installer.ps1 -AppOnly
```

The first command fetches the locked Rust dependencies. The build compiles the Rust Media Browser, Quick Preview, Cache Settings, and the Windows launcher. The installer script packages them in `QuickMPV-Shareable-Setup.exe`. Setup creates a preferences file on first install and downloads the separate mpv engine on first launch with your approval. Git ignores `portable/portable_config/quick-preferences.conf`, which holds your local preferences.

For a local installer with an engine included, place `mpv.exe`, `mpv.com`, and your `d3dcompiler_43.dll` in `portable`, then run `build-installer.ps1` without `-AppOnly`.

## License

QuickMPV's original code and icon are available under the [MIT License](LICENSE). The [third-party notices](portable/licenses/THIRD-PARTY-NOTICES.md) credit the independently downloaded mpv engine and its components, the build tools, and the inspiration for timeline previews.
