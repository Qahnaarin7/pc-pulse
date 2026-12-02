using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace PcPulse.Desktop;

// Draggable 10-point fan curve. Enforces the same rules the agent validates:
// rising temperatures, non-decreasing duty, >=70% from 85 °C, last point fixed at 100 °C / 100%.
internal sealed class FanCurveEditor : Canvas
{
    private const double MinTemp = 25, MaxTemp = 100;
    private readonly Polyline line = new() { StrokeThickness = 2.5, StrokeLineJoin = PenLineJoin.Round };
    private readonly Ellipse[] handles;
    private readonly TextBlock readout = new() { FontSize = 12 };
    private OemFanPoint[] points;
    private int dragging = -1;

    public event Action? Changed;

    internal FanCurveEditor(OemFanPoint[] initial)
    {
        points = initial.Select(p => p).ToArray();
        Height = 220;
        MinWidth = 320;
        ClipToBounds = true;
        SetResourceReference(BackgroundProperty, "Field");
        line.SetResourceReference(Shape.StrokeProperty, "Accent");
        Children.Add(line);
        handles = new Ellipse[points.Length];
        for (var i = 0; i < points.Length; i++)
        {
            var handle = new Ellipse { Width = 14, Height = 14, Cursor = i == points.Length - 1 ? Cursors.No : Cursors.SizeAll };
            handle.SetResourceReference(Shape.FillProperty, "Accent");
            handle.SetResourceReference(Shape.StrokeProperty, "Panel");
            handle.StrokeThickness = 2;
            var index = i;
            handle.MouseLeftButtonDown += (_, e) => { if (index < points.Length - 1) { dragging = index; handle.CaptureMouse(); e.Handled = true; } };
            handle.MouseLeftButtonUp += (_, _) => { dragging = -1; handle.ReleaseMouseCapture(); Changed?.Invoke(); };
            handle.MouseMove += (_, e) => { if (dragging == index) Drag(index, e.GetPosition(this)); };
            handles[i] = handle;
            Children.Add(handle);
        }
        readout.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        Children.Add(readout);
        SizeChanged += (_, _) => Layout();
        Loaded += (_, _) => Layout();
        System.Windows.Automation.AutomationProperties.SetName(this, "Редактор кривої вентилятора");
    }

    internal OemFanPoint[] Points => points.ToArray();

    internal void SetPoints(OemFanPoint[] value)
    {
        points = value.ToArray();
        Layout();
    }

    private double X(double temp) => 12 + (temp - MinTemp) / (MaxTemp - MinTemp) * Math.Max(1, ActualWidth - 24);
    private double Y(double duty) => 12 + (100 - duty) / 100 * Math.Max(1, ActualHeight - 30);

    private void Drag(int index, Point at)
    {
        var width = Math.Max(1, ActualWidth - 24);
        var height = Math.Max(1, ActualHeight - 30);
        var temp = (int)Math.Round(MinTemp + (at.X - 12) / width * (MaxTemp - MinTemp));
        var duty = (int)Math.Round(100 - (at.Y - 12) / height * 100);
        var low = index == 0 ? (int)MinTemp : points[index - 1].Temperature + 1;
        var high = points[index + 1].Temperature - 1;
        temp = Math.Clamp(temp, low, Math.Max(low, high));
        var minDuty = index == 0 ? 0 : points[index - 1].Duty;
        var maxDuty = points[index + 1].Duty;
        if (temp >= 85)
            minDuty = Math.Max(minDuty, 70);
        duty = Math.Clamp(duty, minDuty, Math.Max(minDuty, maxDuty));
        points[index] = new OemFanPoint(temp, duty);
        Layout();
        readout.Text = $"{temp} °C → {duty}%";
    }

    private void Layout()
    {
        if (ActualWidth <= 0)
            return;
        line.Points = new PointCollection(points.Select(p => new Point(X(p.Temperature), Y(p.Duty))));
        for (var i = 0; i < points.Length; i++)
        {
            SetLeft(handles[i], X(points[i].Temperature) - 7);
            SetTop(handles[i], Y(points[i].Duty) - 7);
            handles[i].ToolTip = $"{points[i].Temperature} °C → {points[i].Duty}%";
        }
        SetLeft(readout, 12);
        SetTop(readout, ActualHeight - 18);
        if (dragging < 0)
            readout.Text = "Перетягуйте точки. Від 85 °C мінімум 70%, остання точка — 100 °C / 100%.";
    }
}
