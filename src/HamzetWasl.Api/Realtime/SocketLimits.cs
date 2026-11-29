using System.Collections.Concurrent;

namespace HamzetWasl.Api.Realtime;

/// <summary>Per-process limits of the conversation socket: sockets per user and messages per minute.</summary>
public sealed class SocketLimits(int maxSocketsPerUser = 2, int maxMessagesPerMinute = 20)
{
    public const int MaxMessageBytes = 8 * 1024;
    public static SocketLimits Shared { get; } = new();

    private readonly ConcurrentDictionary<Guid, int> _open = new();
    private readonly ConcurrentDictionary<Guid, Queue<DateTime>> _sent = new();

    public bool TryOpen(Guid userId)
    {
        while (true)
        {
            var current = _open.GetOrAdd(userId, 0);
            if (current >= maxSocketsPerUser) return false;
            if (_open.TryUpdate(userId, current + 1, current)) return true;
        }
    }

    public void Close(Guid userId)
    {
        while (true)
        {
            if (!_open.TryGetValue(userId, out var current) || current <= 1)
            {
                _open.TryRemove(userId, out _);
                return;
            }

            if (_open.TryUpdate(userId, current - 1, current)) return;
        }
    }

    /// <summary>True when the user may send another message now (sliding one-minute window).</summary>
    public bool AllowMessage(Guid userId, DateTime nowUtc)
    {
        var queue = _sent.GetOrAdd(userId, _ => new Queue<DateTime>());
        lock (queue)
        {
            while (queue.Count > 0 && nowUtc - queue.Peek() >= TimeSpan.FromMinutes(1)) queue.Dequeue();
            if (queue.Count >= maxMessagesPerMinute) return false;
            queue.Enqueue(nowUtc);
            return true;
        }
    }
}
