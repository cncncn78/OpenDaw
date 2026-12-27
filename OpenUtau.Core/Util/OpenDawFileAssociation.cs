using System;
using System.Runtime.InteropServices;
using System.Text;
using Serilog;

namespace OpenUtau.Core.Util {
    /// <summary>
    /// Registers OpenDaw as the per-user handler for .odpx projects. Only .odpx is
    /// ever touched: .ustx belongs to OpenUtau and must not be claimed, changed
    /// or removed here. The same registration is written by the installer and
    /// cleaned up by the uninstaller; running a portable copy re-points .odpx at
    /// the current executable.
    /// </summary>
    public static class OpenDawFileAssociation {
        public const string ProgId = "OpenDaw.Project";
        public const string Extension = ".odpx";

        /// <summary>Extensions this application claims. Deliberately only .odpx.</summary>
        public static readonly string[] OwnedExtensions = { Extension };

        public static bool IsSupported => OperatingSystem.IsWindows();

        private static readonly IntPtr HKEY_CURRENT_USER = new IntPtr(unchecked((int)0x80000001));
        private const int KEY_WRITE = 0x20006;
        private const int REG_SZ = 1;
        private const int ERROR_SUCCESS = 0;
        private const int SHCNE_ASSOCCHANGED = 0x08000000;

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int RegCreateKeyEx(IntPtr hKey, string lpSubKey, int reserved, string? lpClass,
            int options, int samDesired, IntPtr lpSecurityAttributes, out IntPtr phkResult, out int disposition);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int RegSetValueEx(IntPtr hKey, string? lpValueName, int reserved, int type,
            string lpData, int cbData);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern int RegCloseKey(IntPtr hKey);

        [DllImport("shell32.dll")]
        private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

        private static bool SetString(string subKey, string? valueName, string value) {
            int result = RegCreateKeyEx(HKEY_CURRENT_USER, subKey, 0, null, 0, KEY_WRITE, IntPtr.Zero, out var hKey, out _);
            if (result != ERROR_SUCCESS) {
                Log.Warning("Could not create registry key HKCU\\{Key} ({Code}).", subKey, result);
                return false;
            }
            try {
                int bytes = (value.Length + 1) * 2;
                result = RegSetValueEx(hKey, valueName, 0, REG_SZ, value, bytes);
                if (result != ERROR_SUCCESS) {
                    Log.Warning("Could not set HKCU\\{Key}\\{Name} ({Code}).", subKey, valueName ?? "(default)", result);
                    return false;
                }
                return true;
            } finally {
                RegCloseKey(hKey);
            }
        }

        /// <summary>
        /// Claims .odpx for the current executable (HKCU only; no admin required).
        /// Returns true when the important entries were written. Never writes .ustx.
        /// </summary>
        public static bool EnsureAssociated() {
            if (!IsSupported) {
                return false;
            }
            string? exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) {
                return false;
            }
            try {
                string icon = $"\"{exe}\",0";
                bool ok = true;
                ok &= SetString($@"Software\Classes\{Extension}", null, ProgId);
                ok &= SetString($@"Software\Classes\{ProgId}", null, "OpenDaw Project");
                ok &= SetString($@"Software\Classes\{ProgId}\DefaultIcon", null, icon);
                ok &= SetString($@"Software\Classes\{ProgId}\shell\open\command", null, $"\"{exe}\" \"%1\"");
                // Register the capability as well, so OpenDaw shows up as an app
                // for .odpx in Windows Default Apps; again, nothing for .ustx.
                ok &= SetString(@"Software\RegisteredApplications", "OpenDaw", @"Software\OpenDaw\Capabilities");
                ok &= SetString(@"Software\OpenDaw\Capabilities", "ApplicationName", "OpenDaw");
                ok &= SetString(@"Software\OpenDaw\Capabilities", "ApplicationDescription", "OpenDaw project");
                ok &= SetString(@"Software\OpenDaw\Capabilities", "ApplicationIcon", icon);
                ok &= SetString(@"Software\OpenDaw\Capabilities\FileAssociations", Extension, ProgId);
                if (ok) {
                    SHChangeNotify(SHCNE_ASSOCCHANGED, 0, IntPtr.Zero, IntPtr.Zero);
                }
                return ok;
            } catch (Exception e) {
                Log.Warning(e, "Could not associate .odpx with OpenDaw.");
                return false;
            }
        }
    }
}
