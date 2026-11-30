// A stand-in for Discord in tests: holds a real audio session that plays
// silence on the default playback device, so a test watcher has something to
// mute and no test ever touches Discord.
//
// Windows names a session after its process, so build this as
// DsmAudioProbe.exe and put "app = DsmAudioProbe" in the test's settings.txt:
//   csc /nologo /target:exe /platform:x64 /out:DsmAudioProbe.exe tools\AudioProbe.cs
//
//   DsmAudioProbe.exe             Play silence until the process is ended.
//   DsmAudioProbe.exe <seconds>   Play silence that long, then exit.
//
// It prints "playing" once the session exists. --list of the copy under test
// shows the session, the device it is on and whether it is muted.

using System;
using System.Runtime.InteropServices;
using System.Threading;

internal static class AudioProbe
{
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

    [DllImport("winmm.dll")]
    private static extern int waveOutOpen(out IntPtr device, uint deviceId, ref WAVEFORMATEX format, IntPtr callback, IntPtr instance, uint flags);

    [DllImport("winmm.dll")]
    private static extern int waveOutPrepareHeader(IntPtr device, IntPtr header, int size);

    [DllImport("winmm.dll")]
    private static extern int waveOutWrite(IntPtr device, IntPtr header, int size);

    [DllImport("winmm.dll")]
    private static extern int waveOutReset(IntPtr device);

    [DllImport("winmm.dll")]
    private static extern int waveOutClose(IntPtr device);

    private static int Main(string[] args)
    {
        int seconds = args.Length > 0 ? int.Parse(args[0]) : -1;

        WAVEFORMATEX format = new WAVEFORMATEX();
        format.wFormatTag = 1; // PCM
        format.nChannels = 2;
        format.nSamplesPerSec = 48000;
        format.wBitsPerSample = 16;
        format.nBlockAlign = 4;
        format.nAvgBytesPerSec = 48000 * 4;

        IntPtr device;
        // 0xFFFFFFFF = WAVE_MAPPER, the default playback device
        int error = waveOutOpen(out device, 0xFFFFFFFF, ref format, IntPtr.Zero, IntPtr.Zero, 0);
        if (error != 0)
        {
            Console.Error.WriteLine("waveOutOpen failed with " + error);
            return 1;
        }

        // One second of zeros, played over and over.
        int length = (int)format.nAvgBytesPerSec;
        IntPtr samples = Marshal.AllocHGlobal(length);
        for (int i = 0; i < length; i += 4) Marshal.WriteInt32(samples, i, 0);

        WAVEHDR header = new WAVEHDR();
        header.lpData = samples;
        header.dwBufferLength = (uint)length;
        header.dwFlags = 4 | 8; // WHDR_BEGINLOOP | WHDR_ENDLOOP
        header.dwLoops = 0xFFFFFFFF;
        int size = Marshal.SizeOf(typeof(WAVEHDR));
        IntPtr unmanaged = Marshal.AllocHGlobal(size);
        Marshal.StructureToPtr(header, unmanaged, false);

        error = waveOutPrepareHeader(device, unmanaged, size);
        if (error == 0) error = waveOutWrite(device, unmanaged, size);
        if (error != 0)
        {
            Console.Error.WriteLine("Playing failed with " + error);
            return 1;
        }
        Console.WriteLine("playing");

        Thread.Sleep(seconds < 0 ? Timeout.Infinite : seconds * 1000);
        waveOutReset(device);
        waveOutClose(device);
        return 0;
    }
}
