using System.Windows.Threading;

namespace MicAnalyzer.Helpers;

/// <summary>
/// Coalesces rapid successive calls into a single dispatcher invocation.
/// Each call resets the timer; the action fires only after the delay with no further calls.
/// Uses <see cref="DispatcherPriority.Background"/> so queued renders do not
/// starve input/layout processing.
/// </summary>
internal sealed class DispatcherDebounce
{
    private readonly DispatcherTimer _timer;

    public DispatcherDebounce(TimeSpan delay, Action action)
    {
        _timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = delay
        };
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            action();
        };
    }

    /// <summary>Request execution. Resets the delay if already pending.</summary>
    public void Request()
    {
        _timer.Stop();
        _timer.Start();
    }
}
