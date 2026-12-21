using System;
using System.IO;
using Microsoft.VisualBasic.FileIO;

namespace MP3StudioPro.Services
{
    public static class LogService
    {
        private static readonly object _lock = new();
        private const long MaxLogBytes = 2L * 1024L * 1024L; // 2 MB

        public static string LogsDir =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MP3StudioPro", "logs");

        public static string LogFilePath => Path.Combine(LogsDir, "app.log");

        public static void LogInfo(string context, string message) => Write("INFO", context, message);

        public static void LogError(string context, Exception ex, string? extra = null)
        {
            string msg = string.IsNullOrWhiteSpace(extra)
                ? $"{ex.GetType().Name}: {ex.Message}"
                : $"{extra} | {ex.GetType().Name}: {ex.Message}";
            Write("ERROR", context, msg);
        }

        private static void Write(string level, string context, string message)
        {
            try
            {
                lock (_lock)
                {
                    Directory.CreateDirectory(LogsDir);
                    if (File.Exists(LogFilePath) && new FileInfo(LogFilePath).Length > MaxLogBytes)
                    {
                        string oldPath = Path.Combine(LogsDir, "app.log.old");
                        if (File.Exists(oldPath)) File.Delete(oldPath);
                        File.Move(LogFilePath, oldPath);
                    }
                    string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] [{context}] {message}{Environment.NewLine}";
                    File.AppendAllText(LogFilePath, line);
                }
            }
            catch
            {
                // Nunca romper la app si falla el log
            }
        }

        /// <summary>
        /// Envía un archivo a la papelera de reciclaje de Windows (en rutas UNC/red sin papelera hace borrado controlado).
        /// </summary>
        public static void SendToRecycleBin(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return;

            if (filePath.StartsWith(@"\\", StringComparison.Ordinal))
            {
                // Las rutas UNC/SMB no tienen papelera de reciclaje nativa en Windows
                LogInfo("RecycleBin", $"Ruta de red (sin papelera), borrado directo: {filePath}");
                File.Delete(filePath);
                return;
            }

            FileSystem.DeleteFile(
                filePath,
                UIOption.OnlyErrorDialogs,
                RecycleOption.SendToRecycleBin);
            LogInfo("RecycleBin", $"Enviado a la papelera: {filePath}");
        }
    }
}
