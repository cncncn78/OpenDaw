using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using ReactiveUI.Avalonia;
using OpenUtau.App.ViewModels;
using OpenUtau.Core;
using Serilog;

namespace OpenUtau.App {
    public class Program {
        // Initialization code. Don't use any Avalonia, third-party APIs or any
        // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
        // yet and stuff might break.
        [STAThread]
        public static void Main(string[] args) {
            // Isolated instrument render worker: a separate process renders one
            // instrument part and exits, so a crashing VST3/VST2/SF2 plug-in cannot
            // take down the editor. Never starts Avalonia/audio/scan/single-instance.
            if (args.Length >= 2 && args[0] == "--instrument-worker-server") {
                int parentPid = args.Length >= 3 && int.TryParse(args[2], out int ppid) ? ppid : 0;
                OpenUtau.Core.Instruments.InstrumentRenderWorker.RunServer(args[1], parentPid);
                return;
            }
            if (args.Length >= 2 && args[0] == "--instrument-worker") {
                OpenUtau.Core.Instruments.InstrumentRenderWorker.Run(args[1]);
                return;
            }
            // Elevated save helper: the normal (low-integrity / sandboxed) process
            // writes the project to a temp file, then asks Windows to run this same
            // executable elevated ("runas"). The elevated instance only copies the
            // temp file to the user's chosen target (e.g. C:\Users\...\Documents)
            // and exits; it never stays open or runs the UI. Keeping the helper in
            // this executable means no extra binary has to be shipped.
            if (args.Length >= 3 && args[0] == "--elevated-save") {
                try {
                    string src = args[1];
                    string dst = args[2];
                    string? dir = Path.GetDirectoryName(dst);
                    if (!string.IsNullOrEmpty(dir)) {
                        Directory.CreateDirectory(dir);
                    }
                    if (File.Exists(dst)) {
                        try {
                            File.SetAttributes(dst, FileAttributes.Normal);
                        } catch {
                        }
                    }
                    File.Copy(src, dst, overwrite: true);
                    Environment.ExitCode = 0;
                } catch (Exception e) {
                    try {
                        File.WriteAllText(Path.Combine(Path.GetTempPath(), "opendaw-elevated-save-error.txt"), e.ToString());
                    } catch {
                    }
                    Environment.ExitCode = 1;
                }
                return;
            }
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            InitLogging();
            // Headless helper for installers/tests: claim .odpx, nothing else, then exit.
            if (Array.IndexOf(args, "--register-odp") >= 0) {
                OpenUtau.Core.Util.OpenDawFileAssociation.EnsureAssociated();
                return;
            }
            string processName = Process.GetCurrentProcess().ProcessName;
            if (processName != "dotnet") {
                // A terminated process can linger in the process list while an old
                // handle is still open (for example right after a forced update).
                // Only live instances count for single-instance protection, so a
                // stale exited process never blocks the updated app from opening.
                var others = Process.GetProcessesByName(processName)
                    .Where(p => p.Id != Environment.ProcessId)
                    .Where(p => {
                        try {
                            if (p.HasExited) {
                                return false; // stale exited entry (old handle still open)
                            }
                            // A crashed/hung instance may still be alive without a usable
                            // window (or not responding). Do not let it lock the user out of
                            // opening a fresh window; visible healthy windows still count.
                            bool hasWindow = p.MainWindowHandle != IntPtr.Zero || !string.IsNullOrWhiteSpace(p.MainWindowTitle);
                            if (!hasWindow && (DateTime.Now - p.StartTime).TotalSeconds > 10) {
                                return false;
                            }
                            if (!p.Responding) {
                                return false;
                            }
                            return true;
                        } catch {
                            return false;
                        }
                    })
                    .ToList();
                if (others.Count > 0) {
                    Log.Information($"Process {processName} already open. Exiting.");
                    return;
                }
            }
            Log.Information($"{Environment.OSVersion}");
            Log.Information($"{RuntimeInformation.OSDescription} " +
                $"{RuntimeInformation.OSArchitecture} " +
                $"{RuntimeInformation.ProcessArchitecture}");
            // OpenDaw is a downstream fork; checking OpenUtau's release channel
            // would offer an incompatible update and fails on offline machines.
            OpenUtau.App.Views.UpdaterDialog.CheckForUpdateEnabled = false;
            Log.Information($"OpenDaw v{Assembly.GetEntryAssembly()?.GetName().Version} " +
                $"{RuntimeInformation.RuntimeIdentifier}");
            Log.Information($"Data path = {PathManager.Inst.DataPath}");
            Log.Information($"Cache path = {PathManager.Inst.CachePath}");
            // Claim .odpx for this executable (portable or installed). This never
            // touches .ustx, which stays with OpenUtau.
            if (OpenUtau.Core.Util.OpenDawFileAssociation.IsSupported) {
                OpenUtau.Core.Util.OpenDawFileAssociation.EnsureAssociated();
            }
            Log.Information($"System encoding = {Encoding.GetEncoding(0)?.WebName ?? "null"}");
            try {
                Run(args);
                Log.Information($"Exiting.");
            } finally {
                if (!OS.IsMacOS()) {
                    NetMQ.NetMQConfig.Cleanup(/*block=*/false);
                    // Cleanup() hangs on macOS https://github.com/zeromq/netmq/issues/1018
                }
            }
            Log.Information($"Exited.");
        }

