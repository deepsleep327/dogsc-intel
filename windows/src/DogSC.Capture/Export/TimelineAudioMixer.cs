using DogSC.Core.Editor;
using NAudio.Wave;

namespace DogSC.Capture.Export;

/// <summary>
/// 按输出时间线混音：系统声音与麦克风分别按剪切切片、倍速与启动偏移取样，
/// 再叠加成 48kHz 立体声。没有可用音轨时导出器会跳过音频流。
/// </summary>
public sealed class TimelineAudioMixer : IDisposable
{
    private const int OutputRate = ExportMp4Writer.AudioSampleRate;
    private const int OutputChannels = ExportMp4Writer.AudioChannels;

    private readonly List<AudioTrack> _tracks = [];
    private readonly float[] _mix;
    private bool _disposed;

    public TimelineAudioMixer(
        EditorProject project,
        TimelineMap map,
        string sessionDirectory)
    {
        AddTrack(
            project.Media.SystemAudio,
            sessionDirectory,
            map,
            project.SourceDuration,
            gain: 0.85f);
        AddTrack(
            project.Media.Microphone,
            sessionDirectory,
            map,
            project.SourceDuration,
            gain: 0.95f);
        _mix = new float[(OutputRate + 2) * OutputChannels];
    }

    public bool HasAudio => _tracks.Count > 0;

    private void AddTrack(
        EditorMediaReference? reference,
        string sessionDirectory,
        TimelineMap map,
        double sourceDuration,
        float gain)
    {
        if (reference is null)
        {
            return;
        }

        string path = Path.Combine(sessionDirectory, reference.RelativePath);
        if (!File.Exists(path))
        {
            return;
        }

        IReadOnlyList<TimelineMediaSlice> slices = TimelineMediaPlan.Auxiliary(
            map,
            reference.StartOffset,
            reference.Duration ?? sourceDuration,
            reference.SourceStartTime,
            sourceDuration);
        if (slices.Count == 0)
        {
            return;
        }

        AudioFileReader? reader = null;
        try
        {
            reader = new AudioFileReader(path);
            if (reader.WaveFormat.Channels < 1 || reader.WaveFormat.SampleRate <= 0)
            {
                reader.Dispose();
                return;
            }

            _tracks.Add(new AudioTrack(reader, slices, gain));
        }
        catch
        {
            reader?.Dispose();
        }
    }

    /// <summary>把 [outputTime, outputTime + sampleCount / 48000) 混成 16 位交错立体声。</summary>
    public void FillSamples(double outputTime, int sampleCount, short[] destination)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (sampleCount <= 0)
        {
            return;
        }

        int required = sampleCount * OutputChannels;
        if (_mix.Length < required)
        {
            throw new ArgumentOutOfRangeException(
                nameof(sampleCount),
                "单帧音频样本超出混音缓冲区。");
        }

        if (destination.Length < required)
        {
            throw new ArgumentException("目标音频缓冲区过小。", nameof(destination));
        }

        Array.Clear(_mix, 0, required);
        double endTime = outputTime + sampleCount / (double)OutputRate;

        foreach (AudioTrack track in _tracks)
        {
            MixTrack(track, outputTime, endTime, sampleCount);
        }

