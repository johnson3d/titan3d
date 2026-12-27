using System;
using System.Collections.Generic;
using System.IO;
using EngineNS.Audio;
using NUnit.Framework;

namespace EngineNS.Tests.Audio;

[TestFixture]
public class AudioCoreTests
{
    static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "titan_audio_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    static TtPcmData MakeMono(float value, int frames, int sampleRate = 48000)
    {
        var samples = new float[frames];
        for (int i = 0; i < frames; ++i)
            samples[i] = value;
        return new TtPcmData(sampleRate, 1, samples);
    }

    /// <summary>渲染一段并返回双声道峰值</summary>
    static float RenderPeak(TtAudioMixer mixer, int frames)
    {
        var buf = new float[frames * TtAudioMixer.OutputChannels];
        mixer.RenderToBuffer(buf, frames);
        float peak = 0.0f;
        for (int i = 0; i < buf.Length; ++i)
        {
            var a = System.Math.Abs(buf[i]);
            if (a > peak)
                peak = a;
        }
        return peak;
    }

    /// <summary>跳过默认 3ms attack, 进入稳态后渲染一小段并返回首帧左右采样</summary>
    static (float L, float R) RenderSteady(TtAudioMixer mixer, float[] pcm, TtAudioPlayDesc desc = null, int steadyFrames = 256)
    {
        mixer.RenderToBuffer(new float[1024 * TtAudioMixer.OutputChannels], 1024);
        var buf = new float[steadyFrames * TtAudioMixer.OutputChannels];
        mixer.RenderToBuffer(buf, steadyFrames);
        return (buf[0], buf[1]);
    }

    #region TtAudioDecoder
    [Test]
    public void IsSupportedSourceExt_AcceptsKnownFormatsWithOrWithoutDot()
    {
        Assert.Multiple(() =>
        {
            Assert.That(TtAudioDecoder.IsSupportedSourceExt("wav"), Is.True);
            Assert.That(TtAudioDecoder.IsSupportedSourceExt(".OGG"), Is.True);
            Assert.That(TtAudioDecoder.IsSupportedSourceExt("mp3"), Is.True);
            Assert.That(TtAudioDecoder.IsSupportedSourceExt(".flac"), Is.True);
            Assert.That(TtAudioDecoder.IsSupportedSourceExt("txt"), Is.False);
            Assert.That(TtAudioDecoder.IsSupportedSourceExt(""), Is.False);
            Assert.That(TtAudioDecoder.IsSupportedSourceExt(null), Is.False);
        });
    }

