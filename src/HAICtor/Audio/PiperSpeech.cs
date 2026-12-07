using System.Diagnostics;
using System.IO;
using System.Media;
using System.Text;
using System.Windows.Threading;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Speech;

namespace HAICtor.Audio;

/// <summary>
/// Lecture à voix haute par Piper (synthèse locale, sans réseau) : piper.exe lancé caché reçoit le texte, écrit un WAV,
/// lu au volume réglé. Sans Piper ou sans voix, rien n'est lu.
/// </summary>
internal sealed class PiperSpeech(SpeechFiles files, Func<PiperVoice> voice, Func<int> volume, Dispatcher dispatcher) : ISpeech
{
    private static readonly TimeSpan SynthesisTimeout = TimeSpan.FromSeconds(30);

    public void Speak(string text, Action done)
    {
        var chosen = voice();
        var level = volume();
        Task.Run(() => Play(text, chosen, level)).ContinueWith(_ => dispatcher.BeginInvoke(done), TaskScheduler.Default);
    }

    private void Play(string text, PiperVoice chosen, int level)
    {
        try
        {
            if (Synthesize(text, chosen) is not { } wave)
                return;
            using var player = new SoundPlayer(new MemoryStream(WaveVolume.Apply(wave, level)));
            player.PlaySync();
        }
        catch (Exception exception)
        {
            Log.Error("Annonce vocale en échec", exception);
        }
    }

    /// <summary>WAV du texte, null si Piper ou la voix manque ou si la synthèse échoue.</summary>
    internal byte[]? Synthesize(string text, PiperVoice chosen)
    {
        if (!files.HasPiper(chosen))
        {
            Log.Info($"Annonce vocale non lue : Piper ou la voix {chosen.Name} n'est pas installé.");
            return null;
        }
        var output = Path.Combine(Path.GetTempPath(), $"HAICtor-annonce-{Guid.NewGuid():N}.wav");
        try
        {
            var start = new ProcessStartInfo(files.PiperExe)
            {
                ArgumentList = { "--model", files.VoiceModel(chosen), "--output_file", output, "--quiet" },
                WorkingDirectory = Path.GetDirectoryName(files.PiperExe)!,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false),
            };
            using var process = Process.Start(start)!;
            var errors = process.StandardError.ReadToEndAsync();
            process.StandardInput.WriteLine(text.ReplaceLineEndings(" "));
            process.StandardInput.Close();
            if (!process.WaitForExit(SynthesisTimeout))
            {
                process.Kill(entireProcessTree: true);
                Log.Info("Annonce vocale abandonnée : Piper n'a pas répondu.");
                return null;
            }
            if (process.ExitCode != 0 || !File.Exists(output))
            {
                Log.Info($"Annonce vocale en échec : Piper a rendu {process.ExitCode}. {errors.Result.Trim()}");
                return null;
            }
            return File.ReadAllBytes(output);
        }
        finally
        {
            File.Delete(output);
        }
    }
}
