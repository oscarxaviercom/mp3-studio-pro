# MP3 Studio Pro

Aplicación de escritorio para Windows (.NET 8 / WPF) diseñada para gestionar, etiquetar, normalizar y organizar bibliotecas de música MP3 de forma rápida y visual.

## Características principales

- **Editor de metadatos ID3v2**: título, artista, álbum, año, pista, género, comentarios y carátula HD.
- **Identificación automática**: búsqueda de álbum oficial, metadatos y carátula en alta resolución (Apple Music / Deezer).
- **Letras sincronizadas**: búsqueda e incrustación de letras desde LRCLIB.
- **Normalización de volumen EBU R128**: análisis en dB/LUFS y normalización sin pérdida de dinámica mediante FFmpeg.
- **Conversión por lotes a 192 kbps**: reduce el tamaño de archivos de mayor bitrate conservando etiquetas, letras y carátula.
- **Sustitución de audio limpio**: busca y descarga versiones de audio desde YouTube (`yt-dlp`) evitando vídeos oficiales con introducciones, conservando todos los metadatos originales.
- **Cazador de duplicados**: detecta canciones repetidas y compara bitrates para conservar la mejor versión.
- **Ajustes y auto-actualización**: configuración de audioteca, instalador integrado de `FFmpeg` y `yt-dlp`, y actualización automática desde GitHub Releases.

## Requisitos

- Windows 10 / 11 (x64)
- [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0)
- **FFmpeg** y **yt-dlp** (pueden descargarse automáticamente desde **⚙️ Ajustes** dentro de la propia aplicación).

## Compilación desde el código fuente

```powershell
dotnet publish MP3StudioPro.csproj -c Release -o ./publish --no-self-contained
```

## Licencia

Distribuido bajo licencia [MIT](LICENSE).
