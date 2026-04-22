using System;
using System.Collections.Generic;
using System.IO;

namespace DesktopAI
{
    public static class WakeWordSpeakerVoiceGuard
    {
        private static readonly float[] AnalysisFrequenciesHz =
        {
            120f,
            210f,
            320f,
            480f,
            720f,
            1050f,
            1500f,
            2100f,
            3000f,
        };

        private static readonly float[] FeatureWeights =
        {
            1.15f,
            1.12f,
            1.08f,
            1.04f,
            1.0f,
            0.96f,
            0.92f,
            0.88f,
            0.84f,
            0.86f,
            0.82f,
            0.72f,
            0.58f,
        };

        public sealed class SpeakerSignature
        {
            public SpeakerSignature(float[] features, float confidence, float durationSeconds)
            {
                Features = features ?? Array.Empty<float>();
                Confidence = Clamp01(confidence);
                DurationSeconds = Math.Max(0f, durationSeconds);
            }

            public float[] Features { get; private set; }

            public float Confidence { get; private set; }

            public float DurationSeconds { get; private set; }
        }

        public static bool TryCreateSignature(
            float[] samples,
            int sampleRate,
            float silenceThreshold,
            out SpeakerSignature signature)
        {
            signature = null;
            if (samples == null || sampleRate <= 0 || samples.Length < Math.Max(256, sampleRate / 8))
            {
                return false;
            }

            float[] normalizedSamples = NormalizeSamples(samples);
            int frameSize = Math.Max(256, (int)Math.Round(sampleRate * 0.025));
            int hopSize = Math.Max(128, (int)Math.Round(sampleRate * 0.01));
            if (normalizedSamples.Length < frameSize * 2)
            {
                return false;
            }

            List<float> frameRms = BuildFrameRms(normalizedSamples, frameSize, hopSize);
            if (frameRms.Count < 4)
            {
                return false;
            }

            float peakFrameRms = Max(frameRms);
            float lowerQuartileRms = GetPercentile(frameRms, 0.25f);
            float activeThreshold = Math.Max(
                Math.Max(silenceThreshold * 1.28f, lowerQuartileRms * 1.42f),
                Math.Max(peakFrameRms * 0.18f, 0.001f));

            List<int> activeFrameIndices = BuildActiveFrameIndices(frameRms, activeThreshold);
            if (activeFrameIndices.Count < 4)
            {
                activeFrameIndices = BuildFallbackActiveFrameIndices(frameRms, 4);
            }

            if (activeFrameIndices.Count < 4)
            {
                return false;
            }

            float[] bandEnergy = new float[AnalysisFrequenciesHz.Length];
            float centroidAccumulator = 0f;
            float lowEnergyAccumulator = 0f;
            float highEnergyAccumulator = 0f;
            float zeroCrossingAccumulator = 0f;

            int topFrameIndex = activeFrameIndices[0];
            float topFrameRms = frameRms[topFrameIndex];
            float[] frameBuffer = new float[frameSize];
            float[] window = BuildHammingWindow(frameSize);

            for (int index = 0; index < activeFrameIndices.Count; index++)
            {
                int frameIndex = activeFrameIndices[index];
                int startSample = Math.Min(frameIndex * hopSize, normalizedSamples.Length - frameSize);
                CopyWindowedFrame(normalizedSamples, startSample, frameSize, window, frameBuffer);

                float frameEnergyTotal = 0f;
                float weightedFrequencyTotal = 0f;
                for (int bandIndex = 0; bandIndex < AnalysisFrequenciesHz.Length; bandIndex++)
                {
                    float energy = ComputeGoertzelMagnitude(frameBuffer, sampleRate, AnalysisFrequenciesHz[bandIndex]);
                    bandEnergy[bandIndex] += energy;
                    frameEnergyTotal += energy;
                    weightedFrequencyTotal += energy * AnalysisFrequenciesHz[bandIndex];
                }

                if (frameEnergyTotal > 0f)
                {
                    centroidAccumulator += weightedFrequencyTotal / frameEnergyTotal;
                    int midpoint = AnalysisFrequenciesHz.Length / 2;
                    for (int bandIndex = 0; bandIndex < AnalysisFrequenciesHz.Length; bandIndex++)
                    {
                        if (bandIndex < midpoint)
                        {
                            lowEnergyAccumulator += bandEnergyContribution(energy: ComputeGoertzelMagnitude(
                                frameBuffer,
                                sampleRate,
                                AnalysisFrequenciesHz[bandIndex]));
                        }
                        else
                        {
                            highEnergyAccumulator += bandEnergyContribution(energy: ComputeGoertzelMagnitude(
                                frameBuffer,
                                sampleRate,
                                AnalysisFrequenciesHz[bandIndex]));
                        }
                    }
                }

                zeroCrossingAccumulator += ComputeZeroCrossingRate(frameBuffer);
                if (frameRms[frameIndex] > topFrameRms)
                {
                    topFrameRms = frameRms[frameIndex];
                    topFrameIndex = frameIndex;
                }
            }

            float totalBandEnergy = Sum(bandEnergy);
            if (totalBandEnergy <= 0f)
            {
                return false;
            }

            float[] features = new float[FeatureWeights.Length];
            for (int bandIndex = 0; bandIndex < AnalysisFrequenciesHz.Length; bandIndex++)
            {
                features[bandIndex] = bandEnergy[bandIndex] / totalBandEnergy;
            }

            float averageCentroid = centroidAccumulator / activeFrameIndices.Count;
            int topFrameStart = Math.Min(topFrameIndex * hopSize, normalizedSamples.Length - frameSize);
            float estimatedPitchHz = EstimatePitchHz(normalizedSamples, topFrameStart, frameSize, sampleRate);
            features[AnalysisFrequenciesHz.Length + 0] = Clamp01(averageCentroid / Math.Max(1f, sampleRate * 0.5f));
            features[AnalysisFrequenciesHz.Length + 1] = Clamp01(
                (float)Math.Log(1.0 + (lowEnergyAccumulator / Math.Max(0.0001f, highEnergyAccumulator))) / 3.2f);
            features[AnalysisFrequenciesHz.Length + 2] = Clamp01((estimatedPitchHz - 85f) / (320f - 85f));
            features[AnalysisFrequenciesHz.Length + 3] = Clamp01(zeroCrossingAccumulator / activeFrameIndices.Count * 4.6f);

            float voicedDurationSeconds = activeFrameIndices.Count * hopSize / (float)sampleRate;
            float confidence = Clamp01(
                Math.Min(1f, activeFrameIndices.Count / 10f) *
                Math.Min(1f, voicedDurationSeconds / 0.28f) *
                Math.Min(1f, peakFrameRms / Math.Max(activeThreshold, 0.0001f) / 3.2f));

            signature = new SpeakerSignature(
                features,
                confidence,
                normalizedSamples.Length / (float)sampleRate);
            return true;
        }

