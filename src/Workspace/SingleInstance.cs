using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace OotModStudio.Workspace;

/// One window per copy of the app (1.5.4; since the architecture review, whatever the close-to-tray switch says): a
/// second start of the same exe asks the running one to bring its window forward and ends, instead of opening a
/// second window (two windows would each write library.json, and each has its own write gate). "Open with" on a
/// second start hands the file to the running window. Per copy (the exe's path): another version or test build starts
/// as it always did. The event's names are in the session's Local\ namespace; the file pipe is per session and
/// current user only.
/// Program claims and listens before the window is built (B5): requests that arrive during the slow constructor wait
/// in a <see cref="StartRequests"/> until the window is ready.
public static class SingleInstance
{
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int processId);
    const int AnyProcess = -1;

    /// The names' stem for the copy at <paramref name="exe"/>.
    internal static string KeyOf(string exe) =>
        "OMS-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(exe).ToUpperInvariant())))[..16];

    static string ShowName(string exe) => @"Local\" + KeyOf(exe) + "-show";
    static string PipeName(string exe) => KeyOf(exe) + "-open-" + System.Diagnostics.Process.GetCurrentProcess().SessionId;

    /// Claims the copy's window: the mutex when this is the first start (keep it for the life of the window), null
    /// when another start of this copy holds it.
    public static Mutex? Claim(string exe)
    {
        var m = new Mutex(true, @"Local\" + KeyOf(exe) + "-window", out bool first);
        if (first) return m;
        m.Dispose();
        return null;
    }

    /// Listens for a second start of this copy: <paramref name="request"/> runs (on a pool thread) each time one asks,
    /// with null for "show the window" and the path for "Open with" a file.
    public static IDisposable Listen(string exe, Action<string?> request)
    {
        var ask = new EventWaitHandle(false, EventResetMode.AutoReset, ShowName(exe));
        var wait = ThreadPool.RegisterWaitForSingleObject(ask, (_, _) => request(null), null, Timeout.Infinite, executeOnlyOnce: false);
        var stop = new CancellationTokenSource();
        var files = Task.Run(() => ListenForFiles(PipeName(exe), request, stop.Token));
        return new Both(wait, ask, stop, files);
    }

    static async Task ListenForFiles(string pipe, Action<string?> request, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await using var s = new NamedPipeServerStream(pipe, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await s.WaitForConnectionAsync(stop);
                using var r = new StreamReader(s, Encoding.UTF8);
                var read = r.ReadToEndAsync(stop);
                // a client that connects and never writes doesn't hold the listener
                if (await Task.WhenAny(read, Task.Delay(5000, stop)) != read) continue;
                string path = (await read).Trim();
                if (path.Length > 0) request(path);
            }
            catch (OperationCanceledException) { return; }
            catch (IOException) { }                    // a client that went away half-way
            catch (UnauthorizedAccessException) { return; }   // the name is someone else's: no file hand-off
        }
    }

    /// <see cref="AskFirst(string, int)"/>, handing it <paramref name="path"/> to open when one is given ("Open with").
    public static bool AskFirst(string exe, string? path, int waitMs = 3000)
    {
        long until = Environment.TickCount64 + waitMs;
        while (true)
        {
            try
            {
                if (path == null)
                {
                    using var ask = EventWaitHandle.OpenExisting(ShowName(exe));
                    AllowSetForegroundWindow(AnyProcess);   // so the window it shows may come to the front
                    return ask.Set();
                }
                using var c = new NamedPipeClientStream(".", PipeName(exe), PipeDirection.Out, PipeOptions.CurrentUserOnly);
                c.Connect((int)Math.Clamp(until - Environment.TickCount64, 1, 1000));
                AllowSetForegroundWindow(AnyProcess);
                var bytes = Encoding.UTF8.GetBytes(path);
                c.Write(bytes, 0, bytes.Length);
                c.Flush();
                return true;
            }
            catch (Exception e) when (e is WaitHandleCannotBeOpenedException or TimeoutException or IOException)
            {
                if (Environment.TickCount64 >= until) return false;
                Thread.Sleep(100);
            }
            catch (UnauthorizedAccessException) { return false; }
        }
    }

    sealed class Both(RegisteredWaitHandle wait, EventWaitHandle ask, CancellationTokenSource stop, Task files) : IDisposable
    {
        public void Dispose()
        {
            wait.Unregister(null);
            ask.Dispose();
            stop.Cancel();
            try { files.Wait(2000); } catch (AggregateException) { }
            stop.Dispose();
        }
    }
}

/// Second-start requests, from the moment the claim is made (Program, before the window exists) to the window that
/// takes them (B5). Before <see cref="Attach"/> they are queued; at Attach the queued ones are handed over in order,
/// and later ones go straight to the handler. Null is "show the window", a path is "Open with" that path.
/// Thread-safe: requests come on pool threads.
public sealed class StartRequests
{
    readonly object _lock = new();
    readonly List<string?> _queued = [];
    Action<string?>? _handler;

    /// Requests waiting for the window.
    public int Queued { get { lock (_lock) return _queued.Count; } }

    public void Post(string? path)
    {
        Action<string?>? h;
        lock (_lock)
        {
            h = _handler;
            if (h == null) { _queued.Add(path); return; }
        }
        h(path);
    }

    /// The window is ready: the queued requests run now (on this thread), later ones as they come.
    public void Attach(Action<string?> handler)
    {
        while (true)
        {
            List<string?> now;
            lock (_lock)
            {
                // the handler takes over only once nothing is queued, so the requests keep their order
                if (_queued.Count == 0) { _handler = handler; return; }
                now = [.. _queued];
                _queued.Clear();
            }
            foreach (var p in now) handler(p);
        }
    }
}
