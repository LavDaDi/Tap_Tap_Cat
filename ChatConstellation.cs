using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace TapTapCat;

public sealed class ChatConstellation : FrameworkElement
{
    private readonly record struct Star(double X, double Y, double Z, int Parent);
    private readonly List<Star> stars = [];
    private readonly DrawingVisual drawing = new();
    private readonly Brush[] glow = new Brush[2];
    private readonly Brush[][] lights = new Brush[2][];
    private readonly Pen[] links = new Pen[2];
    private Point[] points = [];
    private double[] depth = [];
    private int count = 1;
    private int previousCount = 1;
    private double growthStart;
    private TimeSpan? lastFrame;
    private double time;
    private bool rendering;
    private bool dark = true;
    private Window? owner;

    public ChatConstellation()
    {
        AddVisualChild(drawing);
        Loaded += (_, _) =>
        {
            owner = Window.GetWindow(this);
            if (owner is not null)
                owner.StateChanged += OnWindowStateChanged;
            SystemParameters.StaticPropertyChanged += OnSystemSettingChanged;
            UpdateMotion();
        };
        Unloaded += (_, _) =>
        {
            if (owner is not null)
                owner.StateChanged -= OnWindowStateChanged;
            SystemParameters.StaticPropertyChanged -= OnSystemSettingChanged;
            owner = null;
            SetRendering(false);
        };
        IsVisibleChanged += (_, _) => UpdateMotion();
        BuildPalette(0, Color.FromRgb(26, 117, 129), Color.FromRgb(14, 146, 127));
        BuildPalette(1, Color.FromRgb(93, 177, 251), Color.FromRgb(144, 249, 218));
        stars.Add(new(0, 0, 0, -1));
    }

    internal int ChatCount => count - 1;

    internal void UpdateGraph(int chats, bool darkTheme)
    {
        int next = chats + 1;
        if (next == count && dark == darkTheme)
            return;
        if (next != count)
        {
            previousCount = Math.Min(next, count);
            growthStart = time;
            count = next;
            ExtendGraph();
        }
        dark = darkTheme;
        DrawFrame();
    }

    private void ExtendGraph()
    {
        while (stars.Count < count)
        {
            int i = stars.Count;
            double z = 1 - 2 * Fraction(i * 0.7548776662);
            double angle = 2 * Math.PI * Fraction(i * 0.6180339887);
            double ring = Math.Sqrt(1 - z * z);
            double x = ring * Math.Cos(angle), y = ring * Math.Sin(angle);
            int parent = 0;
            double best = -2;
            for (int j = 1; j < i; j += Math.Max(1, i / 160))
            {
                var other = stars[j];
                double closeness = x * other.X + y * other.Y + z * other.Z;
                if (closeness > best)
                {
                    best = closeness;
                    parent = j;
                }
            }
            stars.Add(new(x, y, z, parent));
        }
        if (points.Length < count)
        {
            points = new Point[count];
            depth = new double[count];
        }
    }

