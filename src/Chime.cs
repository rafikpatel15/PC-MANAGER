// PC Manager - the download chimes: a soft two-note bell when a download finishes, a low falling
// tone when one fails. Made in code (no sound files), once, and played without waiting.

using System;
using System.IO;
using System.Media;

namespace PCManager
{
    static class Chime
    {
        const int Rate = 44100;
        static byte[] done, failed;
        static SoundPlayer player;
        static long lastPlayed = -100000;

        /// A download finished: rising bell notes (A5, then E6).
        public static void Done() { Play(ref done, () => Notes(new[] { 880.0, 1318.5 }, 0.13, 0.38, true)); }

        /// A download failed: two quiet falling notes (E4, then C4).
        public static void Failed() { Play(ref failed, () => Notes(new[] { 329.6, 261.6 }, 0.16, 0.22, false)); }

        // Several downloads finishing together get one chime, not a pile of them.
        static void Play(ref byte[] wav, Func<byte[]> make)
        {
            if (Environment.TickCount - lastPlayed < 1500) return;
            lastPlayed = Environment.TickCount;
            try
            {
                if (wav == null) wav = make();
                if (player != null) player.Dispose();
                player = new SoundPlayer(new MemoryStream(wav));
                player.Play(); // on its own thread
            }
            catch (Exception logEx) { Log.Error(logEx); } // no sound device: stay quiet
        }

        // Each note starts step seconds after the last and fades with time constant tau. A bell adds a
        // faint inharmonic partial (2.76x) and an octave, which is what makes it ring rather than beep.
        static byte[] Notes(double[] freqs, double step, double tau, bool bell)
        {
            double length = step * (freqs.Length - 1) + tau * 5;
            int n = (int)(length * Rate);
            var mix = new double[n];
            for (int i = 0; i < freqs.Length; i++)
            {
                int start = (int)(i * step * Rate);
                double f = freqs[i];
                for (int s = start; s < n; s++)
                {
                    double t = (s - start) / (double)Rate;
                    double env = Math.Min(1, t / 0.004) * Math.Exp(-t / tau); // a 4 ms attack, then the fade
                    double v = Math.Sin(2 * Math.PI * f * t);
                    if (bell)
                        v += 0.28 * Math.Sin(2 * Math.PI * f * 2 * t) * Math.Exp(-t / (tau * 0.6))
                           + 0.12 * Math.Sin(2 * Math.PI * f * 2.76 * t) * Math.Exp(-t / (tau * 0.4));
                    mix[s] += v * env;
                }
            }
            double peak = 0;
            foreach (var v in mix) peak = Math.Max(peak, Math.Abs(v));
            double gain = peak > 0 ? 0.35 / peak : 0; // gentle: about a third of full scale

            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            w.Write(new[] { (byte)'R', (byte)'I', (byte)'F', (byte)'F' }); w.Write(36 + n * 2);
            w.Write(new[] { (byte)'W', (byte)'A', (byte)'V', (byte)'E' });
            w.Write(new[] { (byte)'f', (byte)'m', (byte)'t', (byte)' ' }); w.Write(16); w.Write((short)1); w.Write((short)1);
            w.Write(Rate); w.Write(Rate * 2); w.Write((short)2); w.Write((short)16);
            w.Write(new[] { (byte)'d', (byte)'a', (byte)'t', (byte)'a' }); w.Write(n * 2);
            foreach (var v in mix) w.Write((short)Math.Round(v * gain * 32767));
            w.Flush();
            return ms.ToArray();
        }
    }
}
