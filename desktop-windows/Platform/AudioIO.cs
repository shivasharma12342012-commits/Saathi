using System.Runtime.InteropServices;
using Saathi.Windows.Core;

namespace Saathi.Windows.Platform;

/// <summary>
/// Pure Win32 winmm.dll audio I/O:
/// - Lists microphone input devices without opening them.
/// - Records PCM16 mono 24 kHz (matches protocol x-media audio_in).
/// - Plays PCM16 mono 24 kHz (matches protocol x-media voice_out).
/// Zero external NuGet packages.
/// </summary>
public sealed class AudioRecorder : IDisposable
{
    public const int TargetSampleRate = 24000;
    private const int BufferCount = 4;
    private const int BufferMs = 100;
    private const uint CALLBACK_FUNCTION = 0x00030000;
    private const uint WIM_DATA = 0x3C0;
    private const uint WAVE_FORMAT_PCM = 1;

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
        public nuint dwUser;
        public uint dwFlags;
        public uint dwLoops;
        public IntPtr lpNext;
        public nuint reserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WAVEINCAPSW
    {
        public ushort wMid;
        public ushort wPid;
        public uint vDriverVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szPname;
        public uint dwFormats;
        public ushort wChannels;
        public ushort wReserved1;
    }

    private delegate void WaveInProc(IntPtr hwi, uint uMsg, nuint dwInstance, nuint dwParam1, nuint dwParam2);

    [DllImport("winmm.dll")] private static extern uint waveInGetNumDevs();
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)] private static extern int waveInGetDevCapsW(nuint uDeviceID, out WAVEINCAPSW pwic, uint cbwic);
    [DllImport("winmm.dll")] private static extern int waveInOpen(out IntPtr phwi, uint uDeviceID, ref WAVEFORMATEX pwfx, WaveInProc dwCallback, nuint dwInstance, uint fdwOpen);
    [DllImport("winmm.dll")] private static extern int waveInPrepareHeader(IntPtr hwi, IntPtr pwh, uint cbwh);
    [DllImport("winmm.dll")] private static extern int waveInUnprepareHeader(IntPtr hwi, IntPtr pwh, uint cbwh);
    [DllImport("winmm.dll")] private static extern int waveInAddBuffer(IntPtr hwi, IntPtr pwh, uint cbwh);
    [DllImport("winmm.dll")] private static extern int waveInStart(IntPtr hwi);
    [DllImport("winmm.dll")] private static extern int waveInReset(IntPtr hwi);
    [DllImport("winmm.dll")] private static extern int waveInClose(IntPtr hwi);

    private IntPtr _hWaveIn;
    private WaveInProc? _callback;
    private readonly List<(IntPtr Hdr, IntPtr Data, int Size)> _buffers = [];
    private volatile bool _recording;
    private readonly object _gate = new();

    public event Action<byte[], double>? OnChunk; // (pcm16 24kHz mono, normalized rms 0..1)
    public bool IsRecording => _recording;

    public static List<AudioInputDevice> ListInputs()
    {
        var list = new List<AudioInputDevice>();
        try
        {
            uint n = waveInGetNumDevs();
            for (uint i = 0; i < n; i++)
            {
                if (waveInGetDevCapsW(i, out var caps, (uint)Marshal.SizeOf<WAVEINCAPSW>()) == 0)
                    list.Add(new AudioInputDevice((int)i, caps.szPname, caps.szPname));
            }
        }
        catch { }
        return list;
    }

    public bool Start(int deviceIndex = -1, Action<string>? onError = null)
    {
        lock (_gate)
        {
            if (_recording) return true;
            uint devId = deviceIndex >= 0 ? (uint)deviceIndex : unchecked((uint)-1); // WAVE_MAPPER
            var fmt = new WAVEFORMATEX
            {
                wFormatTag = (ushort)WAVE_FORMAT_PCM,
                nChannels = 1,
                nSamplesPerSec = TargetSampleRate,
                wBitsPerSample = 16,
                nBlockAlign = 2,
                nAvgBytesPerSec = TargetSampleRate * 2,
                cbSize = 0
            };
            _callback = OnWaveInCallback;
            int res = waveInOpen(out _hWaveIn, devId, ref fmt, _callback, 0, CALLBACK_FUNCTION);
            if (res != 0)
            {
                onError?.Invoke($"Could not open microphone (MMRESULT {res}).");
                return false;
            }
            int bytesPerBuf = TargetSampleRate * 2 * BufferMs / 1000;
            for (int i = 0; i < BufferCount; i++)
            {
                var dataPtr = Marshal.AllocHGlobal(bytesPerBuf);
                var hdrPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WAVEHDR>());
                var hdr = new WAVEHDR { lpData = dataPtr, dwBufferLength = (uint)bytesPerBuf };
                Marshal.StructureToPtr(hdr, hdrPtr, false);
                waveInPrepareHeader(_hWaveIn, hdrPtr, (uint)Marshal.SizeOf<WAVEHDR>());
                waveInAddBuffer(_hWaveIn, hdrPtr, (uint)Marshal.SizeOf<WAVEHDR>());
                _buffers.Add((hdrPtr, dataPtr, bytesPerBuf));
            }
            _recording = true;
            int startRes = waveInStart(_hWaveIn);
            if (startRes != 0)
            {
                Stop();
                onError?.Invoke($"Could not start microphone capture (MMRESULT {startRes}).");
                return false;
            }
            return true;
        }
    }

    private void OnWaveInCallback(IntPtr hwi, uint uMsg, nuint dwInstance, nuint dwParam1, nuint dwParam2)
    {
        if (uMsg != WIM_DATA || !_recording) return;
        var hdrPtr = (IntPtr)dwParam1;
        var hdr = Marshal.PtrToStructure<WAVEHDR>(hdrPtr);
        if (hdr.dwBytesRecorded > 0)
        {
            var buf = new byte[hdr.dwBytesRecorded];
            Marshal.Copy(hdr.lpData, buf, 0, buf.Length);
            double sumSq = 0;
            int samples = buf.Length / 2;
            for (int i = 0; i < samples; i++)
            {
                short s = BitConverter.ToInt16(buf, i * 2);
                double v = s / 32768.0;
                sumSq += v * v;
            }
            double rms = samples > 0 ? Math.Min(1.0, Math.Sqrt(sumSq / samples) * 4.0) : 0;
            OnChunk?.Invoke(buf, rms);
        }
        if (_recording)
            waveInAddBuffer(hwi, hdrPtr, (uint)Marshal.SizeOf<WAVEHDR>());
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (!_recording && _hWaveIn == IntPtr.Zero) return;
            _recording = false;
            if (_hWaveIn != IntPtr.Zero)
            {
                waveInReset(_hWaveIn);
                foreach (var (hdr, data, _) in _buffers)
                {
                    waveInUnprepareHeader(_hWaveIn, hdr, (uint)Marshal.SizeOf<WAVEHDR>());
                    Marshal.FreeHGlobal(data);
                    Marshal.FreeHGlobal(hdr);
                }
                _buffers.Clear();
                waveInClose(_hWaveIn);
                _hWaveIn = IntPtr.Zero;
            }
        }
    }

    public void Dispose() => Stop();
}

