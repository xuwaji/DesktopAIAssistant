using System;
using System.IO;
using DesktopAI;
using NUnit.Framework;
using UnityEngine;

namespace DesktopAI.Tests.Editor
{
    public sealed class AudioManagerEditorTests
    {
        [Test]
        public void CreateClipAsync_AppliesShortEdgeFadeToSuppressBoundaryClicks()
        {
            GameObject gameObject = new GameObject("AudioManagerEditorTests");
            try
            {
                AudioManager audioManager = gameObject.AddComponent<AudioManager>();
                byte[] wavBytes = BuildMonoPcm16Wav(
                    CreateSineSamples(sampleRate: 32000, sampleCount: 1024, amplitude: 0.28f, frequencyHz: 360f),
                    sampleRate: 32000);

                AudioClip clip = audioManager.CreateClipAsync(wavBytes).GetAwaiter().GetResult();

                Assert.NotNull(clip);

                float[] samples = new float[clip.samples * clip.channels];
                bool readSucceeded = clip.GetData(samples, 0);
                Assert.IsTrue(readSucceeded);

                Assert.Less(MaxAbs(samples, 0, 24), 0.03f, "Expected a faded-in clip start.");
                Assert.Less(MaxAbs(samples, samples.Length - 24, 24), 0.03f, "Expected a faded-out clip end.");
                Assert.Greater(MaxAbs(samples, 160, 64), 0.18f, "Expected the fade to preserve interior speech amplitude.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(gameObject);
            }
        }

        [Test]
        public void CreateClipAsync_PreservesLowEnergySpeechTransitionsWithoutFrontEndRegating()
        {
            GameObject gameObject = new GameObject("AudioManagerEditorTests_SpeechTransitionPreservation");
            try
            {
                AudioManager audioManager = gameObject.AddComponent<AudioManager>();
                const int sampleRate = 32000;
                float[] sourceSamples = CreateSpeechWithLowEnergyFricativeTransition(sampleRate);
                byte[] wavBytes = BuildMonoPcm16Wav(sourceSamples, sampleRate);

                AudioClip clip = audioManager.CreateClipAsync(wavBytes).GetAwaiter().GetResult();

                Assert.NotNull(clip);

                float[] samples = new float[clip.samples * clip.channels];
                bool readSucceeded = clip.GetData(samples, 0);
                Assert.IsTrue(readSucceeded);

                int leadSpeechSamples = Mathf.RoundToInt(sampleRate * 0.12f);
                int fricativeStart = leadSpeechSamples;
                int fricativeLength = Mathf.RoundToInt(sampleRate * 0.06f);
                int trailingSpeechStart = fricativeStart + fricativeLength;
                int trailingSpeechLength = Mathf.RoundToInt(sampleRate * 0.12f);
                float leadSpeechRms = Rms(samples, 0, leadSpeechSamples);
                float fricativeRms = Rms(samples, fricativeStart, fricativeLength);
                float trailingSpeechRms = Rms(samples, trailingSpeechStart, trailingSpeechLength);

                Assert.Greater(
                    leadSpeechRms,
                    0.09f,
                    "Expected voiced speech to remain audible instead of being mistaken for low-level noise.");
                Assert.Greater(
                    fricativeRms,
                    0.009f,
                    "Expected low-energy consonant-like transitions to survive clip creation.");
                Assert.Greater(
                    trailingSpeechRms,
                    0.085f,
                    "Expected later speech frames to remain intact after clip creation.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(gameObject);
            }
        }

        [Test]
        public void CreateClipAsync_ParsesDataChunkWhenWavContainsJunkChunk()
        {
            GameObject gameObject = new GameObject("AudioManagerEditorTests_JunkChunk");
            try
            {
                AudioManager audioManager = gameObject.AddComponent<AudioManager>();
                float[] sourceSamples = CreateSineSamples(
                    sampleRate: 32000,
                    sampleCount: 1536,
                    amplitude: 0.35f,
                    frequencyHz: 420f);
                byte[] wavBytes = BuildMonoPcm16WavWithJunkChunk(sourceSamples, sampleRate: 32000, junkSizeBytes: 20);

                AudioClip clip = audioManager.CreateClipAsync(wavBytes).GetAwaiter().GetResult();

                Assert.NotNull(clip, "Expected AudioManager to parse WAV files with extra chunks before data.");
                Assert.AreEqual(sourceSamples.Length, clip.samples, "Expected parser to use the data chunk length only.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(gameObject);
            }
        }

        [Test]
        public void CreateClipAsync_UsesShorterTailFadeForMidStreamChunks()
        {
            GameObject gameObject = new GameObject("AudioManagerEditorTests_StreamContinuationFade");
            try
            {
                AudioManager audioManager = gameObject.AddComponent<AudioManager>();
                const int sampleRate = 16000;
                float[] sourceSamples = CreateSineSamples(
                    sampleRate: sampleRate,
                    sampleCount: sampleRate / 2,
                    amplitude: 0.3f,
                    frequencyHz: 320f);
                byte[] wavBytes = BuildMonoPcm16Wav(sourceSamples, sampleRate);

                AudioClip standaloneClip = audioManager.CreateClipAsync(
                    wavBytes,
                    "audio/wav",
                    SpeechAudioBoundaryStyle.Standalone).GetAwaiter().GetResult();
                AudioClip continuationClip = audioManager.CreateClipAsync(
                    wavBytes,
                    "audio/wav",
                    SpeechAudioBoundaryStyle.StreamMiddle).GetAwaiter().GetResult();

                Assert.NotNull(standaloneClip);
                Assert.NotNull(continuationClip);

                float[] standaloneSamples = new float[standaloneClip.samples * standaloneClip.channels];
                float[] continuationSamples = new float[continuationClip.samples * continuationClip.channels];
                Assert.True(standaloneClip.GetData(standaloneSamples, 0));
                Assert.True(continuationClip.GetData(continuationSamples, 0));

                float standaloneTailRms = Rms(standaloneSamples, standaloneSamples.Length - 320, 160);
                float continuationTailRms = Rms(continuationSamples, continuationSamples.Length - 320, 160);
                Assert.Greater(
                    continuationTailRms,
                    standaloneTailRms * 1.5f,
                    "Expected mid-stream chunks to preserve more tail energy than standalone end fades.");
                Assert.Less(
                    MaxAbs(continuationSamples, continuationSamples.Length - 12, 12),
                    0.04f,
                    "Expected continuation chunks to still settle close to silence at the final boundary.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(gameObject);
            }
        }

        private static byte[] BuildMonoPcm16Wav(float[] samples, int sampleRate)
        {
            using MemoryStream stream = new MemoryStream();
            using BinaryWriter writer = new BinaryWriter(stream);
            int bitsPerSample = 16;
            int channels = 1;
            int byteRate = sampleRate * channels * bitsPerSample / 8;
            int blockAlign = channels * bitsPerSample / 8;
            int dataSize = samples.Length * blockAlign;

            writer.Write("RIFF".ToCharArray());
            writer.Write(36 + dataSize);
            writer.Write("WAVE".ToCharArray());
            writer.Write("fmt ".ToCharArray());
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)channels);
            writer.Write(sampleRate);
            writer.Write(byteRate);
            writer.Write((short)blockAlign);
            writer.Write((short)bitsPerSample);
            writer.Write("data".ToCharArray());
            writer.Write(dataSize);

            for (int index = 0; index < samples.Length; index++)
            {
                short pcmSample = (short)Mathf.Clamp(Mathf.RoundToInt(samples[index] * short.MaxValue), short.MinValue, short.MaxValue);
                writer.Write(pcmSample);
            }

            writer.Flush();
            return stream.ToArray();
        }

        private static byte[] BuildMonoPcm16WavWithJunkChunk(float[] samples, int sampleRate, int junkSizeBytes)
        {
            using MemoryStream stream = new MemoryStream();
            using BinaryWriter writer = new BinaryWriter(stream);
            int bitsPerSample = 16;
            int channels = 1;
            int byteRate = sampleRate * channels * bitsPerSample / 8;
            int blockAlign = channels * bitsPerSample / 8;
            int dataSize = samples.Length * blockAlign;
            int paddedJunkSize = Math.Max(0, junkSizeBytes);
            if ((paddedJunkSize & 1) != 0)
            {
                paddedJunkSize++;
            }

            int riffSize = 4 + (8 + 16) + (8 + paddedJunkSize) + (8 + dataSize);

            writer.Write("RIFF".ToCharArray());
            writer.Write(riffSize);
            writer.Write("WAVE".ToCharArray());
            writer.Write("fmt ".ToCharArray());
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)channels);
            writer.Write(sampleRate);
            writer.Write(byteRate);
            writer.Write((short)blockAlign);
            writer.Write((short)bitsPerSample);

            writer.Write("JUNK".ToCharArray());
            writer.Write(paddedJunkSize);
            for (int index = 0; index < paddedJunkSize; index++)
            {
                writer.Write((byte)(index * 17 + 3));
            }

            writer.Write("data".ToCharArray());
            writer.Write(dataSize);
            for (int index = 0; index < samples.Length; index++)
            {
                short pcmSample = (short)Mathf.Clamp(Mathf.RoundToInt(samples[index] * short.MaxValue), short.MinValue, short.MaxValue);
                writer.Write(pcmSample);
            }

            writer.Flush();
            return stream.ToArray();
        }

