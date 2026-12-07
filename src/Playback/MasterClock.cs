using System.Diagnostics;

namespace MyPlayer.Playback;

/// <summary>
/// 재생 기준 시계. 오디오가 있으면 waveOut이 실제로 재생한 샘플 수를 기준으로 하고,
/// 오디오가 없거나 끝났으면 시스템 시계(Stopwatch)를 사용한다.
/// </summary>
internal sealed class MasterClock
{
    private readonly object _lock = new();
    private readonly Stopwatch _stopwatch = new();
    private readonly WaveOutPlayer? _audio;
    private bool _useAudio;
    private bool _audioBaseSet;
    private double _base;
    private bool _paused;

    public MasterClock(WaveOutPlayer? audio)
    {
        _audio = audio;
        _useAudio = audio != null;
    }

    public double Time
    {
        get
        {
            lock (_lock)
            {
                if (_useAudio)
                    return _audioBaseSet ? _base + _audio!.PlayedSeconds : _base;
                return _base + _stopwatch.Elapsed.TotalSeconds;
            }
        }
    }

    /// <summary>탐색 직후 호출. 오디오 모드라면 첫 오디오 프레임이 쓰일 때까지 target에 머문다.</summary>
    public void Reset(double target)
    {
        lock (_lock)
        {
            _useAudio = _audio != null;
            _audioBaseSet = false;
            _base = target;
            _stopwatch.Reset();
            if (!_paused) _stopwatch.Start();
        }
    }

    /// <summary>Reset 이후 처음 출력되는 오디오 샘플의 pts를 기준점으로 삼는다.</summary>
    public void SetAudioBase(double pts)
    {
        lock (_lock)
        {
            if (!_useAudio || _audioBaseSet) return;
            _base = pts;
            _audioBaseSet = true;
        }
    }

    /// <summary>오디오가 끝나면 현재 시각에서 시스템 시계로 이어 간다.</summary>
    public void SwitchToSystemClock()
    {
        lock (_lock)
        {
            if (!_useAudio) return;
            double now = _audioBaseSet ? _base + _audio!.PlayedSeconds : _base;
            _useAudio = false;
            _base = now;
            _stopwatch.Reset();
            if (!_paused) _stopwatch.Start();
        }
    }

    public void Pause()
    {
        lock (_lock)
        {
            _paused = true;
            _stopwatch.Stop();
        }
    }

    public void Resume()
    {
        lock (_lock)
        {
            _paused = false;
            _stopwatch.Start();
        }
    }
}
