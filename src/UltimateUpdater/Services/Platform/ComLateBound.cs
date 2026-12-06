using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

namespace UltimateUpdater.Services.Platform;

internal static class ComLateBound
{
    internal static object? CreateComObject(string progId)
    {
        var type = Type.GetTypeFromProgID(progId);
        return type is null ? null : Activator.CreateInstance(type);
    }

    // InvokeMember reports an exception thrown by the COM callee wrapped in a TargetInvocationException.
    // Every catch (COMException) below is written for the COM error itself, so the wrapper is removed here,
    // once, and any other wrapped exception keeps propagating unchanged.
    internal static object? Invoke(object target, string method, params object?[] args) =>
        Unwrapped(() => target.GetType().InvokeMember(method, BindingFlags.InvokeMethod, null, target, args));

    internal static object? GetProperty(object? target, string property) =>
        target is null ? null : Unwrapped(() => target.GetType().InvokeMember(property, BindingFlags.GetProperty, null, target, null));

    internal static void SetProperty(object target, string property, object value) =>
        Unwrapped(() => target.GetType().InvokeMember(property, BindingFlags.SetProperty, null, target, [value]));

    /// <summary>WUApiLib collections expose an indexer named "Item".</summary>
    internal static object? InvokeGetItem(object? collection, int index) =>
        collection is null ? null : Unwrapped(() => collection.GetType().InvokeMember("Item", BindingFlags.GetProperty, null, collection, [index]));

    private static object? Unwrapped(Func<object?> lateBoundCall)
    {
        try
        {
            return lateBoundCall();
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            var inner = AsComError(ex.InnerException);
            if (ReferenceEquals(inner, ex.InnerException))
                ExceptionDispatchInfo.Capture(inner).Throw();

            throw inner;
        }
    }

    /// <summary>E_POINTER, which the runtime hands to the caller as a <see cref="NullReferenceException"/>.</summary>
    internal const int PointerError = unchecked((int)0x80004003);

    /// <summary>
    /// The error of a late-bound call that a callee reported: unwrapped from its <see cref="TargetInvocationException"/>
    /// and, for the runtime's <see cref="NullReferenceException"/> for E_POINTER, turned back into the
    /// <see cref="COMException"/> it was, so every catch written for a COM error sees it and the error text
    /// carries the code the explainer looks up. Anything else comes back unchanged.
    /// </summary>
    internal static Exception AsComError(Exception error)
    {
        var inner = error is TargetInvocationException { InnerException: { } wrapped } ? wrapped : error;
        if (inner is not NullReferenceException)
            return inner;

        var text = inner.Message.Contains("0x80004003", StringComparison.OrdinalIgnoreCase)
            ? inner.Message
            : $"{inner.Message} (0x80004003 (E_POINTER))";
        return new COMException(text, PointerError);
    }

}

/// <summary>
/// Holds every COM object one call created and releases them in reverse order of creation. WUApiLib
/// hands back a fresh RCW for each searcher, result, collection, update and identity; releasing only
/// the session would leak the rest for as long as the app runs. Non-COM values may be tracked too; <see cref="Release"/> ignores them.
/// </summary>
internal sealed class ComScope : IDisposable
{
    private static void Release(object? comObject)
    {
        if (comObject is not null && Marshal.IsComObject(comObject))
            Marshal.FinalReleaseComObject(comObject);
    }

    private readonly List<object> _tracked = [];

    // WUA can hand back the SAME RCW (one shared wrapper per COM identity) for more than one call;
    // GetCategoryIds sees this across categories shared between updates. Tracking by reference
    // identity, never Equals, keeps a duplicate reference from being released twice: the second
    // Marshal.FinalReleaseComObject on an already-released RCW throws InvalidComObjectException, which
    // would fail the whole scan rather than just one item.
    private readonly HashSet<object> _seen = new(ReferenceEqualityComparer.Instance);

    public object? Track(object? comObject)
    {
        if (comObject is not null && _seen.Add(comObject))
            _tracked.Add(comObject);

        return comObject;
    }

    /// <summary>Test seam only: a real COM object is not available in a unit test, so the property
    /// under test is "the same reference is only ever queued for release once", observed here rather
    /// than through Marshal.FinalReleaseComObject itself.</summary>
    internal int TrackedCount => _tracked.Count;

    public void Dispose()
    {
        for (var i = _tracked.Count-1; i >= 0; i--)
            Release(_tracked[i]);

        _tracked.Clear();
    }
}
