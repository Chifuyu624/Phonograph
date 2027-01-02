# Phonograph

[简体中文](README.md) · [English](README.en.md)

Phonograph is a free Windows player for your local music collection. Browse albums, build playlists and switch between WASAPI shared, WASAPI exclusive and ASIO from the playback bar. Compatible DACs can also play Native DSD over ASIO or DSD over PCM (DoP).

**[Downloads and releases](https://github.com/Chifuyu624/Phonograph/releases)** · [Getting started](#getting-started) · [FAQ](#faq) · [Report an issue](https://github.com/Chifuyu624/Phonograph/issues/new/choose)

Windows 10 / 11 x64 · Five interface languages · [GPLv3](LICENSE) · [Build guide](BUILDING.md) · [Contributing](CONTRIBUTING.md) · [Third-party notices](THIRD_PARTY.md)

![English welcome screen with the music folder button and language selector](docs/welcome-en.png)

## Which file should I download?

Open **Assets** under the version you want on the [releases page](https://github.com/Chifuyu624/Phonograph/releases). Available files vary by release. For everyday playback, choose the standard Windows package.

| Filename ending | Contents |
| --- | --- |
| **`-windows.zip`** | Playback, library, playlists, source analysis, manual mood tags and rule-based mixes. |
| **`-windows-full.zip`** | Adds local CPU analysis for moods and genres using six [non-commercial models](src/Phonograph.Analysis/models/README.md). |
| `-source.zip` | For a local build use [Build-Phonograph.cmd](Build-Phonograph.cmd). See [source locations](SOURCES.md) and [build instructions](BUILDING.md). |

## Getting started

1. Extract the entire Windows ZIP and open the **top-level Phonograph.exe**. Requires .NET Framework 4.8. If both .NET 10 desktop runtimes are missing, the launcher asks before downloading about 140 MiB from Microsoft. [Offline setup](BUILDING.md#windows-启动器验证版) is supported. If prompted for WebView2, download and run the installer. The player will continue automatically.
2. Choose English in the menu below the button on the welcome screen. You can change it later under **Settings → Appearance → Display language** (设置 → 外观 → 界面语言). Simplified Chinese, Traditional Chinese, Japanese and Korean are also available. Earlier test versions may lack language selection and source analysis.
3. Select **Add music folder**. Try a small folder first. A fresh profile starts in WASAPI shared mode at 25% volume with DSD converted to PCM.
4. Click the output mode in the bottom bar to change devices. The player is a 32-bit application and requires a compatible ASIO driver. Check your driver and DAC limits, remove your headphones and turn down the amplifier before first using passthrough. Use hardware volume control during passthrough.

## Listening and organizing

![Library with playlists, albums and recent tracks from a fictional collection](docs/library.png)

- **MP3.** Play CBR and VBR files with ID3 tags, embedded artwork and lyrics. Existing MP3 entries refresh in the background after an upgrade. Source Analysis shows the decoded spectrum and skips upsampling and bit-depth checks for MP3.
- **DSD.** Play DSF and uncompressed DFF. Rescan music folders after upgrading to import DFF. DST-compressed files are indexed only. ASIO Native supports stereo DSD64 through DSD512. DoP requires 176.4, 352.8 and 705.6 kHz carriers for stereo DSD64, DSD128 and DSD256, respectively.
- **DSD playback.** Enable bit-perfect mode, choose an ASIO driver and select Native DSD, DoP or Auto. Auto tries Native first, then DoP, respecting each limit. A specific WASAPI exclusive device also supports DoP. Passthrough requires 100% software volume. The output panel explains any fallback to PCM. Playback stops if the driver cannot confirm a return to PCM after switching modes.
- **Library.** Merge alternate artist and album names, assign artwork or select multiple tracks to correct artist credits. These changes stay in the local library. The original files remain untouched.
- **Queue.** Play a track next or add it to the end. Drag songs to reorder them, or switch to playback history.
- **Lyrics.** Click the artwork in the playback bar to open the full player. Import an LRC or TXT file and adjust timing.
- **Smart mix.** Try “15 random rock songs, skip the last 7 days, no live tracks”. The local parser works offline. Optional on-device analysis adds filters for moods such as relaxed or upbeat. You can correct the suggestions.

## Comparing two versions of a track

Ctrl-click two files, right-click and choose **Source analysis**. Overlay their spectra, zoom into a frequency range, and align the waveforms where possible. To review an entire collection, go to **Settings → Library → Source analysis**.

For different amounts of leading silence, choose **Align manually** and drag B or enter an offset. Enter `+1250` if B starts 1.25 seconds later than A. **Align waveforms** also offers to apply a stable match. The curves and both heatmaps use paired samples from the overlap. **Reset** restores the original averages. A constant offset cannot correct edits or speed differences. Saved HTML reports retain the aligned spectra for offline viewing.

![Spectrum of a synthetic DSD128 test signal showing a sharp drop near 21.5 kHz](docs/source-analysis-en.png)

*The example uses a synthetic test signal.* Recordings and mastering filters can also produce sharp cutoffs. A cutoff alone cannot establish upsampling, and ultrasonic noise cannot establish native DSD. Analysis runs locally. Review file names and song details before sharing an exported report.

## FAQ

**Why does it ask for .NET?** The player uses x86 and the analyzers use x64. The launcher reuses installed desktop runtimes at 10.0.16 or a newer stable 10.0 patch, plus its private cache.

**How do I upgrade?** Quit the old version, extract into a fresh folder and start normally to keep your library and settings. For a separate test profile use `Test-Phonograph.cmd`. Do not share a previously used folder.

**Local mood analysis unavailable?** The standard archive supports manual tags. If the full version reports a missing Visual C++ x64 runtime, use the download button below the message, run Microsoft's installer and retry. Playback remains available.

**Windows publisher prompt?** The executables are currently unsigned. Use the project releases page and compare the ZIP hash with the same release's SHA256SUMS.txt before running it.

## Network access and privacy

Local playback, library management and audio analysis work offline. The test package contains no songs, third-party lyrics or album covers.

- Automatic matching is off by default. Manual searches and enabled lookups send relevant fields such as track, artist and album names or record IDs to [LRCLIB](https://lrclib.net/) or [MusicBrainz](https://musicbrainz.org/). Artwork comes from the [Cover Art Archive](https://coverartarchive.org/) and its image hosts.
- Choosing online lyrics saves a version ID and timing offset by default. Opening the lyrics again may fetch that version even with automatic search off. **Use local** removes the link. Artwork you save stays on your computer.
- Matching sends no audio, file paths, library dump or playback history. Providers receive normal network connection information. Respect the rights of the people who created the material.
- Model-assisted mixes use a separately configured provider. **Send request** sends your text and fixed rule instructions. Charges may apply. Keep private information out of your prompt.

## Feedback

[Open an issue](https://github.com/Chifuyu624/Phonograph/issues/new/choose) in your own language. For playback problems include the app version, Windows version, output mode, device, driver, track format and steps leading to the problem. Stop playback if you hear a loud burst. There is no need to reproduce it. For text or layout issues, use the [translation template](https://github.com/Chifuyu624/Phonograph/issues/new?template=translation.md).

Service operators can include the service name, timestamp with time zone, client version and status code. For rights or attribution inquiries, provide a public link or record ID and the requested action. Ask for a private contact channel before sharing sensitive information.

**Issues are public.** Omit keys, verification codes, personal paths, full logs, music, lyrics, unauthorized images and private documents.

Optional mood analysis uses [Essentia Models](https://essentia.upf.edu/models.html) by Pablo Alonso and the Music Technology Group at Universitat Pompeu Fabra. Weights are excluded from this repository. See [model credits and licenses](src/Phonograph.Analysis/models/README.md).

## License

The [limited GPLv3 section 7 permission](WINDOWS-PERMISSION.txt) concerns only the listed Microsoft components on Windows and code for which the granting authors hold the necessary rights. See [building on Windows](BUILDING.md).

You may use, modify and redistribute Phonograph's own code under [GNU GPL version 3 only](LICENSE), without warranty. Third-party dependencies, optional data and trademarks have separate terms. This source release does not change the licensing status of earlier test packages.

ASIO is a registered trademark of Steinberg Media Technologies GmbH.
