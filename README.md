# QuickMPV

QuickMPV is a Windows front end for [mpv](https://mpv.io/) with a compact playback overlay, timeline previews, selectable themes, and support for NVIDIA RTX video processing.

## Install

**[Download QuickMPV for Windows](https://github.com/technicallyalex/QuickMPV/releases/latest)** and run the Windows x64 setup file. It installs for your Windows account and adds a Start menu shortcut. QuickMPV requires Windows 10 or 11 x64.

On first launch, QuickMPV asks before downloading the mpv engine and checks the download against the published SHA-256 digest. Upgrading an existing installation keeps your engine, preferences, and `mpv.conf`. [mpv Windows builds](https://github.com/shinchiro/mpv-winbuild-cmake/releases)

Drop a file into the player or press **Ctrl+O**. Press **Ctrl+,** for Preferences or **Ctrl+I** for playback stats. Check for engine updates in **Preferences → Advanced → Check for MPV updates**. [Full player guide](portable/README.txt)

### Keyboard and screen readers

In Preferences, use **Tab** and **Shift+Tab** to move focus, **Up** and **Down** to move through categories or choices, **Enter** or **Space** to select, and **Esc** to go back or close. **Right Arrow** moves from a category to its first setting.

Start QuickMPV from the Start menu or `QuickMPV.exe` and press **F6** to open **Accessible Controls**, a Windows window for playback, seeking, volume, and Preferences. It exposes native controls to Windows screen readers. Use **Ctrl+,** from that window to jump to Preferences, and **Esc** or **F6** to return to the player.

## RTX and display output

Under **Preferences → Video**, choose **Off**, **2×**, **3×**, or **4×** for RTX upscaling. **RTX HDR** converts SDR video to HDR on compatible NVIDIA hardware. **Display output** lets you choose **Automatic**, **SDR**, or **HDR** independently. Restart QuickMPV after changing any of the three settings. Higher upscaling factors increase GPU load.

## Screenshots

![QuickMPV playback controls and seek bar over a test video](docs/screenshots/playback.png)

![QuickMPV playback menu with speed, audio track, and subtitle controls](docs/screenshots/playback-menu.png)

![QuickMPV Video preferences with 4× RTX upscaling selected and separate RTX HDR and display output controls](docs/screenshots/video-preferences.png)

![QuickMPV Appearance preferences with the White theme selected](docs/screenshots/appearance-preferences.png)

## Default player

To register QuickMPV for common media file types, check **Register QuickMPV for audio and video files** during setup. Setup then offers to open **Windows Settings → Apps → Default apps**. Choose **QuickMPV** and select **Set default** if Windows offers it, or select the file types you want QuickMPV to open. [Windows default app settings](https://learn.microsoft.com/en-us/windows/apps/develop/launch/launch-default-apps-settings)

For managed Windows PCs, check **Export default associations XML for managed Windows PCs** to save the policy entries for all 23 types. An administrator can merge those entries into the device's existing policy and deploy them through Group Policy on domain-joined PCs or MDM on Microsoft Entra-joined PCs. Install QuickMPV with media registration enabled for each affected account before deploying the policy. Windows applies the associations at sign-in. [Microsoft's default associations policy](https://learn.microsoft.com/en-us/windows/client-management/mdm/policy-csp-applicationdefaults)

## Build from source

On Windows, install [7-Zip](https://www.7-zip.org/) in its default location. From the repository root, run these commands in PowerShell:

```powershell
.\build.ps1
.\build-installer.ps1 -AppOnly
```

The first command builds the launcher using the Windows .NET Framework C# compiler. The second builds `QuickMPV-Shareable-Setup.exe`. The shareable installer contains the QuickMPV interface, icon, and launcher. It creates a preferences file on first install and downloads the separate MPV engine on first launch with your approval. Git ignores the `portable/portable_config/quick-preferences.conf` file that holds your local preferences.

For a local installer with an engine included, place `mpv.exe`, `mpv.com`, and your `d3dcompiler_43.dll` in `portable`, then run `build-installer.ps1` without `-AppOnly`.

## License

QuickMPV's original code and icon are available under the [MIT License](LICENSE). The [third-party notices](portable/licenses/THIRD-PARTY-NOTICES.md) credit the independently downloaded mpv engine and its components, the build tools, and the inspiration for timeline previews.
