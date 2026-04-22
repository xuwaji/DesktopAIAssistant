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
        private const float PlaybackFadeInSeconds = 0.006f;
        private const float PlaybackFadeOutSeconds = 0.09f;
        private const int PlaybackFadeInMinFrames = 16;
        private const int PlaybackFadeOutMinFrames = 96;
        private const float PlaybackDcOffsetNeutralizeThreshold = 0.00005f;
        private const float PlaybackNoiseGateFrameSeconds = 0.01f;
        private const float PlaybackNoiseGateMinRms = 0.0028f;
        private const float PlaybackNoiseGateMinPeak = 0.007f;
        private const float PlaybackNoiseGateRmsRatio = 0.15f;
        private const float PlaybackNoiseGatePeakRatio = 0.065f;
        private const float PlaybackNoiseGateOpenSeconds = 0.004f;
        private const float PlaybackNoiseGateCloseSeconds = 0.012f;
        private const float PlaybackNoiseGateFloorGain = 0.035f;
        private const float PlaybackNoiseGateQuietZeroThreshold = 0.00035f;

        private AudioSource audioSource;
        private AudioClip currentClip;
        private int playbackVersion;

        public event Action OnAudioStarted;
        public event Action OnAudioFinished;

        private void Awake()
        {
            audioSource = GetComponent<AudioSource>();
            if (audioSource == null)
            {
                audioSource = gameObject.AddComponent<AudioSource>();
            }

            audioSource.playOnAwake = false;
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

            cancellationToken.ThrowIfCancellationRequested();
            int activePlaybackVersion = ++playbackVersion;
            currentClip = clip;
            audioSource.clip = currentClip;
            audioSource.Play();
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
            return await CreateClipAsync(audioData, null, cancellationToken);
        }

        public async Task<AudioClip> CreateClipAsync(
            byte[] audioData,
            string audioContentType,
            CancellationToken cancellationToken = default)
        {
            if (audioData == null || audioData.Length == 0)
            {
                Debug.LogWarning("AudioManager: Empty audio data");
                return null;
            }

            ParsedWavData parsed = await ParseWavAsync(audioData, audioContentType, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return CreateAudioClip(parsed);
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

        private AudioClip CreateAudioClip(ParsedWavData parsed)
        {
            if (parsed == null || parsed.Samples == null)
            {
                return null;
            }

            RemoveDcOffset(parsed.Samples, parsed.Channels);
            SuppressLowLevelPlaybackArtifacts(parsed.Samples, parsed.SampleRate, parsed.Channels);
            ApplyPlaybackEdgeFade(parsed.Samples, parsed.SampleRate, parsed.Channels);
            AudioClip clip = AudioClip.Create("TTS_Audio", parsed.FrameCount, parsed.Channels, parsed.SampleRate, false);
            clip.SetData(parsed.Samples, 0);
            return clip;
        }

        private static void RemoveDcOffset(float[] samples, int channels)
        {
            if (samples == null || samples.Length == 0)
            {
                return;
            }

            int safeChannels = Mathf.Max(1, channels);
            int frameCount = samples.Length / safeChannels;
            if (frameCount <= 1)
            {
                return;
            }

            double[] sums = new double[safeChannels];
            for (int frameIndex = 0; frameIndex < frameCount; frameIndex++)
            {
                int sampleOffset = frameIndex * safeChannels;
                for (int channelIndex = 0; channelIndex < safeChannels; channelIndex++)
                {
                    sums[channelIndex] += samples[sampleOffset + channelIndex];
                }
            }

            float[] offsets = new float[safeChannels];
            bool needsNeutralize = false;
            for (int channelIndex = 0; channelIndex < safeChannels; channelIndex++)
            {
                offsets[channelIndex] = (float)(sums[channelIndex] / frameCount);
                if (Mathf.Abs(offsets[channelIndex]) >= PlaybackDcOffsetNeutralizeThreshold)
                {
                    needsNeutralize = true;
                }
            }

            if (!needsNeutralize)
            {
                return;
            }

            for (int frameIndex = 0; frameIndex < frameCount; frameIndex++)
            {
                int sampleOffset = frameIndex * safeChannels;
                for (int channelIndex = 0; channelIndex < safeChannels; channelIndex++)
                {
                    samples[sampleOffset + channelIndex] =
                        Mathf.Clamp(samples[sampleOffset + channelIndex] - offsets[channelIndex], -1f, 1f);
                }
            }
        }

        private static void SuppressLowLevelPlaybackArtifacts(float[] samples, int sampleRate, int channels)
        {
            if (samples == null || samples.Length == 0 || sampleRate <= 0)
            {
                return;
            }

            int safeChannels = Mathf.Max(1, channels);
            int sampleFrameCount = samples.Length / safeChannels;
            if (sampleFrameCount < 8)
            {
                return;
            }

            int analysisFrameSize = Mathf.Clamp(
                Mathf.RoundToInt(sampleRate * PlaybackNoiseGateFrameSeconds),
                48,
                640);
            int analysisFrameCount = Mathf.Max(1, Mathf.CeilToInt(sampleFrameCount / (float)analysisFrameSize));

            float[] frameRms = new float[analysisFrameCount];
            float[] framePeak = new float[analysisFrameCount];
            float maxRms = 0f;
            float maxPeak = 0f;

            for (int analysisFrameIndex = 0; analysisFrameIndex < analysisFrameCount; analysisFrameIndex++)
            {
                int startFrame = analysisFrameIndex * analysisFrameSize;
                int endFrame = Mathf.Min(sampleFrameCount, startFrame + analysisFrameSize);
                if (endFrame <= startFrame)
                {
                    continue;
                }

                float localPeak = 0f;
                double sumSquares = 0d;
                int countedFrames = 0;
                for (int frameIndex = startFrame; frameIndex < endFrame; frameIndex++)
                {
                    int sampleOffset = frameIndex * safeChannels;
                    float monoSample = 0f;
                    for (int channelIndex = 0; channelIndex < safeChannels; channelIndex++)
                    {
                        monoSample += samples[sampleOffset + channelIndex];
                    }

                    monoSample /= safeChannels;
                    float absolute = Mathf.Abs(monoSample);
                    if (absolute > localPeak)
                    {
                        localPeak = absolute;
                    }

                    sumSquares += monoSample * monoSample;
                    countedFrames++;
                }

                if (countedFrames <= 0)
                {
                    continue;
                }

                float rms = Mathf.Sqrt((float)(sumSquares / countedFrames));
                frameRms[analysisFrameIndex] = rms;
                framePeak[analysisFrameIndex] = localPeak;
                if (rms > maxRms)
                {
                    maxRms = rms;
                }

                if (localPeak > maxPeak)
                {
                    maxPeak = localPeak;
                }
            }

            if (maxPeak < PlaybackNoiseGateMinPeak * 0.85f)
            {
                return;
            }

            float noiseFloorRms = ComputePercentile(frameRms, 0.35f);
            float noiseFloorPeak = ComputePercentile(framePeak, 0.35f);
            float gateRmsThreshold = Mathf.Max(
                PlaybackNoiseGateMinRms,
                noiseFloorRms * 1.85f,
                maxRms * PlaybackNoiseGateRmsRatio);
            float gatePeakThreshold = Mathf.Max(
                PlaybackNoiseGateMinPeak,
                noiseFloorPeak * 1.75f,
                maxPeak * PlaybackNoiseGatePeakRatio,
                gateRmsThreshold * 2.1f);

            if (maxRms <= gateRmsThreshold * 1.12f && maxPeak <= gatePeakThreshold * 1.08f)
            {
                return;
            }

            bool[] speechActive = new bool[analysisFrameCount];
            for (int analysisFrameIndex = 0; analysisFrameIndex < analysisFrameCount; analysisFrameIndex++)
            {
                speechActive[analysisFrameIndex] =
                    frameRms[analysisFrameIndex] >= gateRmsThreshold ||
                    framePeak[analysisFrameIndex] >= gatePeakThreshold;
            }

            bool[] expandedSpeechActive = new bool[analysisFrameCount];
            for (int analysisFrameIndex = 0; analysisFrameIndex < analysisFrameCount; analysisFrameIndex++)
            {
                if (!speechActive[analysisFrameIndex])
                {
                    continue;
                }

                expandedSpeechActive[analysisFrameIndex] = true;
                if (analysisFrameIndex > 0)
                {
                    expandedSpeechActive[analysisFrameIndex - 1] = true;
                }

                if (analysisFrameIndex + 1 < analysisFrameCount)
                {
                    expandedSpeechActive[analysisFrameIndex + 1] = true;
                }
            }

            float closeCoefficient = Mathf.Exp(-1f / Mathf.Max(1f, sampleRate * PlaybackNoiseGateCloseSeconds));
            float openCoefficient = Mathf.Exp(-1f / Mathf.Max(1f, sampleRate * PlaybackNoiseGateOpenSeconds));
            float runningGain = 1f;

            int frameCursor = 0;
            for (int analysisFrameIndex = 0; analysisFrameIndex < analysisFrameCount; analysisFrameIndex++)
            {
                int startFrame = frameCursor;
                int endFrame = Mathf.Min(sampleFrameCount, startFrame + analysisFrameSize);
                frameCursor = endFrame;
                if (endFrame <= startFrame)
                {
                    continue;
                }

                bool isSpeechFrame = expandedSpeechActive[analysisFrameIndex];
                bool isDeepQuietFrame =
                    !isSpeechFrame &&
                    frameRms[analysisFrameIndex] < gateRmsThreshold * 0.58f &&
                    framePeak[analysisFrameIndex] < gatePeakThreshold * 0.58f;
                float targetGain = isSpeechFrame
                    ? 1f
                    : (isDeepQuietFrame ? 0f : PlaybackNoiseGateFloorGain);

                for (int frameIndex = startFrame; frameIndex < endFrame; frameIndex++)
                {
                    float coefficient = targetGain < runningGain ? closeCoefficient : openCoefficient;
                    runningGain = targetGain + (runningGain - targetGain) * coefficient;
                    int sampleOffset = frameIndex * safeChannels;
                    for (int channelIndex = 0; channelIndex < safeChannels; channelIndex++)
                    {
                        float adjusted = samples[sampleOffset + channelIndex] * runningGain;
                        if (!isSpeechFrame && Mathf.Abs(adjusted) < PlaybackNoiseGateQuietZeroThreshold)
                        {
                            adjusted = 0f;
                        }

                        samples[sampleOffset + channelIndex] = adjusted;
                    }
                }
            }
        }

        private static float ComputePercentile(float[] values, float percentile)
        {
            if (values == null || values.Length == 0)
            {
                return 0f;
            }

            float[] sorted = (float[])values.Clone();
            Array.Sort(sorted);
            if (sorted.Length == 1)
            {
                return sorted[0];
            }

            float clampedPercentile = Mathf.Clamp01(percentile);
            float scaledIndex = clampedPercentile * (sorted.Length - 1);
            int lowerIndex = Mathf.FloorToInt(scaledIndex);
            int upperIndex = Mathf.Min(sorted.Length - 1, lowerIndex + 1);
            float blend = scaledIndex - lowerIndex;
            return Mathf.Lerp(sorted[lowerIndex], sorted[upperIndex], blend);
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

        private static void ApplyPlaybackEdgeFade(float[] samples, int sampleRate, int channels)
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
            int fadeInFrames = Mathf.Clamp(
                Mathf.RoundToInt(sampleRate * PlaybackFadeInSeconds),
                PlaybackFadeInMinFrames,
                maxFadeBudget);
            int fadeOutFrames = Mathf.Clamp(
                Mathf.RoundToInt(sampleRate * PlaybackFadeOutSeconds),
                PlaybackFadeOutMinFrames,
                maxFadeBudget);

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

            int lastFrameSampleIndex = (frameCount - 1) * safeChannels;
            for (int channelIndex = 0; channelIndex < safeChannels; channelIndex++)
            {
                samples[lastFrameSampleIndex + channelIndex] = 0f;
            }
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
