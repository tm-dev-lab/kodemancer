using System.Net;
using System.Threading.Channels;

namespace Kodemancer.Core.Tests.Providers.Transport;

/// <summary>A manual clock: time moves only through <see cref="Advance"/>. Timers fire synchronously, in due order.</summary>
internal sealed class FakeTime : TimeProvider
{
    private readonly object _gate = new();
    private readonly List<FakeTimer> _timers = [];
    private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate)
        {
            return _now;
        }
    }

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => GetUtcNow().UtcTicks;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new FakeTimer(this, callback, state);
        timer.Change(dueTime, period);
        return timer;
    }

    /// <summary>The earliest pending timer's due time, if any.</summary>
    public DateTimeOffset? NextDue
    {
        get
        {
            lock (_gate)
            {
                return _timers.Where(t => t.Due is not null).Select(t => t.Due).Min();
            }
        }
    }

    public void Advance(TimeSpan by)
    {
        DateTimeOffset target;
        lock (_gate)
        {
            target = _now + by;
        }
        while (true)
        {
            FakeTimer? next;
            lock (_gate)
            {
                next = _timers.Where(t => t.Due is { } due && due <= target).OrderBy(t => t.Due).FirstOrDefault();
                if (next is null)
                {
                    _now = target;
                    return;
                }
                if (next.Due > _now)
                {
                    _now = next.Due!.Value;
                }
                next.Rearm();
            }
            next.Fire();
        }
    }

    /// <summary>Moves time to the next pending timer and fires it. False when none is pending.</summary>
    public bool AdvanceToNextTimer()
    {
        var next = NextDue;
        if (next is null)
        {
            return false;
        }
        var by = next.Value - GetUtcNow();
        Advance(by > TimeSpan.Zero ? by : TimeSpan.Zero);
        return true;
    }

    /// <summary>Runs <paramref name="task"/> to completion, jumping the clock from timer to timer.</summary>
    public async Task<T> Drive<T>(Task<T> task)
    {
        for (var spins = 0; !task.IsCompleted; spins++)
        {
            Assert.True(spins < 20_000, "task did not complete");
            if (!AdvanceToNextTimer())
            {
                await Task.Yield();
                Thread.Yield();
            }
        }
        return await task;
    }

    private void Register(FakeTimer timer)
    {
        lock (_gate)
        {
            if (!_timers.Contains(timer))
            {
                _timers.Add(timer);
            }
        }
    }

    private void Unregister(FakeTimer timer)
    {
        lock (_gate)
        {
            _timers.Remove(timer);
        }
    }

    private sealed class FakeTimer(FakeTime owner, TimerCallback callback, object? state) : ITimer
    {
        private TimeSpan _period = Timeout.InfiniteTimeSpan;

        public DateTimeOffset? Due { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (owner._gate)
            {
                _period = period;
                Due = dueTime == Timeout.InfiniteTimeSpan ? null : owner._now + dueTime;
            }
            owner.Register(this);
            return true;
        }

        // Under the owner's lock.
        public void Rearm() => Due = _period == Timeout.InfiniteTimeSpan || _period <= TimeSpan.Zero ? null : Due + _period;

        public void Fire() => callback(state);

        public void Dispose() => owner.Unregister(this);

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>An HTTP handler that answers from a script and records what it was asked. Never touches the network.</summary>
internal sealed class FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
{
    public List<RecordedRequest> Requests { get; } = [];

    public static FakeHandler Always(Func<HttpResponseMessage> response) => new((_, _) => Task.FromResult(response()));

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        lock (Requests)
        {
            Requests.Add(new RecordedRequest(request.RequestUri, request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase)));
        }
        return respond(request, cancellationToken);
    }
}

internal sealed record RecordedRequest(Uri? Uri, Dictionary<string, string> Headers);

/// <summary>A response body fed by the test, chunk by chunk; reads wait for the next chunk and honor cancellation.</summary>
internal sealed class ChunkStream : Stream
{
    private readonly Channel<object> _chunks = Channel.CreateUnbounded<object>();
    private ReadOnlyMemory<byte> _current;

    public void Write(string text) => Write(System.Text.Encoding.UTF8.GetBytes(text));

    public void Write(byte[] bytes) => _chunks.Writer.TryWrite(bytes);

    public void Fail() => _chunks.Writer.TryWrite(new IOException("connection reset"));

    public void End() => _chunks.Writer.TryComplete();

    public static ChunkStream Of(params string[] chunks)
    {
        var stream = new ChunkStream();
        foreach (var chunk in chunks)
        {
            stream.Write(chunk);
        }
        stream.End();
        return stream;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (_current.IsEmpty)
        {
            if (!await _chunks.Reader.WaitToReadAsync(cancellationToken))
            {
                return 0;
            }
            var item = await _chunks.Reader.ReadAsync(cancellationToken);
            if (item is Exception e)
            {
                throw e;
            }
            _current = (byte[])item;
        }
        var count = Math.Min(buffer.Length, _current.Length);
        _current[..count].CopyTo(buffer);
        _current = _current[count..];
        return count;
    }

    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

internal static class HttpReplies
{
    public static HttpResponseMessage Json(HttpStatusCode status, string body)
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent(body) };
        response.Content.Headers.ContentType = new("application/json");
        return response;
    }

    /// <summary>A response with a streamed body and no Content-Type unless given.</summary>
    public static HttpResponseMessage Streamed(Stream body, string? contentType = null)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) };
        response.Content.Headers.ContentType = contentType is null ? null : new(contentType);
        return response;
    }
}
