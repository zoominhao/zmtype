using System.IO;
using ZMType.Core;

namespace ZMType.App.Services;

internal static class DiagnosticLog
{
    private static readonly object Sync = new();
    private const long MaxBytes = 200 * 1024;

    public static string LogFilePath => Path.Combine(AppSettings.AppDataDirectory, "zmtype.log");

    public static void Info(string message)
    {
        try
        {
            lock (Sync)
            {
                var dir = Path.GetDirectoryName(LogFilePath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                if (File.Exists(LogFilePath) && new FileInfo(LogFilePath).Length > MaxBytes)
                {
                    File.WriteAllText(LogFilePath, string.Empty);
                }

                var line = $"[{DateTime.Now:HH:mm:ss.fff}] {message}{Environment.NewLine}";
                File.AppendAllText(LogFilePath, line);
            }
        }
        catch
        {
            // Logging must never break app flow
        }
    }
}
