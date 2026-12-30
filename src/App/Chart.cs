using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;
using HardwareMonitor.Core;

namespace HardwareMonitor.App;

sealed class CursorChangedEventArgs(RoutedEvent routedEvent, TimeSpan? age) : RoutedEventArgs(routedEvent)
{
    public TimeSpan? Age { get; } = age;
}

/// <summary>
/// One line over time. Pointing at it only reports the moment: the window then gives every chart
/// the same cursor, which keeps them on one time axis.
/// </summary>
sealed class Chart : FrameworkElement
{
    const double Left = 34, Right = 6, Top = 6, Bottom = 6, TimeRow = 16;

    public static readonly RoutedEvent CursorChangedEvent = EventManager.RegisterRoutedEvent(
        "CursorChanged", RoutingStrategy.Bubble, typeof(EventHandler<CursorChangedEventArgs>), typeof(Chart));

    public static readonly DependencyProperty DataProperty = Render<ChartData?>(nameof(Data));
    public static readonly DependencyProperty ShowTimesProperty = Render<bool>(nameof(ShowTimes));
    public static readonly DependencyProperty TraceProperty = Render<Brush?>(nameof(Trace));
    public static readonly DependencyProperty WashProperty = Render<Brush?>(nameof(Wash));
    public static readonly DependencyProperty GridProperty = Render<Brush?>(nameof(Grid));
    public static readonly DependencyProperty InkProperty = Render<Brush?>(nameof(Ink));
    public static readonly DependencyProperty LabelProperty = Render<Brush?>(nameof(Label));
    public static readonly DependencyProperty SurfaceProperty = Render<Brush?>(nameof(Surface));

    static DependencyProperty Render<T>(string name) => DependencyProperty.Register(
        name, typeof(T), typeof(Chart), new FrameworkPropertyMetadata(default(T), FrameworkPropertyMetadataOptions.AffectsRender));

    public Chart()
    {
        Focusable = true;
        SetResourceReference(TraceProperty, "Trace");
        SetResourceReference(WashProperty, "TraceWash");
        SetResourceReference(GridProperty, "Line");
        SetResourceReference(InkProperty, "Ink");
        SetResourceReference(LabelProperty, "Ink2");
        SetResourceReference(SurfaceProperty, "Surface");
        SetResourceReference(FocusVisualStyleProperty, "FocusRing");
    }

