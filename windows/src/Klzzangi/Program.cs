namespace Klzzangi;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        // Only one 클짱이 at a time (two would fight over the board and the mic).
        using var single = new Mutex(true, "Local\\Klzzangi.SingleInstance", out bool first);
        if (!first)
        {
            MessageBox.Show("클짱이가 이미 켜져 있어요. 화면 오른쪽 아래 알림 영역의 아이콘을 눌러 보세요.", "클짱이");
            return;
        }
        Log.Write($"[app] start {Application.ProductVersion} on {Environment.OSVersion}, {Environment.ProcessorCount} cores");
        Application.ThreadException += (_, e) => Log.Write("[crash] " + e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write("[crash] " + e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) => { Log.Write("[task] " + e.Exception); e.SetObserved(); };
        ApplicationConfiguration.Initialize();
        Application.Run(new TrayApp());
    }
}
