using System.Threading;

namespace FastSTRM.Ratings.Core;

public static class RatingsRuntimeState
{
    private static int _injectionActive;
    private static int _middlewareMounted;
    private static long _indexRequests;
    private static long _patched;
    private static string _lastIndex = "-";

    public static bool InjectionActive => Volatile.Read(ref _injectionActive) == 1;

    public static bool MiddlewareMounted => Volatile.Read(ref _middlewareMounted) == 1;

    public static long IndexRequests => Interlocked.Read(ref _indexRequests);

    public static long Patched => Interlocked.Read(ref _patched);

    public static string LastIndex => Volatile.Read(ref _lastIndex);

    internal static void MarkInjectionActive() => Interlocked.Exchange(ref _injectionActive, 1);

    internal static void MarkInjectionDisabled() => Interlocked.Exchange(ref _injectionActive, 0);

    internal static void MarkMiddlewareMounted() => Interlocked.Exchange(ref _middlewareMounted, 1);

    internal static void MarkIndexRequest(string description)
    {
        Interlocked.Increment(ref _indexRequests);
        Volatile.Write(ref _lastIndex, description);
    }

    internal static void MarkPatched() => Interlocked.Increment(ref _patched);
}
