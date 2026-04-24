using System;
using System.Reflection;
using System.IO;
using DesktopAI;
using NUnit.Framework;
using UnityEngine;

namespace DesktopAI.Tests.Editor
{
    public sealed class WakeWordListenerEditorTests
    {
        private static MethodInfo GetRequiredMethod(string name)
        {
            MethodInfo method = typeof(WakeWordListener).GetMethod(
                name,
                BindingFlags.NonPublic | BindingFlags.Static);

            Assert.NotNull(method, $"Expected WakeWordListener.{name} to exist.");
            return method;
        }

        private static MethodInfo GetRequiredMainSceneControllerMethod(string name)
        {
            MethodInfo method = typeof(MainSceneController).GetMethod(
                name,
                BindingFlags.NonPublic | BindingFlags.Static);

            Assert.NotNull(method, $"Expected MainSceneController.{name} to exist.");
            return method;
        }

        private static MethodInfo GetRequiredMainSceneControllerInstanceMethod(string name)
        {
            MethodInfo method = typeof(MainSceneController).GetMethod(
                name,
                BindingFlags.NonPublic | BindingFlags.Instance);

            Assert.NotNull(method, $"Expected MainSceneController.{name} instance method to exist.");
            return method;
        }

        private static MethodInfo GetRequiredAudioManagerStaticMethod(string name)
        {
            MethodInfo method = typeof(AudioManager).GetMethod(
                name,
                BindingFlags.NonPublic | BindingFlags.Static);

            Assert.NotNull(method, $"Expected AudioManager.{name} static method to exist.");
            return method;
        }

        private static object CreateConversationTurnRequest(int displayId, string command = "测试命令")
        {
            Type turnType = typeof(MainSceneController).GetNestedType(
                "ConversationTurnRequest",
                BindingFlags.NonPublic);
            Assert.NotNull(turnType, "Expected MainSceneController.ConversationTurnRequest to exist.");

            ConstructorInfo constructor = turnType.GetConstructor(
                BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance,
                binder: null,
                new[]
                {
                    typeof(int),
                    typeof(string),
                    typeof(string),
                    typeof(int),
                    typeof(string),
                    typeof(string),
                },
                modifiers: null);
            Assert.NotNull(constructor, "Expected ConversationTurnRequest constructor to exist.");

            return constructor.Invoke(
                new object[]
                {
                    displayId,
                    command,
                    "thread-test",
                    1,
                    "typed",
                    command,
                });
        }

        private static MethodInfo GetRequiredInstanceMethod(string name)
        {
            MethodInfo method = typeof(WakeWordListener).GetMethod(
                name,
                BindingFlags.NonPublic | BindingFlags.Instance);

            Assert.NotNull(method, $"Expected WakeWordListener.{name} to exist.");
            return method;
        }

        private static void SetPrivateField(object target, string name, object value)
        {
            FieldInfo field = typeof(WakeWordListener).GetField(
                name,
                BindingFlags.NonPublic | BindingFlags.Instance);

            Assert.NotNull(field, $"Expected WakeWordListener.{name} field to exist.");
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
                short pcmSample = (short)Mathf.Clamp(
                    Mathf.RoundToInt(samples[index] * short.MaxValue),
                    short.MinValue,
                    short.MaxValue);
                writer.Write(pcmSample);
            }

            writer.Flush();
            return stream.ToArray();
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

