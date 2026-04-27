using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace DesktopAI
{
    /// <summary>
    /// Audio manager for playing TTS audio and managing sound
    /// </summary>
    public class AudioManager : MonoBehaviour
    {
        private const float MinimumAudibleVolume = 0.0001f;
        private const float PlaybackFadeInSeconds = 0.012f;
        // The backend already strips true sentence-end buzz, so the frontend only needs
        // a short click-suppression taper here. A long tail fade audibly eats the final
        // syllable and makes sentence-ending characters sound buzzy or over-accented.
        private const float PlaybackFadeOutSeconds = 0.015f;
        private const int PlaybackFadeInMinFrames = 16;
        private const int PlaybackFadeOutMinFrames = 24;
        private const float ContinuationFadeInSeconds = 0.008f;
        private const float ContinuationFadeOutSeconds = 0.008f;
        private const int ContinuationFadeInMinFrames = 32;
        private const int ContinuationFadeOutMinFrames = 24;
        private const float DelayedTrailingArtifactActiveThreshold = 180f / 32768f;
        private const float DelayedTrailingArtifactMinPreGapSeconds = 0.012f;
        private const float DelayedTrailingArtifactMaxInternalGapSeconds = 0.04f;
        private const float DelayedTrailingArtifactMinPaddingSeconds = 0.08f;
        private const float DelayedTrailingArtifactMaxRegionSeconds = 0.12f;
        private const float DelayedTrailingArtifactMaxActiveSeconds = 0.06f;
        private const float DelayedTrailingArtifactMaxExtendedActiveSeconds = 0.10f;
        private const float DelayedTrailingArtifactMinContextRms = 0.018f;
        private const float DelayedTrailingArtifactMinPeak = 900f / 32768f;
        private const float DelayedTrailingArtifactMinDifferenceEnergyRatio = 0.30f;
        private const float DelayedTrailingArtifactMaxIgnoredContextResidueSeconds = 0.002f;
        private const int DelayedTrailingArtifactMinIgnoredContextResidueFrames = 24;
        private const int PlaybackStartProbeDelayMilliseconds = 30;
        private const float PlaybackStartProbeMinimumClipLengthSeconds = 0.05f;
        private AudioSource audioSource;
        private AudioClip currentClip;
        private int playbackVersion;

        public event Action OnAudioStarted;
        public event Action OnAudioFinished;

        private void Awake()
        {
            EnsureOutputSourceReady();
        }

        public void PlayAudioAsync(AudioClip clip)
        {
            _ = PlayAudioClipAsync(clip);
        }

        public async Task PlayAudioClipAsync(AudioClip clip, CancellationToken cancellationToken = default)
        {
            if (clip == null)
            {
                Debug.LogWarning("AudioManager: Null AudioClip provided");
                return;
            }

            EnsureOutputSourceReady();
            cancellationToken.ThrowIfCancellationRequested();
            int activePlaybackVersion = ++playbackVersion;
            currentClip = clip;
            audioSource.clip = currentClip;
            StartPlaybackWithRecovery(activePlaybackVersion, currentClip);
            await ProbePlaybackStartAsync(activePlaybackVersion, currentClip, cancellationToken);
            OnAudioStarted?.Invoke();

            bool completed = false;
            try
            {
                while (audioSource != null && audioSource.isPlaying && activePlaybackVersion == playbackVersion)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await Task.Delay(50, cancellationToken);
                }

                completed = activePlaybackVersion == playbackVersion;
            }
            catch (OperationCanceledException)
            {
                if (activePlaybackVersion == playbackVersion && audioSource != null)
                {
                    audioSource.Stop();
                }

                throw;
            }
            finally
            {
                if (completed)
                {
                    OnAudioFinished?.Invoke();
                }
            }
        }

        public async Task<AudioClip> CreateClipAsync(byte[] audioData, CancellationToken cancellationToken = default)
        {
            return await CreateClipAsync(audioData, null, SpeechAudioBoundaryStyle.Standalone, cancellationToken);
        }

        public async Task<AudioClip> CreateClipAsync(
            byte[] audioData,
            string audioContentType,
            CancellationToken cancellationToken = default)
        {
            return await CreateClipAsync(audioData, audioContentType, SpeechAudioBoundaryStyle.Standalone, cancellationToken);
        }

        public async Task<AudioClip> CreateClipAsync(
            byte[] audioData,
            string audioContentType,
            SpeechAudioBoundaryStyle boundaryStyle,
            CancellationToken cancellationToken = default)
        {
            if (audioData == null || audioData.Length == 0)
            {
                Debug.LogWarning("AudioManager: Empty audio data");
                return null;
            }

            ParsedWavData parsed = await ParseWavAsync(audioData, audioContentType, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (parsed == null)
            {
                string normalizedContentType = string.IsNullOrWhiteSpace(audioContentType)
                    ? "(unknown)"
                    : audioContentType.Trim().ToLowerInvariant();
                Debug.LogWarning(
                    $"AudioManager: Failed to parse audio clip payload. contentType={normalizedContentType}, bytes={audioData.Length}.");
                return null;
            }

            return CreateAudioClip(parsed, boundaryStyle);
        }

        /// <summary>
        /// Play audio from byte array (WAV format)
        /// </summary>
        public async Task PlayAudioDataAsync(byte[] audioData, CancellationToken cancellationToken = default)
        {
            try
            {
                AudioClip clip = await CreateClipAsync(audioData, cancellationToken);
                if (clip != null)
                {
                    await PlayAudioClipAsync(clip, cancellationToken);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception e)
            {
                Debug.LogError($"AudioManager: Failed to play audio - {e.Message}");
            }
        }

        private void EnsureOutputSourceReady()
        {
            audioSource = GetComponent<AudioSource>();
            if (audioSource == null)
            {
                audioSource = gameObject.AddComponent<AudioSource>();
            }

            ConfigureOutputSource(audioSource);
        }

        private static void ConfigureOutputSource(AudioSource outputSource)
        {
            if (outputSource == null)
            {
                return;
            }

            outputSource.enabled = true;
            outputSource.playOnAwake = false;
            outputSource.loop = false;
            outputSource.mute = false;
            if (outputSource.volume <= MinimumAudibleVolume)
            {
                outputSource.volume = 1f;
            }

            outputSource.spatialBlend = 0f;
            outputSource.dopplerLevel = 0f;
            outputSource.panStereo = 0f;
        }

        private void StartPlaybackWithRecovery(int activePlaybackVersion, AudioClip clip)
        {
            if (audioSource == null || clip == null)
            {
                return;
            }

            try
            {
                audioSource.Play();
            }
            catch (Exception exception) when (RuntimeAudioRecovery.IsOutputDeviceInitializationFailure(exception))
            {
                string recoveryDetails = string.Empty;
                RuntimeAudioRecovery.TryRecoverOutputDevice("[AudioManager]", out recoveryDetails);
                Debug.LogWarning(
                    $"AudioManager: Audio output failed to start playback for clip '{clip.name}'. {exception.Message} {recoveryDetails}".Trim());

                if (activePlaybackVersion != playbackVersion)
                {
                    return;
                }

                EnsureOutputSourceReady();
                audioSource.clip = clip;
                audioSource.Play();
            }
        }

        private async Task ProbePlaybackStartAsync(
            int activePlaybackVersion,
            AudioClip clip,
            CancellationToken cancellationToken)
        {
            if (clip == null ||
                clip.length <= PlaybackStartProbeMinimumClipLengthSeconds ||
                audioSource == null)
            {
                return;
            }

            await Task.Delay(PlaybackStartProbeDelayMilliseconds, cancellationToken);
            if (activePlaybackVersion != playbackVersion ||
                audioSource == null ||
                currentClip != clip ||
                audioSource.isPlaying)
            {
                return;
            }

            string recoveryDetails = string.Empty;
            bool recoveredOutput = RuntimeAudioRecovery.TryRecoverOutputDevice("[AudioManager]", out recoveryDetails);
            Debug.LogWarning(
                $"AudioManager: Playback did not enter the playing state for clip '{clip.name}' ({clip.length:F2}s). " +
                $"Attempting Unity audio recovery. recovered={recoveredOutput}. {recoveryDetails}");

            if (activePlaybackVersion != playbackVersion)
            {
                return;
            }

            EnsureOutputSourceReady();
            audioSource.clip = clip;
            audioSource.Play();

            await Task.Delay(PlaybackStartProbeDelayMilliseconds, cancellationToken);
            if (activePlaybackVersion != playbackVersion || audioSource == null || currentClip != clip)
            {
                return;
            }

            if (!audioSource.isPlaying)
            {
                Debug.LogWarning(
                    $"AudioManager: Playback is still inactive after recovery for clip '{clip.name}'. " +
                    $"{RuntimeAudioRecovery.DescribeAudioState()}");
            }
        }

        private async Task<ParsedWavData> ParseWavAsync(
            byte[] wavData,
            string audioContentType,
            CancellationToken cancellationToken = default)
        {
            return await Task.Run(() =>
            {
                if (wavData == null || wavData.Length < 12)
                {
                    return null;
                }

                if (!LooksLikeWavPayload(wavData))
                {
                    string normalizedContentType = string.IsNullOrWhiteSpace(audioContentType)
                        ? "(unknown)"
                        : audioContentType.Trim().ToLowerInvariant();
                    Debug.LogWarning(
                        $"AudioManager: Unsupported audio payload. contentType={normalizedContentType}, bytes={wavData.Length}. " +
                        "Expected a RIFF/WAVE stream.");
                    return null;
                }

                int cursor = 12;
                short audioFormat = 0;
                int channels = 0;
                int sampleRate = 0;
                int bitsPerSample = 0;
                int dataOffset = -1;
                int dataSize = 0;

                while (cursor + 8 <= wavData.Length)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string chunkId = ReadChunkId(wavData, cursor);
                    int rawChunkSize = BitConverter.ToInt32(wavData, cursor + 4);
                    if (rawChunkSize < 0)
                    {
                        return null;
                    }

                    int chunkDataOffset = cursor + 8;
                    if (chunkDataOffset > wavData.Length)
                    {
                        return null;
                    }

                    int chunkSize = Mathf.Min(rawChunkSize, wavData.Length - chunkDataOffset);
                    if (chunkId == "fmt ")
                    {
                        if (chunkSize < 16)
                        {
                            return null;
                        }

                        audioFormat = BitConverter.ToInt16(wavData, chunkDataOffset);
                        channels = BitConverter.ToInt16(wavData, chunkDataOffset + 2);
                        sampleRate = BitConverter.ToInt32(wavData, chunkDataOffset + 4);
                        bitsPerSample = BitConverter.ToInt16(wavData, chunkDataOffset + 14);
                    }
                    else if (chunkId == "data")
                    {
                        dataOffset = chunkDataOffset;
                        dataSize = chunkSize;
                        break;
                    }

                    long nextChunk = (long)chunkDataOffset + chunkSize + (chunkSize & 1);
                    if (nextChunk <= cursor || nextChunk > int.MaxValue)
                    {
                        break;
                    }

                    cursor = (int)nextChunk;
                }

                if (dataOffset < 0 || dataSize <= 0 || channels <= 0 || sampleRate <= 0)
                {
                    return null;
                }

                bool isPcm = audioFormat == 1;
                bool isFloat = audioFormat == 3;
                if (!isPcm && !isFloat)
                {
                    Debug.LogWarning($"AudioManager: Unsupported WAV audio format={audioFormat}.");
                    return null;
                }

                int bytesPerSample = bitsPerSample / 8;
                if (bytesPerSample <= 0)
                {
                    return null;
                }

                if (isFloat && bitsPerSample != 32)
                {
                    Debug.LogWarning($"AudioManager: Unsupported IEEE float bit depth={bitsPerSample}.");
                    return null;
                }

                if (isPcm && bitsPerSample != 8 && bitsPerSample != 16 && bitsPerSample != 24 && bitsPerSample != 32)
                {
                    Debug.LogWarning($"AudioManager: Unsupported PCM bit depth={bitsPerSample}.");
                    return null;
                }

                int totalSampleCount = dataSize / bytesPerSample;
                totalSampleCount -= totalSampleCount % channels;
                if (totalSampleCount <= 0)
                {
                    return null;
                }

                float[] samples = new float[totalSampleCount];
                for (int index = 0; index < totalSampleCount; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int sampleIndex = dataOffset + index * bytesPerSample;
                    if (sampleIndex < 0 || sampleIndex + bytesPerSample > wavData.Length)
                    {
                        return null;
                    }

                    if (isFloat)
                    {
                        samples[index] = Mathf.Clamp(BitConverter.ToSingle(wavData, sampleIndex), -1f, 1f);
                        continue;
                    }

                    switch (bitsPerSample)
                    {
                        case 8:
                            samples[index] = (wavData[sampleIndex] - 128) / 128f;
                            break;
                        case 16:
                            samples[index] = BitConverter.ToInt16(wavData, sampleIndex) / 32768f;
                            break;
                        case 24:
                            samples[index] = ReadInt24(wavData, sampleIndex) / 8388608f;
                            break;
                        case 32:
                            samples[index] = BitConverter.ToInt32(wavData, sampleIndex) / 2147483648f;
                            break;
                        default:
                            return null;
                    }
                }

                int frameCount = totalSampleCount / channels;
                if (frameCount <= 0)
                {
                    return null;
                }

                return new ParsedWavData
                {
                    Samples = samples,
                    SampleCount = totalSampleCount,
                    FrameCount = frameCount,
                    Channels = channels,
                    SampleRate = sampleRate,
                };
            }, cancellationToken);
        }

        private AudioClip CreateAudioClip(ParsedWavData parsed, SpeechAudioBoundaryStyle boundaryStyle)
        {
            if (parsed == null || parsed.Samples == null)
            {
                return null;
            }

            // The backend already neutralizes DC offset and trims boundary artifacts.
            // Re-centering again on the frontend can lift zeroed mid-phrase gaps back
            // above silence and reintroduce audible clicks or buzz at those joins.
            for (int passIndex = 0; passIndex < 4; passIndex++)
            {
                if (!SuppressDelayedTrailingArtifacts(parsed.Samples, parsed.SampleRate, parsed.Channels))
                {
                    break;
                }
            }

            ApplyPlaybackEdgeFade(parsed.Samples, parsed.SampleRate, parsed.Channels, boundaryStyle);
            AudioClip clip = AudioClip.Create("TTS_Audio", parsed.FrameCount, parsed.Channels, parsed.SampleRate, false);
            clip.SetData(parsed.Samples, 0);
            return clip;
        }

        private static bool LooksLikeWavPayload(byte[] wavData)
        {
            if (wavData == null || wavData.Length < 12)
            {
                return false;
            }

            return wavData[0] == (byte)'R' &&
                   wavData[1] == (byte)'I' &&
                   wavData[2] == (byte)'F' &&
                   wavData[3] == (byte)'F' &&
                   wavData[8] == (byte)'W' &&
                   wavData[9] == (byte)'A' &&
                   wavData[10] == (byte)'V' &&
                   wavData[11] == (byte)'E';
        }

        private static string ReadChunkId(byte[] data, int offset)
        {
            if (data == null || offset < 0 || offset + 4 > data.Length)
            {
                return string.Empty;
            }

            return new string(new[]
            {
                (char)data[offset],
                (char)data[offset + 1],
                (char)data[offset + 2],
                (char)data[offset + 3],
            });
        }

        private static int ReadInt24(byte[] data, int offset)
        {
            int value = data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16);
            if ((value & 0x00800000) != 0)
            {
                value |= unchecked((int)0xFF000000);
            }

            return value;
        }

        private static bool SuppressDelayedTrailingArtifacts(float[] samples, int sampleRate, int channels)
        {
            if (samples == null || samples.Length == 0 || sampleRate <= 0)
            {
                return false;
            }

            int safeChannels = Mathf.Max(1, channels);
            int frameCount = samples.Length / safeChannels;
            if (frameCount < 64)
            {
                return false;
            }

            int activeGapFrames = Mathf.Max(1, Mathf.RoundToInt(sampleRate * DelayedTrailingArtifactMinPreGapSeconds));
            int minActiveFrames = 1;
            int[] spanStarts = new int[Mathf.Max(1, frameCount / Mathf.Max(1, minActiveFrames))];
            int[] spanEnds = new int[spanStarts.Length];
            int spanCount = 0;
            int spanStart = -1;
            int lastActiveFrame = -1;

            for (int frameIndex = 0; frameIndex < frameCount; frameIndex++)
            {
                if (FramePeak(samples, frameIndex, safeChannels) >= DelayedTrailingArtifactActiveThreshold)
                {
                    if (spanStart < 0)
                    {
                        spanStart = frameIndex;
                    }

                    lastActiveFrame = frameIndex;
                    continue;
                }

                if (spanStart >= 0 && frameIndex - lastActiveFrame > activeGapFrames)
                {
                    AddActiveSpan(spanStarts, spanEnds, ref spanCount, spanStart, lastActiveFrame + 1, minActiveFrames);
                    spanStart = -1;
                    lastActiveFrame = -1;
                }
            }

            if (spanStart >= 0)
            {
                AddActiveSpan(spanStarts, spanEnds, ref spanCount, spanStart, lastActiveFrame + 1, minActiveFrames);
            }

            if (spanCount < 2)
            {
                return false;
            }

            int minPaddingFrames = Mathf.Max(1, Mathf.RoundToInt(sampleRate * DelayedTrailingArtifactMinPaddingSeconds));
            int maxInternalGapFrames = Mathf.Max(1, Mathf.RoundToInt(sampleRate * DelayedTrailingArtifactMaxInternalGapSeconds));
            int maxRegionFrames = Mathf.Max(1, Mathf.RoundToInt(sampleRate * DelayedTrailingArtifactMaxRegionSeconds));
            int maxActiveFrames = Mathf.Max(1, Mathf.RoundToInt(sampleRate * DelayedTrailingArtifactMaxActiveSeconds));
            int maxExtendedActiveFrames = Mathf.Max(
                maxActiveFrames,
                Mathf.RoundToInt(sampleRate * DelayedTrailingArtifactMaxExtendedActiveSeconds));

            int candidateStart = spanStarts[spanCount - 1];
            int candidateEnd = spanEnds[spanCount - 1];
            if (frameCount - candidateEnd < minPaddingFrames)
            {
                return false;
            }

            int candidateActiveFrames = candidateEnd - candidateStart;
            int previousSpanIndex = spanCount - 2;
            while (previousSpanIndex >= 0)
            {
                int previousStart = spanStarts[previousSpanIndex];
                int previousEnd = spanEnds[previousSpanIndex];
                int internalGap = candidateStart - previousEnd;
                int combinedRegionFrames = candidateEnd - previousStart;
                int combinedActiveFrames = candidateActiveFrames + (previousEnd - previousStart);
                if (internalGap > maxInternalGapFrames ||
                    combinedRegionFrames > maxRegionFrames ||
                    combinedActiveFrames > maxExtendedActiveFrames)
                {
                    break;
                }

                candidateStart = previousStart;
                candidateActiveFrames = combinedActiveFrames;
                previousSpanIndex--;
            }

            if (previousSpanIndex < 0)
            {
                return false;
            }

            int minPreGapFrames = Mathf.Max(1, Mathf.RoundToInt(sampleRate * DelayedTrailingArtifactMinPreGapSeconds));
            if (candidateEnd - candidateStart > maxRegionFrames ||
                candidateActiveFrames > maxExtendedActiveFrames)
            {
                return false;
            }

            int maxIgnoredContextResidueFrames = Mathf.Max(
                DelayedTrailingArtifactMinIgnoredContextResidueFrames,
                Mathf.RoundToInt(sampleRate * DelayedTrailingArtifactMaxIgnoredContextResidueSeconds));
            int contextSpanIndex = previousSpanIndex;
            while (contextSpanIndex >= 0)
            {
                int contextStart = spanStarts[contextSpanIndex];
                int contextEnd = spanEnds[contextSpanIndex];
                int preCandidateGap = candidateStart - contextEnd;
                if (preCandidateGap < minPreGapFrames)
                {
                    return false;
                }

                if (FrameRangeRms(samples, contextStart, contextEnd, safeChannels) >= DelayedTrailingArtifactMinContextRms)
                {
                    break;
                }

                if (contextEnd - contextStart > maxIgnoredContextResidueFrames)
                {
                    return false;
                }

                contextSpanIndex--;
            }

            if (contextSpanIndex < 0 ||
                FrameRangePeak(samples, candidateStart, candidateEnd, safeChannels) < DelayedTrailingArtifactMinPeak)
            {
                return false;
            }

            if (candidateActiveFrames > maxActiveFrames &&
                FrameRangeDifferenceEnergyRatio(samples, candidateStart, candidateEnd, safeChannels) < DelayedTrailingArtifactMinDifferenceEnergyRatio)
            {
                return false;
            }

            bool changed = false;
            for (int frameIndex = candidateStart; frameIndex < candidateEnd; frameIndex++)
            {
                int sampleIndex = frameIndex * safeChannels;
                for (int channelIndex = 0; channelIndex < safeChannels; channelIndex++)
                {
                    int resolvedSampleIndex = sampleIndex + channelIndex;
                    if (!Mathf.Approximately(samples[resolvedSampleIndex], 0f))
                    {
                        samples[resolvedSampleIndex] = 0f;
                        changed = true;
                    }
                }
            }

            return changed;
        }

        private static void AddActiveSpan(
            int[] spanStarts,
            int[] spanEnds,
            ref int spanCount,
            int start,
            int end,
            int minActiveFrames)
        {
            if (end - start < minActiveFrames)
            {
                return;
            }

            if (spanCount >= spanStarts.Length)
            {
                return;
            }

            spanStarts[spanCount] = start;
            spanEnds[spanCount] = end;
            spanCount++;
        }

        private static float FramePeak(float[] samples, int frameIndex, int channels)
        {
            int sampleIndex = frameIndex * channels;
            float peak = 0f;
            for (int channelIndex = 0; channelIndex < channels; channelIndex++)
            {
                peak = Mathf.Max(peak, Mathf.Abs(samples[sampleIndex + channelIndex]));
            }

            return peak;
        }

        private static float FrameRangePeak(float[] samples, int startFrame, int endFrame, int channels)
        {
            float peak = 0f;
            for (int frameIndex = Mathf.Max(0, startFrame); frameIndex < endFrame; frameIndex++)
            {
                peak = Mathf.Max(peak, FramePeak(samples, frameIndex, channels));
            }

            return peak;
        }

        private static float FrameRangeRms(float[] samples, int startFrame, int endFrame, int channels)
        {
            int clampedStart = Mathf.Max(0, startFrame);
            int clampedEnd = Mathf.Max(clampedStart, endFrame);
            double sumSquares = 0d;
            int sampleCount = 0;
            for (int frameIndex = clampedStart; frameIndex < clampedEnd; frameIndex++)
            {
                int sampleIndex = frameIndex * channels;
                for (int channelIndex = 0; channelIndex < channels; channelIndex++)
                {
                    float sample = samples[sampleIndex + channelIndex];
                    sumSquares += sample * sample;
                    sampleCount++;
                }
            }

            return sampleCount <= 0 ? 0f : Mathf.Sqrt((float)(sumSquares / sampleCount));
        }

        private static float FrameRangeDifferenceEnergyRatio(float[] samples, int startFrame, int endFrame, int channels)
        {
            int clampedStart = Mathf.Max(0, startFrame);
            int clampedEnd = Mathf.Max(clampedStart, endFrame);
            if (clampedEnd - clampedStart < 2)
            {
                return 0f;
            }

            double energy = 0d;
            double differenceEnergy = 0d;
            bool hasPrevious = false;
            float previousSample = 0f;
            for (int frameIndex = clampedStart; frameIndex < clampedEnd; frameIndex++)
            {
                int sampleIndex = frameIndex * channels;
                for (int channelIndex = 0; channelIndex < channels; channelIndex++)
                {
                    float sample = samples[sampleIndex + channelIndex];
                    energy += sample * sample;
                    if (hasPrevious)
                    {
                        float difference = sample - previousSample;
                        differenceEnergy += difference * difference;
                    }

                    previousSample = sample;
                    hasPrevious = true;
                }
            }

            return energy <= 0d ? 0f : (float)(differenceEnergy / energy);
        }

        private static void ApplyPlaybackEdgeFade(float[] samples, int sampleRate, int channels)
        {
            ApplyPlaybackEdgeFade(samples, sampleRate, channels, SpeechAudioBoundaryStyle.Standalone);
        }

        private static void ApplyPlaybackEdgeFade(
            float[] samples,
            int sampleRate,
            int channels,
            SpeechAudioBoundaryStyle boundaryStyle)
        {
            if (samples == null || samples.Length == 0 || sampleRate <= 0)
            {
                return;
            }

            int safeChannels = Mathf.Max(1, channels);
            int frameCount = samples.Length / safeChannels;
            if (frameCount < 4)
            {
                return;
            }

            int maxFadeBudget = Mathf.Max(1, frameCount - 1);
            ResolveEdgeFadeFrameCounts(boundaryStyle, sampleRate, maxFadeBudget, out int fadeInFrames, out int fadeOutFrames);

            if (fadeInFrames + fadeOutFrames > maxFadeBudget)
            {
                float scale = maxFadeBudget / (float)(fadeInFrames + fadeOutFrames);
                fadeInFrames = Mathf.Max(1, Mathf.RoundToInt(fadeInFrames * scale));
                fadeOutFrames = Mathf.Max(1, Mathf.RoundToInt(fadeOutFrames * scale));
            }

            if (fadeInFrames < 1 || fadeOutFrames < 1)
            {
                return;
            }

            for (int frameIndex = 0; frameIndex < fadeInFrames; frameIndex++)
            {
                float fadeInGain = frameIndex / (float)fadeInFrames;
                int headSampleIndex = frameIndex * safeChannels;
                for (int channelIndex = 0; channelIndex < safeChannels; channelIndex++)
                {
                    samples[headSampleIndex + channelIndex] *= fadeInGain;
                }
            }

            for (int frameIndex = 0; frameIndex < fadeOutFrames; frameIndex++)
            {
                float fadeOutGain = (fadeOutFrames - frameIndex - 1) / (float)fadeOutFrames;
                int tailSampleIndex = (frameCount - fadeOutFrames + frameIndex) * safeChannels;
                for (int channelIndex = 0; channelIndex < safeChannels; channelIndex++)
                {
                    samples[tailSampleIndex + channelIndex] *= fadeOutGain;
                }
            }

            if (fadeOutFrames > 0)
            {
                int lastFrameSampleIndex = (frameCount - 1) * safeChannels;
                for (int channelIndex = 0; channelIndex < safeChannels; channelIndex++)
                {
                    samples[lastFrameSampleIndex + channelIndex] = 0f;
                }
            }
        }

        private static void ResolveEdgeFadeFrameCounts(
            SpeechAudioBoundaryStyle boundaryStyle,
            int sampleRate,
            int maxFadeBudget,
            out int fadeInFrames,
            out int fadeOutFrames)
        {
            float fadeInSeconds = PlaybackFadeInSeconds;
            float fadeOutSeconds = PlaybackFadeOutSeconds;
            int fadeInMinFrames = PlaybackFadeInMinFrames;
            int fadeOutMinFrames = PlaybackFadeOutMinFrames;

            switch (boundaryStyle)
            {
                case SpeechAudioBoundaryStyle.StreamStart:
                    fadeOutSeconds = ContinuationFadeOutSeconds;
                    fadeOutMinFrames = ContinuationFadeOutMinFrames;
                    break;
                case SpeechAudioBoundaryStyle.StreamMiddle:
                    fadeInSeconds = ContinuationFadeInSeconds;
                    fadeOutSeconds = ContinuationFadeOutSeconds;
                    fadeInMinFrames = ContinuationFadeInMinFrames;
                    fadeOutMinFrames = ContinuationFadeOutMinFrames;
                    break;
                case SpeechAudioBoundaryStyle.StreamEnd:
                    fadeInSeconds = ContinuationFadeInSeconds;
                    fadeInMinFrames = ContinuationFadeInMinFrames;
                    break;
            }

            fadeInFrames = Mathf.Clamp(
                Mathf.RoundToInt(sampleRate * fadeInSeconds),
                fadeInMinFrames,
                maxFadeBudget);
            fadeOutFrames = Mathf.Clamp(
                Mathf.RoundToInt(sampleRate * fadeOutSeconds),
                fadeOutMinFrames,
                maxFadeBudget);
        }

        /// <summary>
        /// Stop current audio
        /// </summary>
        public void Stop()
        {
            playbackVersion++;
            audioSource.Stop();
        }

        /// <summary>
        /// Set volume (0-1)
        /// </summary>
        public float Volume
        {
            get => audioSource.volume;
            set => audioSource.volume = Mathf.Clamp01(value);
        }

        /// <summary>
        /// Check if audio is currently playing
        /// </summary>
        public bool IsPlaying => audioSource.isPlaying;
        public AudioSource OutputSource => audioSource;

        private class ParsedWavData
        {
            public float[] Samples;
            public int SampleCount;
            public int FrameCount;
            public int Channels;
            public int SampleRate;
        }
    }
}
