using Cantibeam.Ai;
using Cantibeam.Core.Captions;
using Cantibeam.Core.Settings;

namespace Cantibeam.Tests;

public sealed class LiveCaptionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Speech_is_stored_as_a_16_bit_mono_wav_file()
    {
        short[] samples = [0, 1000, -1000, short.MaxValue];
        var wav = SpeechAudio.Wav(samples);
        Assert.Equal(44 + 8, wav.Length);
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal("WAVE", System.Text.Encoding.ASCII.GetString(wav, 8, 4));
        Assert.Equal(16000, BitConverter.ToInt32(wav, 24));
        Assert.Equal(1, BitConverter.ToInt16(wav, 22));
        Assert.Equal(8, BitConverter.ToInt32(wav, 40));
        Assert.Equal(1000, BitConverter.ToInt16(wav, 46));
        Assert.Equal(-1000, BitConverter.ToInt16(wav, 48));
    }

    [Fact]
    public void Quiet_recordings_count_as_silence()
    {
        Assert.Equal(0, SpeechAudio.Level([]));
        Assert.True(SpeechAudio.Level(new short[1600]) < SpeechAudio.SilenceLevel);
        Assert.True(SpeechAudio.Level([.. Enumerable.Range(0, 1600).Select(i => (short)(i % 2 == 0 ? 8000 : -8000))]) > SpeechAudio.SilenceLevel);
    }

    [Fact]
    public void Captions_keep_the_last_two_lines()
    {
        var lines = new CaptionLines(lineLength: 20);
        lines.Add("  ");
        lines.Add(null);
        Assert.Empty(lines.Lines);
        lines.Add("The Lord is my shepherd");
        Assert.Equal(["The Lord is my", "shepherd"], lines.Lines);
        lines.Add("I shall not want. He makes me lie down");
        Assert.Equal(2, lines.Lines.Count);
        Assert.Equal(["want. He makes me", "lie down"], lines.Lines);
        Assert.Equal(string.Join(Environment.NewLine, lines.Lines), lines.Text);
        lines.Clear();
        Assert.Equal(string.Empty, lines.Text);
    }

    [Fact]
    public async Task Speech_is_sent_to_the_transcription_endpoint()
    {
        using var server = new ScriptedAiServer((200, """{"text":" Good morning "}"""), (401, "{}"));
        var text = await AiClient.TranscribeAsync(server.OpenAi, SpeechAudio.Wav(new short[160]), "nl", null, Ct);
        Assert.Equal("Good morning", text);
        Assert.Contains("name=file; filename=speech.wav", server.Requests[0], StringComparison.Ordinal);
        Assert.Contains("whisper-1", server.Requests[0], StringComparison.Ordinal);
        Assert.Contains("name=language", server.Requests[0], StringComparison.Ordinal);
        await Assert.ThrowsAsync<AiException>(() => AiClient.TranscribeAsync(server.OpenAi, [], null, "my-model", Ct));
        Assert.DoesNotContain("name=language", server.Requests[1], StringComparison.Ordinal);
        Assert.Contains("my-model", server.Requests[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Only_services_with_speech_recognition_can_make_captions()
    {
        Assert.True(AiClient.CanTranscribe(AiProvider.OpenAI));
        Assert.True(AiClient.CanTranscribe(AiProvider.Mistral));
        Assert.True(AiClient.CanTranscribe(AiProvider.Custom));
        Assert.False(AiClient.CanTranscribe(AiProvider.Claude));
        Assert.False(AiClient.CanTranscribe(AiProvider.Gemini));
        Assert.Equal("gpt-4o-mini-transcribe", AiClient.DefaultTranscriptionModel(AiProvider.OpenAI));
        Assert.Equal("voxtral-mini-latest", AiClient.DefaultTranscriptionModel(AiProvider.Mistral));
        Assert.Equal("whisper-1", AiClient.DefaultTranscriptionModel(AiProvider.Custom));
        await Assert.ThrowsAsync<AiException>(() => AiClient.TranscribeAsync(new AiConfig(AiProvider.Claude, "k", "m", null), [], null, null, Ct));
        await Assert.ThrowsAsync<AiException>(() => AiClient.TranscribeAsync(new AiConfig(AiProvider.Custom, null, "m", null), [], null, null, Ct));
    }
}