    private static double Fraction(double value) => value - Math.Floor(value);

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => index == 0 ? drawing : throw new ArgumentOutOfRangeException(nameof(index));

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        DrawFrame();
    }

    private void OnWindowStateChanged(object? sender, EventArgs e) => UpdateMotion();

    private void OnSystemSettingChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.ClientAreaAnimation))
            UpdateMotion();
    }

    private void UpdateMotion()
    {
        SetRendering(IsLoaded && IsVisible && owner?.WindowState != WindowState.Minimized && SystemParameters.ClientAreaAnimation);
        DrawFrame();
    }

    private void SetRendering(bool value)
    {
        if (rendering == value)
            return;
        if (value)
            CompositionTarget.Rendering += OnFrame;
        else
            CompositionTarget.Rendering -= OnFrame;
        lastFrame = null;
        rendering = value;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        if (e is not RenderingEventArgs frame || frame.RenderingTime == lastFrame)
            return;
        if (lastFrame is { } previous)
            time += Math.Clamp((frame.RenderingTime - previous).TotalSeconds, 0, 0.035);
        lastFrame = frame.RenderingTime;
        DrawFrame();
    }

    private void DrawFrame()
    {
        using DrawingContext dc = drawing.RenderOpen();
        double radius = Math.Min(ActualWidth, ActualHeight) * 0.41;
        if (radius <= 0)
            return;
        int palette = dark ? 1 : 0;
        double t = time;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        bool animate = SystemParameters.ClientAreaAnimation;
        double growth = animate ? Math.Clamp((t - growthStart) / 1.15, 0, 1) : 1;
        growth = growth * growth * (3 - 2 * growth);
        double from = Presence(previousCount);
        double presence = from + (Presence(count) - from) * growth;
        double spread = radius * presence;
        dc.DrawEllipse(glow[palette], null, center, spread * 1.24, spread * 1.24);
        double yaw = t * 0.15, pitch = 0.28 + Math.Sin(t * 0.21) * 0.14;
        double sinYaw = Math.Sin(yaw), cosYaw = Math.Cos(yaw);
        double sinPitch = Math.Sin(pitch), cosPitch = Math.Cos(pitch);
        for (int i = 0; i < count && count > 1; i++)
        {
            var star = stars[i];
            double x = star.X * cosYaw + star.Z * sinYaw;
            double z = star.Z * cosYaw - star.X * sinYaw;
            double y = star.Y * cosPitch - z * sinPitch;
            z = z * cosPitch + star.Y * sinPitch;
            double perspective = 1 + z * 0.13;
            var point = new Point(center.X + x * spread * perspective, center.Y + y * spread * perspective);
            if (i >= previousCount && star.Parent >= 0)
                point = points[star.Parent] + (point - points[star.Parent]) * growth;
            points[i] = point;
            depth[i] = z;
        }

        for (int i = 1; i < count; i++)
        {
            int parent = stars[i].Parent;
            double reveal = i >= previousCount ? growth : 1;
            double opacity = (0.50 + (depth[i] + depth[parent]) * 0.19) * reveal;
            dc.PushOpacity(opacity);
            dc.DrawLine(links[palette], points[parent], points[i]);
            dc.Pop();
            if (i >= 7 && (i % 3 == 0))
            {
                int neighbor = i - 5;
                double length = (points[i] - points[neighbor]).Length / spread;
                double fade = Math.Clamp((1.1 - length) / 0.28, 0, 1);
                dc.PushOpacity(0.28 * fade * reveal);
                dc.DrawLine(links[palette], points[neighbor], points[i]);
                dc.Pop();
            }
        }
        for (int i = 1; i < count; i++)
        {
            double front = (depth[i] + 1) * 0.5;
            double size = (1.5 + front * 1.32) * (1 + 0.3 / (1 + count / 12.0));
            dc.PushOpacity((0.42 + front * 0.58) * (i >= previousCount ? growth : 1));
            dc.DrawEllipse(glow[palette], null, points[i], size * 3, size * 3);
            dc.DrawEllipse(lights[palette][i % 3 == 0 ? 1 : 0], null, points[i], size, size);
            dc.Pop();
        }
        if (count == 1 && animate)
        {
            double wave = Fraction(t / 3.2);
            double ring = 8 + Math.Min(radius * 0.2, 34) * wave;
            dc.PushOpacity(Math.Sin(Math.PI * wave) * (1 - wave) * 0.65);
            dc.DrawEllipse(null, links[palette], center, ring, ring);
            dc.Pop();
        }
        double pulse = 3.4 + Math.Sin(t * 2.2) * 0.6;
        dc.DrawEllipse(glow[palette], null, center, 21, 21);
        dc.DrawEllipse(lights[palette][1], null, center, pulse, pulse);
    }

    private static double Presence(int nodes) => nodes == 1 ? 0.26 : Math.Min(1, 0.36 + Math.Log(nodes) * 0.15);

    private void BuildPalette(int index, Color blue, Color teal)
    {
        var halo = new RadialGradientBrush(Color.FromArgb(44, blue.R, blue.G, blue.B), Colors.Transparent);
        halo.Freeze();
        glow[index] = halo;
        lights[index] = [BrushWithAlpha(blue, 247), BrushWithAlpha(teal, 246)];
        var link = new Pen(BrushWithAlpha(blue, 166), 0.95);
        link.Freeze();
        links[index] = link;
    }

    private static Brush BrushWithAlpha(Color color, byte alpha)
    {
        color.A = alpha;
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
