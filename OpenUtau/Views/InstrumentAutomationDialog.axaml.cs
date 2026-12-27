using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using OpenUtau.App.ViewModels;
using OpenUtau.Core;
using OpenUtau.Core.Instruments;
using OpenUtau.Core.Ustx;

namespace OpenUtau.App.Views {
    /// <summary>
    /// Edits the native parameter automation envelopes of an instrument track.
    /// Works on a copy; OK commits one undoable TrackChangeInstrumentAutomationCommand
    /// and requests a re-render; Cancel discards.
    /// </summary>
    public partial class InstrumentAutomationDialog : Window {
        private readonly UTrack track;
        private readonly List<InstrumentParameterInfo> parameters = new List<InstrumentParameterInfo>();
        private readonly Dictionary<string, List<UAutomationPoint>> working;
        private string currentId = string.Empty;
        private bool loading;

        public InstrumentAutomationDialog() : this(new UTrack(DocManager.Inst.Project)) { }

        public InstrumentAutomationDialog(UTrack track) {
            InitializeComponent();
            this.track = track;
            working = InstrumentAutomation.Clone(track.InstrumentAutomation);
            var instrument = InstrumentManager.Inst.GetOrDefault(track.InstrumentId);
            var snapshot = InstrumentParameterService.Describe(instrument);
            parameters = snapshot.Parameters.ToList();
            EnvelopeCanvas.PointsChanged += OnPointsChanged;

            if (parameters.Count == 0) {
                StatusText.Text = snapshot.SupportsNativeParameters
                    ? "This instrument exposes no editable native parameters, so there is nothing to automate."
                    : snapshot.Status + " Parameter automation is available for VST3/VST2 native parameters.";
                ParamCombo.IsEnabled = false;
                ParamCombo.PlaceholderText = "No automatable parameters";
                ClearButton.IsEnabled = false;
                OkButton.Content = "Close";
                EnvelopeCanvas.Configure(1920, 480, 120);
                return;
            }

            var project = DocManager.Inst.Project;
            int resolution = Math.Max(1, project.resolution);
            int maxPartEnd = project.parts
                .Where(p => p.trackNo == track.TrackNo)
                .Select(p => p.End)
                .DefaultIfEmpty(0)
                .Max();
            int maxLane = working.Values
                .Where(l => l != null)
                .SelectMany(l => l)
                .Where(p => p != null)
                .Select(p => p.position)
                .DefaultIfEmpty(0)
                .Max();
            int totalTicks = Math.Max(Math.Max(maxPartEnd, maxLane) + resolution * 2, resolution * 4);
            totalTicks = ((totalTicks + resolution - 1) / resolution) * resolution;

            StatusText.Text = $"{instrument.Name}: {parameters.Count} native parameters available. Click empty space to add a point, drag points to move, right-click a point to delete. The envelope is linear between points and holds its first/last value before/after the points; a lane with no points uses the static parameter value / plug-in default. Applied on render in ~6 ms blocks.";
            loading = true;
            ParamCombo.ItemsSource = parameters
                .Select(p => string.IsNullOrEmpty(p.Units) ? p.Name : $"{p.Name} ({p.Units})")
                .ToList();
            int initial = parameters.FindIndex(p => working.ContainsKey(p.Id));
            if (initial < 0) {
                initial = 0;
            }
            ParamCombo.SelectedIndex = initial;
            currentId = parameters[initial].Id;
            EnvelopeCanvas.Configure(totalTicks, resolution, Math.Max(1, resolution / 4));
            loading = false;
            LoadCurrentLane();
        }

        private void ParamChanged(object? sender, SelectionChangedEventArgs e) {
            if (loading || ParamCombo.SelectedIndex < 0 || ParamCombo.SelectedIndex >= parameters.Count) {
                return;
            }
            SaveCurrentLane();
            currentId = parameters[ParamCombo.SelectedIndex].Id;
            LoadCurrentLane();
        }

        private void SaveCurrentLane() {
            if (string.IsNullOrEmpty(currentId)) {
                return;
            }
            var points = EnvelopeCanvas.Snapshot();
            if (points.Count == 0) {
                working.Remove(currentId);
            } else {
                working[currentId] = points;
            }
        }

        private void LoadCurrentLane() {
            EnvelopeCanvas.SetPoints(working.TryGetValue(currentId, out var lane) ? lane : null);
            UpdateInfo();
        }

        private void OnPointsChanged() {
            UpdateInfo();
        }

        private void UpdateInfo() {
            var points = EnvelopeCanvas.Snapshot();
            if (points.Count == 0) {
                ValueInfo.Text = "No points in this lane — the static parameter value / plug-in default is used.";
                return;
            }
            double min = points.Min(p => p.value);
            double max = points.Max(p => p.value);
            ValueInfo.Text = $"{points.Count} point(s) · {min * 100:0.#}% – {max * 100:0.#}% · range 0..{EnvelopeCanvas.TotalTicks} ticks";
        }

        private void ClearClicked(object? sender, RoutedEventArgs e) {
            EnvelopeCanvas.SetPoints(null);
            if (!string.IsNullOrEmpty(currentId)) {
                working.Remove(currentId);
            }
            UpdateInfo();
        }

        private void OkClicked(object? sender, RoutedEventArgs e) {
            if (parameters.Count == 0) {
                Close();
                return;
            }
            SaveCurrentLane();
            var cleaned = InstrumentAutomation.Clone(working);
            var project = DocManager.Inst.Project;
            DocManager.Inst.StartUndoGroup("command.track.setting");
            try {
                DocManager.Inst.ExecuteCmd(new TrackChangeInstrumentAutomationCommand(project, track, cleaned));
                DocManager.Inst.ExecuteCmd(new PreRenderNotification());
            } finally {
                DocManager.Inst.EndUndoGroup();
            }
            Close();
        }

        private void CancelClicked(object? sender, RoutedEventArgs e) {
            Close();
        }
    }
}
