using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Aeris.Core;
using Aeris.Windows;

namespace Aeris.UI;

internal enum Pose { Starting, Setup, Off, Failed, Idle, Listen, Hearing, Decoding, Work, Point, Held, Muted }

public partial class Drop : Window
{
    internal event Action? Opened;
    internal event Action<bool>? Moving;
    internal event Action? MicToggled;
    Pixel start, origin;
    bool dragging;
    bool? animated;
    bool micEnabled = true;
    bool hovering;
    readonly DispatcherTimer hideMicTimer = new() { Interval = TimeSpan.FromMilliseconds(320) };
    internal Pose Current { get; private set; }

    internal Drop()
    {
        InitializeComponent();
        ApplyLocalization();
        SourceInitialized += (_, _) => this.Overlay();
        Closed += (_, _) => { hideMicTimer.Stop(); Sphere.StopLoop(); };
        hideMicTimer.Tick += (_, _) =>
        {
            hideMicTimer.Stop();
            if (!hovering && micEnabled) MicToggle.Visibility = Visibility.Collapsed;
        };
        Set(Pose.Idle, false);
    }

    internal void ApplyLocalization()
    {
        Title = AppLocale.T("AERIS • Капля", "AERIS • Drop");
        AutomationProperties.SetName(Sphere, AppLocale.T("Начать сеанс или показать уведомление", "Start session or show notification"));
        Live.ToolTip = AppLocale.T("Видеопоток", "Video stream");
        var stopLabel = AppLocale.T("Стоп", "Stop");
        Stop.ToolTip = stopLabel;
        AutomationProperties.SetName(Stop, stopLabel);
        SetMicrophone(micEnabled);
        UpdatePoseDescription(Current);
    }

    internal void SetMicrophone(bool enabled)
    {
        micEnabled = enabled;
        MicOnIcon.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        MicOffIcon.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
        MicToggle.Background = enabled
            ? new SolidColorBrush(Color.FromArgb(224, 16, 29, 51))
            : new SolidColorBrush(Color.FromArgb(232, 159, 18, 57));
        MicToggle.BorderBrush = enabled
            ? new SolidColorBrush(Color.FromArgb(110, 125, 211, 252))
            : new SolidColorBrush(Color.FromArgb(190, 253, 164, 175));
        var label = enabled
            ? AppLocale.T("Выключить микрофон", "Mute microphone")
            : AppLocale.T("Включить микрофон", "Unmute microphone");
        MicToggle.ToolTip = label;
        AutomationProperties.SetName(MicToggle, label);
        MicToggle.Visibility = !enabled || hovering ? Visibility.Visible : Visibility.Collapsed;
    }

    void HoverEnter(object sender, MouseEventArgs e)
    {
        hovering = true;
        hideMicTimer.Stop();
        MicToggle.Visibility = Visibility.Visible;
    }

    void HoverLeave(object sender, MouseEventArgs e)
    {
        hovering = false;
        if (micEnabled) hideMicTimer.Start();
    }

