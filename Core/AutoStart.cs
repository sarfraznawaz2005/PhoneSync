using System;
using Microsoft.Win32;

namespace PhoneSync.Core
{
    /// <summary>"Start with Windows" via HKCU\...\Run (no admin rights needed).</summary>
    internal static class AutoStart
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string Name = "PhoneSync";

        public static void Sync(bool enabled)
        {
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
