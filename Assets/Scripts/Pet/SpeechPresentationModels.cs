using UnityEngine;

namespace DesktopAI
{
    public enum SpeechPresentationMode
    {
        TextEstimate = 0,
        AudioPlayback = 1,
    }

    public enum SpeechAudioBoundaryStyle
    {
        Standalone = 0,
        StreamStart = 1,
        StreamMiddle = 2,
        StreamEnd = 3,
    }

    public sealed class SpeechPresentationRequest
    {
        public SpeechPresentationRequest(
            string text,
            byte[] audioData = null,
            string audioContentType = null,
            float? preferredDurationSeconds = null,
            string lipSyncPayload = null,
            string lipSyncPayloadFormat = null,
            string streamId = null,
            bool isStreamContinuation = false,
            bool isFinalStreamChunk = true)
        {
            Text = text ?? string.Empty;
            AudioData = audioData;
            AudioContentType = string.IsNullOrWhiteSpace(audioContentType) ? "audio/wav" : audioContentType.Trim();
            PreferredDurationSeconds = preferredDurationSeconds;
            LipSyncPayload = lipSyncPayload;
            LipSyncPayloadFormat = lipSyncPayloadFormat;
            StreamId = string.IsNullOrWhiteSpace(streamId) ? string.Empty : streamId.Trim();
            IsStreamContinuation = !string.IsNullOrWhiteSpace(StreamId) && isStreamContinuation;
            IsFinalStreamChunk = string.IsNullOrWhiteSpace(StreamId) || isFinalStreamChunk;
        }

        public string Text { get; }
        public byte[] AudioData { get; }
        public string AudioContentType { get; }
        public float? PreferredDurationSeconds { get; }
        public string LipSyncPayload { get; }
        public string LipSyncPayloadFormat { get; }
        public string StreamId { get; }
        public bool IsStreamContinuation { get; }
        public bool IsFinalStreamChunk { get; }

        public bool HasAudio => AudioData != null && AudioData.Length > 0;
        public bool IsStreamChunk => !string.IsNullOrWhiteSpace(StreamId);
        public SpeechAudioBoundaryStyle AudioBoundaryStyle => ResolveAudioBoundaryStyle();

        public static SpeechPresentationRequest FromText(
            string text,
            float? preferredDurationSeconds = null,
            string streamId = null,
            bool isStreamContinuation = false,
            bool isFinalStreamChunk = true)
        {
            return new SpeechPresentationRequest(
                text,
                preferredDurationSeconds: preferredDurationSeconds,
                streamId: streamId,
                isStreamContinuation: isStreamContinuation,
                isFinalStreamChunk: isFinalStreamChunk);
        }

        private SpeechAudioBoundaryStyle ResolveAudioBoundaryStyle()
        {
            if (!IsStreamChunk)
            {
                return SpeechAudioBoundaryStyle.Standalone;
            }

            if (!IsStreamContinuation)
            {
                return IsFinalStreamChunk
                    ? SpeechAudioBoundaryStyle.Standalone
                    : SpeechAudioBoundaryStyle.StreamStart;
            }

            return IsFinalStreamChunk
                ? SpeechAudioBoundaryStyle.StreamEnd
                : SpeechAudioBoundaryStyle.StreamMiddle;
        }
    }

    public sealed class SpeechPresentationSession
    {
        public SpeechPresentationSession(
            string displayText,
            float durationSeconds,
            SpeechPresentationMode mode,
            AudioSource audioSource = null,
            string lipSyncPayload = null,
            string lipSyncPayloadFormat = null)
        {
            DisplayText = displayText ?? string.Empty;
            DurationSeconds = Mathf.Max(0.1f, durationSeconds);
            Mode = mode;
            AudioSource = audioSource;
            LipSyncPayload = lipSyncPayload;
            LipSyncPayloadFormat = lipSyncPayloadFormat;
        }

        public string DisplayText { get; }
        public float DurationSeconds { get; }
        public SpeechPresentationMode Mode { get; }
        public AudioSource AudioSource { get; }
        public string LipSyncPayload { get; }
        public string LipSyncPayloadFormat { get; }

        public bool UsesAudio => Mode == SpeechPresentationMode.AudioPlayback && AudioSource != null;
    }
}
