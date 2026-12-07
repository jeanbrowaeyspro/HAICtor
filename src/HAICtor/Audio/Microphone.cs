using System.Runtime.InteropServices;
using HAICtor.Core.Diagnostics;

namespace HAICtor.Audio;

/// <summary>
/// Écoute du micro par défaut de Windows (waveIn), en PCM 16 bits mono 16 kHz, par blocs de 100 ms remis sur un fil à
/// part. Le micro reste partagé : la dictée de Claude Code peut l'ouvrir en même temps.
/// </summary>
internal sealed class Microphone : IDisposable
{
    public const int SampleRate = 16000;

    private const int BlockBytes = SampleRate * 2 / 10;
    private const int BlockCount = 4;
    private const uint WaveMapper = uint.MaxValue;
    private const uint CallbackEvent = 0x50000;
    private const int DoneFlag = 1;

    private static readonly int HeaderSize = Marshal.SizeOf<WaveHeader>();
    private static readonly int FlagsOffset = (int)Marshal.OffsetOf<WaveHeader>(nameof(WaveHeader.Flags));
    private static readonly int RecordedOffset = (int)Marshal.OffsetOf<WaveHeader>(nameof(WaveHeader.BytesRecorded));

    private readonly Action<byte[]> _captured;
    private readonly AutoResetEvent _ready = new(false);
    private readonly IntPtr[] _headers = new IntPtr[BlockCount];
    private readonly Thread _thread;
    private IntPtr _device;
    private volatile bool _stopping;

    /// <param name="captured">Bloc de son reçu, appelé sur le fil de l'écoute.</param>
    private Microphone(Action<byte[]> captured)
    {
        _captured = captured;
        _thread = new Thread(Run) { IsBackground = true, Name = "HAICtor micro" };
    }

    /// <summary>Ouvre le micro et commence l'écoute ; null si Windows le refuse (aucun micro, accès refusé).</summary>
    public static Microphone? Open(Action<byte[]> captured)
    {
        var microphone = new Microphone(captured);
        if (microphone.Start())
            return microphone;
        microphone.Dispose();
        return null;
    }

    private bool Start()
    {
        var format = new WaveFormat
        {
            FormatTag = 1,
            Channels = 1,
            SamplesPerSec = SampleRate,
            AvgBytesPerSec = SampleRate * 2,
            BlockAlign = 2,
            BitsPerSample = 16,
        };
        var result = waveInOpen(out _device, WaveMapper, ref format, _ready.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, CallbackEvent);
        if (result != 0)
        {
            Log.Info($"Mot clé : micro non ouvert (waveInOpen {result}).");
            _device = IntPtr.Zero;
            return false;
        }
        for (var index = 0; index < BlockCount; index++)
        {
            var header = new WaveHeader { Data = Marshal.AllocHGlobal(BlockBytes), BufferLength = BlockBytes };
            _headers[index] = Marshal.AllocHGlobal(HeaderSize);
            Marshal.StructureToPtr(header, _headers[index], false);
            waveInPrepareHeader(_device, _headers[index], HeaderSize);
            waveInAddBuffer(_device, _headers[index], HeaderSize);
        }
        _thread.Start();
        return waveInStart(_device) == 0;
    }

    private void Run()
    {
        while (!_stopping)
        {
            _ready.WaitOne(200);
            foreach (var header in _headers)
            {
                if (_stopping || (Marshal.ReadInt32(header, FlagsOffset) & DoneFlag) == 0)
                    continue;
                var recorded = Marshal.ReadInt32(header, RecordedOffset);
                var block = new byte[recorded];
                Marshal.Copy(Marshal.ReadIntPtr(header), block, 0, recorded);
                waveInAddBuffer(_device, header, HeaderSize);
                try
                {
                    _captured(block);
                }
                catch (Exception exception)
                {
                    Log.Error("Mot clé : traitement du son en échec", exception);
                }
            }
        }
    }

    public void Dispose()
    {
        _stopping = true;
        if (_thread.IsAlive)
            _thread.Join();
        if (_device != IntPtr.Zero)
        {
            waveInReset(_device);
            foreach (var header in _headers.Where(header => header != IntPtr.Zero))
                waveInUnprepareHeader(_device, header, HeaderSize);
            waveInClose(_device);
            _device = IntPtr.Zero;
        }
        for (var index = 0; index < BlockCount; index++)
        {
            if (_headers[index] == IntPtr.Zero)
                continue;
            Marshal.FreeHGlobal(Marshal.ReadIntPtr(_headers[index]));
            Marshal.FreeHGlobal(_headers[index]);
            _headers[index] = IntPtr.Zero;
        }
        _ready.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveFormat
    {
        public ushort FormatTag;
        public ushort Channels;
        public uint SamplesPerSec;
        public uint AvgBytesPerSec;
        public ushort BlockAlign;
        public ushort BitsPerSample;
        public ushort Size;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHeader
    {
        public IntPtr Data;
        public uint BufferLength;
        public uint BytesRecorded;
        public IntPtr User;
        public uint Flags;
        public uint Loops;
        public IntPtr Next;
        public IntPtr Reserved;
    }

    [DllImport("winmm.dll")]
    private static extern int waveInOpen(out IntPtr device, uint deviceId, ref WaveFormat format, IntPtr callback, IntPtr instance, uint flags);

    [DllImport("winmm.dll")]
    private static extern int waveInPrepareHeader(IntPtr device, IntPtr header, int size);

    [DllImport("winmm.dll")]
    private static extern int waveInUnprepareHeader(IntPtr device, IntPtr header, int size);

    [DllImport("winmm.dll")]
    private static extern int waveInAddBuffer(IntPtr device, IntPtr header, int size);

    [DllImport("winmm.dll")]
    private static extern int waveInStart(IntPtr device);

    [DllImport("winmm.dll")]
    private static extern int waveInReset(IntPtr device);

    [DllImport("winmm.dll")]
    private static extern int waveInClose(IntPtr device);
}
