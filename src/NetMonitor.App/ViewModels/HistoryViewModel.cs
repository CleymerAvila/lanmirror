using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetMonitor.App.Localization;
using NetMonitor.Core.Connectivity;
using NetMonitor.Core.Demo;
using NetMonitor.Core.Storage;

namespace NetMonitor.App.ViewModels;

/// <summary>One observed-activity row with formatted sizes.</summary>
public sealed record ActivityRow(string Ip, long Packets, long Bytes)
{
    public string BytesLabel => ByteFormatter.Bytes(Bytes);
}

/// <summary>
/// Backs the History page: known devices, online/offline events, observed
/// traffic activity and speed tests from the SQLite store, plus CSV export.
/// </summary>
public sealed partial class HistoryViewModel : ObservableObject
{
    public ObservableCollection<DeviceRecord> Devices { get; } = new();
    public ObservableCollection<EventRecord> Events { get; } = new();
    public ObservableCollection<ActivityRow> Activity { get; } = new();
    public ObservableCollection<SpeedTestRecord> SpeedTests { get; } = new();

    [ObservableProperty] public partial int RangeIndex { get; set; }

    [ObservableProperty] public partial string StatusText { get; set; } = string.Empty;

    [ObservableProperty] public partial string TrafficSummaryLabel { get; set; } = string.Empty;

    // Demo mode runs on an in-memory database: label it honestly instead of
    // showing the ":memory:" connection string.
    [ObservableProperty] public partial string DatabasePathLabel { get; set; }
        = DemoMode.Enabled ? L.Get("DbDemoPath") : App.Store.Path;

    partial void OnRangeIndexChanged(int value) => Refresh();

    private double SinceEpoch() => RangeIndex switch
    {
        0 => DateTimeOffset.UtcNow.AddHours(-24).ToUnixTimeSeconds(),
        1 => DateTimeOffset.UtcNow.AddDays(-7).ToUnixTimeSeconds(),
        2 => DateTimeOffset.UtcNow.AddDays(-30).ToUnixTimeSeconds(),
        _ => 0,
    };

    [RelayCommand]
    public void Refresh()
    {
        try
        {
            var since = SinceEpoch();
            var store = App.Store;

            Devices.Clear();
            foreach (var device in store.GetDevices(since)) Devices.Add(device);

            Events.Clear();
            foreach (var evt in store.GetEvents(since, limit: 200)) Events.Add(evt);

            Activity.Clear();
            foreach (var total in store.GetActivityTotals(since))
            {
                Activity.Add(new ActivityRow(total.Ip, total.Packets, total.Bytes));
            }

            SpeedTests.Clear();
            foreach (var test in store.GetSpeedTests(since, limit: 20)) SpeedTests.Add(test);

            var traffic = store.GetTraffic(since);
            var sent = traffic.Sum(t => t.BytesSent);
            var received = traffic.Sum(t => t.BytesReceived);
            TrafficSummaryLabel = L.Format(
                "HisTrafficFmt",
                traffic.Count,
                ByteFormatter.Bytes(sent),
                ByteFormatter.Bytes(received));

            StatusText = L.Format("HisLoadedFmt", Devices.Count, Events.Count);
        }
        catch (Exception ex)
        {
            StatusText = L.Format("HisReadFailedFmt", ex.Message);
        }
    }

    /// <summary>Exports every table to CSV in the chosen folder. Returns files written.</summary>
    public int ExportTo(string folderPath)
    {
        var written = App.Store.ExportCsv(folderPath, SinceEpoch());
        StatusText = written.Count == 0
            ? L.Get("HisNothing")
            : L.Format("HisWroteFmt", written.Count, string.Join(", ", written.Select(Path.GetFileName)));
        return written.Count;
    }
}