    public ChartData? Data { get => (ChartData?)GetValue(DataProperty); set => SetValue(DataProperty, value); }
    /// <summary>Whether to write the ends of the time axis below the plot.</summary>
    public bool ShowTimes { get => (bool)GetValue(ShowTimesProperty); set => SetValue(ShowTimesProperty, value); }
    public Brush? Trace { get => (Brush?)GetValue(TraceProperty); set => SetValue(TraceProperty, value); }
    public Brush? Wash { get => (Brush?)GetValue(WashProperty); set => SetValue(WashProperty, value); }
    public Brush? Grid { get => (Brush?)GetValue(GridProperty); set => SetValue(GridProperty, value); }
    public Brush? Ink { get => (Brush?)GetValue(InkProperty); set => SetValue(InkProperty, value); }
    public Brush? Label { get => (Brush?)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public Brush? Surface { get => (Brush?)GetValue(SurfaceProperty); set => SetValue(SurfaceProperty, value); }

    double PlotWidth => Math.Max(1, ActualWidth - Left - Right);

    protected override void OnRender(DrawingContext dc)
    {
        // A transparent background makes the whole area react to the pointer.
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (Data is not { } data || ActualWidth < Left + Right + 10) return;

        double bottom = ActualHeight - Bottom - (ShowTimes ? TimeRow : 0);
        double Y(float value) => bottom - Math.Clamp(value / data.Max, 0, 1) * (bottom - Top);

        var gridPen = Frozen(new Pen(Grid, 1));
        foreach (float tick in data.Ticks)
        {
            double y = Math.Round(Y(tick)) + 0.5;
            dc.DrawLine(gridPen, new Point(Left, y), new Point(ActualWidth, y));
            FormattedText text = Text(Format.Whole(tick), 11, Label);
            dc.DrawText(text, new Point(Left - 6 - text.Width, y - text.Height / 2));
        }
        if (ShowTimes)
        {
            dc.DrawText(Text(Format.Ago(data.Range), 11, Label), new Point(Left, bottom + 5));
            FormattedText now = Text("Now", 11, Label);
            dc.DrawText(now, new Point(ActualWidth - Right - now.Width, bottom + 5));
        }
        if (data.Note is { } note)
        {
            FormattedText text = Text(note, 13, Label);
            text.MaxTextWidth = PlotWidth;
            text.TextAlignment = TextAlignment.Center;
            // A strip in the window colour keeps the grid from running through the words.
            double y = (Top + bottom - text.Height) / 2, x = Left + (PlotWidth - text.Width) / 2;
            dc.DrawRectangle(Surface, null, new Rect(x - 8, y - 2, text.Width + 16, text.Height + 4));
            dc.DrawText(text, new Point(Left, y));
            return;
        }

        if (data.Limit is { } limit && limit <= data.Max)
        {
            double y = Math.Round(Y(limit)) + 0.5;
            dc.DrawLine(Frozen(new Pen(Label, 1.5) { DashStyle = new DashStyle([4, 2.7], 0) }), new Point(Left, y), new Point(ActualWidth, y));
        }

        var line = new StreamGeometry();
        var area = new StreamGeometry();
        using (StreamGeometryContext l = line.Open())
        using (StreamGeometryContext a = area.Open())
        {
            foreach (List<(double X, float Value)> run in TimeSeries.Runs(data.Points, data.To, data.Range, PlotWidth))
            {
                Point[] points = [.. run.Select(p => new Point(Left + p.X, Y(p.Value)))];
                l.BeginFigure(points[0], isFilled: false, isClosed: false);
                // A lone reading becomes a dot, because the line has round ends.
                l.PolyLineTo(points.Length > 1 ? points[1..] : points, isStroked: true, isSmoothJoin: true);
                a.BeginFigure(new Point(points[0].X, bottom), isFilled: true, isClosed: true);
                a.PolyLineTo(points, isStroked: false, isSmoothJoin: false);
                a.LineTo(new Point(points[^1].X, bottom), isStroked: false, isSmoothJoin: false);
            }
        }
        line.Freeze();
        area.Freeze();
        dc.DrawGeometry(Wash, null, area);
        dc.DrawGeometry(null, Frozen(new Pen(Trace, 2)
        {
            LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round
        }), line);

        if (data.CursorAge is { } age)
        {
            double x = Math.Round(Left + PlotWidth * (1 - age / data.Range)) + 0.5;
            dc.DrawLine(Frozen(new Pen(Label, 1)), new Point(x, Top), new Point(x, bottom));
        }
        if (data.Marked is { } marked)
        {
            double x = Left + PlotWidth * Math.Clamp(1 - (data.To - marked.Time) / data.Range, 0, 1);
            dc.DrawEllipse(Trace, Frozen(new Pen(Surface, 2)), new Point(x, Y(marked.Value)), 5, 5);
        }
        if (data.CursorAge is { } pointed && (IsMouseOver || IsKeyboardFocused)) DrawTime(dc, data, pointed);
    }

    /// <summary>Says which moment is pointed at, on the side of the cursor that has room.</summary>
    void DrawTime(DrawingContext dc, ChartData data, TimeSpan age)
    {
        FormattedText text = Text(Format.Ago(age), 12, Ink);
        double x = Left + PlotWidth * (1 - age / data.Range), width = text.Width + 14;
        double left = x + 9 + width <= ActualWidth ? x + 9 : x - 9 - width;
        dc.DrawRoundedRectangle(Surface, Frozen(new Pen(Grid, 1)), new Rect(left, 0.5, width, text.Height + 6), 4, 4);
        dc.DrawText(text, new Point(left + 7, 3.5));
    }

    FormattedText Text(string text, double size, Brush? brush) => new(
        text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
        new Typeface((FontFamily)GetValue(System.Windows.Documents.TextElement.FontFamilyProperty), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
        size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    static Pen Frozen(Pen pen)
    {
        if (pen.CanFreeze) pen.Freeze();
        return pen;
    }

    void MoveCursor(TimeSpan? age) => RaiseEvent(new CursorChangedEventArgs(CursorChangedEvent, age));

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (Data is { } data) MoveCursor(data.Range * (1 - Math.Clamp((e.GetPosition(this).X - Left) / PlotWidth, 0, 1)));
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        MoveCursor(null);
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        MoveCursor(null);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (Data is not { } data) return;
        TimeSpan step = data.Range / 60, age = data.CursorAge ?? TimeSpan.Zero;
        switch (e.Key)
        {
            case Key.Left: MoveCursor(age + step < data.Range ? age + step : data.Range); break;
            case Key.Right: MoveCursor(age > step ? age - step : TimeSpan.Zero); break;
            case Key.Escape: MoveCursor(null); break;
            default: return;
        }
        e.Handled = true;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    sealed class Peer(Chart owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Image;
        protected override string GetClassNameCore() => nameof(Chart);
    }
}
