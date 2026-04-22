using System;
using System.Reflection;
using DesktopAI;
using NUnit.Framework;
using UnityEngine;
#if (UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN) && !UNITY_WEBGL
using UnityEngine.Windows.Speech;
#endif

namespace DesktopAI.Tests.Editor
{
    public sealed class WakeWordSpeakerVoiceGuardEditorTests
    {
        private static MethodInfo GetRequiredInstanceMethod(Type type, string name)
        {
            MethodInfo method = type.GetMethod(
                name,
                BindingFlags.NonPublic | BindingFlags.Instance);

            Assert.NotNull(method, $"Expected {type.Name}.{name} to exist.");
            return method;
        }

        private static void SetPrivateField(object target, string name, object value)
        {
            FieldInfo field = target.GetType().GetField(
                name,
                BindingFlags.NonPublic | BindingFlags.Instance);

            Assert.NotNull(field, $"Expected {target.GetType().Name}.{name} field to exist.");
            field.SetValue(target, value);
        }

        private static float ComputeRms(float[] samples)
        {
            double sum = 0d;
            for (int index = 0; index < samples.Length; index++)
            {
                float sample = samples[index];
                sum += sample * sample;
            }

            return Mathf.Sqrt((float)(sum / Mathf.Max(1, samples.Length)));
        }

        private static float ComputePeak(float[] samples)
        {
            float peak = 0f;
            for (int index = 0; index < samples.Length; index++)
            {
                peak = Mathf.Max(peak, Mathf.Abs(samples[index]));
            }

            return peak;
        }

        private static float[] BuildSpeakerSample(
            int sampleRate,
            float durationSeconds,
            float fundamentalHz,
            float formantOneHz,
            float formantTwoHz,
            float formantThreeHz,
            float baseAmplitude,
            float modulationOffset,
            float delayedCopySeconds = 0f,
            float delayedCopyGain = 0f,
            float roomNoiseAmplitude = 0f)
        {
            int sampleCount = Mathf.RoundToInt(sampleRate * durationSeconds);
            float[] samples = new float[sampleCount];

            for (int index = 0; index < samples.Length; index++)
            {
                float time = index / (float)sampleRate;
                float envelope =
                    0.7f * Mathf.Exp(-Mathf.Pow((time - (durationSeconds * 0.24f)) / 0.08f, 2f)) +
                    1.0f * Mathf.Exp(-Mathf.Pow((time - (durationSeconds * 0.56f)) / 0.11f, 2f)) +
                    0.58f * Mathf.Exp(-Mathf.Pow((time - (durationSeconds * 0.8f)) / 0.07f, 2f));

                float vibrato = 1f + (0.028f * Mathf.Sin((time + modulationOffset) * Mathf.PI * 2f * 4.2f));
                float harmonicFundamental = Mathf.Sin(time * fundamentalHz * vibrato * Mathf.PI * 2f);
                float harmonicSecond = 0.54f * Mathf.Sin(time * fundamentalHz * 2.03f * Mathf.PI * 2f);
                float harmonicThird = 0.31f * Mathf.Sin(time * fundamentalHz * 3.1f * Mathf.PI * 2f);

                float formantEnvelope =
                    0.22f * Mathf.Sin(time * formantOneHz * Mathf.PI * 2f) +
                    0.14f * Mathf.Sin(time * formantTwoHz * Mathf.PI * 2f) +
                    0.08f * Mathf.Sin(time * formantThreeHz * Mathf.PI * 2f);

                float aspiration = 0.035f * Mathf.Sin((time + modulationOffset) * 91f * Mathf.PI * 2f);
                samples[index] =
                    baseAmplitude * envelope * (harmonicFundamental + harmonicSecond + harmonicThird + formantEnvelope + aspiration);
            }

            if (delayedCopySeconds > 0f && delayedCopyGain > 0f)
            {
                int delaySamples = Mathf.Max(1, Mathf.RoundToInt(delayedCopySeconds * sampleRate));
                for (int index = samples.Length - 1; index >= delaySamples; index--)
                {
                    samples[index] += samples[index - delaySamples] * delayedCopyGain;
                }
            }

            if (roomNoiseAmplitude > 0f)
            {
                for (int index = 0; index < samples.Length; index++)
                {
                    float time = index / (float)sampleRate;
                    samples[index] += roomNoiseAmplitude *
                                      (0.62f * Mathf.Sin(time * 37f * Mathf.PI * 2f) +
                                       0.38f * Mathf.Sin((time * 83f * Mathf.PI * 2f) + 0.8f));
                }
            }

            for (int index = 0; index < samples.Length; index++)
            {
                samples[index] = Mathf.Clamp(samples[index], -1f, 1f);
            }

            return samples;
        }

        private static float[] BuildWakeSpeakerAnchorSample(int sampleRate)
        {
            return BuildSpeakerSample(
                sampleRate,
                durationSeconds: 0.58f,
                fundamentalHz: 205f,
                formantOneHz: 740f,
                formantTwoHz: 1360f,
                formantThreeHz: 2350f,
                baseAmplitude: 0.2f,
                modulationOffset: 0.03f,
                delayedCopySeconds: 0f,
                delayedCopyGain: 0f,
                roomNoiseAmplitude: 0.0022f);
        }

