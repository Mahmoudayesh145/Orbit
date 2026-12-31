using System;
using System.Diagnostics;

namespace OrbitLauncher.Services
{
    public enum PowerActionKind
    {
        Restart,
        Shutdown
    }

    public sealed class PowerActionSpec
    {
        public string FileName { get; set; }
        public string Arguments { get; set; }
    }

    /// <summary>
    /// Builds and executes Windows restart and shutdown commands cleanly without showing a console window.
    /// </summary>
    public static class SystemPowerService
    {
        public static PowerActionSpec BuildCommand(PowerActionKind action)
        {
            if (action == PowerActionKind.Restart)
            {
                return new PowerActionSpec
                {
                    FileName = "shutdown.exe",
                    Arguments = "/r /t 0"
                };
            }

            return new PowerActionSpec
            {
                FileName = "shutdown.exe",
                Arguments = "/s /t 0"
            };
        }

        public static bool ExecutePowerAction(PowerActionKind action, out string errorMessage)
        {
            errorMessage = string.Empty;
            try
            {
                PowerActionSpec spec = BuildCommand(action);
                ProcessStartInfo psi = new ProcessStartInfo
                {
                    FileName = spec.FileName,
                    Arguments = spec.Arguments,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                Process.Start(psi);
                return true;
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message;
                return false;
            }
        }
    }
}