        public static bool TryCreateSignatureFromWav(
            byte[] wavData,
            float silenceThreshold,
            out SpeakerSignature signature)
        {
            signature = null;
            if (!TryDecodePcm16Wav(wavData, out float[] samples, out int sampleRate))
            {
                return false;
            }

            return TryCreateSignature(samples, sampleRate, silenceThreshold, out signature);
        }

        public static float ComputeSimilarity(SpeakerSignature anchor, SpeakerSignature candidate)
        {
            if (anchor == null ||
                candidate == null ||
                anchor.Features == null ||
                candidate.Features == null ||
                anchor.Features.Length == 0 ||
                anchor.Features.Length != candidate.Features.Length)
            {
                return 0f;
            }

            float dot = 0f;
            float anchorNorm = 0f;
            float candidateNorm = 0f;
            float weightedDifference = 0f;
            float totalWeight = 0f;
            for (int index = 0; index < anchor.Features.Length; index++)
            {
                float weight = index < FeatureWeights.Length ? FeatureWeights[index] : 1f;
                float weightedAnchor = anchor.Features[index] * weight;
                float weightedCandidate = candidate.Features[index] * weight;
                dot += weightedAnchor * weightedCandidate;
                anchorNorm += weightedAnchor * weightedAnchor;
                candidateNorm += weightedCandidate * weightedCandidate;
                weightedDifference += Math.Abs(anchor.Features[index] - candidate.Features[index]) * weight;
                totalWeight += weight;
            }

            if (anchorNorm <= 0f || candidateNorm <= 0f)
            {
                return 0f;
            }

            float cosine = dot / (float)Math.Sqrt(anchorNorm * candidateNorm);
            float averageDifference = totalWeight > 0f ? weightedDifference / totalWeight : 0f;
            int centroidIndex = AnalysisFrequenciesHz.Length;
            int tiltIndex = AnalysisFrequenciesHz.Length + 1;
            int pitchIndex = AnalysisFrequenciesHz.Length + 2;
            int zeroCrossingIndex = AnalysisFrequenciesHz.Length + 3;
            float pitchWeight =
                anchor.Features[pitchIndex] > 0.05f && candidate.Features[pitchIndex] > 0.05f
                    ? 0.72f
                    : 0.28f;
            float pitchPenalty = Math.Abs(anchor.Features[pitchIndex] - candidate.Features[pitchIndex]) * pitchWeight;
            float spectralContourPenalty =
                (Math.Abs(anchor.Features[2] - candidate.Features[2]) * 0.28f) +
                (Math.Abs(anchor.Features[3] - candidate.Features[3]) * 0.24f) +
                (Math.Abs(anchor.Features[4] - candidate.Features[4]) * 0.18f);
            float timbrePenalty =
                (Math.Abs(anchor.Features[centroidIndex] - candidate.Features[centroidIndex]) * 0.18f) +
                (Math.Abs(anchor.Features[tiltIndex] - candidate.Features[tiltIndex]) * 0.16f) +
                (Math.Abs(anchor.Features[zeroCrossingIndex] - candidate.Features[zeroCrossingIndex]) * 0.12f) +
                (averageDifference * 0.32f);
            float correctedCosine = Clamp01(cosine - pitchPenalty - spectralContourPenalty - timbrePenalty);
            float confidenceBias = Clamp01((anchor.Confidence + candidate.Confidence) * 0.5f);
            return Clamp01((correctedCosine * 0.9f) + (confidenceBias * 0.1f));
        }

