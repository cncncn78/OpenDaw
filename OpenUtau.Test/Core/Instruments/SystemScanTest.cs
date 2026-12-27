using System.Linq;
using OpenUtau.Core.Instruments;
using Xunit;

namespace OpenUtau.Test.Core.Instruments {
    public class SystemScanTest {
        [Fact]
        public void SystemScanFindsInstalledInstruments() {
            InstrumentManager.Inst.Refresh();
            var all = InstrumentManager.Inst.Instruments;
            Assert.True(all.Count(i => i.SourceType == InstrumentSourceType.Builtin) >= 10);
            // At least one SF2 should be discoverable on this machine (FluidR3 or Timbres of Heaven).
            Assert.Contains(all, i => i.SourceType == InstrumentSourceType.SoundFont && i.IsPlayable);
            // The system VST3 folder is scanned too (Linux: ~/.vst3).
            if (System.IO.Directory.Exists(System.IO.Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile), ".vst3"))) {
                Assert.Contains(all, i => i.SourceType == InstrumentSourceType.VST3);
            }
        }
    }
}
