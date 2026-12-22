<img src="Banner.png" height="250" />

# FerrumKix

FerrumKix is a music player for the Linux desktop. Tidy and without detours: the cover art and the details of the current track on the left, the playlist grouped by album on the right, the transport controls at the bottom. You point it at your music folders, and it plays.

It is built with [Avalonia UI](https://avaloniaui.net/) and .NET 10, in VB.NET, and plays through [libmpv](https://mpv.io/). Like its sibling [FerrumPix](https://github.com/Bitpainter75/FerrumPix), it started as a private project - an application built exactly the way I wanted one to look and work - and it is free and open source for anyone who finds it useful.

To be transparent: yes, I use AI to support my development workflow. It still takes a lot of manual work, planning and debugging, and a lot of care went into the details.

## Why FerrumKix?

I wanted a player in the spirit of the classic desktop players: one window, a real playlist, the album in front of you - no streaming service, no library database to maintain, no account. Files and folders go in, music comes out, and everything stays on your own machine.

FerrumKix does not import or rearrange your collection. It reads what is in the files, groups the playlist by the folders your albums already live in, and remembers where you left off.

<img src="Screenshot.png" height="550" />

## What it does

- **Plays what you have.** MP3, FLAC, OGG, Opus, M4A, AAC, ALAC, WAV, AIFF, WavPack, APE, WMA, Musepack, DSF and MP2.
- **Knows your tracks.** Artist, album, year, duration, sample rate and bitrate are read from the file's tags. The cover comes from the track itself or from an image in its folder.
- **Groups by album.** Every folder becomes a group with a header, track count and total running time. Groups can be collapsed.
- **Finds quickly.** The quick search filters by title, artist, album and file name.
- **Takes what you give it.** Drag files and whole folders into the window, add them with the buttons below the list, or pass them on the command line. M3U/M3U8 playlists can be saved, loaded, and opened the same way. A single album file with a CUE sheet, beside it or embedded, shows up as its individual tracks.
- **Shuffle and repeat.** Whole list or a single track. Don't want to hear a track right now? Untick it instead of removing it.
- **Gapless.** A continuously mixed album plays from track to track without a break.
- **Plays and identifies Audio CDs.** On Linux, an inserted Audio CD is detected automatically and
  appears as a separate temporary playlist. Its tracks can be selected, searched and played just
  like files, and its playlist opens by itself. Eject CD in the album's context menu opens the
  tray and removes the playlist again. The disc is looked up at MusicBrainz from its track lengths
  alone, so titles, artist, album and year are filled in instead of "Track 01", and they go into
  the tags, along with the cover art, when the CD is converted. A configurable placeholder pattern
  can place each rip in its own album subfolder.
- **Browses Lyrion.** Connect up to three Lyrion Media Servers, each in its own named tab, to search its albums as you type, view server
  artwork, and play an album locally through FerrumKix. The album becomes a temporary playlist,
  including next/previous, shuffle, repeat, and jump-to-current-track. Unchecking a track leaves it
  out of that playback, the same way it works in the playlist. Sort the overview by
  recently added, artist/year, album or year/album, in either direction, and filter it down to
  your favorites or, with a click on the artist under a cover, to one artist's albums. The favorites filter also reports the space needed for syncing. "Refresh library" asks the server to look for new and changed music first,
  rather than showing the same state again.
- **Works as a remote control.** A picker chooses where playback runs: locally, or on any player
  registered with the Lyrion server. With a device chosen, the whole transport bar controls it
  (play, pause, next, previous, seek, volume, mute, shuffle and repeat), and the desktop's media
  keys and status display follow it too.
- **Keeps your favorites.** A star on every album tile marks it as a favorite on the server, where
  every other Lyrion client sees it too. One button then mirrors those albums into a folder of
  your choosing: only what is missing or has changed is transferred. Files from an earlier sync
  that are no longer favorites are removed after a question; files of your own in that folder
  stay. The files come from the server, so your library stays untouched and no network mount is
  needed.
- **Edits album tags.** MP3, FLAC, Ogg Vorbis, Opus and M4A: update shared album metadata and
  per-track titles or numbers, replace the embedded cover, clean up tags, and keep useful defaults
  for recurring album work. Each format gets the tag its players read - ID3v2, Vorbis comments or
  the iTunes atoms. A cover can be dropped onto the cover column, picked from a file or searched
  on MusicBrainz by artist and album; its pixel size is shown before anything is written. Empty fields
  get a proposal one by one: the file name as the title, the parent folder as artist and album,
  and missing track numbers from the order of the file names. Nothing is written before "Apply
  changes". The genre box completes what you type from your genre defaults.
- **Converts without another app.** Convert a title or album to MP3 (CBR or VBR), FLAC or Ogg
  Vorbis. Whole selections or individual source folders can become one ordered file, with a CUE
  sheet beside it if you like, and the tracks of a single file with a CUE sheet of its own
  become separate files. The file names follow a pattern of your own, with a sample name below the field,
  and existing files are only overwritten after asking. A live queue follows the title currently
  being converted, and a run can be cancelled.
- **Evens out loudness.** ReplayGain by track, by album, or automatically: by album while an album plays through, by track when shuffling.
- **Notices missing files.** Tracks whose file is gone are greyed out and skipped instead of stopping playback. Plug the drive back in and they return; one click removes them all.
- **Fits into the desktop.** FerrumKix speaks MPRIS, so Waybar, playerctl, notifications and the media keys reach it even while its window is in the background - with title, artist, album and cover.
- **Stays with the music.** While something plays and nothing has been touched for a minute, the
  list returns to the playing track and follows it from then on.
- **Runs once.** Open a file or folder from the file manager while FerrumKix is running, and the running window takes it over, plays it, expands its album group and scrolls directly to the requested track.
- **Remembers everything.** Playlist, volume, window position and the last track are back at the next start - and if you like, playback resumes right where it stopped.
- **Speaks your language.** Twenty-one languages, following your system by default.

## The player

The window is split into three areas. The cover column on the left shows the artwork, title, artist, album and the technical details of the track; its width can be dragged. The playlist on the right lists your albums with their tracks, while an inserted Audio CD has its own tab. The track that is playing stays highlighted even when the selection is somewhere else. Behind both, the cover of the current track fills the window, softly blurred.

The transport sits on a dark deck at the bottom: the progress bar across the full width, shuffle and repeat on the left, previous, stop, play and next in the middle, and the volume on the right. The volume is a rotary knob, taken from the FerrumKix logo - drag it up or to the right to turn it up, or use the mouse wheel or the arrow keys.

The button next to the volume shrinks FerrumKix to a slim bar: cover, transport, title with a thin progress line, time and volume in one strip you can lay along the edge of the screen. The pin keeps the bar on top of all other windows; drag it anywhere on the bar, stretch it at its left and right edges, and double-click a free spot or use the arrows to return to the full view. FerrumKix remembers where the bar was and starts the way you left it.

<img src="AudioConverter.png" height="550" />

## Settings

Appearance (dark, gray dark, gray light or blue gray), accent colour, font size, language, the
side of the window buttons (following the desktop by default), the blurred cover background, the width of the
cover column, gapless playback, volume leveling (ReplayGain) with a preamp, and resuming on start are all
configurable. The tag editor and Lyrion browser also keep their own defaults; entering a Lyrion
server profile makes its own player tab available, and a separate target folder per server enables
the favorites sync. The tags section also sets the edge length cover art is brought to, which governs the image
fetched for an identified CD as well, and the audio converter section holds the target folder for
ripping audio CDs, which defaults to your music folder. The version is shown there too, with a
link to the release page whenever a newer one is published. On Linux, the whole interface can also
be scaled per screen, for displays where it would otherwise come out too small.

<img src="MP3Tagger.png" height="550" />

## Installation

### Linux

All packages are in the [latest release](https://github.com/Bitpainter75/FerrumKix/releases/tag/latest).
Every file name carries the build number, for example FerrumKix-0.9.7-7-x86_64.AppImage; the table
says which ending belongs to which package.

| Package | For | Get it |
|---|---|---|
| AUR | Arch, CachyOS, Manjaro, EndeavourOS | `paru -S ferrumkix-bin` (or `yay -S ferrumkix-bin`) |
| AppImage | Any distribution, runs without installing | file ending in -x86_64.AppImage |
| DEB | Debian, Ubuntu, Mint | file ending in -amd64.deb |
| RPM | Fedora, openSUSE | file ending in -x86_64.rpm |
| ZIP | Portable, unpack and run (x64) | file ending in -linux-x64.zip |
| ZIP | Portable, unpack and run (ARM64) | file ending in -linux-arm64.zip |

[`ferrumkix-bin`](https://aur.archlinux.org/packages/ferrumkix-bin) tracks each release and pulls
in the dependencies below on its own. The AppImage carries update information, so tools that
manage AppImages find new versions by themselves.

The packages are self-contained and bring the .NET runtime with them. The AppImage and the
x64 ZIP also carry libmpv, FFmpeg and cdparanoia as a fallback: FerrumKix uses the ones of your
system first and falls back to its own only when they are missing. For the DEB, RPM and AUR
packages and the ARM64 ZIP, **libmpv is needed** and comes from your distribution:

| Distribution | Package |
|---|---|
| Arch, CachyOS, Manjaro | `mpv` |
| Debian, Ubuntu, Mint | `libmpv2` |
| Fedora | `mpv-libs` |

Without it FerrumKix starts, but tells you it cannot play anything. The converter additionally
uses **FFmpeg** (`ffmpeg` on Arch, Debian/Ubuntu and Fedora); Audio-CD ripping uses
**cdparanoia**. The DEB, RPM and AUR packages declare both as dependencies.

Audio CD playback uses the optical drive directly. On Linux, your account needs read access to the
drive (typically through the distribution's optical-drive permission group).

### Windows

The packages are in the same [latest release](https://github.com/Bitpainter75/FerrumKix/releases/tag/latest).
They are new and still little tested, so please report anything that does not work.

| Package | For | Get it |
|---|---|---|
| Setup | Windows 10 and 11 (x64), installs with start menu entry | file ending in -win-x64-Setup.exe |
| ZIP | Windows (x64), portable, unpack and run | file ending in -win-x64.zip |
| ZIP | Windows on ARM (ARM64), portable | file ending in -win-arm64.zip |

libmpv and FFmpeg come with the package, nothing has to be installed first. An FFmpeg on the
`PATH` is preferred over the bundled one.

Linux only: Audio CD playback and ripping, MPRIS media keys, and handing files to an already
running instance (all of them need Linux interfaces or the D-Bus session bus).

There are no packages for macOS.

## Usage

```
FerrumKix [--debug] [--browser] [file or folder ...]
```

Files, folders, and M3U/M3U8 playlists passed on the command line are opened directly. Folders are
included with their subfolders, and the first supplied audio track starts playing:

```bash
FerrumKix ~/Music/Album
FerrumKix track.flac another.mp3
FerrumKix ~/Playlists/favorites.m3u
```

If FerrumKix is already running, the running instance takes the files and folders over, plays the
first track, and scrolls the playlist to it; the new call exits right away without opening a second
window. Called without paths, it brings the running window to the front.

`--debug` writes a log for this run. `--browser` shows FerrumKix in a web browser instead of a
window, see [In the browser](#in-the-browser).

| Key | Action |
|---|---|
| SPACE | Play and pause |
| PAGE UP, PAGE DOWN, HOME, END | Scroll the playlist, wherever the focus is |
| ESC | Back from the settings |
| Media keys | Play, pause, next, previous, stop - system-wide through MPRIS |

Double-click a track to play it, double-click an album header to collapse or expand the group.

Settings and the playlist are stored in `~/.config/FerrumKix/`.

## In the browser

Sometimes the music lives on a computer you are not sitting at: a small server in the hallway with
the speakers attached but no screen, or the big machine in the study while you are on the sofa. For
that, FerrumKix can show itself in a web browser instead of in a window, the same way FerrumPix
does.

It is the same FerrumKix with everything it can do: playlist, Lyrion, tag editor, converter and
settings. Nothing is installed on the device you sit at; a browser is enough. **The sound stays
where FerrumKix runs.** The browser is the screen and the remote control, the music comes out of
the speakers of the computer FerrumKix runs on.

To try it on your own computer, start FerrumKix with `--browser`:

```
ferrumkix --browser
```

`ferrumkix`, in lowercase, is the command the Linux packages install. The AppImage is started by
its file name:

```
./FerrumKix-0.9.12-1-x86_64.AppImage --browser
```

No window opens. FerrumKix tells you the address instead, `http://127.0.0.1:14500`, and when you
open it, FerrumKix fills the browser tab. Close the tab and come back later, and everything is as
you left it; the music keeps playing in the meantime.

Leave the terminal open while you use it. FerrumKix runs in that terminal, and closing it ends
FerrumKix; the page in the browser then stops reacting. If FerrumKix is already running with a
window, close it first: there is only one FerrumKix at a time.

If you want a sign-in in front of it, give it a password, and a user name if you like. The browser
then asks for them before it shows anything:

```
ferrumkix --browser --browser-user=anna --browser-password=secret
```

To reach it from another device, such as a tablet or a phone in the same network, one more thing
is needed. FerrumKix does not encrypt the connection itself, and a password travelling through the
network unprotected could be read by anyone listening. So it only lets other devices in through a
reverse proxy that provides HTTPS, the kind of small web server many people already run in front of
their home services. Tell FerrumKix that the proxy is there, and a password becomes mandatory:

```
ferrumkix --browser --browser-tls-proxy --browser-user=anna --browser-password=secret
```

If you start it for other devices without that, FerrumKix does not start and tells you why. That
is on purpose: it is better to be told once than to find out later that your password was readable.

Everything you can pass on the command line can also come from the environment, which is handy for
a service and keeps the password out of the list of running programs:

```
env FERRUMKIX_BROWSER_USER=anna FERRUMKIX_BROWSER_PASSWORD=secret ferrumkix --browser
```

| On the command line | In the environment | What it does |
|---|---|---|
| `--browser` | | shows FerrumKix in the browser instead of a window |
| `--browser-bind=127.0.0.1:8080` | `FERRUMKIX_BROWSER_BIND` | the address and port to listen on |
| `--browser-user=anna` | `FERRUMKIX_BROWSER_USER` | the user name for the sign-in |
| `--browser-password=secret` | `FERRUMKIX_BROWSER_PASSWORD` | the password for the sign-in |
| `--browser-tls-proxy` | `FERRUMKIX_BROWSER_TLS_PROXY=1` | a reverse proxy with HTTPS stands in front |
| `--browser-proxy-address=192.168.1.2` | `FERRUMKIX_BROWSER_PROXY_ADDRESS` | where that proxy is, if it runs on a different computer |

This is a first version. Files cannot be dropped onto the page or uploaded from the device you sit
at; the playlist takes them from the computer FerrumKix runs on, through its own file dialog. Copy
and paste stay inside FerrumKix. There is no symbol in the notification area in this mode. And
because the computer draws everything without the help of its graphics card, it feels a little less
quick than the window does, mostly with very large browser windows.

## Building from source

Requires the [.NET SDK 10](https://dotnet.microsoft.com/) or newer, and libmpv to actually hear something.

```bash
dotnet build FerrumKix.sln
dotnet run --project FerrumKix.vbproj
```

The release packages (AppImage, ZIP, deb, rpm, Windows setup) are built with scripts from a
separate, private build repository.

## Licence

FerrumKix is [GPL-3.0-only](LICENSE). Every package carries that licence text and a `THIRD-PARTY-NOTICES.txt` naming each component and the licence it is used under: .NET, Avalonia UI, SkiaSharp and HarfBuzzSharp (MIT), Skia (BSD-3-Clause), HarfBuzz (Old MIT), [ANGLE](https://chromium.googlesource.com/angle/angle) on Windows (BSD-3-Clause), [TagLib#](https://github.com/mono/taglib-sharp) (LGPL-2.1) [Phosphor Icons](https://github.com/phosphor-icons/core) (MIT) and, for the browser mode, the [Inter](https://github.com/rsms/inter) typeface (OFL-1.1).

For playback, conversion and ripping FerrumKix uses [libmpv](https://mpv.io/) (GPL-2.0-or-later), [FFmpeg](https://ffmpeg.org/) and [cdparanoia](https://www.xiph.org/paranoia/) (GPL-2.0-or-later). The copies installed on your system always come first. The Windows packages bundle libmpv and FFmpeg (GPL-3.0-or-later build), the AppImage and the linux-x64 ZIP bundle all three from Ubuntu 24.04 as a fallback; deb, rpm, AUR and the linux-arm64 ZIP take them from the system. Every bundled binary comes with its licence texts and the references to its corresponding source under `licenses/`.

Two services are queried at runtime rather than shipped, and their footing differs. The CD details
come from [MusicBrainz](https://musicbrainz.org) and are core data under
[CC0](https://musicbrainz.org/doc/About/Data_License), that is public domain. The cover art comes from the
[Cover Art Archive](https://coverartarchive.org), and those images are **not**: they remain with
their respective copyright owners. Only the disc id, computed from the track lengths, is sent; the
disc itself is never read for the lookup. The cover search in the tag editor sends the artist and
album name from the form, and nothing else.

FerrumKix is in active development.
