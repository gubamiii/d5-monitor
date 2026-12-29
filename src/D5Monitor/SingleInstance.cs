using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace D5Monitor;

internal sealed class SingleInstance : IDisposable
{
    readonly EventWaitHandle _activation;
    readonly RegisteredWaitHandle? _listener;
    public string Key { get; }
    public bool Primary { get; }
    public SingleInstance(string key, Action onOpen)
    {
        Key = key;
        string suffix = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key.ToUpperInvariant())));
        _activation = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\D5Monitor." + suffix, out bool first);
        Primary = first;
        if (first)
            _listener = ThreadPool.RegisterWaitForSingleObject(_activation, (_, _) => onOpen(), null, Timeout.Infinite, false);
        else _activation.Set();
    }
    public void Dispose()
    {
        _listener?.Unregister(null);
        _activation.Dispose();
    }
}