        private static float[] CreateSineSamples(int sampleRate, int sampleCount, float amplitude, float frequencyHz)
        {
            float[] samples = new float[sampleCount];
            for (int index = 0; index < sampleCount; index++)
            {
                samples[index] = amplitude * Mathf.Sin(2f * Mathf.PI * frequencyHz * index / sampleRate);
            }

            return samples;
        }

        private static float[] CreateSpeechWithLowEnergyFricativeTransition(int sampleRate)
        {
            int leadSpeechSamples = Mathf.RoundToInt(sampleRate * 0.12f);
            int fricativeSamples = Mathf.RoundToInt(sampleRate * 0.06f);
            int trailingSpeechSamples = Mathf.RoundToInt(sampleRate * 0.12f);
            int sampleCount = leadSpeechSamples + fricativeSamples + trailingSpeechSamples;
            float[] samples = new float[sampleCount];

            for (int index = 0; index < leadSpeechSamples; index++)
            {
                float time = index / (float)sampleRate;
                samples[index] =
                    0.16f * Mathf.Sin(2f * Mathf.PI * 220f * time) +
                    0.04f * Mathf.Sin(2f * Mathf.PI * 440f * time);
            }

            int fricativeOffset = leadSpeechSamples;
            for (int index = 0; index < fricativeSamples; index++)
            {
                float time = index / (float)sampleRate;
                samples[fricativeOffset + index] =
                    0.018f * Mathf.Sin(2f * Mathf.PI * 4200f * time) +
                    0.010f * Mathf.Sin(2f * Mathf.PI * 6800f * time);
            }

            int trailingOffset = fricativeOffset + fricativeSamples;
            for (int index = 0; index < trailingSpeechSamples; index++)
            {
                float time = index / (float)sampleRate;
                samples[trailingOffset + index] =
                    0.15f * Mathf.Sin(2f * Mathf.PI * 240f * time) +
                    0.03f * Mathf.Sin(2f * Mathf.PI * 480f * time);
            }

            return samples;
        }

        private static float MaxAbs(float[] samples, int startIndex, int length)
        {
            int clampedStart = Mathf.Clamp(startIndex, 0, Math.Max(0, samples.Length - 1));
            int clampedEnd = Mathf.Clamp(clampedStart + Math.Max(0, length), clampedStart, samples.Length);
            float max = 0f;
            for (int index = clampedStart; index < clampedEnd; index++)
            {
                max = Mathf.Max(max, Mathf.Abs(samples[index]));
            }

            return max;
        }

        private static float Rms(float[] samples, int startIndex, int length)
        {
            int clampedStart = Mathf.Clamp(startIndex, 0, Math.Max(0, samples.Length - 1));
            int clampedEnd = Mathf.Clamp(clampedStart + Math.Max(0, length), clampedStart, samples.Length);
            if (clampedEnd <= clampedStart)
            {
                return 0f;
            }

            double sumSquares = 0d;
            int count = 0;
            for (int index = clampedStart; index < clampedEnd; index++)
            {
                float sample = samples[index];
                sumSquares += sample * sample;
                count++;
            }

            return count <= 0 ? 0f : Mathf.Sqrt((float)(sumSquares / count));
        }
    }
}