        // Avalonia configuration, don't remove; also used by visual designer.
        public static AppBuilder BuildAvaloniaApp() {
            FontManagerOptions fontOptions = new();
            if (OS.IsLinux()) {
                using Process process = Process.Start(new ProcessStartInfo("fc-match")
                {
                    ArgumentList = { "-f", "%{family}" },
                    RedirectStandardOutput = true
                })!;
                process.WaitForExit();

                string fontFamily = process.StandardOutput.ReadToEnd();
                if (!string.IsNullOrEmpty(fontFamily)) {
                    string [] fontFamilies = fontFamily.Split(',');
                    fontOptions.DefaultFamilyName = fontFamilies[0];
                }
            } else if (OS.IsMacOS()) {
                //To avoid text display corruption, specify Hiragino Sans font first.
                //Due to the specification of AvaloniaUI, this only affects when the language is set to Japanese.
                fontOptions.DefaultFamilyName = "Hiragino Sans";
                fontOptions.FontFallbacks = [
                    new FontFallback { FontFamily = new FontFamily("Helvetica Neue") },
                    new FontFallback { FontFamily = new FontFamily("Arial") },
                ];
            }

            var builder = AppBuilder.Configure<App>()
                .UsePlatformDetect()
                .LogToTrace()
                .UseReactiveUI(_ => { })
                .With(fontOptions)
                .With(new SkiaOptions
                {
                    MaxGpuResourceSizeBytes = 256 * 1024 * 1024 // 256 MB
                });
            
            if (OS.IsLinux() && Core.Util.Preferences.Default.UseWayland) {
                builder.UseWaylandWithFallback();
            }
            
            return builder.With(new X11PlatformOptions {
                EnableIme = true
            });
        }

        public static void Run(string[] args)
            => BuildAvaloniaApp()
                .StartWithClassicDesktopLifetime(
                    args, ShutdownMode.OnMainWindowClose);

        public static void InitLogging() {
            Log.Logger = new LoggerConfiguration()
                .MinimumLevel.Verbose()
                .WriteTo.Debug()
                .WriteTo.Logger(lc => lc
                    .MinimumLevel.Information()
                    .WriteTo.File(PathManager.Inst.LogFilePath, rollingInterval: RollingInterval.Day, encoding: Encoding.UTF8))
                .WriteTo.Logger(lc => lc
                    .MinimumLevel.ControlledBy(DebugViewModel.Sink.Inst.LevelSwitch)
                    .WriteTo.Sink(DebugViewModel.Sink.Inst))
                .CreateLogger();
            AppDomain.CurrentDomain.UnhandledException += new UnhandledExceptionEventHandler((sender, args) => {
                Log.Error((Exception)args.ExceptionObject, "Unhandled exception");
            });
            Log.Information("Logging initialized.");
        }
    }
}