        private static float bandEnergyContribution(float energy)
        {
            return Math.Max(0f, energy);
        }

        private static bool TryDecodePcm16Wav(byte[] wavData, out float[] samples, out int sampleRate)
        {
            samples = null;
            sampleRate = 0;
            if (wavData == null || wavData.Length < 44)
            {
                return false;
            }

            using (MemoryStream stream = new MemoryStream(wavData, writable: false))
            using (BinaryReader reader = new BinaryReader(stream))
            {
                if (new string(reader.ReadChars(4)) != "RIFF")
                {
                    return false;
                }

                reader.ReadInt32();
                if (new string(reader.ReadChars(4)) != "WAVE")
                {
                    return false;
                }

                short channelCount = 0;
                short bitsPerSample = 0;
                int dataSize = 0;
                long dataOffset = -1;
                while (reader.BaseStream.Position + 8 <= reader.BaseStream.Length)
                {
                    string chunkId = new string(reader.ReadChars(4));
                    int chunkSize = reader.ReadInt32();
                    long chunkStart = reader.BaseStream.Position;

                    if (chunkId == "fmt ")
                    {
                        short audioFormat = reader.ReadInt16();
                        channelCount = reader.ReadInt16();
                        sampleRate = reader.ReadInt32();
                        reader.ReadInt32();
                        reader.ReadInt16();
                        bitsPerSample = reader.ReadInt16();
                        if (audioFormat != 1)
                        {
                            return false;
                        }
                    }
                    else if (chunkId == "data")
                    {
                        dataOffset = reader.BaseStream.Position;
                        dataSize = chunkSize;
                    }

                    reader.BaseStream.Position = chunkStart + chunkSize;
                    if ((chunkSize & 1) != 0 && reader.BaseStream.Position < reader.BaseStream.Length)
                    {
                        reader.BaseStream.Position++;
                    }
                }

                if (dataOffset < 0 || dataSize <= 0 || sampleRate <= 0 || channelCount <= 0 || bitsPerSample != 16)
                {
                    return false;
                }

                reader.BaseStream.Position = dataOffset;
                int bytesPerFrame = channelCount * sizeof(short);
                int sampleFrameCount = dataSize / bytesPerFrame;
                if (sampleFrameCount <= 0)
                {
                    return false;
                }

                samples = new float[sampleFrameCount];
                for (int frameIndex = 0; frameIndex < sampleFrameCount; frameIndex++)
                {
                    int accumulated = 0;
                    for (int channelIndex = 0; channelIndex < channelCount; channelIndex++)
                    {
                        accumulated += reader.ReadInt16();
                    }

                    samples[frameIndex] = accumulated / (float)(channelCount * short.MaxValue);
                }
            }

            return true;
        }

