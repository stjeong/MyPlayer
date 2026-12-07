using System.Runtime.InteropServices;

namespace MyPlayer;

/// <summary>
/// winmm waveOut 기반 16-bit PCM 출력. 추가 패키지 없이 오디오를 재생하고
/// 재생된 샘플 수를 마스터 클록으로 제공한다.
/// </summary>
internal sealed unsafe class WaveOutPlayer : IDisposable
{
    private const int BufferCount = 24;
    private const uint WHDR_DONE = 0x01;
    private const uint WHDR_PREPARED = 0x02;
    private const int CALLBACK_EVENT = 0x00050000;
    private const uint WAVE_MAPPER = unchecked((uint)-1);
    private const uint TIME_BYTES = 0x0004;

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEFORMATEX
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEHDR
    {
        public IntPtr lpData;
        public uint dwBufferLength;
        public uint dwBytesRecorded;
        public IntPtr dwUser;
        public uint dwFlags;
        public uint dwLoops;
        public IntPtr lpNext;
        public IntPtr reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MMTIME
    {
        public uint wType;
        public uint u;
        public uint pad1;
        public uint pad2;
    }

    [DllImport("winmm.dll")] private static extern int waveOutOpen(out IntPtr hwo, uint deviceId, ref WAVEFORMATEX fmt, IntPtr callback, IntPtr instance, int flags);
    [DllImport("winmm.dll")] private static extern int waveOutClose(IntPtr hwo);
    [DllImport("winmm.dll")] private static extern int waveOutPrepareHeader(IntPtr hwo, WAVEHDR* hdr, int size);
    [DllImport("winmm.dll")] private static extern int waveOutUnprepareHeader(IntPtr hwo, WAVEHDR* hdr, int size);
    [DllImport("winmm.dll")] private static extern int waveOutWrite(IntPtr hwo, WAVEHDR* hdr, int size);
    [DllImport("winmm.dll")] private static extern int waveOutReset(IntPtr hwo);
    [DllImport("winmm.dll")] private static extern int waveOutPause(IntPtr hwo);
    [DllImport("winmm.dll")] private static extern int waveOutRestart(IntPtr hwo);
    [DllImport("winmm.dll")] private static extern int waveOutGetPosition(IntPtr hwo, ref MMTIME mmt, int size);
    [DllImport("winmm.dll")] private static extern int waveOutSetVolume(IntPtr hwo, uint volume);

    private readonly IntPtr _handle;
    private readonly AutoResetEvent _event = new(false);
    private readonly WAVEHDR*[] _headers = new WAVEHDR*[BufferCount];
    private readonly int[] _capacity = new int[BufferCount];
    private readonly object _lock = new();
    private readonly int _blockAlign;
    private int _next;
    private bool _paused;
    private bool _disposed;

    // waveOutGetPosition(TIME_BYTES)는 32비트라 래핑을 보정한다.
    private uint _lastRawPos;
    private long _posHigh;

    public int SampleRate { get; }
    public int Channels { get; }

    public WaveOutPlayer(int sampleRate, int channels)
    {
        SampleRate = sampleRate;
        Channels = channels;
        _blockAlign = channels * 2;
        var fmt = new WAVEFORMATEX
        {
            wFormatTag = 1, // PCM
            nChannels = (ushort)channels,
            nSamplesPerSec = (uint)sampleRate,
            wBitsPerSample = 16,
            nBlockAlign = (ushort)_blockAlign,
            nAvgBytesPerSec = (uint)(sampleRate * _blockAlign),
        };
        int r = waveOutOpen(out _handle, WAVE_MAPPER, ref fmt, _event.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, CALLBACK_EVENT);
        if (r != 0) throw new InvalidOperationException($"오디오 장치를 열 수 없습니다 (waveOutOpen={r}).");

        for (int i = 0; i < BufferCount; i++)
        {
            _headers[i] = (WAVEHDR*)NativeMemory.AllocZeroed((nuint)sizeof(WAVEHDR));
            _headers[i]->dwFlags = WHDR_DONE;
        }
    }

    /// <summary>재생이 완료된 시간(초). Reset 이후 0부터 다시 센다.</summary>
    public double PlayedSeconds
    {
        get
        {
            lock (_lock)
            {
                if (_disposed) return 0;
                var t = new MMTIME { wType = TIME_BYTES };
                waveOutGetPosition(_handle, ref t, sizeof(MMTIME));
                if (t.u < _lastRawPos) _posHigh += 1L << 32;
                _lastRawPos = t.u;
                return (_posHigh + t.u) / (double)_blockAlign / SampleRate;
            }
        }
    }

    /// <summary>재생 대기 중인 버퍼가 남아 있는지.</summary>
    public bool HasPendingBuffers
    {
        get
        {
            lock (_lock)
            {
                for (int i = 0; i < BufferCount; i++)
                    if ((_headers[i]->dwFlags & WHDR_DONE) == 0) return true;
                return false;
            }
        }
    }

    /// <summary>PCM 데이터를 큐에 넣는다. 빈 버퍼가 생길 때까지 대기하며, cancel()이 true면 false를 반환.</summary>
    public bool Write(byte* data, int length, Func<bool> cancel)
    {
        while (true)
        {
            if (cancel()) return false;
            lock (_lock)
            {
                if (_disposed) return false;
                WAVEHDR* h = _headers[_next];
                if ((h->dwFlags & WHDR_DONE) != 0)
                {
                    if ((h->dwFlags & WHDR_PREPARED) != 0)
                        waveOutUnprepareHeader(_handle, h, sizeof(WAVEHDR));
                    if (_capacity[_next] < length)
                    {
                        NativeMemory.Free((void*)h->lpData);
                        h->lpData = (IntPtr)NativeMemory.Alloc((nuint)length);
                        _capacity[_next] = length;
                    }
                    Buffer.MemoryCopy(data, (void*)h->lpData, length, length);
                    h->dwBufferLength = (uint)length;
                    h->dwFlags = 0;
                    waveOutPrepareHeader(_handle, h, sizeof(WAVEHDR));
                    waveOutWrite(_handle, h, sizeof(WAVEHDR));
                    _next = (_next + 1) % BufferCount;
                    return true;
                }
            }
            _event.WaitOne(20);
        }
    }

    /// <summary>출력 음량(0~1, 진폭 배율). 이미 큐에 들어간 소리에도 바로 적용된다.</summary>
    public void SetVolume(float amplitude)
    {
        uint v = (uint)Math.Round(Math.Clamp(amplitude, 0f, 1f) * 0xFFFF);
        lock (_lock)
        {
            if (_disposed) return;
            waveOutSetVolume(_handle, v | (v << 16)); // 하위 16비트 왼쪽, 상위 16비트 오른쪽
        }
    }

    public void Pause()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _paused = true;
            waveOutPause(_handle);
        }
    }

    public void Resume()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _paused = false;
            waveOutRestart(_handle);
        }
    }

    /// <summary>대기 중인 버퍼를 모두 버리고 재생 위치를 0으로 되돌린다(탐색 시).</summary>
    public void Reset()
    {
        lock (_lock)
        {
            if (_disposed) return;
            waveOutReset(_handle);
            _lastRawPos = 0;
            _posHigh = 0;
            _next = 0;
            // waveOutReset 후 일시정지 상태가 유지되지 않을 수 있으므로 다시 맞춘다.
            if (_paused) waveOutPause(_handle);
            else waveOutRestart(_handle);
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            waveOutReset(_handle);
            for (int i = 0; i < BufferCount; i++)
            {
                WAVEHDR* h = _headers[i];
                if ((h->dwFlags & WHDR_PREPARED) != 0)
                    waveOutUnprepareHeader(_handle, h, sizeof(WAVEHDR));
                NativeMemory.Free((void*)h->lpData);
                NativeMemory.Free(h);
            }
            waveOutClose(_handle);
        }
        _event.Dispose();
    }
}