    void MicToggleClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        MicToggled?.Invoke();
    }

    internal void Set(Pose pose, bool working, bool motion = true)
    {
        Stop.Visibility = working ? Visibility.Visible : Visibility.Collapsed;
        bool animate = motion && SystemParameters.ClientAreaAnimation;
        if (pose == Current && animated == animate) return;
        bool transition = animated != null && animate;
        animated = animate;
        Current = pose;

        UpdatePoseDescription(pose);
        Sphere.SetTarget(pose, animate, transition);
    }

    void UpdatePoseDescription(Pose pose)
    {
        string description = pose switch
        {
            Pose.Starting => AppLocale.T("Включаю микрофон", "Starting microphone"),
            Pose.Setup => AppLocale.T("Настройте микрофон", "Configure microphone"),
            Pose.Failed => AppLocale.T("Голосовое управление недоступно", "Voice control unavailable"),
            Pose.Off => AppLocale.T("Микрофон выключен", "Microphone is off"),
            Pose.Idle => AppLocale.T("Скажите имя помощника или нажмите", "Say the wake name or click"),
            Pose.Listen or Pose.Point => AppLocale.T("Слушаю", "Listening"),
            Pose.Hearing => AppLocale.T("Слышу речь", "Hearing speech"),
            Pose.Decoding => AppLocale.T("Распознаю фразу", "Transcribing speech"),
            Pose.Work => AppLocale.T("Выполняю", "Working"),
            Pose.Muted => AppLocale.T("На паузе", "Paused"),
            _ => AppLocale.T("Жду продолжения", "Waiting to resume")
        };
        Sphere.ToolTip = description;
        AutomationProperties.SetItemStatus(Sphere, description);
    }

    void Pressed(object sender, MouseButtonEventArgs e)
    {
        start = Native.Cursor();
        var box = this.Bounds();
        origin = new(box.Left, box.Top);
        Sphere.CaptureMouse();
    }

    void Dragged(object sender, MouseEventArgs e)
    {
        if (!Sphere.IsMouseCaptured) return;
        var pos = Native.Cursor();
        int dx = pos.X - start.X, dy = pos.Y - start.Y;
        if (!dragging && Math.Abs(dx) + Math.Abs(dy) < 5) return;
        if (!dragging) Moving?.Invoke(dragging = true);
        this.PlaceOverlay(new(origin.X + dx, origin.Y + dy));
    }

    void Released(object sender, MouseButtonEventArgs e)
    {
        if (!Sphere.IsMouseCaptured) return;
        bool click = !dragging;
        Sphere.ReleaseMouseCapture();
        if (click) Opened?.Invoke();
    }

    void Lost(object sender, MouseEventArgs e)
    {
        if (!dragging) return;
        var r = this.Bounds();
        this.PlaceOverlay(Display.At(r.Center).Work.Clamp(new(r.Left, r.Top), r.Width, r.Height));
        Moving?.Invoke(dragging = false);
    }
}

/// <summary>
/// Hardware-accelerated 60 FPS "Liquid Glass Iris" (D1) orb with damped-spring physics,
/// continuous Bezier eyelid morphing, natural blinking, voice halo waves, and comet arc.
/// </summary>
public sealed class IrisOrb : FrameworkElement
{
    readonly record struct Target(
        double Open, double Speech, double Busy, double SpinSpeed,
        double Hue, double Sat, double Glow,
        double Pause, double Mute, double Starting, double Scale);

    static Target ForPose(Pose pose) => pose switch
    {
        Pose.Idle => new(0.00, 0.00, 0.00, 0.15, 206, 65, 0.28, 0.0, 0.0, 0.0, 0.96),
        Pose.Listen or Pose.Point => new(0.88, 0.15, 0.00, 0.40, 188, 88, 0.68, 0.0, 0.0, 0.0, 1.00),
        Pose.Hearing => new(1.06, 1.00, 0.00, 0.90, 168, 95, 0.96, 0.0, 0.0, 0.0, 1.04),
        Pose.Decoding => new(0.62, 0.20, 0.85, 2.20, 198, 92, 0.86, 0.0, 0.0, 0.0, 1.01),
        Pose.Work => new(0.56, 0.00, 1.00, 3.00, 262, 90, 0.92, 0.0, 0.0, 0.0, 1.02),
        Pose.Held => new(0.12, 0.00, 0.00, 0.10, 42, 88, 0.52, 1.0, 0.0, 0.0, 0.97),
        Pose.Starting => new(0.10, 0.00, 0.35, 1.00, 200, 80, 0.55, 0.0, 0.0, 1.0, 0.98),
        _ => new(0.00, 0.00, 0.00, 0.00, 14, 58, 0.28, 0.0, 1.0, 0.0, 0.94) // Muted, Off, Failed, Setup
    };