        private static float[] NormalizeSamples(float[] samples)
        {
            float[] normalized = new float[samples.Length];
            float sum = 0f;
            for (int index = 0; index < samples.Length; index++)
            {
                sum += samples[index];
            }

            float mean = sum / Math.Max(1, samples.Length);
            for (int index = 0; index < samples.Length; index++)
            {
                normalized[index] = samples[index] - mean;
            }

            return normalized;
        }

        private static List<float> BuildFrameRms(float[] samples, int frameSize, int hopSize)
        {
            List<float> frameRms = new List<float>();
            for (int start = 0; start <= samples.Length - frameSize; start += hopSize)
            {
                double sum = 0d;
                for (int index = 0; index < frameSize; index++)
                {
                    float sample = samples[start + index];
                    sum += sample * sample;
                }

                frameRms.Add((float)Math.Sqrt(sum / frameSize));
            }

            return frameRms;
        }

        private static List<int> BuildActiveFrameIndices(List<float> frameRms, float activeThreshold)
        {
            List<int> activeFrameIndices = new List<int>();
            for (int index = 0; index < frameRms.Count; index++)
            {
                if (frameRms[index] >= activeThreshold)
                {
                    activeFrameIndices.Add(index);
                }
            }

            return activeFrameIndices;
        }

        private static List<int> BuildFallbackActiveFrameIndices(List<float> frameRms, int minimumCount)
        {
            List<KeyValuePair<int, float>> ranked = new List<KeyValuePair<int, float>>();
            for (int index = 0; index < frameRms.Count; index++)
            {
                ranked.Add(new KeyValuePair<int, float>(index, frameRms[index]));
            }

            ranked.Sort((left, right) => right.Value.CompareTo(left.Value));
            int selectionCount = Math.Min(Math.Max(minimumCount, 0), ranked.Count);
            List<int> selected = new List<int>(selectionCount);
            for (int index = 0; index < selectionCount; index++)
            {
                selected.Add(ranked[index].Key);
            }

            selected.Sort();
            return selected;
        }

        private static float[] BuildHammingWindow(int frameSize)
        {
            float[] window = new float[frameSize];
            if (frameSize <= 1)
            {
                window[0] = 1f;
                return window;
            }

            for (int index = 0; index < frameSize; index++)
            {
                window[index] = 0.54f - (0.46f * (float)Math.Cos((2d * Math.PI * index) / (frameSize - 1d)));
            }

            return window;
        }

        private static void CopyWindowedFrame(
            float[] samples,
            int startIndex,
            int frameSize,
            float[] window,
            float[] destination)
        {
            for (int index = 0; index < frameSize; index++)
            {
                destination[index] = samples[startIndex + index] * window[index];
            }
        }

