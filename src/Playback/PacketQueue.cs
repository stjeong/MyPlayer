using FFmpeg.AutoGen;

namespace MyPlayer.Playback;

internal enum PacketKind { Packet, Flush, Eof }

internal readonly struct QueueItem
{
    public readonly IntPtr Packet; // AVPacket*
    public readonly int Serial;
    public readonly PacketKind Kind;
    public readonly double SeekTarget;
    /// <summary>Flush 전용: NaN이 아니면 "이 pts 바로 앞 프레임"을 찾아 표시하는 이전 프레임 탐색.</summary>
    public readonly double PrevFrameOf;

    public QueueItem(IntPtr packet, int serial, PacketKind kind, double seekTarget = 0, double prevFrameOf = double.NaN)
    {
        Packet = packet;
        Serial = serial;
        Kind = kind;
        SeekTarget = seekTarget;
        PrevFrameOf = prevFrameOf;
    }
}

/// <summary>디먹서 스레드와 디코더 스레드 사이의 스레드 안전 패킷 큐.</summary>
internal sealed unsafe class PacketQueue
{
    private readonly Queue<QueueItem> _queue = new();
    private readonly int _maxPackets;
    private bool _aborted;

    public PacketQueue(int maxPackets) => _maxPackets = maxPackets;

    /// <summary>큐가 가득 차면 대기한다. 중단되면 false(패킷 소유권은 호출자에게 남음).</summary>
    public bool Put(QueueItem item, Func<bool> cancel)
    {
        lock (_queue)
        {
            while (item.Kind == PacketKind.Packet && _queue.Count >= _maxPackets)
            {
                if (_aborted || cancel()) return false;
                Monitor.Wait(_queue, 20);
            }
            if (_aborted) return false;
            _queue.Enqueue(item);
            Monitor.PulseAll(_queue);
            return true;
        }
    }

    /// <summary>항목이 들어올 때까지 대기한다. 큐가 중단되면 false.</summary>
    public bool Take(out QueueItem item)
    {
        lock (_queue)
        {
            while (_queue.Count == 0)
            {
                if (_aborted) { item = default; return false; }
                Monitor.Wait(_queue, 50);
            }
            item = _queue.Dequeue();
            Monitor.PulseAll(_queue);
            return true;
        }
    }

    public int Count { get { lock (_queue) return _queue.Count; } }

    /// <summary>대기 중인 패킷을 모두 해제한다.</summary>
    public void Flush()
    {
        lock (_queue)
        {
            while (_queue.Count > 0) FreePacket(_queue.Dequeue().Packet);
            Monitor.PulseAll(_queue);
        }
    }

    public void Abort()
    {
        lock (_queue)
        {
            _aborted = true;
            Monitor.PulseAll(_queue);
        }
    }

    public static void FreePacket(IntPtr packet)
    {
        if (packet == IntPtr.Zero) return;
        var p = (AVPacket*)packet;
        ffmpeg.av_packet_free(&p);
    }
}