    Target target = ForPose(Pose.Idle);
    double open, openV;
    double scale = 0.96, scaleV;
    double speech, busy, spinSpeed = 0.15, spinAngle, orbPhase;
    double hue = 206, sat = 65, glow = 0.28;
    double pause, mute, starting;
    double voiceSmooth;
    double blink, nextBlink = 3.2;
    double lookX, lookY, targetLookX, targetLookY, nextLook = 2.0;

    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly Random rng = new();
    double lastTime;
    bool running;
    bool animateEnabled = true;

    internal double CurrentOpen => open;
    internal double CurrentGlow => glow;

    public IrisOrb()
    {
        IsHitTestVisible = true;
        SnapsToDevicePixels = false;
    }

    internal void SetTarget(Pose pose, bool animate, bool transition)
    {
        target = ForPose(pose);
        animateEnabled = animate;
        if (!animate || !transition)
        {
            open = target.Open; openV = 0;
            scale = target.Scale; scaleV = 0;
            speech = target.Speech;
            busy = target.Busy;
            spinSpeed = target.SpinSpeed;
            hue = target.Hue;
            sat = target.Sat;
            glow = target.Glow;
            pause = target.Pause;
            mute = target.Mute;
            starting = target.Starting;
            voiceSmooth = target.Speech * 0.55;
            InvalidateVisual();
        }
        if (animate) StartLoop();
        else StopLoop();
    }

    void StartLoop()
    {
        if (running) return;
        running = true;
        lastTime = clock.Elapsed.TotalSeconds;
        CompositionTarget.Rendering += OnFrame;
    }

