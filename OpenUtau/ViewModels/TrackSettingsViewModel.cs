using System;
using System.Collections.Generic;
using System.Linq;
using DynamicData.Binding;
using OpenUtau.Api;
using OpenUtau.Classic;
using OpenUtau.Core;
using OpenUtau.Core.Render;
using OpenUtau.Core.Ustx;
using OpenUtau.Core.Util;
using ReactiveUI;
using ReactiveUI.Primitives;
using ReactiveUI.SourceGenerators;

namespace OpenUtau.App.ViewModels {
    /// <summary>
    /// Backs the vocal properties dialog. It edits the track's name, color,
    /// volume and pan, and its singer, phonemizer, renderer, resampler / wavtool
    /// and expression graph. Everything is applied together on OK.
    /// </summary>
    public partial class TrackSettingsViewModel : ViewModelBase {
        public UTrack Track { get; private set; }
        public bool IsVocalTrack => Track.TrackType == UTrackType.Vocal;
        public string TrackTypeLabel => Track.TrackType switch {
            UTrackType.Vocal => ThemeManager.GetString("dialogs.trackproperties.typeVocal"),
            UTrackType.Audio => ThemeManager.GetString("dialogs.trackproperties.typeAudio"),
            UTrackType.Instrument => ThemeManager.GetString("dialogs.trackproperties.typeInstrument"),
            _ => Track.TrackType.ToString(),
        };

        public ObservableCollectionExtended<TrackTypeChoice> TypeChoices => typeChoices;
        [Reactive] public partial TrackTypeChoice? SelectedType { get; set; }
        public ObservableCollectionExtended<ColorChoice> Colors => colors;
        [Reactive] public partial ColorChoice? SelectedColor { get; set; }
        [Reactive] public partial string TrackName { get; set; } = string.Empty;
        [Reactive] public partial double Volume { get; set; }
        [Reactive] public partial double Pan { get; set; }

        public ObservableCollectionExtended<SingerChoice> Singers => singers;
        [Reactive] public partial SingerChoice? SelectedSinger { get; set; }
        public ObservableCollectionExtended<PhonemizerChoice> Phonemizers => phonemizers;
        [Reactive] public partial PhonemizerChoice? SelectedPhonemizer { get; set; }
        public ObservableCollectionExtended<RendererChoice> RendererChoices => rendererChoices;
        [Reactive] public partial RendererChoice? SelectedRenderer { get; set; }

        public ObservableCollectionExtended<IResampler> Resamplers => resamplers;
        [Reactive] public partial IResampler? Resampler { get; set; }
        [Reactive] public partial bool NeedsResampler { get; set; }
        public ObservableCollectionExtended<IWavtool> Wavtools => wavtools;
        [Reactive] public partial IWavtool? Wavtool { get; set; }
        [Reactive] public partial bool NeedsWavtool { get; set; }
        [Reactive] public partial bool HasRenderer { get; set; }
        /// <summary>The graphs the track can use: its renderer's default, or any graph made for its renderer.</summary>
        public ObservableCollectionExtended<GraphChoice> Graphs => graphs;
        [Reactive] public partial GraphChoice? Graph { get; set; }

        public sealed class SingerChoice {
            public readonly USinger? Singer;
            readonly string label;
            public SingerChoice(USinger? singer, string label) {
                Singer = singer;
                this.label = label;
            }
            public override string ToString() => label;
        }

        public sealed class PhonemizerChoice {
            public readonly PhonemizerFactory Factory;
            public PhonemizerChoice(PhonemizerFactory factory) {
                Factory = factory;
            }
            public override string ToString() => Factory.ToString();
        }

        public sealed class RendererChoice {
            public readonly string Name;
            public RendererChoice(string name) {
                Name = name;
            }
            public override string ToString() => Name;
        }

        public sealed class GraphChoice {
            /// <summary>The graph's id; null for the renderer's default.</summary>
            public readonly string? Id;
            readonly string label;
            public GraphChoice(string? id, string label) {
                Id = id;
                this.label = label;
            }
            public override string ToString() => label;
        }

