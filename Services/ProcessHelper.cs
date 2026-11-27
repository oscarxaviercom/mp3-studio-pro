using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MP3StudioPro.Services
{
    public sealed record ProcessRunResult(int ExitCode, string StandardOutput, string StandardError, bool TimedOut);

    public static class ProcessHelper
    {
        public static string? FindExecutableInPath(string exeName)
        {
            string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            foreach (var part in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    string target = Path.Combine(part.Trim(), exeName);
                    if (File.Exists(target))
                        return target;
                }
                catch
                {
                    // Ignorar rutas inválidas en PATH
                }
            }
            return null;
        }

        public static async Task<ProcessRunResult> RunAsync(
            string fileName,
            IEnumerable<string> arguments,
            int timeoutMs = 120_000,
            CancellationToken cancellationToken = default)
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            foreach (var arg in arguments)
                psi.ArgumentList.Add(arg);

            using var proc = new Process { StartInfo = psi };
            if (!proc.Start())
                return new ProcessRunResult(-1, string.Empty, "No se pudo iniciar el proceso.", false);

            var stdoutTask = proc.StandardOutput.ReadToEndAsync(CancellationToken.None);
            var stderrTask = proc.StandardError.ReadToEndAsync(CancellationToken.None);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            if (timeoutMs > 0)
                timeoutCts.CancelAfter(timeoutMs);

            bool timedOut = false;
            try
            {
                await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                timedOut = !cancellationToken.IsCancellationRequested;
                try
                {
                    if (!proc.HasExited)
                        proc.Kill(entireProcessTree: true);
                }
                catch
                {
                    // Ignorar errores al terminar el proceso
                }

                if (cancellationToken.IsCancellationRequested)
                    throw;
            }

            string stdout = await stdoutTask.ConfigureAwait(false);
            string stderr = await stderrTask.ConfigureAwait(false);
            int exitCode = proc.HasExited ? proc.ExitCode : -1;

            return new ProcessRunResult(exitCode, stdout, stderr, timedOut);
        }
    }
}
