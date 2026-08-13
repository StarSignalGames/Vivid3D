using System;
using System.Diagnostics;
using System.IO;

namespace Virtual3D.Core
{
    /// <summary>Relaunch the running executable, then exit the current process.</summary>
    public static class AppRestart
    {
        public static void RestartOrExit()
        {
            try
            {
                string? exe = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exe))
                    exe = Process.GetCurrentProcess().MainModule?.FileName;

                if (!string.IsNullOrWhiteSpace(exe) && File.Exists(exe))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = exe,
                        UseShellExecute = true,
                        WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory
                    });
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[AppRestart] Failed to relaunch: {ex.Message}");
            }

            Environment.Exit(0);
        }
    }
}
