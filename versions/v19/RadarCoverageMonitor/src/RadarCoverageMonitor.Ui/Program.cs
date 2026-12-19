using RadarCoverageMonitor.Runtime;

namespace RadarCoverageMonitor.Ui;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();

        NatsEndpoint endpoint;
        try
        {
            endpoint = NatsEndpoint.FromEnvironment();
        }
        catch (InvalidOperationException exception)
        {
            MessageBox.Show(exception.Message, "雷達覆蓋監控", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        var runtime = new MonitorRuntime(
            RuntimeConfig.SettingsFromEnvironment(),
            new Core.JsonlExperimentLog(RuntimeConfig.LogDirectory()));
        var form = new MainForm(runtime, endpoint);

        // For checking the window without a person: --snapshot <png path> <interval seconds> <count>
        // opens the window off screen, saves <count> pictures of it (path-1.png, path-2.png, ...) and exits.
        string[] args = Environment.GetCommandLineArgs();
        int flag = Array.IndexOf(args, "--snapshot");
        if (flag >= 0 && args.Length > flag + 3
            && double.TryParse(args[flag + 2], out double seconds) && int.TryParse(args[flag + 3], out int count))
        {
            string path = args[flag + 1];
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new System.Drawing.Point(-32000, -32000);
            form.ShowInTaskbar = false;
            int taken = 0;
            var timer = new System.Windows.Forms.Timer { Interval = (int)(seconds * 1000) };
            timer.Tick += (_, _) =>
            {
                form.SaveSnapshot(Path.ChangeExtension(path, null) + $"-{++taken}.png");
                if (taken >= count)
                {
                    timer.Stop();
                    form.Close();
                }
            };
            form.Shown += (_, _) =>
            {
                form.WindowState = FormWindowState.Normal;
                form.ClientSize = new System.Drawing.Size(1800, 1100);
                timer.Start();

                // Optional, for checking the buttons: --demo-goal <text> and --demo-add <id> <x> (after 20 s).
                int goalFlag = Array.IndexOf(args, "--demo-goal");
                int addFlag = Array.IndexOf(args, "--demo-add");
                string? demoGoal = goalFlag >= 0 && args.Length > goalFlag + 1 ? args[goalFlag + 1] : null;
                string? demoId = addFlag >= 0 && args.Length > addFlag + 2 ? args[addFlag + 1] : null;
                int demoX = demoId is not null && int.TryParse(args[addFlag + 2], out int x) ? x : 0;
                if (demoGoal is not null || demoId is not null)
                {
                    var demo = new System.Windows.Forms.Timer { Interval = 20000 };
                    demo.Tick += (_, _) =>
                    {
                        demo.Stop();
                        form.RunDemo(demoGoal, demoId, demoX);
                    };
                    demo.Start();
                }
            };
        }

        Application.Run(form);
    }
}
