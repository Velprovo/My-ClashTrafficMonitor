using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using ClashTrafficMonitor.Models;

namespace ClashTrafficMonitor.Controls;

public partial class TrafficChartControl : System.Windows.Controls.UserControl
{
    public static readonly DependencyProperty ItemsProperty =
        DependencyProperty.Register(
            nameof(Items),
            typeof(IReadOnlyList<TrendBucketPoint>),
            typeof(TrafficChartControl),
            new PropertyMetadata(null, OnItemsChanged));

    public IReadOnlyList<TrendBucketPoint>? Items
    {
        get => (IReadOnlyList<TrendBucketPoint>?)GetValue(ItemsProperty);
        set => SetValue(ItemsProperty, value);
    }

    private static readonly SolidColorBrush GridLineBrush = CreateFrozen("#EEF2F6");
    private static readonly SolidColorBrush LabelBrush = CreateFrozen("#64748B");
    private static readonly SolidColorBrush UploadBrush = CreateFrozen("#F97316");
    private static readonly SolidColorBrush DownloadBrush = CreateFrozen("#0EA5E9");
    private static readonly SolidColorBrush EmptyBarBrush = CreateFrozen("#F1F5F9");

    public TrafficChartControl()
    {
        InitializeComponent();
    }

    private static SolidColorBrush CreateFrozen(string hex)
    {
        var brush = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    private static void OnItemsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is TrafficChartControl ctrl)
            ctrl.Redraw();
    }

    private void OnCanvasSizeChanged(object sender, SizeChangedEventArgs e) => Redraw();

    private void Redraw()
    {
        ChartCanvas.Children.Clear();
        double w = ChartCanvas.ActualWidth;
        double h = ChartCanvas.ActualHeight;
        if (w < 60 || h < 60) return;

        var items = Items;
        if (items is null || items.Count == 0)
        {
            EmptyHint.Visibility = Visibility.Visible;
            return;
        }

        long maxTotal = items.Max(x => x.TotalBytes);
        EmptyHint.Visibility = maxTotal == 0 ? Visibility.Visible : Visibility.Collapsed;

        const double padLeft = 58;
        const double padRight = 14;
        const double padTop = 14;
        const double padBottom = 26;

        double plotW = Math.Max(10, w - padLeft - padRight);
        double plotH = Math.Max(10, h - padTop - padBottom);

        double niceMax = maxTotal <= 0 ? 1024 * 1024 : NiceCeiling(maxTotal);

        // Horizontal grid lines + Y axis labels (4 intervals)
        for (int i = 0; i <= 3; i++)
        {
            double frac = i / 3.0;
            double y = padTop + plotH - frac * plotH;

            var line = new Line
            {
                X1 = padLeft,
                X2 = padLeft + plotW,
                Y1 = y,
                Y2 = y,
                Stroke = GridLineBrush,
                StrokeThickness = 1
            };
            ChartCanvas.Children.Add(line);

            var lbl = new TextBlock
            {
                Text = Formatters.FormatBytes((long)(niceMax * frac)),
                FontSize = 10.5,
                Foreground = LabelBrush,
                Width = padLeft - 8,
                TextAlignment = TextAlignment.Right
            };
            Canvas.SetLeft(lbl, 0);
            Canvas.SetTop(lbl, y - 7);
            ChartCanvas.Children.Add(lbl);
        }

        int n = items.Count;
        double slotW = plotW / n;
        double barW = Math.Clamp(slotW * 0.56, 4, 28);
        int labelStep = n > 20 ? 3 : n > 12 ? 2 : 1;

        for (int i = 0; i < n; i++)
        {
            var pt = items[i];
            double centerX = padLeft + slotW * i + slotW / 2.0;
            double x = centerX - barW / 2.0;

            double dnH = maxTotal > 0 ? (pt.DownloadBytes / niceMax) * plotH : 0;
            double upH = maxTotal > 0 ? (pt.UploadBytes / niceMax) * plotH : 0;

            if (pt.TotalBytes == 0)
            {
                var bgBar = new System.Windows.Shapes.Rectangle
                {
                    Width = barW,
                    Height = 3,
                    RadiusX = 1.5,
                    RadiusY = 1.5,
                    Fill = EmptyBarBrush
                };
                Canvas.SetLeft(bgBar, x);
                Canvas.SetTop(bgBar, padTop + plotH - 3);
                ChartCanvas.Children.Add(bgBar);
            }
            else
            {
                // Transparent hit box for smooth tooltip hover
                var hit = new Border
                {
                    Width = Math.Max(barW + 4, slotW * 0.9),
                    Height = plotH,
                    Background = System.Windows.Media.Brushes.Transparent,
                    ToolTip = $"{pt.BucketKey}\n总计: {Formatters.FormatBytes(pt.TotalBytes)}\n↑ 上传: {Formatters.FormatBytes(pt.UploadBytes)}\n↓ 下载: {Formatters.FormatBytes(pt.DownloadBytes)}"
                };
                Canvas.SetLeft(hit, centerX - hit.Width / 2.0);
                Canvas.SetTop(hit, padTop);
                System.Windows.Controls.Panel.SetZIndex(hit, 5);
                ChartCanvas.Children.Add(hit);

                // Download bar (bottom)
                if (dnH > 0)
                {
                    double drawH = Math.Max(2, dnH);
                    var dnRect = new System.Windows.Shapes.Rectangle
                    {
                        Width = barW,
                        Height = drawH,
                        RadiusX = upH > 0 ? 1 : 3,
                        RadiusY = upH > 0 ? 1 : 3,
                        Fill = DownloadBrush
                    };
                    Canvas.SetLeft(dnRect, x);
                    Canvas.SetTop(dnRect, padTop + plotH - drawH);
                    ChartCanvas.Children.Add(dnRect);
                }

                // Upload bar (stacked on top of download)
                if (upH > 0)
                {
                    double drawDnH = dnH > 0 ? Math.Max(2, dnH) : 0;
                    double drawUpH = Math.Max(2, upH);
                    var upRect = new System.Windows.Shapes.Rectangle
                    {
                        Width = barW,
                        Height = drawUpH,
                        RadiusX = 3,
                        RadiusY = 3,
                        Fill = UploadBrush
                    };
                    Canvas.SetLeft(upRect, x);
                    Canvas.SetTop(upRect, Math.Max(padTop, padTop + plotH - drawDnH - drawUpH));
                    ChartCanvas.Children.Add(upRect);
                }
            }

            if (i % labelStep == 0 || i == n - 1)
            {
                var xLbl = new TextBlock
                {
                    Text = pt.Label,
                    FontSize = 10.5,
                    Foreground = LabelBrush
                };
                xLbl.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
                Canvas.SetLeft(xLbl, centerX - xLbl.DesiredSize.Width / 2.0);
                Canvas.SetTop(xLbl, padTop + plotH + 6);
                ChartCanvas.Children.Add(xLbl);
            }
        }
    }

    private static double NiceCeiling(double value)
    {
        if (value <= 0) return 1024;
        double exp = Math.Floor(Math.Log(value, 1024));
        double unit = Math.Pow(1024, Math.Max(0, exp));
        double scaled = value / unit;
        double nice = scaled <= 1 ? 1 : scaled <= 2 ? 2 : scaled <= 5 ? 5 : scaled <= 10 ? 10
            : scaled <= 25 ? 25 : scaled <= 50 ? 50 : scaled <= 100 ? 100
            : scaled <= 250 ? 250 : scaled <= 500 ? 500 : 1024;
        return nice * unit;
    }
}
