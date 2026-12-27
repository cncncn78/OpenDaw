using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace OpenUtau.Core.Instruments {
    /// <summary>
    /// Ample Sound Auto Legato compatibility default. Ample Guitar reports Auto
    /// Legato = 0.5 by default; with that value stacked chord notes get swallowed
    /// (only one note of a 3-note chord renders). OpenDaw treats Auto Legato as off
    /// by default for Ample Sound plug-ins, while an explicit stored value wins.
    /// </summary>
    public class InstrumentCompatibilityTest {
        static UInstrument Ample(string name = "Ample Guitar M Lite", string author = "Ample Sound") =>
            new UInstrument { Id = "vst2sys:test", Name = name, Author = author, SourceType = InstrumentSourceType.VST };

        static InstrumentParameterInfo Param(string id, string name, double defaultValue) => new InstrumentParameterInfo {
            Id = id,
            NumericId = uint.Parse(id),
            Name = name,
            DefaultValue = defaultValue,
            IsAutomatable = true,
        };

        [Fact]
        public void AmpleSoundIsRecognizedByAuthorOrName() {
            Assert.True(InstrumentParameterService.IsAmpleSound(Ample()));
            Assert.True(InstrumentParameterService.IsAmpleSound(Ample("AGML", "Third-party")));
            Assert.True(InstrumentParameterService.IsAmpleSound(Ample("Ample Guitar M Lite", "")));
            Assert.True(InstrumentParameterService.IsAmpleSound(Ample("Ample Bass P Lite", "")));
            Assert.False(InstrumentParameterService.IsAmpleSound(Ample("Dexed", "Digital Suburban")));
            Assert.False(InstrumentParameterService.IsAmpleSound(new UInstrument { Name = "Piano", Author = "Other" }));
            Assert.False(InstrumentParameterService.IsAmpleSound(null));
        }

        [Fact]
        public void AmpleAutoLegatoDefaultBecomesOffAndIsExplained() {
            var instrument = Ample("AGML", "Ample Sound");
            var snapshot = new InstrumentParameterSnapshot {
                SupportsNativeParameters = true,
                Status = "VST3 native parameters (2) — test",
                Parameters = new List<InstrumentParameterInfo> {
                    Param("1", "M-Master Vol", 0.5),
                    Param("104", "Auto Legato", 0.5),
                },
            };
            var result = InstrumentParameterService.ApplyCompatibilityDefaults(instrument, snapshot);
            var legato = result.Parameters.Single(p => p.Name == "Auto Legato");
            Assert.Equal(0.0, legato.DefaultValue, 6);
            Assert.Equal(104u, legato.NumericId);
            Assert.Equal("104", legato.Id);
            Assert.True(legato.IsAutomatable);
            // Unrelated parameters keep the plug-in defaults.
            Assert.Equal(0.5, result.Parameters.Single(p => p.Name == "M-Master Vol").DefaultValue, 6);
            Assert.Contains("Auto Legato", result.Status);
            Assert.Contains("OFF", result.Status);
            Assert.True(result.SupportsNativeParameters);
            // The original snapshot is not mutated.
            Assert.Equal(0.5, snapshot.Parameters.Single(p => p.Name == "Auto Legato").DefaultValue, 6);
        }

        [Fact]
        public void NonAmpleSnapshotsAreUnchanged() {
            var instrument = new UInstrument { Name = "Dexed", Author = "Digital Suburban" };
            var snapshot = new InstrumentParameterSnapshot {
                SupportsNativeParameters = true,
                Status = "VST3 native parameters (1)",
                Parameters = new List<InstrumentParameterInfo> { Param("7", "Auto Legato", 0.5) },
            };
            var result = InstrumentParameterService.ApplyCompatibilityDefaults(instrument, snapshot);
            Assert.Same(snapshot, result);
            Assert.Equal(0.5, result.Parameters[0].DefaultValue, 6);
            Assert.DoesNotContain("Compatibility", result.Status);
        }

        [Fact]
        public void AutoLegatoDetectionIsScopedToAmpleSound() {
            var ample = Ample();
            var param = Param("104", "Auto Legato", 0.5);
            Assert.True(InstrumentParameterService.IsAutoLegato(ample, param));
            Assert.False(InstrumentParameterService.IsAutoLegato(ample, Param("1", "M-Master Vol", 0.5)));
            Assert.False(InstrumentParameterService.IsAutoLegato(new UInstrument { Name = "Dexed", Author = "Digital Suburban" }, param));
            Assert.False(InstrumentParameterService.IsAutoLegato(ample, null!));
        }
    }
}
