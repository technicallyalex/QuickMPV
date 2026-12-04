QuickMPV for Windows
====================

START
QuickMPV requires Windows 10 or 11 x64.

Windows installer
Run the release installer and launch QuickMPV from the Start menu. On first
launch, approve the separate mpv engine download. Setup installs for your
Windows account and adds an uninstall entry. Upgrades keep your installed
engine, preferences, and mpv.conf. Uninstall keeps preferences and mpv.conf.

Check Register QuickMPV for audio and video files to add QuickMPV as a choice
for 23 media file types. Setup can open Windows Default apps so you can
choose QuickMPV. Managed Windows PCs can use the separate XML export option.

Portable folder with an engine bundled
Keep the entire folder together and double-click QuickMPV.exe. This build
already contains mpv.exe and needs no first-launch engine download. You can
move the folder or run mpv.exe directly from it.

MPV ENGINE UPDATES
Open Preferences > Advanced > Check for MPV updates.
The shareable installer downloads the MPV engine on first launch.
QuickMPV checks shinchiro's GitHub release feed for a newer Windows x64 MPV
build. Review the build before downloading. Close QuickMPV when prompted to
apply; you can reopen it from the updater. The update replaces the engine
only and keeps your QuickMPV preferences. It can also update the portable copy.

OPEN MEDIA
Drop files into the window, click Open File, or press Ctrl+O.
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
Ctrl+I                     Toggle playback stats
F6                         Accessible Controls (start through QuickMPV.exe)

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
Appearance > Interface theme switches between Navy and Periwinkle, Violet,
Teal, Black, Gray, and White. The title bar uses the same theme.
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
it by 10%. Press Ctrl+, to jump to Preferences. Choose a category, a setting,
and a value, then select Apply. Press Escape or F6 to return to the player.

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

VALIDATION
Tested using a generated H.264/AAC clip: GPU video decoding, WASAPI audio output,
exact seek, actual on-screen play/pause button commands, scrubber interaction,
volume/mute, playback speed, loop, fullscreen, Escape, menu and idle state.
Playback and menu rendering were visually inspected using MPV screenshots.
The launcher opened a clip by relative path from a relocated folder with spaces.
Ctrl+O launched the native picker helper, and a simulated two-file selection
verified loading the first clip and queuing the second. Selecting files in the
native dialog and dropping files from Explorer remain manual checks.

ENGINE / SOURCE
After a shareable install, the launcher downloads the engine directly from
shinchiro's mpv Windows builds on first launch after you approve. Run mpv.com --no-config
--version to identify the engine installed on your system.
mpv project: https://mpv.io/
Windows builds: https://github.com/shinchiro/mpv-winbuild-cmake/releases
QuickMPV source: https://github.com/technicallyalex/QuickMPV
See licenses/THIRD-PARTY-NOTICES.md for attribution and upstream license links.
The original interface and launcher code are MIT-licensed. The Lua UI and
configuration are editable in portable_config.
