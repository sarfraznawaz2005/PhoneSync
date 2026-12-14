using System;
using Microsoft.Win32;

namespace PhoneSync.Core
{
    /// <summary>"Start with Windows" via HKCU\...\Run (no admin rights needed).</summary>
    internal static class AutoStart
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string Name = "PhoneSync";

        /// <summary>A dev build (Debug) or a test run (PHONESYNC_DATA set) must not touch the Windows startup entry:
        /// it would put the dev exe in startup, or remove the real app's entry.</summary>
        private static bool IsDevOrTest =>
#if DEBUG
            true;
#else
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PHONESYNC_DATA"));
#endif

        public static void Sync(bool enabled)
        {
            if (IsDevOrTest) return;
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(RunKey, true) ?? Registry.CurrentUser.CreateSubKey(RunKey);
                var exe = Environment.ProcessPath;
                if (enabled && !string.IsNullOrEmpty(exe))
                    k.SetValue(Name, $"\"{exe}\"");
                else if (k.GetValue(Name) != null)
                    k.DeleteValue(Name, false);
            }
            catch { }
        }
    }
}
