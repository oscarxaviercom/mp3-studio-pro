# MP3 Studio Pro

**MP3 Studio Pro** is a native Windows (.NET 8 / WPF) desktop application to manage, tag, normalize, deduplicate, and organize MP3 music libraries with a modern Fluent interface.

*(Disponible en **Español** e **Inglés** — cambiable en caliente desde ⚙️ Ajustes).*

---

## Key Features

- **ID3v2.3 Metadata & HD Cover Art**: Automatic album matching via Apple Music (ES/US) and Deezer, plus manual editing, 600px cover preview, and batch tag saving (`TagLibSharp`).
- **Synced & Plain Lyrics**: Fetches `.lrc` / plain lyrics from LRCLIB and embeds them in the `USLT` tag (with `.lrc` export).
- **EBU R128 Volume Normalization**: Analyze loudness (dB / LUFS) and normalize tracks cleanly via FFmpeg while preserving all tags, lyrics, and cover art.
- **Duplicate Hunter**: Scans the library for duplicate tracks and compares bitrates to help keep the best quality version.
- **Batch Bitrate Converter**: Re-encode tracks to your configured target bitrate (`128k` / `192k` / `256k` / `320k`) while preserving all metadata.
- **Clean Audio Replacement**: Right-click any track to search YouTube via `yt-dlp`, filter out music videos/intros, and replace the audio while keeping all original tags and cover art.
- **Built-in Settings & Auto-Updater**:
  - Configurable music library folder with auto-load on startup.
  - One-click downloader for **FFmpeg** and **yt-dlp** into `%LocalAppData%\MP3StudioPro\bin\`.
  - Automatic update checks against **GitHub Releases** (`oscarxaviercom/mp3-studio-pro`).
- **Drag & Drop + Built-in Mini Player**: Drop MP3 files or folders directly into the library and preview tracks with seek & volume controls.

---

## Requirements

- **OS**: Windows 10 / 11 (x64)
- **Runtime**: [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) (to run the framework-dependent release or build from source)
- **Optional External Tools** *(downloadable automatically inside **⚙️ Settings**)*:
  - `ffmpeg.exe` — required for volume analysis/normalization and bitrate conversion.
  - `yt-dlp.exe` — required for clean YouTube audio replacement.

---

## Build from Source

```powershell
git clone https://github.com/oscarxaviercom/mp3-studio-pro.git
cd mp3-studio-pro
dotnet restore
dotnet build -c Release
```

To publish a release package:

```powershell
dotnet publish MP3StudioPro.csproj -c Release -o publish --no-self-contained
```

---

## License

Licensed under the [MIT License](LICENSE).
