# Phonograph

[简体中文](README.md) · [English](README.en.md)

Phonograph is a free Windows player for your local music collection. Browse albums, build playlists and switch between WASAPI shared, WASAPI exclusive and ASIO from the playback bar. Compatible DACs can also play DSD over PCM (DoP).

**Phonograph source code is licensed under the [GNU GPL version 3 only](LICENSE).** Contributions, translations and reproducible bug reports are welcome. Distribution of the previous ASIO-enabled test binaries remains paused. No public installer is available.

[Build and test](BUILDING.md) · [Contributing](CONTRIBUTING.md) · [Third-party notices](THIRD_PARTY.md) · [Report an issue](https://github.com/Chifuyu624/Phonograph/issues)

![English welcome screen with the music folder button and language selector](docs/welcome-en.png)

## Getting started

1. On Windows 10 or 11 x64, extract the entire source archive and run [Build-Phonograph.cmd](Build-Phonograph.cmd). The first build needs internet access. If needed, the script downloads the .NET 10 SDK from Microsoft (~290 MiB), checks its digest and extracts it locally under `.work`. Open `Phonograph\Phonograph.exe` when ready. If prompted, install [WebView2](https://developer.microsoft.com/microsoft-edge/webview2/). See [build instructions](BUILDING.md) and [release notes](CHANGELOG.md).
2. Choose English in the menu below the button on the welcome screen. You can change it later under **Settings → Appearance → Display language** (设置 → 外观 → 界面语言). Simplified Chinese, Traditional Chinese, Japanese and Korean are also available. Earlier test versions may lack language selection and source analysis.
3. Select **Add music folder**. Try a small folder first. A fresh profile starts in WASAPI shared mode at 25% volume with DSD converted to PCM.
4. Click the output mode in the bottom bar to change devices. The player is a 32-bit application and requires a compatible ASIO driver. For DoP, check your DAC’s capabilities and turn down the physical amplifier first. Use hardware volume control during passthrough.

## Listening and organizing

- **Library.** Merge alternate artist and album names, assign artwork or select multiple tracks to correct artist credits. These changes stay in the local library. The original files remain untouched.
- **Queue.** Play a track next or add it to the end. Drag songs to reorder them, or switch to playback history.
- **Lyrics.** Click the artwork in the playback bar to open the full player. Import an LRC or TXT file and adjust timing.
- **Smart mix.** Try “15 random rock songs, skip the last 7 days, no live tracks”. The local parser works offline. Optional on-device analysis adds filters for moods such as relaxed or upbeat. You can correct the suggestions.

## Comparing two versions of a track

Ctrl-click two files, right-click and choose **Source analysis**. Overlay their spectra, zoom into a frequency range, and align the waveforms where possible. To review an entire collection, go to **Settings → Library → Source analysis**.

![Spectrum of a synthetic DSD128 test signal showing a sharp drop near 21.5 kHz](docs/source-analysis-en.png)

*The example uses a synthetic test signal.* Recordings and mastering filters can also produce sharp cutoffs. A cutoff alone cannot establish upsampling, and ultrasonic noise cannot establish native DSD. Analysis runs locally. Review file names and song details before sharing an exported report.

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
