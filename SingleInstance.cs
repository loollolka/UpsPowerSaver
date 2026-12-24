namespace UpsMode;

/// <summary>A second start does not open a second window, it brings the first one to the front.</summary>
internal static class SingleInstance
{
    public const string MutexName = @"Local\UpsMode.SingleInstance";
    private const string EventName = @"Local\UpsMode.Activate";

    public static void SignalFirst()
    {
        try
        {
            using var ev = EventWaitHandle.OpenExisting(EventName);
            ev.Set();
        }
        catch { }
    }

    public static void Listen(Action onSignal)
    {
        var ev = new EventWaitHandle(false, EventResetMode.AutoReset, EventName);
        var thread = new Thread(() =>
        {
            while (true)
            {
                ev.WaitOne();
                onSignal();
            }
        })
        { IsBackground = true, Name = "single-instance" };
        thread.Start();
    }
}