        ObservableCollectionExtended<TrackTypeChoice> typeChoices = new ObservableCollectionExtended<TrackTypeChoice>();
        ObservableCollectionExtended<ColorChoice> colors = new ObservableCollectionExtended<ColorChoice>();
        ObservableCollectionExtended<SingerChoice> singers = new ObservableCollectionExtended<SingerChoice>();
        ObservableCollectionExtended<PhonemizerChoice> phonemizers = new ObservableCollectionExtended<PhonemizerChoice>();
        ObservableCollectionExtended<RendererChoice> rendererChoices = new ObservableCollectionExtended<RendererChoice>();
        ObservableCollectionExtended<IResampler> resamplers = new ObservableCollectionExtended<IResampler>();
        ObservableCollectionExtended<IWavtool> wavtools = new ObservableCollectionExtended<IWavtool>();
        ObservableCollectionExtended<GraphChoice> graphs = new ObservableCollectionExtended<GraphChoice>();
        bool initializing = true;
        bool updating;

        public TrackSettingsViewModel(UTrack track) {
            ToolsManager.Inst.Initialize();
            Track = track;
            TrackName = track.TrackName;
            Volume = track.Volume;
            Pan = track.Pan;

            // Vocal and Instrument tracks can be swapped in place; Audio tracks
            // have wave parts rather than notes and are not converted here.
            typeChoices.Add(new TrackTypeChoice(UTrackType.Vocal, ThemeManager.GetString("dialogs.trackproperties.typeVocal")));
            typeChoices.Add(new TrackTypeChoice(UTrackType.Instrument, ThemeManager.GetString("dialogs.trackproperties.typeInstrument")));
            SelectedType = typeChoices.FirstOrDefault(c => c.Type == track.TrackType);

            foreach (var color in ThemeManager.TrackColors) {
                colors.Add(new ColorChoice(color));
            }
            SelectedColor = colors.FirstOrDefault(c => c.Name == track.TrackColor)
                ?? colors.FirstOrDefault(c => c.Name == "Blue")
                ?? colors.FirstOrDefault();

            // Singers: "(No singer)" plus every installed singer, sorted by display name.
            singers.Add(new SingerChoice(null, ThemeManager.GetString("dialogs.trackproperties.noSinger")));
            var installed = SingerManager.Inst.Singers.Values
                .Where(s => s.Found)
                .OrderBy(s => s.LocalizedName, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            if (track.Singer != null && track.Singer.Found && !installed.Any(s => s.Id == track.Singer.Id)) {
                installed.Insert(0, track.Singer);
            }
            foreach (var singer in installed) {
                singers.Add(new SingerChoice(singer, singer.LocalizedName));
            }
            var currentSinger = track.Singer;
            bool hasSinger = currentSinger != null && currentSinger.Found;
            SelectedSinger = hasSinger
                ? singers.FirstOrDefault(c => c.Singer != null && c.Singer.Id == currentSinger!.Id) ?? singers[0]
                : singers[0];

            foreach (var factory in PhonemizerFactory.GetAll()) {
                phonemizers.Add(new PhonemizerChoice(factory));
            }
            SelectedPhonemizer = phonemizers.FirstOrDefault(c => c.Factory.type == track.Phonemizer?.GetType())
                ?? phonemizers.FirstOrDefault();

            RebuildRenderers(preferCurrent: true);
            RefreshRendererDependent();

            this.WhenAnyValue(x => x.SelectedSinger).Subscribe(_ => {
                if (initializing || updating) {
                    return;
                }
                OnSingerChanged();
            });
            this.WhenAnyValue(x => x.SelectedRenderer).Subscribe(_ => {
                if (initializing || updating) {
                    return;
                }
                updating = true;
                try {
                    RefreshRendererDependent();
                } finally {
                    updating = false;
                }
            });
            this.WhenAnyValue(x => x.Resampler)
                .Subscribe(resampler => {
                    if (initializing || updating) {
                        return;
                    }
                    resampler?.CheckPermissions();
                    updating = true;
                    try {
                        var wavtool = Wavtool;
                        wavtools.Clear();
                        wavtools.AddRange(Renderers.GetSupportedWavtools(resampler));
                        if (wavtool != null && wavtools.Contains(wavtool)) {
                            Wavtool = wavtool;
                        } else {
                            Wavtool = wavtools.FirstOrDefault();
                        }
                    } finally {
                        updating = false;
                    }
                });
            this.WhenAnyValue(x => x.Wavtool)
                .Subscribe(wavtool => {
                    if (initializing || updating) {
                        return;
                    }
                    wavtool?.CheckPermissions();
                });
            initializing = false;
        }

        void RebuildRenderers(bool preferCurrent) {
            string? current = SelectedRenderer?.Name;
            if (string.IsNullOrEmpty(current)) {
                current = Track.RendererSettings.renderer;
            }
            rendererChoices.Clear();
            var singer = SelectedSinger?.Singer;
            bool singerFound = singer != null && singer.Found;
            string[] supported = singerFound
                ? Renderers.GetSupportedRenderers(singer!.SingerType)
                : Renderers.GetSupportedRenderers(USingerType.Classic);
            if (!string.IsNullOrEmpty(current) && !supported.Contains(current)) {
                supported = supported.Prepend(current).ToArray();
            }
            foreach (var name in supported) {
                rendererChoices.Add(new RendererChoice(name));
            }
            RendererChoice? pick = null;
            if (preferCurrent && !string.IsNullOrEmpty(current)) {
                pick = rendererChoices.FirstOrDefault(r => r.Name == current);
            }
            if (pick == null && singerFound) {
                var fallback = Renderers.GetDefaultRenderer(singer!.SingerType);
                pick = rendererChoices.FirstOrDefault(r => r.Name == fallback);
            }
            if (pick == null && !singerFound && !string.IsNullOrEmpty(current)) {
                pick = rendererChoices.FirstOrDefault(r => r.Name == current);
            }
            SelectedRenderer = pick ?? rendererChoices.FirstOrDefault();
        }

        void OnSingerChanged() {
            updating = true;
            try {
                var singer = SelectedSinger?.Singer;
                if (singer != null && singer.Found) {
                    // Mirror the track header: use the singer's saved phonemizer,
                    // then its declared default, when one exists.
                    string? preferred = null;
                    if (!string.IsNullOrEmpty(singer.Id) &&
                        Preferences.Default.SingerPhonemizers.TryGetValue(singer.Id, out var saved) &&
                        !string.IsNullOrEmpty(saved)) {
                        preferred = saved;
                    } else if (!string.IsNullOrEmpty(singer.DefaultPhonemizer)) {
                        preferred = singer.DefaultPhonemizer;
                    }
                    if (!string.IsNullOrEmpty(preferred)) {
                        var factory = PhonemizerFactory.Get(preferred);
                        var choice = factory != null
                            ? phonemizers.FirstOrDefault(c => c.Factory.type == factory.type)
                            : null;
                        if (choice != null) {
                            SelectedPhonemizer = choice;
                        }
                    }
                }
                RebuildRenderers(preferCurrent: true);
                RefreshRendererDependent();
            } finally {
                updating = false;
            }
        }

        void RefreshRendererDependent() {
            bool previousUpdating = updating;
            updating = true;
            try {
                string? renderer = SelectedRenderer?.Name;
                bool isClassic = renderer == Renderers.CLASSIC;
                NeedsResampler = isClassic;
                NeedsWavtool = isClassic;
                HasRenderer = !string.IsNullOrEmpty(renderer);
                if (isClassic) {
                    resamplers.Clear();
                    resamplers.AddRange(ToolsManager.Inst.Resamplers);
                    string? resamplerName = Track.RendererSettings.resampler;
                    if (string.IsNullOrEmpty(resamplerName) &&
                        !Preferences.Default.DefaultResamplers.TryGetValue(renderer!, out resamplerName)) {
                        resamplerName = string.Empty;
                    }
                    var resampler = ToolsManager.Inst.GetResampler(resamplerName);
                    Resampler = resampler;
                    wavtools.Clear();
                    wavtools.AddRange(Renderers.GetSupportedWavtools(resampler));
                    string? wavtoolName = Track.RendererSettings.wavtool;
                    if (string.IsNullOrEmpty(wavtoolName) &&
                        !Preferences.Default.DefaultWavtools.TryGetValue(renderer!, out wavtoolName)) {
                        wavtoolName = string.Empty;
                    }
                    var wavtool = ToolsManager.Inst.GetWavtool(wavtoolName);
                    Wavtool = wavtool != null && wavtools.Contains(wavtool) ? wavtool : wavtools.FirstOrDefault();
                } else {
                    resamplers.Clear();
                    wavtools.Clear();
                    Resampler = null;
                    Wavtool = null;
                }

                graphs.Clear();
                if (!string.IsNullOrEmpty(renderer)) {
                    var project = DocManager.Inst.Project;
                    var library = project.expressionGraphs ?? new List<Core.ExpressionGraph.UExpressionGraph>();
                    // The Worldline-R variants share Worldline-R's graphs.
                    string slot = Renderers.GetExpressionGraphSlot(renderer);
                    bool InSlot(Core.ExpressionGraph.UExpressionGraph g) =>
                        g.renderer != null && Renderers.GetExpressionGraphSlot(g.renderer) == slot;
                    string? defaultId = null;
                    project.defaultExpressionGraphs?.TryGetValue(slot, out defaultId);
                    var defaultGraph = library.FirstOrDefault(g => g.id == defaultId && InSlot(g));
                    string defaultName = defaultGraph != null
                        ? defaultGraph.name ?? defaultGraph.id
                        : ThemeManager.GetString("tracks.expressiongraph.none");
                    graphs.Add(new GraphChoice(null, $"{ThemeManager.GetString("tracks.expressiongraph.default")} ({defaultName})"));
                    graphs.AddRange(library.Where(InSlot).Select(g => new GraphChoice(g.id, g.name ?? g.id)));
                }
                Graph = graphs.FirstOrDefault(c => c.Id != null && c.Id == Track.ExpressionGraph) ?? graphs.FirstOrDefault();
            } finally {
                updating = previousUpdating;
            }
        }

        public void OpenResamplerLocation() {
            OS.OpenFolder(PathManager.Inst.ResamplersPath);
        }

        public void SetDefaultResampler() {
            if (Resampler != null) {
                Preferences.Default.DefaultResamplers[Track.RendererSettings.renderer] = Resampler.ToString() ?? string.Empty;
                Preferences.Save();
            }
        }

        public void OpenWavtoolLocation() {
            OS.OpenFolder(PathManager.Inst.WavtoolsPath);
        }

        public void SetDefaultWavtool() {
            if (Wavtool != null) {
                Preferences.Default.DefaultWavtools[Track.RendererSettings.renderer] = Wavtool.ToString() ?? string.Empty;
                Preferences.Save();
            }
        }

        /// <summary>
        /// Applies all edited properties. Common track fields, singer, phonemizer
        /// and renderer settings are applied in one undo group. The expression
        /// graph uses its own existing edit operation, as before.
        /// </summary>
        public void Finish() {
            var project = DocManager.Inst.Project;
            int index = project.tracks.IndexOf(Track);
            if (Graph != null && index >= 0 && Graph.Id != Track.ExpressionGraph) {
                string? id = Graph.Id;
                Core.ExpressionGraph.ExpressionGraphEdits.Apply(project, draft => draft.TrackOverrides[index] = id);
            }

            string newName = (TrackName ?? string.Empty).Trim();
            bool nameChanged = newName.Length > 0 && newName != Track.TrackName;
            bool colorChanged = SelectedColor != null && SelectedColor.Name != Track.TrackColor;
            bool volumeChanged = Math.Abs(Volume - Track.Volume) > 1e-6;
            bool panChanged = Math.Abs(Pan - Track.Pan) > 1e-6;

            // "Swap" track kind: Vocal <-> Instrument, keeping all notes and both
            // sides' settings. Audio tracks are not converted here.
            UTrackType targetType = SelectedType?.Type ?? Track.TrackType;
            bool typeChanged = Track.TrackType != UTrackType.Audio
                && targetType != Track.TrackType
                && (targetType == UTrackType.Vocal || targetType == UTrackType.Instrument);
            if (!typeChanged) {
                targetType = Track.TrackType;
            }
            bool vocalTrack = targetType == UTrackType.Vocal;

            USinger? newSinger = SelectedSinger?.Singer;
            bool hasCurrentSinger = Track.Singer != null && Track.Singer.Found;
            bool hasNewSinger = newSinger != null && newSinger.Found;
            bool singerChanged = vocalTrack && (hasCurrentSinger != hasNewSinger ||
                (hasNewSinger && newSinger!.Id != Track.Singer!.Id));
            bool phonemizerChanged = vocalTrack && SelectedPhonemizer != null &&
                SelectedPhonemizer.Factory.type != Track.Phonemizer?.GetType();

            var settings = Track.RendererSettings.Clone();
            bool renderDirty = false;
            if (vocalTrack) {
                string? newRenderer = SelectedRenderer?.Name;
                if (singerChanged && !hasNewSinger) {
                    settings = new URenderSettings();
                    renderDirty = true;
                } else if (!string.IsNullOrEmpty(newRenderer)) {
                    if (newRenderer != (settings.renderer ?? string.Empty)) {
                        settings.renderer = newRenderer;
                        settings.resampler = string.Empty;
                        settings.wavtool = string.Empty;
                        renderDirty = true;
                    }
                    if (newRenderer == Renderers.CLASSIC) {
                        string resampler = Resampler?.ToString() ?? string.Empty;
                        string wavtool = Wavtool?.ToString() ?? string.Empty;
                        if (resampler != (settings.resampler ?? string.Empty) || wavtool != (settings.wavtool ?? string.Empty)) {
                            settings.resampler = resampler;
                            settings.wavtool = wavtool;
                            renderDirty = true;
                        }
                    }
                }
            }

            bool anyChanges = typeChanged || nameChanged || colorChanged || volumeChanged || panChanged ||
                singerChanged || phonemizerChanged || renderDirty;
            if (!anyChanges) {
                return;
            }
            DocManager.Inst.StartUndoGroup("command.track.setting");
            try {
                if (typeChanged) {
                    DocManager.Inst.ExecuteCmd(new TrackChangeTypeCommand(project, Track, targetType));
                }
                if (nameChanged) {
                    DocManager.Inst.ExecuteCmd(new RenameTrackCommand(project, Track, newName));
                }
                if (colorChanged) {
                    DocManager.Inst.ExecuteCmd(new ChangeTrackColorCommand(project, Track, SelectedColor!.Name));
                }
                if (singerChanged) {
                    DocManager.Inst.ExecuteCmd(new TrackChangeSingerCommand(project, Track,
                        hasNewSinger ? newSinger! : USinger.CreateMissing(string.Empty)));
                }
                if (phonemizerChanged) {
                    DocManager.Inst.ExecuteCmd(new TrackChangePhonemizerCommand(project, Track,
                        SelectedPhonemizer!.Factory.Create()));
                }
                if (renderDirty) {
                    DocManager.Inst.ExecuteCmd(new TrackChangeRenderSettingCommand(project, Track, settings));
                }
                if (volumeChanged) {
                    Track.Volume = Volume;
                    DocManager.Inst.ExecuteCmd(new VolumeChangeNotification(Track.TrackNo, Track.Muted ? -24 : Volume));
                }
                if (panChanged) {
                    Track.Pan = Pan;
                    DocManager.Inst.ExecuteCmd(new PanChangeNotification(Track.TrackNo, Pan));
                }
            } finally {
                DocManager.Inst.EndUndoGroup();
            }
            if (phonemizerChanged && SelectedPhonemizer != null) {
                var name = SelectedPhonemizer.Factory.type.FullName;
                if (!string.IsNullOrEmpty(name)) {
                    Preferences.Default.RecentPhonemizers.Remove(name);
                    Preferences.Default.RecentPhonemizers.Insert(0, name);
                    while (Preferences.Default.RecentPhonemizers.Count > 8) {
                        Preferences.Default.RecentPhonemizers.RemoveRange(8, Preferences.Default.RecentPhonemizers.Count - 8);
                    }
                    Preferences.Save();
                }
            }
            MessageBus.Current.SendMessage(new TracksRefreshEvent());
            if (typeChanged || singerChanged || phonemizerChanged || renderDirty) {
                MessageBus.Current.SendMessage(new PianorollRefreshEvent("Part"));
            }
            DocManager.Inst.ExecuteCmd(new PreRenderNotification());
        }
    }
}
