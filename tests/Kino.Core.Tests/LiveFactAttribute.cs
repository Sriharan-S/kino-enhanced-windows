namespace Kino.Core.Tests;

/// <summary>
/// A test against a real theatre: it runs when KINO_LIVE_THEATRE names one, and is reported as skipped (not passed)
/// otherwise, so a run without a theatre can't look like a pass. CI sets it (the "live" job, a local theatre).
/// </summary>
public sealed class LiveFactAttribute : FactAttribute
{
    public LiveFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("KINO_LIVE_THEATRE")))
            Skip = "Set KINO_LIVE_THEATRE to a theatre's URL (e.g. http://127.0.0.1:8787) to run the live tests.";
    }
}
