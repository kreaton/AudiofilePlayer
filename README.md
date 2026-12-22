# Audiofile Player

[![Release](https://img.shields.io/github/v/release/kreaton/AudiofilePlayer)](https://github.com/kreaton/AudiofilePlayer/releases/latest)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue)](LICENSE)
![Windows](https://img.shields.io/badge/platform-Windows-lightgrey)
![.NET 10](https://img.shields.io/badge/.NET-10-lightgrey)
![WPF](https://img.shields.io/badge/UI-WPF-lightgrey)
[![GitHub stars](https://img.shields.io/github/stars/kreaton/AudiofilePlayer?style=flat&logo=github&color=yellow)](https://github.com/kreaton/AudiofilePlayer/stargazers)

⭐ If Audiofile Player earns a place on your machine, [star it on GitHub](https://github.com/kreaton/AudiofilePlayer) — it's free, made by one developer, and stars are how other people find it. I'd also be grateful if you <a href="https://www.buymeacoffee.com/phejndorf"><img src="https://img.shields.io/badge/buy%20me%20a%20coffee-FFDD00?style=flat&logo=buymeacoffee&logoColor=black" alt="buy me a coffee ☕" align="top"></a> to show your appreciation.

⬇️ **[Download the installer](https://github.com/kreaton/AudiofilePlayer/releases/latest/download/AudiofilePlayer-win-Setup.exe)** · [How to install](#install)

![Audiofile Player: open a folder and listen, with no library to build](images/banner.png)

**A music player for Windows that plays every music file in a folder and all its subfolders.**

There's no library to build: open a folder and listen. If a track or album turns out not to be worth keeping, you can clean it up while it plays.

▶️ **[Watch the video on YouTube](https://youtu.be/4q4kQakzi_c)**

## Install

**[Download the installer](https://github.com/kreaton/AudiofilePlayer/releases/latest/download/AudiofilePlayer-win-Setup.exe)** and run it. If your PC doesn't have the .NET 10 Desktop Runtime yet, the installer adds it.

The installer isn't code-signed and not many people have downloaded it yet, so expect warnings along the way.

The [illustrated install guide](https://kreaton.github.io/WindowsApps/#install) shows each step, and also covers [other blockers](https://kreaton.github.io/WindowsApps/#blocked) such as Smart App Control, antivirus and work PCs.

**You only need to install it once: the app updates itself.** It checks for a newer version each time it starts, downloads it in the background and installs it when you close the app.

**Coming from MP3 Player?** The app used to be called MP3 Player. Version 1.1.8 and older can't update to Audiofile Player by themselves, so install it with the link above and then uninstall MP3 Player in **Settings → Apps → Installed apps**. Your folder, volume and options carry over.

## What it does

- **Plays whole folders:** pick a folder and every music file under it goes into the playlist. Opening a folder or playlist loads it and waits on its first track; press Space (or ▶) to start.
- **Many formats:** MP3, M4A/AAC, WMA, FLAC, WAV and AIFF, plus OGG and Opus when Windows has a decoder for them (the free Web Media Extensions from the Microsoft Store). A file that can't be decoded is skipped, with a note in the status bar. Tags and cover art are read from all of them. Surround (5.1, 7.1) files are mixed down to stereo.
- **Drag and drop:** drop a folder or playlist file on the window to load it. Drop a music file and its folder becomes the playlist, and that track starts playing. Drop any other kind of file and its folder opens. Hold **Shift** while you drop to add folders and music files to the list you have loaded instead, and start the first of them right away.
- **Open with:** the installer adds the player to Explorer's **Open with** menu for all these file types, and it works the same way as dropping the file. If the player is already running, the file opens in the window you already have instead of in a second player.
- **Shuffle:** every track plays once in random order before any track repeats.
- **Crossfade:** blends the end of one track into the start of the next, over 1 to 18 seconds.
- **Search:** type part of an artist, album or song title to find a track and play it.
- **Playlists:** keep your own lists, such as one per party, as small text files you can edit in any text editor, separate from the folders your music lives in. **Playlist** opens one, and the save button next to it saves whatever is loaded as one. See [Playlists](#playlists).
- **Favorite folders:** click the star before the folder name to add the folder to your favorites. It turns into a filled yellow star whenever you're playing a favorite; click it again to remove the folder. **Favorites** opens the list so you can jump straight to one.
- **Track details:** shows the title, artist, album and cover art, and the window takes its accent color from the cover.
- **Clean-up while you listen:** delete the current track, or the whole folder it's in (usually an album). Both ask first and send the files to the Recycle Bin. You can't delete the folder for tracks that sit directly in the folder you opened, or while a playlist is playing. To delete tracks without being asked, turn on the trash-can toggle at the bottom right; deleting a folder always asks.
- **Taskbar controls:** hover over the taskbar icon for delete, previous, play/pause and next buttons.
- **Windows media controls:** the player shows up in the Windows media overlay, Quick Settings and the lock screen, with the track, cover art and a progress bar. The keyboard's media keys work even when the player is in the background.
- **Now-playing notification:** turn on the bell at the bottom right to get a silent notification when a new track starts while the player is in the background.
- **Remembers your settings:** your last folder or playlist, favorites, volume, shuffle, crossfade and the toggles are still there next time.

![Audiofile Player playing a track, with cover art, file details and tag information](images/main-neon.png)

## Keyboard shortcuts

| Key | Action |
|---|---|
| Space | Play / pause |
| Ctrl+Right | Next track |
| Ctrl+Left | Previous track, or back to the start if the track has played for more than 3 seconds |
| Right / Left | Forward / back 5 seconds |
| Up / Down | Volume up / down 5% |
| S | Shuffle on / off |
| Ctrl+F | Search |
| Ctrl+D | Favorite folders |
| Ctrl+P | Open a playlist |
| Ctrl+S | Save the tracks as a playlist |
| F1 | This list of shortcuts, inside the app |
| Media keys (⏯ ⏮ ⏭ on the keyboard) | Play/pause, previous and next, even when the player is in the background. Only if your keyboard has them; on some keyboards they need Fn. |
| Win+A | No media keys? Windows Quick Settings shows the player's play/pause, previous and next, from any app |

Space always means play/pause, even right after you've clicked a button. To press a focused button from the keyboard, use Enter.

## Searching

Type to narrow the list. Up and Down select a track, Enter plays it and Esc closes the window. You can also double-click a track.

Words can be in any order and accents are ignored, so `tears bonnie` finds "Save Up All Your Tears" by Bonnie Tyler.

## Favorite folders

Click **Favorites** (or press Ctrl+D) to see your favorite folders, sorted by name. Double-click a folder, or select it and press Enter, to load it. Press Space to start playing.

A folder that's gone, or whose drive isn't connected right now, is dimmed and can't be opened. It stays in the list so it works again once the drive is back. The ✕ button on each row (or Del) removes a folder from the list; the folder itself isn't touched.

## Playlists

A playlist is a hand-picked list of tracks from anywhere in your music folders, such as "Saturday party" or "Dinner, quiet". It's a plain text file that only points at your music files. You can keep as many as you like and edit them in Notepad or any other text editor, adding, removing or reordering tracks without moving or copying any music. Your music folders stay as they are.

**Opening a playlist:** click **Playlist** (or press Ctrl+P), drop the file on the window, or use **Open with** in Explorer. The tracks load in the playlist's order and the player waits on the first one. Press Space to start. Shuffle works as usual.

**Missing tracks are skipped:** a track whose file has been moved, renamed or deleted, or is on a drive that isn't connected, is left out, and the status bar says how many were skipped. The playlist file itself isn't changed, so the tracks come back when the drive does.

**Adding tracks while you listen:** hold **Shift** while you drop a folder or music files on the window. They're added to the end of the list you have loaded, and the first of them starts right away; in shuffle mode the new tracks play next, in random order. A folder adds every track in it and its subfolders. Tracks that are already in the list aren't added twice. This works with a folder loaded too, so you can open one folder and drop in tracks from others, then save the result as a playlist.

**Starting a playlist from a folder:** open a folder and click the save button next to **Playlist** (or press Ctrl+S). Every track in the folder and its subfolders is written in folder order. Then open the file in a text editor and delete the lines you don't want, or copy in lines from other playlists.

**Deleting tracks while a playlist plays:** you can delete the current track (the file goes to the Recycle Bin), but not its folder: a playlist's tracks come from many folders, so a folder isn't part of it.

**Saving changes:** if you added or deleted tracks while a playlist plays, the folder line says **changed, not saved**, and the player asks whether to save the playlist before you open something else or close the app. If you don't save it, the playlist file stays as it was: deleted tracks are simply skipped next time, and added ones aren't in it.

### Formats

**M3U (`.m3u8`, `.m3u`)** is the simplest to edit, and other players read it too. Put one track on each line; lines that start with `#` are ignored. Paths can be full, or relative to the folder the playlist is in:

```text
#EXTM3U
#EXTINF:-1,Neon Harbour - Midnight Confetti
..\Music\Party Night\Neon Harbour - Midnight Confetti\01 Midnight Confetti.mp3
D:\Music\Disco\Mirrorball Tide.flac
```

The `#EXTINF` lines are only labels, so you can leave them out when you add tracks by hand. Save as UTF-8 so letters like æ, ø and å keep working (`.m3u8` is always UTF-8). An older `.m3u` saved in another encoding is read as well.

**Audiofile Player playlist (`.afpl`)** is a small JSON file. Each track has a `path` relative to the playlist and a `fullPath`, so the list still works if you move the playlist file on its own, or together with the music. `title`, `artist` and `album` are only there to make the file easy to read. When you add a track by hand, `path` alone is enough:

```json
{
  "format": "Audiofile Player playlist",
  "version": 1,
  "tracks": [
    {
      "path": "..\\Music\\Party Night\\Neon Harbour - Midnight Confetti\\01 Midnight Confetti.mp3",
      "fullPath": "C:\\Users\\you\\Music\\Party Night\\Neon Harbour - Midnight Confetti\\01 Midnight Confetti.mp3",
      "title": "Midnight Confetti",
      "artist": "Neon Harbour"
    },
    { "path": "D:/Music/Disco/Mirrorball Tide.flac" }
  ]
}
```

In JSON, each `\` in a path must be written twice (`\\`), or you can use `/` instead. A track that's listed twice is played once.

---

## For developers

| Project | Description |
|---|---|
| `AudiofilePlayer.Core` | The UI-independent player: audio engine with crossfading, playlist and shuffle, tag reading and settings. See its [API reference](AudiofilePlayer.Core/README.md). |
| `AudiofilePlayer.Wpf` | WPF front end with the Fluent theme (`AudiofilePlayer.exe`). |

The player uses [NAudio](https://github.com/naudio/NAudio) 2.2.1 for decoding and playback, and [TagLibSharp](https://github.com/mono/taglib-sharp) 2.3.0 for ID3 tags and cover art. Settings are saved to `%AppData%\AudiofilePlayer\settings.json`.

### Build and run

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download). You can also open `AudiofilePlayer.slnx` in a Visual Studio version that supports .NET 10, with `AudiofilePlayer.Wpf` as the startup project.

```bash
dotnet build AudiofilePlayer.slnx
```

```bash
dotnet run --project AudiofilePlayer.Wpf
```

The app takes an optional folder, playlist or music file path. A folder or playlist is loaded and waits on its first track. With a music file, its folder opens and playback starts with that file. If the player is already running, the path goes to that window instead:

```bash
dotnet run --project AudiofilePlayer.Wpf -- "D:\Music\Some Album"
```

```bash
dotnet run --project AudiofilePlayer.Wpf -- "D:\Music\Some Album\03 Some Track.mp3"
```

### Releases

Every push to `main` builds the app on GitHub Actions and publishes a new release, one patch version higher than the last (`.github/workflows/release.yml`). To push without releasing, add `[skip ci]` to the commit message. You can also start a release by hand from the repository's Actions tab.

The repository must stay public, because the update check reads its releases without logging in.

## Changelog

See [CHANGELOG.md](https://github.com/kreaton/AudiofilePlayer/blob/changelog/CHANGELOG.md) for what changed in each release. It is rebuilt from the commit history after every release (`.github/workflows/changelog.yml`).

## License & Authorship

This project is distributed under the terms of the [MIT License](LICENSE).

**AI authorship note:** Most of the source code in this repository was generated with AI coding agents (Claude Code), under my direction and review. Purely AI-generated material may not be eligible for copyright protection in some jurisdictions. To the extent any part of this project is protected by copyright, it is licensed under the MIT License, and the license's warranty and liability disclaimers apply to the project as a whole.

<!-- notices:start -->
### Independent development

Audiofile Player is an independent, personal project developed by Per Hejndorf. It is not affiliated with, endorsed by or sponsored by Microsoft or any other rights holder. Product names and logos are trademarks of their respective owners and are used only to identify the services and tools the project works with.

### Third-party notices and asset provenance

[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) lists every third-party library, font and online service the project uses, with version, licence, source and whether it was modified. It also records where the icons, images, audio and video came from and how they are licensed.
<!-- notices:end -->
