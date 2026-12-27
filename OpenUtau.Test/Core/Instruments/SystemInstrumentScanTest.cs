using System;
using System.IO;
using System.Linq;
using Xunit;

namespace OpenUtau.Core.Instruments {
    /// <summary>
    /// Auto-detection of instruments installed elsewhere on the PC: extra/system
    /// roots are scanned read-only, entries are marked IsSystemDetected with
    /// "vst3sys:" / "vst2sys:" / "sf2sys:" ids, and each physical path is listed once.
    /// </summary>
    public class SystemInstrumentScanTest {
        static string? FindRepoRoot() {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null) {
                if (Directory.Exists(Path.Combine(dir.FullName, "tools", "vsttest", "dexed", "Dexed.vst3"))) {
                    return dir.FullName;
                }
                dir = dir.Parent;
            }
            return null;
        }

        static void CopyDirectory(string source, string target) {
            Directory.CreateDirectory(target);
            foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories)) {
                string rel = Path.GetRelativePath(source, file);
                string dest = Path.Combine(target, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(file, dest, true);
            }
        }

        [Fact]
        public void ExtraRootsAreAutoDetectedDeduplicatedAndMarkedSystem() {
            string? repo = FindRepoRoot();
            if (repo == null) {
                return; // optional local fixtures
            }
            var root = Path.Combine(Path.GetTempPath(), "opendaw-sysinst-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try {
                CopyDirectory(Path.Combine(repo, "tools", "vsttest", "dexed", "Dexed.vst3"), Path.Combine(root, "Dexed.vst3"));
                CopyDirectory(Path.Combine(repo, "tools", "vsttest", "dexed"), Path.Combine(root, "vst3-alt", "Dexed.vst3"));
                string dll = Path.Combine(repo, "tools", "vsttest", "dexed-vst2", "Dexed.dll");
                if (File.Exists(dll)) {
                    File.Copy(dll, Path.Combine(root, "Dexed.dll"), true);
                }
                string sf2 = Path.Combine(repo, "tools", "vsttest", "sf2", "TimGM6mb.sf2");
                if (File.Exists(sf2)) {
                    File.Copy(sf2, Path.Combine(root, "LocalBank.sf2"), true);
                }
                // Passing the same root twice must not list entries twice.
                var manager = new InstrumentManager(new[] { root, root }, scanSystemInstruments: true,
                    includeStandardSystemRoots: false);

                var detected = manager.Instruments.Where(i => i.IsSystemDetected).ToList();
                Assert.NotEmpty(detected);
                Assert.All(detected, i => {
                    Assert.True(i.Path.StartsWith(root, StringComparison.OrdinalIgnoreCase));
                    Assert.True(i.Id.StartsWith("vst3sys:") || i.Id.StartsWith("vst2sys:") || i.Id.StartsWith("sf2sys:"),
                        $"unexpected system id {i.Id}");
                });
                // Each physical path appears once.
                Assert.Equal(detected.Count, detected.Select(i => i.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count());
                Assert.Equal(detected.Count, manager.Instruments.Count(i => i.IsSystemDetected));

                var vst3 = detected.FirstOrDefault(i => i.SourceType == InstrumentSourceType.VST3 && i.Name.Contains("Dexed"));
                Assert.NotNull(vst3);
                Assert.True(vst3!.IsPlayable);
                Assert.Equal("VST3", vst3.SourceTypeLabel);
                Assert.Contains("system", vst3.StatusLabel);
                Assert.Contains("hosted", vst3.StatusLabel);
                Assert.Contains("auto-detected", vst3.Description, StringComparison.OrdinalIgnoreCase);
                // Entry stays in place, not copied into OpenDaw's Instruments folder.
                Assert.True(File.Exists(Path.Combine(vst3.Path, "Contents", "x86_64-win", "Dexed.vst3")));
                Assert.Single(detected, i => i.SourceType == InstrumentSourceType.VST3 && i.Name.Contains("Dexed"));

                if (File.Exists(dll)) {
                    var vst2 = detected.FirstOrDefault(i => i.SourceType == InstrumentSourceType.VST && i.Name.Contains("Dexed"));
                    Assert.NotNull(vst2);
                    Assert.True(vst2!.IsPlayable, vst2.Description);
                }
                if (File.Exists(sf2)) {
                    var bank = detected.FirstOrDefault(i => i.SourceType == InstrumentSourceType.SoundFont && i.Name == "LocalBank");
                    Assert.NotNull(bank);
                    Assert.True(bank!.IsPlayable);
                }
                // Built-ins are never marked as system-detected.
                Assert.All(manager.BuiltinInstruments, i => Assert.False(i.IsSystemDetected));
            } finally {
                try {
                    Directory.Delete(root, true);
                } catch {
                    // Best-effort temp cleanup.
                }
            }
        }

        static string MakeFakeVst3(string root, string stem, bool instrument) {
            string bundle = Path.Combine(root, stem + ".vst3");
            string res = Path.Combine(bundle, "Contents", "Resources");
            string bin = Path.Combine(bundle, "Contents", "x86_64-win");
            Directory.CreateDirectory(res);
            Directory.CreateDirectory(bin);
            File.WriteAllText(Path.Combine(bin, stem + ".vst3"), "not a real binary; classification uses moduleinfo");
            string subs = instrument ? "\"Instrument\", \"Synth\"" : "\"Fx\", \"Pitch Shift\"";
            File.WriteAllText(Path.Combine(res, "moduleinfo.json"),
                "{\"Name\": \"" + stem + "\", \"Factory Info\": {\"Vendor\": \"Test Vendor\"}, \"Classes\": [{\"Category\": \"Audio Module Class\", \"Name\": \"" + stem + "\", \"Sub Categories\": [" + subs + "]}]}");
            return bundle;
        }

        [Fact]
        public void FakeVst3EffectsAreFilteredOutButInstrumentsRemain() {
            var root = Path.Combine(Path.GetTempPath(), "opendaw-vstfilter-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try {
                string instBundle = MakeFakeVst3(root, "FakeInstrument", instrument: true);
                string fxBundle = MakeFakeVst3(root, "FakeEffect", instrument: false);
                var instInfo = Vst3BundleInspector.Inspect(instBundle);
                Assert.True(instInfo.HasModuleInfo);
                Assert.True(instInfo.IsInstrument);
                var fxInfo = Vst3BundleInspector.Inspect(fxBundle);
                Assert.True(fxInfo.HasModuleInfo);
                Assert.False(fxInfo.IsInstrument);

                var manager = new InstrumentManager(new[] { root }, scanSystemInstruments: true,
                    includeStandardSystemRoots: false);
                Assert.Contains(manager.Instruments, i => i.IsSystemDetected && i.Name == "FakeInstrument"
                    && i.SourceType == InstrumentSourceType.VST3 && i.Category == "VST3 Instrument");
                Assert.DoesNotContain(manager.Instruments, i => i.Name == "FakeEffect");
                Assert.DoesNotContain(manager.Instruments, i => i.Category.Contains("Effect", StringComparison.OrdinalIgnoreCase));
                Assert.DoesNotContain(manager.Instruments, i => !i.IsPlayable && i.SourceType != InstrumentSourceType.Builtin);
            } finally {
                try {
                    Directory.Delete(root, true);
                } catch {
                }
            }
        }

        [Fact]
        public void StandardRootsCoverCommonWindowsLocations() {
            var vst3 = InstrumentManager.StandardVst3Roots().ToList();
            var vst2 = InstrumentManager.StandardVst2Roots().ToList();
            var sf2 = InstrumentManager.StandardSoundFontRoots().ToList();
            Assert.Contains(vst3, p => p.EndsWith(Path.Combine("Common Files", "VST3"), StringComparison.OrdinalIgnoreCase));
            Assert.Contains(vst2, p => p.EndsWith("VSTPlugins", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(vst2, p => p.EndsWith(Path.Combine("Common Files", "VST2"), StringComparison.OrdinalIgnoreCase));
            Assert.Contains(sf2, p => p.EndsWith("SoundFonts", StringComparison.OrdinalIgnoreCase));
            Assert.All(vst3.Concat(vst2).Concat(sf2), p => Assert.True(Path.IsPathRooted(p)));
        }
    }
}
