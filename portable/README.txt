QuickMPV for Windows
====================

START
QuickMPV requires Windows 10 or 11 x64.

Windows installer
1. Download the Windows x64 setup file from the QuickMPV release page.
   You need an internet connection for the first mpv engine download.
2. Run setup. To make QuickMPV available in Windows Default apps, check
   Register QuickMPV for audio and video files. Select Install.
3. If setup offers to open Windows Default apps, choose QuickMPV and select
   the file types you want it to open. Then launch QuickMPV from Start.
   Otherwise, choose Yes when setup offers to open QuickMPV.
4. On first launch, select Yes to download and install mpv. QuickMPV checks
   the download against its published SHA-256 digest. If you decline, start
   QuickMPV again when you are ready to install the engine.
5. Drop a file into the player or press Ctrl+O to choose one.

Setup installs QuickMPV for your Windows account. Upgrades keep your engine,
preferences, and mpv.conf. Uninstall keeps preferences and mpv.conf.

For managed PCs, Export default associations XML for managed Windows PCs
saves a policy file for all 23 supported file types. An administrator can
deploy it after each affected account registers QuickMPV.

Portable folder with an engine bundled
Keep the entire folder together and double-click QuickMPV.exe. This build
already contains mpv.exe and needs no first-launch engine download. You can
move the folder or run mpv.exe directly from it.

MPV ENGINE UPDATES
Open Preferences > Advanced > Check for MPV updates.
QuickMPV checks shinchiro's GitHub release feed for a newer Windows x64 MPV
build. Review the build before downloading. Close QuickMPV when prompted to
apply; you can reopen it from the updater. The update replaces the engine
only and keeps your QuickMPV preferences. It can also update the portable copy.

OPEN MEDIA
Drop files into the window, click Open File..., or press Ctrl+O.
You can also drop media onto QuickMPV.exe or pass filenames on its command line.
Selecting multiple files creates a playback queue; use the options menu to move
to the previous or next file.

CONTROLS
Space / click picture       Play or pause
Drag timeline              Scrub
Double-click / F            Fullscreen
Escape                     Dismiss menu or leave fullscreen
Left / Right               Back / forward 5 seconds
Shift+Left / Shift+Right    Previous / next frame
Up / Down                  Volume
M                          Mute
L                          Loop
Ctrl+O                     Open native file picker
Ctrl+Q / Ctrl+W             Quit
Right-click / ...           Playback options
Ctrl+,                     Preferences
Ctrl+B                     Browse media
Ctrl+I                     Toggle playback stats
F6                         Accessible Controls (start through QuickMPV.exe)

MEDIA BROWSER
Press Ctrl+B or choose Browse Media... in the player. If the browser opens
without a folder, select Choose folder..., pick a folder, and confirm. Clear
Remember last folder to start the next browser session without a folder.
Enable Include subfolders to include nested files. Find files matches names
and relative paths.

Use View to switch between Gallery, Details, and List. Sort by Name, Newest
first, Largest first, or Media type. In Gallery, use Thumbnails or hold Ctrl
and scroll to resize the tiles. Hover over a filename or the preview title
to read the full name. Move across a video thumbnail to scrub. Pause over
a position to see a sharper frame.

Select a file and choose Play preview to watch it inside the browser. Press
Space or choose Quick Preview for a floating window. Move the pointer over
the window or press Tab to reveal the controls. Click or drag the timeline
to seek, press Space to pause or resume, and press M to mute or unmute.
Press Esc or use the close button. In the file grid, Space previews another
selection or closes the preview of the same file.

Use Select all or Ctrl+A to select the files shown. Use Select none or
Ctrl+Shift+A to clear the selection. These shortcuts work in the file list.
Open selected uses one player. Enable Separate windows to open one player
per file. To play a queue, select files and choose Add to queue. Select an
entry and use Up, Down, or Remove. Choose Play queue to play in one window.

Choose Cache... in the browser or Preferences > Advanced > Manage media
cache... in the player. Choose a folder, open it, restore the default, or
clear generated files. The default is %LOCALAPPDATA%\QuickMPV. New thumbnail
requests use the selected folder. Renderer caches switch on the next launch.
Clearing the cache preserves your media, preferences, and playback positions.

PLAYER WINDOW
Right-click opens a menu near the pointer. Under Preferences > Appearance,
Player control scale adjusts automatic display-based scaling from 75% to 150%.

The floating controls hide after 2.5 seconds while playing and return when you
move the pointer. They stay visible when paused. Drag the QuickMPV title bar to
move the window, or double-click the title to maximize or restore it. Its three
buttons minimize, maximize or restore, and close. Use the playback
controls or F for fullscreen. The playback menu also offers actual size,
maximize or restore, audio and subtitle cycling, and always on top.
The window fits each video's aspect ratio by default. Change this under
Preferences > Video > Resize window to fit video.
Controls follow the monitor's Windows display scale. On small windows the
layout compacts and scales down as needed to keep controls within the window.

