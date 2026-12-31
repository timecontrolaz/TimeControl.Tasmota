using System.Windows;
using System.Windows.Controls;
using TimeControl.Tasmota;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var status = new TextBlock { Text = "Relay 1 · Unknown", Margin = new Thickness(24), FontSize = 20 };
        var window = new Window { Content = status, Title = "Tasmota monitor", Width = 480, Height = 130 };
        using var stop = new CancellationTokenSource();
        window.Closed += (_, _) => stop.Cancel();
        window.Loaded += async (_, _) =>
        {
            try
            {
                if (args.Length is < 1 or > 2 || !Uri.TryCreate(args[0], UriKind.Absolute, out var uri))
                    throw new ArgumentException();
                await using var device = new TasmotaClient(uri, args.ElementAtOrDefault(1),
                    new TasmotaOptions { Password = Environment.GetEnvironmentVariable("TASMOTA_PASSWORD") });
                await foreach (var sample in device.WatchAsync(1, TimeSpan.FromSeconds(5), stop.Token))
                    status.Text = $"Relay 1 · {sample.State} {sample.Reason}";
            }
            catch (ArgumentException)
            {
                status.Text = "Check origin, MAC and credential format.";
                if (!stop.IsCancellationRequested) window.Closed += (_, _) => app.Shutdown();
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            finally
            {
                if (stop.IsCancellationRequested) app.Shutdown();
            }
        };
        app.Run(window);
    }
}
