using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace OptiCore.App.Controls;

public partial class SparklineControl : UserControl
{
    public static readonly DependencyProperty StrokeBrushProperty = DependencyProperty.Register(
        nameof(StrokeBrush),
        typeof(Brush),
        typeof(SparklineControl),
        new PropertyMetadata(Brushes.DeepSkyBlue, OnAppearanceChanged));

    public Brush StrokeBrush
    {
        get => (Brush)GetValue(StrokeBrushProperty);
        set => SetValue(StrokeBrushProperty, value);
    }

    public int MaxPoints { get; set; } = 60;
    public double MinValue { get; set; }
    public double MaxValue { get; set; } = 100;
    public bool AutoScaleMax { get; set; }

    private readonly Queue<double> _samples = new();

    public SparklineControl()
    {
        InitializeComponent();
        UpdateBrushes();
    }

    private static void OnAppearanceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is SparklineControl ctrl)
            ctrl.UpdateBrushes();
    }

    private void UpdateBrushes()
    {
        LinePolyline.Stroke = StrokeBrush;
        AreaPolygon.Fill = StrokeBrush;
    }

    public void AddSample(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
            return;

        while (_samples.Count >= Math.Max(2, MaxPoints))
            _samples.Dequeue();

        _samples.Enqueue(value);
        Render();
    }

    private void PlotCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => Render();

    private void Render()
    {
        double width = PlotCanvas.ActualWidth;
        double height = PlotCanvas.ActualHeight;
        if (width <= 2 || height <= 2 || _samples.Count == 0)
        {
            LinePolyline.Points = new PointCollection();
            AreaPolygon.Points = new PointCollection();
            return;
        }

        var values = _samples.ToArray();
        double min = MinValue;
        double max = AutoScaleMax
            ? Math.Max(min + 10.0, values.Max() * 1.15)
            : Math.Max(min + 1.0, MaxValue);

        var linePts = new PointCollection(values.Length);
        var areaPts = new PointCollection(values.Length + 2);

        double padY = 2.0;
        double usableH = Math.Max(4.0, height - padY * 2);

        if (values.Length == 1)
        {
            double norm = Math.Clamp((values[0] - min) / (max - min), 0.0, 1.0);
            double y = padY + usableH * (1.0 - norm);
            linePts.Add(new Point(0, y));
            linePts.Add(new Point(width, y));
            areaPts.Add(new Point(0, height));
            areaPts.Add(new Point(0, y));
            areaPts.Add(new Point(width, y));
            areaPts.Add(new Point(width, height));
        }
        else
        {
            double stepX = width / Math.Max(1, MaxPoints - 1);
            double startX = Math.Max(0, width - stepX * (values.Length - 1));

            areaPts.Add(new Point(startX, height));
            for (int i = 0; i < values.Length; i++)
            {
                double x = startX + i * stepX;
                double norm = Math.Clamp((values[i] - min) / (max - min), 0.0, 1.0);
                double y = padY + usableH * (1.0 - norm);
                var pt = new Point(x, y);
                linePts.Add(pt);
                areaPts.Add(pt);
            }
            areaPts.Add(new Point(width, height));
        }

        LinePolyline.Points = linePts;
        AreaPolygon.Points = areaPts;
    }
}