PLAYBACK STATS AND AUDIO TRACKS
Use Playback stats in the right-click menu or press Ctrl+I. The overlay shows
resolution, frame rate, codecs, available bitrates, audio output, and dropped
frames. When a filter changes video resolution, both resolutions are shown.
Use Mix all audio tracks in the right-click menu to switch modes for this
session. Set Preferences > Audio > Audio track mode to make mixing the default.
Tracks are mixed at equal levels with normalization. Files with one audio track
play normally. A custom MPV complex filter graph takes precedence over mixing.

TIMELINE PREVIEWS
Hover over the timeline or drag it to see a frame and timestamp. Release the
mouse button to seek to the selected frame and dismiss the preview. QuickMPV starts
one background preview decoder when a seekable local video opens and reuses it
for each preview, following the approach used by Thumbfast. Audio and unsupported
sources show the timestamp. Playback > Timeline thumbnails turns previews off.

PREFERENCES
Open Preferences from the playback menu or press Ctrl+,. Choose Playback,
Video, Audio, Subtitles, Appearance, or Advanced, then select a setting and its value.
Choose Appearance > Interface theme to preview one of 16 presets. To make
your own theme, select Custom colors. Choose Background and Accent with
the color pickers or enter a six-digit hex color in each field. Select
Apply theme to use the preview or Cancel to keep the current theme.
QuickMPV keeps your last custom colors when you switch presets.

Escape goes back from the value list or closes Preferences. The panel shows
whether an option applies on the next file or requires restarting QuickMPV.
Use Tab or Shift+Tab to move focus. Up and Down move through categories,
settings, and values. Right Arrow opens the settings in the focused category.
Enter or Space activates the focused control. Home and End move to the first
or last item in the current list.

For a Windows screen reader, launch QuickMPV.exe and press F6. Accessible
Controls opens a native Windows window with playback, seek, volume, and
Preferences. On the Playback tab, use the Volume slider to adjust the level
immediately. Left and Right change it by 1%, and Page Up and Page Down change
it by 10%. Press Ctrl+, to jump to Preferences. Choose a category and a
setting. For a value, choose the value and select Apply. For an action,
select Open. For example, choose Appearance > Interface theme > Open,
select a preset or custom colors, and choose Apply theme.
Press Escape or F6 to return to the player.

Playback > Remember settings controls whether changes are saved. Turn it off to
make temporary changes and keep the previous saved preferences for next launch.
Turning it back on saves the changes from this session. Settings that require a
restart can only be changed while Remember settings is on.
Preferences are saved in portable_config/quick-preferences.conf. Advanced >
Open mpv.conf opens the base configuration for additional MPV options. Values
chosen in Preferences take precedence over matching entries in mpv.conf.
To undo a graphics change if QuickMPV cannot open, remove the gpu-context line
from quick-preferences.conf to return to the bundled OpenGL default.

RTX VIDEO AND HDR
Preferences > Video has three separate controls. Restart QuickMPV after changes.

RTX upscaling: Choose Off, 2x, 3x, or 4x. Higher factors increase the filtered
frame dimensions and GPU load. Actual acceleration depends on the driver and GPU.
RTX HDR: On applies NVIDIA RTX Video HDR to SDR video.
Display output: Automatic uses the active renderer and display settings. SDR
requests an SDR signal and tone-maps HDR video. HDR requests HDR10 (PQ) output,
including when both NVIDIA filters are off.

Either NVIDIA filter uses Direct3D 11 rendering and decoding. Explicit SDR or
HDR output uses Direct3D 11 rendering. For RTX, enable the features in NVIDIA
app > System > Video. For HDR, enable Windows HDR on a compatible display. If
RTX HDR is enabled with SDR output, the renderer tone-maps the result to SDR.
To recover from an incompatible renderer, remove the QuickMPV RTX or display
output profile lines from portable_config/quick-preferences.conf.

PORTABILITY
Settings live in portable_config next to the player. Running the portable
folder leaves file registrations and other mpv installations untouched.
QuickMPV uses OpenGL by default with automatic hardware decoding. An existing
mpv engine or a bundle with the engine included skips the initial download.

SCOPE
QuickMPV is an independent mpv front end inspired by QuickTime. Menus cycle
through the available audio and subtitle tracks. The file picker uses Windows
PowerShell and Windows Forms.

ENGINE / SOURCE
Run mpv.com --no-config --version to identify the installed engine.
mpv project: https://mpv.io/
Windows builds: https://github.com/shinchiro/mpv-winbuild-cmake/releases
QuickMPV source: https://github.com/technicallyalex/QuickMPV
See licenses/THIRD-PARTY-NOTICES.md for attribution and upstream license links.
The original interface and launcher code are MIT-licensed. The Lua UI and
configuration are editable in portable_config.