        for (int index = 0; index < required; index++)
        {
            destination[index] = (short)Math.Clamp(
                MathF.Round(_mix[index] * short.MaxValue),
                short.MinValue,
                short.MaxValue);
        }
    }

    private void MixTrack(
        AudioTrack track,
        double startTime,
        double endTime,
        int sampleCount)
    {
        foreach (TimelineMediaSlice slice in track.Slices)
        {
            double overlapStart = Math.Max(startTime, slice.OutputStart);
            double overlapEnd = Math.Min(endTime, slice.OutputEnd);
            if (overlapEnd - overlapStart <= 1e-9)
            {
                continue;
            }

            int destinationStart = Math.Clamp(
                (int)Math.Round((overlapStart - startTime) * OutputRate),
                0,
                sampleCount);
            int destinationEnd = Math.Clamp(
                (int)Math.Round((overlapEnd - startTime) * OutputRate),
                destinationStart,
                sampleCount);
            if (destinationEnd <= destinationStart)
            {
                continue;
            }

            MixSlice(
                track,
                slice,
                overlapStart,
                overlapEnd,
                destinationStart,
                destinationEnd);
        }
    }

    private void MixSlice(
        AudioTrack track,
        TimelineMediaSlice slice,
        double startTime,
        double endTime,
        int destinationStart,
        int destinationEnd)
    {
        double scale = slice.SourceTimeScale;
        double sourceStart = slice.SourceStart
            + (startTime - slice.OutputStart) * scale;
        double sourceSpan = (endTime - startTime) * scale;

        int sourceRate = track.SampleRate;
        int channels = track.Channels;
        int requestedFrames = (int)Math.Ceiling(sourceSpan * sourceRate) + 2;
        int requestedSamples = requestedFrames * channels;
        if (track.Buffer.Length < requestedSamples)
        {
            track.Buffer = new float[requestedSamples];
        }

        Array.Clear(track.Buffer, 0, requestedSamples);
        bool seekSucceeded = true;
        try
        {
            track.Reader.CurrentTime = TimeSpan.FromSeconds(Math.Max(sourceStart, 0));
        }
        catch
        {
            // 定位失败时整个切片按静音处理：继续从旧位置读取会把上一次
            // 切片遗留的音频错误地混进导出结果。
            seekSucceeded = false;
        }

        int read = 0;
        if (seekSucceeded)
        {
            try
            {
                read = track.Reader.Read(track.Buffer, 0, requestedSamples);
            }
            catch
            {
                // 读取失败按静音处理，不能中断整段导出。
            }
        }

        int availableFrames = Math.Max(read / channels, 0);
        int outputCount = destinationEnd - destinationStart;
        for (int index = 0; index < outputCount; index++)
        {
            double relative = index / (double)OutputRate;
            double sourceOffset = relative * scale;
            double framePosition = sourceOffset * sourceRate;
            int frameIndex = (int)Math.Floor(framePosition);
            float fraction = (float)(framePosition - frameIndex);

            float left0 = track.Sample(frameIndex, 0, availableFrames);
            float left1 = track.Sample(frameIndex + 1, 0, availableFrames);
            float right0 = track.Sample(frameIndex, 1, availableFrames);
            float right1 = track.Sample(frameIndex + 1, 1, availableFrames);

            int destination = (destinationStart + index) * OutputChannels;
            _mix[destination] += (left0 + (left1 - left0) * fraction) * track.Gain;
            _mix[destination + 1] +=
                (right0 + (right1 - right0) * fraction) * track.Gain;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (AudioTrack track in _tracks)
        {
            track.Reader.Dispose();
        }

        _tracks.Clear();
    }

    private sealed class AudioTrack
    {
        public AudioTrack(
            AudioFileReader reader,
            IReadOnlyList<TimelineMediaSlice> slices,
            float gain)
        {
            Reader = reader;
            Slices = slices;
            Gain = gain;
            Channels = reader.WaveFormat.Channels;
            SampleRate = reader.WaveFormat.SampleRate;
            Buffer = [];
        }

        public AudioFileReader Reader { get; }

        public IReadOnlyList<TimelineMediaSlice> Slices { get; }

        public float Gain { get; }

        public int Channels { get; }

        public int SampleRate { get; }

        public float[] Buffer { get; set; }

        public float Sample(int frameIndex, int channel, int availableFrames)
        {
            if (frameIndex < 0 || frameIndex >= availableFrames)
            {
                return 0;
            }

            int sourceChannel = Channels == 1 ? 0 : Math.Min(channel, Channels - 1);
            return Buffer[frameIndex * Channels + sourceChannel];
        }
    }
}
