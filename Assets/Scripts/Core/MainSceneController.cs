using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.TextCore.LowLevel;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace DesktopAI
{
    public class MainSceneController : MonoBehaviour
    {
        private const float WakeFollowUpSilenceTimeoutSeconds = 3f;
        private const float WakeFollowUpSpeechCheckWindowSeconds = 0.22f;
        private const float WakeFollowUpHardMaxRecordingSeconds = 12f;
        private const int WakeFollowUpSpeechConfirmWindows = 1;
        private const int WakeFollowUpSpeechKeepAliveWindows = 2;
        private const float WakeFollowUpNoiseCalibrationSeconds = 0.7f;
        private const float WakeFollowUpFlatAmbientMaxBurstRatio = 1.72f;
        private const float WakeFollowUpFlatAmbientMinStrongFrameFraction = 0.7f;
        private const int WakeFollowUpIgnoredSegmentStrictKeepAliveThreshold = 2;
        private const float WakeFollowUpMeaningfulTranscriptKeepAliveGraceSeconds = 1.8f;
        private const float WakeWordResumeDelayAfterSpeechSeconds = 0.6f;
        private const float WakeWordResumeDelayAfterReturnSeconds = 0.35f;
        private const float WakeWordResumeDelayAfterCaptureStopSeconds = 0.28f;
        private const float HoverInteractionCooldownSeconds = 1.2f;
        private const int MaxConcurrentConversationTurns = 3;
        private const int ConversationTurnExecutionTimeoutMilliseconds = 90000;
        private const float WakeFollowUpStreamingMinSegmentSeconds = 0.52f;
        private const float WakeFollowUpStreamingMaxSegmentSeconds = 1.6f;
        private const float WakeFollowUpStreamingSilenceFlushSeconds = 0.18f;
        private const float WakeFollowUpStreamingTrailingTrimSeconds = 0.06f;
        private const float WakeFollowUpStreamingForceFlushMinSeconds = 0.12f;
        private const int WakeFollowUpSegmentRecognitionTimeoutSeconds = 18;
        private const int WakeFollowUpOneShotRecognitionTimeoutSeconds = 24;
        private const float WakeFollowUpPreRollSeconds = 2f;
        private const float WakeFollowUpPreRollMinimumSeconds = 0.3f;
        private const int WakeFollowUpPreRollRecognitionTimeoutSeconds = 12;
        private const float WakeFollowUpStreamingCompletionTimeoutSeconds = 24f;
        private const int WakeFollowUpStreamingPromptTailChars = 20;
        private const float WakeFollowUpSpeakerGuardMinimumDurationSeconds = 0.34f;
        private const float WakeFollowUpSpeakerSimilarityThreshold = 0.76f;
        private const float WakeFollowUpSpeakerShortSegmentSimilarityThreshold = 0.79f;
        private const float WakeFollowUpSpeakerConfidenceTightenThreshold = 0.48f;
        private const int MaxConversationEntries = 120;
        internal const float AssistantStreamChunkGapHoldSeconds = 2.6f;
        private const string ConversationInputSourceTyped = "typed";
        private const string ConversationInputSourceVoice = "voice";
        private const string WakeFollowUpSttPurpose = "wake_followup";
        private static readonly Regex ConversationColorTagPattern = new Regex(@"</?color(?:=[^>]+)?>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex DesktopActionUrlPattern = new Regex(@"https?://[^\s\]\)）>}]+", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex DesktopActionWindowsPathPattern = new Regex(@"[A-Za-z]:\\(?:[^\\/:*?""<>|\r\n]+\\)*[^\\/:*?""<>|\r\n]*", RegexOptions.Compiled);
        private static readonly string[] WakeFollowUpStreamingFillerTokens =
        {
            "thank you",
            "thanks",
            "嗯",
            "啊",
            "哦",
            "喔",
            "呃",
            "额",
            "欸",
            "诶",
            "哎",
            "ah",
            "oh",
            "uh",
            "um",
            "hmm",
            "hey",
            "yes",
            "yeah",
            "でも",
            "あの",
            "えっと",
        };
        private static readonly HashSet<string> LegacyRuntimeUiObjectNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "DebugControlPanel",
            "RecordButton",
            "InitButton",
            "RefreshModelsButton",
            "ConversationText",
            "StatusText",
            "StatusLabel",
            "ModelTitleLabel",
            "MicrophoneTitleLabel",
            "ModelGrid",
            "MicrophoneGrid",
        };
        private static readonly string[] LegacyRuntimeUiTextSnippets =
        {
            "模型切换",
            "麦克风切换",
            "对话记录会显示在这里",
            "运行时模型与麦克风切换面板",
            "启动后会自动显示可切换模型",
            "未检测到麦克风输入设备",
            "当前：未加载",
            "当前：未检测到麦克风",
        };

        [Header("UI References")]
        [SerializeField] private TMP_FontAsset sharedUiFont;

        [Header("Backend")]
        public BackendClient backendClient;

        [Header("Character")]
        public ElysiaIdleAnim idleAnim;
        public LipSync lipSync;
        public Animator characterAnimator;
        [SerializeField] private PetMotionProfileLibrary motionProfileLibrary;
        [SerializeField] private bool startWithPinnedStageShell;
        [SerializeField] private bool hideStageShellUntilManualOpen = true;

        private static MainSceneController instance;

        private AppSettingsData settings;
        private ShellHost shellHost;
        private PetBehaviorController behaviorController;
        private PetInteractionController interactionController;
        private LookAtTargetController lookAtTargetController;
        private SpeechBubbleController speechBubbleController;
        private TextSpeechPresenter textSpeechPresenter;
        private WakeWordListener wakeWordListener;
        private ConversationShellPanel conversationShellPanel;
        private PetStageShellController stageShellController;
        private SpeechChoreographyDirector speechChoreographyDirector;
        private AvatarPresetController avatarPresetController;
        private readonly WpfControlBridge controlBridge = new WpfControlBridge();
        [SerializeField] private bool showConversationShell = true;
        [SerializeField] private Font sharedUiSourceFont;
        private static TMP_FontAsset runtimeUiFontAsset;
        private bool conversationShellPinned;
        private bool conversationShellDetailExpanded;
        private Vector2 conversationShellDockViewportAnchor = new Vector2(0.66f, 0.52f);
        private bool isProcessing;
        private bool retryableSpeechErrorPending;
        private bool greetedAfterInit;
        private bool backendErrorHandledForCurrentRequest;
        private bool suppressWakeFollowUpRetryableError;
        private bool isWakeWordFollowUpRecordingActive;
        private float shellInteractiveUntil;
        private float lastHoverInteractionAt = -10f;
        private int wakeWordRecordingSessionId;
        private string pendingWakeWordCommandPrefix;
        private string pendingWakeWordDisplayPrefix;
        private readonly Queue<ConversationTurnRequest> pendingConversationTurns = new Queue<ConversationTurnRequest>();
        private readonly List<AssistantReply> pendingAssistantReplies = new List<AssistantReply>();
        private readonly Dictionary<int, ConversationTurnResult> completedConversationTurnResults = new Dictionary<int, ConversationTurnResult>();
        private bool isConversationTurnProcessorRunning;
        private bool isAssistantPresentationActive;
        private TaskCompletionSource<bool> activeAssistantTurnCompletion;
        private bool suppressPresentationFinishRecovery;
        private bool voiceInputInterruptionPending;
        private int nextConversationTurnDisplayId = 1;
        private int nextConversationTurnOutputDisplayId = 1;
        private int activeConversationTurnCount;
        private int assistantPresentationDispatchId;
        private int wakeWordFollowUpNextSegmentStartSampleFrame;
        private float wakeWordFollowUpLastConfirmedSpeechAt;
        private float wakeWordFollowUpLastMeaningfulTranscriptAt;
        private int wakeWordFollowUpIgnoredSegmentStreak;
        private int wakeWordFollowUpQueuedSegmentCount;
        private string wakeWordFollowUpStreamingTranscript;
        private Task wakeWordFollowUpStreamingRecognitionTask = Task.CompletedTask;
        private string wakeWordFollowUpPreRollTranscript;
        private Task<string> wakeWordFollowUpPreRollRecognitionTask = Task.FromResult<string>(null);
        private WakeWordSpeakerVoiceGuard.SpeakerSignature wakeWordFollowUpSpeakerAnchor;
        private float wakeWordFollowUpSpeakerAnchorSilenceThreshold = 0.0016f;
        private float wakeWordFollowUpSpeakerAnchorArmedAt = -999f;
        private string wakeWordFollowUpSpeakerAnchorTranscript;
        private string activeAssistantStreamId = string.Empty;
        private bool assistantStreamAwaitingFinalChunk;
        private float lastAssistantStreamChunkQueuedAt = -999f;
        private bool manualRecordingStopRequested;
        private string currentStatusText = string.Empty;
        private readonly StringBuilder conversationLogBuilder = new StringBuilder();
        private readonly List<string> conversationEntries = new List<string>();
        private string currentSystemInfoText = string.Empty;
        private string currentSessionModeOverride = string.Empty;
        private float nextLegacyUiCleanupAt;
        private int conversationPipelineGeneration = 1;

        private void Awake()
        {
            System.Threading.Thread.CurrentThread.CurrentCulture = new CultureInfo("zh-CN");
            System.Threading.Thread.CurrentThread.CurrentUICulture = new CultureInfo("zh-CN");

            if (!RegisterSingleton())
            {
                return;
            }

            settings = AppSettingsLoader.Load();
            RuntimeDiagnosticLog.Initialize();
            RuntimeDiagnosticLog.AddNote("MainSceneController.Awake completed.");
            ResolveReferences();
            HookBackend();
            HookInteraction();
            HookSpeechPresenter();
            ConfigureShellHost();
        }

        private void Start()
        {
            conversationShellPanel?.SetVisible(showConversationShell);
            RequestInitialization(BuildManualInitStatus());
        }

        private void Update()
        {
            UpdateShellInteractivity();
            HandleManualRecordingAutoStop();
            CleanupLegacyRuntimeUiIfNeeded();
        }

        private void ResolveReferences()
        {
            if (backendClient == null)
            {
                backendClient = FindObjectsOfType<BackendClient>(true)
                    .OrderByDescending(GetBackendScore)
                    .FirstOrDefault();
            }

            if (lipSync == null)
            {
                lipSync = FindObjectOfType<LipSync>(true);
            }

            if (characterAnimator == null)
            {
                characterAnimator = lipSync != null
                    ? lipSync.GetComponentInParent<Animator>()
                    : FindObjectOfType<Animator>(true);
            }

            if (idleAnim == null && characterAnimator != null)
            {
                idleAnim = characterAnimator.GetComponent<ElysiaIdleAnim>() ??
                           characterAnimator.GetComponentInChildren<ElysiaIdleAnim>(true);
            }

            Transform modelRoot = characterAnimator != null
                ? characterAnimator.transform.root
                : (lipSync != null ? lipSync.transform.root : null);

            if (modelRoot != null)
            {
                lookAtTargetController = modelRoot.GetComponent<LookAtTargetController>() ??
                                         modelRoot.gameObject.AddComponent<LookAtTargetController>();

                behaviorController = modelRoot.GetComponent<PetBehaviorController>() ??
                                     modelRoot.gameObject.AddComponent<PetBehaviorController>();

                interactionController = modelRoot.GetComponent<PetInteractionController>() ??
                                        modelRoot.gameObject.AddComponent<PetInteractionController>();

                avatarPresetController = modelRoot.GetComponent<AvatarPresetController>() ??
                                         modelRoot.gameObject.AddComponent<AvatarPresetController>();

                speechChoreographyDirector = modelRoot.GetComponent<SpeechChoreographyDirector>() ??
                                             modelRoot.gameObject.AddComponent<SpeechChoreographyDirector>();
            }

            Canvas sceneCanvas = GetComponent<Canvas>() ?? GetComponentInParent<Canvas>() ?? FindObjectOfType<Canvas>();
            if (sceneCanvas != null)
            {
                RemoveLegacyRuntimeUiObjects(sceneCanvas.transform);

                speechBubbleController = sceneCanvas.GetComponent<SpeechBubbleController>() ??
                                         sceneCanvas.gameObject.AddComponent<SpeechBubbleController>();

                textSpeechPresenter = sceneCanvas.GetComponent<TextSpeechPresenter>() ??
                                      sceneCanvas.gameObject.AddComponent<TextSpeechPresenter>();

                conversationShellPanel = sceneCanvas.GetComponent<ConversationShellPanel>() ??
                                         sceneCanvas.gameObject.AddComponent<ConversationShellPanel>();

                Transform speechAnchor = ResolveSpeechAnchor();
                speechBubbleController.SetAnchor(speechAnchor);
                conversationShellPanel.Bind(this);
                conversationShellPinned = startWithPinnedStageShell && !hideStageShellUntilManualOpen;
                conversationShellDetailExpanded = false;
                showConversationShell = conversationShellPinned;
                conversationShellPanel.SetStageState(
                    showConversationShell,
                    conversationShellPinned,
                    detailExpanded: conversationShellDetailExpanded,
                    dockViewportAnchor: conversationShellDockViewportAnchor);

                stageShellController = sceneCanvas.GetComponent<PetStageShellController>() ??
                                       sceneCanvas.gameObject.AddComponent<PetStageShellController>();
                stageShellController.Bind(this, sceneCanvas, speechAnchor, interactionController);
            }

            if (backendClient != null)
            {
                wakeWordListener = backendClient.GetComponent<WakeWordListener>() ??
                                   backendClient.gameObject.AddComponent<WakeWordListener>();
                wakeWordListener.Configure(backendClient, this, settings);
            }

            avatarPresetController?.Bind(speechBubbleController);
            speechChoreographyDirector?.Bind(
                behaviorController,
                behaviorController != null ? behaviorController.GetComponent<PetUpperBodyPoseController>() : null,
                motionProfileLibrary);
            speechChoreographyDirector?.SetMode(CurrentSessionMode);

            ApplySharedUiFont();
        }

        private void ConfigureShellHost()
        {
            ShellHost[] hosts = GetComponents<ShellHost>();
            foreach (ShellHost host in hosts)
            {
                Destroy(host);
            }

            shellHost = settings != null && settings.IsFloatingMode
                ? gameObject.AddComponent<FloatingShellHost>()
                : gameObject.AddComponent<WindowedShellHost>();

            shellHost.Apply(settings);
        }

        private void HookBackend()
        {
            if (backendClient == null)
            {
                return;
            }

            backendClient.OnSpeechRecognized -= OnSpeechRecognized;
            backendClient.OnAssistantReply -= OnAssistantReply;
            backendClient.OnCommandExecuted -= OnCommandExecuted;
            backendClient.OnError -= OnError;
            backendClient.OnInitialized -= OnInitialized;

            backendClient.OnSpeechRecognized += OnSpeechRecognized;
            backendClient.OnAssistantReply += OnAssistantReply;
            backendClient.OnCommandExecuted += OnCommandExecuted;
            backendClient.OnError += OnError;
            backendClient.OnInitialized += OnInitialized;
        }

        private void HookInteraction()
        {
            if (interactionController == null)
            {
                return;
            }

            interactionController.HoverChanged -= OnPetHoverChanged;
            interactionController.SingleClicked -= OnPetSingleClicked;
            interactionController.DoubleClicked -= OnPetDoubleClicked;

            interactionController.HoverChanged += OnPetHoverChanged;
            interactionController.SingleClicked += OnPetSingleClicked;
            interactionController.DoubleClicked += OnPetDoubleClicked;
        }

        private void HookSpeechPresenter()
        {
            if (textSpeechPresenter == null)
            {
                return;
            }

            textSpeechPresenter.SpeechStarted -= OnSpeechPresentationStarted;
            textSpeechPresenter.SpeechFinished -= OnSpeechPresentationFinished;

            textSpeechPresenter.SpeechStarted += OnSpeechPresentationStarted;
            textSpeechPresenter.SpeechFinished += OnSpeechPresentationFinished;
        }

        private void UpdateShellInteractivity()
        {
            if (shellHost == null)
            {
                return;
            }

            bool overUi = EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();
            bool overPet = interactionController != null && interactionController.IsPointerOverPet;
            bool shouldHoldInteractive = overUi || overPet;
            if (shouldHoldInteractive)
            {
                shellInteractiveUntil = Time.unscaledTime + 0.18f;
            }

            shellHost.SetInteractive(shouldHoldInteractive || Time.unscaledTime < shellInteractiveUntil);
        }

        private void OnInitButtonClicked()
        {
            retryableSpeechErrorPending = false;
            RequestInitialization("正在初始化...");
        }

        private void OnRecordButtonClicked()
        {
            if (backendClient == null)
            {
                UpdateStatus("后端客户端未就绪。");
                return;
            }

            if (backendClient.IsRecording)
            {
                UpdateStatus("正在结束录音...");
                retryableSpeechErrorPending = false;
                if (isWakeWordFollowUpRecordingActive)
                {
                    _ = StopWakeWordFollowUpRecordingAsync(wakeWordRecordingSessionId, true);
                }
                else
                {
                    _ = StopRecordingAsync();
                }
            }
            else
            {
                UpdateStatus("正在开始录音...");
                StartRecording();
            }
        }

        private void StartRecording()
        {
            _ = StartRecordingAsync();
        }

        private async Task StartRecordingAsync()
        {
            if (backendClient == null)
            {
                return;
            }

            if (!backendClient.IsInitialized)
            {
                isProcessing = true;
                UpdateStatus(BuildManualInitStatus());
                bool initialized = await backendClient.EnsureInitializedAsync();
                if (!initialized || !backendClient.IsInitialized)
                {
                    behaviorController?.ReturnToIdle();
                    UpdateStatus("服务初始化失败，请稍后重试。");
                    isProcessing = false;
                    return;
                }
            }

            retryableSpeechErrorPending = false;
            manualRecordingStopRequested = false;
            StopLipSyncAnimationIfAvailable();
            wakeWordRecordingSessionId++;
            isWakeWordFollowUpRecordingActive = false;
            isProcessing = true;
            UpdateStatus(HasPendingConversationWork() ? "准备并行录音..." : "准备录音...");

            if (wakeWordListener != null)
            {
                wakeWordListener.SuspendListening(Mathf.Max(0.8f, backendClient.MicrophoneStartTimeoutSeconds + 0.2f));
                await Task.Delay(80);
            }

            bool started = await backendClient.StartRecordingAsync();
            if (!started)
            {
                behaviorController?.ReturnToIdle();
                UpdateStatus("录音启动失败");
                isProcessing = false;
                return;
            }

            behaviorController?.EnterListening();
            UpdateStatus(BuildManualRecordingStatus());
        }

        private async Task StopRecordingAsync()
        {
            if (backendClient == null || manualRecordingStopRequested)
            {
                return;
            }

            manualRecordingStopRequested = true;
            retryableSpeechErrorPending = false;
            behaviorController?.EnterThinking();
            UpdateStatus("正在识别...");

            try
            {
                string transcript = await backendClient.StopRecordingAndRecognizeSilentlyAsync();
                if (string.IsNullOrWhiteSpace(transcript))
                {
                    if (HasPendingConversationWork())
                    {
                        RefreshStatusForCurrentActivity();
                        return;
                    }

                    ReturnToStartRecordingState("未识别清楚，请点击“开始录音”重试。");
                    return;
                }

                retryableSpeechErrorPending = false;
                if (await TryHandleRecognizedVoiceIntentAsync(transcript))
                {
                    return;
                }

                EnqueueConversationTurn(transcript, ConversationInputSourceVoice);
            }
            finally
            {
                manualRecordingStopRequested = false;
            }
        }

        private void OnSpeechRecognized(string text)
        {
            retryableSpeechErrorPending = false;
            AddToConversation(
                $"<color=#888>{DateTime.Now:HH:mm:ss}</color> <color=#4FC3F7>你:</color> " +
                $"{PrepareConversationRichTextPayload(text, text)}");
            behaviorController?.EnterThinking();
            speechChoreographyDirector?.NotifyInteraction(PetInteractionCue.Voice, CurrentSessionMode);
            UpdateStatus("正在思考...");
        }

        private void OnAssistantReply(AssistantReply reply)
        {
            AssistantReply resolvedReply = reply ?? AssistantReply.CreateTextOnly("……");
            if (!resolvedReply.SkipConversationLine)
            {
                AppendAssistantConversationLine(null, resolvedReply.DisplayText);
            }
            QueueAssistantReplyForPlayback(resolvedReply);
        }

        private async Task PresentResponseAsync(SpeechPresentationRequest request, int dispatchId)
        {
            if (dispatchId != assistantPresentationDispatchId)
            {
                return;
            }

            if (textSpeechPresenter == null || request == null || string.IsNullOrWhiteSpace(request.Text))
            {
                if (dispatchId == assistantPresentationDispatchId)
                {
                    isAssistantPresentationActive = false;
                    retryableSpeechErrorPending = false;
                    CompleteAssistantTurnOutputWait();
                    FinalizeConversationPipelineIfIdle();
                }
                return;
            }

            await textSpeechPresenter.PresentAsync(request);
        }

        private void OnCommandExecuted(string result)
        {
            Debug.Log($"[Command] {result}");
            AddToConversation(
                $"<color=#888>{DateTime.Now:HH:mm:ss}</color> <color=#90EE90>[系统]</color> " +
                $"{PrepareConversationRichTextPayload(result, result)}");
            behaviorController?.PlaySuccessReaction();
        }

        private void OnError(string error)
        {
            backendErrorHandledForCurrentRequest = true;
            string errorCode = backendClient != null ? backendClient.LastErrorCode : null;
            bool isRetryableSpeechError = IsRetryableSpeechError(error, errorCode);
            bool isBackendUnavailableError = IsBackendUnavailableError(error, errorCode);
            bool suppressRetryableWakeFollowUpError = suppressWakeFollowUpRetryableError;
            suppressWakeFollowUpRetryableError = false;
            string resolvedError = ResolveUserFacingError(error, errorCode);

            if (suppressRetryableWakeFollowUpError && isRetryableSpeechError)
            {
                textSpeechPresenter?.Cancel();
                StopLipSyncAnimationIfAvailable();
                ReturnToStartRecordingState(BuildIdleStatus());

                return;
            }

            textSpeechPresenter?.Cancel();
            StopLipSyncAnimationIfAvailable();
            AddToConversation($"<color=#FF6B6B>错误:</color> {PrepareConversationRichTextPayload(resolvedError, resolvedError)}");
            ReturnToStartRecordingState(
                isRetryableSpeechError
                    ? "未识别清楚，请点击“开始录音”重试。"
                    : isBackendUnavailableError
                        ? "后端服务未启动或未就绪，请稍后再试。"
                    : $"错误：{resolvedError}。请点击“开始录音”重试。",
                playErrorReaction: !isRetryableSpeechError);
        }

        private void OnInitialized()
        {
            retryableSpeechErrorPending = false;
            wakeWordListener?.NotifyWakeWordCycleCompleted();
            UpdateStatus(BuildIdleStatus());

            _ = UpdateSystemInfoAsync();
            _ = RefreshFrontendStateAsync(true);

            if (!greetedAfterInit)
            {
                behaviorController?.PlayStartupGreet();
                greetedAfterInit = true;
            }

            speechChoreographyDirector?.SetMode(CurrentSessionMode);
        }

        private void OnPetHoverChanged(bool isHovered)
        {
            behaviorController?.SetHover(isHovered);
            if (isHovered && Time.unscaledTime - lastHoverInteractionAt >= HoverInteractionCooldownSeconds)
            {
                lastHoverInteractionAt = Time.unscaledTime;
                speechChoreographyDirector?.NotifyInteraction(PetInteractionCue.Hover, CurrentSessionMode);
            }
        }

        private void OnPetSingleClicked()
        {
            behaviorController?.PlaySingleClickReaction();
            speechChoreographyDirector?.NotifyInteraction(PetInteractionCue.Click, CurrentSessionMode);
        }

        private void OnPetDoubleClicked()
        {
            behaviorController?.PlayDoubleClickReaction();
            speechChoreographyDirector?.NotifyInteraction(PetInteractionCue.DoubleClick, CurrentSessionMode);
        }

        private void OnSpeechPresentationStarted(SpeechPresentationSession session)
        {
            isAssistantPresentationActive = true;
            retryableSpeechErrorPending = false;
            wakeWordListener?.SuspendListening(GetWakeWordListeningSuspendSecondsForPresentation(
                session != null ? session.DurationSeconds : 0f));
            StartLipSyncForPresentationIfAvailable(session);
            behaviorController?.EnterTalking(session != null ? session.DurationSeconds : 0f);
            speechChoreographyDirector?.OnSpeechStarted(session, CurrentSessionMode);
            UpdateStatus(backendClient != null && backendClient.IsRecording
                ? BuildManualRecordingStatus()
                : BuildConversationReplyingStatus());
        }

        private void OnSpeechPresentationFinished()
        {
            StopLipSyncAnimationIfAvailable();
            speechChoreographyDirector?.OnSpeechFinished();
            isAssistantPresentationActive = false;
            retryableSpeechErrorPending = false;
            CompleteAssistantTurnOutputWait();
            if (suppressPresentationFinishRecovery)
            {
                suppressPresentationFinishRecovery = false;
                return;
            }

            FinalizeConversationPipelineIfIdle();
        }

        private async Task UpdateSystemInfoAsync()
        {
            if (backendClient == null)
            {
                return;
            }

            string info = await backendClient.GetSystemInfoAsync();
            if (!string.IsNullOrEmpty(info))
            {
                currentSystemInfoText = info;
            }
        }

        private void UpdateStatus(string status)
        {
            currentStatusText = status ?? string.Empty;
        }

        private bool IsRetryableSpeechError(string error, string errorCode = null)
        {
            if (!string.IsNullOrWhiteSpace(errorCode) &&
                (string.Equals(errorCode, "stt_no_speech", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(errorCode, "stt_retryable_audio", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            if (string.IsNullOrWhiteSpace(error))
            {
                return false;
            }

            return error.IndexOf("未识别清楚", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   error.IndexOf("音量过低", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   error.IndexOf("噪声过大", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   error.IndexOf("请靠近麦克风后重试", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   error.IndexOf("No speech recognized", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   error.IndexOf("Audio signal is silent", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   error.IndexOf("Audio data is empty", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private bool IsBackendUnavailableError(string error, string errorCode = null)
        {
            if (!string.IsNullOrWhiteSpace(errorCode) &&
                string.Equals(errorCode, "backend_unavailable", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (string.IsNullOrWhiteSpace(error))
            {
                return false;
            }

            return error.IndexOf("Backend unavailable", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   error.IndexOf("后端不可用", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   error.IndexOf("无法连接后端", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private string ResolveUserFacingError(string error, string errorCode = null)
        {
            if (IsRetryableSpeechError(error, errorCode))
            {
                return "未识别清楚，请靠近麦克风后重试。";
            }

            if (IsBackendUnavailableError(error, errorCode))
            {
                return "后端服务未启动或未就绪，请稍后再试。";
            }

            if (!string.IsNullOrWhiteSpace(errorCode))
            {
                if (string.Equals(errorCode, "chat_timeout", StringComparison.OrdinalIgnoreCase))
                {
                    return "对话请求超时，请稍后再试。";
                }

                if (string.Equals(errorCode, "stt_timeout", StringComparison.OrdinalIgnoreCase))
                {
                    return "语音识别超时，请重试。";
                }

                if (string.Equals(errorCode, "backend_timeout", StringComparison.OrdinalIgnoreCase))
                {
                    return "后端处理超时，请重试。";
                }
            }

            if (string.IsNullOrWhiteSpace(error))
            {
                return "处理失败，请重试。";
            }

            if (error.IndexOf("对话请求超时", StringComparison.OrdinalIgnoreCase) >= 0 ||
                error.IndexOf("Chat failed", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "对话请求超时，请稍后再试。";
            }

            if (error.IndexOf("语音识别超时", StringComparison.OrdinalIgnoreCase) >= 0 ||
                error.IndexOf("Speech recognition failed", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "语音识别超时，请重试。";
            }

            if (RuntimeAudioRecovery.IsOutputDeviceInitializationFailure(error) ||
                error.IndexOf("Unity 音频输出设备初始化失败", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "Unity 音频输出设备初始化失败，请检查扬声器、耳机或虚拟声卡。";
            }

            if (error.IndexOf("Microphone did not become ready in time", StringComparison.OrdinalIgnoreCase) >= 0 ||
                error.IndexOf("麦克风启动超时", StringComparison.OrdinalIgnoreCase) >= 0 ||
                error.IndexOf("Failed to start microphone", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "麦克风启动失败，请检查设备连接或切换到其他麦克风。";
            }

            if (error.IndexOf("No microphone found", StringComparison.OrdinalIgnoreCase) >= 0 ||
                error.IndexOf("未检测到麦克风", StringComparison.OrdinalIgnoreCase) >= 0 ||
                error.IndexOf("选中的麦克风不可用", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "当前麦克风不可用，请检查连接或切换到其他麦克风。";
            }

            if (error.IndexOf("处理超时", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "后端处理超时，请重试。";
            }

            return error;
        }

        public async Task HandleWakeWordTriggerAsync(string transcript, string commandText, float followUpRecordSeconds)
        {
            if (backendClient == null || backendClient.IsRecording)
            {
                ClearWakeWordFollowUpSpeakerAnchor();
                return;
            }

            if (isProcessing && !CanAcceptVoiceInputWhileBusy)
            {
                ClearWakeWordFollowUpSpeakerAnchor();
                return;
            }

            if (CanAcceptVoiceInputWhileBusy)
            {
                voiceInputInterruptionPending = true;
            }

            if (CanAcceptVoiceInputDuringReply)
            {
                PrepareAssistantSpeechInterruptionForVoiceInput();
                await Task.Delay(30);
            }

            string dispatchCommand = ResolveWakeWordCommandPrefix(commandText);
            pendingWakeWordDisplayPrefix = NormalizeWakeWordCommand(dispatchCommand);
            AddToConversation(
                $"<color=#888>{DateTime.Now:HH:mm:ss}</color> <color=#FFD54F>[唤醒]</color> " +
                "<color=#BBBBBB>已检测到唤醒词</color>");
            behaviorController?.PlaySuccessReaction();
            await StartWakeWordFollowUpRecordingAsync(followUpRecordSeconds, dispatchCommand);
        }

        private void ResumeWakeWordListeningAfterCaptureStop(float resumeDelaySeconds = WakeWordResumeDelayAfterCaptureStopSeconds)
        {
            if (wakeWordListener == null)
            {
                return;
            }

            if (backendClient != null && backendClient.IsRecording)
            {
                return;
            }

            wakeWordListener.NotifyWakeWordCycleCompleted(resumeDelaySeconds);
        }

        private string ResolveWakeWordCommandPrefix(string commandText)
        {
            string dispatchCommand = BuildWakeWordDispatchCommand(commandText);
            if (string.IsNullOrWhiteSpace(dispatchCommand))
            {
                return null;
            }

            // Wake snippets should only carry tiny summon phrases. Actual content
            // is captured in the dedicated follow-up recording to avoid prompt-echo
            // or wake-word hallucinations becoming real commands.
            return TryBuildImmediateWakeWordResponse(dispatchCommand, out _)
                ? dispatchCommand
                : null;
        }

        private string BuildWakeWordDispatchCommand(string commandText)
        {
            string normalizedCommand = NormalizeWakeWordCommand(commandText);
            if (string.IsNullOrWhiteSpace(normalizedCommand))
            {
                return normalizedCommand;
            }

            string trimmedCommand = RemoveEmbeddedWakeWordTokens(normalizedCommand);
            trimmedCommand = CollapseDuplicateWakePhrase(trimmedCommand);
            return NormalizeWakeWordCommand(trimmedCommand);
        }

        private string CanonicalizeWakeWordFollowUpTranscript(string transcript, bool isStreamingPartial = false)
        {
            string normalizedTranscript = NormalizeWakeWordCommand(transcript);
            if (string.IsNullOrWhiteSpace(normalizedTranscript))
            {
                return null;
            }

            string withoutWakeWords = BuildWakeWordDispatchCommand(normalizedTranscript);
            string normalizedWithoutWakeWords = NormalizeWakeWordCommand(withoutWakeWords);
            if (!string.IsNullOrWhiteSpace(normalizedWithoutWakeWords))
            {
                normalizedTranscript = normalizedWithoutWakeWords;
            }

            normalizedTranscript = ReplaceWakeWordFollowUpHomophones(normalizedTranscript);
            if (TryNormalizeWakeWordSessionModeCommand(normalizedTranscript, out string canonicalModeCommand))
            {
                return canonicalModeCommand;
            }

            if (TryExtractCanonicalWakeFollowUpShortCommand(normalizedTranscript, out string canonicalShortCommand))
            {
                return canonicalShortCommand;
            }

            if (LooksLikeGarbledWakeFollowUpTranscript(normalizedTranscript, isStreamingPartial))
            {
                return null;
            }

            return normalizedTranscript;
        }

        private bool TryExtractCanonicalWakeFollowUpShortCommand(string transcript, out string canonicalCommand)
        {
            canonicalCommand = null;
            string normalizedTranscript = ReplaceWakeWordFollowUpHomophones(NormalizeWakeWordCommand(transcript));
            if (string.IsNullOrWhiteSpace(normalizedTranscript))
            {
                return false;
            }

            string[] phrases =
            {
                "你在吗",
                "在吗",
                "在不在",
                "你在不在",
                "你在这里吗",
                "在这里吗",
                "你有空吗",
                "有空吗",
                "你醒着吗",
                "醒着吗",
                "你在干嘛",
                "在干嘛",
                "你在做什么",
                "在做什么",
                "你能听到吗",
                "能听到吗",
                "你能听见吗",
                "能听见吗",
                "你听得到吗",
                "听得到吗",
                "你听得见吗",
                "听得见吗",
                "听到吗",
                "收到吗",
                "你好",
                "你好呀",
                "哈喽",
                "嗨",
                "出来",
                "出来一下",
                "回我一下",
                "理理我",
            };

            for (int index = 0; index < phrases.Length; index++)
            {
                string phrase = phrases[index];
                if (normalizedTranscript.IndexOf(phrase, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    canonicalCommand = phrase;
                    return true;
                }
            }

            return false;
        }

        private string ReplaceWakeWordFollowUpHomophones(string text)
        {
            string normalizedText = NormalizeWakeWordCommand(text);
            if (string.IsNullOrWhiteSpace(normalizedText))
            {
                return null;
            }

            string result = normalizedText;
            result = ReplaceIgnoreCase(result, "在马", "在吗");
            result = ReplaceIgnoreCase(result, "在麻", "在吗");
            result = ReplaceIgnoreCase(result, "在嘛", "在吗");
            result = ReplaceIgnoreCase(result, "你在马", "你在吗");
            result = ReplaceIgnoreCase(result, "你在麻", "你在吗");
            result = ReplaceIgnoreCase(result, "你在嘛", "你在吗");
            result = ReplaceIgnoreCase(result, "能听到马", "能听到吗");
            result = ReplaceIgnoreCase(result, "能听到嘛", "能听到吗");
            result = ReplaceIgnoreCase(result, "听得到马", "听得到吗");
            result = ReplaceIgnoreCase(result, "听得见马", "听得见吗");
            return result;
        }

        private bool TryNormalizeWakeWordSessionModeCommand(string transcript, out string canonicalCommand)
        {
            canonicalCommand = null;
            string normalizedTranscript = NormalizeWakeWordCommand(transcript);
            if (string.IsNullOrWhiteSpace(normalizedTranscript))
            {
                return false;
            }

            string compactTranscript = RemoveWakeWordCommandWhitespace(normalizedTranscript).ToLowerInvariant();
            bool hasSwitchCue = ContainsAnyWakeWordToken(
                normalizedTranscript,
                "切换",
                "切到",
                "切成",
                "切换到",
                "切换成",
                "切换为",
                "改成",
                "改为",
                "换成",
                "换到",
                "换为",
                "设为",
                "设置为");
            bool hasModeCue = normalizedTranscript.IndexOf("模式", StringComparison.OrdinalIgnoreCase) >= 0;
            bool hasTaskPanelCue = ContainsAnyWakeWordToken(normalizedTranscript, "面板", "panel", "任务");
            bool matchesExplicitCodingModePhrase =
                compactTranscript.Contains("编程模式") ||
                compactTranscript.Contains("coding模式") ||
                compactTranscript.Contains("codingmode") ||
                compactTranscript.Contains("agent模式") ||
                compactTranscript.Contains("agentmode") ||
                compactTranscript.Contains("代理模式") ||
                compactTranscript.Contains("代里模式") ||
                compactTranscript.Contains("带里模式") ||
                compactTranscript.Contains("阿井特模式") ||
                compactTranscript.Contains("艾井特模式") ||
                compactTranscript.Contains("诶井特模式") ||
                compactTranscript.Contains("欸井特模式") ||
                compactTranscript.Contains("哎井特模式") ||
                compactTranscript.Contains("阿gent模式") ||
                compactTranscript.Contains("艾gent模式") ||
                compactTranscript.Contains("诶gent模式") ||
                compactTranscript.Contains("欸gent模式") ||
                compactTranscript.Contains("哎gent模式") ||
                compactTranscript.Contains("a模式") ||
                compactTranscript.Contains("amode");
            bool matchesCodingAlias =
                compactTranscript.Contains("coding") ||
                compactTranscript.Contains("编程") ||
                compactTranscript.Contains("agent") ||
                compactTranscript.Contains("代理") ||
                compactTranscript.Contains("代里") ||
                compactTranscript.Contains("带里") ||
                compactTranscript.Contains("打里面") ||
                compactTranscript.Contains("打里") ||
                compactTranscript.Contains("阿井特") ||
                compactTranscript.Contains("艾井特") ||
                compactTranscript.Contains("诶井特") ||
                compactTranscript.Contains("欸井特") ||
                compactTranscript.Contains("哎井特") ||
                compactTranscript.Contains("阿gent") ||
                compactTranscript.Contains("艾gent") ||
                compactTranscript.Contains("诶gent") ||
                compactTranscript.Contains("欸gent") ||
                compactTranscript.Contains("哎gent");

            if (!matchesExplicitCodingModePhrase && hasTaskPanelCue && !hasModeCue)
            {
                return false;
            }

            if (!matchesExplicitCodingModePhrase &&
                !(hasSwitchCue && matchesCodingAlias) &&
                !(hasModeCue && matchesCodingAlias))
            {
                return false;
            }

            canonicalCommand = hasSwitchCue
                ? "切换到编程模式"
                : "编程模式";
            return true;
        }

        private static string ReplaceIgnoreCase(string source, string oldValue, string newValue)
        {
            if (string.IsNullOrEmpty(source) ||
                string.IsNullOrEmpty(oldValue) ||
                string.Equals(oldValue, newValue, StringComparison.Ordinal))
            {
                return source;
            }

            StringBuilder builder = new StringBuilder(source.Length);
            int searchIndex = 0;
            while (searchIndex < source.Length)
            {
                int matchIndex = source.IndexOf(oldValue, searchIndex, StringComparison.OrdinalIgnoreCase);
                if (matchIndex < 0)
                {
                    builder.Append(source, searchIndex, source.Length - searchIndex);
                    break;
                }

                builder.Append(source, searchIndex, matchIndex - searchIndex);
                builder.Append(newValue);
                searchIndex = matchIndex + oldValue.Length;
            }

            return builder.ToString();
        }

        private int CountWakeFollowUpAsciiLetters(string text)
        {
            string normalizedText = NormalizeWakeWordCommand(text);
            if (string.IsNullOrWhiteSpace(normalizedText))
            {
                return 0;
            }

            int asciiLetterCount = 0;
            for (int index = 0; index < normalizedText.Length; index++)
            {
                char character = normalizedText[index];
                if ((character >= 'a' && character <= 'z') || (character >= 'A' && character <= 'Z'))
                {
                    asciiLetterCount++;
                }
            }

            return asciiLetterCount;
        }

        private int CountWakeFollowUpCjkCharacters(string text)
        {
            string normalizedText = NormalizeWakeWordCommand(text);
            if (string.IsNullOrWhiteSpace(normalizedText))
            {
                return 0;
            }

            int cjkCount = 0;
            for (int index = 0; index < normalizedText.Length; index++)
            {
                char character = normalizedText[index];
                if (character >= 0x4E00 && character <= 0x9FFF)
                {
                    cjkCount++;
                }
            }

            return cjkCount;
        }

        private bool HasWakeFollowUpActionContext(string contextText = null)
        {
            return ContainsStrongWakeFollowUpIntentCue(contextText) ||
                   ContainsStrongWakeFollowUpIntentCue(wakeWordFollowUpStreamingTranscript) ||
                   ContainsStrongWakeFollowUpIntentCue(pendingWakeWordCommandPrefix);
        }

        private bool LooksLikeWakeFollowUpActionCommandOrTarget(string transcript, string contextText = null)
        {
            string normalizedTranscript = NormalizeWakeWordCommand(transcript);
            if (string.IsNullOrWhiteSpace(normalizedTranscript))
            {
                return false;
            }

            if (TryResolveDirectLocalApplicationLaunchTarget(normalizedTranscript, out _))
            {
                return true;
            }

            int asciiLetterCount = CountWakeFollowUpAsciiLetters(normalizedTranscript);
            if (asciiLetterCount <= 0)
            {
                return false;
            }

            if (ContainsStrongWakeFollowUpIntentCue(normalizedTranscript))
            {
                return true;
            }

            string normalizedContext = NormalizeWakeWordCommand(contextText);
            if (!string.IsNullOrWhiteSpace(normalizedContext) &&
                TryResolveDirectLocalApplicationLaunchTarget($"{normalizedContext} {normalizedTranscript}", out _))
            {
                return true;
            }

            if (!HasWakeFollowUpActionContext(contextText))
            {
                return false;
            }

            int cjkCount = CountWakeFollowUpCjkCharacters(normalizedTranscript);
            if (LooksLikeStreamingWakeFollowUpFillerTranscript(normalizedTranscript, asciiLetterCount, cjkCount))
            {
                return false;
            }

            string loweredTranscript = normalizedTranscript.ToLowerInvariant();
            if (loweredTranscript.Contains("thank") ||
                loweredTranscript.Contains("thanks") ||
                loweredTranscript.Contains("bye"))
            {
                return false;
            }

            return CountVisibleCharacters(normalizedTranscript) <= 24;
        }

        private bool LooksLikeGarbledWakeFollowUpTranscript(string transcript, bool isStreamingPartial = false)
        {
            string normalizedTranscript = NormalizeWakeWordCommand(transcript);
            if (string.IsNullOrWhiteSpace(normalizedTranscript))
            {
                return true;
            }

            if (IsAllowedMixedScriptWakeFollowUpControlPhrase(normalizedTranscript))
            {
                return false;
            }

            int asciiLetterCount = CountWakeFollowUpAsciiLetters(normalizedTranscript);
            int cjkCount = CountWakeFollowUpCjkCharacters(normalizedTranscript);
            if (asciiLetterCount >= 4 && cjkCount <= 6)
            {
                return true;
            }

            string lowered = normalizedTranscript.ToLowerInvariant();
            if ((lowered.Contains("thank") || lowered.Contains("bye") || lowered.Contains("yeah")) &&
                !TryExtractCanonicalWakeFollowUpShortCommand(normalizedTranscript, out _))
            {
                return true;
            }

            if (isStreamingPartial &&
                LooksLikeStreamingWakeFollowUpFillerTranscript(normalizedTranscript, asciiLetterCount, cjkCount))
            {
                return true;
            }

            return false;
        }

        private bool IsAllowedMixedScriptWakeFollowUpControlPhrase(string transcript)
        {
            string normalizedTranscript = NormalizeWakeWordCommand(transcript);
            if (string.IsNullOrWhiteSpace(normalizedTranscript))
            {
                return false;
            }

            if (TryNormalizeWakeWordSessionModeCommand(normalizedTranscript, out _))
            {
                return true;
            }

            if (LooksLikeWakeFollowUpActionCommandOrTarget(normalizedTranscript))
            {
                return true;
            }

            string compactTranscript = RemoveWakeWordCommandWhitespace(normalizedTranscript).ToLowerInvariant();
            return string.Equals(compactTranscript, "coding", StringComparison.Ordinal) ||
                   string.Equals(compactTranscript, "codingpanel", StringComparison.Ordinal) ||
                   string.Equals(compactTranscript, "编程", StringComparison.Ordinal) ||
                   string.Equals(compactTranscript, "编程面板", StringComparison.Ordinal) ||
                   string.Equals(compactTranscript, "打开编程", StringComparison.Ordinal) ||
                   string.Equals(compactTranscript, "进入编程", StringComparison.Ordinal) ||
                   string.Equals(compactTranscript, "打开编程面板", StringComparison.Ordinal) ||
                   string.Equals(compactTranscript, "进入编程面板", StringComparison.Ordinal) ||
                   string.Equals(compactTranscript, "agent", StringComparison.Ordinal) ||
                   string.Equals(compactTranscript, "agentpanel", StringComparison.Ordinal) ||
                   string.Equals(compactTranscript, "agent面板", StringComparison.Ordinal) ||
                   string.Equals(compactTranscript, "打开agent", StringComparison.Ordinal) ||
                   string.Equals(compactTranscript, "进入agent", StringComparison.Ordinal) ||
                   string.Equals(compactTranscript, "打开agent面板", StringComparison.Ordinal) ||
                   string.Equals(compactTranscript, "进入agent面板", StringComparison.Ordinal);
        }

        private bool LooksLikeStreamingWakeFollowUpFillerTranscript(
            string transcript,
            int asciiLetterCount,
            int cjkCount)
        {
            string normalizedTranscript = NormalizeWakeWordCommand(transcript);
            if (string.IsNullOrWhiteSpace(normalizedTranscript))
            {
                return true;
            }

            string strippedTranscript = normalizedTranscript;
            int fillerHitCount = 0;
            for (int tokenIndex = 0; tokenIndex < WakeFollowUpStreamingFillerTokens.Length; tokenIndex++)
            {
                string token = WakeFollowUpStreamingFillerTokens[tokenIndex];
                string replaced = ReplaceIgnoreCase(strippedTranscript, token, string.Empty);
                if (string.Equals(replaced, strippedTranscript, StringComparison.Ordinal))
                {
                    continue;
                }

                strippedTranscript = NormalizeWakeWordCommand(replaced);
                fillerHitCount++;
            }

            int originalVisibleCharacters = CountVisibleCharacters(normalizedTranscript);
            int remainingVisibleCharacters = CountVisibleCharacters(strippedTranscript);
            if (remainingVisibleCharacters == 0 && fillerHitCount >= 2)
            {
                return true;
            }

            if (originalVisibleCharacters >= 6 &&
                remainingVisibleCharacters <= 2 &&
                fillerHitCount >= 3)
            {
                return true;
            }

            if (asciiLetterCount >= 4 &&
                cjkCount >= 4 &&
                fillerHitCount >= 2 &&
                remainingVisibleCharacters <= 2)
            {
                return true;
            }

            if (fillerHitCount >= 2 &&
                !ContainsStrongWakeFollowUpIntentCue(strippedTranscript) &&
                (asciiLetterCount >= 2 || originalVisibleCharacters >= 8))
            {
                return true;
            }

            return HasRepeatedWakeFollowUpFillerRun(normalizedTranscript) &&
                   remainingVisibleCharacters <= 2;
        }

        private bool ContainsStrongWakeFollowUpIntentCue(string transcript)
        {
            string normalizedTranscript = NormalizeWakeWordCommand(transcript);
            if (string.IsNullOrWhiteSpace(normalizedTranscript))
            {
                return false;
            }

            string[] cues =
            {
                "在吗",
                "你好",
                "出来",
                "打开",
                "关闭",
                "启动",
                "运行",
                "开启",
                "播放",
                "暂停",
                "继续",
                "帮我",
                "帮忙",
                "告诉我",
                "查询",
                "搜索",
                "切换",
                "回到",
                "open",
                "launch",
                "run",
                "start",
                "search",
                "find",
                "能听到吗",
                "能听见吗",
            };

            for (int index = 0; index < cues.Length; index++)
            {
                if (normalizedTranscript.IndexOf(cues[index], StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        private bool HasRepeatedWakeFollowUpFillerRun(string transcript)
        {
            string normalizedTranscript = NormalizeWakeWordCommand(transcript);
            if (string.IsNullOrWhiteSpace(normalizedTranscript))
            {
                return false;
            }

            for (int tokenIndex = 0; tokenIndex < WakeFollowUpStreamingFillerTokens.Length; tokenIndex++)
            {
                string token = WakeFollowUpStreamingFillerTokens[tokenIndex];
                if (normalizedTranscript.IndexOf(token + token, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        private bool IsLowConfidenceWakeFollowUpStreamingTail(string tailText, string contextText = null)
        {
            string normalizedTail = NormalizeWakeWordCommand(tailText);
            if (string.IsNullOrWhiteSpace(normalizedTail))
            {
                return true;
            }

            if (IsAllowedMixedScriptWakeFollowUpControlPhrase(normalizedTail) ||
                LooksLikeWakeFollowUpActionCommandOrTarget(normalizedTail, contextText) ||
                ContainsStrongWakeFollowUpIntentCue(normalizedTail))
            {
                return false;
            }

            int asciiLetterCount = CountWakeFollowUpAsciiLetters(normalizedTail);
            int cjkCount = CountWakeFollowUpCjkCharacters(normalizedTail);

            if (LooksLikeStreamingWakeFollowUpFillerTranscript(normalizedTail, asciiLetterCount, cjkCount))
            {
                return true;
            }

            string loweredTail = normalizedTail.ToLowerInvariant();
            if (loweredTail.Contains("thank") ||
                loweredTail.Contains("thanks") ||
                normalizedTail.IndexOf("でも", StringComparison.OrdinalIgnoreCase) >= 0 ||
                normalizedTail.IndexOf("あの", StringComparison.OrdinalIgnoreCase) >= 0 ||
                normalizedTail.IndexOf("えっと", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }

            return asciiLetterCount >= 2 && cjkCount <= 4;
        }

        private bool IsWakeOnlySummonCommand(string commandText)
        {
            string normalizedCommand = NormalizeWakeWordCommand(commandText);
            if (string.IsNullOrWhiteSpace(normalizedCommand))
            {
                return true;
            }

            string[] summonParticles =
            {
                "啊",
                "呀",
                "哇",
                "喂",
                "欸",
                "诶",
                "哎",
                "嗯",
                "诶诶",
                "喂喂",
                "在",
                "在嘛",
                "在吗",
            };

            for (int index = 0; index < summonParticles.Length; index++)
            {
                if (string.Equals(normalizedCommand, summonParticles[index], StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private bool TryBuildImmediateWakeWordResponse(string commandText, out string responseText)
        {
            responseText = null;
            string normalizedCommand = BuildWakeWordDispatchCommand(commandText);
            if (string.IsNullOrWhiteSpace(normalizedCommand))
            {
                return false;
            }

            if (IsWakePresencePhrase(normalizedCommand))
            {
                responseText = "我在呀~ 我能听见，你想和我聊什么呢？";
                return true;
            }

            if (IsWakeGreetingPhrase(normalizedCommand))
            {
                responseText = "你好呀~ 我在这里，想聊什么都可以告诉我。";
                return true;
            }

            if (IsWakeComeHerePhrase(normalizedCommand))
            {
                responseText = "我来啦~ 有什么想和我说的？";
                return true;
            }

            return false;
        }

        private bool IsWakePresencePhrase(string commandText)
        {
            string normalizedCommand = NormalizeWakeWordCommand(commandText);
            if (string.IsNullOrWhiteSpace(normalizedCommand))
            {
                return false;
            }

            string[] phrases =
            {
                "在吗",
                "你在吗",
                "在不在",
                "你在不在",
                "在嘛",
                "你在嘛",
                "还在吗",
                "你还在吗",
                "在这里吗",
                "你在这里吗",
                "有空吗",
                "你有空吗",
                "醒着吗",
                "你醒着吗",
                "在干嘛",
                "你在干嘛",
                "在做什么",
                "你在做什么",
                "能听到吗",
                "你能听到吗",
                "能听见吗",
                "你能听见吗",
                "听得到吗",
                "你听得到吗",
                "听得见吗",
                "你听得见吗",
                "听到吗",
                "听见了吗",
                "收到吗",
            };

            return MatchesWakeSmallTalkOnly(normalizedCommand, phrases);
        }

        private bool IsWakeGreetingPhrase(string commandText)
        {
            string normalizedCommand = NormalizeWakeWordCommand(commandText);
            if (string.IsNullOrWhiteSpace(normalizedCommand))
            {
                return false;
            }

            string[] greetings =
            {
                "你好",
                "你好呀",
                "哈喽",
                "嗨",
                "嗨喽",
                "早上好",
                "中午好",
                "晚上好",
                "早安",
                "午安",
                "晚安",
            };

            for (int index = 0; index < greetings.Length; index++)
            {
                if (string.Equals(normalizedCommand, greetings[index], StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private bool IsWakeComeHerePhrase(string commandText)
        {
            string normalizedCommand = NormalizeWakeWordCommand(commandText);
            if (string.IsNullOrWhiteSpace(normalizedCommand))
            {
                return false;
            }

            string[] comeHerePhrases =
            {
                "出来",
                "出来一下",
                "出来一下呀",
                "出来一下嘛",
                "回我一下",
                "理理我",
            };

            return MatchesWakeSmallTalkOnly(normalizedCommand, comeHerePhrases) &&
                   CountVisibleCharacters(normalizedCommand) <= 10;
        }

        private bool MatchesWakeSmallTalkOnly(string commandText, string[] phrases)
        {
            string normalizedCommand = NormalizeWakeWordCommand(commandText);
            if (string.IsNullOrWhiteSpace(normalizedCommand) || phrases == null || phrases.Length == 0)
            {
                return false;
            }

            for (int index = 0; index < phrases.Length; index++)
            {
                string phrase = NormalizeWakeWordCommand(phrases[index]);
                if (string.IsNullOrWhiteSpace(phrase))
                {
                    continue;
                }

                if (string.Equals(normalizedCommand, phrase, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (!normalizedCommand.StartsWith(phrase, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string remainder = NormalizeWakeWordCommand(normalizedCommand.Substring(phrase.Length));
                if (IsWakeSmallTalkFiller(remainder))
                {
                    return true;
                }
            }

            return false;
        }

        private bool IsWakeSmallTalkFiller(string text)
        {
            string normalizedText = NormalizeWakeWordCommand(text);
            if (string.IsNullOrWhiteSpace(normalizedText))
            {
                return true;
            }

            if (CountVisibleCharacters(normalizedText) > 2)
            {
                return false;
            }

            string[] fillers =
            {
                "啊",
                "呀",
                "呀呀",
                "呢",
                "嘛",
                "么",
                "哦",
                "喔",
                "哇",
                "啦",
                "欸",
                "诶",
                "哎",
                "哈",
                "呀哈",
            };

            for (int index = 0; index < fillers.Length; index++)
            {
                if (string.Equals(normalizedText, fillers[index], StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private string RemoveEmbeddedWakeWordTokens(string text)
        {
            string normalizedText = NormalizeWakeWordCommand(text);
            if (string.IsNullOrWhiteSpace(normalizedText))
            {
                return normalizedText;
            }

            string[] wakeWords = EnumerateWakeWordVariants();
            if (wakeWords.Length == 0)
            {
                return normalizedText;
            }

            string result = normalizedText;
            for (int index = 0; index < wakeWords.Length; index++)
            {
                string wakeWord = NormalizeWakeWordCommand(wakeWords[index]);
                if (string.IsNullOrWhiteSpace(wakeWord))
                {
                    continue;
                }

                while (true)
                {
                    int matchIndex = result.IndexOf(wakeWord, StringComparison.OrdinalIgnoreCase);
                    if (matchIndex < 0)
                    {
                        break;
                    }

                    result = result.Remove(matchIndex, wakeWord.Length);
                }
            }

            return NormalizeWakeWordCommand(result);
        }

        private string CollapseDuplicateWakePhrase(string text)
        {
            string normalizedText = NormalizeWakeWordCommand(text);
            if (string.IsNullOrWhiteSpace(normalizedText) || normalizedText.Length < 4 || (normalizedText.Length % 2) != 0)
            {
                return normalizedText;
            }

            int halfLength = normalizedText.Length / 2;
            string firstHalf = normalizedText.Substring(0, halfLength);
            string secondHalf = normalizedText.Substring(halfLength);
            return string.Equals(firstHalf, secondHalf, StringComparison.OrdinalIgnoreCase)
                ? firstHalf
                : normalizedText;
        }

        private string[] EnumerateWakeWordVariants()
        {
            if (settings?.wakeWord == null)
            {
                return Array.Empty<string>();
            }

            return new[] { settings.wakeWord.keyword }
                .Concat(settings.wakeWord.aliases ?? Array.Empty<string>())
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        private void AddToConversation(string message)
        {
            string sanitized = AIResponseSanitizer.SanitizeForDisplay(message, message);
            if (string.IsNullOrWhiteSpace(sanitized))
            {
                return;
            }

            conversationLogBuilder.Append(sanitized);
            conversationLogBuilder.Append('\n');
            conversationEntries.Add(sanitized);
            if (conversationEntries.Count > MaxConversationEntries)
            {
                conversationEntries.RemoveAt(0);
            }
            RuntimeDiagnosticLog.AddNote(
                $"[Conversation] appended line. length={conversationLogBuilder.Length}, preview={BuildConversationPreviewForLog(sanitized)}");
            RefreshShellPanelNow();
        }

        private static string PrepareConversationRichTextPayload(string text, string fallback = "")
        {
            string sanitized = AIResponseSanitizer.SanitizeForDisplay(text, fallback);
            return AIResponseSanitizer.EscapeRichText(sanitized);
        }

        private static string BuildConversationPreviewForLog(string text)
        {
            string preview = string.IsNullOrWhiteSpace(text) ? string.Empty : text.Replace('\n', ' ').Trim();
            if (preview.Length > 96)
            {
                preview = preview.Substring(0, 96) + "...";
            }

            return preview;
        }

        private void ShowRuntimeDiagnosticsInConversation()
        {
            string diagnostics = RuntimeDiagnosticLog.GetRecentEntriesText(60, includeStackTrace: true);
            conversationLogBuilder.Length = 0;
            conversationEntries.Clear();
            AddToConversation(
                $"<color=#90EE90>[诊断日志]</color>\n" +
                $"{PrepareConversationRichTextPayload(diagnostics, diagnostics)}");
            UpdateStatus("已显示最近运行日志。");
        }

        private void ResetWakeWordFollowUpStreamingState(int sessionId = 0)
        {
            if (sessionId > 0 && sessionId != wakeWordRecordingSessionId)
            {
                return;
            }

            wakeWordFollowUpNextSegmentStartSampleFrame = 0;
            wakeWordFollowUpLastConfirmedSpeechAt = 0f;
            wakeWordFollowUpLastMeaningfulTranscriptAt = 0f;
            wakeWordFollowUpIgnoredSegmentStreak = 0;
            wakeWordFollowUpQueuedSegmentCount = 0;
            wakeWordFollowUpStreamingTranscript = null;
            wakeWordFollowUpStreamingRecognitionTask = Task.CompletedTask;
            wakeWordFollowUpPreRollTranscript = null;
            wakeWordFollowUpPreRollRecognitionTask = Task.FromResult<string>(null);
        }

        private void QueueWakeWordFollowUpRecognitionSegmentIfNeeded(
            int sessionId,
            bool forceFlush,
            bool allowSilenceFlush)
        {
            if (!ShouldUseIncrementalWakeWordFollowUpRecognition())
            {
                return;
            }

            if (backendClient == null ||
                sessionId != wakeWordRecordingSessionId ||
                !backendClient.IsRecording ||
                !backendClient.TryGetRecordingProgress(out int sampleFrames, out _))
            {
                return;
            }

            int sampleRate = backendClient.ActiveRecordingSampleRate;
            if (sampleRate <= 0)
            {
                return;
            }

            int startSampleFrame = Mathf.Clamp(wakeWordFollowUpNextSegmentStartSampleFrame, 0, sampleFrames);
            int pendingSampleFrames = sampleFrames - startSampleFrame;
            if (pendingSampleFrames <= 0)
            {
                return;
            }

            float pendingSeconds = pendingSampleFrames / (float)sampleRate;
            bool reachedMaxSegment = pendingSeconds >= WakeFollowUpStreamingMaxSegmentSeconds;
            bool reachedSilenceFlush = allowSilenceFlush && pendingSeconds >= WakeFollowUpStreamingMinSegmentSeconds;
            bool shouldFlush = forceFlush
                ? pendingSeconds >= WakeFollowUpStreamingForceFlushMinSeconds
                : reachedMaxSegment || reachedSilenceFlush;
            if (!shouldFlush)
            {
                return;
            }

            int endSampleFrame = sampleFrames;
            if (!forceFlush && reachedSilenceFlush)
            {
                int trimFrames = Mathf.RoundToInt(sampleRate * WakeFollowUpStreamingTrailingTrimSeconds);
                endSampleFrame = Mathf.Max(startSampleFrame + 1, endSampleFrame - trimFrames);
            }

            if (endSampleFrame <= startSampleFrame ||
                !backendClient.TryBuildRecordingSegmentWav(
                    startSampleFrame,
                    endSampleFrame,
                    out byte[] segmentWav,
                    out float segmentDurationSeconds))
            {
                return;
            }

            if (!forceFlush && segmentDurationSeconds < WakeFollowUpStreamingMinSegmentSeconds * 0.8f)
            {
                return;
            }

            int segmentIndex = ++wakeWordFollowUpQueuedSegmentCount;
            wakeWordFollowUpNextSegmentStartSampleFrame = endSampleFrame;
            wakeWordFollowUpStreamingRecognitionTask = RecognizeWakeWordFollowUpSegmentAsync(
                wakeWordFollowUpStreamingRecognitionTask,
                sessionId,
                segmentIndex,
                segmentWav,
                segmentDurationSeconds);

            if (Application.isEditor || Debug.isDebugBuild)
            {
                Debug.Log(
                    $"[FollowUp] Queued segment {segmentIndex} for recognition. session={sessionId}, duration={segmentDurationSeconds:F2}s, forceFlush={forceFlush}, sampleFrames={endSampleFrame - startSampleFrame}");
            }
        }

        private async Task RecognizeWakeWordFollowUpSegmentAsync(
            Task previousTask,
            int sessionId,
            int segmentIndex,
            byte[] segmentWav,
            float segmentDurationSeconds)
        {
            if (previousTask != null)
            {
                try
                {
                    await previousTask;
                }
                catch
                {
                }
            }

            if (segmentWav == null || segmentWav.Length == 0)
            {
                return;
            }

            if (!ShouldAcceptWakeWordFollowUpSpeakerAudio(
                    segmentWav,
                    segmentDurationSeconds,
                    $"segment {segmentIndex}"))
            {
                if (sessionId == wakeWordRecordingSessionId)
                {
                    wakeWordFollowUpIgnoredSegmentStreak = Mathf.Clamp(wakeWordFollowUpIgnoredSegmentStreak + 1, 0, 9999);
                }

                return;
            }

            string promptHint = BuildWakeWordFollowUpStreamingPromptHint();
            string transcript = null;
            try
            {
                transcript = await backendClient.RecognizeSpeechSilentlyWithHintAsync(
                    segmentWav,
                    promptHint,
                    WakeFollowUpSttPurpose,
                    WakeFollowUpSegmentRecognitionTimeoutSeconds);
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[FollowUp] Segment {segmentIndex} recognition failed. {exception.Message}");
                return;
            }

            if (sessionId != wakeWordRecordingSessionId)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(transcript))
            {
                wakeWordFollowUpIgnoredSegmentStreak = Mathf.Clamp(wakeWordFollowUpIgnoredSegmentStreak + 1, 0, 9999);
                if (Application.isEditor || Debug.isDebugBuild)
                {
                    Debug.Log($"[FollowUp] Segment {segmentIndex} returned empty transcript. duration={segmentDurationSeconds:F2}s");
                }

                return;
            }

            string canonicalTranscript = CanonicalizeWakeWordFollowUpTranscript(transcript, true);
            if (string.IsNullOrWhiteSpace(canonicalTranscript))
            {
                wakeWordFollowUpIgnoredSegmentStreak = Mathf.Clamp(wakeWordFollowUpIgnoredSegmentStreak + 1, 0, 9999);
                if (Application.isEditor || Debug.isDebugBuild)
                {
                    Debug.Log(
                        $"[FollowUp] Segment {segmentIndex} ignored as garbled wake follow-up. duration={segmentDurationSeconds:F2}s, raw={transcript}");
                }

                return;
            }

            wakeWordFollowUpStreamingTranscript = MergeWakeWordTranscriptSegments(
                wakeWordFollowUpStreamingTranscript,
                canonicalTranscript);
            wakeWordFollowUpLastMeaningfulTranscriptAt = Time.realtimeSinceStartup;
            wakeWordFollowUpIgnoredSegmentStreak = 0;

            if (Application.isEditor || Debug.isDebugBuild)
            {
                Debug.Log(
                    $"[FollowUp] Segment {segmentIndex} recognized in-stream. duration={segmentDurationSeconds:F2}s, transcript={wakeWordFollowUpStreamingTranscript}");
            }
        }

        private string BuildWakeWordFollowUpStreamingPromptHint()
        {
            string normalizedTranscript = NormalizeWakeWordCommand(wakeWordFollowUpStreamingTranscript);
            string tailPrompt = string.IsNullOrWhiteSpace(normalizedTranscript)
                ? null
                : normalizedTranscript.Length <= WakeFollowUpStreamingPromptTailChars
                    ? normalizedTranscript
                    : normalizedTranscript.Substring(normalizedTranscript.Length - WakeFollowUpStreamingPromptTailChars);

            const string basePrompt =
                "已唤醒后的短句识别。提取唤醒后的真实命令，保留中文，也保留英文应用名、缩写、字母和数字，例如 QQ Music、WeChat、Chrome、Edge、VS Code、Visual Studio、Steam、Trae CN。不要把这些英文名称改写成中文近音词，不要输出嗯、啊、oh、ah、yes、hey 这类口头填充词，拿不准时返回空。";

            if (string.IsNullOrWhiteSpace(tailPrompt))
            {
                return basePrompt;
            }

            return $"{basePrompt} 上文片段：{tailPrompt}";
        }

        private bool ShouldUseIncrementalWakeWordFollowUpRecognition()
        {
            return backendClient != null && !backendClient.UsesLocalSpeechRecognition;
        }

        private string BuildWakeWordFollowUpOneShotPromptHint(string commandPrefix)
        {
            string normalizedPrefix = NormalizeWakeWordCommand(commandPrefix);
            if (!string.IsNullOrWhiteSpace(normalizedPrefix))
            {
                return $"{BuildWakeWordFollowUpStreamingPromptHint()} 当前前缀：{normalizedPrefix}";
            }

            return BuildWakeWordFollowUpStreamingPromptHint();
        }

        private string BuildWakeWordFollowUpPreRollPromptHint(string commandPrefix)
        {
            string normalizedPrefix = NormalizeWakeWordCommand(commandPrefix);
            const string basePrompt =
                "这是唤醒词前后约2秒的预录音，可能包含唤醒词和唤醒后立刻说出的命令。只提取唤醒词后的真实短句命令，保留中文，也保留英文应用名、缩写、字母和数字，例如 QQ Music、WeChat、Chrome、Edge、VS Code、Visual Studio、Steam、Trae CN。不要重复唤醒词，不要把英文名称改写成中文近音词，不要输出嗯、啊、oh、ah、yes、hey 这类口头填充词，拿不准时返回空。";
            return string.IsNullOrWhiteSpace(normalizedPrefix)
                ? basePrompt
                : $"{basePrompt} 当前前缀：{normalizedPrefix}";
        }

        internal void ArmWakeWordFollowUpSpeakerAnchor(
            float[] samples,
            int sampleRate,
            float silenceThreshold,
            string transcript = null)
        {
            ClearWakeWordFollowUpSpeakerAnchor();
            if (!WakeWordSpeakerVoiceGuard.TryCreateSignature(
                    samples,
                    sampleRate,
                    silenceThreshold,
                    out WakeWordSpeakerVoiceGuard.SpeakerSignature signature))
            {
                if (Application.isEditor || Debug.isDebugBuild)
                {
                    Debug.Log(
                        $"[FollowUp] Failed to arm speaker anchor from local wake audio. transcript={NormalizeWakeWordCommand(transcript) ?? "<null>"}, sampleRate={sampleRate}, samples={(samples != null ? samples.Length : 0)}");
                }

                return;
            }

            wakeWordFollowUpSpeakerAnchor = signature;
            wakeWordFollowUpSpeakerAnchorSilenceThreshold = Mathf.Max(0.0008f, silenceThreshold);
            wakeWordFollowUpSpeakerAnchorArmedAt = Time.realtimeSinceStartup;
            wakeWordFollowUpSpeakerAnchorTranscript = NormalizeWakeWordCommand(transcript);

            if (Application.isEditor || Debug.isDebugBuild)
            {
                Debug.Log(
                    $"[FollowUp] Armed speaker anchor from local wake audio. transcript={wakeWordFollowUpSpeakerAnchorTranscript ?? "<null>"}, confidence={signature.Confidence:F2}, duration={signature.DurationSeconds:F2}s");
            }
        }

        internal void ArmWakeWordFollowUpSpeakerAnchorFromWav(
            byte[] wavData,
            float silenceThreshold,
            string transcript = null)
        {
            ClearWakeWordFollowUpSpeakerAnchor();
            if (!WakeWordSpeakerVoiceGuard.TryCreateSignatureFromWav(
                    wavData,
                    silenceThreshold,
                    out WakeWordSpeakerVoiceGuard.SpeakerSignature signature))
            {
                if (Application.isEditor || Debug.isDebugBuild)
                {
                    Debug.Log(
                        $"[FollowUp] Failed to arm speaker anchor from wake wav. transcript={NormalizeWakeWordCommand(transcript) ?? "<null>"}, wavBytes={(wavData != null ? wavData.Length : 0)}");
                }

                return;
            }

            wakeWordFollowUpSpeakerAnchor = signature;
            wakeWordFollowUpSpeakerAnchorSilenceThreshold = Mathf.Max(0.0008f, silenceThreshold);
            wakeWordFollowUpSpeakerAnchorArmedAt = Time.realtimeSinceStartup;
            wakeWordFollowUpSpeakerAnchorTranscript = NormalizeWakeWordCommand(transcript);

            if (Application.isEditor || Debug.isDebugBuild)
            {
                Debug.Log(
                    $"[FollowUp] Armed speaker anchor from wake wav. transcript={wakeWordFollowUpSpeakerAnchorTranscript ?? "<null>"}, confidence={signature.Confidence:F2}, duration={signature.DurationSeconds:F2}s");
            }
        }

        private void ClearWakeWordFollowUpSpeakerAnchor()
        {
            wakeWordFollowUpSpeakerAnchor = null;
            wakeWordFollowUpSpeakerAnchorSilenceThreshold = 0.0016f;
            wakeWordFollowUpSpeakerAnchorArmedAt = -999f;
            wakeWordFollowUpSpeakerAnchorTranscript = null;
        }

        private float ResolveWakeWordFollowUpSpeakerGuardSilenceThreshold()
        {
            if (wakeWordFollowUpSpeakerAnchorSilenceThreshold > 0f)
            {
                return Mathf.Max(0.0008f, wakeWordFollowUpSpeakerAnchorSilenceThreshold);
            }

            return Mathf.Max(
                0.0008f,
                AppSettingsLoader.ResolveWakeWordSilenceThreshold(
                    settings,
                    backendClient != null ? backendClient.CurrentMicrophoneDeviceName : null,
                    0.0016f));
        }

        private bool ShouldAcceptWakeWordFollowUpSpeakerAudio(
            byte[] wavData,
            float durationSeconds,
            string stageLabel)
        {
            if (wavData == null || wavData.Length <= 44)
            {
                return false;
            }

            if (wakeWordFollowUpSpeakerAnchor == null)
            {
                return true;
            }

            if (durationSeconds > 0f && durationSeconds < WakeFollowUpSpeakerGuardMinimumDurationSeconds)
            {
                if (Application.isEditor || Debug.isDebugBuild)
                {
                    Debug.Log(
                        $"[FollowUp] Skipped speaker guard for short {stageLabel}. duration={durationSeconds:F2}s, sinceAnchor={Time.realtimeSinceStartup - wakeWordFollowUpSpeakerAnchorArmedAt:F2}s");
                }

                return true;
            }

            if (!WakeWordSpeakerVoiceGuard.TryCreateSignatureFromWav(
                    wavData,
                    ResolveWakeWordFollowUpSpeakerGuardSilenceThreshold(),
                    out WakeWordSpeakerVoiceGuard.SpeakerSignature candidateSignature))
            {
                if (Application.isEditor || Debug.isDebugBuild)
                {
                    Debug.Log(
                        $"[FollowUp] Rejected {stageLabel} because speaker signature extraction failed. duration={durationSeconds:F2}s, sinceAnchor={Time.realtimeSinceStartup - wakeWordFollowUpSpeakerAnchorArmedAt:F2}s");
                }

                return false;
            }

            float requiredSimilarity = durationSeconds < 0.58f
                ? WakeFollowUpSpeakerShortSegmentSimilarityThreshold
                : WakeFollowUpSpeakerSimilarityThreshold;
            if (candidateSignature.Confidence < WakeFollowUpSpeakerConfidenceTightenThreshold ||
                wakeWordFollowUpSpeakerAnchor.Confidence < WakeFollowUpSpeakerConfidenceTightenThreshold)
            {
                requiredSimilarity += 0.03f;
            }

            float similarity = WakeWordSpeakerVoiceGuard.ComputeSimilarity(
                wakeWordFollowUpSpeakerAnchor,
                candidateSignature);
            bool accepted = similarity >= requiredSimilarity;

            if (Application.isEditor || Debug.isDebugBuild)
            {
                Debug.Log(
                    $"[FollowUp] Speaker guard {(accepted ? "accepted" : "rejected")} {stageLabel}. similarity={similarity:F2}, required={requiredSimilarity:F2}, duration={durationSeconds:F2}s, anchorConfidence={wakeWordFollowUpSpeakerAnchor.Confidence:F2}, candidateConfidence={candidateSignature.Confidence:F2}, anchorTranscript={wakeWordFollowUpSpeakerAnchorTranscript ?? "<null>"}");
            }

            return accepted;
        }

        private void PrimeWakeWordFollowUpPreRollRecognition(int sessionId, string commandPrefix)
        {
            wakeWordFollowUpPreRollTranscript = null;
            wakeWordFollowUpPreRollRecognitionTask = Task.FromResult<string>(null);

            if (backendClient == null ||
                wakeWordListener == null ||
                !wakeWordListener.TryBuildRecentMonitoringWav(
                    WakeFollowUpPreRollSeconds,
                    WakeFollowUpPreRollMinimumSeconds,
                    out byte[] preRollWav,
                    out float preRollDurationSeconds,
                    false) ||
                preRollWav == null ||
                preRollWav.Length <= 44)
            {
                return;
            }

            if (Application.isEditor || Debug.isDebugBuild)
            {
                Debug.Log($"[FollowUp] Captured pre-roll audio before wake follow-up recording. duration={preRollDurationSeconds:F2}s");
            }

            string promptHint = BuildWakeWordFollowUpPreRollPromptHint(commandPrefix);
            wakeWordFollowUpPreRollRecognitionTask = RecognizeWakeWordFollowUpPreRollAsync(
                sessionId,
                preRollWav,
                preRollDurationSeconds,
                promptHint);
        }

        private async Task<string> RecognizeWakeWordFollowUpPreRollAsync(
            int sessionId,
            byte[] preRollWav,
            float durationSeconds,
            string promptHint)
        {
            if (backendClient == null || preRollWav == null || preRollWav.Length <= 44)
            {
                return null;
            }

            if (!ShouldAcceptWakeWordFollowUpSpeakerAudio(preRollWav, durationSeconds, "pre-roll"))
            {
                return null;
            }

            string transcript = null;
            try
            {
                transcript = await backendClient.RecognizeSpeechSilentlyWithHintAsync(
                    preRollWav,
                    promptHint,
                    WakeFollowUpSttPurpose,
                    WakeFollowUpPreRollRecognitionTimeoutSeconds);
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[FollowUp] Pre-roll recognition failed. {exception.Message}");
                return null;
            }

            if (sessionId != wakeWordRecordingSessionId)
            {
                return CanonicalizeWakeWordFollowUpTranscript(transcript);
            }

            string canonicalTranscript = CanonicalizeWakeWordFollowUpTranscript(transcript);
            if (string.IsNullOrWhiteSpace(canonicalTranscript))
            {
                if (!string.IsNullOrWhiteSpace(transcript) && (Application.isEditor || Debug.isDebugBuild))
                {
                        Debug.Log($"[FollowUp] Pre-roll transcript ignored as noise. duration={durationSeconds:F2}s, raw={transcript}");
                }

                return null;
            }

            wakeWordFollowUpPreRollTranscript = canonicalTranscript;
            wakeWordFollowUpStreamingTranscript = MergeWakeWordFollowUpPreRollTranscript(
                canonicalTranscript,
                wakeWordFollowUpStreamingTranscript);
            wakeWordFollowUpLastMeaningfulTranscriptAt = Time.realtimeSinceStartup;
            wakeWordFollowUpIgnoredSegmentStreak = 0;

            if (Application.isEditor || Debug.isDebugBuild)
            {
                Debug.Log($"[FollowUp] Pre-roll transcript recognized. duration={durationSeconds:F2}s, transcript={wakeWordFollowUpPreRollTranscript}");
            }

            return canonicalTranscript;
        }

        private async Task<string> ResolveWakeWordFollowUpPreRollTranscriptAsync(int sessionId, Task<string> preRollTask = null)
        {
            Task<string> effectiveTask = preRollTask ?? wakeWordFollowUpPreRollRecognitionTask;
            if (effectiveTask == null)
            {
                return null;
            }

            try
            {
                string transcript = await effectiveTask;
                if (sessionId == wakeWordRecordingSessionId &&
                    string.IsNullOrWhiteSpace(transcript) &&
                    !string.IsNullOrWhiteSpace(wakeWordFollowUpPreRollTranscript))
                {
                    return wakeWordFollowUpPreRollTranscript;
                }

                return transcript;
            }
            catch
            {
                return sessionId == wakeWordRecordingSessionId
                    ? wakeWordFollowUpPreRollTranscript
                    : null;
            }
        }

        private string MergeWakeWordFollowUpPreRollTranscript(string preRollTranscript, string followUpTranscript)
        {
            string normalizedPreRoll = NormalizeWakeWordCommand(preRollTranscript);
            string normalizedFollowUp = NormalizeWakeWordCommand(followUpTranscript);
            if (string.IsNullOrWhiteSpace(normalizedPreRoll))
            {
                return normalizedFollowUp;
            }

            if (string.IsNullOrWhiteSpace(normalizedFollowUp))
            {
                return normalizedPreRoll;
            }

            if (normalizedFollowUp.Contains(normalizedPreRoll, StringComparison.OrdinalIgnoreCase))
            {
                return normalizedFollowUp;
            }

            if (normalizedPreRoll.Contains(normalizedFollowUp, StringComparison.OrdinalIgnoreCase))
            {
                return normalizedPreRoll;
            }

            return MergeWakeWordTranscriptSegments(normalizedPreRoll, normalizedFollowUp);
        }

        private string MergeWakeWordTranscriptSegments(string accumulatedTranscript, string nextSegmentTranscript)
        {
            string accumulated = NormalizeWakeWordCommand(accumulatedTranscript);
            string nextSegment = NormalizeWakeWordCommand(nextSegmentTranscript);
            if (string.IsNullOrWhiteSpace(accumulated))
            {
                return nextSegment;
            }

            if (string.IsNullOrWhiteSpace(nextSegment))
            {
                return accumulated;
            }

            if (accumulated.EndsWith(nextSegment, StringComparison.OrdinalIgnoreCase))
            {
                return accumulated;
            }

            if (nextSegment.StartsWith(accumulated, StringComparison.OrdinalIgnoreCase))
            {
                string appendedTail = nextSegment.Substring(accumulated.Length);
                if (IsLowConfidenceWakeFollowUpStreamingTail(appendedTail, accumulated))
                {
                    return accumulated;
                }

                return nextSegment;
            }

            int maxOverlap = Mathf.Min(accumulated.Length, nextSegment.Length);
            for (int overlap = maxOverlap; overlap > 0; overlap--)
            {
                if (accumulated.EndsWith(nextSegment.Substring(0, overlap), StringComparison.OrdinalIgnoreCase))
                {
                    string appendedTail = nextSegment.Substring(overlap);
                    if (IsLowConfidenceWakeFollowUpStreamingTail(appendedTail, accumulated))
                    {
                        return accumulated;
                    }

                    return accumulated + appendedTail;
                }
            }

            return $"{accumulated}{nextSegment}";
        }

        private async Task StartWakeWordFollowUpRecordingAsync(float captureSeconds, string commandPrefix)
        {
            if (backendClient == null ||
                (isProcessing && !voiceInputInterruptionPending && !CanAcceptVoiceInputWhileBusy))
            {
                ClearWakeWordFollowUpSpeakerAnchor();
                return;
            }

            wakeWordRecordingSessionId++;
            int sessionId = wakeWordRecordingSessionId;
            pendingWakeWordCommandPrefix = NormalizeWakeWordCommand(commandPrefix);
            ResetWakeWordFollowUpStreamingState();
            PrimeWakeWordFollowUpPreRollRecognition(sessionId, pendingWakeWordCommandPrefix);
            retryableSpeechErrorPending = false;
            suppressWakeFollowUpRetryableError = false;
            isWakeWordFollowUpRecordingActive = false;
            isProcessing = true;
            float silenceTimeoutSeconds = ResolveWakeWordSilenceTimeoutSeconds(captureSeconds);
            UpdateStatus(BuildWakeWordFollowUpListeningStatus(silenceTimeoutSeconds, false));

            if (wakeWordListener != null)
            {
                float suspendSeconds = Mathf.Max(
                    WakeFollowUpHardMaxRecordingSeconds + silenceTimeoutSeconds + 0.5f,
                    backendClient.MicrophoneStartTimeoutSeconds + 0.2f);
                wakeWordListener.SuspendListening(suspendSeconds);
                await Task.Delay(30);
            }

            bool started = await backendClient.StartRecordingAsync(WakeFollowUpHardMaxRecordingSeconds + WakeFollowUpSilenceTimeoutSeconds);
            if (!started)
            {
                voiceInputInterruptionPending = false;
                pendingWakeWordCommandPrefix = null;
                pendingWakeWordDisplayPrefix = null;
                ClearWakeWordFollowUpSpeakerAnchor();
                ResetWakeWordFollowUpStreamingState(sessionId);
                ResumeWakeWordListeningAfterCaptureStop();
                behaviorController?.ReturnToIdle();
                suppressWakeFollowUpRetryableError = false;
                isWakeWordFollowUpRecordingActive = false;
                UpdateStatus("唤醒后录音启动失败");
                isProcessing = false;
                return;
            }

            isWakeWordFollowUpRecordingActive = true;
            behaviorController?.EnterListening();
            UpdateStatus(BuildWakeWordFollowUpListeningStatus(silenceTimeoutSeconds, false));

            _ = MonitorWakeWordFollowUpRecordingAsync(sessionId, silenceTimeoutSeconds);
        }

        private async Task MonitorWakeWordFollowUpRecordingAsync(int sessionId, float silenceTimeoutSeconds)
        {
            float silenceDeadline = Time.realtimeSinceStartup + silenceTimeoutSeconds;
            float hardStopDeadline = Time.realtimeSinceStartup + WakeFollowUpHardMaxRecordingSeconds;
            bool hasDetectedSpeech = false;
            bool speechStatusShown = false;
            int consecutiveSpeechWindows = 0;
            float noiseFloorRms = 0f;
            float noiseFloorPeak = 0f;
            bool noiseFloorInitialized = false;

            while (true)
            {
                await Task.Delay(80);

                if (this == null || backendClient == null)
                {
                    return;
                }

                if (sessionId != wakeWordRecordingSessionId || !backendClient.IsRecording || !isWakeWordFollowUpRecordingActive)
                {
                    return;
                }

                float now = Time.realtimeSinceStartup;
                if (backendClient.TryGetRecentRecordingLevels(
                        WakeFollowUpSpeechCheckWindowSeconds,
                        out float rms,
                        out float peak,
                        out float capturedSeconds))
                {
                    bool looksLikeFlatAmbient = backendClient.TryGetRecentRecordingSamples(
                        WakeFollowUpSpeechCheckWindowSeconds,
                        out float[] recentSamples,
                        out _) &&
                        LooksLikeFlatAmbientFollowUpAudio(recentSamples, backendClient.ActiveRecordingSampleRate);

                    UpdateWakeWordFollowUpNoiseFloor(
                        ref noiseFloorRms,
                        ref noiseFloorPeak,
                        ref noiseFloorInitialized,
                        rms,
                        peak,
                        capturedSeconds,
                        hasDetectedSpeech);

                    if (IsWakeWordFollowUpSpeechDetected(
                            rms,
                            peak,
                            hasDetectedSpeech,
                            noiseFloorRms,
                            noiseFloorPeak,
                            noiseFloorInitialized) &&
                        !looksLikeFlatAmbient)
                    {
                        consecutiveSpeechWindows++;
                        int requiredSpeechWindows = hasDetectedSpeech
                            ? WakeFollowUpSpeechKeepAliveWindows
                            : WakeFollowUpSpeechConfirmWindows;
                        bool speechConfirmed = consecutiveSpeechWindows >= requiredSpeechWindows;
                        if (speechConfirmed)
                        {
                            bool allowKeepAlive = !hasDetectedSpeech ||
                                                  ShouldKeepWakeWordFollowUpAlive(
                                                      now,
                                                      rms,
                                                      peak,
                                                      noiseFloorRms,
                                                      noiseFloorPeak,
                                                      noiseFloorInitialized);
                            if (!allowKeepAlive)
                            {
                                consecutiveSpeechWindows = 0;
                                continue;
                            }

                            hasDetectedSpeech = true;
                            wakeWordFollowUpLastConfirmedSpeechAt = now;
                            silenceDeadline = now + silenceTimeoutSeconds;
                            if (!speechStatusShown)
                            {
                                speechStatusShown = true;
                                UpdateStatus(BuildWakeWordFollowUpListeningStatus(silenceTimeoutSeconds, true));
                            }
                        }
                    }
                    else
                    {
                        consecutiveSpeechWindows = 0;
                    }
                }
                else
                {
                    consecutiveSpeechWindows = 0;
                }

                if (hasDetectedSpeech)
                {
                    bool allowSilenceFlush = now - wakeWordFollowUpLastConfirmedSpeechAt >= WakeFollowUpStreamingSilenceFlushSeconds;
                    QueueWakeWordFollowUpRecognitionSegmentIfNeeded(sessionId, false, allowSilenceFlush);
                }

                if (now >= hardStopDeadline || now >= silenceDeadline)
                {
                    await StopWakeWordFollowUpRecordingAsync(sessionId, hasDetectedSpeech);
                    return;
                }
            }
        }

        private async Task StopWakeWordFollowUpRecordingAsync(int sessionId, bool recognizeFollowUp)
        {
            if (backendClient == null)
            {
                pendingWakeWordCommandPrefix = null;
                pendingWakeWordDisplayPrefix = null;
                ResetWakeWordFollowUpStreamingState(sessionId);
                ClearWakeWordFollowUpSpeakerAnchor();
                suppressWakeFollowUpRetryableError = false;
                isWakeWordFollowUpRecordingActive = false;
                isProcessing = false;
                return;
            }

            retryableSpeechErrorPending = false;
            string prefix = pendingWakeWordCommandPrefix;
            string displayPrefix = pendingWakeWordDisplayPrefix;
            pendingWakeWordCommandPrefix = null;
            pendingWakeWordDisplayPrefix = null;
            isWakeWordFollowUpRecordingActive = false;

            behaviorController?.EnterThinking();
            bool useIncrementalRecognition = recognizeFollowUp &&
                                             ShouldUseIncrementalWakeWordFollowUpRecognition() &&
                                             wakeWordFollowUpQueuedSegmentCount > 0;
            UpdateStatus(useIncrementalRecognition ? "正在分段识别..." : "正在识别...");

            string followUpTranscript = null;
            Task<string> preRollRecognitionTask = wakeWordFollowUpPreRollRecognitionTask;
            suppressWakeFollowUpRetryableError = true;
            try
            {
                if (!recognizeFollowUp)
                {
                    backendClient.ResetAudioCaptureState();
                }
                else if (useIncrementalRecognition)
                {
                    QueueWakeWordFollowUpRecognitionSegmentIfNeeded(sessionId, true, true);
                    backendClient.ResetAudioCaptureState();
                    Task completionTask = wakeWordFollowUpStreamingRecognitionTask;
                    Task finishedTask = await Task.WhenAny(
                        completionTask,
                        Task.Delay(Mathf.CeilToInt(WakeFollowUpStreamingCompletionTimeoutSeconds * 1000f)));
                    if (finishedTask == completionTask)
                    {
                        await completionTask;
                    }
                    else
                    {
                        Debug.LogWarning("[FollowUp] Streaming recognition timed out. Continuing with partial transcript.");
                    }
                    followUpTranscript = CanonicalizeWakeWordFollowUpTranscript(wakeWordFollowUpStreamingTranscript);
                }
                else
                {
                    byte[] followUpWav = await backendClient.StopRecordingAndBuildWavSilentlyAsync();
                    if (followUpWav != null &&
                        ShouldAcceptWakeWordFollowUpSpeakerAudio(
                            followUpWav,
                            backendClient.LastCapturedRecordingDurationSeconds,
                            "one-shot follow-up"))
                    {
                        string promptHint = BuildWakeWordFollowUpOneShotPromptHint(prefix);
                        followUpTranscript = CanonicalizeWakeWordFollowUpTranscript(
                            await backendClient.RecognizeSpeechSilentlyWithHintAsync(
                                followUpWav,
                                promptHint,
                                WakeFollowUpSttPurpose,
                                WakeFollowUpOneShotRecognitionTimeoutSeconds));
                    }
                }

                string preRollTranscript = await ResolveWakeWordFollowUpPreRollTranscriptAsync(sessionId, preRollRecognitionTask);
                followUpTranscript = CanonicalizeWakeWordFollowUpTranscript(
                    MergeWakeWordFollowUpPreRollTranscript(preRollTranscript, followUpTranscript));
            }
            finally
            {
                ResumeWakeWordListeningAfterCaptureStop();
                suppressWakeFollowUpRetryableError = false;
                ResetWakeWordFollowUpStreamingState(sessionId);
                ClearWakeWordFollowUpSpeakerAnchor();
            }

            if (string.IsNullOrWhiteSpace(followUpTranscript))
            {
                if (!string.IsNullOrWhiteSpace(prefix))
                {
                    await ProcessWakeWordCommandAsync(
                        prefix,
                        BuildWakeWordDisplayText(displayPrefix, prefix, null, prefix));
                }
                else
                {
                    ReturnToStartRecordingState(BuildIdleStatus());
                }

                return;
            }

            string combinedCommand = CombineWakeWordCommand(prefix, followUpTranscript);
            await ProcessWakeWordCommandAsync(
                combinedCommand,
                BuildWakeWordDisplayText(displayPrefix, prefix, followUpTranscript, combinedCommand));
        }

        private async Task ProcessWakeWordCommandAsync(string combinedCommand, string displayText = null)
        {
            voiceInputInterruptionPending = false;

            if (string.IsNullOrWhiteSpace(combinedCommand))
            {
                FinalizeConversationPipelineIfIdle();
                return;
            }

            if (ShouldIgnoreWakeWordCommandAsNoise(combinedCommand))
            {
                FinalizeConversationPipelineIfIdle();
                return;
            }

            if (await TryHandleRecognizedVoiceIntentAsync(combinedCommand))
            {
                return;
            }

            EnqueueConversationTurn(combinedCommand, ConversationInputSourceVoice, displayText);
            await Task.CompletedTask;
        }

        private async Task<bool> TryHandleRecognizedVoiceIntentAsync(string text)
        {
            string normalizedText = NormalizeWakeWordCommand(text);
            if (string.IsNullOrWhiteSpace(normalizedText))
            {
                return false;
            }

            if (TryHandleLocalDiagnosticsIntent(normalizedText))
            {
                FinalizeConversationPipelineIfIdle();
                return true;
            }

            if (ShouldBypassControlIntentRouting(normalizedText))
            {
                return false;
            }

            return await TryHandleControlIntentAsync(normalizedText);
        }

        private void EnqueueConversationTurn(
            string commandText,
            string inputSource = ConversationInputSourceTyped,
            string displayText = null)
        {
            string normalizedCommand = NormalizeWakeWordCommand(commandText);
            if (string.IsNullOrWhiteSpace(normalizedCommand))
            {
                FinalizeConversationPipelineIfIdle();
                return;
            }

            ConversationTurnRequest turn = new ConversationTurnRequest(
                nextConversationTurnDisplayId++,
                normalizedCommand,
                ResolveActiveConversationThreadId(),
                conversationPipelineGeneration,
                inputSource,
                NormalizeWakeWordCommand(displayText));

            if (wakeWordListener != null && ShouldSuspendWakeWordListeningForInputSource(turn.Source))
            {
                // Typed turns do not need live wake-word barge-in, and pausing
                // monitoring avoids microphone/output-device churn during TTS playback.
                wakeWordListener.SuspendListening(30f);
            }

            bool hadPendingWork = HasPendingConversationWork();
            pendingConversationTurns.Enqueue(turn);
            AppendUserConversationLine(turn, string.IsNullOrWhiteSpace(turn.DisplayText) ? normalizedCommand : turn.DisplayText);
            isProcessing = true;
            UpdateStatus(hadPendingWork ? BuildQueuedConversationAcceptedStatus() : BuildConversationProcessingStatus());
            _ = ProcessPendingConversationTurnsAsync();
        }

        private static bool ShouldSuspendWakeWordListeningForInputSource(string inputSource)
        {
            return string.Equals(inputSource, ConversationInputSourceTyped, StringComparison.OrdinalIgnoreCase);
        }

        private static int ResolveMaxConcurrentConversationTurns(string sessionMode)
        {
            return string.Equals(SessionModes.Normalize(sessionMode), SessionModes.Coding, StringComparison.OrdinalIgnoreCase)
                ? MaxConcurrentConversationTurns
                : 1;
        }

        private static float GetWakeWordListeningSuspendSecondsForPresentation(float durationSeconds)
        {
            float clampedDuration = Mathf.Max(0f, durationSeconds);
            return Mathf.Clamp(clampedDuration + 0.8f, 1.8f, 30f);
        }

        private async Task ProcessPendingConversationTurnsAsync()
        {
            if (isConversationTurnProcessorRunning || backendClient == null)
            {
                return;
            }

            isConversationTurnProcessorRunning = true;
            isProcessing = true;

            try
            {
                while (pendingConversationTurns.Count > 0)
                {
                    int maxConcurrentTurns = ResolveMaxConcurrentConversationTurns(CurrentSessionMode);
                    if (activeConversationTurnCount >= maxConcurrentTurns)
                    {
                        break;
                    }

                    ConversationTurnRequest turn = pendingConversationTurns.Dequeue();
                    if (turn == null || string.IsNullOrWhiteSpace(turn.Command))
                    {
                        continue;
                    }

                    activeConversationTurnCount++;
                    _ = RunConversationTurnAsync(turn);
                }
            }
            finally
            {
                isConversationTurnProcessorRunning = false;
                FinalizeConversationPipelineIfIdle();
            }

            await Task.CompletedTask;
        }

        private void BeginAssistantTurnOutputWait()
        {
            CompleteAssistantTurnOutputWait();
            activeAssistantTurnCompletion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private async Task RunConversationTurnAsync(ConversationTurnRequest turn)
        {
            if (turn == null || backendClient == null)
            {
                return;
            }

            isProcessing = true;
            RefreshStatusForCurrentActivity();
            string spokenPrefix = BuildConversationTurnSpeechPrefix(turn);

            try
            {
                AssistantReply reply;
                if (TryBuildImmediateWakeWordResponse(turn.Command, out string immediateResponse))
                {
                    reply = backendClient != null
                        ? await backendClient.BuildAssistantReplyFromTextAsync(
                            immediateResponse,
                            turn.ThreadId,
                            spokenPrefix: spokenPrefix)
                        : AssistantReply.CreateTextOnly(immediateResponse, threadId: turn.ThreadId);
                }
                else
                {
                    if (!await EnsurePreferredModeForConversationTurnAsync(turn))
                    {
                        CompleteConversationTurn(turn, null, "自动切换到编程模式失败，这次请求没有执行成功。");
                        return;
                    }

                    (bool handledDirectly, AssistantReply directReply) = await TryExecuteDirectLocalApplicationLaunchTurnAsync(turn);
                    if (handledDirectly)
                    {
                        reply = directReply;
                    }
                    else
                    {
                        Task<AssistantReply> chatReplyTask = backendClient.SendChatReplyAsync(
                            turn.Command,
                            turn.ThreadId,
                            false,
                            false,
                            spokenPrefix);
                        Task completedTask = await Task.WhenAny(
                            chatReplyTask,
                            Task.Delay(ConversationTurnExecutionTimeoutMilliseconds));
                        if (completedTask != chatReplyTask)
                        {
                            ObserveLateConversationTurnTask(chatReplyTask, turn);
                            Debug.LogWarning(
                                $"[Conversation] Turn {turn.DisplayId:00} timed out after {ConversationTurnExecutionTimeoutMilliseconds} ms.");
                            CompleteConversationTurn(turn, null, "这条处理超时了，请重试或切换更快模型。");
                            return;
                        }

                        reply = await chatReplyTask;
                    }
                }

                if (reply == null)
                {
                    CompleteConversationTurn(turn, null, "处理失败，请稍后重试。");
                    return;
                }

                if (turn.Generation != conversationPipelineGeneration)
                {
                    Debug.Log($"[Conversation] Ignored stale turn {turn.DisplayId:00} for previous session pipeline.");
                    return;
                }

                CompleteConversationTurn(turn, reply, null);
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[Conversation] Turn {turn.DisplayId:00} failed. {exception.Message}");
                CompleteConversationTurn(turn, null, "处理失败，请稍后重试。");
            }
            finally
            {
                activeConversationTurnCount = Mathf.Max(0, activeConversationTurnCount - 1);
                if (pendingConversationTurns.Count > 0)
                {
                    _ = ProcessPendingConversationTurnsAsync();
                }

                FinalizeConversationPipelineIfIdle();
            }
        }

        private async Task<(bool handled, AssistantReply reply)> TryExecuteDirectLocalApplicationLaunchTurnAsync(ConversationTurnRequest turn)
        {
            if (turn == null || backendClient == null)
            {
                return (false, null);
            }

            if (!TryResolveDirectLocalApplicationLaunchTarget(turn.Command, out string appName))
            {
                return (false, null);
            }

            Debug.Log(
                $"[Conversation] Matched direct local app launch. turn={turn.DisplayId:00}, app={appName}, raw={turn.Command}");
            UpdateStatus($"正在直接打开{appName}...");

            (bool success, string normalizedTarget, string output) = await backendClient.OpenApplicationLocallyDirectAsync(appName);
            string displayTarget = string.IsNullOrWhiteSpace(normalizedTarget) ? appName : normalizedTarget;
            Debug.Log(
                $"[Conversation] Direct local app launch finished. turn={turn.DisplayId:00}, target={displayTarget}, success={success}, output={output}");
            string replyText = BuildDirectLocalApplicationLaunchReply(displayTarget, success, output);
            AssistantReply reply = await backendClient.BuildAssistantReplyFromTextAsync(
                replyText,
                turn.ThreadId,
                spokenPrefix: BuildConversationTurnSpeechPrefix(turn));
            return (true, reply ?? AssistantReply.CreateTextOnly(replyText, threadId: turn.ThreadId));
        }

        private bool TryResolveDirectLocalApplicationLaunchTarget(string commandText, out string appName)
        {
            appName = null;

            string normalizedText = NormalizeWakeWordCommand(commandText);
            if (string.IsNullOrWhiteSpace(normalizedText) ||
                DesktopActionUrlPattern.IsMatch(normalizedText) ||
                DesktopActionWindowsPathPattern.IsMatch(normalizedText))
            {
                return false;
            }

            string candidate = TrimConversationIntentPhrase(
                normalizedText,
                "我想要",
                "我要",
                "我想",
                "想要",
                "想",
                "要",
                "请你帮我把",
                "请帮我把",
                "麻烦你帮我把",
                "麻烦帮我把",
                "你帮我把",
                "帮我把",
                "请你帮我",
                "请帮我",
                "麻烦你帮我",
                "麻烦帮我",
                "你帮我",
                "帮我",
                "给我把",
                "给我",
                "请你",
                "麻烦你",
                "麻烦",
                "把");
            if (string.IsNullOrWhiteSpace(candidate))
            {
                return false;
            }

            string[] openVerbs = { "打开", "启动", "运行", "开启", "open", "launch", "run" };
            bool matchedVerb = false;
            for (int index = 0; index < openVerbs.Length; index++)
            {
                string verb = openVerbs[index];
                if (!candidate.StartsWith(verb, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                candidate = NormalizeWakeWordCommand(candidate.Substring(verb.Length));
                matchedVerb = true;
                break;
            }

            if (!matchedVerb)
            {
                return false;
            }

            candidate = TrimConversationIntentPhrase(candidate, "一下子", "一下", "一下儿", "一哈", "下", "这个", "那个");
            candidate = TrimDirectActionNoise(candidate);
            if (string.IsNullOrWhiteSpace(candidate) || CountVisibleCharacters(candidate) > 18)
            {
                return false;
            }

            string normalizedTarget = BackendClient.NormalizeApplicationNameForLocalLaunch(candidate);
            string compactTarget = CompactConversationActionToken(normalizedTarget);
            if (string.IsNullOrWhiteSpace(compactTarget))
            {
                return false;
            }

            if (string.Equals(normalizedTarget, "QQ音乐", StringComparison.OrdinalIgnoreCase) ||
                compactTarget.IndexOf("qq音乐", StringComparison.OrdinalIgnoreCase) >= 0 ||
                compactTarget.IndexOf("qqmusic", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                appName = "QQ音乐";
                return true;
            }

            if (string.Equals(normalizedTarget, "QQ", StringComparison.OrdinalIgnoreCase))
            {
                appName = "QQ";
                return true;
            }

            if (string.Equals(normalizedTarget, "微信", StringComparison.OrdinalIgnoreCase) ||
                compactTarget.IndexOf("wechat", StringComparison.OrdinalIgnoreCase) >= 0 ||
                compactTarget.IndexOf("weixin", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                appName = "微信";
                return true;
            }

            if (string.Equals(normalizedTarget, "网易云音乐", StringComparison.OrdinalIgnoreCase) ||
                compactTarget.IndexOf("cloudmusic", StringComparison.OrdinalIgnoreCase) >= 0 ||
                compactTarget.IndexOf("网易云", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                appName = "网易云音乐";
                return true;
            }

            if (compactTarget == "chrome" ||
                compactTarget.IndexOf("googlechrome", StringComparison.OrdinalIgnoreCase) >= 0 ||
                compactTarget.IndexOf("谷歌", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                appName = "Chrome";
                return true;
            }

            if (compactTarget == "edge" ||
                compactTarget == "msedge" ||
                compactTarget.IndexOf("microsoftedge", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                appName = "Edge";
                return true;
            }

            if (compactTarget == "vscode" ||
                compactTarget == "visualstudiocode" ||
                compactTarget == "code")
            {
                appName = "VSCode";
                return true;
            }

            if (compactTarget == "visualstudio" || compactTarget == "devenv")
            {
                appName = "Visual Studio";
                return true;
            }

            if (compactTarget == "steam")
            {
                appName = "Steam";
                return true;
            }

            if (string.Equals(normalizedTarget, "Trae CN", StringComparison.OrdinalIgnoreCase) ||
                compactTarget == "traecn" ||
                compactTarget.IndexOf("traecn", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                appName = "Trae CN";
                return true;
            }

            if (LooksLikeLocalAppOpenCandidate(normalizedTarget, compactTarget))
            {
                appName = normalizedTarget;
                return true;
            }

            return false;
        }

        private bool LooksLikeLocalAppOpenCandidate(string normalizedTarget, string compactTarget)
        {
            if (string.IsNullOrWhiteSpace(normalizedTarget) || string.IsNullOrWhiteSpace(compactTarget))
            {
                return false;
            }

            if (CountVisibleCharacters(normalizedTarget) <= 1 || CountVisibleCharacters(normalizedTarget) > 24)
            {
                return false;
            }

            string[] blockedUiTargets =
            {
                "编程模式",
                "聊天模式",
                "陪伴模式",
                "编程",
                "聊天",
                "陪伴",
                "设置",
                "历史",
                "任务",
                "面板",
                "控制台",
                "日志",
                "最近日志",
            };

            for (int index = 0; index < blockedUiTargets.Length; index++)
            {
                string blocked = blockedUiTargets[index];
                if (normalizedTarget.IndexOf(blocked, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return false;
                }
            }

            return true;
        }

        private string TrimConversationIntentPhrase(string text, params string[] phrases)
        {
            string normalizedText = NormalizeWakeWordCommand(text);
            if (string.IsNullOrWhiteSpace(normalizedText) || phrases == null || phrases.Length == 0)
            {
                return normalizedText;
            }

            bool trimmed;
            do
            {
                trimmed = false;
                for (int index = 0; index < phrases.Length; index++)
                {
                    string phrase = NormalizeWakeWordCommand(phrases[index]);
                    if (string.IsNullOrWhiteSpace(phrase) ||
                        !normalizedText.StartsWith(phrase, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    normalizedText = NormalizeWakeWordCommand(normalizedText.Substring(phrase.Length));
                    trimmed = true;
                    break;
                }
            }
            while (trimmed && !string.IsNullOrWhiteSpace(normalizedText));

            return normalizedText;
        }

        private string TrimDirectActionNoise(string text)
        {
            string normalizedText = NormalizeWakeWordCommand(text);
            if (string.IsNullOrWhiteSpace(normalizedText))
            {
                return normalizedText;
            }

            string[] trailingPhrases =
            {
                "一下子",
                "一下儿",
                "一下",
                "一哈",
                "吧",
                "呀",
                "啊",
                "呢",
                "吗",
                "嘛",
                "可以吗",
                "行吗",
                "谢谢你",
                "谢谢",
                "先",
                "现在",
            };

            bool trimmed;
            do
            {
                trimmed = false;
                for (int index = 0; index < trailingPhrases.Length; index++)
                {
                    string phrase = trailingPhrases[index];
                    if (!normalizedText.EndsWith(phrase, StringComparison.OrdinalIgnoreCase) ||
                        normalizedText.Length <= phrase.Length)
                    {
                        continue;
                    }

                    normalizedText = NormalizeWakeWordCommand(normalizedText.Substring(0, normalizedText.Length - phrase.Length));
                    trimmed = true;
                    break;
                }
            }
            while (trimmed && !string.IsNullOrWhiteSpace(normalizedText));

            return normalizedText;
        }

        private static string CompactConversationActionToken(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            StringBuilder builder = new StringBuilder(value.Length);
            string lowered = value.Trim().ToLowerInvariant();
            for (int index = 0; index < lowered.Length; index++)
            {
                char character = lowered[index];
                if (char.IsWhiteSpace(character) || char.IsPunctuation(character) || char.IsSymbol(character))
                {
                    continue;
                }

                builder.Append(character);
            }

            return builder.ToString();
        }

        private static string BuildDirectLocalApplicationLaunchReply(string appName, bool success, string output)
        {
            if (success)
            {
                return $"已经帮你打开{appName}。";
            }

            string reason = string.IsNullOrWhiteSpace(output) ? "本地没有找到可用启动入口。" : output.Trim();
            if (reason.Length > 96)
            {
                reason = reason.Substring(0, 96).TrimEnd();
            }

            return $"我尝试打开{appName}了，但这次没有成功。{reason}";
        }

        private async Task<bool> EnsurePreferredModeForConversationTurnAsync(ConversationTurnRequest turn)
        {
            if (turn == null || backendClient == null)
            {
                return false;
            }

            if (ShouldAutoSwitchToCodingForProgramCreation(turn.Command))
            {
                return await AutoSwitchConversationTurnToCodingAsync(
                    "检测到程序创建请求，正在自动切换到编程模式...",
                    "已自动切换到编程模式，准备开始制作程序。",
                    "已自动切换到编程模式，正在准备程序生成...");
            }

            if (!ShouldAutoSwitchToCodingForDesktopAction(turn.Command))
            {
                return true;
            }

            return await AutoSwitchConversationTurnToCodingAsync(
                "检测到桌面动作，正在自动切换到编程模式...",
                "已自动切换到编程模式，准备执行桌面动作。",
                "已自动切换到编程模式，正在执行桌面动作...");
        }

        private async Task<bool> AutoSwitchConversationTurnToCodingAsync(
            string switchingStatus,
            string conversationMessage,
            string successStatus)
        {
            if (backendClient == null)
            {
                return false;
            }

            UpdateStatus(switchingStatus);
            PanelBootstrapResult result = await backendClient.SendPanelCommandAsync(
                "set_mode",
                mode: SessionModes.Coding,
                reportErrors: false);
            if (result == null || !result.success)
            {
                UpdateStatus(string.IsNullOrWhiteSpace(result?.error) ? "自动切换到编程模式失败。" : result.error);
                RefreshShellPanelNow();
                return false;
            }

            ApplyPanelBootstrapToScene(result, false, false);
            AddToConversation(
                $"<color=#888>{DateTime.Now:HH:mm:ss}</color> <color=#90EE90>[系统]</color> {conversationMessage}");
            UpdateStatus(successStatus);
            RefreshShellPanelNow();
            return true;
        }

        private bool ShouldAutoSwitchToCodingForProgramCreation(string commandText)
        {
            if (string.Equals(CurrentSessionMode, SessionModes.Coding, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string normalizedText = NormalizeWakeWordCommand(commandText);
            if (string.IsNullOrWhiteSpace(normalizedText))
            {
                return false;
            }

            if (TryNormalizeWakeWordSessionModeCommand(normalizedText, out _))
            {
                return false;
            }

            string loweredText = normalizedText.ToLowerInvariant();
            bool hasCreationCue = ContainsAnyConversationCue(
                loweredText,
                "制作",
                "开发",
                "实现",
                "搭建",
                "做个",
                "做一个",
                "创建",
                "新建",
                "生成",
                "编写",
                "写个",
                "写一个",
                "写一份",
                "保存",
                "写入",
                "build",
                "create",
                "generate",
                "make",
                "implement",
                "develop",
                "scaffold",
                "bootstrap",
                "save",
                "write");
            if (!hasCreationCue)
            {
                return false;
            }

            bool hasProgramTargetCue = ContainsAnyConversationCue(
                loweredText,
                "程序",
                "软件",
                "应用",
                "app",
                "项目",
                "project",
                "工程",
                "脚本",
                "script",
                "插件",
                "plugin",
                "工具",
                "tool",
                "页面",
                "网页",
                "网站",
                "game",
                "游戏",
                "activity",
                "界面",
                "ui",
                "组件",
                "component",
                "服务",
                "service",
                "后端",
                "backend",
                "前端",
                "frontend",
                "接口",
                "api",
                "文件",
                "file");
            bool hasEditorCue = ContainsAnyConversationCue(
                loweredText,
                "cursor",
                "vscode",
                "vs code",
                "visual studio code",
                "android studio",
                "editor",
                "编辑器",
                "编译器");
            bool hasCodeContextCue = ContainsAnyConversationCue(
                loweredText,
                "unity",
                "android",
                "kotlin",
                "java",
                "python",
                "c#",
                "cpp",
                "rust",
                "go",
                "typescript",
                "javascript",
                ".py",
                ".cs",
                ".kt",
                ".java",
                ".ts",
                ".tsx",
                ".js",
                ".jsx",
                ".xml",
                ".json",
                ".yaml",
                ".yml",
                ".html",
                ".css");
            return hasProgramTargetCue || (hasEditorCue && hasCodeContextCue);
        }

        private bool ShouldAutoSwitchToCodingForDesktopAction(string commandText)
        {
            if (string.Equals(CurrentSessionMode, SessionModes.Coding, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string normalizedText = NormalizeWakeWordCommand(commandText);
            if (string.IsNullOrWhiteSpace(normalizedText))
            {
                return false;
            }

            if (TryNormalizeWakeWordSessionModeCommand(normalizedText, out _))
            {
                return false;
            }

            string loweredText = normalizedText.ToLowerInvariant();
            bool hasOpenCue = ContainsAnyConversationCue(
                loweredText,
                "打开",
                "启动",
                "运行",
                "open",
                "launch",
                "run");
            bool hasSearchCue = ContainsAnyConversationCue(
                loweredText,
                "搜索",
                "查找",
                "search",
                "find");
            bool hasDesktopTargetCue = ContainsAnyConversationCue(
                loweredText,
                "网址",
                "链接",
                "网站",
                "网页",
                "url",
                "link",
                "folder",
                "文件夹",
                "目录",
                "qq音乐",
                "qq music",
                "google",
                "谷歌",
                "chrome",
                "edge",
                "vscode",
                "visual studio",
                "微信",
                "qq");

            if (DesktopActionUrlPattern.IsMatch(normalizedText) || DesktopActionWindowsPathPattern.IsMatch(normalizedText))
            {
                return true;
            }

            return hasSearchCue || (hasOpenCue && (hasDesktopTargetCue || normalizedText.Length <= 48));
        }

        private static bool ContainsAnyConversationCue(string text, params string[] cues)
        {
            if (string.IsNullOrWhiteSpace(text) || cues == null || cues.Length == 0)
            {
                return false;
            }

            foreach (string cue in cues)
            {
                string normalizedCue = string.IsNullOrWhiteSpace(cue) ? string.Empty : cue.Trim().ToLowerInvariant();
                if (!string.IsNullOrWhiteSpace(normalizedCue) &&
                    text.IndexOf(normalizedCue, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        private async void ObserveLateConversationTurnTask(Task<AssistantReply> task, ConversationTurnRequest turn)
        {
            if (task == null)
            {
                return;
            }

            try
            {
                AssistantReply reply = await task;
                if (reply != null)
                {
                    Debug.LogWarning(
                        $"[Conversation] Turn {turn?.DisplayId ?? 0:00} completed after timeout and was ignored.");
                }
            }
            catch (Exception exception)
            {
                Debug.LogWarning(
                    $"[Conversation] Late turn {turn?.DisplayId ?? 0:00} failed after timeout. {exception.Message}");
            }
        }

        private void CompleteConversationTurn(ConversationTurnRequest turn, AssistantReply reply, string errorText)
        {
            if (turn == null || turn.Generation != conversationPipelineGeneration)
            {
                return;
            }

            completedConversationTurnResults[turn.DisplayId] = new ConversationTurnResult(turn, reply, errorText);
            FlushCompletedConversationTurnResults();
        }

        private void FlushCompletedConversationTurnResults()
        {
            while (completedConversationTurnResults.TryGetValue(nextConversationTurnOutputDisplayId, out ConversationTurnResult result))
            {
                completedConversationTurnResults.Remove(nextConversationTurnOutputDisplayId);
                nextConversationTurnOutputDisplayId++;

                if (result == null)
                {
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(result.ErrorText))
                {
                    AppendConversationTurnErrorLine(result.Turn, result.ErrorText);
                    continue;
                }

                AssistantReply resolvedReply = result.Reply ?? AssistantReply.CreateTextOnly("……", threadId: result.Turn != null ? result.Turn.ThreadId : null);
                if (!resolvedReply.SkipConversationLine)
                {
                    AppendAssistantConversationLine(result.Turn, resolvedReply.DisplayText);
                }
                QueueAssistantReplyForPlayback(resolvedReply);
            }
        }

        private void PresentAssistantReply(AssistantReply reply)
        {
            AssistantReply resolvedReply = reply ?? AssistantReply.CreateTextOnly("……");
            int dispatchId = ++assistantPresentationDispatchId;
            isAssistantPresentationActive = true;
            isProcessing = true;
            UpdateStatus(BuildConversationReplyingStatus());
            _ = PresentResponseAsync(resolvedReply.PresentationRequest, dispatchId);
        }

        private void AppendUserConversationLine(ConversationTurnRequest turn, string text)
        {
            string displayText = PrepareConversationRichTextPayload(text, text);
            string sourceLabel = ResolveConversationInputSourceLabel(turn);
            AddToConversation(
                $"<color=#888>{DateTime.Now:HH:mm:ss}</color> {BuildConversationTurnTag(turn)} " +
                $"<color=#4FC3F7>你{sourceLabel}:</color> {displayText}");
        }

        private void AppendAssistantConversationLine(ConversationTurnRequest turn, string text)
        {
            string displayText = PrepareConversationRichTextPayload(text, "……");
            AddToConversation(
                $"<color=#888>{DateTime.Now:HH:mm:ss}</color> {BuildConversationTurnTag(turn)} " +
                $"<color=#FFB6C1>爱莉希雅:</color> {displayText}");
        }

        private void AppendConversationTurnErrorLine(ConversationTurnRequest turn, string errorText)
        {
            string resolvedError = PrepareConversationRichTextPayload(errorText, "处理失败。");
            AddToConversation(
                $"<color=#888>{DateTime.Now:HH:mm:ss}</color> {BuildConversationTurnTag(turn)} " +
                $"<color=#FF6B6B>错误:</color> {resolvedError}");
        }

        private string BuildConversationTurnTag(ConversationTurnRequest turn)
        {
            return turn == null
                ? "<color=#FFD54F>[任务]</color>"
                : $"<color=#FFD54F>[任务{turn.DisplayId:00}]</color>";
        }

        private static string BuildConversationTurnSpeechPrefix(ConversationTurnRequest turn)
        {
            return string.Empty;
        }

        private void QueueAssistantReplyForPlayback(AssistantReply reply)
        {
            AssistantReply resolvedReply = reply ?? AssistantReply.CreateTextOnly("……");
            TrackAssistantStreamReply(resolvedReply);
            if (TryAppendAssistantReplyToActivePresentation(resolvedReply))
            {
                CompleteAssistantTurnOutputWait();
                FinalizeConversationPipelineIfIdle();
                return;
            }

            InsertAssistantReplyForPlayback(resolvedReply);
            if (!resolvedReply.SkipConversationLine && !string.IsNullOrWhiteSpace(resolvedReply.StreamId))
            {
                backendClient?.AcknowledgeAssistantReplyStream(resolvedReply.StreamId);
            }
            CompleteAssistantTurnOutputWait();
            FinalizeConversationPipelineIfIdle();
        }

        private bool TryAppendAssistantReplyToActivePresentation(AssistantReply reply)
        {
            if (reply == null ||
                textSpeechPresenter == null ||
                !isAssistantPresentationActive ||
                reply.PresentationRequest == null ||
                string.IsNullOrWhiteSpace(reply.StreamId))
            {
                return false;
            }

            return textSpeechPresenter.TryAppendStreamChunk(reply.PresentationRequest);
        }

        private void InsertAssistantReplyForPlayback(AssistantReply reply)
        {
            if (reply == null)
            {
                return;
            }

            if (reply.SkipConversationLine && !string.IsNullOrWhiteSpace(reply.StreamId))
            {
                for (int index = 0; index < pendingAssistantReplies.Count; index++)
                {
                    AssistantReply queuedReply = pendingAssistantReplies[index];
                    if (queuedReply == null)
                    {
                        continue;
                    }

                    if (!string.Equals(queuedReply.StreamId, reply.StreamId, StringComparison.Ordinal))
                    {
                        pendingAssistantReplies.Insert(index, reply);
                        return;
                    }
                }
            }

            pendingAssistantReplies.Add(reply);
        }

        private bool ShouldDeferAssistantReplyOutput()
        {
            return voiceInputInterruptionPending ||
                   isWakeWordFollowUpRecordingActive ||
                   (backendClient != null && backendClient.IsRecording);
        }

        private void CompleteAssistantTurnOutputWait()
        {
            activeAssistantTurnCompletion?.TrySetResult(true);
            activeAssistantTurnCompletion = null;
        }

        private async Task WaitForAssistantTurnOutputAsync()
        {
            TaskCompletionSource<bool> completion = activeAssistantTurnCompletion;
            if (completion == null)
            {
                return;
            }

            Task completedTask = await Task.WhenAny(completion.Task, Task.Delay(45000));
            if (completedTask != completion.Task)
            {
                Debug.LogWarning("[Conversation] Assistant output wait timed out, continuing queue.");
                CompleteAssistantTurnOutputWait();
            }
        }

        private bool HasPendingConversationWork()
        {
            return isAssistantPresentationActive ||
                   isConversationTurnProcessorRunning ||
                   activeConversationTurnCount > 0 ||
                   pendingConversationTurns.Count > 0 ||
                   completedConversationTurnResults.Count > 0 ||
                   pendingAssistantReplies.Count > 0;
        }

        private int GetOutstandingConversationTurnCount()
        {
            return pendingConversationTurns.Count +
                   activeConversationTurnCount +
                   completedConversationTurnResults.Count;
        }

        private void RefreshStatusForCurrentActivity()
        {
            if (backendClient != null && backendClient.IsRecording)
            {
                UpdateStatus(BuildManualRecordingStatus());
            }
            else if (isAssistantPresentationActive)
            {
                UpdateStatus(BuildConversationReplyingStatus());
            }
            else if (isConversationTurnProcessorRunning ||
                     activeConversationTurnCount > 0 ||
                     pendingConversationTurns.Count > 0 ||
                     completedConversationTurnResults.Count > 0)
            {
                UpdateStatus(BuildConversationProcessingStatus());
            }
            else if (!isWakeWordFollowUpRecordingActive)
            {
                UpdateStatus(BuildIdleStatus());
            }
        }

        private void FinalizeConversationPipelineIfIdle()
        {
            if (backendClient != null && backendClient.IsRecording)
            {
                isProcessing = true;
                behaviorController?.EnterListening();
                UpdateStatus(BuildManualRecordingStatus());
                return;
            }

            if (isAssistantPresentationActive)
            {
                isProcessing = true;
                UpdateStatus(BuildConversationReplyingStatus());
                return;
            }

            if (pendingAssistantReplies.Count > 0)
            {
                isProcessing = true;
                AssistantReply nextReply = pendingAssistantReplies[0];
                pendingAssistantReplies.RemoveAt(0);
                PresentAssistantReply(nextReply);
                return;
            }

            if (isConversationTurnProcessorRunning ||
                activeConversationTurnCount > 0 ||
                pendingConversationTurns.Count > 0 ||
                completedConversationTurnResults.Count > 0)
            {
                isProcessing = true;
                behaviorController?.EnterThinking();
                UpdateStatus(BuildConversationProcessingStatus());
                if (!isConversationTurnProcessorRunning && pendingConversationTurns.Count > 0)
                {
                    _ = ProcessPendingConversationTurnsAsync();
                }
                return;
            }

            if (ShouldHoldWakeWordResumeForAssistantStream())
            {
                isProcessing = true;
                wakeWordListener?.SuspendListening(AssistantStreamChunkGapHoldSeconds + 0.35f);
                UpdateStatus(BuildConversationReplyingStatus());
                return;
            }

            ResetAssistantStreamPlaybackState();
            behaviorController?.ReturnToIdle();
            isProcessing = false;
            retryableSpeechErrorPending = false;
            wakeWordListener?.NotifyWakeWordCycleCompleted(WakeWordResumeDelayAfterSpeechSeconds);
            UpdateStatus(BuildIdleStatus());
        }

        private void TrackAssistantStreamReply(AssistantReply reply)
        {
            if (reply == null || string.IsNullOrWhiteSpace(reply.StreamId))
            {
                ResetAssistantStreamPlaybackState();
                return;
            }

            activeAssistantStreamId = reply.StreamId;
            lastAssistantStreamChunkQueuedAt = Time.unscaledTime;
            assistantStreamAwaitingFinalChunk = !reply.IsFinalStreamChunk;
        }

        private bool ShouldHoldWakeWordResumeForAssistantStream()
        {
            if (!assistantStreamAwaitingFinalChunk || string.IsNullOrWhiteSpace(activeAssistantStreamId))
            {
                return false;
            }

            float elapsed = Time.unscaledTime - lastAssistantStreamChunkQueuedAt;
            if (elapsed <= AssistantStreamChunkGapHoldSeconds)
            {
                return true;
            }

            ResetAssistantStreamPlaybackState();
            return false;
        }

        private void ResetAssistantStreamPlaybackState()
        {
            activeAssistantStreamId = string.Empty;
            assistantStreamAwaitingFinalChunk = false;
            lastAssistantStreamChunkQueuedAt = -999f;
        }

        private string BuildManualRecordingStatus()
        {
            int autoStopSeconds = backendClient != null
                ? Mathf.CeilToInt(backendClient.ManualRecordDurationSeconds)
                : 5;
            int maxConcurrentTurns = ResolveMaxConcurrentConversationTurns(CurrentSessionMode);
            return HasPendingConversationWork()
                ? maxConcurrentTurns > 1
                    ? $"正在录音中，约 {autoStopSeconds} 秒后自动识别，新问题会最多 {maxConcurrentTurns} 条并行处理..."
                    : $"正在录音中，约 {autoStopSeconds} 秒后自动识别，新问题会继续排队并按顺序处理..."
                : $"正在录音，约 {autoStopSeconds} 秒后自动识别...";
        }

        private void HandleManualRecordingAutoStop()
        {
            if (backendClient == null ||
                manualRecordingStopRequested ||
                isWakeWordFollowUpRecordingActive ||
                !backendClient.IsRecording)
            {
                return;
            }

            if (!backendClient.TryGetRecordingProgress(out _, out float capturedSeconds))
            {
                return;
            }

            float autoStopThresholdSeconds = Mathf.Max(0.9f, backendClient.ManualRecordDurationSeconds - 0.08f);
            if (capturedSeconds < autoStopThresholdSeconds)
            {
                return;
            }

            _ = StopRecordingAsync();
        }

        private string BuildQueuedConversationAcceptedStatus()
        {
            int queuedTurns = GetOutstandingConversationTurnCount();
            int maxConcurrentTurns = ResolveMaxConcurrentConversationTurns(CurrentSessionMode);
            if (queuedTurns <= 0)
            {
                return "已收到新输入，会继续处理...";
            }

            return maxConcurrentTurns > 1
                ? $"已收到新输入，最多 {maxConcurrentTurns} 条并行处理（进行中/待处理 {queuedTurns} 条）..."
                : $"已收到新输入，会按顺序继续处理（进行中/待处理 {queuedTurns} 条）...";
        }

        private string BuildConversationProcessingStatus()
        {
            int queuedTurns = GetOutstandingConversationTurnCount();
            int maxConcurrentTurns = ResolveMaxConcurrentConversationTurns(CurrentSessionMode);
            if (queuedTurns <= 0)
            {
                return "爱莉希雅正在思考...";
            }

            return maxConcurrentTurns > 1
                ? $"爱莉希雅正在并行处理 {queuedTurns} 条输入..."
                : $"爱莉希雅正在按顺序处理输入（进行中/待处理 {queuedTurns} 条）...";
        }

        private string BuildConversationReplyingStatus()
        {
            int queuedTurns = GetOutstandingConversationTurnCount();
            return queuedTurns > 0
                ? $"爱莉希雅正在回复，后台还有 {queuedTurns} 条输入处理中..."
                : "爱莉希雅正在回复...";
        }

        private bool ShouldIgnoreWakeWordCommandAsNoise(string commandText)
        {
            string normalizedCommand = NormalizeWakeWordCommand(commandText);
            if (string.IsNullOrWhiteSpace(normalizedCommand))
            {
                return true;
            }

            if (TryCollapseRepeatedCommandPattern(normalizedCommand, out string repeatedUnit))
            {
                string normalizedUnit = NormalizeWakeWordCommand(repeatedUnit);
                if (IsWakePresencePhrase(normalizedUnit) ||
                    IsWakeGreetingPhrase(normalizedUnit) ||
                    IsWakeComeHerePhrase(normalizedUnit))
                {
                    return true;
                }
            }

            if (CountWakeSmallTalkPhraseHits(normalizedCommand) >= 2)
            {
                return true;
            }

            if (LooksLikePlaybackCallToAction(normalizedCommand))
            {
                return true;
            }

            return false;
        }

        private bool LooksLikePlaybackCallToAction(string commandText)
        {
            string normalizedCommand = NormalizeWakeWordCommand(commandText);
            if (string.IsNullOrWhiteSpace(normalizedCommand))
            {
                return false;
            }

            string[] promoTokens =
            {
                "点赞",
                "订阅",
                "转发",
                "打赏",
                "关注",
                "收藏",
                "支持",
                "栏目",
                "节目",
                "片尾",
            };

            int hitCount = 0;
            for (int index = 0; index < promoTokens.Length; index++)
            {
                if (normalizedCommand.IndexOf(promoTokens[index], StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    hitCount++;
                }
            }

            return hitCount >= 2;
        }

        private bool TryCollapseRepeatedCommandPattern(string commandText, out string repeatedUnit)
        {
            repeatedUnit = null;
            string normalizedCommand = NormalizeWakeWordCommand(commandText);
            if (string.IsNullOrWhiteSpace(normalizedCommand))
            {
                return false;
            }

            int visibleCharacters = CountVisibleCharacters(normalizedCommand);
            if (visibleCharacters < 4)
            {
                return false;
            }

            for (int unitLength = 2; unitLength <= normalizedCommand.Length / 2; unitLength++)
            {
                if ((normalizedCommand.Length % unitLength) != 0)
                {
                    continue;
                }

                string unit = normalizedCommand.Substring(0, unitLength);
                int repeatCount = normalizedCommand.Length / unitLength;
                if (repeatCount < 2)
                {
                    continue;
                }

                bool matches = true;
                for (int offset = unitLength; offset < normalizedCommand.Length; offset += unitLength)
                {
                    if (!string.Equals(
                            normalizedCommand.Substring(offset, unitLength),
                            unit,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        matches = false;
                        break;
                    }
                }

                if (!matches)
                {
                    continue;
                }

                repeatedUnit = unit;
                return true;
            }

            return false;
        }

        private int CountWakeSmallTalkPhraseHits(string commandText)
        {
            string normalizedCommand = NormalizeWakeWordCommand(commandText);
            if (string.IsNullOrWhiteSpace(normalizedCommand))
            {
                return 0;
            }

            string[] phrases =
            {
                "在吗",
                "你在吗",
                "在不在",
                "你在不在",
                "在嘛",
                "你在嘛",
                "你好",
                "你好呀",
                "出来",
                "出来一下",
                "能听到吗",
                "听得到吗",
                "听得见吗",
                "收到吗",
            };

            int hitCount = 0;
            for (int index = 0; index < phrases.Length; index++)
            {
                string phrase = NormalizeWakeWordCommand(phrases[index]);
                if (string.IsNullOrWhiteSpace(phrase))
                {
                    continue;
                }

                int startIndex = 0;
                while (startIndex < normalizedCommand.Length)
                {
                    int matchIndex = normalizedCommand.IndexOf(
                        phrase,
                        startIndex,
                        StringComparison.OrdinalIgnoreCase);
                    if (matchIndex < 0)
                    {
                        break;
                    }

                    hitCount++;
                    startIndex = matchIndex + phrase.Length;
                    if (hitCount >= 2)
                    {
                        return hitCount;
                    }
                }
            }

            return hitCount;
        }

        private bool ShouldContinueWakeWordFollowUp(string transcript, string commandText)
        {
            string normalizedCommand = NormalizeWakeWordCommand(commandText);
            if (string.IsNullOrWhiteSpace(normalizedCommand))
            {
                return true;
            }

            if (IsIncompleteWakeWordCommand(normalizedCommand))
            {
                return true;
            }

            if (LooksLikeCompleteWakeWordCommand(normalizedCommand))
            {
                return false;
            }

            string trimmedTranscript = (transcript ?? string.Empty).Trim();
            if (trimmedTranscript.Length == 0)
            {
                return true;
            }

            char lastCharacter = trimmedTranscript[trimmedTranscript.Length - 1];
            if ("。！？!?.".Contains(lastCharacter.ToString()))
            {
                return false;
            }

            return IsLikelyWakeWordContinuation(normalizedCommand);
        }

        private bool LooksLikeCompleteWakeWordCommand(string commandText)
        {
            string normalizedCommand = NormalizeWakeWordCommand(commandText);
            if (string.IsNullOrWhiteSpace(normalizedCommand))
            {
                return false;
            }

            if (IsCommonWakeWordOneShotCommand(normalizedCommand))
            {
                return true;
            }

            int visibleCharacters = CountVisibleCharacters(normalizedCommand);
            if (visibleCharacters <= 6 && !IsLikelyWakeWordContinuation(normalizedCommand))
            {
                return true;
            }

            char lastCharacter = normalizedCommand[normalizedCommand.Length - 1];
            return "吗嘛呢呀啊吧么".IndexOf(lastCharacter) >= 0;
        }

        private bool IsCommonWakeWordOneShotCommand(string commandText)
        {
            string normalizedCommand = NormalizeWakeWordCommand(commandText);
            if (string.IsNullOrWhiteSpace(normalizedCommand))
            {
                return false;
            }

            string[] directCommands =
            {
                "在吗",
                "在不在",
                "你在吗",
                "你好",
                "你好呀",
                "早上好",
                "中午好",
                "晚上好",
                "出来",
                "出来一下",
                "能听到吗",
                "听得到吗",
                "听到吗",
            };

            for (int index = 0; index < directCommands.Length; index++)
            {
                if (string.Equals(normalizedCommand, directCommands[index], StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private bool IsIncompleteWakeWordCommand(string commandText)
        {
            string normalizedCommand = NormalizeWakeWordCommand(commandText);
            if (string.IsNullOrWhiteSpace(normalizedCommand))
            {
                return true;
            }

            if (CountVisibleCharacters(normalizedCommand) <= 1)
            {
                return true;
            }

            string[] prefixes =
            {
                "帮",
                "帮我",
                "帮我把",
                "请",
                "请帮我",
                "请你",
                "打开",
                "播放",
                "查询",
                "查",
                "搜索",
                "帮忙",
                "我想",
                "我要",
                "给我",
                "把",
                "然后",
                "再",
                "继续",
            };

            for (int index = 0; index < prefixes.Length; index++)
            {
                if (string.Equals(normalizedCommand, prefixes[index], StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private bool IsLikelyWakeWordContinuation(string commandText)
        {
            string normalizedCommand = NormalizeWakeWordCommand(commandText);
            if (string.IsNullOrWhiteSpace(normalizedCommand))
            {
                return true;
            }

            string[] suffixes =
            {
                "帮我",
                "请",
                "请你",
                "然后",
                "再",
                "继续",
                "一下",
                "看看",
                "查一下",
                "搜一下",
                "打开",
                "播放",
            };

            for (int index = 0; index < suffixes.Length; index++)
            {
                if (normalizedCommand.EndsWith(suffixes[index], StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private bool ConsumeBackendErrorHandled()
        {
            bool handled = backendErrorHandledForCurrentRequest;
            backendErrorHandledForCurrentRequest = false;
            return handled;
        }

        private void PrepareAssistantSpeechInterruptionForVoiceInput()
        {
            if (!CanAcceptVoiceInputDuringReply)
            {
                return;
            }

            voiceInputInterruptionPending = true;
            if (!IsAssistantSpeechPresentationLive())
            {
                return;
            }

            suppressPresentationFinishRecovery = true;
            assistantPresentationDispatchId++;
            textSpeechPresenter?.Cancel();
            StopLipSyncAnimationIfAvailable();
            isAssistantPresentationActive = false;
            CompleteAssistantTurnOutputWait();
        }

        private void ReturnToStartRecordingState(string status, bool playErrorReaction = false)
        {
            conversationPipelineGeneration++;
            backendClient?.ResetAudioCaptureState();
            textSpeechPresenter?.Cancel();
            StopLipSyncAnimationIfAvailable();
            wakeWordRecordingSessionId++;
            isWakeWordFollowUpRecordingActive = false;
            pendingWakeWordCommandPrefix = null;
            pendingWakeWordDisplayPrefix = null;
            voiceInputInterruptionPending = false;
            pendingConversationTurns.Clear();
            pendingAssistantReplies.Clear();
            completedConversationTurnResults.Clear();
            activeConversationTurnCount = 0;
            assistantPresentationDispatchId++;
            isConversationTurnProcessorRunning = false;
            isAssistantPresentationActive = false;
            ResetAssistantStreamPlaybackState();
            nextConversationTurnOutputDisplayId = nextConversationTurnDisplayId;
            CompleteAssistantTurnOutputWait();
            shellInteractiveUntil = Time.unscaledTime + 1.5f;
            wakeWordListener?.NotifyWakeWordCycleCompleted(WakeWordResumeDelayAfterReturnSeconds);
            if (playErrorReaction)
            {
                behaviorController?.PlayErrorReaction();
            }
            else
            {
                behaviorController?.ReturnToIdle();
            }

            isProcessing = false;
            retryableSpeechErrorPending = false;
            UpdateStatus(string.IsNullOrWhiteSpace(status) ? "请点击“开始录音”重试。" : status);
        }

        private string CombineWakeWordCommand(string prefix, string followUpTranscript)
        {
            string normalizedPrefix = NormalizeWakeWordCommand(prefix);
            string normalizedFollowUp = NormalizeWakeWordCommand(followUpTranscript);

            if (string.IsNullOrWhiteSpace(normalizedPrefix))
            {
                return normalizedFollowUp;
            }

            if (string.IsNullOrWhiteSpace(normalizedFollowUp))
            {
                return normalizedPrefix;
            }

            if (normalizedFollowUp.StartsWith(normalizedPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return normalizedFollowUp;
            }

            if (normalizedPrefix.StartsWith(normalizedFollowUp, StringComparison.OrdinalIgnoreCase))
            {
                return normalizedPrefix;
            }

            int maxOverlap = Mathf.Min(normalizedPrefix.Length, normalizedFollowUp.Length);
            for (int overlap = maxOverlap; overlap > 0; overlap--)
            {
                if (normalizedPrefix.EndsWith(normalizedFollowUp.Substring(0, overlap), StringComparison.OrdinalIgnoreCase))
                {
                    return normalizedPrefix + normalizedFollowUp.Substring(overlap);
                }
            }

            return $"{normalizedPrefix}{normalizedFollowUp}";
        }

        private string BuildWakeWordDisplayText(
            string wakeTranscript,
            string processedPrefix,
            string followUpTranscript,
            string fallbackCommand)
        {
            string normalizedWakeTranscript = NormalizeWakeWordCommand(wakeTranscript);
            string cleanedWakeTranscript = BuildWakeWordDispatchCommand(normalizedWakeTranscript);
            string normalizedPrefix = NormalizeWakeWordCommand(processedPrefix);
            string normalizedFollowUp = NormalizeWakeWordCommand(followUpTranscript);
            string normalizedFallback = NormalizeWakeWordCommand(fallbackCommand);

            normalizedWakeTranscript = string.IsNullOrWhiteSpace(cleanedWakeTranscript)
                ? null
                : NormalizeWakeWordCommand(cleanedWakeTranscript);

            if (!string.IsNullOrWhiteSpace(normalizedWakeTranscript))
            {
                if (!string.IsNullOrWhiteSpace(normalizedFollowUp))
                {
                    if (normalizedWakeTranscript.EndsWith(normalizedFollowUp, StringComparison.OrdinalIgnoreCase))
                    {
                        return normalizedWakeTranscript;
                    }

                    if (!string.IsNullOrWhiteSpace(normalizedPrefix) &&
                        normalizedWakeTranscript.EndsWith(normalizedPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        return normalizedWakeTranscript;
                    }

                    return CombineWakeWordCommand(normalizedWakeTranscript, normalizedFollowUp);
                }

                if (!string.IsNullOrWhiteSpace(normalizedPrefix))
                {
                    if (normalizedWakeTranscript.EndsWith(normalizedPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        return normalizedWakeTranscript;
                    }

                    return CombineWakeWordCommand(normalizedWakeTranscript, normalizedPrefix);
                }

                return normalizedWakeTranscript;
            }

            if (!string.IsNullOrWhiteSpace(normalizedPrefix) && !string.IsNullOrWhiteSpace(normalizedFollowUp))
            {
                return CombineWakeWordCommand(normalizedPrefix, normalizedFollowUp);
            }

            return normalizedFallback;
        }

        private string NormalizeWakeWordCommand(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            return text.Trim().Trim('，', ',', '。', '.', '！', '!', '？', '?', '：', ':', '、', '~', ' ');
        }

        private static string RemoveWakeWordCommandWhitespace(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return string.Empty;
            }

            StringBuilder builder = new StringBuilder(text.Length);
            for (int index = 0; index < text.Length; index++)
            {
                if (!char.IsWhiteSpace(text[index]))
                {
                    builder.Append(text[index]);
                }
            }

            return builder.ToString();
        }

        private static bool ContainsAnyWakeWordToken(string text, params string[] tokens)
        {
            if (string.IsNullOrWhiteSpace(text) || tokens == null || tokens.Length == 0)
            {
                return false;
            }

            for (int index = 0; index < tokens.Length; index++)
            {
                string token = tokens[index];
                if (string.IsNullOrWhiteSpace(token))
                {
                    continue;
                }

                if (text.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        private int CountVisibleCharacters(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return 0;
            }

            int count = 0;
            for (int index = 0; index < text.Length; index++)
            {
                if (!char.IsWhiteSpace(text[index]))
                {
                    count++;
                }
            }

            return count;
        }

        private float ResolveWakeWordSilenceTimeoutSeconds(float configuredSeconds)
        {
            if (configuredSeconds <= 0f)
            {
                return WakeFollowUpSilenceTimeoutSeconds;
            }

            return Mathf.Clamp(configuredSeconds, 2f, WakeFollowUpSilenceTimeoutSeconds);
        }

        private void UpdateWakeWordFollowUpNoiseFloor(
            ref float noiseFloorRms,
            ref float noiseFloorPeak,
            ref bool noiseFloorInitialized,
            float rms,
            float peak,
            float capturedSeconds,
            bool hasDetectedSpeech)
        {
            if (hasDetectedSpeech)
            {
                return;
            }

            float limitedRms = Mathf.Clamp(rms, 0f, 0.03f);
            float limitedPeak = Mathf.Clamp(peak, 0f, 0.12f);
            bool shouldCalibrate = !noiseFloorInitialized || capturedSeconds <= WakeFollowUpNoiseCalibrationSeconds;
            if (!shouldCalibrate &&
                (limitedRms > Mathf.Max(0.012f, noiseFloorRms * 1.65f) ||
                 limitedPeak > Mathf.Max(0.05f, noiseFloorPeak * 1.65f)))
            {
                return;
            }

            if (!noiseFloorInitialized)
            {
                noiseFloorRms = limitedRms;
                noiseFloorPeak = limitedPeak;
                noiseFloorInitialized = true;
                return;
            }

            noiseFloorRms = Mathf.Lerp(noiseFloorRms, limitedRms, 0.18f);
            noiseFloorPeak = Mathf.Lerp(noiseFloorPeak, limitedPeak, 0.18f);
        }

        private bool IsWakeWordFollowUpSpeechDetected(
            float rms,
            float peak,
            bool hasDetectedSpeech,
            float noiseFloorRms,
            float noiseFloorPeak,
            bool noiseFloorInitialized)
        {
            float configuredThreshold = AppSettingsLoader.ResolveWakeWordSilenceThreshold(
                settings,
                backendClient != null ? backendClient.CurrentMicrophoneDeviceName : null,
                0.0016f);
            float relativeRmsThreshold = noiseFloorInitialized
                ? noiseFloorRms * (hasDetectedSpeech ? 1.9f : 2.35f)
                : 0f;
            float relativePeakThreshold = noiseFloorInitialized
                ? noiseFloorPeak * (hasDetectedSpeech ? 1.85f : 2.25f)
                : 0f;
            float rmsThreshold = hasDetectedSpeech
                ? Mathf.Max(0.0068f, configuredThreshold * 4.2f, relativeRmsThreshold)
                : Mathf.Max(0.0105f, configuredThreshold * 6.2f, relativeRmsThreshold);
            float peakThreshold = hasDetectedSpeech
                ? Mathf.Max(0.038f, configuredThreshold * 22f, relativePeakThreshold)
                : Mathf.Max(0.065f, configuredThreshold * 36f, relativePeakThreshold);
            return rms >= rmsThreshold && peak >= peakThreshold;
        }

        private bool ShouldKeepWakeWordFollowUpAlive(
            float now,
            float rms,
            float peak,
            float noiseFloorRms,
            float noiseFloorPeak,
            bool noiseFloorInitialized)
        {
            if (wakeWordFollowUpIgnoredSegmentStreak < WakeFollowUpIgnoredSegmentStrictKeepAliveThreshold)
            {
                return true;
            }

            if (wakeWordFollowUpLastMeaningfulTranscriptAt > 0f &&
                now - wakeWordFollowUpLastMeaningfulTranscriptAt <= WakeFollowUpMeaningfulTranscriptKeepAliveGraceSeconds)
            {
                return true;
            }

            float configuredThreshold = AppSettingsLoader.ResolveWakeWordSilenceThreshold(
                settings,
                backendClient != null ? backendClient.CurrentMicrophoneDeviceName : null,
                0.0016f);
            float relativeRmsThreshold = noiseFloorInitialized ? noiseFloorRms * 2.6f : 0f;
            float relativePeakThreshold = noiseFloorInitialized ? noiseFloorPeak * 2.45f : 0f;
            float rmsThreshold = Mathf.Max(0.0125f, configuredThreshold * 7.8f, relativeRmsThreshold);
            float peakThreshold = Mathf.Max(0.082f, configuredThreshold * 44f, relativePeakThreshold);
            return rms >= rmsThreshold && peak >= peakThreshold;
        }

        private bool LooksLikeFlatAmbientFollowUpAudio(float[] samples, int sampleRate)
        {
            if (samples == null || samples.Length == 0 || sampleRate <= 0)
            {
                return false;
            }

            int frameSize = Mathf.Max(128, Mathf.RoundToInt(sampleRate * 0.02f));
            int hopSize = Mathf.Max(64, Mathf.RoundToInt(sampleRate * 0.01f));
            if (samples.Length < frameSize * 3)
            {
                return false;
            }

            float[] frameRms = new float[1 + Mathf.Max(0, (samples.Length - frameSize) / hopSize)];
            int frameCount = 0;
            for (int start = 0; start <= samples.Length - frameSize; start += hopSize)
            {
                double sum = 0d;
                for (int index = 0; index < frameSize; index++)
                {
                    float sample = samples[start + index];
                    sum += sample * sample;
                }

                frameRms[frameCount++] = Mathf.Sqrt((float)(sum / frameSize));
            }

            if (frameCount < 5)
            {
                return false;
            }

            float[] sorted = new float[frameCount];
            Array.Copy(frameRms, sorted, frameCount);
            Array.Sort(sorted);

            float peakFrameRms = 0f;
            int strongFrameCount = 0;
            for (int index = 0; index < frameCount; index++)
            {
                peakFrameRms = Mathf.Max(peakFrameRms, frameRms[index]);
            }

            float lowerQuartileRms = sorted[Mathf.Clamp(Mathf.RoundToInt((frameCount - 1) * 0.25f), 0, frameCount - 1)];
            float burstRatio = peakFrameRms / Mathf.Max(lowerQuartileRms, 0.0008f);
            float strongFrameThreshold = peakFrameRms * 0.72f;
            for (int index = 0; index < frameCount; index++)
            {
                if (frameRms[index] >= strongFrameThreshold)
                {
                    strongFrameCount++;
                }
            }

            float strongFrameFraction = strongFrameCount / (float)frameCount;
            return burstRatio <= WakeFollowUpFlatAmbientMaxBurstRatio &&
                   strongFrameFraction >= WakeFollowUpFlatAmbientMinStrongFrameFraction;
        }

        private string BuildWakeWordFollowUpListeningStatus(float silenceTimeoutSeconds, bool hasDetectedSpeech)
        {
            int silenceSecondsRounded = Mathf.CeilToInt(Mathf.Max(1f, silenceTimeoutSeconds));
            return hasDetectedSpeech
                ? $"正在听你说，连续{silenceSecondsRounded}秒没说话会自动结束..."
                : $"已检测到爱丽，请开始说话，连续{silenceSecondsRounded}秒没说话会自动结束...";
        }

        public void NotifyWakeWordRecognitionInProgress()
        {
            if (isProcessing || backendClient == null || backendClient.IsRecording)
            {
                return;
            }

            UpdateStatus("检测到语音，正在识别“爱丽”...");
        }

        public void NotifyWakeWordRecognitionDismissed()
        {
            if (isProcessing || backendClient == null || backendClient.IsRecording || isWakeWordFollowUpRecordingActive)
            {
                return;
            }

            UpdateStatus(BuildIdleStatus());
        }

        private string BuildIdleStatus()
        {
            string wakeWordKeyword = GetWakeWordKeyword();
            return string.IsNullOrWhiteSpace(wakeWordKeyword)
                ? "就绪 - 点击按钮说话"
                : $"就绪 - 说“{wakeWordKeyword}”或点击按钮说话";
        }

        private string BuildManualInitStatus()
        {
            string wakeWordKeyword = GetWakeWordKeyword();
            return string.IsNullOrWhiteSpace(wakeWordKeyword)
                ? "正在准备服务，完成后可点击“开始录音”"
                : $"正在准备服务，完成后可说“{wakeWordKeyword}”或点击“开始录音”";
        }

        private string GetWakeWordKeyword()
        {
            if (settings?.wakeWord == null || !settings.wakeWord.enabled)
            {
                return null;
            }

            return string.IsNullOrWhiteSpace(settings.wakeWord.keyword)
                ? null
                : settings.wakeWord.keyword.Trim();
        }

        private void ApplySharedUiFont()
        {
            TMP_FontAsset resolvedFont = sharedUiFont;
            if (!IsPreferredUiFont(resolvedFont))
            {
                resolvedFont = GetOrCreateRuntimeUiFontAsset();
            }

            if (!IsPreferredUiFont(resolvedFont))
            {
                resolvedFont = TMP_Settings.defaultFontAsset;
            }

            if (resolvedFont == null)
            {
                return;
            }

            sharedUiFont = resolvedFont;

            if (speechBubbleController != null)
            {
                speechBubbleController.SetFontOverride(resolvedFont);
            }

            if (conversationShellPanel != null)
            {
                conversationShellPanel.ApplyFont(resolvedFont);
            }

            if (stageShellController != null)
            {
                stageShellController.ApplyFontOverride(resolvedFont);
            }
        }

        private void RemoveLegacyRuntimeUiObjects(Transform canvasRoot)
        {
            if (canvasRoot == null)
            {
                return;
            }

            HashSet<GameObject> rootsToDestroy = new HashSet<GameObject>();
            Transform[] allTransforms = canvasRoot.GetComponentsInChildren<Transform>(true);
            for (int index = 0; index < allTransforms.Length; index++)
            {
                Transform candidate = allTransforms[index];
                if (candidate == null ||
                    (!LegacyRuntimeUiObjectNames.Contains(candidate.name) && !HasLegacyRuntimeUiText(candidate)))
                {
                    continue;
                }

                GameObject root = ResolveLegacyRuntimeUiRoot(candidate, canvasRoot);
                if (root != null && root != canvasRoot.gameObject)
                {
                    rootsToDestroy.Add(root);
                }
            }

            foreach (GameObject root in rootsToDestroy)
            {
                if (root != null)
                {
                    Destroy(root);
                }
            }
        }

        private void CleanupLegacyRuntimeUiIfNeeded()
        {
            if (Time.unscaledTime < nextLegacyUiCleanupAt)
            {
                return;
            }

            nextLegacyUiCleanupAt = Time.unscaledTime + 0.5f;
            Canvas[] canvases = FindObjectsOfType<Canvas>(true);
            for (int index = 0; index < canvases.Length; index++)
            {
                if (canvases[index] != null)
                {
                    RemoveLegacyRuntimeUiObjects(canvases[index].transform);
                }
            }
        }

        private bool HasLegacyRuntimeUiText(Transform candidate)
        {
            if (candidate == null)
            {
                return false;
            }

            TMP_Text tmpText = candidate.GetComponent<TMP_Text>();
            string text = tmpText != null ? tmpText.text : null;
            if (string.IsNullOrWhiteSpace(text))
            {
                UnityEngine.UI.Text uiText = candidate.GetComponent<UnityEngine.UI.Text>();
                text = uiText != null ? uiText.text : null;
            }

            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            for (int index = 0; index < LegacyRuntimeUiTextSnippets.Length; index++)
            {
                if (text.IndexOf(LegacyRuntimeUiTextSnippets[index], StringComparison.Ordinal) >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        private GameObject ResolveLegacyRuntimeUiRoot(Transform target, Transform canvasRoot)
        {
            if (target == null)
            {
                return null;
            }

            Transform current = target;
            Transform root = target;
            while (current.parent != null && current.parent != canvasRoot)
            {
                if (current.parent.GetComponent<ConversationShellPanel>() != null)
                {
                    break;
                }

                root = current.parent;
                current = current.parent;
            }

            return root != null ? root.gameObject : target.gameObject;
        }

        private bool IsPreferredUiFont(TMP_FontAsset fontAsset)
        {
            if (fontAsset == null || string.IsNullOrWhiteSpace(fontAsset.name))
            {
                return false;
            }

            return !string.Equals(fontAsset.name, "ChineseFont", StringComparison.OrdinalIgnoreCase);
        }

        private TMP_FontAsset GetOrCreateRuntimeUiFontAsset()
        {
            if (runtimeUiFontAsset != null)
            {
                return runtimeUiFontAsset;
            }

            try
            {
                Font sourceFont = ResolveUiSourceFont();
                if (sourceFont == null)
                {
                    return null;
                }

                runtimeUiFontAsset = TMP_FontAsset.CreateFontAsset(
                    sourceFont,
                    90,
                    9,
                    GlyphRenderMode.SDFAA,
                    2048,
                    2048,
                    AtlasPopulationMode.Dynamic,
                    true);
                if (runtimeUiFontAsset == null)
                {
                    return null;
                }

                runtimeUiFontAsset.name = "RuntimeChineseUIFont";
                if (runtimeUiFontAsset.fallbackFontAssetTable == null)
                {
                    runtimeUiFontAsset.fallbackFontAssetTable = new List<TMP_FontAsset>();
                }

                Material sourceMaterial = runtimeUiFontAsset.material;
                if (sourceMaterial != null)
                {
                    sourceMaterial.name = "RuntimeChineseUIFont Material";
                }

                return runtimeUiFontAsset;
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[MainSceneController] Failed to create runtime UI font. {exception.Message}");
                return null;
            }
        }

        private Font ResolveUiSourceFont()
        {
            if (sharedUiSourceFont != null)
            {
                return sharedUiSourceFont;
            }

            Font[] loadedFonts = Resources.FindObjectsOfTypeAll<Font>();
            for (int index = 0; index < loadedFonts.Length; index++)
            {
                Font candidate = loadedFonts[index];
                if (candidate == null || string.IsNullOrWhiteSpace(candidate.name))
                {
                    continue;
                }

                if (string.Equals(candidate.name, "Microsoft YaHei", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(candidate.name, "msyh", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(candidate.name, "SimHei", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(candidate.name, "simhei", StringComparison.OrdinalIgnoreCase))
                {
                    sharedUiSourceFont = candidate;
                    return sharedUiSourceFont;
                }
            }

#if UNITY_EDITOR
            sharedUiSourceFont = AssetDatabase.LoadAssetAtPath<Font>("Assets/Fonts/msyh.ttc");
            if (sharedUiSourceFont == null)
            {
                sharedUiSourceFont = AssetDatabase.LoadAssetAtPath<Font>("Assets/Fonts/simhei.ttf");
            }
#endif

            return sharedUiSourceFont;
        }

        private Transform ResolveSpeechAnchor()
        {
            if (characterAnimator != null && characterAnimator.isHuman)
            {
                Transform head = characterAnimator.GetBoneTransform(HumanBodyBones.Head);
                if (head != null)
                {
                    return head;
                }
            }

            LipSync activeLipSync = GetLipSyncIfAvailable();
            if (activeLipSync != null)
            {
                return activeLipSync.transform;
            }

            return characterAnimator != null ? characterAnimator.transform : null;
        }

        private LipSync GetLipSyncIfAvailable()
        {
            if (lipSync == null)
            {
                lipSync = FindObjectOfType<LipSync>(true);
            }

            return lipSync != null ? lipSync : null;
        }

        private void StartLipSyncForPresentationIfAvailable(SpeechPresentationSession session)
        {
            LipSync activeLipSync = GetLipSyncIfAvailable();
            if (activeLipSync == null || session == null)
            {
                return;
            }

            if (session.UsesAudio)
            {
                activeLipSync.BindAudioSource(session.AudioSource);
                activeLipSync.StartLipSync();
                return;
            }

            activeLipSync.StartSpeechAnimation(session.DurationSeconds);
        }

        private void StopLipSyncAnimationIfAvailable()
        {
            LipSync activeLipSync = GetLipSyncIfAvailable();
            if (activeLipSync != null)
            {
                activeLipSync.StopSpeechAnimation();
            }
        }

        private async Task RefreshFrontendStateAsync(bool rebuildConversation)
        {
            if (backendClient == null || !backendClient.IsInitialized)
            {
                return;
            }

            PanelBootstrapResult bootstrap = await backendClient.GetPanelBootstrapAsync(false);
            if (bootstrap != null && bootstrap.success)
            {
                ApplyPanelBootstrapToScene(bootstrap, rebuildConversation, true);
            }
        }

        private async Task<bool> TryHandleControlIntentAsync(string text)
        {
            if (backendClient == null || !backendClient.IsInitialized)
            {
                return false;
            }

            PanelBootstrapResult result = await backendClient.SendControlIntentAsync(text, false);
            if (result == null || !result.success || !result.handled)
            {
                return false;
            }

            bool conversationChanged =
                string.Equals(result.command, "start_new_conversation", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(result.command, "resume_session", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(result.command, "return_to_current", StringComparison.OrdinalIgnoreCase);

            if (conversationChanged)
            {
                ResetConversationPipelineStateForSessionSwitch();
            }

            ApplyPanelBootstrapToScene(
                result,
                rebuildConversation: conversationChanged,
                clearWhenEmpty: string.Equals(result.command, "start_new_conversation", StringComparison.OrdinalIgnoreCase));

            if (ShouldLaunchControlHostForIntent(result))
            {
                string launchPanel = ResolveControlHostPanel(result);
                string launchSection = ResolveControlHostSection(result);
                if (!controlBridge.TryLaunchOrFocus(settings, launchPanel, launchSection))
                {
                    if (!TryFocusInlineControlSurface(launchPanel, launchSection))
                    {
                        UpdateStatus("控制台尚未安装或未找到可执行文件。");
                    }
                }
            }

            string acknowledgement = BuildControlIntentAcknowledgement(result);
            if (!string.IsNullOrWhiteSpace(acknowledgement))
            {
                AssistantReply reply = await backendClient.BuildAssistantReplyFromTextAsync(
                    acknowledgement,
                    ResolveActiveConversationThreadId());
                if (reply != null)
                {
                    if (!reply.SkipConversationLine)
                    {
                        AppendAssistantConversationLine(null, reply.DisplayText);
                    }

                    QueueAssistantReplyForPlayback(reply);
                }
            }

            return true;
        }

        private void ApplyPanelBootstrapToScene(PanelBootstrapResult bootstrap, bool rebuildConversation, bool clearWhenEmpty)
        {
            if (bootstrap == null || !bootstrap.success)
            {
                return;
            }

            currentSessionModeOverride = string.Empty;
            ApplyAvatarPresetFromBootstrap(bootstrap);

            if (rebuildConversation)
            {
                RebuildConversationLogFromHistory(bootstrap.current_messages, clearWhenEmpty);
            }

            speechChoreographyDirector?.SetMode(CurrentSessionMode);
            RefreshShellPanelNow();
        }

        private void ApplyAvatarPresetFromBootstrap(PanelBootstrapResult bootstrap)
        {
            if (avatarPresetController == null || bootstrap == null)
            {
                return;
            }

            string targetPresetId = !string.IsNullOrWhiteSpace(bootstrap.current_avatar_preset_id)
                ? bootstrap.current_avatar_preset_id
                : bootstrap.applied_avatar_preset != null
                    ? bootstrap.applied_avatar_preset.id
                    : string.Empty;

            if (string.IsNullOrWhiteSpace(targetPresetId))
            {
                avatarPresetController.ResetVisuals();
                return;
            }

            AvatarPresetOptionData resolvedPreset = bootstrap.applied_avatar_preset;
            if (resolvedPreset == null && bootstrap.avatar_presets != null)
            {
                resolvedPreset = bootstrap.avatar_presets.FirstOrDefault(candidate =>
                    candidate != null &&
                    string.Equals(candidate.id, targetPresetId, StringComparison.OrdinalIgnoreCase));
            }

            if (resolvedPreset != null)
            {
                avatarPresetController.ApplyPreset(resolvedPreset);
            }
        }

        private void RebuildConversationLogFromHistory(ConversationHistoryMessage[] messages, bool clearWhenEmpty)
        {
            if ((messages == null || messages.Length == 0) && !clearWhenEmpty)
            {
                return;
            }

            conversationLogBuilder.Length = 0;
            conversationEntries.Clear();
            if (messages == null || messages.Length == 0)
            {
                return;
            }

            for (int index = 0; index < messages.Length; index++)
            {
                AppendConversationHistoryMessage(messages[index]);
            }
        }

        private void AppendConversationHistoryMessage(ConversationHistoryMessage message)
        {
            if (message == null || string.IsNullOrWhiteSpace(message.content))
            {
                return;
            }

            string displayText = PrepareConversationRichTextPayload(message.content, message.content);
            string timestamp = ResolveConversationTimestamp(message.created_at);
            string role = string.IsNullOrWhiteSpace(message.role) ? string.Empty : message.role.Trim().ToLowerInvariant();
            string speakerLabel;
            string speakerColor;
            switch (role)
            {
                case "user":
                case "human":
                    speakerLabel = "你:";
                    speakerColor = "#4FC3F7";
                    break;
                case "assistant":
                    speakerLabel = "爱莉希雅:";
                    speakerColor = "#FFB6C1";
                    break;
                case "system":
                    speakerLabel = "[系统]";
                    speakerColor = "#90EE90";
                    break;
                default:
                    speakerLabel = "记录:";
                    speakerColor = "#FFD54F";
                    break;
            }

            AddToConversation($"<color=#888>{timestamp}</color> <color={speakerColor}>{speakerLabel}</color> {displayText}");
        }

        private string ResolveConversationTimestamp(string rawValue)
        {
            if (DateTime.TryParse(rawValue, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out DateTime parsed))
            {
                return parsed.ToLocalTime().ToString("HH:mm:ss");
            }

            if (DateTime.TryParse(rawValue, out parsed))
            {
                return parsed.ToLocalTime().ToString("HH:mm:ss");
            }

            return DateTime.Now.ToString("HH:mm:ss");
        }

        private void ResetConversationPipelineStateForSessionSwitch()
        {
            conversationPipelineGeneration++;
            pendingConversationTurns.Clear();
            pendingAssistantReplies.Clear();
            completedConversationTurnResults.Clear();
            activeConversationTurnCount = 0;
            isConversationTurnProcessorRunning = false;
            isAssistantPresentationActive = false;
            voiceInputInterruptionPending = false;
            manualRecordingStopRequested = false;
            assistantPresentationDispatchId++;
            ResetAssistantStreamPlaybackState();
            nextConversationTurnOutputDisplayId = nextConversationTurnDisplayId;
            CompleteAssistantTurnOutputWait();
            textSpeechPresenter?.Cancel();
            StopLipSyncAnimationIfAvailable();
            behaviorController?.ReturnToIdle();
            isProcessing = false;
        }

        private bool ShouldLaunchControlHostForIntent(PanelBootstrapResult result)
        {
            if (result == null || !result.success)
            {
                return false;
            }

            return string.Equals(result.command, "open_history", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(result.command, "open_settings", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(result.command, "open_tasks", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(result.command, "apply_avatar_preset", StringComparison.OrdinalIgnoreCase);
        }

        private string ResolveControlHostPanel(PanelBootstrapResult result)
        {
            if (result == null)
            {
                return "conversation";
            }

            if (string.Equals(result.command, "apply_avatar_preset", StringComparison.OrdinalIgnoreCase))
            {
                return "settings";
            }

            return string.IsNullOrWhiteSpace(result.active_panel) ? "conversation" : result.active_panel.Trim();
        }

        private string ResolveControlHostSection(PanelBootstrapResult result)
        {
            if (result == null)
            {
                return null;
            }

            if (string.Equals(result.command, "apply_avatar_preset", StringComparison.OrdinalIgnoreCase))
            {
                return "avatar";
            }

            return string.IsNullOrWhiteSpace(result.selected_settings_section)
                ? null
                : result.selected_settings_section.Trim();
        }

        private bool TryFocusInlineControlSurface(string panel, string section)
        {
            if (conversationShellPanel == null)
            {
                return false;
            }

            string normalizedPanel = string.IsNullOrWhiteSpace(panel) ? "conversation" : panel.Trim().ToLowerInvariant();
            bool requiresDetailExpanded = !string.Equals(normalizedPanel, "conversation", StringComparison.OrdinalIgnoreCase);
            if (requiresDetailExpanded)
            {
                conversationShellDetailExpanded = true;
            }

            showConversationShell = true;
            conversationShellPanel.SetStageState(
                showConversationShell,
                conversationShellPinned,
                conversationShellDetailExpanded,
                conversationShellDockViewportAnchor);
            conversationShellPanel.FocusInlinePanel(normalizedPanel, section);
            stageShellController?.ApplyExternalState(
                showConversationShell,
                conversationShellPinned,
                conversationShellPanel.StageDetailExpanded);
            conversationShellDetailExpanded = conversationShellPanel.StageDetailExpanded;
            RefreshShellPanelNow();
            UpdateStatus(BuildInlineControlSurfaceStatus(normalizedPanel));
            return true;
        }

        private static string BuildInlineControlSurfaceStatus(string panel)
        {
            return panel switch
            {
                "history" => "已切到角色旁的历史区。",
                "settings" => "已切到角色旁的设置区。",
                "tasks" => "已切到角色旁的任务区。",
                _ => "已切到角色旁的当前对话。",
            };
        }

        private string BuildControlIntentAcknowledgement(PanelBootstrapResult result)
        {
            if (result == null)
            {
                return null;
            }

            return result.command switch
            {
                "start_new_conversation" => "已经新建一个对话。",
                "return_to_current" => "已经回到当前对话。",
                "resume_session" => "已经切换到刚才的对话。",
                "open_history" => "已经打开历史记录。",
                "open_settings" => "已经打开设置。",
                "open_tasks" => "已经打开任务面板。",
                "apply_avatar_preset" => "已经换好新的外观。",
                "set_mode" => $"已经切到{CurrentSessionModeDisplayName}模式。",
                _ => null,
            };
        }

        private bool TryHandleLocalDiagnosticsIntent(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            string normalized = NormalizeWakeWordCommand(text);
            if (string.IsNullOrWhiteSpace(normalized))
            {
                return false;
            }

            bool wantsLogs =
                normalized.Contains("查看日志", StringComparison.OrdinalIgnoreCase) ||
                normalized.Contains("看日志", StringComparison.OrdinalIgnoreCase) ||
                normalized.Contains("诊断日志", StringComparison.OrdinalIgnoreCase) ||
                normalized.Contains("运行日志", StringComparison.OrdinalIgnoreCase) ||
                normalized.Contains("错误日志", StringComparison.OrdinalIgnoreCase) ||
                normalized.Contains("最近日志", StringComparison.OrdinalIgnoreCase);
            if (!wantsLogs)
            {
                return false;
            }

            ShowRuntimeDiagnosticsInConversation();
            return true;
        }

        private static string ResolveSessionModeDisplayName(string mode)
        {
            return SessionModes.Normalize(mode) switch
            {
                SessionModes.Companion => "陪伴",
                SessionModes.Coding => "编程",
                _ => "聊天",
            };
        }

        public async Task<ConversationHistoryResult> GetHistorySessionsAsync(int limit = 30, int offset = 0)
        {
            if (backendClient == null)
            {
                return CreateHistoryErrorResult("后端客户端未就绪。");
            }

            return await backendClient.GetHistorySessionsAsync(limit, offset, false);
        }

        public async Task<ConversationHistoryResult> GetHistoryMessagesAsync(string threadId, int limit = 0)
        {
            if (backendClient == null)
            {
                return CreateHistoryErrorResult("后端客户端未就绪。");
            }

            return await backendClient.GetHistoryMessagesAsync(threadId, limit, false);
        }

        public async Task SubmitTextFromShellAsync(string text)
        {
            string normalizedText = NormalizeWakeWordCommand(text);
            if (string.IsNullOrWhiteSpace(normalizedText))
            {
                return;
            }

            if (backendClient == null)
            {
                UpdateStatus("后端客户端未就绪。");
                return;
            }

            if (!backendClient.IsInitialized)
            {
                UpdateStatus(BuildManualInitStatus());
                bool initialized = await backendClient.EnsureInitializedAsync();
                if (!initialized)
                {
                    UpdateStatus("服务初始化失败，请稍后重试。");
                    return;
                }
            }

            if (TryHandleLocalDiagnosticsIntent(normalizedText))
            {
                return;
            }

            if (ShouldBypassControlIntentRouting(normalizedText))
            {
                EnqueueConversationTurn(normalizedText, ConversationInputSourceTyped);
                return;
            }

            if (await TryHandleControlIntentAsync(normalizedText))
            {
                return;
            }

            EnqueueConversationTurn(normalizedText, ConversationInputSourceTyped);
        }

        private static bool ShouldBypassControlIntentRouting(string text)
        {
            string normalizedText = NormalizeControlIntentText(text);
            if (string.IsNullOrWhiteSpace(normalizedText))
            {
                return false;
            }

            string loweredText = normalizedText.ToLowerInvariant();
            bool mentionsApiLikeTarget =
                loweredText.Contains("api", StringComparison.OrdinalIgnoreCase) ||
                loweredText.Contains("接口", StringComparison.OrdinalIgnoreCase) ||
                loweredText.Contains("curl", StringComparison.OrdinalIgnoreCase) ||
                loweredText.Contains("requests", StringComparison.OrdinalIgnoreCase);
            if (!mentionsApiLikeTarget)
            {
                return false;
            }

            bool looksLikeSettingsRequest = ContainsAnyConversationCue(
                loweredText,
                "接入",
                "供应商",
                "api key",
                "apikey",
                "endpoint",
                "base url",
                "请求地址",
                "接口地址",
                "integration",
                "provider",
                "设置",
                "配置",
                "管理");
            if (looksLikeSettingsRequest)
            {
                return false;
            }

            return ContainsAnyConversationCue(
                loweredText,
                "调用示例",
                "请求示例",
                "示例代码",
                "代码示例",
                "api示例",
                "api example",
                "curl",
                "requests",
                "怎么调用",
                "如何调用",
                "调用写法",
                "写个",
                "例子");
        }

        private static string NormalizeControlIntentText(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return string.Empty;
            }

            string trimmed = text.Trim();
            StringBuilder builder = new StringBuilder(trimmed.Length);
            bool previousWhitespace = false;
            for (int index = 0; index < trimmed.Length; index++)
            {
                char character = trimmed[index];
                if (char.IsWhiteSpace(character))
                {
                    if (!previousWhitespace)
                    {
                        builder.Append(' ');
                        previousWhitespace = true;
                    }

                    continue;
                }

                previousWhitespace = false;
                builder.Append(char.ToLowerInvariant(character));
            }

            return builder.ToString().Trim();
        }

        public async Task ToggleRecordingFromShellAsync()
        {
            OnRecordButtonClicked();
            await Task.CompletedTask;
        }

        public void SetConversationShellStageState(
            bool visible,
            bool pinned,
            bool detailExpanded,
            Vector2 dockViewportAnchor)
        {
            conversationShellPinned = pinned;
            conversationShellDetailExpanded = detailExpanded;
            conversationShellDockViewportAnchor = dockViewportAnchor;
            showConversationShell = visible || pinned;
            conversationShellPanel?.SetStageState(
                showConversationShell,
                conversationShellPinned,
                conversationShellDetailExpanded,
                conversationShellDockViewportAnchor);
            stageShellController?.ApplyExternalState(
                showConversationShell,
                conversationShellPinned,
                conversationShellDetailExpanded);
        }

        public async Task SetSessionModeAsync(string mode)
        {
            if (backendClient == null)
            {
                UpdateStatus("后端客户端未就绪。");
                return;
            }

            string normalizedMode = SessionModes.Normalize(mode);
            currentSessionModeOverride = normalizedMode;
            UpdateStatus($"正在切换到{ResolveSessionModeDisplayName(normalizedMode)}模式...");
            RefreshShellPanelNow();

            PanelBootstrapResult result = await backendClient.SendPanelCommandAsync("set_mode", mode: normalizedMode, reportErrors: false);
            if (result == null || !result.success)
            {
                currentSessionModeOverride = string.Empty;
                UpdateStatus(string.IsNullOrWhiteSpace(result?.error) ? "模式切换失败。" : result.error);
                RefreshShellPanelNow();
                return;
            }

            ApplyPanelBootstrapToScene(result, false, false);
            UpdateStatus($"已切换到{CurrentSessionModeDisplayName}模式。");
            speechChoreographyDirector?.SetMode(CurrentSessionMode);
            RefreshShellPanelNow();
        }

        public Task SetPreferredCodeEditorAsync(string editor)
        {
            if (backendClient == null)
            {
                UpdateStatus("后端客户端未就绪。");
                return Task.CompletedTask;
            }

            string normalizedEditor = PreferredCodeEditors.Normalize(editor);
            backendClient.SetPreferredCodeEditor(normalizedEditor, persist: true);
            UpdateStatus($"代码编辑器已切换为{PreferredCodeEditors.ToDisplayName(normalizedEditor)}。");
            RefreshShellPanelNow();
            return Task.CompletedTask;
        }

        public Task SetDirectFileGenerationEnabledAsync(bool enabled)
        {
            if (backendClient == null)
            {
                UpdateStatus("后端客户端未就绪。");
                return Task.CompletedTask;
            }

            backendClient.SetDirectFileGenerationEnabled(enabled, persist: true);
            UpdateStatus(enabled ? "已允许单个新文件直接生成。" : "已关闭文件直接生成，后续需先确认。");
            RefreshShellPanelNow();
            return Task.CompletedTask;
        }

        public Task SetAllowOverwriteExistingFilesDirectlyAsync(bool enabled)
        {
            if (backendClient == null)
            {
                UpdateStatus("后端客户端未就绪。");
                return Task.CompletedTask;
            }

            backendClient.SetAllowOverwriteExistingFilesDirectly(enabled, persist: true);
            UpdateStatus(enabled ? "已允许直接覆盖已有文件。" : "覆盖已有文件将先请求确认。");
            RefreshShellPanelNow();
            return Task.CompletedTask;
        }

        public Task SetAllowMultiFileGenerationDirectlyAsync(bool enabled)
        {
            if (backendClient == null)
            {
                UpdateStatus("后端客户端未就绪。");
                return Task.CompletedTask;
            }

            backendClient.SetAllowMultiFileGenerationDirectly(enabled, persist: true);
            UpdateStatus(enabled ? "已允许一次直接生成多个文件。" : "一次生成多个文件将先请求确认。");
            RefreshShellPanelNow();
            return Task.CompletedTask;
        }

        public async Task StartNewConversationAsync()
        {
            if (backendClient == null)
            {
                UpdateStatus("后端客户端未就绪。");
                return;
            }

            PanelBootstrapResult result = await backendClient.SendPanelCommandAsync(
                "start_new_conversation",
                mode: CurrentSessionMode,
                reportErrors: false);
            if (result == null || !result.success)
            {
                UpdateStatus(string.IsNullOrWhiteSpace(result?.error) ? "新建对话失败。" : result.error);
                return;
            }

            ResetConversationPipelineStateForSessionSwitch();
            ApplyPanelBootstrapToScene(result, true, true);
            UpdateStatus("已新建对话。");
        }

        public async Task ReturnToCurrentConversationAsync()
        {
            if (backendClient == null)
            {
                UpdateStatus("后端客户端未就绪。");
                return;
            }

            PanelBootstrapResult result = await backendClient.SendPanelCommandAsync("return_to_current", reportErrors: false);
            if (result == null || !result.success)
            {
                UpdateStatus(string.IsNullOrWhiteSpace(result?.error) ? "回到当前对话失败。" : result.error);
                return;
            }

            ApplyPanelBootstrapToScene(result, true, false);
            UpdateStatus("已回到当前对话。");
        }

        public async Task<bool> ResumeConversationThreadAsync(string threadId)
        {
            if (backendClient == null)
            {
                UpdateStatus("后端客户端未就绪。");
                return false;
            }

            PanelBootstrapResult result = await backendClient.SendPanelCommandAsync(
                "resume_session",
                threadId: threadId,
                reportErrors: false);
            if (result == null || !result.success)
            {
                UpdateStatus(string.IsNullOrWhiteSpace(result?.error) ? "继续历史会话失败。" : result.error);
                return false;
            }

            ResetConversationPipelineStateForSessionSwitch();
            ApplyPanelBootstrapToScene(result, true, true);
            UpdateStatus("已切换到历史会话。");
            return true;
        }

        public async Task OpenControlSurfaceAsync(string panel, string section = null)
        {
            string normalizedPanel = string.IsNullOrWhiteSpace(panel) ? "conversation" : panel.Trim().ToLowerInvariant();
            string launchPanel = normalizedPanel;
            string launchSection = section;
            if (backendClient != null && backendClient.IsInitialized)
            {
                string command = normalizedPanel switch
                {
                    "history" => "open_history",
                    "tasks" => "open_tasks",
                    "settings" => "open_settings",
                    _ => "set_panel",
                };

                PanelBootstrapResult result = await backendClient.SendPanelCommandAsync(
                    command,
                    panel: normalizedPanel,
                    section: section,
                    reportErrors: false);
                if (result != null && result.success)
                {
                    ApplyPanelBootstrapToScene(result, false, false);
                    launchPanel = ResolveControlHostPanel(result);
                    launchSection = ResolveControlHostSection(result);
                }
            }

            bool launched = controlBridge.TryLaunchOrFocus(settings, launchPanel, launchSection);
            if (!launched)
            {
                if (!TryFocusInlineControlSurface(launchPanel, launchSection))
                {
                    UpdateStatus("控制台尚未安装或未找到可执行文件。");
                }
            }
        }

        public string CurrentStatusText => currentStatusText ?? string.Empty;

        public string CurrentConversationText => conversationLogBuilder.ToString();

        public string CurrentConversationPanelText => BuildConversationPanelText();

        public string CurrentSystemInfoText => currentSystemInfoText ?? string.Empty;

        public string CurrentConversationThreadId =>
            backendClient != null ? backendClient.ConversationThreadId : string.Empty;

        public string CurrentSessionMode =>
            !string.IsNullOrWhiteSpace(currentSessionModeOverride)
                ? currentSessionModeOverride
                : backendClient != null ? backendClient.CurrentSessionMode : SessionModes.Chat;

        public string CurrentSessionModeDisplayName => ResolveSessionModeDisplayName(CurrentSessionMode);

        public bool IsConversationShellVisible => showConversationShell;

        public bool IsConversationShellPinned => conversationShellPinned;

        public ChatModelOptionData[] AvailableChatModels =>
            backendClient != null ? backendClient.AvailableChatModels : Array.Empty<ChatModelOptionData>();

        public string CurrentChatModelId =>
            backendClient != null
                ? backendClient.GetSelectedChatModelOption()?.id ?? backendClient.SelectedChatModelId
                : string.Empty;

        public string CurrentChatModelDisplayName =>
            backendClient != null ? backendClient.SelectedChatModelName : string.Empty;

        public string PreferredCodeEditor =>
            backendClient != null ? backendClient.PreferredCodeEditor : PreferredCodeEditors.Auto;

        public string PreferredCodeEditorDisplayName =>
            backendClient != null ? backendClient.PreferredCodeEditorDisplayName : PreferredCodeEditors.ToDisplayName(PreferredCodeEditors.Auto);

        public CodeEditorOptionData[] AvailableCodeEditors =>
            backendClient != null ? backendClient.AvailableCodeEditors : Array.Empty<CodeEditorOptionData>();

        public bool DirectFileGenerationEnabled =>
            backendClient == null || backendClient.DirectFileGenerationEnabled;

        public bool AllowOverwriteExistingFilesDirectly =>
            backendClient != null && backendClient.AllowOverwriteExistingFilesDirectly;

        public bool AllowMultiFileGenerationDirectly =>
            backendClient != null && backendClient.AllowMultiFileGenerationDirectly;

        public string RuntimeDiagnosticLogPath => RuntimeDiagnosticLog.LogFilePath;

        private void RefreshShellPanelNow()
        {
            conversationShellPanel?.RefreshNow();
        }

        private string BuildConversationPanelText()
        {
            if (conversationEntries.Count == 0)
            {
                return StripConversationColorTagsForShellPanel(conversationLogBuilder.ToString()).Trim();
            }

            StringBuilder builder = new StringBuilder();
            for (int index = 0; index < conversationEntries.Count; index++)
            {
                if (builder.Length > 0)
                {
                    builder.Append("\n\n");
                }

                builder.Append(StripConversationColorTagsForShellPanel(conversationEntries[index]));
            }

            return builder.ToString().Trim();
        }

        private static string StripConversationColorTagsForShellPanel(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            return ConversationColorTagPattern.Replace(text, string.Empty);
        }

        private static string ResolveConversationInputSourceLabel(ConversationTurnRequest turn)
        {
            if (turn == null || string.IsNullOrWhiteSpace(turn.Source))
            {
                return string.Empty;
            }

            return string.Equals(turn.Source, ConversationInputSourceVoice, StringComparison.OrdinalIgnoreCase)
                ? "[语音]"
                : string.Equals(turn.Source, ConversationInputSourceTyped, StringComparison.OrdinalIgnoreCase)
                    ? "[键入]"
                    : string.Empty;
        }

        public string[] AvailableMicrophoneDevices =>
            backendClient != null ? backendClient.AvailableMicrophoneDevices : Array.Empty<string>();

        public string CurrentMicrophoneDeviceName =>
            backendClient != null ? backendClient.CurrentMicrophoneDeviceName : string.Empty;

        public string CurrentMicrophoneDisplayName =>
            backendClient != null ? backendClient.CurrentMicrophoneDisplayName : "未检测到麦克风";

        public bool UsesDefaultMicrophoneSelection =>
            backendClient == null || !backendClient.HasPreferredMicrophoneSelection;

        public string PreferredMicrophoneDeviceName =>
            backendClient != null ? backendClient.PreferredMicrophoneDeviceName : string.Empty;

        public bool CanSwitchChatModels => backendClient != null;
        public bool CanRefreshChatModels => backendClient != null && backendClient.IsInitialized;
        public bool IsBackendInitialized => backendClient != null && backendClient.IsInitialized;

        public bool CanSwitchMicrophones => backendClient != null && !backendClient.IsRecording;

        public bool CanSwitchPreferredCodeEditor => backendClient != null;

        public bool CanConfigureFileGenerationPermissions => backendClient != null;

        public bool CanBrowseConversationHistory => backendClient != null && backendClient.IsInitialized;

        public bool CanTriggerInitialize =>
            backendClient != null &&
            !backendClient.IsInitialized &&
            !backendClient.IsRecording;

        public bool CanTriggerRecord =>
            backendClient != null &&
            (backendClient.IsRecording || backendClient.IsInitialized || !isProcessing);

        public bool IsRecordingActive => backendClient != null && backendClient.IsRecording;

        public bool IsRetryRecordingPending => retryableSpeechErrorPending;

        public bool CanAcceptVoiceInputWhileBusy =>
            backendClient != null &&
            backendClient.IsInitialized &&
            !backendClient.IsRecording &&
            !isWakeWordFollowUpRecordingActive &&
            isProcessing &&
            !IsAssistantSpeechPresentationLive();

        public bool CanAcceptVoiceInputDuringReply =>
            CanAcceptVoiceInputWhileBusy &&
            HasAssistantReplyActivityForVoiceInput();

        public bool ShouldRestrictWakeWordToLocalKeywordOnly =>
            backendClient != null &&
            backendClient.IsRecording;

        public bool IsBusyForWakeWord =>
            isProcessing ||
            (backendClient != null && backendClient.IsRecording) ||
            (textSpeechPresenter != null && textSpeechPresenter.IsPresenting);

        private bool IsAssistantSpeechPresentationLive()
        {
            return isAssistantPresentationActive ||
                   (textSpeechPresenter != null && textSpeechPresenter.IsPresenting);
        }

        private bool HasAssistantReplyActivityForVoiceInput()
        {
            return IsAssistantSpeechPresentationLive() ||
                   isConversationTurnProcessorRunning ||
                   activeConversationTurnCount > 0 ||
                   completedConversationTurnResults.Count > 0 ||
                   pendingAssistantReplies.Count > 0;
        }

        private string ResolveActiveConversationThreadId()
        {
            return backendClient != null ? backendClient.ConversationThreadId : string.Empty;
        }

        private ConversationHistoryResult CreateHistoryErrorResult(string error)
        {
            return new ConversationHistoryResult
            {
                success = false,
                error = string.IsNullOrWhiteSpace(error) ? "历史记录暂不可用。" : error,
                sessions = Array.Empty<ConversationSessionSummary>(),
                messages = Array.Empty<ConversationHistoryMessage>(),
            };
        }

        private sealed class ConversationTurnRequest
        {
            public ConversationTurnRequest(
                int displayId,
                string command,
                string threadId,
                int generation,
                string source,
                string displayText)
            {
                DisplayId = displayId;
                Command = string.IsNullOrWhiteSpace(command) ? string.Empty : command.Trim();
                ThreadId = string.IsNullOrWhiteSpace(threadId) ? string.Empty : threadId.Trim();
                Generation = generation;
                Source = string.IsNullOrWhiteSpace(source) ? ConversationInputSourceTyped : source.Trim();
                DisplayText = string.IsNullOrWhiteSpace(displayText) ? string.Empty : displayText.Trim();
            }

            public int DisplayId { get; }
            public string Command { get; }
            public string ThreadId { get; }
            public int Generation { get; }
            public string Source { get; }
            public string DisplayText { get; }
        }

        private sealed class ConversationTurnResult
        {
            public ConversationTurnResult(ConversationTurnRequest turn, AssistantReply reply, string errorText)
            {
                Turn = turn;
                Reply = reply;
                ErrorText = string.IsNullOrWhiteSpace(errorText) ? string.Empty : errorText.Trim();
            }

            public ConversationTurnRequest Turn { get; }
            public AssistantReply Reply { get; }
            public string ErrorText { get; }
        }

        private bool RegisterSingleton()
        {
            if (instance == null)
            {
                instance = this;
                return true;
            }

            if (instance == this)
            {
                return true;
            }

            if (GetPriorityScore() > instance.GetPriorityScore())
            {
                Destroy(instance);
                instance = this;
                return true;
            }

            Destroy(this);
            return false;
        }

        private int GetPriorityScore()
        {
            int score = 0;
            if (backendClient != null) score += 1;
            if (characterAnimator != null) score += 1;
            if (transform.GetComponentInParent<Canvas>() != null) score += 3;
            return score;
        }

        private int GetBackendScore(BackendClient candidate)
        {
            int score = 0;
            if (candidate == null)
            {
                return score;
            }

            if (candidate.gameObject.name.IndexOf("Backend", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                score += 3;
            }

            if (candidate.transform.parent == null)
            {
                score += 2;
            }

            if (!string.IsNullOrWhiteSpace(candidate.ServerUrl))
            {
                score += 1;
            }

            return score;
        }

        private void RequestInitialization(string status)
        {
            if (backendClient == null)
            {
                return;
            }

            UpdateStatus(status);
            backendClient.Initialize();
        }

        private void OnDestroy()
        {
            if (backendClient != null)
            {
                backendClient.OnSpeechRecognized -= OnSpeechRecognized;
                backendClient.OnAssistantReply -= OnAssistantReply;
                backendClient.OnCommandExecuted -= OnCommandExecuted;
                backendClient.OnError -= OnError;
                backendClient.OnInitialized -= OnInitialized;
            }

            if (interactionController != null)
            {
                interactionController.HoverChanged -= OnPetHoverChanged;
                interactionController.SingleClicked -= OnPetSingleClicked;
                interactionController.DoubleClicked -= OnPetDoubleClicked;
            }

            if (textSpeechPresenter != null)
            {
                textSpeechPresenter.SpeechStarted -= OnSpeechPresentationStarted;
                textSpeechPresenter.SpeechFinished -= OnSpeechPresentationFinished;
            }

            if (instance == this)
            {
                instance = null;
            }
        }
    }
}

