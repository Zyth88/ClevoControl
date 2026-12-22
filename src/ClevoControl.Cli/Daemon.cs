using ClevoControl.Core;
using ClevoControl.Core.Hardware;
using ClevoControl.Core.Settings;

/// <summary>Runs hardware control in the background from the saved settings.</summary>
internal static class Daemon
{
    public static int Run(IClevoHardware hw)
    {
        Log.Info($"Daemon start: {hw.Description}");
        Console.WriteLine($"clevoctl daemon – {hw.Description}");
        Console.WriteLine($"Settings: {Path.Combine(SettingsStore.DefaultDirectory, "settings.json")}");
        if (!hw.IsReal) Console.Error.WriteLine("warning: no Clevo driver – running on simulated hardware");

        using var stop = new ManualResetEventSlim();
        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; stop.Set(); };
        Console.CancelKeyPress += cancel;
        try
        {
            using var cc = Start(hw);
            stop.Wait();
            Console.WriteLine("Stopping – fans go back to automatic if a custom curve was active.");
            Log.Info("Daemon stopped");
            return 0;
        }
        finally
        {
            Console.CancelKeyPress -= cancel;
        }
    }

    private static ControlCenter Start(IClevoHardware hw)
    {
        var cc = new ControlCenter(hw, new SettingsStore());
        return cc;
    }
}