        private static float ComputeGoertzelMagnitude(float[] frame, int sampleRate, float targetFrequency)
        {
            if (frame == null || frame.Length == 0 || sampleRate <= 0 || targetFrequency <= 0f)
            {
                return 0f;
            }

            double normalizedFrequency = targetFrequency / sampleRate;
            double coefficient = 2d * Math.Cos(2d * Math.PI * normalizedFrequency);
            double stateOne = 0d;
            double stateTwo = 0d;
            for (int index = 0; index < frame.Length; index++)
            {
                double stateZero = frame[index] + (coefficient * stateOne) - stateTwo;
                stateTwo = stateOne;
                stateOne = stateZero;
            }

            double magnitudeSquared =
                (stateOne * stateOne) +
                (stateTwo * stateTwo) -
                (coefficient * stateOne * stateTwo);
            return (float)Math.Max(0d, magnitudeSquared);
        }

        private static float ComputeZeroCrossingRate(float[] frame)
        {
            if (frame == null || frame.Length < 2)
            {
                return 0f;
            }

            int crossings = 0;
            for (int index = 1; index < frame.Length; index++)
            {
                bool previousPositive = frame[index - 1] >= 0f;
                bool currentPositive = frame[index] >= 0f;
                if (previousPositive != currentPositive)
                {
                    crossings++;
                }
            }

            return crossings / (float)(frame.Length - 1);
        }

        private static float EstimatePitchHz(float[] samples, int startIndex, int frameSize, int sampleRate)
        {
            if (samples == null || sampleRate <= 0 || frameSize <= 0 || startIndex < 0 || startIndex + frameSize > samples.Length)
            {
                return 0f;
            }

            int minLag = Math.Max(1, sampleRate / 320);
            int maxLag = Math.Min(frameSize - 2, sampleRate / 85);
            if (minLag >= maxLag)
            {
                return 0f;
            }

            float bestScore = 0f;
            int bestLag = 0;
            for (int lag = minLag; lag <= maxLag; lag++)
            {
                double dot = 0d;
                double energyA = 0d;
                double energyB = 0d;
                int maxIndex = frameSize - lag;
                for (int index = 0; index < maxIndex; index++)
                {
                    float left = samples[startIndex + index];
                    float right = samples[startIndex + index + lag];
                    dot += left * right;
                    energyA += left * left;
                    energyB += right * right;
                }

                if (energyA <= 0d || energyB <= 0d)
                {
                    continue;
                }

                float score = (float)(dot / Math.Sqrt(energyA * energyB));
                if (score > bestScore)
                {
                    bestScore = score;
                    bestLag = lag;
                }
            }

            if (bestLag <= 0 || bestScore < 0.22f)
            {
                return 0f;
            }

            return sampleRate / (float)bestLag;
        }

        private static float GetPercentile(List<float> values, float percentile)
        {
            if (values == null || values.Count == 0)
            {
                return 0f;
            }

            List<float> sorted = new List<float>(values);
            sorted.Sort();
            int index = (int)Math.Round((sorted.Count - 1) * Clamp01(percentile));
            index = Math.Max(0, Math.Min(sorted.Count - 1, index));
            return sorted[index];
        }

        private static float Sum(float[] values)
        {
            if (values == null)
            {
                return 0f;
            }

            float sum = 0f;
            for (int index = 0; index < values.Length; index++)
            {
                sum += values[index];
            }

            return sum;
        }

        private static float Max(List<float> values)
        {
            float maximum = 0f;
            if (values == null)
            {
                return maximum;
            }

            for (int index = 0; index < values.Count; index++)
            {
                maximum = Math.Max(maximum, values[index]);
            }

            return maximum;
        }

        private static float Clamp01(float value)
        {
            if (value <= 0f)
            {
                return 0f;
            }

            if (value >= 1f)
            {
                return 1f;
            }

            return value;
        }
    }
}
