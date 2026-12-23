using System;
using System.IO;
using Silk.NET.SDL;

namespace SteamPluginManager.Helpers
{
    /// <summary>
    /// Low-latency persistent SDL2 audio feedback (~5.8ms buffer) for Big Picture Mode.
    /// </summary>
    public static unsafe class BigPictureSoundPlayer
    {
        private static readonly string PrefPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SteamPluginManager",
            "bigpicture_sound.txt");

        private static readonly byte[] MovePcm = BuildSweepTonePcm(520.0, 640.0, 32, 0.15);
        private static readonly byte[] ConfirmPcm = BuildDualTonePcm(660.0, 990.0, 85, 0.17);
        private static readonly byte[] BackPcm = BuildSweepTonePcm(480.0, 340.0, 65, 0.15);
        private static readonly byte[] EnterPcm = BuildBootChordPcm(380, 0.16);
        private static readonly object AudioLock = new();

        private static Sdl? _sdl;
        private static uint _deviceId;
        private static bool? _isMuted;

        public static bool IsMuted
        {
            get
            {
                if (_isMuted.HasValue) return _isMuted.Value;
                try
                {
                    if (File.Exists(PrefPath))
                    {
                        string raw = File.ReadAllText(PrefPath).Trim();
                        _isMuted = string.Equals(raw, "muted", StringComparison.OrdinalIgnoreCase);
                        return _isMuted.Value;
                    }
                }
                catch { }
                _isMuted = false;
                return false;
            }
            set
            {
                _isMuted = value;
                try
                {
                    string? dir = Path.GetDirectoryName(PrefPath);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    File.WriteAllText(PrefPath, value ? "muted" : "on");
                }
                catch { }
            }
        }

        public static void StartAudio()
        {
            lock (AudioLock)
            {
                if (_deviceId != 0)
                    return;

                try
                {
                    var sdl = Sdl.GetApi();
                    if (sdl.InitSubSystem(Sdl.InitAudio) != 0)
                        return;

                    var desired = new AudioSpec
                    {
                        Freq = 44100,
                        Format = (ushort)Sdl.AudioS16Lsb,
                        Channels = 1,
                        Samples = 256
                    };

                    AudioSpec obtained;
                    uint dev = sdl.OpenAudioDevice((byte*)null, 0, &desired, &obtained, 0);
                    if (dev == 0)
                    {
                        sdl.QuitSubSystem(Sdl.InitAudio);
                        return;
                    }

                    _sdl = sdl;
                    _deviceId = dev;
                    sdl.PauseAudioDevice(dev, 0);
                }
                catch
                {
                    _deviceId = 0;
                    _sdl = null;
                }
            }
        }

        public static void StopAudio()
        {
            lock (AudioLock)
            {
                if (_deviceId == 0 || _sdl == null)
                    return;

                try
                {
                    _sdl.ClearQueuedAudio(_deviceId);
                    _sdl.CloseAudioDevice(_deviceId);
                    _sdl.QuitSubSystem(Sdl.InitAudio);
                }
                catch { }
                finally
                {
                    _deviceId = 0;
                    _sdl = null;
                }
            }
        }

        public static void PlayMove() => QueuePcm(MovePcm);
        public static void PlayConfirm() => QueuePcm(ConfirmPcm);
        public static void PlayBack() => QueuePcm(BackPcm);
        public static void PlayEnterBigPicture() => QueuePcm(EnterPcm);

        private static void QueuePcm(byte[] pcmBytes)
        {
            if (IsMuted) return;

            lock (AudioLock)
            {
                if (_deviceId == 0 || _sdl == null)
                    return;

                try
                {
                    _sdl.ClearQueuedAudio(_deviceId);
                    fixed (byte* ptr = pcmBytes)
                    {
                        _sdl.QueueAudio(_deviceId, ptr, (uint)pcmBytes.Length);
                    }
                }
                catch { }
            }
        }

        private static byte[] BuildSweepTonePcm(double startHz, double endHz, int durationMs, double gain)
        {
            const int sampleRate = 44100;
            int sampleCount = sampleRate * durationMs / 1000;
            double phase = 0;
            return EncodePcm16Mono(sampleRate, sampleCount, i =>
            {
                double t = (double)i / sampleCount;
                double freq = startHz + (endHz - startHz) * t;
                phase += 2.0 * Math.PI * freq / sampleRate;
                double attack = Math.Min(1.0, t / 0.12);
                double decay = Math.Exp(-4.8 * t);
                return Math.Sin(phase) * attack * decay * gain;
            });
        }

        private static byte[] BuildDualTonePcm(double hz1, double hz2, int durationMs, double gain)
        {
            const int sampleRate = 44100;
            int sampleCount = sampleRate * durationMs / 1000;
            return EncodePcm16Mono(sampleRate, sampleCount, i =>
            {
                double t = (double)i / sampleCount;
                double secs = (double)i / sampleRate;
                double attack = Math.Min(1.0, t / 0.08);
                double decay = Math.Exp(-4.2 * t);
                double wave = 0.65 * Math.Sin(2.0 * Math.PI * hz1 * secs) + 0.35 * Math.Sin(2.0 * Math.PI * hz2 * secs);
                return wave * attack * decay * gain;
            });
        }

        private static byte[] BuildBootChordPcm(int durationMs, double gain)
        {
            const int sampleRate = 44100;
            int sampleCount = sampleRate * durationMs / 1000;
            return EncodePcm16Mono(sampleRate, sampleCount, i =>
            {
                double t = (double)i / sampleCount;
                double secs = (double)i / sampleRate;
                double attack = Math.Min(1.0, t / 0.14);
                double decay = Math.Exp(-3.4 * Math.Max(0.0, t - 0.14));
                double wave = 0.50 * Math.Sin(2.0 * Math.PI * 261.63 * secs)
                            + 0.32 * Math.Sin(2.0 * Math.PI * 392.00 * secs)
                            + 0.18 * Math.Sin(2.0 * Math.PI * 523.25 * secs);
                return wave * attack * decay * gain;
            });
        }

        private static byte[] EncodePcm16Mono(int sampleRate, int sampleCount, Func<int, double> sampleAt)
        {
            byte[] buffer = new byte[sampleCount * 2];
            for (int i = 0; i < sampleCount; i++)
            {
                double clamped = Math.Clamp(sampleAt(i), -1.0, 1.0);
                short sample = (short)(clamped * short.MaxValue);
                buffer[i * 2] = (byte)(sample & 0xFF);
                buffer[i * 2 + 1] = (byte)((sample >> 8) & 0xFF);
            }
            return buffer;
        }
    }
}