    internal void StopLoop()
    {
        if (!running) return;
        running = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    internal void Step(double dt)
    {
        dt = Math.Clamp(dt, 0.001, 0.05);
        double t = clock.Elapsed.TotalSeconds;

        // Damped spring physics for tactile eyelid opening and sphere scale
        (open, openV) = Spring(open, openV, target.Open, 145, 14.5, dt);
        (scale, scaleV) = Spring(scale, scaleV, target.Scale, 125, 13.5, dt);

        double k = 1 - Math.Exp(-6.8 * dt);
        speech = Lerp(speech, target.Speech, k);
        busy = Lerp(busy, target.Busy, k);
        spinSpeed = Lerp(spinSpeed, target.SpinSpeed, k);
        spinAngle = (spinAngle + spinSpeed * dt * 2.3) % (Math.PI * 2);
        hue = LerpHue(hue, target.Hue, k);
        sat = Lerp(sat, target.Sat, k);
        glow = Lerp(glow, target.Glow, k);
        pause = Lerp(pause, target.Pause, k);
        mute = Lerp(mute, target.Mute, k);
        starting = Lerp(starting, target.Starting, k);

        double rawVoice = speech * (0.55 + 0.45 * Math.Sin(t * 7.2) * Math.Cos(t * 3.1));
        voiceSmooth = Lerp(voiceSmooth, rawVoice, 1 - Math.Exp(-8.5 * dt));
        orbPhase += (0.55 + spinSpeed * 0.75 + voiceSmooth * 1.1) * dt;

        // Natural periodic blink & subtle alive gaze when awake
        if (t > nextBlink && open > 0.45 && pause < 0.2 && mute < 0.2)
        {
            blink = 1.0;
            nextBlink = t + 3.4 + rng.NextDouble() * 3.4;
        }
        blink = Math.Max(0, blink - dt * 7.5);

        if (t > nextLook)
        {
            targetLookX = open > 0.42 ? (rng.NextDouble() - 0.5) * 4.2 : 0;
            targetLookY = open > 0.42 ? (rng.NextDouble() - 0.5) * 2.2 : 0;
            nextLook = t + 1.9 + rng.NextDouble() * 2.4;
        }
        double lk = 1 - Math.Exp(-4.2 * dt);
        lookX = Lerp(lookX, targetLookX, lk);
        lookY = Lerp(lookY, targetLookY, lk);
    }

    void OnFrame(object? sender, EventArgs e)
    {
        if (!IsVisible) return;
        double now = clock.Elapsed.TotalSeconds;
        double dt = now - lastTime;
        if (dt < 0.012) return; // Cap cleanly near 60 FPS
        lastTime = now;
        Step(dt);
        InvalidateVisual();
    }

    protected override HitTestResult HitTestCore(PointHitTestParameters hitTestParameters)
    {
        var cx = ActualWidth / 2;
        var cy = ActualHeight / 2;
        var p = hitTestParameters.HitPoint;
        double dx = p.X - cx, dy = p.Y - cy;
        return dx * dx + dy * dy <= 44 * 44
            ? new PointHitTestResult(this, p)
            : null!;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth > 0 ? ActualWidth : 108;
        double h = ActualHeight > 0 ? ActualHeight : 104;
        double cx = w / 2.0, cy = h / 2.0;
        double t = clock.Elapsed.TotalSeconds;
        double breathe = animateEnabled ? 1 + Math.Sin(t * 1.85) * (0.025 * (1 - busy * 0.45)) : 1.0;
        double R = 33.0 * scale * breathe;
        double voiceAmp = voiceSmooth;

        // 1. Ambient outer luminescence
        double auraR = R * (1.46 + voiceAmp * 0.16);
        var auraBrush = new RadialGradientBrush
        {
            GradientOrigin = new(0.5, 0.5),
            Center = new(0.5, 0.5),
            RadiusX = 0.5,
            RadiusY = 0.5
        };
        auraBrush.GradientStops.Add(new(Hsl(hue, sat, 62, 0.40 * glow), 0.32));
        auraBrush.GradientStops.Add(new(Hsl((hue + 28) % 360, sat, 55, 0.14 * glow), 0.70));
        auraBrush.GradientStops.Add(new(Color.FromArgb(0, 0, 0, 0), 1.0));
        dc.DrawEllipse(auraBrush, null, new(cx, cy), auraR, auraR);

        // 2. Smooth organic voice halo waves
        if (speech > 0.03)
        {
            for (int ring = 0; ring < 2; ring++)
            {
                double baseR = R + 5.5 + ring * 5.2 + voiceAmp * (4.5 + ring * 2.5);
                var geo = new StreamGeometry();
                using (var gc = geo.Open())
                {
                    const int pts = 40;
                    for (int i = 0; i <= pts; i++)
                    {
                        double a = i * (Math.PI * 2 / pts);
                        double wobble = Math.Sin(a * 5 + orbPhase * 3.4 + ring * 2.0) * 1.9 * voiceAmp;
                        var pt = new Point(cx + Math.Cos(a) * (baseR + wobble), cy + Math.Sin(a) * (baseR + wobble));
                        if (i == 0) gc.BeginFigure(pt, false, true);
                        else gc.LineTo(pt, true, true);
                    }
                }
                geo.Freeze();
                var pen = new Pen(new SolidColorBrush(Hsl(hue, 94, 72, speech * (0.48 - ring * 0.18))), 1.7 - ring * 0.5);
                dc.DrawGeometry(null, pen, geo);
            }
        }

        // 3. Smooth tapered comet orbit arc during Decoding / Work
        if (busy > 0.02)
        {
            double orbitR = R + 5.8;
            const int segs = 22;
            const double arcLen = 2.45;
            for (int i = 0; i < segs; i++)
            {
                double f0 = (double)i / segs;
                double f1 = (double)(i + 1) / segs;
                double a0 = spinAngle - f0 * arcLen;
                double a1 = spinAngle - f1 * arcLen;
                var p0 = new Point(cx + Math.Cos(a0) * orbitR, cy + Math.Sin(a0) * orbitR);
                var p1 = new Point(cx + Math.Cos(a1) * orbitR, cy + Math.Sin(a1) * orbitR);
                double alpha = busy * (1 - f0) * 0.94;
                var pen = new Pen(new SolidColorBrush(Hsl((hue + f0 * 52) % 360, 95, 75, alpha)), 3.2 * (1 - f0 * 0.68))
                {
                    StartLineCap = i == 0 ? PenLineCap.Round : PenLineCap.Flat,
                    EndLineCap = PenLineCap.Flat
                };
                dc.DrawLine(pen, p0, p1);
            }
        }

        // 4. Liquid glass sphere body
        var bodyBrush = new RadialGradientBrush
        {
            GradientOrigin = new(0.36, 0.30),
            Center = new(0.46, 0.42),
            RadiusX = 0.60,
            RadiusY = 0.62
        };
        bodyBrush.GradientStops.Add(new(Hsl(hue, 56, 25, 0.98), 0.10));
        bodyBrush.GradientStops.Add(new(Hsl((hue + 14) % 360, 52, 13, 0.99), 0.54));
        bodyBrush.GradientStops.Add(new(Hsl(hue, 72, 34, 0.98), 0.84));
        bodyBrush.GradientStops.Add(new(Hsl(hue, 95, 78, 0.96), 1.00));
        var rimPen = new Pen(new SolidColorBrush(Hsl(hue, 95, 84, 0.48 + glow * 0.35)), 1.35);
        dc.DrawEllipse(bodyBrush, rimPen, new(cx, cy), R, R);

        // 5. Inner glass dome specular reflection
        var glassBrush = new LinearGradientBrush(
            Color.FromArgb(92, 255, 255, 255),
            Color.FromArgb(0, 255, 255, 255),
            new Point(0.42, 0), new Point(0.5, 1));
        dc.DrawEllipse(glassBrush, null, new(cx, cy - R * 0.40), R * 0.68, R * 0.38);

        // Crisp curved highlight glint
        var glintGeo = new StreamGeometry();
        using (var gc = glintGeo.Open())
        {
            gc.BeginFigure(new(cx - R * 0.48, cy - R * 0.56), false, false);
            gc.QuadraticBezierTo(new(cx - R * 0.22, cy - R * 0.78), new(cx + R * 0.08, cy - R * 0.78), true, true);
        }
        glintGeo.Freeze();
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb(145, 232, 250, 255)), 1.8)
        { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, glintGeo);