        private static float[] BuildSameSpeakerFollowUpSample(int sampleRate)
        {
            return BuildSpeakerSample(
                sampleRate,
                durationSeconds: 0.92f,
                fundamentalHz: 212f,
                formantOneHz: 760f,
                formantTwoHz: 1385f,
                formantThreeHz: 2320f,
                baseAmplitude: 0.19f,
                modulationOffset: 0.11f,
                delayedCopySeconds: 0.006f,
                delayedCopyGain: 0.08f,
                roomNoiseAmplitude: 0.0024f);
        }

        private static float[] BuildDifferentSpeakerFollowUpSample(int sampleRate)
        {
            return BuildSpeakerSample(
                sampleRate,
                durationSeconds: 0.92f,
                fundamentalHz: 152f,
                formantOneHz: 520f,
                formantTwoHz: 1010f,
                formantThreeHz: 1780f,
                baseAmplitude: 0.2f,
                modulationOffset: 0.21f,
                delayedCopySeconds: 0.004f,
                delayedCopyGain: 0.06f,
                roomNoiseAmplitude: 0.0028f);
        }

        private static float[] BuildBorderlineCompactCloseTalkWakeSample(int sampleRate)
        {
            float[] samples = BuildSpeakerSample(
                sampleRate,
                durationSeconds: 0.54f,
                fundamentalHz: 198f,
                formantOneHz: 690f,
                formantTwoHz: 1280f,
                formantThreeHz: 2210f,
                baseAmplitude: 0.155f,
                modulationOffset: 0.07f,
                delayedCopySeconds: 0.012f,
                delayedCopyGain: 0.14f,
                roomNoiseAmplitude: 0.0032f);

            for (int index = 0; index < samples.Length; index++)
            {
                float time = index / (float)sampleRate;
                if (time > 0.3f)
                {
                    samples[index] *= 0.88f;
                }
            }

            return samples;
        }

        [Test]
        public void SpeakerVoiceGuard_PrefersSameSpeakerOverDifferentSpeaker()
        {
            const int sampleRate = 16000;
            const float silenceThreshold = 0.0019f;

            Assert.True(
                WakeWordSpeakerVoiceGuard.TryCreateSignature(
                    BuildWakeSpeakerAnchorSample(sampleRate),
                    sampleRate,
                    silenceThreshold,
                    out WakeWordSpeakerVoiceGuard.SpeakerSignature anchor));
            Assert.True(
                WakeWordSpeakerVoiceGuard.TryCreateSignature(
                    BuildSameSpeakerFollowUpSample(sampleRate),
                    sampleRate,
                    silenceThreshold,
                    out WakeWordSpeakerVoiceGuard.SpeakerSignature sameSpeaker));
            Assert.True(
                WakeWordSpeakerVoiceGuard.TryCreateSignature(
                    BuildDifferentSpeakerFollowUpSample(sampleRate),
                    sampleRate,
                    silenceThreshold,
                    out WakeWordSpeakerVoiceGuard.SpeakerSignature differentSpeaker));

            float sameSpeakerSimilarity = WakeWordSpeakerVoiceGuard.ComputeSimilarity(anchor, sameSpeaker);
            float differentSpeakerSimilarity = WakeWordSpeakerVoiceGuard.ComputeSimilarity(anchor, differentSpeaker);

            Assert.GreaterOrEqual(sameSpeakerSimilarity, 0.78f);
            Assert.Greater(sameSpeakerSimilarity, differentSpeakerSimilarity + 0.12f);
            Assert.LessOrEqual(differentSpeakerSimilarity, 0.72f);
        }

#if (UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN) && !UNITY_WEBGL
        [Test]
        public void MediumConfidenceCompactCloseTalkWake_RescuesBorderlineExactWake()
        {
            MethodInfo method = GetRequiredInstanceMethod(
                typeof(WakeWordListener),
                "CanAcceptMediumConfidenceCompactCloseTalkShortLocalKeyword");

            GameObject gameObject = new GameObject("WakeWordListenerCompactCloseTalkRescueTests");
            try
            {
                const int sampleRate = 16000;
                const float activeSilenceThreshold = 0.0019f;
                WakeWordListener listener = gameObject.AddComponent<WakeWordListener>();
                SetPrivateField(listener, "monitoringSampleRate", sampleRate);
                SetPrivateField(listener, "silenceThreshold", activeSilenceThreshold);

                float[] samples = BuildBorderlineCompactCloseTalkWakeSample(sampleRate);
                float rms = ComputeRms(samples);
                float peak = ComputePeak(samples);

                Assert.True(
                    (bool)method.Invoke(
                        listener,
                        new object[]
                        {
                            "爱莉",
                            ConfidenceLevel.Medium,
                            samples,
                            rms,
                            peak,
                            false,
                        }));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(gameObject);
            }
        }
#endif
    }
}
