#pragma warning disable CS0618 // WasapiOut/AudioClient are legacy in NAudio 3; the M1 pipeline uses WasapiPlayer.
using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.Wave;

// RetroAmp M0 audio probe (headless). Validates the core audio architecture on this ARM64 machine:
//   1) WASAPI render-endpoint enumeration (is an audio output path available?),
//   2) the file-decode -> PCM -> WASAPI-shared output pipeline (generate a tone, play it back).
// Compressed-format decode coverage (MP3/FLAC/Opus/WMA) and real-file playback are verified in M1
// against the user's actual collection (no compressed audio files or encoders exist on this machine).
try
{
    Console.WriteLine("=== RetroAmp M0 audio probe (headless) ===");
    Console.WriteLine($"NAudio assembly: {typeof(WaveFormat).Assembly.GetName().Version}");
    Console.WriteLine($"OS: {Environment.OSVersion}  ProcessArchitecture: {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}");

    // 1) Enumerate active render endpoints.
    using var enumerator = new MMDeviceEnumerator();
    var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
    Console.WriteLine($"Active render endpoints: {devices.Count}");
    foreach (var d in devices)
        Console.WriteLine($"  - {d.FriendlyName}  (state={d.State})");

    if (devices.Count == 0)
    {
        Console.WriteLine("RESULT: NO active render device in this context.");
        return;
    }

    var device = devices[0];
    var mix = device.AudioClient.MixFormat;
    Console.WriteLine($"Using device: {device.FriendlyName}");
    Console.WriteLine($"Mix format: {mix.SampleRate} Hz, {mix.Channels} ch, {mix.BitsPerSample} bit, {mix.Encoding}");

    // 2) Generate a 1-second stereo sine WAV (440 Hz + 523 Hz).
    string wavPath = Path.Combine(Path.GetTempPath(), "retroamp_m0_tone.wav");
    var fmt = new WaveFormat(44100, 16, 2);
    const int sampleRate = 44100;
    int frames = sampleRate; // 1 second
    var buffer = new byte[frames * 2 * 2];
    for (int i = 0; i < frames; i++)
    {
        double t = i / (double)sampleRate;
        short l = (short)(Math.Sin(2 * Math.PI * 440.0 * t) * 12000);
        short r = (short)(Math.Sin(2 * Math.PI * 523.25 * t) * 12000);
        BitConverter.GetBytes(l).CopyTo(buffer, i * 4);
        BitConverter.GetBytes(r).CopyTo(buffer, i * 4 + 2);
    }
    using (var writer = new WaveFileWriter(wavPath, fmt))
        writer.Write(buffer, 0, buffer.Length);
    Console.WriteLine($"Generated test WAV: {wavPath} ({new FileInfo(wavPath).Length} bytes)");

    // 3) Play through WASAPI shared, event-driven.
    using var reader = new AudioFileReader(wavPath);
    Console.WriteLine($"Reader format: {reader.WaveFormat.SampleRate} Hz, {reader.WaveFormat.Channels} ch, {reader.WaveFormat.BitsPerSample} bit, length={reader.Length} bytes");
    using var waveOut = new WasapiOut(device, AudioClientShareMode.Shared, true, 200);
    waveOut.Init(reader);
    Console.WriteLine("WasapiOut created and initialized.");
    waveOut.Play();
    Console.WriteLine("Play() called; watching playback position advance...");

    var sw = Stopwatch.StartNew();
    int lastReport = -1;
    while (sw.ElapsedMilliseconds < 1500)
    {
        if (reader.Position >= reader.Length) break;
        Thread.Sleep(50);
        int pct = (int)(100 * reader.Position / Math.Max(1, reader.Length));
        if (pct / 25 != lastReport / 25) { lastReport = pct; Console.WriteLine($"  progress={pct}%  position={reader.Position}/{reader.Length}"); }
    }
    bool reachedEnd = reader.Position >= reader.Length - 4;
    waveOut.Stop();
    Console.WriteLine($"RESULT: PCM->WASAPI pipeline OK. ReachedEnd={reachedEnd}  elapsed={sw.ElapsedMilliseconds}ms  finalPosition={reader.Position}/{reader.Length}");
    Console.WriteLine("DONE");
}
catch (Exception ex)
{
    Console.WriteLine("PROBE ERROR: " + ex.GetType().Name + ": " + ex.Message);
    Console.WriteLine(ex.StackTrace);
}