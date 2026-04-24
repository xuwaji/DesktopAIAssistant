using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace DesktopAI
{
    public class TextSpeechPresenter : MonoBehaviour, ISpeechPresenter
    {
        [SerializeField] private SpeechBubbleController speechBubbleController;
        [SerializeField] private AudioManager audioManager;

        private readonly object streamQueueGate = new object();
        private readonly Queue<QueuedPresentation> queuedStreamPresentations = new Queue<QueuedPresentation>();
        private CancellationTokenSource currentPresentation;
        private TaskCompletionSource<bool> nextStreamChunkSignal;
        private string activeStreamId = string.Empty;
        private bool activeStreamAwaitingFinalChunk;
        private float lastStreamChunkQueuedAt = -999f;
        private string activeDisplayText = string.Empty;

        public bool IsPresenting { get; private set; }

        public event Action<SpeechPresentationSession> SpeechStarted;
        public event Action SpeechFinished;

        private void Awake()
        {
            if (speechBubbleController == null)
            {
                speechBubbleController = GetComponent<SpeechBubbleController>() ?? GetComponentInChildren<SpeechBubbleController>(true);
            }

            if (audioManager == null)
            {
                audioManager = GetComponent<AudioManager>() ?? GetComponentInChildren<AudioManager>(true);
                if (audioManager == null)
                {
                    audioManager = gameObject.AddComponent<AudioManager>();
                }
            }
        }

        public async Task PresentAsync(string text)
        {
            await PresentAsync(SpeechPresentationRequest.FromText(text));
        }

        public async Task PresentAsync(SpeechPresentationRequest request)
        {
            if (request != null && request.IsStreamChunk && TryAppendStreamChunk(request))
            {
                return;
            }

            Cancel();

            string displayText = ResolveDisplayText(request);
            if (string.IsNullOrWhiteSpace(displayText))
            {
                return;
            }

            currentPresentation = new CancellationTokenSource();
            CancellationToken token = currentPresentation.Token;
            ResetStreamQueueState();
            BeginStreamState(request);
            QueuedPresentation initialPresentation = CreateQueuedPresentation(request, displayText, token);
            if (initialPresentation == null)
            {
                FinishPresentation();
                return;
            }

            try
            {
                IsPresenting = true;
                await PresentQueuedSequenceAsync(initialPresentation, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            finally
            {
                if (currentPresentation != null && currentPresentation.Token == token)
                {
                    FinishPresentation();
                }
            }
        }

        public void Cancel()
        {
            if (currentPresentation == null)
            {
                ResetStreamQueueState();
                return;
            }

            currentPresentation.Cancel();
            SignalQueuedStreamChunk();
            audioManager?.Stop();
            FinishPresentation();
        }

        public bool TryAppendStreamChunk(SpeechPresentationRequest request)
        {
            if (request == null || !request.IsStreamChunk)
            {
                return false;
            }

            QueuedPresentation queuedPresentation;
            lock (streamQueueGate)
            {
                if (currentPresentation == null ||
                    !string.Equals(activeStreamId, request.StreamId, StringComparison.Ordinal) ||
                    !activeStreamAwaitingFinalChunk)
                {
                    return false;
                }

                queuedPresentation = CreateQueuedPresentation(request, ResolveDisplayText(request), currentPresentation.Token);
                if (queuedPresentation == null)
                {
                    return false;
                }

                queuedStreamPresentations.Enqueue(queuedPresentation);
                activeStreamAwaitingFinalChunk = !request.IsFinalStreamChunk;
                lastStreamChunkQueuedAt = Time.unscaledTime;
            }

            SignalQueuedStreamChunk();
            return true;
        }

        public static float EstimateDuration(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return 2.4f;
            }

            int visibleCount = 0;
            int punctuationCount = 0;
            int lineBreakCount = 0;

            foreach (char character in text)
            {
                if (!char.IsWhiteSpace(character))
                {
                    visibleCount++;
                }

                if (character == '。' || character == '！' || character == '？' || character == '!' || character == '?')
                {
                    punctuationCount++;
                }

                if (character == '\n')
                {
                    lineBreakCount++;
                }
            }

            float duration = 1.8f + (visibleCount / 6.5f) + (punctuationCount * 0.35f) + (lineBreakCount * 0.5f);
            return Mathf.Clamp(duration, 2.4f, 18f);
        }

        private void FinishPresentation()
        {
            currentPresentation?.Dispose();
            currentPresentation = null;
            IsPresenting = false;
            ResetStreamQueueState();
            speechBubbleController?.Hide();
            SpeechFinished?.Invoke();
        }

        private async Task<PreparedPresentation> PreparePresentationAsync(
            SpeechPresentationRequest request,
            string displayText,
            CancellationToken token)
        {
            float fallbackDuration = request != null && request.PreferredDurationSeconds.HasValue
                ? Mathf.Max(0.1f, request.PreferredDurationSeconds.Value)
                : EstimateDuration(displayText);

            if (request == null || !request.HasAudio || audioManager == null)
            {
                return new PreparedPresentation(
                    new SpeechPresentationSession(
                        displayText,
                        fallbackDuration,
                        SpeechPresentationMode.TextEstimate,
                        lipSyncPayload: request != null ? request.LipSyncPayload : null,
                        lipSyncPayloadFormat: request != null ? request.LipSyncPayloadFormat : null),
                    null);
            }

            AudioClip clip = await audioManager.CreateClipAsync(
                request.AudioData,
                request.AudioContentType,
                request.AudioBoundaryStyle,
                token);
            if (clip == null)
            {
                Debug.LogWarning(
                    $"TextSpeechPresenter: Falling back to text-only presentation because clip creation failed. " +
                    $"streamId={request.StreamId}, boundary={request.AudioBoundaryStyle}, contentType={request.AudioContentType}, " +
                    $"audioBytes={(request.AudioData != null ? request.AudioData.Length : 0)}");
                return new PreparedPresentation(
                    new SpeechPresentationSession(
                        displayText,
                        fallbackDuration,
                        SpeechPresentationMode.TextEstimate,
                        lipSyncPayload: request.LipSyncPayload,
                        lipSyncPayloadFormat: request.LipSyncPayloadFormat),
                    null);
            }

            float duration = clip.length > 0.05f ? clip.length : fallbackDuration;
            return new PreparedPresentation(
                new SpeechPresentationSession(
                    displayText,
                    duration,
                    SpeechPresentationMode.AudioPlayback,
                    audioManager.OutputSource,
                    request.LipSyncPayload,
                    request.LipSyncPayloadFormat),
                clip);
        }

        private void OnDisable()
        {
            Cancel();
        }

        private async Task PresentQueuedSequenceAsync(QueuedPresentation initialPresentation, CancellationToken token)
        {
            QueuedPresentation activePresentation = initialPresentation;
            while (activePresentation != null)
            {
                PreparedPresentation preparedPresentation = await activePresentation.PreparedPresentationTask;
                if (preparedPresentation == null)
                {
                    return;
                }

                string displayText = ResolveBubbleDisplayText(activePresentation.DisplayText, activePresentation.Request);
                speechBubbleController?.Show(displayText);
                SpeechStarted?.Invoke(preparedPresentation.Session);

                if (preparedPresentation.AudioClip != null && audioManager != null)
                {
                    await audioManager.PlayAudioClipAsync(preparedPresentation.AudioClip, token);
                }
                else
                {
                    float endTime = Time.unscaledTime + preparedPresentation.Session.DurationSeconds;
                    while (Time.unscaledTime < endTime)
                    {
                        token.ThrowIfCancellationRequested();
                        await Task.Delay(50, token);
                    }
                }

                activePresentation = await WaitForNextQueuedPresentationAsync(activePresentation.Request, token);
            }
        }

        private async Task<QueuedPresentation> WaitForNextQueuedPresentationAsync(
            SpeechPresentationRequest completedRequest,
            CancellationToken token)
        {
            if (completedRequest == null || !completedRequest.IsStreamChunk || completedRequest.IsFinalStreamChunk)
            {
                return null;
            }

            while (true)
            {
                TaskCompletionSource<bool> signal = null;
                float remainingHoldSeconds = 0f;

                lock (streamQueueGate)
                {
                    if (queuedStreamPresentations.Count > 0)
                    {
                        return queuedStreamPresentations.Dequeue();
                    }

                    if (currentPresentation == null ||
                        !string.Equals(activeStreamId, completedRequest.StreamId, StringComparison.Ordinal) ||
                        !activeStreamAwaitingFinalChunk)
                    {
                        return null;
                    }

                    remainingHoldSeconds = MainSceneController.AssistantStreamChunkGapHoldSeconds -
                        (Time.unscaledTime - lastStreamChunkQueuedAt);
                    if (remainingHoldSeconds <= 0f)
                    {
                        return null;
                    }

                    if (nextStreamChunkSignal == null || nextStreamChunkSignal.Task.IsCompleted)
                    {
                        nextStreamChunkSignal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    }

                    signal = nextStreamChunkSignal;
                }

                Task completedTask = await Task.WhenAny(
                    signal.Task,
                    Task.Delay(Mathf.CeilToInt(remainingHoldSeconds * 1000f), token));

                token.ThrowIfCancellationRequested();
                if (completedTask != signal.Task)
                {
                    return null;
                }
            }
        }

        private void BeginStreamState(SpeechPresentationRequest request)
        {
            activeStreamId = request != null ? request.StreamId : string.Empty;
            activeStreamAwaitingFinalChunk = request != null && request.IsStreamChunk && !request.IsFinalStreamChunk;
            lastStreamChunkQueuedAt = request != null && request.IsStreamChunk
                ? Time.unscaledTime
                : -999f;
            activeDisplayText = string.Empty;
        }

        private void ResetStreamQueueState()
        {
            lock (streamQueueGate)
            {
                queuedStreamPresentations.Clear();
                nextStreamChunkSignal = null;
                activeStreamId = string.Empty;
                activeStreamAwaitingFinalChunk = false;
                lastStreamChunkQueuedAt = -999f;
                activeDisplayText = string.Empty;
            }
        }

        private void SignalQueuedStreamChunk()
        {
            lock (streamQueueGate)
            {
                nextStreamChunkSignal?.TrySetResult(true);
            }
        }

        private static string ResolveDisplayText(SpeechPresentationRequest request)
        {
            return AIResponseSanitizer.SanitizeForDisplay(request != null ? request.Text : null, "……");
        }

        private string ResolveBubbleDisplayText(string displayText, SpeechPresentationRequest request)
        {
            if (request == null || !request.IsStreamChunk)
            {
                activeDisplayText = displayText;
                return activeDisplayText;
            }

            if (string.IsNullOrWhiteSpace(activeDisplayText))
            {
                activeDisplayText = displayText;
                return activeDisplayText;
            }

            activeDisplayText += displayText;
            return activeDisplayText;
        }

        private QueuedPresentation CreateQueuedPresentation(
            SpeechPresentationRequest request,
            string displayText,
            CancellationToken token)
        {
            if (request == null || string.IsNullOrWhiteSpace(displayText))
            {
                return null;
            }

            return new QueuedPresentation(
                request,
                displayText,
                PreparePresentationAsync(request, displayText, token));
        }

        private sealed class PreparedPresentation
        {
            public PreparedPresentation(SpeechPresentationSession session, AudioClip audioClip)
            {
                Session = session;
                AudioClip = audioClip;
            }

            public SpeechPresentationSession Session { get; }
            public AudioClip AudioClip { get; }
        }

        private sealed class QueuedPresentation
        {
            public QueuedPresentation(
                SpeechPresentationRequest request,
                string displayText,
                Task<PreparedPresentation> preparedPresentationTask)
            {
                Request = request;
                DisplayText = displayText;
                PreparedPresentationTask = preparedPresentationTask;
            }

            public SpeechPresentationRequest Request { get; }
            public string DisplayText { get; }
            public Task<PreparedPresentation> PreparedPresentationTask { get; }
        }
    }
}
