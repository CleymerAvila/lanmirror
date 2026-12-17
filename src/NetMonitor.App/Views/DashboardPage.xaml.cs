using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using NetMonitor.App.Localization;
using NetMonitor.App.ViewModels;
using NetMonitor.Core.Connectivity;
using Windows.Foundation;

namespace NetMonitor.App.Views;

/// <summary>Live connection dashboard: adapter, public IP, latency and a throughput chart.</summary>
public sealed partial class DashboardPage : Page
{
    private readonly DashboardViewModel _viewModel;

    public DashboardPage()
    {
        InitializeComponent();

        _viewModel = new DashboardViewModel(DispatcherQueue);
        DataContext = _viewModel;

        _viewModel.SnapshotUpdated += RedrawChart;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _viewModel.Start();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        // Navigating away must not leak the sampling loop.
        _viewModel.SnapshotUpdated -= RedrawChart;
        Loaded -= OnLoaded;
        Unloaded -= OnUnloaded;
        _ = _viewModel.StopAsync();
    }

    private void RateCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        RedrawChart();
    }

    /// <summary>Draws the smoothed up/down rate history as two polylines.</summary>
    private void RedrawChart()
    {
        var history = _viewModel.RateHistory;
        if (history.Count < 2)
        {
            return;
        }

        var width = RateCanvas.ActualWidth;
        var height = RateCanvas.ActualHeight;
        if (width <= 1 || height <= 1)
        {
            return;
        }

        var peak = 1024d;
        foreach (var sample in history)
        {
            peak = Math.Max(peak, Math.Max(sample.DownBps, sample.UpBps));
        }

        // Headroom so the tallest sample does not touch the top edge.
        var scale = peak * 1.15;
        const double pad = 3;
        var drawableHeight = Math.Max(1, height - (2 * pad));

        var down = new PointCollection();
        var up = new PointCollection();

        for (var i = 0; i < history.Count; i++)
        {
            var x = (i * width) / (history.Count - 1);
            var sample = history[i];

            down.Add(new Point(x, height - pad - ((sample.DownBps / scale) * drawableHeight)));
            up.Add(new Point(x, height - pad - ((sample.UpBps / scale) * drawableHeight)));
        }

        DownLine.Points = down;
        UpLine.Points = up;
        PeakLabel.Text = L.Format("DashPeakWindowFmt", history.Count, ByteFormatter.Rate(peak));
    }
}