        // 6. Continuous Bezier-morphed Living Eyes (Sleep arc <-> Awake glowing capsule)
        double blinkFactor = 1.0 - Math.Sin(blink * Math.PI) * 0.92;
        double openEff = Math.Max(0, open * blinkFactor);
        double eyeAlpha = Math.Max(0, 1.0 - pause * 0.95 - mute * 0.95 - starting * 0.95);

        if (eyeAlpha > 0.02)
        {
            double sep = 10.6;
            double eyeY = cy + 1.2 + lookY * 0.55;
            var eyeGlowColor = Hsl(hue, 100, 76, 0.42 * eyeAlpha);
            var eyeFill = new SolidColorBrush(Hsl(hue, 95, 96, eyeAlpha));

            for (int side = -1; side <= 1; side += 2)
            {
                double ex = cx + side * sep + lookX * 0.65;
                if (openEff < 0.22)
                {
                    double curve = (1.0 - openEff / 0.22) * 5.2;
                    var arcGeo = new StreamGeometry();
                    using (var gc = arcGeo.Open())
                    {
                        gc.BeginFigure(new(ex - 5.4, eyeY - 0.5), false, false);
                        gc.QuadraticBezierTo(new(ex, eyeY + curve), new(ex + 5.4, eyeY - 0.5), true, true);
                    }
                    arcGeo.Freeze();
                    var arcPen = new Pen(new SolidColorBrush(Hsl(hue, 90, 92, eyeAlpha * (0.72 + 0.28 * (1 - openEff)))), 2.4 + openEff * 3.5)
                    { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                    dc.DrawGeometry(null, arcPen, arcGeo);
                }
                else
                {
                    double eh = 2.6 + openEff * 13.5 + voiceAmp * 2.6;
                    double ew = 7.0 - openEff * 1.1 + voiceAmp * 0.7;
                    double rad = Math.Min(ew, eh) / 2.0;

                    // Soft bloom behind each eye
                    var bloom = new RadialGradientBrush(eyeGlowColor, Color.FromArgb(0, 0, 0, 0));
                    dc.DrawEllipse(bloom, null, new(ex, eyeY), ew * 1.45, eh * 0.95);

                    dc.DrawRoundedRectangle(eyeFill, null, new Rect(ex - ew / 2, eyeY - eh / 2, ew, eh), rad, rad);
                }
            }
        }

        // 7. Smooth crossfade for Starting (3 breathing dots)
        if (starting > 0.03)
        {
            for (int i = -1; i <= 1; i++)
            {
                double pulse = 0.55 + 0.45 * Math.Sin(t * 5.5 - i * 0.9);
                var dotBrush = new SolidColorBrush(Hsl(hue, 95, 88, starting * pulse));
                dc.DrawEllipse(dotBrush, null, new(cx + i * 9.5, cy + 1), 2.8, 2.8);
            }
        }

        // 8. Smooth crossfade for Held (warm amber pause bars)
        if (pause > 0.03)
        {
            var pauseBrush = new SolidColorBrush(Color.FromArgb((byte)(pause * 255), 255, 219, 132));
            dc.DrawRoundedRectangle(pauseBrush, null, new Rect(cx - 7.5, cy - 7, 4.4, 14), 2.2, 2.2);
            dc.DrawRoundedRectangle(pauseBrush, null, new Rect(cx + 3.1, cy - 7, 4.4, 14), 2.2, 2.2);
        }

        // 9. Smooth crossfade for Muted / Off / Failed
        if (mute > 0.03)
        {
            var mutePen = new Pen(new SolidColorBrush(Color.FromArgb((byte)(mute * 255), 255, 176, 150)), 2.4)
            { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            dc.DrawEllipse(null, mutePen, new(cx, cy), 8.2, 8.2);
            dc.DrawLine(mutePen, new(cx - 9, cy - 9), new(cx + 9, cy + 9));
        }
    }

    static (double Val, double Vel) Spring(double val, double vel, double tgt, double stiffness, double damping, double dt)
    {
        double force = (tgt - val) * stiffness;
        vel = (vel + force * dt) * Math.Exp(-damping * dt);
        return (val + vel * dt, vel);
    }

    static double Lerp(double a, double b, double t) => a + (b - a) * t;

    static double LerpHue(double a, double b, double t)
    {
        double d = ((b - a + 540.0) % 360.0) - 180.0;
        return (a + d * t + 360.0) % 360.0;
    }

    static Color Hsl(double h, double s, double l, double a)
    {
        h = ((h % 360) + 360) % 360;
        s = Math.Clamp(s / 100.0, 0, 1);
        l = Math.Clamp(l / 100.0, 0, 1);
        double c = (1 - Math.Abs(2 * l - 1)) * s;
        double x = c * (1 - Math.Abs((h / 60.0) % 2 - 1));
        double m = l - c / 2.0;
        (double r, double g, double b) = h switch
        {
            < 60 => (c, x, 0d),
            < 120 => (x, c, 0d),
            < 180 => (0d, c, x),
            < 240 => (0d, x, c),
            < 300 => (x, 0d, c),
            _ => (c, 0d, x)
        };
        return Color.FromArgb(
            (byte)Math.Clamp(Math.Round(a * 255), 0, 255),
            (byte)Math.Clamp(Math.Round((r + m) * 255), 0, 255),
            (byte)Math.Clamp(Math.Round((g + m) * 255), 0, 255),
            (byte)Math.Clamp(Math.Round((b + m) * 255), 0, 255));
    }
}
