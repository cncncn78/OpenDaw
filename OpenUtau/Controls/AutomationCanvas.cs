using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using OpenUtau.Core.Ustx;

namespace OpenUtau.App.Controls {
    /// <summary>
    /// Envelope editor for one instrument parameter. X is project time in ticks,
    /// Y is the normalized 0..1 value. Left-click empty space adds a point, drag
    /// moves it, right-click a point deletes it. The first/last values hold outside
    /// the point range; values between points are linear (same as rendering).
    /// </summary>
    public class AutomationCanvas : Control {
        const double PadLeft = 44;
        const double PadRight = 12;
        const double PadTop = 14;
        const double PadBottom = 22;

        private List<UAutomationPoint> points = new List<UAutomationPoint>();
        private int dragIndex = -1;
        private int hoverIndex = -1;

        public int TotalTicks { get; private set; } = 1920;
        public int BeatTicks { get; private set; } = 480;
        public int SnapTicks { get; private set; } = 120;

        public event Action? PointsChanged;

        public AutomationCanvas() {
            ClipToBounds = true;
            Focusable = true;
        }

        public void Configure(int totalTicks, int beatTicks, int snapTicks) {
            TotalTicks = Math.Max(1, totalTicks);
            BeatTicks = Math.Max(1, beatTicks);
            SnapTicks = Math.Max(1, snapTicks);
            InvalidateVisual();
        }

        public void SetPoints(IEnumerable<UAutomationPoint>? source) {
            points = source == null
                ? new List<UAutomationPoint>()
                : source.Where(p => p != null)
                    .Select(p => new UAutomationPoint { position = Math.Clamp(p.position, 0, TotalTicks), value = Math.Clamp(p.value, 0.0, 1.0) })
                    .OrderBy(p => p.position)
                    .ToList();
            dragIndex = -1;
            hoverIndex = -1;
            InvalidateVisual();
        }

        public List<UAutomationPoint> Snapshot() => points
            .Select(p => new UAutomationPoint { position = p.position, value = p.value })
            .ToList();

        Rect PlotRect => new Rect(
            PadLeft,
            PadTop,
            Math.Max(1, Bounds.Width - PadLeft - PadRight),
            Math.Max(1, Bounds.Height - PadTop - PadBottom));

        double XForTick(int tick) => PlotRect.Left + PlotRect.Width * Math.Clamp(tick, 0, TotalTicks) / (double)TotalTicks;
        double YForValue(double value) => PlotRect.Bottom - PlotRect.Height * Math.Clamp(value, 0.0, 1.0);
        int TickForX(double x) {
            double ratio = Math.Clamp((x - PlotRect.Left) / PlotRect.Width, 0.0, 1.0);
            int tick = (int)Math.Round(ratio * TotalTicks);
            if (SnapTicks > 1) {
                tick = (int)Math.Round(tick / (double)SnapTicks) * SnapTicks;
            }
            return Math.Clamp(tick, 0, TotalTicks);
        }
        double ValueForY(double y) => Math.Clamp((PlotRect.Bottom - y) / PlotRect.Height, 0.0, 1.0);

        int HitTest(Point p) {
            int best = -1;
            double bestDistance = 12 * 12;
            for (int i = 0; i < points.Count; ++i) {
                double dx = XForTick(points[i].position) - p.X;
                double dy = YForValue(points[i].value) - p.Y;
                double d = dx * dx + dy * dy;
                if (d <= bestDistance) {
                    bestDistance = d;
                    best = i;
                }
            }
            return best;
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e) {
            base.OnPointerPressed(e);
            if (Bounds.Width <= PadLeft + PadRight || Bounds.Height <= PadTop + PadBottom) {
                return;
            }
            var p = e.GetPosition(this);
            var properties = e.GetCurrentPoint(this).Properties;
            int hit = HitTest(p);
            if (properties.IsRightButtonPressed) {
                if (hit >= 0) {
                    points.RemoveAt(hit);
                    dragIndex = -1;
                    hoverIndex = -1;
                    PointsChanged?.Invoke();
                    InvalidateVisual();
                }
                e.Handled = true;
                return;
            }
            if (!properties.IsLeftButtonPressed) {
                return;
            }
            if (hit >= 0) {
                dragIndex = hit;
            } else {
                var point = new UAutomationPoint {
                    position = TickForX(p.X),
                    value = ValueForY(p.Y),
                };
                points.Add(point);
                points = points.OrderBy(x => x.position).ThenBy(x => x.value).ToList();
                dragIndex = points.IndexOf(point);
                PointsChanged?.Invoke();
            }
            e.Pointer.Capture(this);
            e.Handled = true;
            InvalidateVisual();
        }

