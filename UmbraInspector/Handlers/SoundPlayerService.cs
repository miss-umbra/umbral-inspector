using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace UmbraInspector.Handlers;

internal sealed class SoundPlayerService : IDisposable
{
    private const uint WAVE_MAPPER = 0xFFFFFFFF;
    private const uint CALLBACK_NULL = 0x00000000;
    private const uint WHDR_DONE = 0x00000001;
    private const int MaxConcurrentPlays = 3;

    private readonly ILogger<SoundPlayerService> _logger;
    private readonly object _loadLock = new();
    private WavData? _cachedTargetWav;
    private bool _loadAttempted;
    private int _activePlays;

    public SoundPlayerService(ILogger<SoundPlayerService> logger)
    {
        _logger = logger;
    }

    public void PlayTargetSound(float volume)
    {
        volume = Math.Clamp(volume, 0f, 1f);
        if (volume <= 0.001f)
            return;

        var wav = EnsureLoaded();
        if (wav == null)
            return;

        if (Interlocked.Increment(ref _activePlays) > MaxConcurrentPlays)
        {
            Interlocked.Decrement(ref _activePlays);
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                PlayWavBuffer(wav, volume);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to play target sound");
            }
            finally
            {
                Interlocked.Decrement(ref _activePlays);
            }
        });
    }

    private WavData? EnsureLoaded()
    {
        if (_loadAttempted)
            return _cachedTargetWav;

        lock (_loadLock)
        {
            if (_loadAttempted)
                return _cachedTargetWav;

            _loadAttempted = true;
            string? wavPath = ResolveTargetWavPath();
            if (wavPath == null)
            {
                _logger.LogWarning("Assets/target.wav not found.");
                return null;
            }

            try
            {
                byte[] fileBytes = File.ReadAllBytes(wavPath);
                _cachedTargetWav = ParseWav(fileBytes);
                if (_cachedTargetWav == null)
                    _logger.LogWarning("Assets/target.wav is not a supported PCM WAV file.");
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to load {Path}", wavPath);
            }

            return _cachedTargetWav;
        }
    }

    private static string? ResolveTargetWavPath()
    {
        string? asmDir = Plugin.Instance?._pluginInterface.AssemblyLocation.DirectoryName;
        if (!string.IsNullOrEmpty(asmDir))
        {
            string candidate = Path.Combine(asmDir, "Assets", "target.wav");
            if (File.Exists(candidate))
                return candidate;

            // Fallback to parent directory during dev runs if needed
            string? parent = Directory.GetParent(asmDir)?.FullName;
            if (!string.IsNullOrEmpty(parent))
            {
                string parentCandidate = Path.Combine(parent, "Assets", "target.wav");
                if (File.Exists(parentCandidate))
                    return parentCandidate;
            }
        }

        string baseCandidate = Path.Combine(AppContext.BaseDirectory, "Assets", "target.wav");
        return File.Exists(baseCandidate) ? baseCandidate : null;
    }

    private static WavData? ParseWav(byte[] data)
    {
        if (data.Length < 44)
            return null;

        if (Encoding.ASCII.GetString(data, 0, 4) != "RIFF" ||
            Encoding.ASCII.GetString(data, 8, 4) != "WAVE")
            return null;

        WAVEFORMATEX format = default;
        bool hasFmt = false;
        byte[]? pcm = null;

        int offset = 12;
        while (offset + 8 <= data.Length)
        {
            string chunkId = Encoding.ASCII.GetString(data, offset, 4);
            int chunkSize = BitConverter.ToInt32(data, offset + 4);
            int dataStart = offset + 8;

            if (chunkSize < 0 || dataStart + chunkSize > data.Length)
                break;

            if (chunkId == "fmt " && chunkSize >= 16)
            {
                format = new WAVEFORMATEX
                {
                    wFormatTag = BitConverter.ToUInt16(data, dataStart),
                    nChannels = BitConverter.ToUInt16(data, dataStart + 2),
                    nSamplesPerSec = BitConverter.ToUInt32(data, dataStart + 4),
                    nAvgBytesPerSec = BitConverter.ToUInt32(data, dataStart + 8),
                    nBlockAlign = BitConverter.ToUInt16(data, dataStart + 12),
                    wBitsPerSample = BitConverter.ToUInt16(data, dataStart + 14),
                    cbSize = 0,
                };
                hasFmt = true;
            }
            else if (chunkId == "data")
            {
                pcm = new byte[chunkSize];
                Buffer.BlockCopy(data, dataStart, pcm, 0, chunkSize);
            }

            offset = dataStart + chunkSize + (chunkSize & 1);
        }

        if (!hasFmt || pcm == null || format.wFormatTag != 1)
            return null;

        return new WavData(format, pcm);
    }

    private static void PlayWavBuffer(WavData wav, float volume)
    {
        byte[] scaled = ScalePcm(wav.PcmBytes, wav.Format.wBitsPerSample, volume);
        var fmt = wav.Format;

        int openResult = waveOutOpen(out nint hWaveOut, WAVE_MAPPER, ref fmt, nint.Zero, nint.Zero, CALLBACK_NULL);
        if (openResult != 0 || hWaveOut == nint.Zero)
            return;

        GCHandle dataHandle = default;
        var header = new WAVEHDR();
        bool prepared = false;

        try
        {
            dataHandle = GCHandle.Alloc(scaled, GCHandleType.Pinned);
            header.lpData = dataHandle.AddrOfPinnedObject();
            header.dwBufferLength = (uint)scaled.Length;
            header.dwFlags = 0;
            header.dwLoops = 0;

            uint headerSize = (uint)Marshal.SizeOf<WAVEHDR>();
            if (waveOutPrepareHeader(hWaveOut, ref header, headerSize) != 0)
                return;
            prepared = true;

            if (waveOutWrite(hWaveOut, ref header, headerSize) != 0)
                return;

            // Estimate playback duration + margin as safety timeout
            int expectedMs = fmt.nAvgBytesPerSec > 0
                ? (int)((long)scaled.Length * 1000L / fmt.nAvgBytesPerSec) + 500
                : 5000;
            int waited = 0;
            while ((header.dwFlags & WHDR_DONE) == 0 && waited < expectedMs)
            {
                Thread.Sleep(15);
                waited += 15;
            }
        }
        finally
        {
            if (prepared)
            {
                waveOutReset(hWaveOut);
                waveOutUnprepareHeader(hWaveOut, ref header, (uint)Marshal.SizeOf<WAVEHDR>());
            }

            waveOutClose(hWaveOut);

            if (dataHandle.IsAllocated)
                dataHandle.Free();
        }
    }

    private static byte[] ScalePcm(byte[] source, ushort bitsPerSample, float volume)
    {
        if (volume >= 0.999f)
        {
            byte[] copy = new byte[source.Length];
            Buffer.BlockCopy(source, 0, copy, 0, source.Length);
            return copy;
        }

        byte[] output = new byte[source.Length];
        if (bitsPerSample == 16)
        {
            for (int i = 0; i + 1 < source.Length; i += 2)
            {
                short sample = (short)(source[i] | (source[i + 1] << 8));
                int scaled = (int)MathF.Round(sample * volume);
                if (scaled > short.MaxValue) scaled = short.MaxValue;
                else if (scaled < short.MinValue) scaled = short.MinValue;
                output[i] = (byte)(scaled & 0xFF);
                output[i + 1] = (byte)((scaled >> 8) & 0xFF);
            }
        }
        else if (bitsPerSample == 8)
        {
            for (int i = 0; i < source.Length; i++)
            {
                int centered = source[i] - 128;
                int scaled = (int)MathF.Round(centered * volume) + 128;
                output[i] = (byte)Math.Clamp(scaled, 0, 255);
            }
        }
        else
        {
            Buffer.BlockCopy(source, 0, output, 0, source.Length);
        }

        return output;
    }

    public void Dispose()
    {
        _cachedTargetWav = null;
    }

    private sealed record WavData(WAVEFORMATEX Format, byte[] PcmBytes);

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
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
        public nint lpData;
        public uint dwBufferLength;
        public uint dwBytesRecorded;
        public nint dwUser;
        public uint dwFlags;
        public uint dwLoops;
        public nint lpNext;
        public nint reserved;
    }

    [DllImport("winmm.dll")]
    private static extern int waveOutOpen(
        out nint phwo,
        uint uDeviceID,
        ref WAVEFORMATEX pwfx,
        nint dwCallback,
        nint dwInstance,
        uint fdwOpen);

    [DllImport("winmm.dll")]
    private static extern int waveOutPrepareHeader(nint hwo, ref WAVEHDR pwh, uint cbwh);

    [DllImport("winmm.dll")]
    private static extern int waveOutWrite(nint hwo, ref WAVEHDR pwh, uint cbwh);

    [DllImport("winmm.dll")]
    private static extern int waveOutUnprepareHeader(nint hwo, ref WAVEHDR pwh, uint cbwh);

    [DllImport("winmm.dll")]
    private static extern int waveOutReset(nint hwo);

    [DllImport("winmm.dll")]
    private static extern int waveOutClose(nint hwo);
}
