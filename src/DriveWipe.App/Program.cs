namespace DriveWipe.App;

static class Program
{
    /// <summary>
    ///   DriveWipe.exe                         normal use
    ///   DriveWipe.exe --demo                  sample drives, wiping disabled
    ///   DriveWipe.exe --screenshots &lt;dir&gt;     render the README screenshots off-screen and exit
    /// </summary>
    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();

        int shots = Array.IndexOf(args, "--screenshots");
        if (shots >= 0)
        {
            var dir = shots + 1 < args.Length ? args[shots + 1] : "docs/screenshots";
            Screenshots.Run(Path.GetFullPath(dir));
            return;
        }

        Application.Run(new MainForm(demo: args.Contains("--demo")));
    }
}