    [Test]
    public void WriteWav_DecodeWav_RoundTrips16BitStereo()
    {
        var dir = TempDir();
        try
        {
            var path = Path.Combine(dir, "roundtrip.wav");
            var pcm = new TtPcmData(44100, 2, new float[] { 0.0f, 0.25f, -0.5f, 0.75f, 1.0f, -1.0f });
            TtAudioDecoder.WriteWav(path, pcm, 16);

            var decoded = TtAudioDecoder.DecodeWav(path);
            Assert.That(decoded, Is.Not.Null);
            Assert.That(decoded.SampleRate, Is.EqualTo(44100));
            Assert.That(decoded.Channels, Is.EqualTo(2));
            Assert.That(decoded.FrameCount, Is.EqualTo(3));
            for (int i = 0; i < pcm.Samples.Length; ++i)
                Assert.That(decoded.Samples[i], Is.EqualTo(pcm.Samples[i]).Within(1e-4f));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public void WriteWav_DecodeWav_RoundTrips8And24And32Bit()
    {
        var dir = TempDir();
        try
        {
            var pcm = new TtPcmData(48000, 1, new float[] { 0.0f, 0.5f, -0.5f, 0.75f });

            var path8 = Path.Combine(dir, "b8.wav");
            TtAudioDecoder.WriteWav(path8, pcm, 8);
            var d8 = TtAudioDecoder.DecodeWav(path8);
            Assert.That(d8, Is.Not.Null);
            Assert.That(d8.FrameCount, Is.EqualTo(4));
            for (int i = 0; i < pcm.Samples.Length; ++i)
                Assert.That(d8.Samples[i], Is.EqualTo(pcm.Samples[i]).Within(0.01f), $"8bit sample {i}");

            var path24 = Path.Combine(dir, "b24.wav");
            TtAudioDecoder.WriteWav(path24, pcm, 24);
            var d24 = TtAudioDecoder.DecodeWav(path24);
            Assert.That(d24, Is.Not.Null);
            for (int i = 0; i < pcm.Samples.Length; ++i)
                Assert.That(d24.Samples[i], Is.EqualTo(pcm.Samples[i]).Within(1e-5f), $"24bit sample {i}");

            var path32 = Path.Combine(dir, "b32.wav");
            TtAudioDecoder.WriteWav(path32, pcm, 32);
            var d32 = TtAudioDecoder.DecodeWav(path32);
            Assert.That(d32, Is.Not.Null);
            for (int i = 0; i < pcm.Samples.Length; ++i)
                Assert.That(d32.Samples[i], Is.EqualTo(pcm.Samples[i]).Within(1e-6f), $"32bit sample {i}");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public void DetectFormat_UsesExtensionAndFallsBackToHeader()
    {
        var dir = TempDir();
        try
        {
            Assert.That(TtAudioDecoder.DetectFormat("a/b/c.wav"), Is.EqualTo(EAudioFileFormat.Wav));
            Assert.That(TtAudioDecoder.DetectFormat("a/b/c.OGG"), Is.EqualTo(EAudioFileFormat.Ogg));
            Assert.That(TtAudioDecoder.DetectFormat("a/b/c.mp3"), Is.EqualTo(EAudioFileFormat.Mp3));
            Assert.That(TtAudioDecoder.DetectFormat("a/b/c.flac"), Is.EqualTo(EAudioFileFormat.Flac));
            Assert.That(TtAudioDecoder.DetectFormat(""), Is.EqualTo(EAudioFileFormat.Unknown));

            // 扩展名不对时按 RIFF 头识别
            var path = Path.Combine(dir, "noext.bin");
            TtAudioDecoder.WriteWav(path, MakeMono(0.25f, 8, 48000), 16);
            Assert.That(TtAudioDecoder.DetectFormat(path), Is.EqualTo(EAudioFileFormat.Wav));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public void DecodeFile_ValidWav_DownmixesToStereoAndMissingReturnsNull()
    {
        var dir = TempDir();
        try
        {
            var path = Path.Combine(dir, "six.wav");
            var samples = new float[6 * 4];
            for (int i = 0; i < samples.Length; ++i)
                samples[i] = 0.1f * (i % 6 + 1);
            TtAudioDecoder.WriteWav(path, new TtPcmData(48000, 6, samples), 16);

            var decoded = TtAudioDecoder.DecodeFile(path, out long loopStart, out long loopEnd);
            Assert.That(decoded, Is.Not.Null);
            Assert.That(decoded.Channels, Is.EqualTo(2));
            Assert.That(decoded.FrameCount, Is.EqualTo(4));
            Assert.That(loopStart, Is.EqualTo(0));
            Assert.That(loopEnd, Is.EqualTo(0));

            Assert.That(TtAudioDecoder.DecodeFile(Path.Combine(dir, "missing.wav")), Is.Null);
            var garbage = Path.Combine(dir, "garbage.wav");
            File.WriteAllBytes(garbage, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });
            Assert.That(TtAudioDecoder.DecodeFile(garbage), Is.Null);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
    #endregion TtAudioDecoder

    #region TtPcmData
    [Test]
    public void ApplyGain_ClampsToUnitRange()
    {
        var pcm = new TtPcmData(48000, 1, new float[] { 0.5f, -0.5f, 0.2f });
        pcm.ApplyGain(3.0f);
        Assert.That(pcm.Samples, Is.EqualTo(new[] { 1.0f, -1.0f, 0.6f }).Within(1e-5f));
    }

    [Test]
    public void Normalize_ScalesPeakToTargetAndIgnoresSilence()
    {
        var pcm = new TtPcmData(48000, 1, new float[] { 0.25f, -0.5f });
        pcm.Normalize(0.99f);
        Assert.That(pcm.GetPeak(), Is.EqualTo(0.99f).Within(1e-4f));
        Assert.That(pcm.Samples[0], Is.EqualTo(0.495f).Within(1e-4f));
        Assert.That(pcm.Samples[1], Is.EqualTo(-0.99f).Within(1e-4f));

        var silent = new TtPcmData(48000, 1, new float[] { 0.0f, 0.0f });
        silent.Normalize();
        Assert.That(silent.GetPeak(), Is.EqualTo(0.0f));
    }

    [Test]
    public void FadeInAndFadeOut_ApplyLinearRamp()
    {
        var pcmIn = new TtPcmData(48000, 1, new float[] { 1, 1, 1, 1 });
        pcmIn.FadeIn(4);
        Assert.That(pcmIn.Samples, Is.EqualTo(new[] { 0.0f, 0.25f, 0.5f, 0.75f }).Within(1e-6f));

        var pcmOut = new TtPcmData(48000, 1, new float[] { 1, 1, 1, 1 });
        pcmOut.FadeOut(4);
        Assert.That(pcmOut.Samples, Is.EqualTo(new[] { 0.75f, 0.5f, 0.25f, 0.0f }).Within(1e-6f));
    }

    [Test]
    public void Slice_ClampsRangeAndCopiesFrames()
    {
        var pcm = new TtPcmData(48000, 1, new float[] { 0, 1, 2, 3, 4 });
        var sub = pcm.Slice(1, 4);
        Assert.That(sub.Samples, Is.EqualTo(new float[] { 1, 2, 3 }));
        Assert.That(pcm.Slice(-5, 100).Samples, Is.EqualTo(new float[] { 0, 1, 2, 3, 4 }));
        Assert.That(pcm.Slice(3, 1).FrameCount, Is.EqualTo(0));
    }

    [Test]
    public void ToMono_AveragesChannels()
    {
        var pcm = new TtPcmData(48000, 2, new float[] { 1, 3, 2, 4 });
        Assert.That(pcm.ToMono(), Is.EqualTo(new[] { 2.0f, 3.0f }).Within(1e-6f));
    }

    [Test]
    public void Clone_IsIndependentCopy()
    {
        var pcm = new TtPcmData(48000, 1, new float[] { 0.5f, -0.5f });
        var copy = pcm.Clone();
        copy.ApplyGain(0.0f);
        Assert.That(pcm.Samples[0], Is.EqualTo(0.5f));
        Assert.That(copy.Samples[0], Is.EqualTo(0.0f));
    }

    [Test]
    public void DownmixTo_MixesSurroundLayouts()
    {
        var quad = new TtPcmData(48000, 4, new float[] { 0.1f, 0.2f, 0.3f, 0.4f });
        var stereo = quad.DownmixTo(2);
        Assert.That(stereo.Channels, Is.EqualTo(2));
        Assert.That(stereo.Samples[0], Is.EqualTo(0.1f + 0.3f * 0.70710678f).Within(1e-5f));
        Assert.That(stereo.Samples[1], Is.EqualTo(0.2f + 0.3f * 0.70710678f + 0.4f * 0.5f).Within(1e-5f));

        var mono = quad.DownmixTo(1);
        Assert.That(mono.Channels, Is.EqualTo(1));
        Assert.That(mono.Samples[0], Is.EqualTo(0.25f).Within(1e-5f));

        var already = new TtPcmData(48000, 2, new float[] { 0.1f, 0.2f });
        Assert.That(already.DownmixTo(2), Is.SameAs(already));
    }

    [Test]
    public void ComputePeakEnvelope_SplitsBucketsAndValidatesBuffers()
    {
        var pcm = new TtPcmData(48000, 1, new float[] { 0.5f, -0.5f, 0.25f, -0.25f });
        var min = new float[2];
        var max = new float[2];
        pcm.ComputePeakEnvelope(2, min, max);
        Assert.That(min, Is.EqualTo(new[] { -0.5f, -0.25f }).Within(1e-6f));
        Assert.That(max, Is.EqualTo(new[] { 0.5f, 0.25f }).Within(1e-6f));

        Assert.Throws<ArgumentException>(() => pcm.ComputePeakEnvelope(2, new float[1], new float[2]));
        Assert.Throws<ArgumentException>(() => pcm.ComputePeakEnvelope(2, null, new float[2]));

        // 0 个桶是 no-op
        pcm.ComputePeakEnvelope(0, min, max);
    }
    #endregion TtPcmData

    #region TtSoundWave
    [Test]
    public void SoundWave_SaveToFile_LoadFromFile_RoundTripsMetadataAndPcm()
    {
        var dir = TempDir();
        try
        {
            var path = Path.Combine(dir, "shot.soundwave");
            var wave = new TtSoundWave()
            {
                PcmData = new TtPcmData(22050, 2, new float[] { 0.0f, -0.1f, 0.5f, -0.5f, 0.75f, -0.25f }),
                DefaultBus = EAudioBus.Music,
                DefaultVolume = 0.75f,
                DefaultPitch = 1.25f,
                bLoop = true,
                LoopStartFrame = 1,
                LoopEndFrame = 3,
                SourceFile = "raw/shot.wav",
                AttenuationName = RName.GetRName("audio/test.soundattenuation"),
            };
            TtSoundWave.SaveToFile(path, wave);

            var loaded = TtSoundWave.LoadFromFile(path);
            Assert.That(loaded, Is.Not.Null);
            Assert.Multiple(() =>
            {
                Assert.That(loaded.SampleRate, Is.EqualTo(22050));
                Assert.That(loaded.Channels, Is.EqualTo(2));
                Assert.That(loaded.FrameCount, Is.EqualTo(3));
                Assert.That(loaded.DefaultBus, Is.EqualTo(EAudioBus.Music));
                Assert.That(loaded.DefaultVolume, Is.EqualTo(0.75f).Within(1e-5f));
                Assert.That(loaded.DefaultPitch, Is.EqualTo(1.25f).Within(1e-5f));
                Assert.That(loaded.bLoop, Is.True);
                Assert.That(loaded.LoopStartFrame, Is.EqualTo(1));
                Assert.That(loaded.LoopEndFrame, Is.EqualTo(3));
                Assert.That(loaded.HasValidLoop, Is.True);
                Assert.That(loaded.SourceFile, Is.EqualTo("raw/shot.wav"));
                Assert.That(loaded.AttenuationName, Is.Not.Null);
                Assert.That(loaded.AttenuationName.Name, Is.EqualTo("audio/test.soundattenuation"));
            });
            for (int i = 0; i < wave.PcmData.Samples.Length; ++i)
                Assert.That(loaded.PcmData.Samples[i], Is.EqualTo(wave.PcmData.Samples[i]).Within(1e-4f), $"sample {i}");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public void SoundWave_LoadFromFile_RejectsMissingAndCorruptFiles()
    {
        var dir = TempDir();
        try
        {
            Assert.That(TtSoundWave.LoadFromFile(Path.Combine(dir, "missing.soundwave")), Is.Null);
            var bad = Path.Combine(dir, "bad.soundwave");
            File.WriteAllBytes(bad, new byte[] { (byte)'X', (byte)'Y', (byte)'Z', (byte)'1', 0, 0, 0, 0 });
            Assert.That(TtSoundWave.LoadFromFile(bad), Is.Null);
            Assert.That(TtSoundWave.ImportFromSource(null), Is.Null);
            Assert.That(TtSoundWave.ImportFromSource(Path.Combine(dir, "missing.wav")), Is.Null);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public void SoundWave_ImportFromSource_DecodesWav()
    {
        var dir = TempDir();
        try
        {
            var path = Path.Combine(dir, "src.wav");
            TtAudioDecoder.WriteWav(path, new TtPcmData(32000, 2, new float[] { 0.25f, -0.25f, 0.5f, -0.5f }), 16);

            var wave = TtSoundWave.ImportFromSource(path);
            Assert.That(wave, Is.Not.Null);
            Assert.That(wave.PcmData, Is.Not.Null);
            Assert.That(wave.SourceFile, Is.EqualTo(path));
            Assert.Multiple(() =>
            {
                Assert.That(wave.SampleRate, Is.EqualTo(32000));
                Assert.That(wave.Channels, Is.EqualTo(2));
                Assert.That(wave.FrameCount, Is.EqualTo(2));
                Assert.That(wave.DurationSeconds, Is.EqualTo(2.0 / 32000.0).Within(1e-9));
                Assert.That(wave.bLoop, Is.False);
            });
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public void SoundWave_EffectiveLoop_FallsBackToEndAndValidates()
    {
        var wave = new TtSoundWave() { PcmData = MakeMono(0.1f, 100) };
        Assert.That(wave.EffectiveLoopStartFrame, Is.EqualTo(0));
        Assert.That(wave.EffectiveLoopEndFrame, Is.EqualTo(100));
        Assert.That(wave.HasValidLoop, Is.False); // bLoop = false

        wave.bLoop = true;
        wave.LoopStartFrame = 200; // 越界被夹到 total-1
        wave.LoopEndFrame = 500;   // 越界被夹到 total
        Assert.That(wave.EffectiveLoopStartFrame, Is.EqualTo(99));
        Assert.That(wave.EffectiveLoopEndFrame, Is.EqualTo(100));
        Assert.That(wave.HasValidLoop, Is.True);
    }
    #endregion TtSoundWave

    #region TtSoundAttenuation
    [Test]
    public void EvaluateParametric_LinearAndBoundaries()
    {
        Assert.That(TtSoundAttenuation.EvaluateParametric(EAudioAttenuationMode.Linear, 2f, 8f, 1f, 0.1f, 0f), Is.EqualTo(1.0f).Within(1e-5f));
        Assert.That(TtSoundAttenuation.EvaluateParametric(EAudioAttenuationMode.Linear, 2f, 8f, 1f, 0.1f, 2f), Is.EqualTo(1.0f).Within(1e-5f));
        Assert.That(TtSoundAttenuation.EvaluateParametric(EAudioAttenuationMode.Linear, 2f, 8f, 1f, 0.1f, 6f), Is.EqualTo(0.5f).Within(1e-5f));
        Assert.That(TtSoundAttenuation.EvaluateParametric(EAudioAttenuationMode.Linear, 2f, 8f, 1f, 0.1f, 10f), Is.EqualTo(0.1f).Within(1e-5f));
        Assert.That(TtSoundAttenuation.EvaluateParametric(EAudioAttenuationMode.Linear, 2f, 8f, 1f, 0.1f, 50f), Is.EqualTo(0.1f).Within(1e-5f));
        // 负数输入被夹到合法范围
        Assert.That(TtSoundAttenuation.EvaluateParametric(EAudioAttenuationMode.Linear, -5f, 10f, 1f, 0f, -3f), Is.EqualTo(1.0f).Within(1e-5f));
        // FalloffDistance 为 0 时超出内半径直接落到 MinGain
        Assert.That(TtSoundAttenuation.EvaluateParametric(EAudioAttenuationMode.Linear, 1f, 0f, 1f, 0.25f, 2f), Is.EqualTo(0.25f).Within(1e-5f));
    }

    [Test]
    public void EvaluateParametric_LogarithmicAndInverse()
    {
        // x = 0.5, rolloff = 1: 1 - ln(1.5)/ln(2)
        var expectedLog = 1.0f - MathF.Log(1.5f) / MathF.Log(2.0f);
        Assert.That(TtSoundAttenuation.EvaluateParametric(EAudioAttenuationMode.Logarithmic, 0f, 10f, 1f, 0f, 5f),
            Is.EqualTo(expectedLog).Within(1e-4f));

        // inner=1, falloff=9, rolloff=1, d=5: (1/(1+(5/1-1))) * (1-0.44444) = 0.11111
        Assert.That(TtSoundAttenuation.EvaluateParametric(EAudioAttenuationMode.Inverse, 1f, 9f, 1f, 0f, 5f),
            Is.EqualTo(1.0f / 5.0f * (1.0f - 4.0f / 9.0f)).Within(1e-4f));

        // rolloff <= 0 时对数退化为线性
        Assert.That(TtSoundAttenuation.EvaluateParametric(EAudioAttenuationMode.Logarithmic, 0f, 10f, 0f, 0f, 5f),
            Is.EqualTo(0.5f).Within(1e-5f));
    }

    [Test]
    public void EvaluatePoints_InterpolatesAndClamps()
    {
        var points = new List<TtAudioAttenuationPoint>
        {
            new TtAudioAttenuationPoint { Distance = 0f, Gain = 1f },
            new TtAudioAttenuationPoint { Distance = 10f, Gain = 0f },
        };
        Assert.That(TtSoundAttenuation.EvaluatePoints(points, -1f), Is.EqualTo(1.0f).Within(1e-5f));
        Assert.That(TtSoundAttenuation.EvaluatePoints(points, 0f), Is.EqualTo(1.0f).Within(1e-5f));
        Assert.That(TtSoundAttenuation.EvaluatePoints(points, 5f), Is.EqualTo(0.5f).Within(1e-5f));
        Assert.That(TtSoundAttenuation.EvaluatePoints(points, 7.5f), Is.EqualTo(0.25f).Within(1e-5f));
        Assert.That(TtSoundAttenuation.EvaluatePoints(points, 10f), Is.EqualTo(0.0f).Within(1e-5f));
        Assert.That(TtSoundAttenuation.EvaluatePoints(points, 20f), Is.EqualTo(0.0f).Within(1e-5f));
        Assert.That(TtSoundAttenuation.EvaluatePoints(points, 5f, 0.6f), Is.EqualTo(0.6f).Within(1e-5f));
        Assert.That(TtSoundAttenuation.EvaluatePoints(points, 4f, 0.6f), Is.EqualTo(0.6f).Within(1e-5f));
        Assert.That(TtSoundAttenuation.EvaluatePoints(null, 5f), Is.EqualTo(1.0f).Within(1e-5f));
        Assert.That(TtSoundAttenuation.EvaluatePoints(new List<TtAudioAttenuationPoint>(), 5f), Is.EqualTo(1.0f).Within(1e-5f));

        // 首点距离 > 0 时, 更近处保持首点增益; 空元素被跳过
        var shifted = new List<TtAudioAttenuationPoint>
        {
            null,
            new TtAudioAttenuationPoint { Distance = 5f, Gain = 0.8f },
            new TtAudioAttenuationPoint { Distance = 10f, Gain = 0.4f },
        };
        Assert.That(TtSoundAttenuation.EvaluatePoints(shifted, 0f), Is.EqualTo(0.8f).Within(1e-5f));
        Assert.That(TtSoundAttenuation.EvaluatePoints(shifted, 7.5f), Is.EqualTo(0.6f).Within(1e-5f));
        Assert.That(TtSoundAttenuation.EvaluatePoints(shifted, 30f), Is.EqualTo(0.4f).Within(1e-5f));
    }

    [Test]
    public void SoundAttenuation_Evaluate_PointsOverrideParametric()
    {
        var atten = new TtSoundAttenuation()
        {
            Mode = EAudioAttenuationMode.Linear,
            InnerRadius = 100f,
            FalloffDistance = 1f,
            MinGain = 0.0f,
        };
        // 没有点时走参数曲线: 内半径 100 内是满音量
        Assert.That(atten.Evaluate(50f), Is.EqualTo(1.0f).Within(1e-5f));

        atten.Points.Add(new TtAudioAttenuationPoint { Distance = 0f, Gain = 0.5f });
        atten.Points.Add(new TtAudioAttenuationPoint { Distance = 10f, Gain = 0.1f });
        Assert.That(atten.Evaluate(0f), Is.EqualTo(0.5f).Within(1e-5f));
        Assert.That(atten.Evaluate(5f), Is.EqualTo(0.3f).Within(1e-5f));
        Assert.That(atten.Evaluate(10f), Is.EqualTo(0.1f).Within(1e-5f));
        Assert.That(atten.Evaluate(50f), Is.EqualTo(0.1f).Within(1e-5f));
    }

    [Test]
    public void SampleCurve_ProducesEvenlySpacedGains()
    {
        var atten = new TtSoundAttenuation()
        {
            Mode = EAudioAttenuationMode.Linear,
            InnerRadius = 0f,
            FalloffDistance = 10f,
            MinGain = 0f,
        };
        var gains = new float[5];
        atten.SampleCurve(10f, 5, gains);
        Assert.That(gains, Is.EqualTo(new[] { 1.0f, 0.75f, 0.5f, 0.25f, 0.0f }).Within(1e-4f));

        // 非法参数不抛异常
        atten.SampleCurve(10f, 0, gains);
        atten.SampleCurve(10f, 5, null);

        // 输出缓冲比 sampleCount 小时只写缓冲容量内的采样
        var small = new float[3];
        atten.SampleCurve(10f, 5, small);
        Assert.That(small, Is.EqualTo(new[] { 1.0f, 0.5f, 0.0f }).Within(1e-4f));
    }
    #endregion TtSoundAttenuation

    #region TtSoundCue
    [Test]
    public void SoundCue_PickVariant_SkipsInvalidAndRespectsWeights()
    {
        var cue = new TtSoundCue();
        Assert.That(cue.PickVariant(new Random(1)), Is.Null);

        var a = new TtSoundCueVariant { Sound = RName.GetRName("audio/a.soundwave"), Weight = 3f };
        var b = new TtSoundCueVariant { Sound = RName.GetRName("audio/b.soundwave"), Weight = 1f };
        var zero = new TtSoundCueVariant { Sound = RName.GetRName("audio/z.soundwave"), Weight = 0f };
        var noSound = new TtSoundCueVariant { Sound = null, Weight = 100f };
        cue.Variants.Add(zero);
        cue.Variants.Add(noSound);
        cue.Variants.Add(a);
        cue.Variants.Add(b);

        var rng = new Random(12345);
        int countA = 0, countB = 0;
        const int total = 4000;
        for (int i = 0; i < total; ++i)
        {
            var picked = cue.PickVariant(rng);
            Assert.That(picked, Is.Not.Null);
            if (ReferenceEquals(picked, a)) countA++;
            else if (ReferenceEquals(picked, b)) countB++;
            else Assert.Fail("picked an invalid variant");
        }
        Assert.That(countA + countB, Is.EqualTo(total));
        Assert.That((float)countA / total, Is.EqualTo(0.75f).Within(0.05f));

        // 只有一个有效变体时永远选它
        var single = new TtSoundCue();
        var only = new TtSoundCueVariant { Sound = RName.GetRName("audio/only.soundwave"), Weight = 1f };
        single.Variants.Add(new TtSoundCueVariant { Sound = null, Weight = 50f });
        single.Variants.Add(only);
        var r2 = new Random(7);
        for (int i = 0; i < 20; ++i)
            Assert.That(single.PickVariant(r2), Is.SameAs(only));

        // 全部无效时返回 null
        var invalidOnly = new TtSoundCue();
        invalidOnly.Variants.Add(new TtSoundCueVariant { Sound = RName.GetRName("audio/x.soundwave"), Weight = 0f });
        Assert.That(invalidOnly.PickVariant(new Random(1)), Is.Null);
    }
    #endregion TtSoundCue

    #region TtAudioListener / TtAudioMixer
    [Test]
    public void Listener_GetRight_FollowsForwardAndUp()
    {
        var listener = TtAudioListener.Default;
        var right = listener.GetRight();
        Assert.Multiple(() =>
        {
            Assert.That(right.X, Is.EqualTo(1f).Within(1e-5f));
            Assert.That(right.Y, Is.EqualTo(0f).Within(1e-5f));
            Assert.That(right.Z, Is.EqualTo(0f).Within(1e-5f));
        });

        // Forward/Up 退化 (平行) 时回退到 +X
        var degenerate = new TtAudioListener()
        {
            Position = new Vector3(0, 0, 0),
            Forward = new Vector3(0, 1, 0),
            Up = new Vector3(0, 1, 0),
        };
        var fallback = degenerate.GetRight();
        Assert.That(fallback.X, Is.EqualTo(1f).Within(1e-5f));
    }

    [Test]
    public void Mixer_PlayInvalidInput_ReturnsNull()
    {
        using var mixer = new TtAudioMixer(48000);
        Assert.That(mixer.Play((TtPcmData)null), Is.Null);
        Assert.That(mixer.Play(new TtPcmData(48000, 1, Array.Empty<float>())), Is.Null);
        Assert.That(mixer.Play((TtSoundWave)null), Is.Null);
        Assert.That(mixer.Play(new TtSoundWave()), Is.Null);
    }

    [Test]
    public void Mixer_RenderToBuffer_ValidatesScratchBuffer()
    {
        using var mixer = new TtAudioMixer(48000);
        Assert.Throws<ArgumentNullException>(() => mixer.RenderToBuffer(null, 16));
        Assert.Throws<ArgumentException>(() => mixer.RenderToBuffer(new float[10], 16));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TtAudioMixer(0));
    }

    [Test]
    public void Mixer_MonoSource_RendersEqualPowerCenter()
    {
        using var mixer = new TtAudioMixer(48000);
        var handle = mixer.Play(MakeMono(0.5f, 48000), new TtAudioPlayDesc { Volume = 1.0f });
        Assert.That(handle, Is.Not.Null);
        Assert.That(handle.IsPlaying, Is.True);

        var (l, r) = RenderSteady(mixer, null);
        Assert.That(l, Is.EqualTo(0.5f).Within(1e-3f));
        Assert.That(r, Is.EqualTo(0.5f).Within(1e-3f));
    }

    [Test]
    public void Mixer_DescVolumeAndBusVolume_ScaleOutput()
    {
        using var mixer = new TtAudioMixer(48000);
        mixer.SetBaseVolume(EAudioBus.SFX, 0.5f);
        mixer.Play(MakeMono(0.5f, 48000), new TtAudioPlayDesc { Volume = 0.5f, Bus = EAudioBus.SFX });

        var (l, r) = RenderSteady(mixer, null);
        // 0.5 (采样) * 0.5 (desc volume) * 0.5 (SFX bus) = 0.125
        Assert.That(l, Is.EqualTo(0.125f).Within(1e-3f));
        Assert.That(r, Is.EqualTo(0.125f).Within(1e-3f));
    }

    [Test]
    public void Mixer_MuteAndOverride_SilenceAndScaleBuses()
    {
        using var mixer = new TtAudioMixer(48000);
        mixer.Play(MakeMono(0.4f, 48000), new TtAudioPlayDesc { Bus = EAudioBus.Music });

        mixer.SetBaseMute(EAudioBus.Music, true);
        Assert.That(RenderPeak(mixer, 1024), Is.EqualTo(0.0f));

        mixer.SetBaseMute(EAudioBus.Music, false);
        mixer.SetBusOverride(EAudioBus.Music, 0.5f);
        Assert.That(RenderPeak(mixer, 1024), Is.EqualTo(0.2f).Within(1e-3f));

        mixer.ClearBusOverrides();
        Assert.That(RenderPeak(mixer, 512), Is.EqualTo(0.4f).Within(1e-3f));

        // SetBaseVolume / GetBaseVolume 的夹取范围是 [0, 2]
        mixer.SetBaseVolume(EAudioBus.Music, 5f);
        Assert.That(mixer.GetBaseVolume(EAudioBus.Music), Is.EqualTo(2.0f));
        mixer.SetBaseVolume(EAudioBus.Music, -1f);
        Assert.That(mixer.GetBaseVolume(EAudioBus.Music), Is.EqualTo(0.0f));
    }

    [Test]
    public void Mixer_Solo_MutesOtherNonMasterBuses()
    {
        using var mixer = new TtAudioMixer(48000);
        mixer.Play(MakeMono(0.2f, 48000), new TtAudioPlayDesc { Bus = EAudioBus.Music });
        mixer.Play(MakeMono(0.4f, 48000), new TtAudioPlayDesc { Bus = EAudioBus.SFX });

        // 两条总线都响
        mixer.RenderToBuffer(new float[1024 * 2], 1024);
        Assert.That(RenderPeak(mixer, 256), Is.EqualTo(0.6f).Within(1e-3f));

        mixer.SetBaseSolo(EAudioBus.Music, true);
        Assert.That(RenderPeak(mixer, 256), Is.EqualTo(0.2f).Within(1e-3f));

        // Master 的 Solo 位不参与独奏判断, 打开后仍然只有 Music 出声
        mixer.SetBaseSolo(EAudioBus.Master, true);
        Assert.That(RenderPeak(mixer, 256), Is.EqualTo(0.2f).Within(1e-3f));

        // 再独奏 SFX, 两条都候选
        mixer.SetBaseSolo(EAudioBus.SFX, true);
        Assert.That(RenderPeak(mixer, 256), Is.EqualTo(0.6f).Within(1e-3f));

        mixer.SetBaseSolo(EAudioBus.Music, false);
        mixer.SetBaseSolo(EAudioBus.SFX, false);
        mixer.SetBaseSolo(EAudioBus.Master, false);
        Assert.That(RenderPeak(mixer, 256), Is.EqualTo(0.6f).Within(1e-3f));
    }

    [Test]
    public void Mixer_PauseResume_StopsAdvancingOutput()
    {
        using var mixer = new TtAudioMixer(48000);
        var handle = mixer.Play(MakeMono(0.5f, 48000));
        handle.Pause();
        Assert.That(handle.State, Is.EqualTo(EAudioPlayState.Paused));
        Assert.That(handle.IsPaused, Is.True);
        Assert.That(RenderPeak(mixer, 1024), Is.EqualTo(0.0f));
        Assert.That(handle.IsActive, Is.True);

        handle.Resume();
        Assert.That(handle.IsPlaying, Is.True);
        Assert.That(RenderPeak(mixer, 1024), Is.EqualTo(0.5f).Within(1e-3f));
    }

    [Test]
    public void Mixer_StopAndStopAll_ReportReasonsThroughDrainEvents()
    {
        using var mixer = new TtAudioMixer(48000);
        var h1 = mixer.Play(MakeMono(0.5f, 48000));
        var h2 = mixer.Play(MakeMono(0.5f, 48000));
        EAudioStopReason? r1 = null, r2 = null;
        h1.OnStopped = (h, reason) => r1 = reason;
        h2.OnStopped = (h, reason) => r2 = reason;

        h1.Stop();
        Assert.That(h1.IsActive, Is.False);
        Assert.That(r1, Is.Null); // 未 Drain 前不回调
        mixer.DrainEvents();
        Assert.That(r1, Is.EqualTo(EAudioStopReason.Stopped));
        Assert.That(r2, Is.Null);

        mixer.StopAll(0f);
        Assert.That(mixer.ActiveVoiceCount, Is.EqualTo(0));
        mixer.DrainEvents();
        Assert.That(r2, Is.EqualTo(EAudioStopReason.Stopped));
    }

    [Test]
    public void Mixer_VoiceNaturalEnd_FiresFinishedAfterDrain()
    {
        using var mixer = new TtAudioMixer(48000);
        var handle = mixer.Play(MakeMono(0.5f, 100));
        EAudioStopReason? reason = null;
        handle.OnStopped = (h, r) => reason = r;

        mixer.RenderToBuffer(new float[1024 * TtAudioMixer.OutputChannels], 1024);
        Assert.That(handle.IsActive, Is.False);
        Assert.That(reason, Is.Null);
        mixer.DrainEvents();
        Assert.That(reason, Is.EqualTo(EAudioStopReason.Finished));
    }

    [Test]
    public void Mixer_StopFadeOut_KeepsVoiceUntilFadeCompletes()
    {
        using var mixer = new TtAudioMixer(48000);
        var handle = mixer.Play(MakeMono(0.5f, 48000));
        EAudioStopReason? reason = null;
        handle.OnStopped = (h, r) => reason = r;

        // 先跳过 attack, 再开始 480 帧淡出
        mixer.RenderToBuffer(new float[1024 * TtAudioMixer.OutputChannels], 1024);
        handle.Stop(0.01f); // 480 帧淡出
        Assert.That(handle.IsActive, Is.True);
        var buf = new float[256 * 2];
        mixer.RenderToBuffer(buf, 256);
        Assert.That(handle.IsActive, Is.True);
        // 淡出第 256 帧: 0.5 * (480-255)/480
        var expected = 0.5f * (480 - 255) / 480.0f;
        Assert.That(buf[255 * 2], Is.EqualTo(expected).Within(1e-3f));

        mixer.RenderToBuffer(new float[1024 * 2], 1024);
        Assert.That(handle.IsActive, Is.False);
        mixer.DrainEvents();
        Assert.That(reason, Is.EqualTo(EAudioStopReason.Stopped));
        Assert.That(RenderPeak(mixer, 256), Is.EqualTo(0.0f));
    }

    [Test]
    public void Mixer_VoiceStealing_EvictsLowestPriorityOldest()
    {
        using var mixer = new TtAudioMixer(48000);
        var longPcm = MakeMono(0.1f, 48000 * 10);
        var handles = new TtAudioVoiceHandle[TtAudioMixer.MaxVoices];
        for (int i = 0; i < handles.Length; ++i)
            handles[i] = mixer.Play(longPcm);
        Assert.That(mixer.ActiveVoiceCount, Is.EqualTo(TtAudioMixer.MaxVoices));

        EAudioStopReason? stolenReason = null;
        handles[0].OnStopped = (h, r) => stolenReason = r;

        var extra = mixer.Play(longPcm, new TtAudioPlayDesc { Priority = 5 });
        Assert.That(extra, Is.Not.Null);
        Assert.That(handles[0].IsActive, Is.False);
        Assert.That(handles[1].IsActive, Is.True);
        Assert.That(extra.IsActive, Is.True);
        Assert.That(mixer.ActiveVoiceCount, Is.EqualTo(TtAudioMixer.MaxVoices));
        mixer.DrainEvents();
        Assert.That(stolenReason, Is.EqualTo(EAudioStopReason.Stolen));

        // 槽位被复用后, 旧的 Stop/属性操作都是安全 no-op
        handles[0].Stop();
        handles[0].Volume = 0.0f;
        Assert.That(extra.IsActive, Is.True);
    }

    [Test]
    public void Mixer_LoopRegion_NeverPlaysOutsideLoop()
    {
        using var mixer = new TtAudioMixer(48000);
        var samples = new float[100];
        for (int i = 0; i < 50; ++i) samples[i] = 0.2f;
        for (int i = 50; i < 100; ++i) samples[i] = 0.8f;
        var pcm = new TtPcmData(48000, 1, samples);

        // SoundWave 自带循环区优先于 desc
        var wave = new TtSoundWave()
        {
            PcmData = pcm,
            bLoop = true,
            LoopStartFrame = 0,
            LoopEndFrame = 50,
            DefaultBus = EAudioBus.Music,
        };
        var handle = mixer.Play(wave, new TtAudioPlayDesc { Loop = false, Bus = EAudioBus.Music });
        Assert.That(handle, Is.Not.Null);
        Assert.That(handle.Bus, Is.EqualTo(EAudioBus.Music));

        for (int round = 0; round < 6; ++round)
        {
            var buf = new float[512 * TtAudioMixer.OutputChannels];
            mixer.RenderToBuffer(buf, 512);
            for (int i = 0; i < buf.Length; ++i)
                Assert.That(System.Math.Abs(buf[i]), Is.LessThan(0.25f), $"round {round} sample {i} 越过了循环终点");
        }
        Assert.That(handle.IsActive, Is.True);
        // 最后一帧处于稳态, 应接近 0.2
        mixer.RenderToBuffer(new float[256 * 2], 256);
        Assert.That(RenderPeak(mixer, 256), Is.EqualTo(0.2f).Within(1e-3f));
    }

    [Test]
    public void Mixer_IgnoreWaveLoop_PlaysOneShotAndUsesDescRegion()
    {
        using var mixer = new TtAudioMixer(48000);
        var samples = new float[100];
        for (int i = 0; i < 50; ++i) samples[i] = 0.2f;
        for (int i = 50; i < 100; ++i) samples[i] = 0.8f;
        var wave = new TtSoundWave()
        {
            PcmData = new TtPcmData(48000, 1, samples),
            bLoop = true,
            LoopStartFrame = 0,
            LoopEndFrame = 50,
        };

        // 忽略 wave 自带循环: 关掉 desc.Loop 后应自然播完, 不会无限循环
        var oneShot = mixer.Play(wave, new TtAudioPlayDesc { IgnoreWaveLoop = true, Loop = false });
        Assert.That(oneShot, Is.Not.Null);
        mixer.RenderToBuffer(new float[1024 * TtAudioMixer.OutputChannels], 1024);
        Assert.That(oneShot.IsActive, Is.False);
        Assert.That(mixer.ActiveVoiceCount, Is.EqualTo(0));

        // 忽略 wave 循环区, 改按 desc 指定的 [50,100) 循环: 输出应全是 0.8
        var region = mixer.Play(wave, new TtAudioPlayDesc
        {
            IgnoreWaveLoop = true,
            Loop = true,
            LoopStartFrame = 50,
            LoopEndFrame = 100,
        });
        Assert.That(region, Is.Not.Null);
        var buf = new float[512 * TtAudioMixer.OutputChannels];
        // 先跳过 3ms attack淡入
        mixer.RenderToBuffer(buf, 512);
        for (int round = 0; round < 4; ++round)
        {
            mixer.RenderToBuffer(buf, 512);
            for (int i = 0; i < buf.Length; ++i)
                Assert.That(buf[i], Is.EqualTo(0.8f).Within(1e-3f), $"round {round} sample {i} 未按 desc 循环区播放");
        }
        Assert.That(region.IsActive, Is.True);
    }

    [Test]
    public void Mixer_LoopWithFallbackEnd_RepeatsWholeClip()
    {
        using var mixer = new TtAudioMixer(48000);
        var pcm = MakeMono(0.3f, 64);
        var handle = mixer.Play(pcm, new TtAudioPlayDesc { Loop = true });

        var buf = new float[1024 * TtAudioMixer.OutputChannels];
        mixer.RenderToBuffer(buf, 1024);
        Assert.That(handle.IsActive, Is.True);
        Assert.That(RenderPeak(mixer, 256), Is.EqualTo(0.3f).Within(1e-3f));
    }

    [Test]
    public void Mixer_Spatialized_PansRightAndLeftByListenerRightAxis()
    {
        using var mixer = new TtAudioMixer(48000);
        var atten = new TtSoundAttenuation()
        {
            Mode = EAudioAttenuationMode.Linear,
            InnerRadius = 100f,
            FalloffDistance = 1f,
            MinGain = 0f,
        };
        // 默认 listener: Position=0, Forward=+Z, Up=+Y, Right = Cross(Up, Forward) = +X
        mixer.Play(MakeMono(0.5f, 48000), new TtAudioPlayDesc
        {
            Spatialized = true,
            Position = new Vector3(5f, 0f, 0f),
            Attenuation = atten,
        });

        var (l, r) = RenderSteady(mixer, null);
        Assert.That(l, Is.EqualTo(0.0f).Within(1e-3f));
        Assert.That(r, Is.EqualTo(0.5f * 1.41421356f).Within(1e-2f));

        using var mixerLeft = new TtAudioMixer(48000);
        mixerLeft.Play(MakeMono(0.5f, 48000), new TtAudioPlayDesc
        {
            Spatialized = true,
            Position = new Vector3(-5f, 0f, 0f),
            Attenuation = atten,
        });
        var (l2, r2) = RenderSteady(mixerLeft, null);
        Assert.That(l2, Is.EqualTo(0.5f * 1.41421356f).Within(1e-2f));
        Assert.That(r2, Is.EqualTo(0.0f).Within(1e-3f));
    }

    [Test]
    public void Mixer_Spatialized_AppliesParametricDistanceAttenuation()
    {
        using var mixer = new TtAudioMixer(48000);
        var atten = new TtSoundAttenuation()
        {
            Mode = EAudioAttenuationMode.Linear,
            InnerRadius = 1f,
            FalloffDistance = 9f,
            MinGain = 0f,
        };
        // 距离 5: x=(5-1)/9=4/9, gain=5/9; 正前方 pan=0 -> 等功率左右各 gain*sqrt(0.5)*sqrt2 = gain
        mixer.Play(MakeMono(0.5f, 48000), new TtAudioPlayDesc
        {
            Spatialized = true,
            Position = new Vector3(0f, 0f, 5f),
            Attenuation = atten,
        });

        var (l, r) = RenderSteady(mixer, null);
        var expected = 0.5f * (1.0f - 4.0f / 9.0f);
        Assert.That(l, Is.EqualTo(expected).Within(1e-3f));
        Assert.That(r, Is.EqualTo(expected).Within(1e-3f));
    }

    [Test]
    public void Mixer_Spatialized_BeyondOuterRadiusFallsToMinGain()
    {
        using var mixer = new TtAudioMixer(48000);
        var atten = new TtSoundAttenuation()
        {
            Mode = EAudioAttenuationMode.Linear,
            InnerRadius = 1f,
            FalloffDistance = 9f,
            MinGain = 0.25f,
        };
        mixer.Play(MakeMono(0.5f, 48000), new TtAudioPlayDesc
        {
            Spatialized = true,
            Position = new Vector3(0f, 0f, 50f),
            Attenuation = atten,
        });

        var (l, r) = RenderSteady(mixer, null);
        Assert.That(l, Is.EqualTo(0.125f).Within(1e-3f));
        Assert.That(r, Is.EqualTo(0.125f).Within(1e-3f));
    }

    [Test]
    public void Mixer_Spatialized_PointCurveTableMatchesEvaluate()
    {
        using var mixer = new TtAudioMixer(48000);
        var atten = new TtSoundAttenuation()
        {
            InnerRadius = 1f,
            FalloffDistance = 0f,
            MinGain = 0f,
        };
        atten.Points.Add(new TtAudioAttenuationPoint { Distance = 0f, Gain = 1f });
        atten.Points.Add(new TtAudioAttenuationPoint { Distance = 10f, Gain = 0f });

        mixer.Play(MakeMono(0.5f, 48000), new TtAudioPlayDesc
        {
            Spatialized = true,
            Position = new Vector3(0f, 0f, 5f),
            Attenuation = atten,
        });

        var (l, r) = RenderSteady(mixer, null);
        // 点曲线在距离 5 处增益 0.5 (经 64 采样表线性插值, 允许小误差)
        Assert.That(l, Is.EqualTo(0.25f).Within(0.01f));
        Assert.That(r, Is.EqualTo(0.25f).Within(0.01f));
    }

    [Test]
    public void Mixer_SetListener_ChangesPanningSide()
    {
        using var mixer = new TtAudioMixer(48000);
        var atten = new TtSoundAttenuation() { Mode = EAudioAttenuationMode.Linear, InnerRadius = 100f, FalloffDistance = 1f };
        mixer.Play(MakeMono(0.5f, 48000), new TtAudioPlayDesc
        {
            Spatialized = true,
            Position = new Vector3(5f, 0f, 0f),
            Attenuation = atten,
        });
        // 声源在 +X, 把听者转向 +X 后声源变成正前方, 左右应相等
        mixer.SetListener(new TtAudioListener()
        {
            Position = new Vector3(0f, 0f, 0f),
            Forward = new Vector3(1f, 0f, 0f),
            Up = new Vector3(0f, 1f, 0f),
        });
        var listener = mixer.GetListener();
        Assert.That(listener.Forward.X, Is.EqualTo(1f));

        var (l, r) = RenderSteady(mixer, null);
        Assert.That(l, Is.EqualTo(0.5f).Within(1e-2f));
        Assert.That(r, Is.EqualTo(0.5f).Within(1e-2f));
    }

    [Test]
    public void Mixer_GetBusPeaksAndMasterPeak_ReflectRenderedOutput()
    {
        using var mixer = new TtAudioMixer(48000);
        mixer.Play(MakeMono(0.5f, 48000), new TtAudioPlayDesc { Bus = EAudioBus.SFX });
        var buf = new float[1024 * TtAudioMixer.OutputChannels];
        mixer.RenderToBuffer(buf, 1024);

        var peaks = new float[TtAudioMixer.BusCount];
        mixer.GetBusPeaks(peaks);
        Assert.That(peaks[(int)EAudioBus.SFX], Is.EqualTo(0.5f).Within(1e-3f));
        Assert.That(peaks[(int)EAudioBus.Master], Is.EqualTo(0.5f).Within(1e-3f));
        Assert.That(peaks[(int)EAudioBus.Music], Is.EqualTo(0.0f).Within(1e-6f));
        Assert.That(mixer.GetMasterPeak(), Is.EqualTo(0.5f).Within(1e-3f));

        // 停止后再次渲染, 峰值归零
        mixer.StopAll();
        mixer.RenderToBuffer(buf, 1024);
        mixer.GetBusPeaks(peaks);
        Assert.That(peaks[(int)EAudioBus.SFX], Is.EqualTo(0.0f));
        Assert.That(mixer.GetMasterPeak(), Is.EqualTo(0.0f));
    }

    [Test]
    public void Mixer_SeekAndPositionSeconds_TrackSourceTime()
    {
        using var mixer = new TtAudioMixer(48000);
        var handle = mixer.Play(MakeMono(0.5f, 48000));
        mixer.RenderToBuffer(new float[1024 * TtAudioMixer.OutputChannels], 1024);
        Assert.That(handle.PositionSeconds, Is.EqualTo(1024.0 / 48000.0).Within(1e-6));

        handle.PositionSeconds = 0.5;
        Assert.That(handle.PositionSeconds, Is.EqualTo(0.5).Within(1e-6));

        // 越界 seeks 夹到有效范围
        handle.PositionSeconds = 1000.0;
        Assert.That(handle.PositionSeconds, Is.EqualTo(1.0).Within(1e-6));
    }

    [Test]
    public void Mixer_PitchAndResampling_AdvancePositionProportionally()
    {
        using var mixer = new TtAudioMixer(48000);
        // pitch=2: 每个输出帧前进 2 个源帧
        var handle = mixer.Play(MakeMono(0.25f, 48000 * 4), new TtAudioPlayDesc { Pitch = 2.0f });
        mixer.RenderToBuffer(new float[1024 * TtAudioMixer.OutputChannels], 1024);
        Assert.That(handle.PositionSeconds, Is.EqualTo(2048.0 / 48000.0).Within(1e-6));

        using var mixer48 = new TtAudioMixer(48000);
        // 24k 源在 48k 输出下 step=0.5: 每 2 个输出帧前进 1 个源帧
        var pcm24 = MakeMono(0.25f, 24000, 24000);
        var h24 = mixer48.Play(pcm24, new TtAudioPlayDesc());
        mixer48.RenderToBuffer(new float[2048 * TtAudioMixer.OutputChannels], 2048);
        Assert.That(h24.PositionSeconds, Is.EqualTo(1024.0 / 24000.0).Within(1e-6));
    }

    [Test]
    public void Mixer_SoundWaveDefaults_AreAppliedOnPlay()
    {
        using var mixer = new TtAudioMixer(48000);
        var wave = new TtSoundWave()
        {
            PcmData = MakeMono(0.5f, 48000),
            DefaultBus = EAudioBus.UI,
            DefaultVolume = 0.5f,
            DefaultPitch = 1.0f,
        };
        var handle = mixer.Play(wave, new TtAudioPlayDesc { Volume = 0.5f, Bus = EAudioBus.UI });
        Assert.That(handle, Is.Not.Null);
        Assert.That(handle.Bus, Is.EqualTo(EAudioBus.UI));
        Assert.That(handle.Volume, Is.EqualTo(0.25f).Within(1e-5f));

        // desc 缺省时使用 wave.DefaultBus
        var defaultBus = mixer.Play(wave);
        Assert.That(defaultBus.Bus, Is.EqualTo(EAudioBus.UI));
        defaultBus.Stop();

        var (l, r) = RenderSteady(mixer, null);
        // 0.5 * (0.5 * 0.5) = 0.125
        Assert.That(l, Is.EqualTo(0.125f).Within(1e-3f));
        Assert.That(r, Is.EqualTo(0.125f).Within(1e-3f));
    }

    [Test]
    public void Mixer_Dispose_StopsVoicesAndSilencesOutput()
    {
        var mixer = new TtAudioMixer(48000);
        var handle = mixer.Play(MakeMono(0.5f, 48000));
        EAudioStopReason? reason = null;
        handle.OnStopped = (h, r) => reason = r;

        mixer.Dispose();
        Assert.That(handle.IsActive, Is.False);
        // Dispose 直接清空状态与待派发事件, 不再回调 OnStopped
        mixer.DrainEvents();
        Assert.That(reason, Is.Null);

        var buf = new float[256 * TtAudioMixer.OutputChannels];
        mixer.RenderToBuffer(buf, 256);
        for (int i = 0; i < buf.Length; ++i)
            Assert.That(buf[i], Is.EqualTo(0.0f));
        Assert.That(mixer.Play(MakeMono(0.5f, 100)), Is.Null);

        // 重复 Dispose 安全
        mixer.Dispose();
    }
    #endregion TtAudioListener / TtAudioMixer
}
