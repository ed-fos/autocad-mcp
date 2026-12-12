using System.Collections.Concurrent;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace Nodal.AcadMcp.Addin;

/// <summary>
/// Marshals work from HttpListener worker threads onto AutoCAD's main thread.
///
/// AutoCAD's Database/Editor are hard-bound to the main thread; touching them from a worker
/// is an eFatalError-class crash, not an exception. Application.Idle is raised on the main
/// thread, so it is the one reliable place to drain queued work.
/// </summary>
internal static class MainThread
{
    private static readonly ConcurrentQueue<Action> Queue = new();
    private static bool _hooked;

    /// <summary>Work items drained per Idle tick. Bounded so a burst can't freeze the UI.</summary>
    private const int DrainBudget = 8;

    internal static void Start()
    {
        if (_hooked) return;
        AcApp.Idle += OnIdle;
        _hooked = true;
    }

    internal static void Stop()
    {
        if (!_hooked) return;
        AcApp.Idle -= OnIdle;
        _hooked = false;

        // Fail anything still queued so no caller hangs forever.
        while (Queue.TryDequeue(out var orphan))
        {
            try { orphan(); } catch { /* the work item owns its own error reporting */ }
        }
    }

    private static void OnIdle(object? sender, EventArgs e)
    {
        var budget = DrainBudget;
        while (budget-- > 0 && Queue.TryDequeue(out var work))
        {
            // Each work item captures its own exceptions into its TaskCompletionSource.
            // A throw escaping here would tear down AutoCAD's idle loop.
            try { work(); } catch { }
        }
    }

    /// <summary>
    /// The work one tool call has put on the queue. A modal dialog stops the idle loop, so work
    /// queued while one is open would sit there until a person closes it and then run, long
    /// after the caller gave up. The router watches for that and takes back whatever has not
    /// started, which then fails at once and is skipped when its turn finally comes.
    /// </summary>
    internal sealed class CallScope
    {
        private readonly List<Work> _work = [];

        internal Work Add(Action<Exception> fail)
        {
            var work = new Work(fail);
            lock (_work) _work.Add(work);
            return work;
        }

        /// <summary>Whether any of this call's work is still waiting for the idle loop.</summary>
        internal bool AnyWaiting
        {
            get { lock (_work) return _work.Exists(w => w.IsWaiting); }
        }

        /// <summary>
        /// Fails every piece of work that has not started. <paramref name="error"/> is told
        /// whether earlier work of the same call already ran, so the message can say so.
        /// </summary>
        internal int AbandonWaiting(Func<bool, Exception> error)
        {
            List<Work> waiting;
            bool ranSome;
            lock (_work)
            {
                ranSome = _work.Exists(w => !w.IsWaiting);
                waiting = _work.FindAll(w => w.IsWaiting);
            }
            var abandoned = 0;
            foreach (var work in waiting)
                if (work.TryAbandon(error(ranSome))) abandoned++;
            return abandoned;
        }
    }

    /// <summary>One queued piece of work: waiting, started, or taken back before it started.</summary>
    internal sealed class Work(Action<Exception> fail)
    {
        private const int Waiting = 0, Started = 1, Abandoned = 2;
        private int _state;

        internal bool IsWaiting => Volatile.Read(ref _state) == Waiting;

        /// <summary>Claims the work for the main thread. False when it was taken back first.</summary>
        internal bool TryStart() => Interlocked.CompareExchange(ref _state, Started, Waiting) == Waiting;

        internal bool TryAbandon(Exception error)
        {
            if (Interlocked.CompareExchange(ref _state, Abandoned, Waiting) != Waiting) return false;
            fail(error);
            return true;
        }
    }

    private static readonly AsyncLocal<CallScope?> Scope = new();

    /// <summary>Starts tracking the queued work of the tool call being dispatched on this async flow.</summary>
    internal static CallScope BeginCall()
    {
        var scope = new CallScope();
        Scope.Value = scope;
        return scope;
    }

    private static Work Track(Action<Exception> fail) => Scope.Value?.Add(fail) ?? new Work(fail);

    internal static Task<T> InvokeAsync<T>(Func<T> func)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var work = Track(ex => tcs.TrySetException(ex));
        Queue.Enqueue(() =>
        {
            if (!work.TryStart()) return;
            try { tcs.TrySetResult(func()); }
            catch (Exception ex) { tcs.TrySetException(ex); }
        });
        return tcs.Task;
    }

    internal static Task InvokeAsync(Action action) =>
        InvokeAsync<object?>(() => { action(); return null; });

    /// <summary>
    /// Runs work in AutoCAD's DOCUMENT/COMMAND context rather than application context.
    ///
    /// Application.Idle fires in application context, which is fine for Database work but is
    /// rejected by anything that needs the command loop — acedInvoke (Application.Invoke, i.e.
    /// AutoLISP evaluation) returns eInvalidInput there. ExecuteInCommandContextAsync is the
    /// documented hop; we still have to reach the main thread via the Idle pump first, because
    /// ExecuteInCommandContextAsync may only be called from the main thread itself.
    /// </summary>
    internal static Task<T> InCommandContextAsync<T>(Func<T> func, Action? preflight = null)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var work = Track(ex => tcs.TrySetException(ex));

        Queue.Enqueue(() =>
        {
            if (!work.TryStart()) return;
            try
            {
                var docs = AcApp.DocumentManager;
                preflight?.Invoke();

                // If AutoCAD already has us in document context, just run it.
                if (!docs.IsApplicationContext)
                {
                    tcs.TrySetResult(func());
                    return;
                }

                _ = Dispatch();
                async Task Dispatch()
                {
                    try
                    {
                        await docs.ExecuteInCommandContextAsync(_ =>
                        {
                            try { tcs.TrySetResult(func()); }
                            catch (Exception ex) { tcs.TrySetException(ex); }
                            return Task.CompletedTask;
                        }, null);
                    }
                    catch (Exception ex) { tcs.TrySetException(ex); }
                }
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });

        return tcs.Task;
    }
}
