using Avalonia;

namespace Paperline;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        args = PortableExecutable.WaitForPreviousProcess(args);
        _ = GitHubUpdater.RunningExecutable;
        BuildApplication().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildApplication() =>
        AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();
}
