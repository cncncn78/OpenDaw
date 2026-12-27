using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using OpenUtau.App.ViewModels;
using OpenUtau.Core;
using OpenUtau.Core.Effects;
using OpenUtau.Core.Ustx;

namespace OpenUtau.App.Views {
    /// <summary>
    /// Creates or edits an effect track. A target (audio/vocal/instrument track)
    /// is mandatory: OK stays disabled until one is selected. The chain holds
    /// several effects that run serially in list order; each track can have a
    /// chain of VST3/VST2 effects and built-in EQ/compressor/reverb.
    /// </summary>
    public partial class EffectTrackDialog : Window {
        private readonly UProject project;
        private readonly UTrack? existing;
        private readonly List<int> targetTrackNos = new List<int>();
        private readonly List<EffectInfo> effects = new List<EffectInfo>();
        private readonly ObservableCollection<UTrackEffect> chain = new ObservableCollection<UTrackEffect>();

        public EffectTrackDialog() : this(DocManager.Inst.Project, null) {
        }

        public EffectTrackDialog(UProject project, UTrack? existing) {
            InitializeComponent();
            this.project = project;
            this.existing = existing;
            Title = existing == null ? "New Effect Track" : "Effect Track";

            var targets = new List<string>();
            for (int i = 0; i < project.tracks.Count; ++i) {
                var track = project.tracks[i];
                if (!EffectChainBuilder.IsValidTarget(track)) {
                    continue;
                }
                targetTrackNos.Add(i);
                string kind = track.TrackType == UTrackType.Audio ? "Audio"
                    : track.TrackType == UTrackType.Instrument ? "Instrument" : "Vocal";
                targets.Add($"#{i + 1}  {track.TrackName}  ({kind})");
            }
            TargetBox.ItemsSource = targets;
            HintText.Text = targets.Count == 0
                ? "No audio/vocal/instrument track exists yet. Create one first, then add an effect track and choose it as the target."
                : "Choose the target track. Effect tracks only take audio/vocal/instrument tracks as targets; the chain is processed serially, and multiple effect tracks on the same target run in track order.";
            if (existing != null) {
                int idx = targetTrackNos.IndexOf(existing.EffectTargetTrackNo);
                TargetBox.SelectedIndex = idx;
                foreach (var entry in TrackChangeEffectSettingsCommand.CloneChain(existing.EffectChain)) {
                    chain.Add(entry);
                }
            } else {
                TargetBox.SelectedIndex = -1;
            }

            // Built-in effects are available immediately; VST effects are scanned
            // on a background thread and appended through Changed (never block the
            // dialog/UI thread while third-party plug-ins are probed).
            effects.AddRange(EffectManager.Inst.Effects);
            EffectBox.ItemsSource = effects.Select(e => e.DisplayName).ToList();
            if (effects.Count > 0) {
                EffectBox.SelectedIndex = 0;
            }
            ChainList.ItemsSource = chain;
            chain.CollectionChanged += (_, _) => UpdateButtons();
            EffectManager.Inst.Changed += OnEffectsChanged;
            Closed += (_, _) => EffectManager.Inst.Changed -= OnEffectsChanged;
            UpdateButtons();
        }

        private void OnEffectsChanged() {
            Dispatcher.UIThread.Post(RefreshEffects);
        }

        private void RefreshEffects() {
            if (!IsVisible) {
                return;
            }
            string? selectedId = EffectBox.SelectedIndex >= 0 && EffectBox.SelectedIndex < effects.Count
                ? effects[EffectBox.SelectedIndex].Id
                : null;
            effects.Clear();
            effects.AddRange(EffectManager.Inst.Effects);
            EffectBox.ItemsSource = effects.Select(e => e.DisplayName).ToList();
            int index = selectedId == null ? 0 : effects.FindIndex(e => e.Id == selectedId);
            EffectBox.SelectedIndex = effects.Count == 0 ? -1 : Math.Max(0, index);
        }

        private void UpdateButtons() {
            OkButton.IsEnabled = TargetBox.SelectedIndex >= 0 && TargetBox.SelectedIndex < targetTrackNos.Count;
            RemoveButton.IsEnabled = ChainList.SelectedIndex >= 0;
        }

        private void OnTargetChanged(object? sender, SelectionChangedEventArgs e) => UpdateButtons();

        private void OnAddClicked(object? sender, RoutedEventArgs e) {
            int idx = EffectBox.SelectedIndex;
            if (idx < 0 || idx >= effects.Count) {
                return;
            }
            var effect = effects[idx];
            chain.Add(new UTrackEffect { EffectId = effect.Id, Name = effect.Name, Enabled = true });
            ChainList.SelectedIndex = chain.Count - 1;
            UpdateButtons();
        }

        private void OnRemoveClicked(object? sender, RoutedEventArgs e) {
            int idx = ChainList.SelectedIndex;
            if (idx >= 0 && idx < chain.Count) {
                chain.RemoveAt(idx);
                if (chain.Count > 0) {
                    ChainList.SelectedIndex = Math.Min(idx, chain.Count - 1);
                }
                UpdateButtons();
            }
        }

        private void OnOkClicked(object? sender, RoutedEventArgs e) {
            int targetIdx = TargetBox.SelectedIndex;
            if (targetIdx < 0 || targetIdx >= targetTrackNos.Count) {
                return;
            }
            int targetTrackNo = targetTrackNos[targetIdx];
            var newChain = chain.Select(x => new UTrackEffect { EffectId = x.EffectId, Name = x.Name, Enabled = x.Enabled }).ToList();
            if (existing == null) {
                var track = TracksViewModel.CreateTrack(project, UTrackType.Effects);
                track.EffectTargetTrackNo = targetTrackNo;
                track.EffectChain = newChain;
                track.TrackNo = project.tracks.Count;
                DocManager.Inst.StartUndoGroup("command.track.add");
                DocManager.Inst.ExecuteCmd(new AddTrackCommand(project, track));
                DocManager.Inst.EndUndoGroup();
            } else {
                DocManager.Inst.StartUndoGroup("command.track.setting");
                DocManager.Inst.ExecuteCmd(new TrackChangeEffectSettingsCommand(project, existing, targetTrackNo, newChain));
                DocManager.Inst.EndUndoGroup();
            }
            Close();
        }

        private void OnCancelClicked(object? sender, RoutedEventArgs e) {
            Close();
        }
    }
}