        protected override void OnPointerMoved(PointerEventArgs e) {
            base.OnPointerMoved(e);
            var p = e.GetPosition(this);
            if (dragIndex >= 0 && dragIndex < points.Count) {
                var point = points[dragIndex];
                point.position = TickForX(p.X);
                point.value = ValueForY(p.Y);
                points = points.OrderBy(x => x.position).ThenBy(x => x.value).ToList();
                dragIndex = points.IndexOf(point);
                PointsChanged?.Invoke();
                InvalidateVisual();
                e.Handled = true;
            } else {
                int hover = HitTest(p);
                if (hover != hoverIndex) {
                    hoverIndex = hover;
                    InvalidateVisual();
                }
            }
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e) {
            base.OnPointerReleased(e);
            if (dragIndex >= 0) {
                dragIndex = -1;
                e.Pointer.Capture(null);
                PointsChanged?.Invoke();
                InvalidateVisual();
                e.Handled = true;
            }
        }

        protected override void OnPointerExited(PointerEventArgs e) {
            base.OnPointerExited(e);
            if (hoverIndex != -1) {
                hoverIndex = -1;
                InvalidateVisual();
            }
        }

        void DrawLabel(DrawingContext context, string text, Point anchor, TextAlignment align = TextAlignment.Left) {
            using var layout = new TextLayout(text, new Typeface(FontFamily.Default), 10,
                ThemeManager.ForegroundBrush, TextAlignment.Left, TextWrapping.NoWrap);
            double x = align switch {
                TextAlignment.Center => anchor.X - layout.Width / 2,
                TextAlignment.Right => anchor.X - layout.Width,
                _ => anchor.X,
            };
            layout.Draw(context, new Point(x, anchor.Y));
        }

        public override void Render(DrawingContext context) {
            base.Render(context);
            var plot = PlotRect;
            var gridPen = new Pen(ThemeManager.NeutralAccentBrushSemi, 1);
            var axisPen = new Pen(ThemeManager.NeutralAccentBrush, 1);
            var envelopePen = new Pen(ThemeManager.AccentBrush1, 2);
            var pointBrush = ThemeManager.AccentBrush1;
            var pointPen = new Pen(ThemeManager.ForegroundBrush, 1);

            // Plot background and frame.
            context.FillRectangle(ThemeManager.NeutralAccentBrushSemi, plot, 1);
            context.DrawRectangle(null, axisPen, plot);

            // Horizontal value grid at 0, 25, 50, 75, 100 %.
            for (int i = 0; i <= 4; ++i) {
                double value = i / 4.0;
                double y = YForValue(value);
                context.DrawLine(gridPen, new Point(plot.Left, y), new Point(plot.Right, y));
                DrawLabel(context, $"{i * 25}%", new Point(plot.Left - 6, y - 6), TextAlignment.Right);
            }

            // Vertical beat/bar grid.
            int beat = 0;
            for (int tick = 0; tick <= TotalTicks; tick += BeatTicks, ++beat) {
                double x = XForTick(tick);
                bool bar = beat % 4 == 0;
                context.DrawLine(bar ? axisPen : gridPen, new Point(x, plot.Top), new Point(x, plot.Bottom));
                if (bar && (x + 42 < plot.Right || beat == 0)) {
                    DrawLabel(context, $"bar {beat / 4 + 1}", new Point(x + 3, plot.Bottom + 3));
                }
            }

            if (points.Count == 0) {
                DrawLabel(context, "Click to add an automation point; drag to move, right-click to delete.",
                    new Point(plot.Left + plot.Width / 2, plot.Top + plot.Height / 2 - 6), TextAlignment.Center);
                return;
            }

            // Hold first/last values outside the point range.
            var poly = new List<Point> {
                new Point(plot.Left, YForValue(points[0].value)),
            };
            foreach (var point in points) {
                poly.Add(new Point(XForTick(point.position), YForValue(point.value)));
            }
            poly.Add(new Point(plot.Right, YForValue(points[points.Count - 1].value)));
            for (int i = 1; i < poly.Count; ++i) {
                context.DrawLine(envelopePen, poly[i - 1], poly[i]);
            }

            for (int i = 0; i < points.Count; ++i) {
                double radius = i == dragIndex ? 5.5 : i == hoverIndex ? 4.5 : 3.5;
                var center = new Point(XForTick(points[i].position), YForValue(points[i].value));
                context.DrawEllipse(pointBrush, pointPen, center, radius, radius);
            }
        }
    }
}
