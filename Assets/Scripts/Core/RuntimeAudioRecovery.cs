using System;
using UnityEngine;

namespace DesktopAI
{
    internal static class RuntimeAudioRecovery
    {
        private const float RecoveryAttemptCooldownSeconds = 1.5f;
        private static float lastRecoveryAttemptRealtime = -999f;

        public static bool IsOutputDeviceInitializationFailure(Exception exception)
        {
            return IsOutputDeviceInitializationFailure(exception != null ? exception.Message : null);
        }

        public static bool IsOutputDeviceInitializationFailure(string message)
        {
            string normalized = string.IsNullOrWhiteSpace(message)
                ? string.Empty
                : message.Trim().ToLowerInvariant();

            return normalized.Contains("initializing output device") ||
                   normalized.Contains("error initializing output device") ||
                   normalized.Contains("output device") ||
                   normalized.Contains("audiosettings.reset") ||
                   normalized.Contains("audio output recovery") ||
                   normalized.Contains("unity audio output");
        }

        public static bool TryRecoverOutputDevice(string owner, out string details)
        {
            float now = Time.realtimeSinceStartup;
            if (now - lastRecoveryAttemptRealtime < RecoveryAttemptCooldownSeconds)
            {
                float remaining = RecoveryAttemptCooldownSeconds - (now - lastRecoveryAttemptRealtime);
                details = $"Skipped duplicate AudioSettings.Reset attempt ({remaining:F2}s cooldown remaining). {DescribeAudioState()}";
                return false;
            }

            lastRecoveryAttemptRealtime = now;

            try
            {
                AudioConfiguration beforeConfiguration = AudioSettings.GetConfiguration();
                bool wasPaused = AudioListener.pause;
                AudioListener.pause = false;

                bool reset = AudioSettings.Reset(beforeConfiguration);
                AudioConfiguration afterConfiguration = AudioSettings.GetConfiguration();
                int microphoneDeviceCount = GetAvailableMicrophoneDeviceCount();
                bool recovered = reset && microphoneDeviceCount > 0;
                details =
                    $"AudioSettings.Reset(beforeSampleRate={beforeConfiguration.sampleRate}, beforeDspBufferSize={beforeConfiguration.dspBufferSize}, " +
                    $"beforeSpeakerMode={beforeConfiguration.speakerMode}, afterSampleRate={afterConfiguration.sampleRate}, " +
                    $"afterDspBufferSize={afterConfiguration.dspBufferSize}, afterSpeakerMode={afterConfiguration.speakerMode}, " +
                    $"wasPaused={wasPaused}, microphoneDevices={microphoneDeviceCount}) => {reset}. {DescribeAudioState()}";

                if (!recovered)
                {
                    Debug.LogWarning(
                        !reset
                            ? $"{owner} Unity audio output reset returned false."
                            : $"{owner} Unity audio output reset completed, but microphone enumeration is still unavailable.");
                }

                return recovered;
            }
            catch (Exception exception)
            {
                details = exception.Message;
                Debug.LogWarning($"{owner} Unity audio output recovery failed. {exception.Message}");
                return false;
            }
        }

        public static string DescribeAudioState()
        {
            try
            {
                AudioConfiguration configuration = AudioSettings.GetConfiguration();
                return
                    $"AudioState(sampleRate={configuration.sampleRate}, dspBufferSize={configuration.dspBufferSize}, " +
                    $"speakerMode={configuration.speakerMode}, listenerPaused={AudioListener.pause})";
            }
            catch (Exception exception)
            {
                return $"AudioState(unavailable: {exception.Message})";
            }
        }

        private static int GetAvailableMicrophoneDeviceCount()
        {
            try
            {
                return Microphone.devices?.Length ?? 0;
            }
            catch
            {
                return 0;
            }
        }
    }
}
