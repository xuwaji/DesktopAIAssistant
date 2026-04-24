using DesktopAI;
using NUnit.Framework;

namespace DesktopAI.Tests.Editor
{
    public sealed class SpeechPresentationRequestEditorTests
    {
        [Test]
        public void FromText_PreservesStreamMetadataForContinuationFallbacks()
        {
            SpeechPresentationRequest request = SpeechPresentationRequest.FromText(
                "第二句继续。",
                preferredDurationSeconds: 1.25f,
                streamId: "stream-continue",
                isStreamContinuation: true,
                isFinalStreamChunk: false);

            Assert.AreEqual("stream-continue", request.StreamId);
            Assert.True(request.IsStreamChunk);
            Assert.True(request.IsStreamContinuation);
            Assert.False(request.IsFinalStreamChunk);
            Assert.AreEqual(SpeechAudioBoundaryStyle.StreamMiddle, request.AudioBoundaryStyle);
        }

        [Test]
        public void AudioBoundaryStyle_MapsFirstAndFinalStreamChunksSeparately()
        {
            SpeechPresentationRequest firstChunk = new SpeechPresentationRequest(
                "第一句。",
                audioData: new byte[] { 1, 2, 3 },
                streamId: "stream-boundary",
                isStreamContinuation: false,
                isFinalStreamChunk: false);
            SpeechPresentationRequest finalChunk = new SpeechPresentationRequest(
                "第二句。",
                audioData: new byte[] { 4, 5, 6 },
                streamId: "stream-boundary",
                isStreamContinuation: true,
                isFinalStreamChunk: true);

            Assert.AreEqual(SpeechAudioBoundaryStyle.StreamStart, firstChunk.AudioBoundaryStyle);
            Assert.AreEqual(SpeechAudioBoundaryStyle.StreamEnd, finalChunk.AudioBoundaryStyle);
        }
    }
}
