using System.IO.Compression;
using System.Net;
using System.Net.Http;
using HAICtor.Core.Speech;
using Xunit;

namespace HAICtor.Tests;

public sealed class SpeechFilesTests
{
    private static readonly PiperVoice Siwis = SpeechFiles.Voices[0];

    [Fact]
    public void Voice_assets_follow_the_piper_voices_layout()
    {
        Assert.Equal(
            [
                "https://huggingface.co/rhasspy/piper-voices/resolve/v1.0.0/fr/fr_FR/siwis/medium/fr_FR-siwis-medium.onnx",
                "https://huggingface.co/rhasspy/piper-voices/resolve/v1.0.0/fr/fr_FR/siwis/medium/fr_FR-siwis-medium.onnx.json",
            ],
            Siwis.Assets.Select(asset => asset.Url.AbsoluteUri));
        Assert.Equal(Path.Combine("voices", "fr_FR-siwis-medium.onnx"), Siwis.Assets[0].RelativePath);
    }

    [Fact]
    public void Unknown_voice_falls_back_to_a_voice_of_the_interface_language()
    {
        Assert.Equal("fr_FR-tom-medium", SpeechFiles.VoiceFor("fr_FR-tom-medium").Name);
        Assert.Contains(SpeechFiles.VoiceFor("inconnue"), SpeechFiles.Voices);
    }

    [Fact]
    public void Only_missing_files_are_downloaded()
    {
        using var temp = new TempDirectory();
        var files = new SpeechFiles(temp.Path);
        Assert.Equal(3, files.MissingPiper(Siwis).Count);
        Assert.Equal(2, files.MissingVosk(true).Count);

        Directory.CreateDirectory(Path.GetDirectoryName(files.PiperExe)!);
        File.WriteAllText(files.PiperExe, "");
        Directory.CreateDirectory(Path.GetDirectoryName(files.VoiceModel(Siwis))!);
        File.WriteAllText(files.VoiceModel(Siwis), "");
        Assert.Equal([Siwis.Assets[1]], files.MissingPiper(Siwis));
        Assert.False(files.HasPiper(Siwis));
        File.WriteAllText(files.VoiceModel(Siwis) + ".json", "");
        Assert.True(files.HasPiper(Siwis));

        Directory.CreateDirectory(files.VoskModel(true));
        Assert.Equal(SpeechFiles.VoskUrl, Assert.Single(files.MissingVosk(true)).Url.AbsoluteUri);
        Assert.Equal(2, files.MissingVosk(false).Count);
    }

    [Fact]
    public async Task Install_saves_files_extracts_archives_and_reports_progress()
    {
        using var temp = new TempDirectory();
        var files = new SpeechFiles(temp.Path);
        var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var writer = new StreamWriter(archive.CreateEntry("piper/piper.exe").Open());
            writer.Write("exe");
        }
        var handler = new FakeHttpHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = request.RequestUri!.AbsolutePath.EndsWith(".zip")
                ? new ByteArrayContent(zip.ToArray())
                : new StringContent("voix"),
        });
        List<double> progress = [];

        await files.InstallAsync(new HttpClient(handler), files.MissingPiper(Siwis), new SyncProgress(progress.Add));

        Assert.True(files.HasPiper(Siwis));
        Assert.Equal("exe", File.ReadAllText(files.PiperExe));
        Assert.Empty(Directory.GetFiles(temp.Path, "*.zip"));
        Assert.Empty(Directory.GetFiles(temp.Path, "*.part", SearchOption.AllDirectories));
        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal(1, progress[^1]);
        Assert.Equal(progress.Order(), progress);
    }

    [Fact]
    public void Volume_scales_the_samples_of_the_data_chunk()
    {
        var wave = Wave(1000, -2000, short.MaxValue);
        WaveVolume.Apply(wave, 50);
        Assert.Equal([500, -1000, 16384], Samples(wave));
        Assert.Equal(Wave(0, 0, 0)[..44], wave[..44]);

        var full = Wave(1000);
        WaveVolume.Apply(full, 100);
        Assert.Equal([1000], Samples(full));
    }

    private static byte[] Wave(params short[] samples)
    {
        var stream = new MemoryStream();
        var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8);
        writer.Write(36 + samples.Length * 2);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(22050);
        writer.Write(44100);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(samples.Length * 2);
        foreach (var sample in samples)
            writer.Write(sample);
        return stream.ToArray();
    }

    private static short[] Samples(byte[] wave) =>
        [.. Enumerable.Range(0, (wave.Length - 44) / 2).Select(i => BitConverter.ToInt16(wave, 44 + i * 2))];

    /// <summary>Progression rapportée tout de suite, sans contexte de synchronisation.</summary>
    private sealed class SyncProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