        private static float ComputeWindowedRms(float[] samples, int startIndex, int length)
        {
            int clampedStart = Mathf.Clamp(startIndex, 0, Mathf.Max(0, samples.Length - 1));
            int clampedEnd = Mathf.Clamp(clampedStart + Mathf.Max(0, length), clampedStart, samples.Length);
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

        private static float[] BuildFocusedNearFieldWakeSamples(int sampleRate)
        {
            int sampleCount = Mathf.RoundToInt(sampleRate * 0.52f);
            float[] samples = new float[sampleCount];

            AddWindowedBurst(samples, sampleRate, 0.065f, 0.085f, 0.34f, 185f, 520f);
            AddWindowedBurst(samples, sampleRate, 0.175f, 0.105f, 0.29f, 235f, 660f);
            AddLowRoomNoise(samples, sampleRate, 0.0022f);
            return ClampSamples(samples);
        }

        private static float[] BuildDiffuseFarFieldWakeSamples(int sampleRate)
        {
            int sampleCount = Mathf.RoundToInt(sampleRate * 0.52f);
            float[] samples = new float[sampleCount];

            float[] burstStarts =
            {
                0.03f,
                0.09f,
                0.15f,
                0.22f,
                0.29f,
                0.36f,
            };

            for (int index = 0; index < burstStarts.Length; index++)
            {
                float amplitude = index % 2 == 0 ? 0.12f : 0.105f;
                AddWindowedBurst(samples, sampleRate, burstStarts[index], 0.08f, amplitude, 175f, 430f);
            }

            AddDelayedCopy(samples, sampleRate, 0.03f, 0.48f);
            AddDelayedCopy(samples, sampleRate, 0.058f, 0.24f);
            AddLowRoomNoise(samples, sampleRate, 0.0035f);
            return ClampSamples(samples);
        }

        private static void AddWindowedBurst(
            float[] samples,
            int sampleRate,
            float startSeconds,
            float durationSeconds,
            float amplitude,
            float baseFrequency,
            float harmonicFrequency)
        {
            int startSample = Mathf.Clamp(Mathf.RoundToInt(startSeconds * sampleRate), 0, samples.Length - 1);
            int burstSampleCount = Mathf.Clamp(
                Mathf.RoundToInt(durationSeconds * sampleRate),
                1,
                samples.Length - startSample);

            for (int index = 0; index < burstSampleCount; index++)
            {
                float normalized = burstSampleCount <= 1 ? 1f : index / (burstSampleCount - 1f);
                float envelope = 0.5f - (0.5f * Mathf.Cos(normalized * Mathf.PI));
                float time = (startSample + index) / (float)sampleRate;
                float voiced = (0.72f * Mathf.Sin(time * baseFrequency * Mathf.PI * 2f)) +
                               (0.28f * Mathf.Sin(time * harmonicFrequency * Mathf.PI * 2f));
                float breath = 0.16f * Mathf.Sin(time * 71f * Mathf.PI * 2f);
                samples[startSample + index] += amplitude * envelope * (voiced + breath);
            }
        }

        private static void AddDelayedCopy(float[] samples, int sampleRate, float delaySeconds, float gain)
        {
            int delaySamples = Mathf.Max(1, Mathf.RoundToInt(delaySeconds * sampleRate));
            for (int index = samples.Length - 1; index >= delaySamples; index--)
            {
                samples[index] += samples[index - delaySamples] * gain;
            }
        }

        private static void AddLowRoomNoise(float[] samples, int sampleRate, float amplitude)
        {
            for (int index = 0; index < samples.Length; index++)
            {
                float time = index / (float)sampleRate;
                samples[index] += amplitude *
                                  (0.62f * Mathf.Sin(time * 37f * Mathf.PI * 2f) +
                                   0.38f * Mathf.Sin((time * 83f * Mathf.PI * 2f) + 0.8f));
            }
        }

        private static float[] ClampSamples(float[] samples)
        {
            for (int index = 0; index < samples.Length; index++)
            {
                samples[index] = Mathf.Clamp(samples[index], -1f, 1f);
            }

            return samples;
        }

        [Test]
        public void MonitoringPriority_PrefersPhysicalArrayMic_OverEarbudsAndVirtualDevices()
        {
            MethodInfo method = GetRequiredMethod("GetMonitoringDevicePriorityScore");

            int arrayScore = (int)method.Invoke(null, new object[] { "麦克风阵列 (Realtek(R) Audio)" });
            int earbudsScore = (int)method.Invoke(null, new object[] { "耳机 (EarPods)" });
            int virtualScore = (int)method.Invoke(null, new object[] { "麦克风阵列 (网易虚拟音频设备)" });

            Assert.Greater(arrayScore, earbudsScore);
            Assert.Greater(earbudsScore, virtualScore);
        }

        [Test]
        public void OutputRecovery_FallbackStops_WhenNoMicrophonesRemainEnumerated()
        {
            MethodInfo method = GetRequiredMethod("CanTryAdditionalMonitoringDevicesAfterOutputRecovery");

            Assert.False((bool)method.Invoke(null, new object[] { true, 0 }));
            Assert.True((bool)method.Invoke(null, new object[] { true, 2 }));
            Assert.False((bool)method.Invoke(null, new object[] { false, 2 }));
        }

        [Test]
        public void OutputRecovery_PreflightSkipsReset_WhenNoMicrophonesAreEnumerated()
        {
            MethodInfo method = GetRequiredMethod("ShouldAttemptOutputRecoveryAfterMonitoringStartFailure");

            Assert.False((bool)method.Invoke(null, new object[] { 0 }));
            Assert.True((bool)method.Invoke(null, new object[] { 1 }));
            Assert.True((bool)method.Invoke(null, new object[] { 3 }));
        }

        [Test]
        public void MonitoringDeviceLookup_MatchesIgnoringCaseAndWhitespace()
        {
            MethodInfo method = GetRequiredMethod("HasMicrophoneDevice");

            string[] devices =
            {
                "  麦克风阵列 (Realtek(R) Audio)  ",
                "USB Mic",
            };

            Assert.True((bool)method.Invoke(null, new object[] { "麦克风阵列 (REALTEK(R) AUDIO)", devices }));
            Assert.True((bool)method.Invoke(null, new object[] { "usb mic", devices }));
            Assert.False((bool)method.Invoke(null, new object[] { "Missing Mic", devices }));
        }

        [Test]
        public void MonitoringStartCandidates_DropStaleDeviceNamesWhenEnumerationIsEmpty()
        {
            MethodInfo method = GetRequiredMethod("BuildMonitoringStartDeviceCandidates");

            string[] candidates = (string[])method.Invoke(
                null,
                new object[]
                {
                    "麦克风阵列 (Realtek(R) Audio)",
                    "麦克风阵列 (Realtek(R) Audio)",
                    new string[0],
                });

            Assert.IsEmpty(candidates);
        }

        [Test]
        public void TypedTurns_SuspendWakeWordListeningDuringPlayback()
        {
            MethodInfo method = GetRequiredMainSceneControllerMethod("ShouldSuspendWakeWordListeningForInputSource");

            Assert.True((bool)method.Invoke(null, new object[] { "typed" }));
            Assert.True((bool)method.Invoke(null, new object[] { "Typed" }));
            Assert.False((bool)method.Invoke(null, new object[] { "voice" }));
            Assert.False((bool)method.Invoke(null, new object[] { null }));
        }

        [Test]
        public void ConversationTurns_DoNotInjectOrdinalCompletionPrefixIntoSpeech()
        {
            MethodInfo method = GetRequiredMainSceneControllerMethod("BuildConversationTurnSpeechPrefix");
            object turn = CreateConversationTurnRequest(1, "打开浏览器");

            Assert.AreEqual(string.Empty, (string)method.Invoke(null, new[] { turn }));
        }

        [Test]
        public void SpeechPresentation_ComputesWakeWordSuspendWindowFromDuration()
        {
            MethodInfo method = GetRequiredMainSceneControllerMethod("GetWakeWordListeningSuspendSecondsForPresentation");

            Assert.AreEqual(1.8f, (float)method.Invoke(null, new object[] { 0f }));
            Assert.AreEqual(1.8f, (float)method.Invoke(null, new object[] { 0.4f }));
            Assert.AreEqual(3.3f, (float)method.Invoke(null, new object[] { 2.5f }));
            Assert.AreEqual(30f, (float)method.Invoke(null, new object[] { 60f }));
        }

        [Test]
        public void ConversationTurns_ResolveModeAwareConcurrencyLimit()
        {
            MethodInfo method = GetRequiredMainSceneControllerMethod("ResolveMaxConcurrentConversationTurns");

            Assert.AreEqual(1, (int)method.Invoke(null, new object[] { "chat" }));
            Assert.AreEqual(1, (int)method.Invoke(null, new object[] { "companion" }));
            Assert.AreEqual(3, (int)method.Invoke(null, new object[] { "coding" }));
        }

        [Test]
        public void LocalKeywordRecognizerPhrases_ContainCoreVariantsAndLongName()
        {
            MethodInfo method = typeof(WakeWordListener).GetMethod(
                "BuildLocalKeywordRecognizerPhrases",
                BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(method, "Expected WakeWordListener.BuildLocalKeywordRecognizerPhrases to exist.");

            GameObject gameObject = new GameObject("WakeWordListenerEditorTests");
            try
            {
                WakeWordListener listener = gameObject.AddComponent<WakeWordListener>();
                string[] phrases = (string[])method.Invoke(listener, null);

                CollectionAssert.Contains(phrases, "爱莉");
                CollectionAssert.Contains(phrases, "艾莉");
                CollectionAssert.Contains(phrases, "爱莉希雅");
                Assert.GreaterOrEqual(phrases.Length, 16);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(gameObject);
            }
        }

        [Test]
        public void NearFieldShortLocalKeywordSignature_AcceptsFocusedCloseTalkWake()
        {
            MethodInfo method = GetRequiredInstanceMethod("HasReliableNearFieldShortLocalKeywordSignature");
            GameObject gameObject = new GameObject("WakeWordListenerNearFieldAcceptTests");
            try
            {
                const int sampleRate = 16000;
                const float activeSilenceThreshold = 0.0019f;
                WakeWordListener listener = gameObject.AddComponent<WakeWordListener>();
                SetPrivateField(listener, "monitoringSampleRate", sampleRate);
                SetPrivateField(listener, "silenceThreshold", activeSilenceThreshold);

                float[] samples = BuildFocusedNearFieldWakeSamples(sampleRate);
                float rms = ComputeRms(samples);
                float peak = ComputePeak(samples);

                Assert.True((bool)method.Invoke(listener, new object[] { samples, rms, peak, activeSilenceThreshold }));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(gameObject);
            }
        }

        [Test]
        public void NearFieldShortLocalKeywordSignature_RejectsDiffuseFarFieldSpeech()
        {
            MethodInfo method = GetRequiredInstanceMethod("HasReliableNearFieldShortLocalKeywordSignature");
            GameObject gameObject = new GameObject("WakeWordListenerNearFieldRejectTests");
            try
            {
                const int sampleRate = 16000;
                const float activeSilenceThreshold = 0.0019f;
                WakeWordListener listener = gameObject.AddComponent<WakeWordListener>();
                SetPrivateField(listener, "monitoringSampleRate", sampleRate);
                SetPrivateField(listener, "silenceThreshold", activeSilenceThreshold);

                float[] samples = BuildDiffuseFarFieldWakeSamples(sampleRate);
                float rms = ComputeRms(samples);
                float peak = ComputePeak(samples);

                Assert.Greater(rms, 0.01f);
                Assert.Greater(peak, 0.09f);
                Assert.False((bool)method.Invoke(listener, new object[] { samples, rms, peak, activeSilenceThreshold }));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(gameObject);
            }
        }

        [Test]
        public void NormalizeWakeTriggerForDispatch_PreservesRecognizedWakeAliasTranscript()
        {
            MethodInfo method = GetRequiredInstanceMethod("NormalizeWakeTriggerForDispatch");
            GameObject gameObject = new GameObject("WakeWordListenerNormalizeAliasTests");
            try
            {
                WakeWordListener listener = gameObject.AddComponent<WakeWordListener>();
                object[] parameters = { "阿丽", "阿丽" };

                method.Invoke(listener, parameters);

                Assert.AreEqual("阿丽", (string)parameters[0]);
                Assert.IsNull(parameters[1]);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(gameObject);
            }
        }

        [Test]
        public void AssistantStreamGapHold_HoldsWakeResume_WhileAwaitingFinalChunk()
        {
            MethodInfo method = GetRequiredMainSceneControllerInstanceMethod("ShouldHoldWakeWordResumeForAssistantStream");
            FieldInfo awaitingField = typeof(MainSceneController).GetField(
                "assistantStreamAwaitingFinalChunk",
                BindingFlags.NonPublic | BindingFlags.Instance);
            FieldInfo streamIdField = typeof(MainSceneController).GetField(
                "activeAssistantStreamId",
                BindingFlags.NonPublic | BindingFlags.Instance);
            FieldInfo queuedAtField = typeof(MainSceneController).GetField(
                "lastAssistantStreamChunkQueuedAt",
                BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(awaitingField);
            Assert.NotNull(streamIdField);
            Assert.NotNull(queuedAtField);

            GameObject gameObject = new GameObject("MainSceneControllerStreamHoldTests");
            try
            {
                MainSceneController controller = gameObject.AddComponent<MainSceneController>();
                awaitingField.SetValue(controller, true);
                streamIdField.SetValue(controller, "stream-gap-hold");
                queuedAtField.SetValue(controller, Time.unscaledTime);

                Assert.True((bool)method.Invoke(controller, null));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(gameObject);
            }
        }

        [Test]
        public void AssistantStreamGapHold_ResetsState_WhenGapTimeoutExpires()
        {
            MethodInfo method = GetRequiredMainSceneControllerInstanceMethod("ShouldHoldWakeWordResumeForAssistantStream");
            FieldInfo awaitingField = typeof(MainSceneController).GetField(
                "assistantStreamAwaitingFinalChunk",
                BindingFlags.NonPublic | BindingFlags.Instance);
            FieldInfo streamIdField = typeof(MainSceneController).GetField(
                "activeAssistantStreamId",
                BindingFlags.NonPublic | BindingFlags.Instance);
            FieldInfo queuedAtField = typeof(MainSceneController).GetField(
                "lastAssistantStreamChunkQueuedAt",
                BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(awaitingField);
            Assert.NotNull(streamIdField);
            Assert.NotNull(queuedAtField);

            GameObject gameObject = new GameObject("MainSceneControllerStreamResetTests");
            try
            {
                MainSceneController controller = gameObject.AddComponent<MainSceneController>();
                awaitingField.SetValue(controller, true);
                streamIdField.SetValue(controller, "stream-gap-timeout");
                queuedAtField.SetValue(controller, Time.unscaledTime - 100f);

                Assert.False((bool)method.Invoke(controller, null));
                Assert.False((bool)awaitingField.GetValue(controller));
                Assert.AreEqual(string.Empty, (string)streamIdField.GetValue(controller));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(gameObject);
            }
        }

        [Test]
        public void AudioTailFade_ForcesLastSampleToSilence()
        {
            MethodInfo method = GetRequiredAudioManagerStaticMethod("ApplyPlaybackEdgeFade");

            int sampleRate = 16000;
            float[] samples = new float[sampleRate];
            for (int index = 0; index < samples.Length; index++)
            {
                float time = index / (float)sampleRate;
                samples[index] = 0.45f * Mathf.Sin(time * 440f * Mathf.PI * 2f);
            }

            method.Invoke(null, new object[] { samples, sampleRate, 1 });

            Assert.AreEqual(0f, samples[samples.Length - 1]);
        }

        [Test]
        public void AudioClipCreation_PreservesLowEnergySpeechTransitionsWithoutFrontEndRegating()
        {
            GameObject gameObject = new GameObject("AudioManagerTransitionPreservationTests");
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

                Assert.Greater(
                    ComputeWindowedRms(samples, 0, leadSpeechSamples),
                    0.09f,
                    "Expected voiced speech to remain audible instead of being mistaken for low-level noise.");
                Assert.Greater(
                    ComputeWindowedRms(samples, fricativeStart, fricativeLength),
                    0.009f,
                    "Expected low-energy consonant-like transitions to survive clip creation.");
                Assert.Greater(
                    ComputeWindowedRms(samples, trailingSpeechStart, trailingSpeechLength),
                    0.085f,
                    "Expected later speech frames to remain intact after clip creation.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(gameObject);
            }
        }
    }
}