/// <summary>
/// Streaming PCM16 24 kHz mono playback for Live voice output via winmm.dll waveOut*.
/// </summary>
public sealed class VoicePlayer : IDisposable
{
    private const uint WAVE_FORMAT_PCM = 1;
    private const uint CALLBACK_FUNCTION = 0x00030000;
    private const uint WOM_DONE = 0x3BD;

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
        public nuint dwUser;
        public uint dwFlags;
        public uint dwLoops;
        public IntPtr lpNext;
        public nuint reserved;
    }

    private delegate void WaveOutProc(IntPtr hwo, uint uMsg, nuint dwInstance, nuint dwParam1, nuint dwParam2);

    [DllImport("winmm.dll")] private static extern int waveOutOpen(out IntPtr phwo, uint uDeviceID, ref WAVEFORMATEX pwfx, WaveOutProc dwCallback, nuint dwInstance, uint fdwOpen);
    [DllImport("winmm.dll")] private static extern int waveOutPrepareHeader(IntPtr hwo, IntPtr pwh, uint cbwh);
    [DllImport("winmm.dll")] private static extern int waveOutUnprepareHeader(IntPtr hwo, IntPtr pwh, uint cbwh);
    [DllImport("winmm.dll")] private static extern int waveOutWrite(IntPtr hwo, IntPtr pwh, uint cbwh);
    [DllImport("winmm.dll")] private static extern int waveOutReset(IntPtr hwo);
    [DllImport("winmm.dll")] private static extern int waveOutClose(IntPtr hwo);

    private IntPtr _hWaveOut;
    private WaveOutProc? _callback;
    private readonly object _gate = new();

    private void EnsureOpen(int sampleRate = 24000)
    {
        if (_hWaveOut != IntPtr.Zero) return;
        var fmt = new WAVEFORMATEX
        {
            wFormatTag = (ushort)WAVE_FORMAT_PCM,
            nChannels = 1,
            nSamplesPerSec = (uint)sampleRate,
            wBitsPerSample = 16,
            nBlockAlign = 2,
            nAvgBytesPerSec = (uint)(sampleRate * 2)
        };
        _callback = OnWaveOutDone;
        waveOutOpen(out _hWaveOut, unchecked((uint)-1), ref fmt, _callback, 0, CALLBACK_FUNCTION);
    }

    public void Play(byte[] pcm16)
    {
        if (pcm16.Length == 0) return;
        lock (_gate)
        {
            EnsureOpen();
            if (_hWaveOut == IntPtr.Zero) return;
            var dataPtr = Marshal.AllocHGlobal(pcm16.Length);
            Marshal.Copy(pcm16, 0, dataPtr, pcm16.Length);
            var hdrPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WAVEHDR>());
            var hdr = new WAVEHDR { lpData = dataPtr, dwBufferLength = (uint)pcm16.Length };
            Marshal.StructureToPtr(hdr, hdrPtr, false);
            waveOutPrepareHeader(_hWaveOut, hdrPtr, (uint)Marshal.SizeOf<WAVEHDR>());
            waveOutWrite(_hWaveOut, hdrPtr, (uint)Marshal.SizeOf<WAVEHDR>());
        }
    }

    private void OnWaveOutDone(IntPtr hwo, uint uMsg, nuint dwInstance, nuint dwParam1, nuint dwParam2)
    {
        if (uMsg != WOM_DONE) return;
        var hdrPtr = (IntPtr)dwParam1;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            lock (_gate)
            {
                if (_hWaveOut != IntPtr.Zero)
                    waveOutUnprepareHeader(_hWaveOut, hdrPtr, (uint)Marshal.SizeOf<WAVEHDR>());
            }
            var hdr = Marshal.PtrToStructure<WAVEHDR>(hdrPtr);
            if (hdr.lpData != IntPtr.Zero) Marshal.FreeHGlobal(hdr.lpData);
            Marshal.FreeHGlobal(hdrPtr);
        });
    }

    public void Flush()
    {
        lock (_gate)
        {
            if (_hWaveOut != IntPtr.Zero)
                waveOutReset(_hWaveOut);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_hWaveOut != IntPtr.Zero)
            {
                waveOutReset(_hWaveOut);
                waveOutClose(_hWaveOut);
                _hWaveOut = IntPtr.Zero;
            }
        }
    }
}
