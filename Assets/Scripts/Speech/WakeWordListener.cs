using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
#if (UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN) && !UNITY_WEBGL
using UnityEngine.Windows.Speech;
#endif
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace DesktopAI
{
    public class WakeWordListener : MonoBehaviour
    {
        private static readonly HashSet<WakeWordListener> ActiveListeners = new HashSet<WakeWordListener>();
#if UNITY_EDITOR
        private static bool editorCleanupHooksRegistered;
#endif
        private const float MonitoringRestartSettleSeconds = 0.65f;
        private const float MonitoringInitialStartupDelaySeconds = 1.2f;
        private const float MonitoringStartRetryDelaySeconds = 0.35f;
        private const int MonitoringStartRetryPasses = 2;
        private const float MonitoringDeviceFailureCooldownSeconds = 8f;
        private const float MonitoringOutputRecoveryCooldownSeconds = 6f;
        private const float MonitoringOutputRecoverySuccessSettleSeconds = 2.2f;
        private const float MonitoringOutputRecoveryEscalationWindowSeconds = 18f;
        private const float MonitoringOutputRecoverySuccessEscalationStepSeconds = 1.2f;
        private const float MonitoringOutputRecoveryFailureEscalationStepSeconds = 2.4f;
        private const float MonitoringOutputRecoveryMaxCooldownSeconds = 18f;
        private const float LocalKeywordVerificationWindowSeconds = 0.52f;
        private const float LocalKeywordVerificationMinRms = 0.0021f;
        private const float LocalKeywordVerificationMinPeak = 0.02f;
        private const float PostWakeRepeatShortKeywordGraceSeconds = 3.2f;
        private const float PostWakeRepeatShortKeywordMinRms = 0.00155f;
        private const float PostWakeRepeatShortKeywordMinPeak = 0.0084f;
        private const float PostWakeRepeatShortKeywordMinPeakToRmsRatio = 3.75f;
        private const float ExactShortLocalKeywordRelaxedMinRms = 0.001f;
        private const float ExactShortLocalKeywordRelaxedMinPeak = 0.0072f;
        private const float ExactShortLocalKeywordRelaxedRmsMultiplier = 0.64f;
        private const float ExactShortLocalKeywordRelaxedPeakMultiplier = 4.0f;
        private const float ExactShortLocalKeywordMinPeakToRmsRatio = 4.35f;
        private const float ExactShortLocalKeywordFlatAmbientRescueMinRms = 0.0016f;
        private const float ExactShortLocalKeywordFlatAmbientRescueMinPeak = 0.0215f;
        private const float ExactShortLocalKeywordFlatAmbientRescueMinPeakToRmsRatio = 3.95f;
        private const float ExactShortLocalKeywordBorderlinePeakTolerance = 0.0016f;
        private const float ExactShortLocalKeywordBorderlineMinPeakToRmsRatio = 3.72f;
        private const float ExactShortLocalKeywordNearThresholdMinPeakToRmsRatio = 3.6f;
        private const float ExactShortLocalKeywordNearThresholdPeakTolerance = 0.0012f;
        private const float ExactShortLocalKeywordStrongLevelModerateBurstMinRms = 0.0034f;
        private const float ExactShortLocalKeywordStrongLevelModerateBurstMinPeak = 0.013f;
        private const float ExactShortLocalKeywordStrongLevelModerateBurstMinPeakToRmsRatio = 3.3f;
        private const float ExactShortLocalKeywordFocusedNearFieldMinRms = 0.0027f;
        private const float ExactShortLocalKeywordFocusedNearFieldMinPeak = 0.0112f;
        private const float ExactShortLocalKeywordFocusedNearFieldMinPeakToRmsRatio = 3.72f;
        private const int ExactShortLocalKeywordFocusedNearFieldCompactMinActiveFrameCount = 3;
        private const float ExactShortLocalKeywordFocusedNearFieldCompactMinActiveFrameFraction = 0.14f;
        private const float ExactShortLocalKeywordNearFieldSignatureMinRms = 0.0025f;
        private const float ExactShortLocalKeywordNearFieldSignatureMinPeak = 0.0155f;
        private const float ExactShortLocalKeywordNearFieldSignatureMinPeakToRmsRatio = 3.55f;
        private const float ExactShortLocalKeywordNearFieldSignatureMinBurstRatio = 2.55f;
        private const float ExactShortLocalKeywordNearFieldSignatureMaxActiveFrameFraction = 0.54f;
        private const float ExactShortLocalKeywordNearFieldSignatureMaxActiveSpanFraction = 0.62f;
        private const float ExactShortLocalKeywordNearFieldSignatureMinTopFrameEnergyFraction = 0.3f;
        private const float ReplyBargeInExactShortLocalKeywordRescueMinRms = 0.00225f;
        private const float ReplyBargeInExactShortLocalKeywordRescueMinPeak = 0.0105f;
        private const float ReplyBargeInExactShortLocalKeywordRescueMinPeakToRmsRatio = 3.42f;
        private const float RejectedExactShortLocalKeywordRemoteSupportWindowSeconds = 0.72f;
        private const float RejectedExactShortLocalKeywordRemoteSupportMinRms = 0.0026f;
        private const float RejectedExactShortLocalKeywordRemoteSupportMinPeak = 0.011f;
        private const float RejectedExactShortLocalKeywordRemoteSupportMinPeakToRmsRatio = 3.55f;
        private const float AdaptiveLowLevelShortLocalKeywordNoiseFloorWindowSeconds = 2.4f;
        private const float AdaptiveLowLevelShortLocalKeywordMinHistorySeconds = 0.18f;
        private const float AdaptiveLowLevelShortLocalKeywordMinRms = 0.00032f;
        private const float AdaptiveLowLevelShortLocalKeywordMinPeak = 0.0029f;
        private const float AdaptiveLowLevelShortLocalKeywordMinPeakAboveNoiseFloor = 0.00115f;
        private const float AdaptiveLowLevelShortLocalKeywordNoiseFloorRmsMultiplier = 2.25f;
        private const float AdaptiveLowLevelShortLocalKeywordNoiseFloorPeakMultiplier = 2.7f;
        private const float AdaptiveLowLevelShortLocalKeywordSpeechLikeMinPeakToRmsRatio = 3.9f;
        private const float AdaptiveLowLevelShortLocalKeywordMinPeakToRmsRatio = 4.2f;
        private const float UltraLowCloseTalkShortLocalKeywordNoiseFloorWindowSeconds = 0.55f;
        private const float UltraLowCloseTalkShortLocalKeywordMaxThresholdScale = 0.78f;
        private const float UltraLowCloseTalkShortLocalKeywordMinRms = 0.00028f;
        private const float UltraLowCloseTalkShortLocalKeywordMinPeak = 0.001f;
        private const float UltraLowCloseTalkShortLocalKeywordMinPeakAboveNoiseFloor = 0.00035f;
        private const float UltraLowCloseTalkShortLocalKeywordMinPeakToRmsRatio = 3.65f;
        private const float UltraLowCloseTalkShortLocalKeywordNoHistoryMaxThresholdScale = 0.7f;
        private const float UltraLowCloseTalkShortLocalKeywordNoHistoryMinRms = 0.0002f;
        private const float UltraLowCloseTalkShortLocalKeywordNoHistoryMinPeak = 0.00085f;
        private const float UltraLowCloseTalkShortLocalKeywordNoHistoryMinPeakToRmsRatio = 4.0f;
        private const float ReplyBargeInLocalKeywordVerificationMinRms = 0.0035f;
        private const float ReplyBargeInLocalKeywordVerificationMinPeak = 0.022f;
        private const float ReplyBargeInDuplicateTriggerSuppressionSeconds = 0.6f;
        private const float BusyDuplicateTriggerSuppressionSeconds = 0.8f;
        private const float AmbiguousWakeAliasVerificationMinRms = 0.0036f;
        private const float AmbiguousWakeAliasVerificationMinPeak = 0.031f;
        private const float ShortWakeTranscriptVerificationMinRms = 0.00125f;
        private const float ShortWakeTranscriptVerificationMinPeak = 0.0095f;
        private const float IgnoredLocalKeywordBackoffSeconds = 0.2f;
        private const float ExactShortLocalKeywordBriefBackoffBypassMaxRemainingSeconds = 0.55f;
        private const float IgnoredWakeTranscriptBackoffSeconds = 0.55f;
        private const float IgnoredExactShortWakeTranscriptBackoffSeconds = 0.3f;
        private const float EmptyWakeTranscriptBackoffSeconds = 0.45f;
        private const float WakeSnippetMinTrailingSilenceSeconds = 0.06f;
        private const float WakeSnippetMaxTrailingSilenceSeconds = 0.62f;
        private const float WakeSnippetMaxSegmentSeconds = 1.35f;
        private const float LocalKeywordActiveWakeSnippetListenWindowSeconds = 0.82f;
        private const float LocalKeywordActiveWakeSnippetLeadPaddingSeconds = 0.1f;
        private const float LocalKeywordActiveWakeSnippetTailPaddingSeconds = 0.12f;
        private const float LocalKeywordActiveWakeSnippetMaxSegmentSeconds = 0.98f;
        private const float WakeSnippetFlatAmbientMaxBurstRatio = 1.75f;
        private const float WakeSnippetFlatAmbientMinStrongFrameFraction = 0.68f;
        private const float ContinuousFallbackPollIntervalWhenLocalKeywordActiveSeconds = 0.28f;
        private const int WakeTranscriptMaxVisibleChars = 18;
        private const int WakeTranscriptMaxPairHits = 2;
        private const float RemoteWakeRecognitionMinPeakToRmsRatio = 3.45f;
        private const float RemoteWakeRecognitionLocalKeywordActiveMinSnippetSeconds = 0.22f;
        private const float RemoteWakeRecognitionLocalKeywordActiveMinRms = 0.00105f;
        private const float RemoteWakeRecognitionLocalKeywordActiveMinPeak = 0.0088f;
        private const float RemoteWakeRecognitionLocalKeywordActiveMinPeakToRmsRatio = 4.05f;
        private const float RemoteWakeRecognitionLocalKeywordActivePhraseMinDurationSeconds = 0.42f;
        private const float RemoteWakeRecognitionLocalKeywordActivePhraseMinPeakToRmsRatio = 3.58f;
        private const int RemoteWakeRecognitionLocalKeywordActivePhraseMinActiveFrameCount = 7;
        private const float RemoteWakeRecognitionLocalKeywordActivePhraseMinActiveFrameFraction = 0.22f;
        private const int RemoteWakeRecognitionLocalKeywordActiveShortMinActiveFrameCount = 4;
        private const float RemoteWakeRecognitionLocalKeywordActiveShortMinActiveFrameFraction = 0.18f;
        private const float RemoteWakeRecognitionShortRescueMinRms = 0.0021f;
        private const float RemoteWakeRecognitionShortRescueMinPeak = 0.018f;
        private const float RemoteWakeRecognitionShortRescueMinPeakToRmsRatio = 4.45f;
        private const float RemoteWakeRecognitionShortRescuePreferredLanguageMinRms = 0.0032f;
        private const float RemoteWakeRecognitionShortRescuePreferredLanguageMinPeak = 0.0375f;
        private const float RemoteWakeRecognitionShortRescuePreferredLanguageMinPeakToRmsRatio = 4.75f;
        private const float RemoteWakeRecognitionExactShortFrontHeavyRescueMinRms = 0.0024f;
        private const float RemoteWakeRecognitionExactShortFrontHeavyRescueMinPeak = 0.028f;
        private const float RemoteWakeRecognitionExactShortFrontHeavyRescueMinPeakToRmsRatio = 3.92f;
        private const float RemoteWakeRecognitionExactShortFrontHeavyRescueMinTrailingEnergyFraction = 0.16f;
        private const float RemoteWakeRecognitionExactShortFrontHeavyRescueMinLeadingToTrailingEnergyRatio = 1.16f;
        private const float RemoteWakeRecognitionExactShortFrontHeavyRescueMaxPeakFrameFraction = 0.68f;
        private const float RemoteWakeRecognitionExactShortCompactRescueMinRms = 0.0019f;
        private const float RemoteWakeRecognitionExactShortCompactRescueMinPeak = 0.0148f;
        private const float RemoteWakeRecognitionExactShortCompactRescueMinPeakToRmsRatio = 3.3f;
        private const float AmbiguousExactShortLocalKeywordMediumConfidenceMinRms = 0.0061f;
        private const float AmbiguousExactShortLocalKeywordMediumConfidenceMinPeak = 0.038f;
        private const float AmbiguousExactShortLocalKeywordMediumConfidenceMinPeakToRmsRatio = 6.05f;

        private static readonly string[] PreferredShortWakeWordAliases =
        {
            "爱丽",
            "爱莉",
            "艾丽",
            "艾莉",
            "阿丽",
            "阿莉",
        };

        private static readonly string[] DefaultWakeWordAliases =
        {
            "爱莉", "爱丽", "爱里", "爱利", "爱力", "爱俐",
            "爱你", "爱尼", "爱妮", "爱泥", "爱黎",
            "爱琳", "爱玲", "爱灵", "爱零", "爱林",
            "艾莉", "艾丽", "艾利", "艾里", "艾力", "艾俐",
            "艾你", "艾尼", "艾妮", "艾泥", "艾黎",
            "艾琳", "艾玲", "艾灵", "艾零", "艾林",
            "哎莉", "哎丽", "哎利", "哎里", "哎力", "哎俐",
            "哎你", "哎尼", "哎妮",
            "诶莉", "诶丽", "诶利", "诶里", "诶力", "诶俐",
            "诶你", "诶尼", "诶妮",
            "海莉", "海丽", "海利", "海里", "海黎",
            "埃莉", "埃丽", "埃利", "埃里",
            "爱莉希雅", "爱丽希雅", "爱利希雅", "爱里希雅",
            "艾莉希雅", "艾丽希雅", "艾利希雅", "艾里希雅",
            "哎莉希雅", "哎丽希雅",
            "爱莉西亚", "爱丽西亚", "爱利西亚", "爱里西亚",
            "艾莉西亚", "艾丽西亚", "艾利西亚", "艾里西亚",
            "爱莉西雅", "爱丽西雅", "艾莉西雅", "艾丽西雅",
        };

        private static readonly string[] DefaultWakeWordShortPhraseSuffixes =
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
            "能听见吗",
            "听得到吗",
            "听得见吗",
            "听见了吗",
            "在这里吗",
            "还在吗",
            "有空吗",
            "在干嘛",
            "在做什么",
        };

        private static readonly string[] LocalKeywordRecognizerShortPhraseSuffixes =
        {
            "在吗",
            "你在吗",
            "你好",
            "出来",
        };

        private static readonly string[] LocalKeywordRecognizerLeadInPhrases =
        {
            "喂",
            "欸",
            "嗨",
            "你好",
        };

        private static readonly string[] StrictLocalWakeWordAliases =
        {
            "爱莉",
            "爱丽",
            "艾莉",
            "艾丽",
            "爱莉希雅",
            "爱丽希雅",
            "艾莉希雅",
            "艾丽希雅",
            "爱莉西亚",
            "爱丽西亚",
            "艾莉西亚",
            "艾丽西亚",
        };

        private static readonly string[] RemoteTranscriptWakeWordAliases =
        {
            "阿丽",
            "阿莉",
            "阿里",
            "阿力",
        };

        private static readonly string[] WakeWordLeadInPhrases =
        {
            "我",
            "啊",
            "呀",
            "哎",
            "诶",
            "欸",
            "喂",
            "嗯",
            "唔",
            "嗨",
            "哈喽",
            "你好",
            "你好呀",
            "那个",
            "这个",
            "请问",
            "请你",
            "麻烦",
        };

        [Header("Wake Word")]
        [SerializeField] private bool listeningEnabled = true;
        [SerializeField] private string wakeWord = "爱莉";
        [SerializeField] private string[] wakeWordAliases =
        {
            "爱莉", "爱丽", "爱里", "爱利", "爱力", "爱俐",
            "爱你", "爱尼", "爱妮", "爱泥", "爱黎",
            "爱琳", "爱玲", "爱灵", "爱零", "爱林",
            "艾莉", "艾丽", "艾利", "艾里", "艾力", "艾俐",
            "艾你", "艾尼", "艾妮", "艾泥", "艾黎",
            "艾琳", "艾玲", "艾灵", "艾零", "艾林",
            "哎莉", "哎丽", "哎利", "哎里", "哎力", "哎俐",
            "哎你", "哎尼", "哎妮",
            "诶莉", "诶丽", "诶利", "诶里", "诶力", "诶俐",
            "诶你", "诶尼", "诶妮",
            "海莉", "海丽", "海利", "海里", "海黎",
            "埃莉", "埃丽", "埃利", "埃里",
            "爱莉希雅", "爱丽希雅", "爱利希雅", "爱里希雅",
            "艾莉希雅", "艾丽希雅", "艾利希雅", "艾里希雅",
            "爱莉西亚", "爱丽西亚", "爱利西亚", "爱里西亚",
            "艾莉西亚", "艾丽西亚", "艾利西亚", "艾里西亚",
            "爱莉西雅", "爱丽西雅", "艾莉西雅", "艾丽西雅",
        };
        [SerializeField] private float listenWindowSeconds = 0.82f;
        [SerializeField] private float pollIntervalSeconds = 0.05f;
        [SerializeField] private float commandWindowSeconds = 5f;
        [SerializeField] private float silenceThreshold = 0.0016f;
        [SerializeField] private float cooldownSeconds = 3f;
        [SerializeField] private int maxConcurrentTranscriptions = 1;
        [SerializeField] private float minimumSnippetAdvanceSeconds = 0.08f;
        [SerializeField] private float monitoringBufferSeconds = 6f;
        [SerializeField] private float duplicateTriggerSuppressionSeconds = 2f;

        [Header("References")]
        [SerializeField] private BackendClient backendClient;
        [SerializeField] private MainSceneController controller;

        private AppSettingsData appliedSettings;
        private CancellationTokenSource listeningCts;
        private bool loopRunning;
        private bool wakeWordTriggerInProgress;
        private bool wakeWordRecognitionInProgress;
        private int activeTranscriptionJobs;
        private int wakeRecognitionGeneration;
        private float nextListenAllowedAt;
        private string lastMicrophoneWarning;
        private AudioClip monitoringClip;
        private string monitoringDeviceName;
        private int monitoringSampleRate;
        private int monitoringLastPosition;
        private int monitoringLoopCount;
        private string lastRejectedExactShortLocalKeywordTranscript;
        private float lastRejectedExactShortLocalKeywordAt = -999f;
        private float lastRejectedExactShortLocalKeywordRms;
        private float lastRejectedExactShortLocalKeywordPeak;
        private int lastSnippetAbsoluteEndSample = -1;
        private float monitoringRestartNotBefore;
        private float monitoringOutputRecoveryBlockedUntil;
        private int monitoringOutputRecoveryIssueStreak;
        private float monitoringLastOutputRecoveryIssueAt = -999f;
        private float listeningSuspendedUntil;
        private string lastTriggeredWakeKey;
        private float lastTriggeredWakeAt;
        private float lastWakeCycleCompletedAt = -999f;
        private readonly Dictionary<string, float> monitoringDeviceBlockedUntil = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
#if (UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN) && !UNITY_WEBGL
        private KeywordRecognizer localKeywordRecognizer;
        private string[] localKeywordPhrases = Array.Empty<string>();
        private int lastLoggedSuspiciousLocalKeywordPhraseCount = -1;
#endif

        public void Configure(BackendClient client, MainSceneController sceneController, AppSettingsData settings)
        {
            backendClient = client;
            controller = sceneController;
            ApplySettings(settings);
            RefreshLoopState();
        }

        private void Start()
        {
            RefreshLoopState();
        }

        private void OnEnable()
        {
            RegisterActiveListener();
            RefreshLoopState();
        }

        private void OnDisable()
        {
            StopLoop();
            UnregisterActiveListener();
        }

        private void OnDestroy()
        {
            StopLoop();
            UnregisterActiveListener();
        }

        private void OnApplicationQuit()
        {
            StopLoop();
            UnregisterActiveListener();
        }

        private void ApplySettings(AppSettingsData settings)
        {
            if (settings?.wakeWord == null)
            {
                return;
            }

            appliedSettings = settings;
            listeningEnabled = settings.wakeWord.enabled;
            wakeWord = string.IsNullOrWhiteSpace(settings.wakeWord.keyword)
                ? "爱莉"
                : settings.wakeWord.keyword.Trim();

            wakeWordAliases = MergeWakeWordAliases(wakeWord, settings.wakeWord.aliases);

            float configuredListenWindow = settings.wakeWord.listenWindowSeconds > 0f ? settings.wakeWord.listenWindowSeconds : 1.25f;
            float configuredPollInterval = settings.wakeWord.pollIntervalSeconds > 0f ? settings.wakeWord.pollIntervalSeconds : 0.05f;

            listenWindowSeconds = Mathf.Clamp(Mathf.Max(configuredListenWindow, 0.78f), 0.78f, 4f);
            pollIntervalSeconds = Mathf.Clamp(configuredPollInterval, 0.04f, 2f);
            commandWindowSeconds = Mathf.Clamp(settings.wakeWord.commandWindowSeconds, 1.5f, 20f);
            silenceThreshold = AppSettingsLoader.ResolveWakeWordSilenceThreshold(
                appliedSettings,
                ResolveMicrophoneDevice(),
                settings.wakeWord.silenceThreshold > 0f ? settings.wakeWord.silenceThreshold : 0.0016f);
            cooldownSeconds = Mathf.Clamp(settings.wakeWord.cooldownSeconds, 0.5f, 10f);
            duplicateTriggerSuppressionSeconds = Mathf.Clamp(duplicateTriggerSuppressionSeconds, 0.75f, 3f);
            maxConcurrentTranscriptions = 1;
        }

        private void RefreshLoopState()
        {
            if (ShouldRunLoop())
            {
                StartLoop();
            }
            else
            {
                StopLoop();
            }
        }

        private void RegisterActiveListener()
        {
            ActiveListeners.Add(this);
#if UNITY_EDITOR
            RegisterEditorCleanupHooks();
#endif
        }

        private void UnregisterActiveListener()
        {
            ActiveListeners.Remove(this);
        }

        private void ForceStopForDomainReload()
        {
            try
            {
                StopLoop();
            }
            catch
            {
            }

            wakeWordTriggerInProgress = false;
            wakeWordRecognitionInProgress = false;
            activeTranscriptionJobs = 0;
            wakeRecognitionGeneration++;
            nextListenAllowedAt = 0f;
            listeningSuspendedUntil = 0f;
            lastWakeCycleCompletedAt = -999f;
        }

#if UNITY_EDITOR
        private static void RegisterEditorCleanupHooks()
        {
            if (editorCleanupHooksRegistered)
            {
                return;
            }

            AssemblyReloadEvents.beforeAssemblyReload += CleanupActiveListenersForEditorReload;
            EditorApplication.playModeStateChanged += OnEditorPlayModeStateChanged;
            editorCleanupHooksRegistered = true;
        }

        private static void OnEditorPlayModeStateChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.ExitingPlayMode || state == PlayModeStateChange.ExitingEditMode)
            {
                CleanupActiveListenersForEditorReload();
            }
        }

        private static void CleanupActiveListenersForEditorReload()
        {
            foreach (WakeWordListener listener in ActiveListeners.ToArray())
            {
                if (listener == null)
                {
                    continue;
                }

                listener.ForceStopForDomainReload();
            }

            ActiveListeners.Clear();
        }
#endif

        private bool ShouldRunLoop()
        {
            return isActiveAndEnabled &&
                   listeningEnabled &&
                   backendClient != null &&
                   controller != null;
        }

        private void StartLoop()
        {
            if (loopRunning)
            {
                return;
            }

            listeningCts?.Cancel();
            listeningCts?.Dispose();
            CancellationTokenSource cts = new CancellationTokenSource();
            listeningCts = cts;
            loopRunning = true;
            if (monitoringClip == null)
            {
                monitoringRestartNotBefore = Mathf.Max(
                    monitoringRestartNotBefore,
                    Time.unscaledTime + MonitoringInitialStartupDelaySeconds);
            }
#if (UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN) && !UNITY_WEBGL
            EnsureLocalKeywordRecognizerState();
#endif
            _ = ListenLoopAsync(cts);
        }

        private void StopLoop()
        {
            listeningCts?.Cancel();
            listeningCts?.Dispose();
            listeningCts = null;
            loopRunning = false;
            InvalidatePendingWakeRecognition();
            StopLocalKeywordRecognizer();
            StopMonitoringMicrophone();
        }

        private async Task ListenLoopAsync(CancellationTokenSource cts)
        {
            CancellationToken token = cts.Token;

            try
            {
                while (!token.IsCancellationRequested)
                {
                    EnsureLocalKeywordRecognizerState();

                    if (!CanListenNow())
                    {
                        if (!ShouldKeepMonitoringMicrophoneWarm())
                        {
                            StopMonitoringMicrophone();
                        }

                        await DelaySecondsAsync(0.25f, token);
                        continue;
                    }

                    if (!ShouldUseContinuousMonitoringFallback())
                    {
                        if (TryGetAvailableWakeWordMicrophone(out string deviceName, out _))
                        {
                            await EnsureMonitoringMicrophoneStartedAsync(deviceName, token);
                        }
                        else
                        {
                            StopMonitoringMicrophone();
                        }

                        await DelaySecondsAsync(GetContinuousMonitoringPollIntervalSeconds(), token);
                        continue;
                    }

                    byte[] wavData = await CaptureSnippetAsync(token);
                    if (token.IsCancellationRequested)
                    {
                        break;
                    }

                    if (wavData == null || wavData.Length == 0)
                    {
                        await DelaySecondsAsync(GetContinuousMonitoringPollIntervalSeconds(), token);
                        continue;
                    }

                    if (activeTranscriptionJobs >= Mathf.Max(1, maxConcurrentTranscriptions))
                    {
                        await DelaySecondsAsync(GetContinuousMonitoringPollIntervalSeconds(), token);
                        continue;
                    }

                    _ = ProcessCapturedSnippetAsync(wavData, token);
                    await DelaySecondsAsync(GetContinuousMonitoringPollIntervalSeconds(), token);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[WakeWord] Listener loop failed. {exception.Message}");
            }
            finally
            {
                if (ReferenceEquals(listeningCts, cts))
                {
                    loopRunning = false;
                }

                StopMonitoringMicrophone();
            }
        }

        private bool CanListenNow()
        {
            if (!listeningEnabled || backendClient == null || controller == null)
            {
                return false;
            }

            if (wakeWordTriggerInProgress)
            {
                return false;
            }

            if (wakeWordRecognitionInProgress)
            {
                return false;
            }

            if (Time.unscaledTime < listeningSuspendedUntil)
            {
                return false;
            }

            if (Time.unscaledTime < nextListenAllowedAt)
            {
                return false;
            }

            if (controller.IsBusyForWakeWord && !controller.CanAcceptVoiceInputWhileBusy)
            {
                return false;
            }

            if (IsMonitoringOutputRecoveryBlocked(out _))
            {
                ReportMicrophoneWarning("Unity 音频输出设备初始化失败，唤醒监听正在等待音频系统恢复。");
                return false;
            }

            if (!TryGetAvailableWakeWordMicrophone(out _, out string warning))
            {
                ReportMicrophoneWarning(warning);
                return false;
            }

            lastMicrophoneWarning = null;
            return true;
        }

        private bool ShouldKeepMonitoringMicrophoneWarm()
        {
            if (!loopRunning ||
                !listeningEnabled ||
                backendClient == null ||
                controller == null ||
                wakeWordTriggerInProgress ||
                (controller.IsBusyForWakeWord && !controller.CanAcceptVoiceInputWhileBusy))
            {
                return false;
            }

            if (!TryGetAvailableWakeWordMicrophone(out _, out _))
            {
                return false;
            }

            string activeMonitoringDeviceName = GetActiveMonitoringDeviceName();
            if (monitoringClip == null ||
                monitoringSampleRate <= 0 ||
                string.IsNullOrWhiteSpace(activeMonitoringDeviceName) ||
                !Microphone.IsRecording(activeMonitoringDeviceName))
            {
                return false;
            }

            return wakeWordRecognitionInProgress || Time.unscaledTime < nextListenAllowedAt;
        }

        private bool CanAcceptLocalKeywordNow()
        {
            return CanAcceptLocalKeywordNow(false, out _);
        }

        private bool CanAcceptLocalKeywordNow(out string rejectionReason)
        {
            return CanAcceptLocalKeywordNow(false, out rejectionReason);
        }

        private bool CanAcceptLocalKeywordNow(bool allowReplyBargeInBackoffBypass, out string rejectionReason)
        {
            return CanAcceptLocalKeywordNow(
                allowReplyBargeInBackoffBypass,
                false,
                out rejectionReason);
        }

        private bool CanAcceptLocalKeywordNow(
            bool allowReplyBargeInBackoffBypass,
            bool allowExactShortBriefBackoffBypass,
            out string rejectionReason)
        {
            rejectionReason = null;

            if (!listeningEnabled || backendClient == null || controller == null)
            {
                rejectionReason = "listener not fully initialized";
                return false;
            }

            if (wakeWordTriggerInProgress)
            {
                rejectionReason = "wake trigger already in progress";
                return false;
            }

            if (Time.unscaledTime < listeningSuspendedUntil)
            {
                rejectionReason = $"listening suspended for {listeningSuspendedUntil - Time.unscaledTime:F2}s";
                return false;
            }

            bool canBypassListenBackoffDuringReply =
                allowReplyBargeInBackoffBypass &&
                controller.CanAcceptVoiceInputDuringReply;
            bool canBypassListenBackoffForExactShortKeyword =
                allowExactShortBriefBackoffBypass &&
                Time.unscaledTime < nextListenAllowedAt;
            if (Time.unscaledTime < nextListenAllowedAt &&
                !canBypassListenBackoffDuringReply &&
                !canBypassListenBackoffForExactShortKeyword)
            {
                rejectionReason = $"listen backoff active for {nextListenAllowedAt - Time.unscaledTime:F2}s";
                return false;
            }

            if (controller.IsBusyForWakeWord && !controller.CanAcceptVoiceInputWhileBusy)
            {
                rejectionReason = "controller busy for wake word";
                return false;
            }

            if (!TryGetAvailableWakeWordMicrophone(out _, out string microphoneWarning))
            {
                rejectionReason = string.IsNullOrWhiteSpace(microphoneWarning)
                    ? "wake-word microphone unavailable"
                    : microphoneWarning;
                return false;
            }

            return true;
        }

        private bool TryGetAvailableWakeWordMicrophone(out string deviceName, out string warning)
        {
            deviceName = null;
            warning = null;

            string[] availableDevices = GetAvailableMicrophoneDevicesSafe();
            if (availableDevices.Length == 0)
            {
                string recoveryDetails = string.Empty;
                bool recoveredOutput = RuntimeAudioRecovery.TryRecoverOutputDevice("[WakeWord]", out recoveryDetails);
                if (recoveredOutput)
                {
                    availableDevices = GetAvailableMicrophoneDevicesSafe();
                }

                if (availableDevices.Length == 0)
                {
                    warning = string.IsNullOrWhiteSpace(recoveryDetails)
                        ? "No microphone found for wake-word listening"
                        : $"No microphone found for wake-word listening. {recoveryDetails}";
                    return false;
                }
            }

            deviceName = ResolveMicrophoneDevice(availableDevices);
            if (!string.IsNullOrWhiteSpace(deviceName))
            {
                return true;
            }

            if (availableDevices.Length > 0)
            {
                deviceName = availableDevices[0];
                return true;
            }

            warning = backendClient != null && backendClient.HasPreferredMicrophoneSelection
                ? $"Selected microphone unavailable for wake-word listening: {backendClient.CurrentMicrophoneDisplayName}"
                : "No microphone found for wake-word listening";
            return false;
        }

        public void SuspendListening(float seconds)
        {
            listeningSuspendedUntil = Mathf.Max(
                listeningSuspendedUntil,
                Time.unscaledTime + Mathf.Max(0.1f, seconds));
            InvalidatePendingWakeRecognition();
            StopLocalKeywordRecognizer();
            StopMonitoringMicrophone();
        }

        public void NotifyWakeWordCycleCompleted(float resumeDelaySeconds = 0.35f)
        {
            InvalidatePendingWakeRecognition();
            wakeWordTriggerInProgress = false;
            lastTriggeredWakeKey = null;
            lastTriggeredWakeAt = -999f;
            lastWakeCycleCompletedAt = Time.unscaledTime;
            listeningSuspendedUntil = Time.unscaledTime;
            nextListenAllowedAt = Time.unscaledTime + Mathf.Max(0.1f, resumeDelaySeconds);
            StopMonitoringMicrophone();

            if (!ShouldRunLoop())
            {
                StopLoop();
                return;
            }

            if (!loopRunning)
            {
                StartLoop();
                return;
            }

#if (UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN) && !UNITY_WEBGL
            EnsureLocalKeywordRecognizerState();
#endif

            if (Application.isEditor || Debug.isDebugBuild)
            {
                Debug.Log("[WakeWord] Wake cycle completed. Listening resumed.");
            }
        }

        public bool TryBuildRecentMonitoringWav(
            float recentSeconds,
            float minimumSeconds,
            out byte[] wavData,
            out float durationSeconds,
            bool trimToRecentSpeech = false)
        {
            wavData = null;
            durationSeconds = 0f;

            if (recentSeconds <= 0f || minimumSeconds <= 0f || monitoringSampleRate <= 0)
            {
                return false;
            }

            if (!TryGetRecentMonitoringSamplesAllowingPartialHistory(
                    recentSeconds,
                    minimumSeconds,
                    out float[] monoSamples,
                    trimToRecentSpeech) ||
                monoSamples == null ||
                monoSamples.Length == 0)
            {
                return false;
            }

            durationSeconds = monoSamples.Length / (float)monitoringSampleRate;
            wavData = ConvertToWav(monoSamples, monitoringSampleRate);
            return wavData != null && wavData.Length > 44;
        }

        private string BuildWakeTriggerKey(string transcript, string commandText)
        {
            string normalizedTranscript = NormalizeWakeWordComparableText(transcript);
            string normalizedCommand = NormalizeWakeWordComparableText(commandText);
            return $"{normalizedTranscript}|{normalizedCommand}";
        }

        private bool ShouldSuppressDuplicateTrigger(string triggerKey)
        {
            if (string.IsNullOrWhiteSpace(triggerKey) || string.IsNullOrWhiteSpace(lastTriggeredWakeKey))
            {
                return false;
            }

            if (!string.Equals(triggerKey, lastTriggeredWakeKey, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            float suppressionSeconds = Mathf.Max(1f, duplicateTriggerSuppressionSeconds);
            if (controller != null && controller.CanAcceptVoiceInputWhileBusy)
            {
                suppressionSeconds = controller.CanAcceptVoiceInputDuringReply
                    ? Mathf.Min(suppressionSeconds, ReplyBargeInDuplicateTriggerSuppressionSeconds)
                    : Mathf.Min(suppressionSeconds, BusyDuplicateTriggerSuppressionSeconds);
            }

            return Time.unscaledTime - lastTriggeredWakeAt < suppressionSeconds;
        }

        private async Task<byte[]> CaptureSnippetAsync(CancellationToken token)
        {
            if (!TryGetAvailableWakeWordMicrophone(out string deviceName, out _))
            {
                return null;
            }

            try
            {
                bool monitoringReady = await EnsureMonitoringMicrophoneStartedAsync(deviceName, token);
                if (!monitoringReady || monitoringClip == null || monitoringSampleRate <= 0)
                {
                    ReportMicrophoneWarning($"Wake-word microphone did not become ready: {deviceName}");
                    return null;
                }

                string activeMonitoringDeviceName = GetActiveMonitoringDeviceName();
                if (string.IsNullOrWhiteSpace(activeMonitoringDeviceName))
                {
                    ReportMicrophoneWarning($"Wake-word microphone became ready without a resolved device name: {deviceName}");
                    return null;
                }

                float effectiveListenWindowSeconds = listenWindowSeconds;
                if (IsLocalKeywordRecognizerActive())
                {
                    effectiveListenWindowSeconds = Mathf.Max(
                        effectiveListenWindowSeconds,
                        LocalKeywordActiveWakeSnippetListenWindowSeconds);
                }

                int sampleFrames = Mathf.Clamp(
                    Mathf.RoundToInt(effectiveListenWindowSeconds * monitoringSampleRate),
                    1,
                    monitoringClip.samples);
                int minimumAdvanceFrames = Mathf.Max(
                    1,
                    Mathf.RoundToInt(Mathf.Max(minimumSnippetAdvanceSeconds, pollIntervalSeconds) * monitoringSampleRate));

                int currentPosition = Microphone.GetPosition(activeMonitoringDeviceName);
                if (currentPosition < 0)
                {
                    return null;
                }

                if (currentPosition < monitoringLastPosition)
                {
                    monitoringLoopCount++;
                }

                monitoringLastPosition = currentPosition;
                int absoluteEndSample = (monitoringLoopCount * monitoringClip.samples) + currentPosition;
                if (absoluteEndSample < sampleFrames)
                {
                    return null;
                }

                if (lastSnippetAbsoluteEndSample >= 0 &&
                    absoluteEndSample - lastSnippetAbsoluteEndSample < minimumAdvanceFrames)
                {
                    return null;
                }

                float[] monoSamples = ReadMonitoringMonoSamples(sampleFrames, absoluteEndSample);
                if (monoSamples == null || monoSamples.Length == 0)
                {
                    return null;
                }

                monoSamples = TrimWakeSnippetToRecentSpeech(monoSamples, monitoringSampleRate);
                if (monoSamples == null || monoSamples.Length == 0)
                {
                    return null;
                }

                float rms = ComputeRms(monoSamples);
                if (rms < GetActiveSilenceThreshold())
                {
                    return null;
                }

                if (LooksLikeFlatAmbientWakeAudio(monoSamples, monitoringSampleRate))
                {
                    return null;
                }

                float peak = ComputePeak(monoSamples);
                if (!ShouldSubmitSnippetForRemoteWakeRecognition(monoSamples, monitoringSampleRate, rms, peak))
                {
                    return null;
                }

                lastSnippetAbsoluteEndSample = absoluteEndSample;
                return ConvertToWav(monoSamples, monitoringSampleRate);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[WakeWord] Capture failed. {exception.Message}");
                return null;
            }
        }

        private async Task<bool> EnsureMonitoringMicrophoneStartedAsync(string deviceName, CancellationToken token)
        {
            if (IsMonitoringOutputRecoveryBlocked(out _))
            {
                ReportMicrophoneWarning("Unity 音频输出设备初始化失败，唤醒监听正在等待音频系统恢复。");
                return false;
            }

            if (monitoringClip != null &&
                !string.IsNullOrWhiteSpace(monitoringDeviceName) &&
                Microphone.IsRecording(monitoringDeviceName))
            {
                return true;
            }

            StopMonitoringMicrophone();

            float restartReadyAt = monitoringRestartNotBefore;
            if (Time.unscaledTime < restartReadyAt)
            {
                await DelaySecondsAsync(restartReadyAt - Time.unscaledTime, token);
            }

            int clipLengthSeconds = Mathf.Max(3, Mathf.CeilToInt(Mathf.Max(monitoringBufferSeconds, listenWindowSeconds + 2f)));
            string[] deviceCandidates = EnumerateMonitoringStartDeviceCandidates(deviceName);
            for (int deviceIndex = 0; deviceIndex < deviceCandidates.Length; deviceIndex++)
            {
                string candidateDeviceName = deviceCandidates[deviceIndex];
                bool hasAdditionalDeviceCandidates = deviceIndex < deviceCandidates.Length - 1;
                int[] sampleRateCandidates = backendClient != null
                    ? backendClient.GetWakeWordMonitoringSampleRateCandidates(candidateDeviceName)
                    : new[] { 16000 };

                for (int pass = 0; pass < MonitoringStartRetryPasses; pass++)
                {
                    bool encounteredImmediateStartFailure = false;
                    for (int index = 0; index < sampleRateCandidates.Length; index++)
                    {
                        int sampleRate = sampleRateCandidates[index] > 0 ? sampleRateCandidates[index] : 16000;
                        AudioClip attemptClip = null;

                        try
                        {
                            attemptClip = Microphone.Start(candidateDeviceName, true, clipLengthSeconds, sampleRate);
                            if (attemptClip == null)
                            {
                                string recoveryDetails = string.Empty;
                                int recoveryMicrophoneDeviceCount = RuntimeAudioRecovery.GetAvailableMicrophoneDeviceCount();
                                bool shouldAttemptOutputRecovery =
                                    ShouldAttemptOutputRecoveryAfterMonitoringStartFailure(recoveryMicrophoneDeviceCount);
                                bool recoveredOutput = false;
                                if (shouldAttemptOutputRecovery)
                                {
                                    recoveredOutput =
                                        RuntimeAudioRecovery.TryRecoverOutputDevice("[WakeWord]", out recoveryDetails);
                                    recoveryMicrophoneDeviceCount = RuntimeAudioRecovery.GetAvailableMicrophoneDeviceCount();
                                }
                                else
                                {
                                    recoveryDetails =
                                        $"Microphone enumeration is currently unavailable. {RuntimeAudioRecovery.DescribeAudioState()}";
                                }

                                if (recoveredOutput || recoveryMicrophoneDeviceCount <= 0 || RuntimeAudioRecovery.IsOutputDeviceInitializationFailure(recoveryDetails))
                                {
                                    bool canTryAdditionalDevicesAfterRecovery =
                                        CanTryAdditionalMonitoringDevicesAfterOutputRecovery(
                                            hasAdditionalDeviceCandidates,
                                            recoveryMicrophoneDeviceCount);
                                    ArmMonitoringOutputRecoveryCooldown(recoveredOutput, recoveryDetails);
                                    BlockMonitoringDevice(candidateDeviceName, $"output recovery on start at {sampleRate}Hz");
                                    Debug.LogWarning(
                                        $"[WakeWord] Monitoring microphone returned null on start. Device={candidateDeviceName}, " +
                                        $"sampleRate={sampleRate}Hz. " +
                                        (canTryAdditionalDevicesAfterRecovery
                                            ? "Trying the next available microphone after Unity audio recovery. "
                                            : "Waiting for Unity audio recovery before the next monitoring attempt. ") +
                                        recoveryDetails);
                                    monitoringRestartNotBefore = Mathf.Max(
                                        monitoringRestartNotBefore,
                                        Time.unscaledTime + MonitoringRestartSettleSeconds);
                                    if (canTryAdditionalDevicesAfterRecovery)
                                    {
                                        encounteredImmediateStartFailure = true;
                                        break;
                                    }

                                    return false;
                                }

                                break;
                            }

                            bool microphoneReady = await WaitForMicrophoneReadyAsync(candidateDeviceName, token);
                            if (!microphoneReady)
                            {
                                Debug.LogWarning(
                                    $"[WakeWord] Microphone start timed out. Device={candidateDeviceName}, sampleRate={sampleRate}Hz");
                                BlockMonitoringDevice(candidateDeviceName, $"start timeout at {sampleRate}Hz");
                                TryStopMicrophone(candidateDeviceName);
                                Destroy(attemptClip);

                                monitoringRestartNotBefore = Mathf.Max(
                                    monitoringRestartNotBefore,
                                    Time.unscaledTime + MonitoringStartRetryDelaySeconds);
                                break;
                            }

                            monitoringClip = attemptClip;
                            monitoringDeviceName = candidateDeviceName;
                            monitoringSampleRate = sampleRate;
                            monitoringLastPosition = Microphone.GetPosition(candidateDeviceName);
                            monitoringLoopCount = 0;
                            lastSnippetAbsoluteEndSample = -1;
                            monitoringRestartNotBefore = Time.unscaledTime;
                            monitoringOutputRecoveryBlockedUntil = 0f;
                            monitoringOutputRecoveryIssueStreak = 0;
                            monitoringLastOutputRecoveryIssueAt = -999f;
                            ClearMonitoringDeviceBlock(candidateDeviceName);
                            if (!string.Equals(candidateDeviceName, deviceName, StringComparison.OrdinalIgnoreCase))
                            {
                                Debug.LogWarning(
                                    $"[WakeWord] Preferred microphone '{deviceName}' was unavailable for monitoring. Falling back to '{candidateDeviceName}'.");
                            }
                            return true;
                        }
                        catch (OperationCanceledException)
                        {
                            if (attemptClip != null)
                            {
                                TryStopMicrophone(candidateDeviceName);
                                Destroy(attemptClip);
                            }
                            throw;
                        }
                        catch (Exception exception)
                        {
                            string recoveryDetails = string.Empty;
                            int recoveryMicrophoneDeviceCount = RuntimeAudioRecovery.GetAvailableMicrophoneDeviceCount();
                            bool outputDeviceInitializationFailure =
                                RuntimeAudioRecovery.IsOutputDeviceInitializationFailure(exception);
                            bool shouldAttemptOutputRecovery =
                                outputDeviceInitializationFailure &&
                                ShouldAttemptOutputRecoveryAfterMonitoringStartFailure(recoveryMicrophoneDeviceCount);
                            bool recoveredOutput = false;
                            if (shouldAttemptOutputRecovery)
                            {
                                recoveredOutput = RuntimeAudioRecovery.TryRecoverOutputDevice("[WakeWord]", out recoveryDetails);
                                recoveryMicrophoneDeviceCount = RuntimeAudioRecovery.GetAvailableMicrophoneDeviceCount();
                            }
                            else if (outputDeviceInitializationFailure && recoveryMicrophoneDeviceCount <= 0)
                            {
                                recoveryDetails =
                                    $"Microphone enumeration is currently unavailable. {RuntimeAudioRecovery.DescribeAudioState()}";
                            }
                            bool waitingForMicrophoneEnumeration =
                                outputDeviceInitializationFailure && recoveryMicrophoneDeviceCount <= 0;

                            if (outputDeviceInitializationFailure)
                            {
                                string recoverySummary = recoveredOutput || waitingForMicrophoneEnumeration
                                    ? recoveryDetails
                                    : exception.Message;
                                ArmMonitoringOutputRecoveryCooldown(recoveredOutput, recoverySummary);
                                BlockMonitoringDevice(candidateDeviceName, $"output recovery exception at {sampleRate}Hz: {exception.Message}");
                            }

                            if (!outputDeviceInitializationFailure)
                            {
                                BlockMonitoringDevice(candidateDeviceName, exception.Message);
                            }
                            Debug.LogWarning(
                                $"[WakeWord] Continuous microphone start failed. Device={candidateDeviceName}, sampleRate={sampleRate}Hz. {exception.Message}" +
                                ((recoveredOutput || waitingForMicrophoneEnumeration)
                                    ? (CanTryAdditionalMonitoringDevicesAfterOutputRecovery(
                                            hasAdditionalDeviceCandidates,
                                            recoveryMicrophoneDeviceCount)
                                        ? $" Trying the next available microphone after Unity audio recovery. {recoveryDetails}"
                                        : $" Waiting for microphone recovery before the next monitoring attempt. {recoveryDetails}")
                                    : string.Empty));
                            if (attemptClip != null)
                            {
                                TryStopMicrophone(candidateDeviceName);
                                Destroy(attemptClip);
                            }

                            monitoringRestartNotBefore = Mathf.Max(
                                monitoringRestartNotBefore,
                                Time.unscaledTime + MonitoringRestartSettleSeconds);

                            if (recoveredOutput || waitingForMicrophoneEnumeration)
                            {
                                if (CanTryAdditionalMonitoringDevicesAfterOutputRecovery(
                                        hasAdditionalDeviceCandidates,
                                        recoveryMicrophoneDeviceCount))
                                {
                                    encounteredImmediateStartFailure = true;
                                    break;
                                }

                                return false;
                            }

                            encounteredImmediateStartFailure = true;
                        }

                        if (encounteredImmediateStartFailure)
                        {
                            break;
                        }

                        await DelaySecondsAsync(MonitoringStartRetryDelaySeconds, token);
                    }

                    if (encounteredImmediateStartFailure)
                    {
                        break;
                    }
                }
            }

            return false;
        }

        private void ArmMonitoringOutputRecoveryCooldown(bool recoveredOutput, string details)
        {
            float now = Time.unscaledTime;
            if (now - monitoringLastOutputRecoveryIssueAt <= MonitoringOutputRecoveryEscalationWindowSeconds)
            {
                monitoringOutputRecoveryIssueStreak = Mathf.Clamp(monitoringOutputRecoveryIssueStreak + 1, 1, 8);
            }
            else
            {
                monitoringOutputRecoveryIssueStreak = 1;
            }

            monitoringLastOutputRecoveryIssueAt = now;

            float baseCooldownSeconds = recoveredOutput
                ? MonitoringOutputRecoverySuccessSettleSeconds
                : MonitoringOutputRecoveryCooldownSeconds;
            float escalationStepSeconds = recoveredOutput
                ? MonitoringOutputRecoverySuccessEscalationStepSeconds
                : MonitoringOutputRecoveryFailureEscalationStepSeconds;
            float cooldownSeconds = Mathf.Min(
                MonitoringOutputRecoveryMaxCooldownSeconds,
                baseCooldownSeconds + Mathf.Max(0, monitoringOutputRecoveryIssueStreak - 1) * escalationStepSeconds);

            monitoringOutputRecoveryBlockedUntil = Mathf.Max(
                monitoringOutputRecoveryBlockedUntil,
                now + cooldownSeconds);
            monitoringRestartNotBefore = Mathf.Max(
                monitoringRestartNotBefore,
                monitoringOutputRecoveryBlockedUntil);
            StopLocalKeywordRecognizer();

            if (Application.isEditor || Debug.isDebugBuild)
            {
                string suffix = string.IsNullOrWhiteSpace(details) ? string.Empty : $" {details}";
                Debug.LogWarning(
                    $"[WakeWord] Suspended continuous monitoring for {cooldownSeconds:F1}s after audio output recovery issue " +
                    $"(streak={monitoringOutputRecoveryIssueStreak}).{suffix}");
            }
        }

        private bool IsMonitoringOutputRecoveryBlocked(out float remainingSeconds)
        {
            remainingSeconds = Mathf.Max(0f, monitoringOutputRecoveryBlockedUntil - Time.unscaledTime);
            return remainingSeconds > 0f;
        }

        private string[] EnumerateMonitoringStartDeviceCandidates(string preferredDeviceName)
        {
            string[] distinctDevices = BuildMonitoringStartDeviceCandidates(
                backendClient != null ? backendClient.CurrentMicrophoneDeviceName : null,
                preferredDeviceName,
                GetAvailableMicrophoneDevicesSafe());

            if (distinctDevices.Length == 0)
            {
                return distinctDevices;
            }

            List<string> readyDevices = new List<string>();
            List<string> blockedDevices = new List<string>();
            for (int index = 0; index < distinctDevices.Length; index++)
            {
                string candidate = distinctDevices[index];
                if (IsMonitoringDeviceBlocked(candidate))
                {
                    blockedDevices.Add(candidate);
                }
                else
                {
                    readyDevices.Add(candidate);
                }
            }

            return readyDevices.Count > 0 ? readyDevices.ToArray() : blockedDevices.ToArray();
        }

        private static string[] BuildMonitoringStartDeviceCandidates(
            string backendDeviceName,
            string preferredDeviceName,
            string[] availableDevices)
        {
            if (availableDevices == null || availableDevices.Length == 0)
            {
                return Array.Empty<string>();
            }

            List<string> orderedDevices = new List<string>();

            void AddCandidate(string deviceName)
            {
                string matchedDevice = FindEnumeratedMicrophoneDevice(deviceName, availableDevices);
                if (!string.IsNullOrWhiteSpace(matchedDevice) &&
                    !orderedDevices.Any(existing => string.Equals(existing, matchedDevice, StringComparison.OrdinalIgnoreCase)))
                {
                    orderedDevices.Add(matchedDevice);
                }
            }

            AddCandidate(backendDeviceName);
            AddCandidate(preferredDeviceName);

            for (int index = 0; index < availableDevices.Length; index++)
            {
                AddCandidate(availableDevices[index]);
            }

            return orderedDevices.ToArray();
        }

        private static string FindEnumeratedMicrophoneDevice(string deviceName, string[] devices)
        {
            if (string.IsNullOrWhiteSpace(deviceName) || devices == null || devices.Length == 0)
            {
                return null;
            }

            string normalizedTarget = deviceName.Trim();
            for (int index = 0; index < devices.Length; index++)
            {
                string candidate = devices[index];
                if (!string.IsNullOrWhiteSpace(candidate) &&
                    string.Equals(candidate.Trim(), normalizedTarget, StringComparison.OrdinalIgnoreCase))
                {
                    return candidate;
                }
            }

            return null;
        }

        private float[] ReadMonitoringMonoSamples(int sampleFrames, int absoluteEndSample)
        {
            if (monitoringClip == null || sampleFrames <= 0)
            {
                return null;
            }

            int channels = Mathf.Max(1, monitoringClip.channels);
            int clipSampleFrames = monitoringClip.samples;
            if (clipSampleFrames <= 0 || sampleFrames > clipSampleFrames)
            {
                return null;
            }

            int startFrame = absoluteEndSample - sampleFrames;
            int wrappedStartFrame = ((startFrame % clipSampleFrames) + clipSampleFrames) % clipSampleFrames;
            float[] interleavedSamples = new float[sampleFrames * channels];

            if (wrappedStartFrame + sampleFrames <= clipSampleFrames)
            {
                monitoringClip.GetData(interleavedSamples, wrappedStartFrame);
            }
            else
            {
                int firstFrameCount = clipSampleFrames - wrappedStartFrame;
                int secondFrameCount = sampleFrames - firstFrameCount;
                float[] firstPart = new float[firstFrameCount * channels];
                float[] secondPart = new float[secondFrameCount * channels];
                monitoringClip.GetData(firstPart, wrappedStartFrame);
                monitoringClip.GetData(secondPart, 0);
                Array.Copy(firstPart, 0, interleavedSamples, 0, firstPart.Length);
                Array.Copy(secondPart, 0, interleavedSamples, firstPart.Length, secondPart.Length);
            }

            if (channels == 1)
            {
                return interleavedSamples;
            }

            float[] monoSamples = new float[sampleFrames];
            for (int frame = 0; frame < sampleFrames; frame++)
            {
                float sum = 0f;
                int offset = frame * channels;
                for (int channel = 0; channel < channels; channel++)
                {
                    sum += interleavedSamples[offset + channel];
                }

                monoSamples[frame] = sum / channels;
            }

            return monoSamples;
        }

        private async Task<bool> WaitForMicrophoneReadyAsync(string deviceName, CancellationToken token)
        {
            float timeoutSeconds = backendClient != null ? backendClient.MicrophoneStartTimeoutSeconds : 3f;
            float deadline = Time.realtimeSinceStartup + Mathf.Max(0.5f, timeoutSeconds);
            while (Time.realtimeSinceStartup < deadline)
            {
                token.ThrowIfCancellationRequested();

                if (Microphone.GetPosition(deviceName) > 0)
                {
                    return true;
                }

                await Task.Delay(10, token);
            }

            return false;
        }

        private int GetRecordedSampleCount(string deviceName, AudioClip clip)
        {
            if (clip == null)
            {
                return 0;
            }

            int microphonePosition = Microphone.GetPosition(deviceName);
            if (microphonePosition > 0)
            {
                return Mathf.Min(microphonePosition, clip.samples);
            }

            return clip.samples;
        }

        private float[] ExtractMonoSamples(AudioClip clip, int sampleFrames)
        {
            if (clip == null || sampleFrames <= 0)
            {
                return null;
            }

            int channels = Mathf.Max(1, clip.channels);
            int frameCount = Mathf.Clamp(sampleFrames, 1, clip.samples);
            float[] interleavedSamples = new float[frameCount * channels];
            clip.GetData(interleavedSamples, 0);

            if (channels == 1)
            {
                return interleavedSamples;
            }

            float[] monoSamples = new float[frameCount];
            for (int frame = 0; frame < frameCount; frame++)
            {
                float sum = 0f;
                int offset = frame * channels;
                for (int channel = 0; channel < channels; channel++)
                {
                    sum += interleavedSamples[offset + channel];
                }

                monoSamples[frame] = sum / channels;
            }

            return monoSamples;
        }

        private float ComputeRms(float[] samples)
        {
            if (samples == null || samples.Length == 0)
            {
                return 0f;
            }

            double sum = 0d;
            for (int index = 0; index < samples.Length; index++)
            {
                float sample = samples[index];
                sum += sample * sample;
            }

            return Mathf.Sqrt((float)(sum / samples.Length));
        }

        private float ComputePeak(float[] samples)
        {
            if (samples == null || samples.Length == 0)
            {
                return 0f;
            }

            float peak = 0f;
            for (int index = 0; index < samples.Length; index++)
            {
                peak = Mathf.Max(peak, Mathf.Abs(samples[index]));
            }

            return peak;
        }

        private bool TryGetRecentMonitoringSamples(float recentSeconds, out float[] monoSamples, bool trimToRecentSpeech)
        {
            monoSamples = null;

            if (monitoringClip == null ||
                monitoringSampleRate <= 0 ||
                string.IsNullOrWhiteSpace(monitoringDeviceName) ||
                !Microphone.IsRecording(monitoringDeviceName))
            {
                return false;
            }

            int currentPosition = Microphone.GetPosition(monitoringDeviceName);
            if (currentPosition < 0)
            {
                return false;
            }

            int loopCount = monitoringLoopCount;
            if (currentPosition < monitoringLastPosition)
            {
                loopCount++;
            }

            int sampleFrames = Mathf.Clamp(
                Mathf.RoundToInt(Mathf.Max(0.12f, recentSeconds) * monitoringSampleRate),
                1,
                monitoringClip.samples);
            int absoluteEndSample = (loopCount * monitoringClip.samples) + currentPosition;
            if (absoluteEndSample < sampleFrames)
            {
                return false;
            }

            monoSamples = ReadMonitoringMonoSamples(sampleFrames, absoluteEndSample);
            if (monoSamples == null || monoSamples.Length == 0)
            {
                return false;
            }

            if (trimToRecentSpeech)
            {
                monoSamples = TrimWakeSnippetToRecentSpeech(monoSamples, monitoringSampleRate);
            }

            if (monoSamples == null || monoSamples.Length == 0)
            {
                return false;
            }

            return true;
        }

        private bool ShouldSubmitSnippetForRemoteWakeRecognition(
            float[] samples,
            int sampleRate,
            float rms,
            float peak)
        {
            if (samples == null || samples.Length == 0 || sampleRate <= 0)
            {
                return false;
            }

            float activeSilenceThreshold = GetActiveSilenceThreshold();
            bool localKeywordActive = IsLocalKeywordRecognizerActive();
            float peakToRmsRatio = peak / Mathf.Max(rms, 0.0001f);
            float durationSeconds = samples.Length / (float)sampleRate;
            float requiredRms = localKeywordActive
                ? Mathf.Max(activeSilenceThreshold * 1.05f, RemoteWakeRecognitionLocalKeywordActiveMinRms)
                : Mathf.Max(activeSilenceThreshold * 0.92f, ShortWakeTranscriptVerificationMinRms * 0.72f, 0.00095f);
            float requiredPeak = localKeywordActive
                ? Mathf.Max(activeSilenceThreshold * 5.8f, RemoteWakeRecognitionLocalKeywordActiveMinPeak)
                : Mathf.Max(activeSilenceThreshold * 4.8f, ShortWakeTranscriptVerificationMinPeak * 0.72f, 0.0072f);
            if (rms < requiredRms || peak < requiredPeak)
            {
                return false;
            }

            bool speechLikeBurst = HasSpeechLikeBurstForRelaxedLocalKeyword(samples, rms, peak);
            if (localKeywordActive)
            {
                bool substantialPhraseSnippet =
                    durationSeconds >= RemoteWakeRecognitionLocalKeywordActivePhraseMinDurationSeconds &&
                    HasSubstantialSpeechContentForRemoteWakeRecognition(
                        samples,
                        sampleRate,
                        activeSilenceThreshold,
                        RemoteWakeRecognitionLocalKeywordActivePhraseMinActiveFrameCount,
                        RemoteWakeRecognitionLocalKeywordActivePhraseMinActiveFrameFraction);
                if (substantialPhraseSnippet)
                {
                    return peakToRmsRatio >= RemoteWakeRecognitionLocalKeywordActivePhraseMinPeakToRmsRatio;
                }

                bool focusedShortSnippet = HasSubstantialSpeechContentForRemoteWakeRecognition(
                    samples,
                    sampleRate,
                    activeSilenceThreshold,
                    RemoteWakeRecognitionLocalKeywordActiveShortMinActiveFrameCount,
                    RemoteWakeRecognitionLocalKeywordActiveShortMinActiveFrameFraction);
                return CanSubmitShortStrongRemoteWakeRecognitionSnippet(
                    durationSeconds,
                    activeSilenceThreshold,
                    rms,
                    peak,
                    peakToRmsRatio) &&
                    focusedShortSnippet &&
                    speechLikeBurst &&
                    peakToRmsRatio >= RemoteWakeRecognitionShortRescueMinPeakToRmsRatio;
            }

            float requiredPeakToRmsRatio = localKeywordActive
                ? RemoteWakeRecognitionLocalKeywordActiveMinPeakToRmsRatio
                : RemoteWakeRecognitionMinPeakToRmsRatio;
            return speechLikeBurst || peakToRmsRatio >= requiredPeakToRmsRatio;
        }

        private bool HasSubstantialSpeechContentForRemoteWakeRecognition(
            float[] samples,
            int sampleRate,
            float activeSilenceThreshold,
            int minimumActiveFrameCount,
            float minimumActiveFrameFraction)
        {
            if (samples == null || samples.Length == 0 || sampleRate <= 0)
            {
                return false;
            }

            int frameSize = Mathf.Max(128, Mathf.RoundToInt(sampleRate * 0.02f));
            int hopSize = Mathf.Max(64, Mathf.RoundToInt(sampleRate * 0.01f));
            if (samples.Length < frameSize * 4)
            {
                return false;
            }

            List<float> frameRms = new List<float>();
            for (int start = 0; start <= samples.Length - frameSize; start += hopSize)
            {
                double sum = 0d;
                for (int index = 0; index < frameSize; index++)
                {
                    float sample = samples[start + index];
                    sum += sample * sample;
                }

                frameRms.Add(Mathf.Sqrt((float)(sum / frameSize)));
            }

            if (frameRms.Count == 0)
            {
                return false;
            }

            float peakFrameRms = frameRms.Max();
            float activeFrameThreshold = Mathf.Max(activeSilenceThreshold * 1.08f, peakFrameRms * 0.24f, 0.00135f);
            int activeFrameCount = frameRms.Count(value => value >= activeFrameThreshold);
            float activeFrameFraction = activeFrameCount / (float)frameRms.Count;
            return activeFrameCount >= Mathf.Max(1, minimumActiveFrameCount) &&
                   activeFrameFraction >= minimumActiveFrameFraction;
        }

        private bool CanSubmitShortStrongRemoteWakeRecognitionSnippet(
            float durationSeconds,
            float activeSilenceThreshold,
            float rms,
            float peak,
            float peakToRmsRatio)
        {
            if (durationSeconds < RemoteWakeRecognitionLocalKeywordActiveMinSnippetSeconds ||
                durationSeconds > RemoteWakeRecognitionLocalKeywordActivePhraseMinDurationSeconds)
            {
                return false;
            }

            float requiredRms = Mathf.Max(activeSilenceThreshold * 1.35f, RemoteWakeRecognitionShortRescueMinRms);
            float requiredPeak = Mathf.Max(activeSilenceThreshold * 10f, RemoteWakeRecognitionShortRescueMinPeak);
            return rms >= requiredRms &&
                   peak >= requiredPeak &&
                   peakToRmsRatio >= RemoteWakeRecognitionShortRescueMinPeakToRmsRatio;
        }

        private bool TryGetRecentMonitoringLevels(float recentSeconds, out float rms, out float peak)
        {
            return TryGetRecentMonitoringLevels(recentSeconds, out rms, out peak, true);
        }

        private bool TryGetRecentMonitoringLevels(
            float recentSeconds,
            out float rms,
            out float peak,
            bool trimToRecentSpeech)
        {
            rms = 0f;
            peak = 0f;

            if (!TryGetRecentMonitoringSamples(recentSeconds, out float[] monoSamples, trimToRecentSpeech))
            {
                return false;
            }

            rms = ComputeRms(monoSamples);
            peak = ComputePeak(monoSamples);
            return true;
        }

        private bool TryGetRecentMonitoringSamplesAllowingPartialHistory(
            float recentSeconds,
            float minimumSeconds,
            out float[] monoSamples,
            bool trimToRecentSpeech)
        {
            monoSamples = null;

            if (monitoringClip == null ||
                monitoringSampleRate <= 0 ||
                string.IsNullOrWhiteSpace(monitoringDeviceName) ||
                !Microphone.IsRecording(monitoringDeviceName))
            {
                return false;
            }

            int currentPosition = Microphone.GetPosition(monitoringDeviceName);
            if (currentPosition < 0)
            {
                return false;
            }

            int loopCount = monitoringLoopCount;
            if (currentPosition < monitoringLastPosition)
            {
                loopCount++;
            }

            int desiredSampleFrames = Mathf.Clamp(
                Mathf.RoundToInt(Mathf.Max(0.12f, recentSeconds) * monitoringSampleRate),
                1,
                monitoringClip.samples);
            int minimumSampleFrames = Mathf.Clamp(
                Mathf.RoundToInt(Mathf.Max(0.12f, minimumSeconds) * monitoringSampleRate),
                1,
                monitoringClip.samples);
            int absoluteEndSample = (loopCount * monitoringClip.samples) + currentPosition;
            int availableSampleFrames = Mathf.Clamp(absoluteEndSample, 0, monitoringClip.samples);
            int sampleFrames = Mathf.Min(desiredSampleFrames, availableSampleFrames);
            if (sampleFrames < minimumSampleFrames)
            {
                return false;
            }

            monoSamples = ReadMonitoringMonoSamples(sampleFrames, absoluteEndSample);
            if (monoSamples == null || monoSamples.Length == 0)
            {
                return false;
            }

            if (trimToRecentSpeech)
            {
                monoSamples = TrimWakeSnippetToRecentSpeech(monoSamples, monitoringSampleRate);
            }

            return monoSamples != null && monoSamples.Length > 0;
        }

        private bool LooksLikeFlatAmbientWakeAudio(float[] samples, int sampleRate)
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

            List<float> frameRms = new List<float>();
            for (int start = 0; start <= samples.Length - frameSize; start += hopSize)
            {
                double sum = 0d;
                for (int index = 0; index < frameSize; index++)
                {
                    float sample = samples[start + index];
                    sum += sample * sample;
                }

                frameRms.Add(Mathf.Sqrt((float)(sum / frameSize)));
            }

            if (frameRms.Count < 5)
            {
                return false;
            }

            List<float> sortedFrameRms = frameRms.OrderBy(value => value).ToList();
            float peakFrameRms = frameRms.Max();
            float lowerQuartileRms = sortedFrameRms[Mathf.Clamp(Mathf.RoundToInt((sortedFrameRms.Count - 1) * 0.25f), 0, sortedFrameRms.Count - 1)];
            float activeSilenceThreshold = GetActiveSilenceThreshold();
            float burstRatio = peakFrameRms / Mathf.Max(lowerQuartileRms, activeSilenceThreshold * 0.7f, 0.0008f);
            float strongFrameThreshold = peakFrameRms * 0.72f;
            int strongFrameCount = frameRms.Count(value => value >= strongFrameThreshold);
            float strongFrameFraction = strongFrameCount / (float)frameRms.Count;

            return burstRatio <= WakeSnippetFlatAmbientMaxBurstRatio &&
                   strongFrameFraction >= WakeSnippetFlatAmbientMinStrongFrameFraction;
        }

        private float[] TrimWakeSnippetToRecentSpeech(float[] samples, int sampleRate)
        {
            if (samples == null || samples.Length == 0 || sampleRate <= 0)
            {
                return samples;
            }

            int frameSize = Mathf.Max(128, Mathf.RoundToInt(sampleRate * 0.02f));
            int hopSize = Mathf.Max(64, Mathf.RoundToInt(sampleRate * 0.01f));
            if (samples.Length <= frameSize)
            {
                return samples;
            }

            List<float> frameRms = new List<float>();
            List<int> frameStarts = new List<int>();
            for (int start = 0; start <= samples.Length - frameSize; start += hopSize)
            {
                double sum = 0d;
                for (int index = 0; index < frameSize; index++)
                {
                    float sample = samples[start + index];
                    sum += sample * sample;
                }

                frameRms.Add(Mathf.Sqrt((float)(sum / frameSize)));
                frameStarts.Add(start);
            }

            if (frameRms.Count == 0)
            {
                return samples;
            }

            float peakRms = frameRms.Max();
            float activeSilenceThreshold = GetActiveSilenceThreshold();
            float adaptiveThreshold = Mathf.Max(activeSilenceThreshold * 0.8f, peakRms * 0.14f, 0.0012f);
            int lastActiveFrame = -1;
            bool[] isActiveFrame = new bool[frameRms.Count];
            for (int index = 0; index < frameRms.Count; index++)
            {
                if (frameRms[index] < adaptiveThreshold)
                {
                    continue;
                }

                isActiveFrame[index] = true;
                lastActiveFrame = index;
            }

            if (lastActiveFrame < 0)
            {
                return Array.Empty<float>();
            }

            int latestSegmentFirstFrame = lastActiveFrame;
            while (latestSegmentFirstFrame > 0 && isActiveFrame[latestSegmentFirstFrame - 1])
            {
                latestSegmentFirstFrame--;
            }

            bool localKeywordActive = IsLocalKeywordRecognizerActive();
            int leadPaddingSamples = Mathf.RoundToInt(sampleRate * (localKeywordActive
                ? LocalKeywordActiveWakeSnippetLeadPaddingSeconds
                : 0.16f));
            int tailPaddingSamples = Mathf.RoundToInt(sampleRate * (localKeywordActive
                ? LocalKeywordActiveWakeSnippetTailPaddingSeconds
                : 0.16f));
            int speechEndSample = frameStarts[lastActiveFrame] + frameSize;
            int trailingSilenceSamples = samples.Length - speechEndSample;
            int minTrailingSilenceSamples = Mathf.RoundToInt(sampleRate * WakeSnippetMinTrailingSilenceSeconds);
            int maxSegmentSamples = Mathf.RoundToInt(sampleRate * (localKeywordActive
                ? LocalKeywordActiveWakeSnippetMaxSegmentSeconds
                : WakeSnippetMaxSegmentSeconds));
            int speechStartSample = Mathf.Max(0, frameStarts[latestSegmentFirstFrame]);
            int activeSpeechSamples = Mathf.Max(frameSize, speechEndSample - speechStartSample);
            bool reachedSegmentBudget = activeSpeechSamples >= Mathf.RoundToInt(maxSegmentSamples * 0.88f);

            if (trailingSilenceSamples < minTrailingSilenceSamples && !reachedSegmentBudget)
            {
                return Array.Empty<float>();
            }

            if (trailingSilenceSamples > Mathf.RoundToInt(sampleRate * WakeSnippetMaxTrailingSilenceSeconds))
            {
                return Array.Empty<float>();
            }

            int endSample = Mathf.Min(samples.Length, speechEndSample + tailPaddingSamples);
            int startSample = Mathf.Max(0, frameStarts[latestSegmentFirstFrame] - leadPaddingSamples);
            startSample = Mathf.Max(startSample, endSample - Mathf.Max(frameSize, maxSegmentSamples));

            int trimmedLength = endSample - startSample;
            if (trimmedLength <= 0)
            {
                return Array.Empty<float>();
            }

            if (trimmedLength >= samples.Length)
            {
                return samples;
            }

            float[] trimmed = new float[trimmedLength];
            Array.Copy(samples, startSample, trimmed, 0, trimmedLength);
            return trimmed;
        }

        private byte[] ConvertToWav(float[] monoSamples, int sampleRate)
        {
            using (MemoryStream stream = new MemoryStream())
            {
                const int channels = 1;
                const int bitsPerSample = 16;
                int byteRate = sampleRate * channels * bitsPerSample / 8;
                int blockAlign = channels * bitsPerSample / 8;
                int dataSize = monoSamples.Length * bitsPerSample / 8;

                WriteString(stream, "RIFF");
                WriteInt(stream, 36 + dataSize);
                WriteString(stream, "WAVE");
                WriteString(stream, "fmt ");
                WriteInt(stream, 16);
                WriteShort(stream, (short)1);
                WriteShort(stream, (short)channels);
                WriteInt(stream, sampleRate);
                WriteInt(stream, byteRate);
                WriteShort(stream, (short)blockAlign);
                WriteShort(stream, (short)bitsPerSample);
                WriteString(stream, "data");
                WriteInt(stream, dataSize);

                for (int index = 0; index < monoSamples.Length; index++)
                {
                    short value = (short)(Mathf.Clamp(monoSamples[index], -1f, 1f) * short.MaxValue);
                    WriteShort(stream, value);
                }

                return stream.ToArray();
            }
        }

        private bool TryExtractWakeCommand(string transcript, out string commandText)
        {
            commandText = null;
            if (string.IsNullOrWhiteSpace(transcript))
            {
                return false;
            }

            string normalizedSource = NormalizeWakeWordComparableText(transcript);
            if (string.IsNullOrWhiteSpace(normalizedSource))
            {
                return false;
            }

            string[] candidates = EnumerateTranscriptWakeWords()
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(value => NormalizeWakeWordComparableText(value).Length)
                .ToArray();

            foreach (string candidate in candidates)
            {
                string normalizedCandidate = NormalizeWakeWordComparableText(candidate);
                if (string.IsNullOrWhiteSpace(normalizedCandidate))
                {
                    continue;
                }

                if (!TryExtractWakeCommandByPrefix(normalizedSource, normalizedCandidate, out string extractedCommand))
                {
                    continue;
                }

                if (IsRemoteTranscriptWakeWordVariant(normalizedCandidate) &&
                    !string.IsNullOrWhiteSpace(extractedCommand) &&
                    !IsAcceptableRemoteWakeAliasCommandText(extractedCommand))
                {
                    continue;
                }

                commandText = extractedCommand;
                return true;
            }

            if (TryExtractFuzzyWakeCommand(normalizedSource, out string fuzzyCommand))
            {
                commandText = fuzzyCommand;
                return true;
            }

            return false;
        }

        private string CanonicalizeWakeSummonComparableText(string transcript)
        {
            string normalizedTranscript = NormalizeWakeWordComparableText(transcript);
            if (string.IsNullOrWhiteSpace(normalizedTranscript))
            {
                return string.Empty;
            }

            normalizedTranscript = ReplaceIgnoreCaseComparable(normalizedTranscript, "在马", "在吗");
            normalizedTranscript = ReplaceIgnoreCaseComparable(normalizedTranscript, "在麻", "在吗");
            normalizedTranscript = ReplaceIgnoreCaseComparable(normalizedTranscript, "在嘛", "在吗");
            normalizedTranscript = ReplaceIgnoreCaseComparable(normalizedTranscript, "赛吗", "在吗");
            normalizedTranscript = ReplaceIgnoreCaseComparable(normalizedTranscript, "塞吗", "在吗");
            normalizedTranscript = ReplaceIgnoreCaseComparable(normalizedTranscript, "赛嘛", "在吗");
            normalizedTranscript = ReplaceIgnoreCaseComparable(normalizedTranscript, "塞嘛", "在吗");
            normalizedTranscript = ReplaceIgnoreCaseComparable(normalizedTranscript, "在哪里", "在吗");
            normalizedTranscript = ReplaceIgnoreCaseComparable(normalizedTranscript, "你在哪里", "你在吗");
            return normalizedTranscript;
        }

        private static string ReplaceIgnoreCaseComparable(string source, string oldValue, string newValue)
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

        private bool TryExtractWakeCommandByPrefix(string normalizedSource, string normalizedCandidate, out string commandText)
        {
            commandText = null;
            if (string.IsNullOrWhiteSpace(normalizedSource) || string.IsNullOrWhiteSpace(normalizedCandidate))
            {
                return false;
            }

            int searchIndex = 0;
            while (searchIndex < normalizedSource.Length)
            {
                int matchIndex = normalizedSource.IndexOf(
                    normalizedCandidate,
                    searchIndex,
                    StringComparison.OrdinalIgnoreCase);
                if (matchIndex < 0)
                {
                    return false;
                }

                if (IsWakeWordPrefixContextPlausible(normalizedSource, matchIndex))
                {
                    commandText = normalizedSource.Substring(matchIndex + normalizedCandidate.Length).Trim();
                    return true;
                }

                searchIndex = matchIndex + 1;
            }

            return false;
        }

        private bool IsWakeWordPrefixContextPlausible(string normalizedSource, int matchIndex)
        {
            if (string.IsNullOrWhiteSpace(normalizedSource) || matchIndex < 0)
            {
                return false;
            }

            if (matchIndex == 0)
            {
                return true;
            }

            if (matchIndex > 8)
            {
                return false;
            }

            string prefix = normalizedSource.Substring(0, matchIndex);
            if (string.IsNullOrWhiteSpace(prefix))
            {
                return true;
            }

            return CanStripWakeLeadInPrefix(prefix);
        }

        private bool CanStripWakeLeadInPrefix(string prefix)
        {
            string remaining = NormalizeWakeWordComparableText(prefix);
            if (string.IsNullOrWhiteSpace(remaining))
            {
                return true;
            }

            string[] leadInTokens = WakeWordLeadInPhrases
                .Select(NormalizeWakeWordComparableText)
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(value => value.Length)
                .ToArray();

            if (leadInTokens.Length == 0)
            {
                return false;
            }

            bool removedAnyToken = false;
            while (!string.IsNullOrWhiteSpace(remaining))
            {
                string matchedToken = leadInTokens.FirstOrDefault(token =>
                    remaining.StartsWith(token, StringComparison.OrdinalIgnoreCase));
                if (string.IsNullOrWhiteSpace(matchedToken))
                {
                    return false;
                }

                removedAnyToken = true;
                remaining = remaining.Substring(matchedToken.Length);
            }

            return removedAnyToken;
        }

        private int CountWakeWordPairHits(string normalizedSource)
        {
            if (string.IsNullOrWhiteSpace(normalizedSource) || normalizedSource.Length < 2)
            {
                return 0;
            }

            int count = 0;
            for (int index = 0; index < normalizedSource.Length - 1; index++)
            {
                if (IsWakeWordLeadingCharacter(normalizedSource[index]) &&
                    IsWakeWordTrailingCharacter(normalizedSource[index + 1]))
                {
                    count++;
                }
            }

            return count;
        }

        private bool IsPlausibleWakeTranscript(string transcript, string commandText)
        {
            string normalizedTranscript = NormalizeWakeWordComparableText(transcript);
            if (string.IsNullOrWhiteSpace(normalizedTranscript))
            {
                return false;
            }

            bool repeatedWakeAliasOnly = IsWakeAliasOnlyTranscript(normalizedTranscript);
            int wakePairHits = CountWakeWordPairHits(normalizedTranscript);
            if (!repeatedWakeAliasOnly && wakePairHits > WakeTranscriptMaxPairHits)
            {
                return false;
            }

            if (!repeatedWakeAliasOnly &&
                normalizedTranscript.Length > WakeTranscriptMaxVisibleChars &&
                wakePairHits > 1)
            {
                return false;
            }

            string normalizedCommand = NormalizeWakeWordComparableText(commandText);
            if (string.IsNullOrWhiteSpace(normalizedCommand) && normalizedTranscript.Length > 10)
            {
                return false;
            }

            return true;
        }

        private bool TryGetAdaptiveMonitoringNoiseFloorLevels(float recentSeconds, out float noiseFloorRms, out float noiseFloorPeak)
        {
            noiseFloorRms = 0f;
            noiseFloorPeak = 0f;

            if (monitoringSampleRate <= 0)
            {
                return false;
            }

            float[] candidateWindows =
            {
                recentSeconds,
                Mathf.Min(recentSeconds, 1.6f),
                Mathf.Min(recentSeconds, 1.0f),
                Mathf.Min(recentSeconds, 0.7f)
            };

            float[] monoSamples = null;
            for (int index = 0; index < candidateWindows.Length; index++)
            {
                float windowSeconds = candidateWindows[index];
                if (windowSeconds <= 0f)
                {
                    continue;
                }

                if (TryGetRecentMonitoringSamples(windowSeconds, out monoSamples, false) &&
                    monoSamples != null &&
                    monoSamples.Length > 0)
                {
                    break;
                }
            }

            if ((monoSamples == null || monoSamples.Length == 0) &&
                !TryGetRecentMonitoringSamplesAllowingPartialHistory(
                    Mathf.Min(recentSeconds, 0.7f),
                    AdaptiveLowLevelShortLocalKeywordMinHistorySeconds,
                    out monoSamples,
                    false))
            {
                return false;
            }

            int frameSize = Mathf.Max(128, Mathf.RoundToInt(monitoringSampleRate * 0.02f));
            int hopSize = Mathf.Max(64, Mathf.RoundToInt(monitoringSampleRate * 0.01f));
            if (monoSamples.Length < frameSize * 4)
            {
                return false;
            }

            List<float> frameRms = new List<float>();
            List<float> framePeak = new List<float>();
            for (int start = 0; start <= monoSamples.Length - frameSize; start += hopSize)
            {
                double sum = 0d;
                float peak = 0f;
                for (int index = 0; index < frameSize; index++)
                {
                    float sample = monoSamples[start + index];
                    float absolute = Mathf.Abs(sample);
                    sum += sample * sample;
                    if (absolute > peak)
                    {
                        peak = absolute;
                    }
                }

                frameRms.Add(Mathf.Sqrt((float)(sum / frameSize)));
                framePeak.Add(peak);
            }

            if (frameRms.Count < 8 || framePeak.Count < 8)
            {
                return false;
            }

            frameRms.Sort();
            framePeak.Sort();

            int rmsIndex = Mathf.Clamp(Mathf.RoundToInt((frameRms.Count - 1) * 0.25f), 0, frameRms.Count - 1);
            int peakIndex = Mathf.Clamp(Mathf.RoundToInt((framePeak.Count - 1) * 0.3f), 0, framePeak.Count - 1);
            noiseFloorRms = frameRms[rmsIndex];
            noiseFloorPeak = framePeak[peakIndex];
            return true;
        }

        private bool IsWakeAliasOnlyTranscript(string transcript)
        {
            return IsWakeOnlyText(transcript, 2);
        }

        private bool IsWakeOnlyText(string text, int minimumMatchedWakeTokens)
        {
            return TryAnalyzeWakeTextRemainder(text, out int matchedWakeTokenCount, out string remainderText) &&
                   matchedWakeTokenCount >= Mathf.Max(1, minimumMatchedWakeTokens) &&
                   remainderText.Length == 0;
        }

        private bool LooksLikeWakeOnlyTranscriptWithMinorNoise(string text, int minimumMatchedWakeTokens = 1)
        {
            return TryAnalyzeWakeTextRemainder(text, out int matchedWakeTokenCount, out string remainderText) &&
                   matchedWakeTokenCount >= Mathf.Max(1, minimumMatchedWakeTokens) &&
                   remainderText.Length <= 1;
        }

        private bool TryAnalyzeWakeTextRemainder(string text, out int matchedWakeTokenCount, out string remainderText)
        {
            matchedWakeTokenCount = 0;
            remainderText = string.Empty;
            string normalizedTranscript = NormalizeWakeWordComparableText(text);
            if (string.IsNullOrWhiteSpace(normalizedTranscript))
            {
                return false;
            }

            string[] wakeTokens = EnumerateTranscriptWakeWords()
                .Select(NormalizeWakeWordComparableText)
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(value => value.Length)
                .ToArray();
            if (wakeTokens.Length == 0)
            {
                return false;
            }

            StringBuilder remainder = new StringBuilder(normalizedTranscript.Length);
            int index = 0;
            while (index < normalizedTranscript.Length)
            {
                string matchedWakeToken = null;
                for (int tokenIndex = 0; tokenIndex < wakeTokens.Length; tokenIndex++)
                {
                    string wakeToken = wakeTokens[tokenIndex];
                    if (index + wakeToken.Length > normalizedTranscript.Length)
                    {
                        continue;
                    }

                    if (string.Compare(
                            normalizedTranscript,
                            index,
                            wakeToken,
                            0,
                            wakeToken.Length,
                            StringComparison.OrdinalIgnoreCase) == 0)
                    {
                        matchedWakeToken = wakeToken;
                        break;
                    }
                }

                if (!string.IsNullOrWhiteSpace(matchedWakeToken))
                {
                    matchedWakeTokenCount++;
                    index += matchedWakeToken.Length;
                    continue;
                }

                char remainderCharacter = normalizedTranscript[index];
                if (!IsIgnorableWakeOnlyRemainderCharacter(remainderCharacter))
                {
                    remainder.Append(remainderCharacter);
                }

                index++;
            }

            remainderText = remainder.ToString();
            return true;
        }

        private string ResolveCanonicalWakeTranscript()
        {
            if (!string.IsNullOrWhiteSpace(wakeWord))
            {
                return wakeWord.Trim();
            }

            foreach (string wakeVariant in EnumerateStrictLocalWakeWords())
            {
                string normalized = wakeVariant?.Trim();
                if (!string.IsNullOrWhiteSpace(normalized))
                {
                    return normalized;
                }
            }

            return "爱莉";
        }

        private void NormalizeWakeTriggerForDispatch(ref string transcript, ref string commandText)
        {
            string originalTranscript = transcript;
            string originalCommandText = commandText;

            transcript = string.IsNullOrWhiteSpace(transcript)
                ? ResolveCanonicalWakeTranscript()
                : transcript.Trim();
            commandText = string.IsNullOrWhiteSpace(commandText)
                ? null
                : commandText.Trim();

            if (LooksLikeWakeOnlyTranscriptWithMinorNoise(transcript))
            {
                commandText = null;
            }
            else
            {
                string normalizedCommand = NormalizeWakeWordComparableText(commandText);
                if (string.IsNullOrWhiteSpace(normalizedCommand) ||
                    normalizedCommand.Length <= 1 ||
                    IsWakeOnlyText(commandText, 1) ||
                    LooksLikeWakeOnlyTranscriptWithMinorNoise(commandText))
                {
                    commandText = null;
                }
            }

            if ((Application.isEditor || Debug.isDebugBuild) &&
                (!string.Equals(originalTranscript, transcript, StringComparison.Ordinal) ||
                 !string.Equals(originalCommandText, commandText, StringComparison.Ordinal)))
            {
                Debug.Log(
                    $"[WakeWord] Normalized trigger. Transcript={originalTranscript} -> {transcript}, " +
                    $"Command={originalCommandText ?? "<null>"} -> {commandText ?? "<null>"}");
            }
        }

        private bool HasSufficientRecentLevelForAmbiguousWakeOnlyTranscript(string transcript, string commandText)
        {
            string normalizedTranscript = NormalizeWakeWordComparableText(transcript);
            if (!IsWakeAliasOnlyTranscript(normalizedTranscript))
            {
                return true;
            }

            string normalizedCommand = NormalizeWakeWordComparableText(commandText);
            bool wakeOnlyCommand = IsWakeOnlyText(normalizedCommand, 1);
            if (!string.IsNullOrWhiteSpace(normalizedCommand) && !wakeOnlyCommand)
            {
                return true;
            }

            if (!TryGetRecentMonitoringLevels(
                    LocalKeywordVerificationWindowSeconds,
                    out float recentRms,
                    out float recentPeak,
                    false))
            {
                if (Application.isEditor || Debug.isDebugBuild)
                {
                    Debug.Log($"[WakeWord] Ignored ambiguous wake-only transcript because recent mic level was unavailable. Transcript={transcript}");
                }

                return false;
            }

            float activeSilenceThreshold = GetActiveSilenceThreshold();
            float requiredRms = Mathf.Max(activeSilenceThreshold * 2.45f, AmbiguousWakeAliasVerificationMinRms);
            float requiredPeak = Mathf.Max(activeSilenceThreshold * 15.5f, AmbiguousWakeAliasVerificationMinPeak);
            if (recentRms >= requiredRms && recentPeak >= requiredPeak)
            {
                if (TryGetRecentMonitoringSamples(
                        LocalKeywordVerificationWindowSeconds,
                        out float[] recentSamples,
                        false) &&
                    LooksLikeFlatAmbientWakeAudio(recentSamples, monitoringSampleRate))
                {
                    if (Application.isEditor || Debug.isDebugBuild)
                    {
                        Debug.Log($"[WakeWord] Ignored ambiguous wake-only transcript due to flat ambient audio. Transcript={transcript}");
                    }

                    return false;
                }

                return true;
            }

            if (Application.isEditor || Debug.isDebugBuild)
            {
                Debug.Log(
                    $"[WakeWord] Ignored ambiguous wake-only transcript due to low recent mic level. Transcript={transcript}, rms={recentRms:F4}, peak={recentPeak:F4}");
            }

            return false;
        }

        private bool HasSufficientRecentLevelForShortWakeTranscript(string transcript, string commandText)
        {
            string normalizedTranscript = NormalizeWakeWordComparableText(transcript);
            if (string.IsNullOrWhiteSpace(normalizedTranscript) || normalizedTranscript.Length > 3)
            {
                return true;
            }

            if (!LooksLikeWakeOnlyTranscriptWithMinorNoise(transcript))
            {
                return true;
            }

            string normalizedCommand = NormalizeWakeWordComparableText(commandText);
            if (!string.IsNullOrWhiteSpace(normalizedCommand) && !IsWakeOnlyText(normalizedCommand, 1))
            {
                return true;
            }

            if (!TryGetRecentMonitoringSamples(
                    LocalKeywordVerificationWindowSeconds,
                    out float[] recentSamples,
                    false))
            {
                if (Application.isEditor || Debug.isDebugBuild)
                {
                    Debug.Log($"[WakeWord] Ignored short wake transcript because recent monitoring audio was unavailable. Transcript={transcript}");
                }

                return false;
            }

            float recentRms = ComputeRms(recentSamples);
            float recentPeak = ComputePeak(recentSamples);
            float activeSilenceThreshold = GetActiveSilenceThreshold();
            bool localKeywordActive = IsLocalKeywordRecognizerActive();
            bool strictRemoteExactWakeRescue =
                localKeywordActive &&
                IsExactShortRemoteWakeCandidate(transcript) &&
                string.IsNullOrWhiteSpace(normalizedCommand);
            float requiredRms = Mathf.Max(activeSilenceThreshold * 0.95f, ShortWakeTranscriptVerificationMinRms);
            float requiredPeak = Mathf.Max(activeSilenceThreshold * 7.5f, ShortWakeTranscriptVerificationMinPeak);
            if (strictRemoteExactWakeRescue)
            {
                requiredRms = Mathf.Max(
                    requiredRms,
                    activeSilenceThreshold * 1.55f,
                    RemoteWakeRecognitionShortRescueMinRms,
                    RemoteWakeRecognitionShortRescuePreferredLanguageMinRms);
                requiredPeak = Mathf.Max(
                    requiredPeak,
                    activeSilenceThreshold * 11.2f,
                    RemoteWakeRecognitionShortRescueMinPeak,
                    RemoteWakeRecognitionShortRescuePreferredLanguageMinPeak);
            }

            float peakToRmsRatio = recentPeak / Mathf.Max(recentRms, 0.0001f);
            float requiredPeakToRmsRatio = strictRemoteExactWakeRescue
                ? Mathf.Max(
                    RemoteWakeRecognitionShortRescueMinPeakToRmsRatio,
                    RemoteWakeRecognitionShortRescuePreferredLanguageMinPeakToRmsRatio)
                : 0f;
            bool allowCompactExactShortRemoteRescue =
                strictRemoteExactWakeRescue &&
                CanAcceptCompactExactShortRemoteWakeTranscript(
                    transcript,
                    recentSamples,
                    recentRms,
                    recentPeak,
                    activeSilenceThreshold,
                    requiredRms,
                    requiredPeak);
            bool allowFrontHeavyExactShortRemoteRescue =
                strictRemoteExactWakeRescue &&
                CanAcceptFrontHeavyExactShortRemoteWakeTranscript(
                    transcript,
                    recentSamples,
                    recentRms,
                    recentPeak,
                    activeSilenceThreshold,
                    requiredRms,
                    requiredPeak);
            bool allowRejectedLocalExactShortSupport =
                strictRemoteExactWakeRescue &&
                CanAcceptRemoteWakeFromRejectedLocalExactShortKeyword(
                    transcript,
                    recentSamples,
                    recentRms,
                    recentPeak,
                    activeSilenceThreshold);

            if ((recentRms < requiredRms || recentPeak < requiredPeak) &&
                !allowCompactExactShortRemoteRescue &&
                !allowFrontHeavyExactShortRemoteRescue &&
                !allowRejectedLocalExactShortSupport)
            {
                if (Application.isEditor || Debug.isDebugBuild)
                {
                    Debug.Log(
                        $"[WakeWord] Ignored short wake transcript due to low recent mic level. Transcript={transcript}, rms={recentRms:F4}, peak={recentPeak:F4}");
                }

                return false;
            }

            if (!HasSpeechLikeBurstForRelaxedLocalKeyword(recentSamples, recentRms, recentPeak))
            {
                if (strictRemoteExactWakeRescue)
                {
                    if (allowCompactExactShortRemoteRescue)
                    {
                        if (Application.isEditor || Debug.isDebugBuild)
                        {
                            Debug.Log(
                                $"[WakeWord] Accepted exact short remote wake transcript with compact rescue. Transcript={transcript}, rms={recentRms:F4}, peak={recentPeak:F4}, peakToRms={peakToRmsRatio:F2}");
                        }

                        return true;
                    }

                    if (allowFrontHeavyExactShortRemoteRescue)
                    {
                        if (Application.isEditor || Debug.isDebugBuild)
                        {
                            Debug.Log(
                                $"[WakeWord] Accepted exact short remote wake transcript with front-heavy rescue. Transcript={transcript}, rms={recentRms:F4}, peak={recentPeak:F4}, peakToRms={peakToRmsRatio:F2}");
                        }

                        return true;
                    }

                    if (allowRejectedLocalExactShortSupport)
                    {
                        if (Application.isEditor || Debug.isDebugBuild)
                        {
                            Debug.Log(
                                $"[WakeWord] Accepted exact short remote wake transcript with paired local-keyword support. Transcript={transcript}, localTranscript={lastRejectedExactShortLocalKeywordTranscript}, rms={recentRms:F4}, peak={recentPeak:F4}, peakToRms={peakToRmsRatio:F2}");
                        }

                        return true;
                    }

                    if (Application.isEditor || Debug.isDebugBuild)
                    {
                        Debug.Log(
                            $"[WakeWord] Ignored exact short remote wake transcript because recent audio did not look close-talk. Transcript={transcript}, rms={recentRms:F4}, peak={recentPeak:F4}");
                    }

                    return false;
                }

                if (CanAcceptShortWakeTranscriptAliasFallback(transcript, recentSamples, recentRms, recentPeak, activeSilenceThreshold))
                {
                    if (Application.isEditor || Debug.isDebugBuild)
                    {
                        Debug.Log(
                            $"[WakeWord] Accepted short wake transcript with close-talk alias fallback. Transcript={transcript}, rms={recentRms:F4}, peak={recentPeak:F4}");
                    }

                    return true;
                }

                if (Application.isEditor || Debug.isDebugBuild)
                {
                    Debug.Log(
                        $"[WakeWord] Ignored short wake transcript because recent audio did not look near-field. Transcript={transcript}, rms={recentRms:F4}, peak={recentPeak:F4}");
                }

                return false;
            }

            if (strictRemoteExactWakeRescue)
            {
                if (peakToRmsRatio < requiredPeakToRmsRatio &&
                    !allowCompactExactShortRemoteRescue &&
                    !allowFrontHeavyExactShortRemoteRescue &&
                    !allowRejectedLocalExactShortSupport)
                {
                    if (Application.isEditor || Debug.isDebugBuild)
                    {
                        Debug.Log(
                            $"[WakeWord] Ignored exact short remote wake transcript because recent peak-to-rms ratio was too low. Transcript={transcript}, rms={recentRms:F4}, peak={recentPeak:F4}, peakToRms={peakToRmsRatio:F2}, requiredPeakToRms={requiredPeakToRmsRatio:F2}");
                    }

                    return false;
                }
            }

            if (allowCompactExactShortRemoteRescue)
            {
                if (Application.isEditor || Debug.isDebugBuild)
                {
                    Debug.Log(
                        $"[WakeWord] Accepted exact short remote wake transcript with compact rescue. Transcript={transcript}, rms={recentRms:F4}, peak={recentPeak:F4}, peakToRms={peakToRmsRatio:F2}");
                }

                return true;
            }

            if (allowRejectedLocalExactShortSupport)
            {
                if (Application.isEditor || Debug.isDebugBuild)
                {
                    Debug.Log(
                        $"[WakeWord] Accepted exact short remote wake transcript with paired local-keyword support. Transcript={transcript}, localTranscript={lastRejectedExactShortLocalKeywordTranscript}, rms={recentRms:F4}, peak={recentPeak:F4}, peakToRms={peakToRmsRatio:F2}");
                }

                return true;
            }

            if (allowFrontHeavyExactShortRemoteRescue)
            {
                if (Application.isEditor || Debug.isDebugBuild)
                {
                    Debug.Log(
                        $"[WakeWord] Accepted exact short remote wake transcript with front-heavy rescue. Transcript={transcript}, rms={recentRms:F4}, peak={recentPeak:F4}, peakToRms={peakToRmsRatio:F2}");
                }

                return true;
            }

            if (Application.isEditor || Debug.isDebugBuild)
            {
                Debug.Log(
                    $"[WakeWord] Accepted short wake transcript after near-field verification. Transcript={transcript}, rms={recentRms:F4}, peak={recentPeak:F4}");
            }

            return true;
        }

        private bool CanAcceptShortWakeTranscriptAliasFallback(
            string transcript,
            float[] recentSamples,
            float recentRms,
            float recentPeak,
            float activeSilenceThreshold)
        {
            if (!IsExactShortRemoteWakeCandidate(transcript) || recentSamples == null || recentSamples.Length == 0)
            {
                return false;
            }

            bool localKeywordActive = IsLocalKeywordRecognizerActive();
            float peakToRmsRatio = recentPeak / Mathf.Max(recentRms, 0.0001f);
            float fallbackRequiredRms = Mathf.Max(activeSilenceThreshold * 0.72f, ShortWakeTranscriptVerificationMinRms * 0.72f, 0.00095f);
            float fallbackRequiredPeak = Mathf.Max(activeSilenceThreshold * 4.8f, ShortWakeTranscriptVerificationMinPeak * 0.72f, 0.0072f);
            if (localKeywordActive)
            {
                fallbackRequiredRms = Mathf.Max(fallbackRequiredRms, activeSilenceThreshold * 0.9f, 0.0012f);
                fallbackRequiredPeak = Mathf.Max(fallbackRequiredPeak, activeSilenceThreshold * 5.6f, 0.0105f);
            }

            if (recentRms < fallbackRequiredRms || recentPeak < fallbackRequiredPeak)
            {
                return false;
            }

            float fallbackRequiredPeakToRmsRatio = localKeywordActive ? 4.28f : 4.05f;
            if (peakToRmsRatio < fallbackRequiredPeakToRmsRatio)
            {
                return false;
            }

            if (!LooksLikeFlatAmbientWakeAudio(recentSamples, monitoringSampleRate))
            {
                return !localKeywordActive || peakToRmsRatio >= 4.45f;
            }

            return peakToRmsRatio >= (localKeywordActive ? 4.62f : 4.35f) &&
                   recentPeak >= fallbackRequiredPeak * (localKeywordActive ? 1.18f : 1.12f);
        }

        private bool CanAcceptFrontHeavyExactShortRemoteWakeTranscript(
            string transcript,
            float[] recentSamples,
            float recentRms,
            float recentPeak,
            float activeSilenceThreshold,
            float strictRequiredRms,
            float strictRequiredPeak)
        {
            if (!IsExactShortRemoteWakeCandidate(transcript) ||
                recentSamples == null ||
                recentSamples.Length == 0 ||
                !IsLocalKeywordRecognizerActive() ||
                LooksLikeFlatAmbientWakeAudio(recentSamples, monitoringSampleRate))
            {
                return false;
            }

            float rescueRequiredRms = Mathf.Max(
                activeSilenceThreshold * 1.18f,
                strictRequiredRms * 0.82f,
                RemoteWakeRecognitionExactShortFrontHeavyRescueMinRms);
            float rescueRequiredPeak = Mathf.Max(
                activeSilenceThreshold * 8.1f,
                strictRequiredPeak * 0.74f,
                RemoteWakeRecognitionExactShortFrontHeavyRescueMinPeak);
            if (recentRms < rescueRequiredRms || recentPeak < rescueRequiredPeak)
            {
                return false;
            }

            float peakToRmsRatio = recentPeak / Mathf.Max(recentRms, 0.0001f);
            if (peakToRmsRatio < RemoteWakeRecognitionExactShortFrontHeavyRescueMinPeakToRmsRatio)
            {
                return false;
            }

            if (!HasSubstantialSpeechContentForRemoteWakeRecognition(
                    recentSamples,
                    monitoringSampleRate,
                    activeSilenceThreshold,
                    RemoteWakeRecognitionLocalKeywordActiveShortMinActiveFrameCount,
                    RemoteWakeRecognitionLocalKeywordActiveShortMinActiveFrameFraction))
            {
                return false;
            }

            return HasFrontHeavySpeechProfileForShortWake(recentSamples, monitoringSampleRate, activeSilenceThreshold);
        }

        private bool CanAcceptCompactExactShortRemoteWakeTranscript(
            string transcript,
            float[] recentSamples,
            float recentRms,
            float recentPeak,
            float activeSilenceThreshold,
            float strictRequiredRms,
            float strictRequiredPeak)
        {
            if (!IsExactShortStrictLocalKeyword(transcript) ||
                recentSamples == null ||
                recentSamples.Length == 0 ||
                !IsLocalKeywordRecognizerActive() ||
                LooksLikeFlatAmbientWakeAudio(recentSamples, monitoringSampleRate))
            {
                return false;
            }

            float rescueRequiredRms = Mathf.Max(
                activeSilenceThreshold * 1.05f,
                strictRequiredRms * 0.74f,
                RemoteWakeRecognitionExactShortCompactRescueMinRms);
            float rescueRequiredPeak = Mathf.Max(
                activeSilenceThreshold * 5.05f,
                strictRequiredPeak * 0.5f,
                RemoteWakeRecognitionExactShortCompactRescueMinPeak);
            if (recentRms < rescueRequiredRms || recentPeak < rescueRequiredPeak)
            {
                return false;
            }

            float peakToRmsRatio = recentPeak / Mathf.Max(recentRms, 0.0001f);
            if (peakToRmsRatio < RemoteWakeRecognitionExactShortCompactRescueMinPeakToRmsRatio)
            {
                return false;
            }

            bool hasCompactSpeechContent = HasSubstantialSpeechContentForRemoteWakeRecognition(
                recentSamples,
                monitoringSampleRate,
                activeSilenceThreshold,
                RemoteWakeRecognitionLocalKeywordActiveShortMinActiveFrameCount,
                RemoteWakeRecognitionLocalKeywordActiveShortMinActiveFrameFraction);
            if (hasCompactSpeechContent)
            {
                return true;
            }

            return HasFrontHeavySpeechProfileForShortWake(recentSamples, monitoringSampleRate, activeSilenceThreshold);
        }

        private bool IsIgnorableWakeOnlyRemainderCharacter(char character)
        {
            switch (character)
            {
                case '啊':
                case '呀':
                case '哇':
                case '喂':
                case '欸':
                case '诶':
                case '呢':
                case '嘛':
                case '吗':
                    return true;
                default:
                    return false;
            }
        }

        private bool IsRemoteWakeOnlyTranscriptDisallowedWhileLocalKeywordActive(string transcript, string commandText)
        {
            if (!IsLocalKeywordRecognizerActive())
            {
                return false;
            }

            if (!LooksLikeWakeOnlyTranscriptWithMinorNoise(transcript))
            {
                return false;
            }

            string normalizedCommand = NormalizeWakeWordComparableText(commandText);
            if (!string.IsNullOrWhiteSpace(normalizedCommand))
            {
                return false;
            }

            return !IsExactShortRemoteWakeCandidate(transcript);
        }

        private bool TryExtractFuzzyWakeCommand(string normalizedSource, out string commandText)
        {
            commandText = null;
            if (string.IsNullOrWhiteSpace(normalizedSource) || normalizedSource.Length < 2)
            {
                return false;
            }

            int maxProbeIndex = Mathf.Min(1, normalizedSource.Length - 2);
            for (int index = 0; index <= maxProbeIndex; index++)
            {
                char first = normalizedSource[index];
                char second = normalizedSource[index + 1];
                if (!IsWakeWordLeadingCharacter(first) || !IsWakeWordTrailingCharacter(second))
                {
                    continue;
                }

                if (!IsWakeWordPrefixContextPlausible(normalizedSource, index))
                {
                    continue;
                }

                string matchedWakeToken = normalizedSource.Substring(index, 2);
                if (!IsPreferredShortWakeWordVariant(matchedWakeToken))
                {
                    continue;
                }

                string extractedCommand = normalizedSource.Substring(index + 2).Trim();
                if (IsRemoteTranscriptWakeWordVariant(matchedWakeToken) &&
                    !string.IsNullOrWhiteSpace(extractedCommand) &&
                    !IsAcceptableRemoteWakeAliasCommandText(extractedCommand))
                {
                    continue;
                }

                commandText = extractedCommand;
                return true;
            }

            return false;
        }

        private bool IsWakeWordLeadingCharacter(char character)
        {
            switch (character)
            {
                case '爱':
                case '艾':
                    return true;
                default:
                    return false;
            }
        }

        private bool IsWakeWordTrailingCharacter(char character)
        {
            switch (character)
            {
                case '莉':
                case '丽':
                    return true;
                default:
                    return false;
            }
        }

        private string SanitizeWakeTranscriptCandidate(string transcript, out string filterReason)
        {
            filterReason = null;
            if (string.IsNullOrWhiteSpace(transcript))
            {
                return null;
            }

            string trimmedTranscript = transcript.Trim();
            bool containsCjkCharacter = false;
            bool containsLatinLetter = false;

            for (int index = 0; index < trimmedTranscript.Length; index++)
            {
                char character = trimmedTranscript[index];
                if (char.IsWhiteSpace(character) ||
                    IsIgnorableWakeWordCharacter(character) ||
                    char.IsPunctuation(character))
                {
                    continue;
                }

                if (IsWakeTranscriptCjkCharacter(character))
                {
                    containsCjkCharacter = true;
                    continue;
                }

                if (char.IsDigit(character))
                {
                    continue;
                }

                if (IsWakeTranscriptLatinLetter(character))
                {
                    containsLatinLetter = true;
                    continue;
                }

                filterReason = "unexpected non-CJK script";
                return trimmedTranscript;
            }

            if (!containsCjkCharacter && containsLatinLetter)
            {
                filterReason = "latin-only transcript";
                return trimmedTranscript;
            }

            return trimmedTranscript;
        }

        private bool IsLowPriorityWakeTranscriptCandidate(string transcript)
        {
            SanitizeWakeTranscriptCandidate(transcript, out string filterReason);
            return !string.IsNullOrWhiteSpace(filterReason);
        }

        private bool ShouldLogWakeTranscriptCandidateVerbatim(string transcript)
        {
            if (string.IsNullOrWhiteSpace(transcript))
            {
                return false;
            }

            if (TryExtractWakeCommand(transcript, out _))
            {
                return true;
            }

            if (LooksLikeWakeOnlyTranscriptWithMinorNoise(transcript))
            {
                return true;
            }

            string normalizedTranscript = NormalizeWakeWordComparableText(transcript);
            if (string.IsNullOrWhiteSpace(normalizedTranscript))
            {
                return false;
            }

            foreach (string wakeToken in EnumerateTranscriptWakeWords())
            {
                string normalizedWakeToken = NormalizeWakeWordComparableText(wakeToken);
                if (!string.IsNullOrWhiteSpace(normalizedWakeToken) &&
                    normalizedTranscript.IndexOf(normalizedWakeToken, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        private bool IsWakeTranscriptCjkCharacter(char character)
        {
            return (character >= 0x3400 && character <= 0x4DBF) ||
                   (character >= 0x4E00 && character <= 0x9FFF) ||
                   (character >= 0xF900 && character <= 0xFAFF);
        }

        private bool IsWakeTranscriptLatinLetter(char character)
        {
            return (character >= 'a' && character <= 'z') ||
                   (character >= 'A' && character <= 'Z');
        }

        private string NormalizeWakeWordComparableText(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return string.Empty;
            }

            StringBuilder builder = new StringBuilder(text.Length);
            for (int index = 0; index < text.Length; index++)
            {
                char character = text[index];
                if (char.IsWhiteSpace(character) || IsIgnorableWakeWordCharacter(character))
                {
                    continue;
                }

                builder.Append(char.ToLowerInvariant(character));
            }

            return builder.ToString();
        }

        private bool IsIgnorableWakeWordCharacter(char character)
        {
            switch (character)
            {
                case '，':
                case ',':
                case '。':
                case '.':
                case '！':
                case '!':
                case '？':
                case '?':
                case '：':
                case ':':
                case '、':
                case '~':
                case '·':
                case '-':
                case '_':
                case '/':
                case '\\':
                case '\'':
                case '"':
                case '(':
                case ')':
                case '（':
                case '）':
                case '[':
                case ']':
                case '【':
                case '】':
                case '<':
                case '>':
                case '《':
                case '》':
                    return true;
                default:
                    return false;
            }
        }

        private IEnumerable<string> EnumerateWakeWords()
        {
            HashSet<string> yielded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (!string.IsNullOrWhiteSpace(wakeWord))
            {
                string normalizedWakeWord = wakeWord.Trim();
                if (yielded.Add(normalizedWakeWord))
                {
                    yield return normalizedWakeWord;
                }
            }

            if (wakeWordAliases != null)
            {
                for (int index = 0; index < wakeWordAliases.Length; index++)
                {
                    string alias = wakeWordAliases[index]?.Trim();
                    if (!string.IsNullOrWhiteSpace(alias) && yielded.Add(alias))
                    {
                        yield return alias;
                    }
                }
            }

            for (int index = 0; index < DefaultWakeWordAliases.Length; index++)
            {
                string alias = DefaultWakeWordAliases[index];
                if (yielded.Add(alias))
                {
                    yield return alias;
                }
            }
        }

        private IEnumerable<string> EnumerateTranscriptWakeWords()
        {
            HashSet<string> yielded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string wakeVariant in EnumerateStrictLocalWakeWords())
            {
                string normalized = wakeVariant?.Trim();
                if (!string.IsNullOrWhiteSpace(normalized) && yielded.Add(normalized))
                {
                    yield return normalized;
                }
            }

            for (int index = 0; index < RemoteTranscriptWakeWordAliases.Length; index++)
            {
                string normalized = RemoteTranscriptWakeWordAliases[index]?.Trim();
                if (!string.IsNullOrWhiteSpace(normalized) && yielded.Add(normalized))
                {
                    yield return normalized;
                }
            }
        }

        private bool IsRemoteTranscriptWakeWordVariant(string value)
        {
            string normalizedComparable = NormalizeWakeWordComparableText(value);
            if (string.IsNullOrWhiteSpace(normalizedComparable))
            {
                return false;
            }

            for (int index = 0; index < RemoteTranscriptWakeWordAliases.Length; index++)
            {
                string remoteAlias = NormalizeWakeWordComparableText(RemoteTranscriptWakeWordAliases[index]);
                if (string.Equals(normalizedComparable, remoteAlias, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private bool IsExactShortRemoteWakeCandidate(string transcript)
        {
            return IsExactShortStrictLocalKeyword(transcript) || IsExactShortRemoteTranscriptWakeWordVariant(transcript);
        }

        private bool IsExactShortRemoteTranscriptWakeWordVariant(string transcript)
        {
            string normalizedTranscript = NormalizeWakeWordComparableText(transcript);
            return !string.IsNullOrWhiteSpace(normalizedTranscript) &&
                   normalizedTranscript.Length <= 2 &&
                   IsRemoteTranscriptWakeWordVariant(normalizedTranscript);
        }

        private bool IsAcceptableRemoteWakeAliasCommandText(string commandText)
        {
            string normalizedCommand = CanonicalizeWakeSummonComparableText(commandText);
            if (string.IsNullOrWhiteSpace(normalizedCommand))
            {
                return false;
            }

            for (int index = 0; index < DefaultWakeWordShortPhraseSuffixes.Length; index++)
            {
                string normalizedSuffix = CanonicalizeWakeSummonComparableText(DefaultWakeWordShortPhraseSuffixes[index]);
                if (string.IsNullOrWhiteSpace(normalizedSuffix))
                {
                    continue;
                }

                if (string.Equals(normalizedCommand, normalizedSuffix, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private string[] MergeWakeWordAliases(string keyword, string[] configuredAliases)
        {
            HashSet<string> merged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void AddAlias(string value)
            {
                string normalized = value?.Trim();
                if (!string.IsNullOrWhiteSpace(normalized))
                {
                    merged.Add(normalized);
                }
            }

            AddAlias(keyword);

            if (configuredAliases != null)
            {
                for (int index = 0; index < configuredAliases.Length; index++)
                {
                    AddAlias(configuredAliases[index]);
                }
            }

            for (int index = 0; index < DefaultWakeWordAliases.Length; index++)
            {
                AddAlias(DefaultWakeWordAliases[index]);
            }

            return merged.ToArray();
        }

        private string ResolveMicrophoneDevice(string[] availableDevices = null)
        {
            string[] devices = availableDevices ?? GetAvailableMicrophoneDevicesSafe();

            if (backendClient != null)
            {
                string activeDevice = backendClient.CurrentMicrophoneDeviceName;
                if (!string.IsNullOrWhiteSpace(activeDevice) &&
                    !IsMonitoringDeviceBlocked(activeDevice) &&
                    HasMicrophoneDevice(activeDevice, devices))
                {
                    return activeDevice;
                }

                if (backendClient.HasPreferredMicrophoneSelection)
                {
                    string preferredDevice = backendClient.PreferredMicrophoneDeviceName;
                    if (!string.IsNullOrWhiteSpace(preferredDevice) &&
                        !IsMonitoringDeviceBlocked(preferredDevice) &&
                        HasMicrophoneDevice(preferredDevice, devices))
                    {
                        return preferredDevice;
                    }
                }
            }

            if (devices.Length == 0)
            {
                return null;
            }

            string fallbackDevice = null;
            foreach (string device in OrderMonitoringDevicesByPriority(devices))
            {
                if (string.IsNullOrWhiteSpace(device))
                {
                    continue;
                }

                fallbackDevice ??= device;
                if (!IsMonitoringDeviceBlocked(device))
                {
                    return device;
                }
            }

            return fallbackDevice;
        }

        private static string[] GetAvailableMicrophoneDevicesSafe()
        {
            try
            {
                return Microphone.devices ?? Array.Empty<string>();
            }
            catch
            {
                return Array.Empty<string>();
            }
        }

        private static bool HasMicrophoneDevice(string deviceName, string[] devices)
        {
            if (string.IsNullOrWhiteSpace(deviceName) || devices == null || devices.Length == 0)
            {
                return false;
            }

            string normalizedTarget = deviceName.Trim();
            for (int index = 0; index < devices.Length; index++)
            {
                string candidate = devices[index];
                if (!string.IsNullOrWhiteSpace(candidate) &&
                    string.Equals(candidate.Trim(), normalizedTarget, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private IEnumerable<string> OrderMonitoringDevicesByPriority(IEnumerable<string> devices)
        {
            if (devices == null)
            {
                return Array.Empty<string>();
            }

            List<(string DeviceName, int Index)> indexedDevices = devices
                .Where(device => !string.IsNullOrWhiteSpace(device))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select((device, index) => (DeviceName: device, Index: index))
                .ToList();

            return indexedDevices
                .OrderByDescending(entry => GetMonitoringDevicePriorityScore(entry.DeviceName))
                .ThenBy(entry => entry.Index)
                .Select(entry => entry.DeviceName)
                .ToArray();
        }

        private static int GetMonitoringDevicePriorityScore(string deviceName)
        {
            if (string.IsNullOrWhiteSpace(deviceName))
            {
                return int.MinValue;
            }

            string normalized = deviceName.Trim();
            int score = 0;

            if (ContainsAny(normalized, "麦克风阵列", "microphone array", "array"))
            {
                score += 520;
            }

            if (ContainsAny(normalized, "microphone", "mic", "麦克风"))
            {
                score += 220;
            }

            if (ContainsAny(normalized, "realtek"))
            {
                score += 120;
            }

            if (ContainsAny(normalized, "usb", "external", "外置"))
            {
                score += 60;
            }

            if (ContainsAny(normalized, "earpods", "airpods", "headset", "headphone", "bluetooth", "wireless", "耳机", "耳麦", "蓝牙"))
            {
                score += 40;
            }

            if (ContainsAny(normalized, "虚拟", "virtual", "网易虚拟音频设备"))
            {
                score -= 1000;
            }

            return score;
        }

        private static bool CanTryAdditionalMonitoringDevicesAfterOutputRecovery(
            bool hasAdditionalDeviceCandidates,
            int availableMicrophoneDeviceCount)
        {
            return hasAdditionalDeviceCandidates && availableMicrophoneDeviceCount > 0;
        }

        private static bool ShouldAttemptOutputRecoveryAfterMonitoringStartFailure(int availableMicrophoneDeviceCount)
        {
            return availableMicrophoneDeviceCount > 0;
        }

        private static bool ContainsAny(string text, params string[] fragments)
        {
            if (string.IsNullOrWhiteSpace(text) || fragments == null || fragments.Length == 0)
            {
                return false;
            }

            for (int index = 0; index < fragments.Length; index++)
            {
                string fragment = fragments[index];
                if (!string.IsNullOrWhiteSpace(fragment) &&
                    text.IndexOf(fragment, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        private bool IsMonitoringDeviceBlocked(string deviceName)
        {
            string normalized = NormalizeMonitoringDeviceName(deviceName);
            if (string.IsNullOrWhiteSpace(normalized))
            {
                return false;
            }

            if (!monitoringDeviceBlockedUntil.TryGetValue(normalized, out float blockedUntil))
            {
                return false;
            }

            if (Time.unscaledTime >= blockedUntil)
            {
                monitoringDeviceBlockedUntil.Remove(normalized);
                return false;
            }

            return true;
        }

        private void BlockMonitoringDevice(string deviceName, string reason)
        {
            string normalized = NormalizeMonitoringDeviceName(deviceName);
            if (string.IsNullOrWhiteSpace(normalized))
            {
                return;
            }

            monitoringDeviceBlockedUntil[normalized] = Time.unscaledTime + MonitoringDeviceFailureCooldownSeconds;
            if (Application.isEditor || Debug.isDebugBuild)
            {
                string suffix = string.IsNullOrWhiteSpace(reason) ? string.Empty : $", reason={reason}";
                Debug.Log(
                    $"[WakeWord] Temporarily skipped microphone for monitoring. Device={normalized}, cooldown={MonitoringDeviceFailureCooldownSeconds:F1}s{suffix}");
            }
        }

        private void ClearMonitoringDeviceBlock(string deviceName)
        {
            string normalized = NormalizeMonitoringDeviceName(deviceName);
            if (string.IsNullOrWhiteSpace(normalized))
            {
                return;
            }

            monitoringDeviceBlockedUntil.Remove(normalized);
        }

        private static string NormalizeMonitoringDeviceName(string deviceName)
        {
            return string.IsNullOrWhiteSpace(deviceName) ? null : deviceName.Trim();
        }

        private string GetActiveMonitoringDeviceName()
        {
            return !string.IsNullOrWhiteSpace(monitoringDeviceName)
                ? monitoringDeviceName
                : ResolveMicrophoneDevice();
        }

        private float GetActiveSilenceThreshold()
        {
            return AppSettingsLoader.ResolveWakeWordSilenceThreshold(
                appliedSettings,
                GetActiveMonitoringDeviceName(),
                silenceThreshold > 0f ? silenceThreshold : 0.0016f);
        }

        private float GetActiveLocalKeywordThresholdScale()
        {
            return AppSettingsLoader.ResolveWakeWordLocalKeywordThresholdScale(
                appliedSettings,
                GetActiveMonitoringDeviceName(),
                1f);
        }

        private float GetActiveAdaptiveNoiseFloorRmsMultiplier()
        {
            return AppSettingsLoader.ResolveWakeWordAdaptiveNoiseFloorRmsMultiplier(
                appliedSettings,
                GetActiveMonitoringDeviceName(),
                AdaptiveLowLevelShortLocalKeywordNoiseFloorRmsMultiplier);
        }

        private float GetActiveAdaptiveNoiseFloorPeakMultiplier()
        {
            return AppSettingsLoader.ResolveWakeWordAdaptiveNoiseFloorPeakMultiplier(
                appliedSettings,
                GetActiveMonitoringDeviceName(),
                AdaptiveLowLevelShortLocalKeywordNoiseFloorPeakMultiplier);
        }

        private async Task ProcessCapturedSnippetAsync(byte[] wavData, CancellationToken token)
        {
            activeTranscriptionJobs++;
            int recognitionGeneration = wakeRecognitionGeneration;
            bool acquiredRecognitionLock = false;
            bool acquiredTriggerLock = false;

            try
            {
                if (wakeWordRecognitionInProgress || wakeWordTriggerInProgress)
                {
                    return;
                }

                wakeWordRecognitionInProgress = true;
                recognitionGeneration = ++wakeRecognitionGeneration;
                acquiredRecognitionLock = true;
                string transcript = await RecognizeWakeWordTranscriptAsync(wavData, token, recognitionGeneration);
                if (string.IsNullOrWhiteSpace(transcript))
                {
                    nextListenAllowedAt = Mathf.Max(
                        nextListenAllowedAt,
                        Time.unscaledTime + EmptyWakeTranscriptBackoffSeconds);
                    controller?.NotifyWakeWordRecognitionDismissed();
                    return;
                }

                if (token.IsCancellationRequested ||
                    wakeWordTriggerInProgress ||
                    recognitionGeneration != wakeRecognitionGeneration)
                {
                    return;
                }

                if (controller != null && controller.ShouldRestrictWakeWordToLocalKeywordOnly)
                {
                    controller.NotifyWakeWordRecognitionDismissed();
                    return;
                }

                if (!TryExtractWakeCommand(transcript, out string commandText))
                {
                    nextListenAllowedAt = Mathf.Max(
                        nextListenAllowedAt,
                        Time.unscaledTime + IgnoredWakeTranscriptBackoffSeconds);
                    controller?.NotifyWakeWordRecognitionDismissed();
                    return;
                }

                if (IsRemoteWakeOnlyTranscriptDisallowedWhileLocalKeywordActive(transcript, commandText))
                {
                    nextListenAllowedAt = Mathf.Max(
                        nextListenAllowedAt,
                        Time.unscaledTime + IgnoredWakeTranscriptBackoffSeconds);

                    if (Application.isEditor || Debug.isDebugBuild)
                    {
                        Debug.Log($"[WakeWord] Ignored remote wake-only transcript because local keyword recognizer is active: {transcript}");
                    }

                    controller?.NotifyWakeWordRecognitionDismissed();
                    return;
                }

                controller?.NotifyWakeWordRecognitionInProgress();

                if (!IsPlausibleWakeTranscript(transcript, commandText))
                {
                    nextListenAllowedAt = Mathf.Max(
                        nextListenAllowedAt,
                        Time.unscaledTime + IgnoredWakeTranscriptBackoffSeconds);

                    if (Application.isEditor || Debug.isDebugBuild)
                    {
                        Debug.Log($"[WakeWord] Ignored implausible wake transcript: {transcript}");
                    }

                    controller?.NotifyWakeWordRecognitionDismissed();
                    return;
                }

                if (!HasSufficientRecentLevelForAmbiguousWakeOnlyTranscript(transcript, commandText))
                {
                    nextListenAllowedAt = Mathf.Max(
                        nextListenAllowedAt,
                        Time.unscaledTime + IgnoredWakeTranscriptBackoffSeconds);
                    controller?.NotifyWakeWordRecognitionDismissed();
                    return;
                }

                if (!HasSufficientRecentLevelForShortWakeTranscript(transcript, commandText))
                {
                    float shortWakeBackoffSeconds = IsExactShortRemoteWakeCandidate(transcript)
                        ? IgnoredExactShortWakeTranscriptBackoffSeconds
                        : IgnoredWakeTranscriptBackoffSeconds;
                    nextListenAllowedAt = Mathf.Max(
                        nextListenAllowedAt,
                        Time.unscaledTime + shortWakeBackoffSeconds);
                    controller?.NotifyWakeWordRecognitionDismissed();
                    return;
                }

                NormalizeWakeTriggerForDispatch(ref transcript, ref commandText);

                string dedupeKey = BuildWakeTriggerKey(transcript, string.Empty);
                if (ShouldSuppressDuplicateTrigger(dedupeKey))
                {
                    if (Application.isEditor || Debug.isDebugBuild)
                    {
                        Debug.Log($"[WakeWord] Suppressed duplicate trigger: {transcript}");
                    }
                    controller?.NotifyWakeWordRecognitionDismissed();
                    return;
                }

                wakeWordTriggerInProgress = true;
                acquiredTriggerLock = true;
                InvalidatePendingWakeRecognition();
                StopMonitoringMicrophone();
                ClearRejectedExactShortLocalKeyword();
                lastWakeCycleCompletedAt = -999f;
                lastTriggeredWakeKey = dedupeKey;
                lastTriggeredWakeAt = Time.unscaledTime;
                controller?.ArmWakeWordFollowUpSpeakerAnchorFromWav(
                    wavData,
                    GetActiveSilenceThreshold(),
                    transcript);
                Debug.Log($"[WakeWord] Triggered by transcript: {transcript}");
                nextListenAllowedAt = Time.unscaledTime + cooldownSeconds;
                await controller.HandleWakeWordTriggerAsync(transcript, commandText, commandWindowSeconds);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[WakeWord] Transcript processing failed. {exception.Message}");
                controller?.NotifyWakeWordRecognitionDismissed();
            }
            finally
            {
                if (acquiredRecognitionLock && recognitionGeneration == wakeRecognitionGeneration)
                {
                    wakeWordRecognitionInProgress = false;
                }

                if (acquiredTriggerLock)
                {
                    wakeWordTriggerInProgress = false;
                }

                activeTranscriptionJobs = Mathf.Max(0, activeTranscriptionJobs - 1);
            }
        }

        private void ReportMicrophoneWarning(string warning)
        {
            if (string.Equals(lastMicrophoneWarning, warning, StringComparison.Ordinal))
            {
                return;
            }

            lastMicrophoneWarning = warning;
            Debug.LogWarning($"[WakeWord] {warning}");
        }

#if (UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN) && !UNITY_WEBGL
        private bool IsLocalKeywordRecognizerActive()
        {
            return localKeywordRecognizer != null && localKeywordRecognizer.IsRunning;
        }

        private void EnsureLocalKeywordRecognizerState()
        {
            bool microphoneAvailable = TryGetAvailableWakeWordMicrophone(out _, out string microphoneWarning);
            bool outputRecoveryBlocked = IsMonitoringOutputRecoveryBlocked(out _);
            bool shouldRun =
                loopRunning &&
                listeningEnabled &&
                backendClient != null &&
                controller != null &&
                !wakeWordTriggerInProgress &&
                Time.unscaledTime >= listeningSuspendedUntil &&
                (!controller.IsBusyForWakeWord || controller.CanAcceptVoiceInputWhileBusy) &&
                microphoneAvailable &&
                !outputRecoveryBlocked;

            if (!shouldRun)
            {
                if (outputRecoveryBlocked)
                {
                    ReportMicrophoneWarning("Unity 音频输出设备初始化失败，唤醒监听正在等待音频系统恢复。");
                }
                else if (!microphoneAvailable && !string.IsNullOrWhiteSpace(microphoneWarning))
                {
                    ReportMicrophoneWarning(microphoneWarning);
                }

                if (localKeywordRecognizer != null)
                {
                    StopLocalKeywordRecognizer();
                }

                return;
            }

            lastMicrophoneWarning = null;

            if (localKeywordRecognizer == null)
            {
                StartLocalKeywordRecognizer();
            }
        }

        private void StartLocalKeywordRecognizer()
        {
            StopLocalKeywordRecognizer();

            if (!listeningEnabled)
            {
                return;
            }

            string[] phrases = BuildLocalKeywordRecognizerPhrases();
            if (phrases == null || phrases.Length == 0)
            {
                return;
            }

            try
            {
                localKeywordPhrases = phrases;
                localKeywordRecognizer = new KeywordRecognizer(localKeywordPhrases, ConfidenceLevel.Low);
                localKeywordRecognizer.OnPhraseRecognized += OnLocalKeywordPhraseRecognized;
                localKeywordRecognizer.Start();

                if (Application.isEditor || Debug.isDebugBuild)
                {
                    Debug.Log($"[WakeWord] Local keyword recognizer started with {localKeywordPhrases.Length} phrases.");
                    if (localKeywordPhrases.Length <= 8 &&
                        localKeywordPhrases.Length != lastLoggedSuspiciousLocalKeywordPhraseCount)
                    {
                        lastLoggedSuspiciousLocalKeywordPhraseCount = localKeywordPhrases.Length;
                        Debug.LogWarning(
                            $"[WakeWord] Local keyword recognizer phrase set looks smaller than expected: {string.Join(", ", localKeywordPhrases)}");
                    }
                }
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[WakeWord] Failed to start local keyword recognizer. {exception.Message}");
                StopLocalKeywordRecognizer();
            }
        }

        private void StopLocalKeywordRecognizer()
        {
            if (localKeywordRecognizer != null)
            {
                try
                {
                    localKeywordRecognizer.OnPhraseRecognized -= OnLocalKeywordPhraseRecognized;
                    if (localKeywordRecognizer.IsRunning)
                    {
                        localKeywordRecognizer.Stop();
                    }

                    localKeywordRecognizer.Dispose();
                }
                catch
                {
                }
            }

            localKeywordRecognizer = null;
            localKeywordPhrases = Array.Empty<string>();
        }

        private string[] BuildLocalKeywordRecognizerPhrases()
        {
            HashSet<string> phrases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void AddPhrase(string value)
            {
                string normalized = value?.Trim();
                if (!string.IsNullOrWhiteSpace(normalized) && normalized.Length <= 8)
                {
                    phrases.Add(normalized);
                }
            }

            string[] strictWakeWords = EnumerateStrictLocalWakeWords()
                .Where(value => !string.IsNullOrWhiteSpace(value) && value.Trim().Length <= 6)
                .ToArray();

            foreach (string wake in strictWakeWords)
            {
                string normalizedWake = wake.Trim();
                AddPhrase(normalizedWake);

                if (normalizedWake.Length > 2)
                {
                    continue;
                }

                for (int suffixIndex = 0; suffixIndex < LocalKeywordRecognizerShortPhraseSuffixes.Length; suffixIndex++)
                {
                    AddPhrase($"{normalizedWake}{LocalKeywordRecognizerShortPhraseSuffixes[suffixIndex]}");
                }

                for (int leadInIndex = 0; leadInIndex < LocalKeywordRecognizerLeadInPhrases.Length; leadInIndex++)
                {
                    AddPhrase($"{LocalKeywordRecognizerLeadInPhrases[leadInIndex]}{normalizedWake}");
                }
            }

            for (int aliasIndex = 0; aliasIndex < RemoteTranscriptWakeWordAliases.Length; aliasIndex++)
            {
                string normalizedAlias = RemoteTranscriptWakeWordAliases[aliasIndex]?.Trim();
                if (string.IsNullOrWhiteSpace(normalizedAlias) || normalizedAlias.Length > 2)
                {
                    continue;
                }

                AddPhrase(normalizedAlias);
            }

            if (phrases.Count == 0)
            {
                AddPhrase("爱丽");
                AddPhrase("爱莉");
            }

            return phrases
                .OrderBy(value => value.Length)
                .ThenBy(value => value, StringComparer.Ordinal)
                .ToArray();
        }

        private IEnumerable<string> EnumerateCorePreferredShortWakeWords()
        {
            HashSet<string> yielded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void AddValue(string value)
            {
                string normalized = value?.Trim();
                if (!string.IsNullOrWhiteSpace(normalized) &&
                    normalized.Length == 2 &&
                    IsPreferredShortWakeWordVariant(normalized) &&
                    IsCoreShortWakeWordVariant(normalized))
                {
                    yielded.Add(normalized);
                }
            }

            AddValue(wakeWord);

            if (wakeWordAliases != null)
            {
                for (int index = 0; index < wakeWordAliases.Length; index++)
                {
                    AddValue(wakeWordAliases[index]);
                }
            }

            for (int index = 0; index < PreferredShortWakeWordAliases.Length; index++)
            {
                AddValue(PreferredShortWakeWordAliases[index]);
            }

            if (yielded.Count == 0)
            {
                yield return "爱丽";
                yield return "爱莉";
                yield break;
            }

            foreach (string value in yielded)
            {
                yield return value;
            }
        }

        private IEnumerable<string> EnumeratePreferredShortWakeWords()
        {
            HashSet<string> yielded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void AddValue(string value)
            {
                string normalized = value?.Trim();
                if (!string.IsNullOrWhiteSpace(normalized) &&
                    normalized.Length == 2 &&
                    IsPreferredShortWakeWordVariant(normalized))
                {
                    yielded.Add(normalized);
                }
            }

            AddValue(wakeWord);

            if (wakeWordAliases != null)
            {
                for (int index = 0; index < wakeWordAliases.Length; index++)
                {
                    AddValue(wakeWordAliases[index]);
                }
            }

            for (int index = 0; index < PreferredShortWakeWordAliases.Length; index++)
            {
                AddValue(PreferredShortWakeWordAliases[index]);
            }

            if (yielded.Count == 0)
            {
                yield return "爱丽";
                yield return "爱莉";
                yield break;
            }

            foreach (string value in yielded)
            {
                yield return value;
            }
        }

        private bool IsPreferredShortWakeWordVariant(string value)
        {
            string normalizedComparable = NormalizeWakeWordComparableText(value);
            if (string.IsNullOrWhiteSpace(normalizedComparable) || normalizedComparable.Length != 2)
            {
                return false;
            }

            for (int index = 0; index < PreferredShortWakeWordAliases.Length; index++)
            {
                string preferredAlias = NormalizeWakeWordComparableText(PreferredShortWakeWordAliases[index]);
                if (string.Equals(normalizedComparable, preferredAlias, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private bool IsCoreShortWakeWordVariant(string value)
        {
            string normalizedComparable = NormalizeWakeWordComparableText(value);
            return !string.IsNullOrWhiteSpace(normalizedComparable) &&
                   normalizedComparable.Length == 2 &&
                   normalizedComparable[0] == '爱';
        }

        private bool IsAmbiguousShortLocalKeywordVariant(string value)
        {
            return IsExactShortStrictLocalKeyword(value) && !IsCoreShortWakeWordVariant(value);
        }

        private bool PassesAmbiguousShortLocalKeywordConfidenceGate(
            string transcript,
            ConfidenceLevel confidence,
            float rms,
            float peak,
            float peakToRmsRatio)
        {
            if (!IsAmbiguousShortLocalKeywordVariant(transcript) || confidence == ConfidenceLevel.High)
            {
                return true;
            }

            return rms >= AmbiguousExactShortLocalKeywordMediumConfidenceMinRms &&
                   peak >= AmbiguousExactShortLocalKeywordMediumConfidenceMinPeak &&
                   peakToRmsRatio >= AmbiguousExactShortLocalKeywordMediumConfidenceMinPeakToRmsRatio;
        }

        private IEnumerable<string> EnumerateStrictLocalWakeWords()
        {
            HashSet<string> yielded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void AddValue(string value)
            {
                string normalized = value?.Trim();
                if (!string.IsNullOrWhiteSpace(normalized) && IsStrictLocalWakeWordVariant(normalized))
                {
                    yielded.Add(normalized);
                }
            }

            AddValue(wakeWord);

            if (wakeWordAliases != null)
            {
                for (int index = 0; index < wakeWordAliases.Length; index++)
                {
                    AddValue(wakeWordAliases[index]);
                }
            }

            for (int index = 0; index < StrictLocalWakeWordAliases.Length; index++)
            {
                AddValue(StrictLocalWakeWordAliases[index]);
            }

            return yielded;
        }

        private bool IsStrictLocalWakeWordVariant(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return false;
            }

            string normalizedComparable = NormalizeWakeWordComparableText(value);
            if (normalizedComparable.Length == 0)
            {
                return false;
            }

            string normalizedKeyword = NormalizeWakeWordComparableText(wakeWord);
            if (!string.IsNullOrWhiteSpace(normalizedKeyword) &&
                string.Equals(normalizedComparable, normalizedKeyword, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            for (int index = 0; index < StrictLocalWakeWordAliases.Length; index++)
            {
                string strictAlias = NormalizeWakeWordComparableText(StrictLocalWakeWordAliases[index]);
                if (string.Equals(normalizedComparable, strictAlias, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private bool IsExactShortStrictLocalKeyword(string transcript)
        {
            string normalizedTranscript = NormalizeWakeWordComparableText(transcript);
            return !string.IsNullOrWhiteSpace(normalizedTranscript) &&
                   normalizedTranscript.Length <= 2 &&
                   IsPreferredShortWakeWordVariant(normalizedTranscript);
        }

        private bool CanBypassBriefListenBackoffForExactShortLocalKeyword(string transcript)
        {
            if (!IsExactShortStrictLocalKeyword(transcript) ||
                Time.unscaledTime >= nextListenAllowedAt)
            {
                return false;
            }

            float remainingBackoff = nextListenAllowedAt - Time.unscaledTime;
            return remainingBackoff > 0f &&
                   remainingBackoff <= ExactShortLocalKeywordBriefBackoffBypassMaxRemainingSeconds;
        }

        private bool HasSpeechLikeBurstForRelaxedLocalKeyword(float[] samples, float rms, float peak)
        {
            if (samples == null || samples.Length == 0)
            {
                return false;
            }

            if (LooksLikeFlatAmbientWakeAudio(samples, monitoringSampleRate))
            {
                return false;
            }

            float peakToRmsRatio = peak / Mathf.Max(rms, 0.0001f);
            return peakToRmsRatio >= ExactShortLocalKeywordMinPeakToRmsRatio;
        }

        private bool HasAdaptiveSpeechLikeBurstForLowLevelShortKeyword(float[] samples, float rms, float peak)
        {
            if (samples == null || samples.Length == 0)
            {
                return false;
            }

            if (LooksLikeFlatAmbientWakeAudio(samples, monitoringSampleRate))
            {
                return false;
            }

            float peakToRmsRatio = peak / Mathf.Max(rms, 0.0001f);
            return peakToRmsRatio >= AdaptiveLowLevelShortLocalKeywordSpeechLikeMinPeakToRmsRatio;
        }

        private bool HasReliableNearFieldShortLocalKeywordSignature(
            float[] samples,
            float rms,
            float peak,
            float activeSilenceThreshold)
        {
            if (samples == null || samples.Length == 0 || monitoringSampleRate <= 0)
            {
                return false;
            }

            float requiredRms = Mathf.Max(
                activeSilenceThreshold * 1.32f,
                ExactShortLocalKeywordNearFieldSignatureMinRms);
            float requiredPeak = Mathf.Max(
                activeSilenceThreshold * 6.4f,
                ExactShortLocalKeywordNearFieldSignatureMinPeak);
            if (rms < requiredRms || peak < requiredPeak)
            {
                return false;
            }

            float peakToRmsRatio = peak / Mathf.Max(rms, 0.0001f);
            if (peakToRmsRatio < ExactShortLocalKeywordNearFieldSignatureMinPeakToRmsRatio)
            {
                return false;
            }

            if (!HasDominantNearFieldWakeEnvelope(samples, monitoringSampleRate, activeSilenceThreshold))
            {
                return false;
            }

            bool hasCompactSpeechContent = HasSubstantialSpeechContentForRemoteWakeRecognition(
                samples,
                monitoringSampleRate,
                activeSilenceThreshold,
                ExactShortLocalKeywordFocusedNearFieldCompactMinActiveFrameCount,
                ExactShortLocalKeywordFocusedNearFieldCompactMinActiveFrameFraction);
            return hasCompactSpeechContent ||
                   HasFrontHeavySpeechProfileForShortWake(samples, monitoringSampleRate, activeSilenceThreshold);
        }

        private static bool HasDominantNearFieldWakeEnvelope(
            float[] samples,
            int sampleRate,
            float activeSilenceThreshold)
        {
            if (samples == null || samples.Length == 0 || sampleRate <= 0)
            {
                return false;
            }

            int frameSize = Mathf.Max(128, Mathf.RoundToInt(sampleRate * 0.02f));
            int hopSize = Mathf.Max(64, Mathf.RoundToInt(sampleRate * 0.01f));
            if (samples.Length < frameSize * 4)
            {
                return false;
            }

            List<float> frameRms = new List<float>();
            for (int start = 0; start <= samples.Length - frameSize; start += hopSize)
            {
                double sum = 0d;
                for (int index = 0; index < frameSize; index++)
                {
                    float sample = samples[start + index];
                    sum += sample * sample;
                }

                frameRms.Add(Mathf.Sqrt((float)(sum / frameSize)));
            }

            if (frameRms.Count < 5)
            {
                return false;
            }

            List<float> sortedFrameRms = frameRms.OrderBy(value => value).ToList();
            float peakFrameRms = frameRms.Max();
            float lowerQuartileRms = sortedFrameRms[Mathf.Clamp(
                Mathf.RoundToInt((sortedFrameRms.Count - 1) * 0.25f),
                0,
                sortedFrameRms.Count - 1)];
            float activeFrameThreshold = Mathf.Max(
                activeSilenceThreshold * 1.12f,
                peakFrameRms * 0.28f,
                0.00135f);

            List<int> activeFrameIndices = new List<int>();
            List<float> activeFrameEnergy = new List<float>();
            for (int index = 0; index < frameRms.Count; index++)
            {
                if (frameRms[index] >= activeFrameThreshold)
                {
                    activeFrameIndices.Add(index);
                    activeFrameEnergy.Add(frameRms[index]);
                }
            }

            if (activeFrameIndices.Count < ExactShortLocalKeywordFocusedNearFieldCompactMinActiveFrameCount)
            {
                return false;
            }

            float activeFrameFraction = activeFrameIndices.Count / (float)frameRms.Count;
            if (activeFrameFraction > ExactShortLocalKeywordNearFieldSignatureMaxActiveFrameFraction)
            {
                return false;
            }

            int firstActiveFrame = activeFrameIndices[0];
            int lastActiveFrame = activeFrameIndices[activeFrameIndices.Count - 1];
            float activeSpanFraction = (lastActiveFrame - firstActiveFrame + 1) / (float)frameRms.Count;
            if (activeSpanFraction > ExactShortLocalKeywordNearFieldSignatureMaxActiveSpanFraction)
            {
                return false;
            }

            float burstRatio = peakFrameRms / Mathf.Max(
                lowerQuartileRms,
                activeSilenceThreshold * 0.75f,
                0.00085f);
            if (burstRatio < ExactShortLocalKeywordNearFieldSignatureMinBurstRatio)
            {
                return false;
            }

            float totalActiveEnergy = 0f;
            for (int index = 0; index < activeFrameEnergy.Count; index++)
            {
                totalActiveEnergy += activeFrameEnergy[index];
            }

            if (totalActiveEnergy <= 0f)
            {
                return false;
            }

            activeFrameEnergy.Sort((left, right) => right.CompareTo(left));
            float topFrameEnergy = 0f;
            int topFrameCount = Mathf.Min(3, activeFrameEnergy.Count);
            for (int index = 0; index < topFrameCount; index++)
            {
                topFrameEnergy += activeFrameEnergy[index];
            }

            return topFrameEnergy / totalActiveEnergy >=
                   ExactShortLocalKeywordNearFieldSignatureMinTopFrameEnergyFraction;
        }

        private bool HasFrontHeavySpeechProfileForShortWake(float[] samples, int sampleRate, float activeSilenceThreshold)
        {
            if (samples == null || samples.Length == 0 || sampleRate <= 0)
            {
                return false;
            }

            int frameSize = Mathf.Max(128, Mathf.RoundToInt(sampleRate * 0.02f));
            int hopSize = Mathf.Max(64, Mathf.RoundToInt(sampleRate * 0.01f));
            if (samples.Length < frameSize * 4)
            {
                return false;
            }

            List<float> frameRms = new List<float>();
            for (int start = 0; start <= samples.Length - frameSize; start += hopSize)
            {
                double sum = 0d;
                for (int index = 0; index < frameSize; index++)
                {
                    float sample = samples[start + index];
                    sum += sample * sample;
                }

                frameRms.Add(Mathf.Sqrt((float)(sum / frameSize)));
            }

            if (frameRms.Count < 5)
            {
                return false;
            }

            float peakFrameRms = frameRms.Max();
            float activeFrameThreshold = Mathf.Max(activeSilenceThreshold * 1.06f, peakFrameRms * 0.2f, 0.00105f);
            List<int> activeFrameIndices = new List<int>();
            for (int index = 0; index < frameRms.Count; index++)
            {
                if (frameRms[index] >= activeFrameThreshold)
                {
                    activeFrameIndices.Add(index);
                }
            }

            if (activeFrameIndices.Count < RemoteWakeRecognitionLocalKeywordActiveShortMinActiveFrameCount)
            {
                return false;
            }

            float activeFrameFraction = activeFrameIndices.Count / (float)frameRms.Count;
            if (activeFrameFraction < RemoteWakeRecognitionLocalKeywordActiveShortMinActiveFrameFraction)
            {
                return false;
            }

            int firstActiveFrame = activeFrameIndices[0];
            int lastActiveFrame = activeFrameIndices[activeFrameIndices.Count - 1];
            int activeSpanFrameCount = lastActiveFrame - firstActiveFrame + 1;
            if (activeSpanFrameCount < 4)
            {
                return false;
            }

            int peakFrameIndex = frameRms.IndexOf(peakFrameRms);
            int maxPeakFrameIndex = firstActiveFrame + Mathf.CeilToInt(activeSpanFrameCount * RemoteWakeRecognitionExactShortFrontHeavyRescueMaxPeakFrameFraction);
            if (peakFrameIndex > maxPeakFrameIndex)
            {
                return false;
            }

            int splitFrameIndex = firstActiveFrame + Mathf.CeilToInt(activeSpanFrameCount * 0.55f);
            splitFrameIndex = Mathf.Clamp(splitFrameIndex, firstActiveFrame + 1, lastActiveFrame);

            float leadingEnergy = 0f;
            float trailingEnergy = 0f;
            float trailingPeakFrameRms = 0f;
            int trailingActiveFrameCount = 0;
            for (int index = firstActiveFrame; index <= lastActiveFrame; index++)
            {
                if (index < splitFrameIndex)
                {
                    leadingEnergy += frameRms[index];
                    continue;
                }

                trailingEnergy += frameRms[index];
                trailingPeakFrameRms = Mathf.Max(trailingPeakFrameRms, frameRms[index]);
                if (frameRms[index] >= activeFrameThreshold)
                {
                    trailingActiveFrameCount++;
                }
            }

            if (leadingEnergy <= 0f || trailingEnergy <= 0f || trailingActiveFrameCount == 0)
            {
                return false;
            }

            float totalEnergy = leadingEnergy + trailingEnergy;
            float trailingEnergyFraction = trailingEnergy / Mathf.Max(totalEnergy, 0.0001f);
            if (trailingEnergyFraction < RemoteWakeRecognitionExactShortFrontHeavyRescueMinTrailingEnergyFraction)
            {
                return false;
            }

            float leadingToTrailingEnergyRatio = leadingEnergy / Mathf.Max(trailingEnergy, 0.0001f);
            return leadingToTrailingEnergyRatio >= RemoteWakeRecognitionExactShortFrontHeavyRescueMinLeadingToTrailingEnergyRatio &&
                   trailingPeakFrameRms >= activeFrameThreshold * 1.04f;
        }

        private static bool HasCompactCloseTalkWakeEnvelope(
            float[] samples,
            int sampleRate,
            float activeSilenceThreshold)
        {
            if (samples == null || samples.Length == 0 || sampleRate <= 0)
            {
                return false;
            }

            int frameSize = Mathf.Max(128, Mathf.RoundToInt(sampleRate * 0.02f));
            int hopSize = Mathf.Max(64, Mathf.RoundToInt(sampleRate * 0.01f));
            if (samples.Length < frameSize * 4)
            {
                return false;
            }

            List<float> frameRms = new List<float>();
            for (int start = 0; start <= samples.Length - frameSize; start += hopSize)
            {
                double sum = 0d;
                for (int index = 0; index < frameSize; index++)
                {
                    float sample = samples[start + index];
                    sum += sample * sample;
                }

                frameRms.Add(Mathf.Sqrt((float)(sum / frameSize)));
            }

            if (frameRms.Count < 5)
            {
                return false;
            }

            List<float> sortedFrameRms = frameRms.OrderBy(value => value).ToList();
            float peakFrameRms = frameRms.Max();
            float lowerQuartileRms = sortedFrameRms[Mathf.Clamp(
                Mathf.RoundToInt((sortedFrameRms.Count - 1) * 0.25f),
                0,
                sortedFrameRms.Count - 1)];
            float activeFrameThreshold = Mathf.Max(
                activeSilenceThreshold * 1.02f,
                lowerQuartileRms * 1.28f,
                peakFrameRms * 0.17f,
                0.00105f);
            List<int> activeFrameIndices = new List<int>();
            for (int index = 0; index < frameRms.Count; index++)
            {
                if (frameRms[index] >= activeFrameThreshold)
                {
                    activeFrameIndices.Add(index);
                }
            }

            if (activeFrameIndices.Count < 4)
            {
                return false;
            }

            float activeFrameFraction = activeFrameIndices.Count / (float)frameRms.Count;
            if (activeFrameFraction < 0.16f || activeFrameFraction > 0.84f)
            {
                return false;
            }

            int firstActiveFrame = activeFrameIndices[0];
            int lastActiveFrame = activeFrameIndices[activeFrameIndices.Count - 1];
            int activeSpanFrameCount = lastActiveFrame - firstActiveFrame + 1;
            if (activeSpanFrameCount < 4 ||
                activeSpanFrameCount > Mathf.CeilToInt(frameRms.Count * 0.82f))
            {
                return false;
            }

            int peakFrameIndex = frameRms.IndexOf(peakFrameRms);
            int maxPeakFrameIndex = firstActiveFrame + Mathf.CeilToInt(activeSpanFrameCount * 0.82f);
            if (peakFrameIndex > maxPeakFrameIndex)
            {
                return false;
            }

            float totalActiveEnergy = 0f;
            List<float> activeFrameEnergy = new List<float>();
            for (int index = firstActiveFrame; index <= lastActiveFrame; index++)
            {
                if (frameRms[index] < activeFrameThreshold)
                {
                    continue;
                }

                totalActiveEnergy += frameRms[index];
                activeFrameEnergy.Add(frameRms[index]);
            }

            if (totalActiveEnergy <= 0f || activeFrameEnergy.Count < 4)
            {
                return false;
            }

            activeFrameEnergy.Sort((left, right) => right.CompareTo(left));
            float topFrameEnergy = 0f;
            int topFrameCount = Mathf.Min(3, activeFrameEnergy.Count);
            for (int index = 0; index < topFrameCount; index++)
            {
                topFrameEnergy += activeFrameEnergy[index];
            }

            float burstRatio = peakFrameRms / Mathf.Max(lowerQuartileRms, activeSilenceThreshold * 0.8f, 0.0009f);
            return topFrameEnergy / totalActiveEnergy >= 0.4f && burstRatio >= 1.7f;
        }

        private bool CanAcceptMediumConfidenceCompactCloseTalkShortLocalKeyword(
            string transcript,
            ConfidenceLevel confidence,
            float[] samples,
            float rms,
            float peak,
            bool isReplyBargeIn)
        {
            if (isReplyBargeIn ||
                string.IsNullOrWhiteSpace(transcript) ||
                samples == null ||
                samples.Length == 0 ||
                !IsExactShortStrictLocalKeyword(transcript))
            {
                return false;
            }

            if (confidence != ConfidenceLevel.Medium && confidence != ConfidenceLevel.High)
            {
                return false;
            }

            if (LooksLikeFlatAmbientWakeAudio(samples, monitoringSampleRate))
            {
                return false;
            }

            float localKeywordThresholdScale = GetActiveLocalKeywordThresholdScale();
            if (localKeywordThresholdScale > 1.08f)
            {
                return false;
            }

            float activeSilenceThreshold = GetActiveSilenceThreshold();
            float scaledThreshold = Mathf.Clamp(localKeywordThresholdScale * 0.86f, 0.76f, 0.96f);
            float requiredRms = Mathf.Max(
                activeSilenceThreshold * 0.88f,
                ExactShortLocalKeywordFocusedNearFieldMinRms * scaledThreshold,
                0.0036f);
            float requiredPeak = Mathf.Max(
                activeSilenceThreshold * 4.35f,
                ExactShortLocalKeywordFocusedNearFieldMinPeak * scaledThreshold,
                0.0185f);
            if (rms < requiredRms || peak < requiredPeak)
            {
                return false;
            }

            float peakToRmsRatio = peak / Mathf.Max(rms, 0.0001f);
            if (peakToRmsRatio < 3.25f)
            {
                return false;
            }

            bool hasCompactEnvelope = HasCompactCloseTalkWakeEnvelope(
                samples,
                monitoringSampleRate,
                activeSilenceThreshold);
            bool hasCompactSpeechContent = HasSubstantialSpeechContentForRemoteWakeRecognition(
                samples,
                monitoringSampleRate,
                activeSilenceThreshold,
                Mathf.Max(4, ExactShortLocalKeywordFocusedNearFieldCompactMinActiveFrameCount - 1),
                ExactShortLocalKeywordFocusedNearFieldCompactMinActiveFrameFraction * 0.78f);
            bool hasSpeakerLikeVoicing = WakeWordSpeakerVoiceGuard.TryCreateSignature(
                samples,
                monitoringSampleRate,
                activeSilenceThreshold,
                out _);

            return hasSpeakerLikeVoicing &&
                   (hasCompactEnvelope ||
                    hasCompactSpeechContent ||
                    HasFrontHeavySpeechProfileForShortWake(samples, monitoringSampleRate, activeSilenceThreshold));
        }

        private bool CanAcceptNearThresholdShortLocalKeyword(
            string transcript,
            float[] samples,
            float rms,
            float peak,
            float requiredRms,
            float requiredPeak,
            bool isReplyBargeIn)
        {
            if (isReplyBargeIn ||
                string.IsNullOrWhiteSpace(transcript) ||
                samples == null ||
                samples.Length == 0 ||
                !IsExactShortStrictLocalKeyword(transcript))
            {
                return false;
            }

            if (rms < requiredRms * 0.92f || peak < requiredPeak - ExactShortLocalKeywordNearThresholdPeakTolerance)
            {
                return false;
            }

            if (LooksLikeFlatAmbientWakeAudio(samples, monitoringSampleRate))
            {
                return false;
            }

            float peakToRmsRatio = peak / Mathf.Max(rms, 0.0001f);
            return peakToRmsRatio >= ExactShortLocalKeywordNearThresholdMinPeakToRmsRatio;
        }

        private bool CanAcceptFlatAmbientRescuedShortLocalKeyword(
            string transcript,
            float[] samples,
            float rms,
            float peak,
            bool isReplyBargeIn)
        {
            if (isReplyBargeIn ||
                string.IsNullOrWhiteSpace(transcript) ||
                samples == null ||
                samples.Length == 0 ||
                !IsExactShortStrictLocalKeyword(transcript) ||
                !LooksLikeFlatAmbientWakeAudio(samples, monitoringSampleRate))
            {
                return false;
            }

            float activeSilenceThreshold = GetActiveSilenceThreshold();
            float localKeywordThresholdScale = GetActiveLocalKeywordThresholdScale();
            float requiredRms = Mathf.Max(
                activeSilenceThreshold * 0.95f,
                ExactShortLocalKeywordFlatAmbientRescueMinRms * localKeywordThresholdScale);
            float requiredPeak = Mathf.Max(
                activeSilenceThreshold * 11.5f,
                ExactShortLocalKeywordFlatAmbientRescueMinPeak * localKeywordThresholdScale);
            if (rms < requiredRms || peak < requiredPeak)
            {
                return false;
            }

            float peakToRmsRatio = peak / Mathf.Max(rms, 0.0001f);
            return peakToRmsRatio >= ExactShortLocalKeywordFlatAmbientRescueMinPeakToRmsRatio;
        }

        private bool CanAcceptBorderlineCloseTalkShortLocalKeyword(
            string transcript,
            float[] samples,
            float rms,
            float peak,
            float requiredRms,
            float requiredPeak,
            bool isReplyBargeIn)
        {
            if (isReplyBargeIn ||
                string.IsNullOrWhiteSpace(transcript) ||
                samples == null ||
                samples.Length == 0 ||
                !IsExactShortStrictLocalKeyword(transcript) ||
                LooksLikeFlatAmbientWakeAudio(samples, monitoringSampleRate))
            {
                return false;
            }

            float activeSilenceThreshold = GetActiveSilenceThreshold();
            float tightenedRequiredRms = Mathf.Max(requiredRms * 1.12f, activeSilenceThreshold * 1.25f, 0.0048f);
            float toleratedRequiredPeak = Mathf.Max(requiredPeak - ExactShortLocalKeywordBorderlinePeakTolerance, activeSilenceThreshold * 10.4f, 0.0248f);
            if (rms < tightenedRequiredRms || peak < toleratedRequiredPeak)
            {
                return false;
            }

            float peakToRmsRatio = peak / Mathf.Max(rms, 0.0001f);
            return peakToRmsRatio >= ExactShortLocalKeywordBorderlineMinPeakToRmsRatio;
        }

        private bool CanAcceptStrongLevelShortLocalKeywordWithModerateBurst(
            string transcript,
            float[] samples,
            float rms,
            float peak,
            bool isReplyBargeIn)
        {
            if (isReplyBargeIn ||
                string.IsNullOrWhiteSpace(transcript) ||
                samples == null ||
                samples.Length == 0 ||
                !IsExactShortStrictLocalKeyword(transcript))
            {
                return false;
            }

            float activeSilenceThreshold = GetActiveSilenceThreshold();
            float localKeywordThresholdScale = GetActiveLocalKeywordThresholdScale();
            float requiredRms = Mathf.Max(
                activeSilenceThreshold * 1.8f,
                ExactShortLocalKeywordStrongLevelModerateBurstMinRms * localKeywordThresholdScale);
            float requiredPeak = Mathf.Max(
                activeSilenceThreshold * 6.8f,
                ExactShortLocalKeywordStrongLevelModerateBurstMinPeak * localKeywordThresholdScale);
            if (rms < requiredRms || peak < requiredPeak)
            {
                return false;
            }

            if (LooksLikeFlatAmbientWakeAudio(samples, monitoringSampleRate))
            {
                return false;
            }

            float peakToRmsRatio = peak / Mathf.Max(rms, 0.0001f);
            return peakToRmsRatio >= ExactShortLocalKeywordStrongLevelModerateBurstMinPeakToRmsRatio;
        }

        private bool CanAcceptAdaptiveLowLevelShortLocalKeyword(
            string transcript,
            float[] samples,
            float rms,
            float peak,
            bool isReplyBargeIn,
            out float noiseFloorRms,
            out float noiseFloorPeak)
        {
            noiseFloorRms = 0f;
            noiseFloorPeak = 0f;

            if (isReplyBargeIn ||
                string.IsNullOrWhiteSpace(transcript) ||
                samples == null ||
                samples.Length == 0 ||
                !IsExactShortStrictLocalKeyword(transcript))
            {
                return false;
            }

            if (!HasAdaptiveSpeechLikeBurstForLowLevelShortKeyword(samples, rms, peak))
            {
                return false;
            }

            if (!TryGetAdaptiveMonitoringNoiseFloorLevels(
                    AdaptiveLowLevelShortLocalKeywordNoiseFloorWindowSeconds,
                    out noiseFloorRms,
                    out noiseFloorPeak))
            {
                return false;
            }

            float activeSilenceThreshold = GetActiveSilenceThreshold();
            float localKeywordThresholdScale = GetActiveLocalKeywordThresholdScale();
            float adaptiveNoiseFloorRmsMultiplier = GetActiveAdaptiveNoiseFloorRmsMultiplier();
            float adaptiveNoiseFloorPeakMultiplier = GetActiveAdaptiveNoiseFloorPeakMultiplier();
            float requiredRms = Mathf.Max(
                activeSilenceThreshold * 0.16f,
                AdaptiveLowLevelShortLocalKeywordMinRms * localKeywordThresholdScale,
                noiseFloorRms * adaptiveNoiseFloorRmsMultiplier);
            float requiredPeak = Mathf.Max(
                activeSilenceThreshold * 1.5f,
                AdaptiveLowLevelShortLocalKeywordMinPeak * localKeywordThresholdScale,
                noiseFloorPeak * adaptiveNoiseFloorPeakMultiplier);
            if (rms < requiredRms || peak < requiredPeak)
            {
                return false;
            }

            if (peak - noiseFloorPeak < AdaptiveLowLevelShortLocalKeywordMinPeakAboveNoiseFloor * localKeywordThresholdScale)
            {
                return false;
            }

            float peakToRmsRatio = peak / Mathf.Max(rms, 0.0001f);
            return peakToRmsRatio >= AdaptiveLowLevelShortLocalKeywordMinPeakToRmsRatio;
        }

        private bool CanAcceptUltraLowCloseTalkShortLocalKeyword(
            string transcript,
            float[] samples,
            float rms,
            float peak,
            bool isReplyBargeIn,
            out float noiseFloorRms,
            out float noiseFloorPeak)
        {
            noiseFloorRms = 0f;
            noiseFloorPeak = 0f;

            if (isReplyBargeIn ||
                string.IsNullOrWhiteSpace(transcript) ||
                samples == null ||
                samples.Length == 0 ||
                !IsExactShortStrictLocalKeyword(transcript))
            {
                return false;
            }

            float localKeywordThresholdScale = GetActiveLocalKeywordThresholdScale();
            if (localKeywordThresholdScale > UltraLowCloseTalkShortLocalKeywordMaxThresholdScale)
            {
                return false;
            }

            float activeSilenceThreshold = GetActiveSilenceThreshold();
            float peakToRmsRatio = peak / Mathf.Max(rms, 0.0001f);
            bool hasNoiseFloorHistory = TryGetAdaptiveMonitoringNoiseFloorLevels(
                UltraLowCloseTalkShortLocalKeywordNoiseFloorWindowSeconds,
                out noiseFloorRms,
                out noiseFloorPeak);

            if (!hasNoiseFloorHistory)
            {
                if (localKeywordThresholdScale > UltraLowCloseTalkShortLocalKeywordNoHistoryMaxThresholdScale)
                {
                    return false;
                }

                float noHistoryRequiredRms = Mathf.Max(
                    activeSilenceThreshold * 0.2f * localKeywordThresholdScale,
                    UltraLowCloseTalkShortLocalKeywordNoHistoryMinRms);
                float noHistoryRequiredPeak = Mathf.Max(
                    activeSilenceThreshold * 0.95f * localKeywordThresholdScale,
                    UltraLowCloseTalkShortLocalKeywordNoHistoryMinPeak);
                return rms >= noHistoryRequiredRms &&
                       peak >= noHistoryRequiredPeak &&
                       peakToRmsRatio >= UltraLowCloseTalkShortLocalKeywordNoHistoryMinPeakToRmsRatio;
            }

            if (LooksLikeFlatAmbientWakeAudio(samples, monitoringSampleRate))
            {
                return false;
            }

            float requiredRms = Mathf.Max(
                activeSilenceThreshold * 0.24f * localKeywordThresholdScale,
                UltraLowCloseTalkShortLocalKeywordMinRms);
            float requiredPeak = Mathf.Max(
                activeSilenceThreshold * 1.1f * localKeywordThresholdScale,
                UltraLowCloseTalkShortLocalKeywordMinPeak);
            if (rms < requiredRms || peak < requiredPeak)
            {
                return false;
            }

            if (peakToRmsRatio < UltraLowCloseTalkShortLocalKeywordMinPeakToRmsRatio)
            {
                return false;
            }

            if (noiseFloorPeak > 0f &&
                peak - noiseFloorPeak < UltraLowCloseTalkShortLocalKeywordMinPeakAboveNoiseFloor)
            {
                return false;
            }

            return true;
        }

        private bool CanAcceptTunedCloseTalkShortLocalKeyword(
            string transcript,
            float[] samples,
            float rms,
            float peak,
            bool isReplyBargeIn)
        {
            if (isReplyBargeIn ||
                string.IsNullOrWhiteSpace(transcript) ||
                samples == null ||
                samples.Length == 0 ||
                !IsExactShortStrictLocalKeyword(transcript))
            {
                return false;
            }

            if (LooksLikeFlatAmbientWakeAudio(samples, monitoringSampleRate))
            {
                return false;
            }

            float localKeywordThresholdScale = GetActiveLocalKeywordThresholdScale();
            if (localKeywordThresholdScale > 0.92f)
            {
                return false;
            }

            float activeSilenceThreshold = GetActiveSilenceThreshold();
            float requiredRms = Mathf.Max(activeSilenceThreshold * 0.28f, 0.00052f);
            float requiredPeak = Mathf.Max(activeSilenceThreshold * 2.2f, 0.0042f);
            if (rms < requiredRms || peak < requiredPeak)
            {
                return false;
            }

            float peakToRmsRatio = peak / Mathf.Max(rms, 0.0001f);
            return peakToRmsRatio >= 3.15f;
        }

        private bool CanAcceptFocusedNearFieldShortLocalKeyword(
            string transcript,
            float[] samples,
            float rms,
            float peak,
            bool isReplyBargeIn)
        {
            if (isReplyBargeIn ||
                string.IsNullOrWhiteSpace(transcript) ||
                samples == null ||
                samples.Length == 0 ||
                !IsExactShortStrictLocalKeyword(transcript) ||
                LooksLikeFlatAmbientWakeAudio(samples, monitoringSampleRate))
            {
                return false;
            }

            float localKeywordThresholdScale = GetActiveLocalKeywordThresholdScale();
            if (localKeywordThresholdScale > 0.96f)
            {
                return false;
            }

            float activeSilenceThreshold = GetActiveSilenceThreshold();
            float requiredRms = Mathf.Max(
                activeSilenceThreshold * 1.08f,
                ExactShortLocalKeywordFocusedNearFieldMinRms * localKeywordThresholdScale);
            float requiredPeak = Mathf.Max(
                activeSilenceThreshold * 4.7f,
                ExactShortLocalKeywordFocusedNearFieldMinPeak * localKeywordThresholdScale);
            if (rms < requiredRms || peak < requiredPeak)
            {
                return false;
            }

            float peakToRmsRatio = peak / Mathf.Max(rms, 0.0001f);
            if (peakToRmsRatio < ExactShortLocalKeywordFocusedNearFieldMinPeakToRmsRatio)
            {
                return false;
            }

            bool hasCompactSpeechContent = HasSubstantialSpeechContentForRemoteWakeRecognition(
                samples,
                monitoringSampleRate,
                activeSilenceThreshold,
                ExactShortLocalKeywordFocusedNearFieldCompactMinActiveFrameCount,
                ExactShortLocalKeywordFocusedNearFieldCompactMinActiveFrameFraction);
            if (hasCompactSpeechContent)
            {
                return true;
            }

            return HasFrontHeavySpeechProfileForShortWake(samples, monitoringSampleRate, activeSilenceThreshold);
        }

        private bool CanAcceptReplyBargeInShortLocalKeyword(
            string transcript,
            float[] samples,
            float rms,
            float peak)
        {
            if (string.IsNullOrWhiteSpace(transcript) ||
                samples == null ||
                samples.Length == 0 ||
                LooksLikeFlatAmbientWakeAudio(samples, monitoringSampleRate))
            {
                return false;
            }

            string normalizedTranscript = NormalizeWakeWordComparableText(transcript);
            if (string.IsNullOrWhiteSpace(normalizedTranscript) || normalizedTranscript.Length > 5)
            {
                return false;
            }

            float localKeywordThresholdScale = GetActiveLocalKeywordThresholdScale();
            if (localKeywordThresholdScale > 1.08f)
            {
                return false;
            }

            bool exactShortWake = IsExactShortStrictLocalKeyword(transcript);
            float activeSilenceThreshold = GetActiveSilenceThreshold();
            float requiredRms = Mathf.Max(
                activeSilenceThreshold * (exactShortWake ? 1.02f : 1.18f),
                (exactShortWake ? ReplyBargeInExactShortLocalKeywordRescueMinRms : ReplyBargeInLocalKeywordVerificationMinRms) *
                    localKeywordThresholdScale);
            float requiredPeak = Mathf.Max(
                activeSilenceThreshold * (exactShortWake ? 4.9f : 6.3f),
                (exactShortWake ? ReplyBargeInExactShortLocalKeywordRescueMinPeak : ReplyBargeInLocalKeywordVerificationMinPeak) *
                    localKeywordThresholdScale);
            if (rms < requiredRms || peak < requiredPeak)
            {
                return false;
            }

            float peakToRmsRatio = peak / Mathf.Max(rms, 0.0001f);
            float requiredPeakToRmsRatio = exactShortWake
                ? ReplyBargeInExactShortLocalKeywordRescueMinPeakToRmsRatio
                : 3.25f;
            if (peakToRmsRatio < requiredPeakToRmsRatio)
            {
                return false;
            }

            bool hasCompactSpeechContent = HasSubstantialSpeechContentForRemoteWakeRecognition(
                samples,
                monitoringSampleRate,
                activeSilenceThreshold,
                exactShortWake
                    ? ExactShortLocalKeywordFocusedNearFieldCompactMinActiveFrameCount
                    : RemoteWakeRecognitionLocalKeywordActiveShortMinActiveFrameCount,
                exactShortWake
                    ? ExactShortLocalKeywordFocusedNearFieldCompactMinActiveFrameFraction
                    : RemoteWakeRecognitionLocalKeywordActiveShortMinActiveFrameFraction);
            if (hasCompactSpeechContent)
            {
                return true;
            }

            return HasFrontHeavySpeechProfileForShortWake(samples, monitoringSampleRate, activeSilenceThreshold);
        }

        private bool CanAcceptRemoteWakeFromRejectedLocalExactShortKeyword(
            string transcript,
            float[] samples,
            float rms,
            float peak,
            float activeSilenceThreshold)
        {
            if (!IsLocalKeywordRecognizerActive() ||
                string.IsNullOrWhiteSpace(transcript) ||
                samples == null ||
                samples.Length == 0 ||
                string.IsNullOrWhiteSpace(lastRejectedExactShortLocalKeywordTranscript) ||
                Time.unscaledTime - lastRejectedExactShortLocalKeywordAt > RejectedExactShortLocalKeywordRemoteSupportWindowSeconds ||
                !IsExactShortStrictLocalKeyword(lastRejectedExactShortLocalKeywordTranscript) ||
                !IsExactShortRemoteWakeCandidate(transcript) ||
                LooksLikeFlatAmbientWakeAudio(samples, monitoringSampleRate))
            {
                return false;
            }

            float localPeakToRmsRatio = lastRejectedExactShortLocalKeywordPeak / Mathf.Max(lastRejectedExactShortLocalKeywordRms, 0.0001f);
            float remotePeakToRmsRatio = peak / Mathf.Max(rms, 0.0001f);
            if (localPeakToRmsRatio < RejectedExactShortLocalKeywordRemoteSupportMinPeakToRmsRatio ||
                remotePeakToRmsRatio < RejectedExactShortLocalKeywordRemoteSupportMinPeakToRmsRatio)
            {
                return false;
            }

            float requiredRms = Mathf.Max(
                activeSilenceThreshold * 0.72f,
                RejectedExactShortLocalKeywordRemoteSupportMinRms,
                lastRejectedExactShortLocalKeywordRms * 0.82f);
            float requiredPeak = Mathf.Max(
                activeSilenceThreshold * 4.6f,
                RejectedExactShortLocalKeywordRemoteSupportMinPeak,
                lastRejectedExactShortLocalKeywordPeak * 0.74f);
            if (rms < requiredRms || peak < requiredPeak)
            {
                return false;
            }

            bool hasCompactSpeechContent = HasSubstantialSpeechContentForRemoteWakeRecognition(
                samples,
                monitoringSampleRate,
                activeSilenceThreshold,
                ExactShortLocalKeywordFocusedNearFieldCompactMinActiveFrameCount,
                ExactShortLocalKeywordFocusedNearFieldCompactMinActiveFrameFraction);
            if (hasCompactSpeechContent)
            {
                return true;
            }

            return HasFrontHeavySpeechProfileForShortWake(samples, monitoringSampleRate, activeSilenceThreshold);
        }

        private void RememberRejectedExactShortLocalKeyword(string transcript, float rms, float peak)
        {
            if (!IsExactShortStrictLocalKeyword(transcript))
            {
                return;
            }

            lastRejectedExactShortLocalKeywordTranscript = transcript;
            lastRejectedExactShortLocalKeywordAt = Time.unscaledTime;
            lastRejectedExactShortLocalKeywordRms = rms;
            lastRejectedExactShortLocalKeywordPeak = peak;
        }

        private void ClearRejectedExactShortLocalKeyword()
        {
            lastRejectedExactShortLocalKeywordTranscript = null;
            lastRejectedExactShortLocalKeywordAt = -999f;
            lastRejectedExactShortLocalKeywordRms = 0f;
            lastRejectedExactShortLocalKeywordPeak = 0f;
        }

        private bool CanAcceptPostWakeRepeatShortLocalKeyword(
            string transcript,
            float[] samples,
            float rms,
            float peak,
            float peakToRmsRatio,
            float activeSilenceThreshold,
            float localKeywordThresholdScale,
            bool isReplyBargeIn)
        {
            if (isReplyBargeIn ||
                string.IsNullOrWhiteSpace(transcript) ||
                samples == null ||
                samples.Length == 0 ||
                !IsExactShortStrictLocalKeyword(transcript))
            {
                return false;
            }

            if (Time.unscaledTime - lastWakeCycleCompletedAt > PostWakeRepeatShortKeywordGraceSeconds)
            {
                return false;
            }

            if (LooksLikeFlatAmbientWakeAudio(samples, monitoringSampleRate))
            {
                return false;
            }

            float requiredRms = Mathf.Max(
                activeSilenceThreshold * 0.74f,
                PostWakeRepeatShortKeywordMinRms * localKeywordThresholdScale);
            float requiredPeak = Mathf.Max(
                activeSilenceThreshold * 4.45f,
                PostWakeRepeatShortKeywordMinPeak * localKeywordThresholdScale);
            return rms >= requiredRms &&
                   peak >= requiredPeak &&
                   peakToRmsRatio >= PostWakeRepeatShortKeywordMinPeakToRmsRatio;
        }

        private bool CanAcceptEarbudShortLocalKeyword(
            string transcript,
            float[] samples,
            float rms,
            float peak,
            bool isReplyBargeIn)
        {
            if (isReplyBargeIn ||
                string.IsNullOrWhiteSpace(transcript) ||
                samples == null ||
                samples.Length == 0 ||
                !IsExactShortStrictLocalKeyword(transcript))
            {
                return false;
            }

            string deviceName = GetActiveMonitoringDeviceName();
            if (string.IsNullOrWhiteSpace(deviceName) ||
                deviceName.IndexOf("EarPods", StringComparison.OrdinalIgnoreCase) < 0)
            {
                return false;
            }

            if (LooksLikeFlatAmbientWakeAudio(samples, monitoringSampleRate))
            {
                return false;
            }

            float localKeywordThresholdScale = GetActiveLocalKeywordThresholdScale();
            if (localKeywordThresholdScale > 0.72f)
            {
                return false;
            }

            float activeSilenceThreshold = GetActiveSilenceThreshold();
            float requiredRms = Mathf.Max(activeSilenceThreshold * 0.12f, 0.00014f);
            float requiredPeak = Mathf.Max(activeSilenceThreshold * 0.5f, 0.00058f);
            if (rms < requiredRms || peak < requiredPeak)
            {
                return false;
            }

            float peakToRmsRatio = peak / Mathf.Max(rms, 0.0001f);
            return peakToRmsRatio >= 3.35f;
        }

        private void OnLocalKeywordPhraseRecognized(PhraseRecognizedEventArgs args)
        {
            if (string.IsNullOrWhiteSpace(args.text))
            {
                return;
            }

            string transcript = args.text.Trim();
            if (Application.isEditor || Debug.isDebugBuild)
            {
                Debug.Log($"[WakeWord] Local keyword phrase callback received. Phrase={transcript}, confidence={args.confidence}");
            }

            bool allowReplyBargeInBackoffBypass = controller != null && controller.CanAcceptVoiceInputDuringReply;
            bool allowExactShortBriefBackoffBypass = CanBypassBriefListenBackoffForExactShortLocalKeyword(transcript);
            if (allowReplyBargeInBackoffBypass &&
                Time.unscaledTime < nextListenAllowedAt &&
                (Application.isEditor || Debug.isDebugBuild))
            {
                Debug.Log(
                    $"[WakeWord] Allowing local keyword phrase callback to bypass listen backoff during reply. Phrase={transcript}, remainingBackoff={nextListenAllowedAt - Time.unscaledTime:F2}s");
            }

            if (allowExactShortBriefBackoffBypass &&
                (Application.isEditor || Debug.isDebugBuild))
            {
                Debug.Log(
                    $"[WakeWord] Allowing exact short local keyword to bypass brief listen backoff. Phrase={transcript}, remainingBackoff={nextListenAllowedAt - Time.unscaledTime:F2}s");
            }

            if (!CanAcceptLocalKeywordNow(
                    allowReplyBargeInBackoffBypass,
                    allowExactShortBriefBackoffBypass,
                    out string rejectionReason))
            {
                if (Application.isEditor || Debug.isDebugBuild)
                {
                    Debug.Log($"[WakeWord] Ignored local keyword phrase callback before verification. Phrase={transcript}, reason={rejectionReason}");
                }

                return;
            }

            _ = HandleLocalKeywordWakeAsync(transcript, args.confidence);
        }

        private async Task HandleLocalKeywordWakeAsync(string transcript, ConfidenceLevel confidence)
        {
            if (string.IsNullOrWhiteSpace(transcript))
            {
                return;
            }

            bool allowReplyBargeInBackoffBypass = controller != null && controller.CanAcceptVoiceInputDuringReply;
            bool allowExactShortBriefBackoffBypass = CanBypassBriefListenBackoffForExactShortLocalKeyword(transcript);
            if (!CanAcceptLocalKeywordNow(
                    allowReplyBargeInBackoffBypass,
                    allowExactShortBriefBackoffBypass,
                    out string rejectionReason))
            {
                if (Application.isEditor || Debug.isDebugBuild)
                {
                    Debug.Log($"[WakeWord] Ignored local keyword trigger before audio verification. Phrase={transcript}, reason={rejectionReason}");
                }

                return;
            }

            if (!TryGetRecentMonitoringSamples(
                    LocalKeywordVerificationWindowSeconds,
                    out float[] recentSamples,
                    false))
            {
                nextListenAllowedAt = Mathf.Max(
                    nextListenAllowedAt,
                    Time.unscaledTime + IgnoredLocalKeywordBackoffSeconds);
                EnsureLocalKeywordRecognizerState();

                if (Application.isEditor || Debug.isDebugBuild)
                {
                    Debug.Log("[WakeWord] Ignored local keyword trigger because recent monitoring audio was unavailable.");
                }

                return;
            }

            float recentRms = ComputeRms(recentSamples);
            float recentPeak = ComputePeak(recentSamples);
            float activeSilenceThreshold = GetActiveSilenceThreshold();
            float localKeywordThresholdScale = GetActiveLocalKeywordThresholdScale();
            float adaptiveNoiseFloorRmsMultiplier = GetActiveAdaptiveNoiseFloorRmsMultiplier();
            float adaptiveNoiseFloorPeakMultiplier = GetActiveAdaptiveNoiseFloorPeakMultiplier();
            string activeMicrophoneDevice = GetActiveMonitoringDeviceName();
            float requiredRms = Mathf.Max(activeSilenceThreshold * 2.25f, LocalKeywordVerificationMinRms * localKeywordThresholdScale);
            float requiredPeak = Mathf.Max(activeSilenceThreshold * 14f, LocalKeywordVerificationMinPeak * localKeywordThresholdScale);
            bool isReplyBargeIn = controller != null && controller.CanAcceptVoiceInputDuringReply;
            float recentPeakToRmsRatio = recentPeak / Mathf.Max(recentRms, 0.0001f);
            if (!PassesAmbiguousShortLocalKeywordConfidenceGate(transcript, confidence, recentRms, recentPeak, recentPeakToRmsRatio))
            {
                nextListenAllowedAt = Mathf.Max(
                    nextListenAllowedAt,
                    Time.unscaledTime + IgnoredLocalKeywordBackoffSeconds);
                EnsureLocalKeywordRecognizerState();

                if (Application.isEditor || Debug.isDebugBuild)
                {
                    Debug.Log(
                        $"[WakeWord] Ignored ambiguous short local keyword due to insufficient confidence support. Phrase={transcript}, confidence={confidence}, device={activeMicrophoneDevice}, rms={recentRms:F4}, peak={recentPeak:F4}, peakToRms={recentPeakToRmsRatio:F2}");
                }

                return;
            }

            float adaptiveNoiseFloorRms = 0f;
            float adaptiveNoiseFloorPeak = 0f;
            float ultraLowNoiseFloorRms = 0f;
            float ultraLowNoiseFloorPeak = 0f;
            bool allowRelaxedShortKeyword = false;
            bool allowNearThresholdShortKeyword = false;
            bool allowStrongLevelShortKeyword = false;
            bool allowAdaptiveLowLevelShortKeyword = false;
            bool allowUltraLowCloseTalkShortKeyword = false;
            bool allowTunedCloseTalkShortKeyword = false;
            bool allowFocusedNearFieldShortKeyword = false;
            bool allowReplyBargeInShortKeyword = false;
            bool allowPostWakeRepeatShortKeyword = false;
            bool allowEarbudShortKeyword = false;
            bool allowFlatAmbientRescueShortKeyword = false;
            bool allowBorderlineCloseTalkShortKeyword = false;
            bool allowMediumConfidenceCompactCloseTalkShortKeyword = false;
            if (isReplyBargeIn)
            {
                requiredRms = Mathf.Max(requiredRms, ReplyBargeInLocalKeywordVerificationMinRms * localKeywordThresholdScale);
                requiredPeak = Mathf.Max(requiredPeak, ReplyBargeInLocalKeywordVerificationMinPeak * localKeywordThresholdScale);
            }

            if (recentRms < requiredRms || recentPeak < requiredPeak)
            {
                allowRelaxedShortKeyword =
                    !isReplyBargeIn &&
                    IsExactShortStrictLocalKeyword(transcript) &&
                    recentRms >= Mathf.Max(activeSilenceThreshold * ExactShortLocalKeywordRelaxedRmsMultiplier, ExactShortLocalKeywordRelaxedMinRms * localKeywordThresholdScale) &&
                    recentPeak >= Mathf.Max(activeSilenceThreshold * ExactShortLocalKeywordRelaxedPeakMultiplier, ExactShortLocalKeywordRelaxedMinPeak * localKeywordThresholdScale) &&
                    HasSpeechLikeBurstForRelaxedLocalKeyword(recentSamples, recentRms, recentPeak);
                allowNearThresholdShortKeyword = !allowRelaxedShortKeyword &&
                    CanAcceptNearThresholdShortLocalKeyword(
                        transcript,
                        recentSamples,
                        recentRms,
                        recentPeak,
                        requiredRms,
                        requiredPeak,
                        isReplyBargeIn);
                allowStrongLevelShortKeyword = !allowRelaxedShortKeyword &&
                    !allowNearThresholdShortKeyword &&
                    CanAcceptStrongLevelShortLocalKeywordWithModerateBurst(
                        transcript,
                        recentSamples,
                        recentRms,
                        recentPeak,
                        isReplyBargeIn);
                allowAdaptiveLowLevelShortKeyword = !allowRelaxedShortKeyword &&
                    !allowNearThresholdShortKeyword &&
                    !allowStrongLevelShortKeyword &&
                    CanAcceptAdaptiveLowLevelShortLocalKeyword(
                        transcript,
                        recentSamples,
                        recentRms,
                        recentPeak,
                        isReplyBargeIn,
                        out adaptiveNoiseFloorRms,
                        out adaptiveNoiseFloorPeak);
                allowUltraLowCloseTalkShortKeyword = !allowRelaxedShortKeyword &&
                    !allowNearThresholdShortKeyword &&
                    !allowStrongLevelShortKeyword &&
                    !allowAdaptiveLowLevelShortKeyword &&
                    CanAcceptUltraLowCloseTalkShortLocalKeyword(
                        transcript,
                        recentSamples,
                        recentRms,
                        recentPeak,
                        isReplyBargeIn,
                        out ultraLowNoiseFloorRms,
                        out ultraLowNoiseFloorPeak);
                allowTunedCloseTalkShortKeyword = !allowRelaxedShortKeyword &&
                    !allowNearThresholdShortKeyword &&
                    !allowStrongLevelShortKeyword &&
                    !allowAdaptiveLowLevelShortKeyword &&
                    !allowUltraLowCloseTalkShortKeyword &&
                    CanAcceptTunedCloseTalkShortLocalKeyword(
                        transcript,
                        recentSamples,
                        recentRms,
                        recentPeak,
                        isReplyBargeIn);
                allowFocusedNearFieldShortKeyword = !allowRelaxedShortKeyword &&
                    !allowNearThresholdShortKeyword &&
                    !allowStrongLevelShortKeyword &&
                    !allowAdaptiveLowLevelShortKeyword &&
                    !allowUltraLowCloseTalkShortKeyword &&
                    !allowTunedCloseTalkShortKeyword &&
                    CanAcceptFocusedNearFieldShortLocalKeyword(
                        transcript,
                        recentSamples,
                        recentRms,
                        recentPeak,
                        isReplyBargeIn);
                allowReplyBargeInShortKeyword = !allowRelaxedShortKeyword &&
                    !allowNearThresholdShortKeyword &&
                    !allowStrongLevelShortKeyword &&
                    !allowAdaptiveLowLevelShortKeyword &&
                    !allowUltraLowCloseTalkShortKeyword &&
                    !allowTunedCloseTalkShortKeyword &&
                    !allowFocusedNearFieldShortKeyword &&
                    isReplyBargeIn &&
                    CanAcceptReplyBargeInShortLocalKeyword(
                        transcript,
                        recentSamples,
                        recentRms,
                        recentPeak);
                allowPostWakeRepeatShortKeyword = !allowRelaxedShortKeyword &&
                    !allowNearThresholdShortKeyword &&
                    !allowStrongLevelShortKeyword &&
                    !allowAdaptiveLowLevelShortKeyword &&
                    !allowUltraLowCloseTalkShortKeyword &&
                    !allowTunedCloseTalkShortKeyword &&
                    !allowFocusedNearFieldShortKeyword &&
                    !allowReplyBargeInShortKeyword &&
                    CanAcceptPostWakeRepeatShortLocalKeyword(
                        transcript,
                        recentSamples,
                        recentRms,
                        recentPeak,
                        recentPeakToRmsRatio,
                        activeSilenceThreshold,
                        localKeywordThresholdScale,
                        isReplyBargeIn);
                allowEarbudShortKeyword = !allowRelaxedShortKeyword &&
                    !allowNearThresholdShortKeyword &&
                    !allowStrongLevelShortKeyword &&
                    !allowAdaptiveLowLevelShortKeyword &&
                    !allowUltraLowCloseTalkShortKeyword &&
                    !allowTunedCloseTalkShortKeyword &&
                    !allowFocusedNearFieldShortKeyword &&
                    !allowReplyBargeInShortKeyword &&
                    !allowPostWakeRepeatShortKeyword &&
                    CanAcceptEarbudShortLocalKeyword(
                        transcript,
                        recentSamples,
                        recentRms,
                        recentPeak,
                        isReplyBargeIn);
                allowFlatAmbientRescueShortKeyword = !allowRelaxedShortKeyword &&
                    !allowNearThresholdShortKeyword &&
                    !allowStrongLevelShortKeyword &&
                    !allowAdaptiveLowLevelShortKeyword &&
                    !allowUltraLowCloseTalkShortKeyword &&
                    !allowTunedCloseTalkShortKeyword &&
                    !allowFocusedNearFieldShortKeyword &&
                    !allowReplyBargeInShortKeyword &&
                    !allowEarbudShortKeyword &&
                    CanAcceptFlatAmbientRescuedShortLocalKeyword(
                        transcript,
                        recentSamples,
                        recentRms,
                        recentPeak,
                        isReplyBargeIn);
                allowBorderlineCloseTalkShortKeyword = !allowRelaxedShortKeyword &&
                    !allowNearThresholdShortKeyword &&
                    !allowStrongLevelShortKeyword &&
                    !allowAdaptiveLowLevelShortKeyword &&
                    !allowUltraLowCloseTalkShortKeyword &&
                    !allowTunedCloseTalkShortKeyword &&
                    !allowFocusedNearFieldShortKeyword &&
                    !allowReplyBargeInShortKeyword &&
                    !allowEarbudShortKeyword &&
                    !allowFlatAmbientRescueShortKeyword &&
                    CanAcceptBorderlineCloseTalkShortLocalKeyword(
                        transcript,
                        recentSamples,
                        recentRms,
                        recentPeak,
                        requiredRms,
                        requiredPeak,
                        isReplyBargeIn);
                allowMediumConfidenceCompactCloseTalkShortKeyword = !allowRelaxedShortKeyword &&
                    !allowNearThresholdShortKeyword &&
                    !allowStrongLevelShortKeyword &&
                    !allowAdaptiveLowLevelShortKeyword &&
                    !allowUltraLowCloseTalkShortKeyword &&
                    !allowTunedCloseTalkShortKeyword &&
                    !allowFocusedNearFieldShortKeyword &&
                    !allowReplyBargeInShortKeyword &&
                    !allowPostWakeRepeatShortKeyword &&
                    !allowEarbudShortKeyword &&
                    !allowFlatAmbientRescueShortKeyword &&
                    !allowBorderlineCloseTalkShortKeyword &&
                    CanAcceptMediumConfidenceCompactCloseTalkShortLocalKeyword(
                        transcript,
                        confidence,
                        recentSamples,
                        recentRms,
                        recentPeak,
                        isReplyBargeIn);
                bool acceptedShortKeywordRescue =
                    allowRelaxedShortKeyword ||
                    allowNearThresholdShortKeyword ||
                    allowStrongLevelShortKeyword ||
                    allowAdaptiveLowLevelShortKeyword ||
                    allowUltraLowCloseTalkShortKeyword ||
                    allowTunedCloseTalkShortKeyword ||
                    allowFocusedNearFieldShortKeyword ||
                    allowReplyBargeInShortKeyword ||
                    allowPostWakeRepeatShortKeyword ||
                    allowEarbudShortKeyword ||
                    allowFlatAmbientRescueShortKeyword ||
                    allowBorderlineCloseTalkShortKeyword ||
                    allowMediumConfidenceCompactCloseTalkShortKeyword;
                if (acceptedShortKeywordRescue &&
                    !HasReliableNearFieldShortLocalKeywordSignature(
                        recentSamples,
                        recentRms,
                        recentPeak,
                        activeSilenceThreshold) &&
                    !allowMediumConfidenceCompactCloseTalkShortKeyword)
                {
                    allowRelaxedShortKeyword = false;
                    allowNearThresholdShortKeyword = false;
                    allowStrongLevelShortKeyword = false;
                    allowAdaptiveLowLevelShortKeyword = false;
                    allowUltraLowCloseTalkShortKeyword = false;
                    allowTunedCloseTalkShortKeyword = false;
                    allowFocusedNearFieldShortKeyword = false;
                    allowReplyBargeInShortKeyword = false;
                    allowPostWakeRepeatShortKeyword = false;
                    allowEarbudShortKeyword = false;
                    allowFlatAmbientRescueShortKeyword = false;
                    allowBorderlineCloseTalkShortKeyword = false;
                    allowMediumConfidenceCompactCloseTalkShortKeyword = false;

                    if (Application.isEditor || Debug.isDebugBuild)
                    {
                        Debug.Log(
                            $"[WakeWord] Rejected rescued short local keyword because audio lacked a near-field wake signature. Phrase={transcript}, device={activeMicrophoneDevice}, rms={recentRms:F4}, peak={recentPeak:F4}, peakToRms={recentPeakToRmsRatio:F2}");
                    }
                }

                if (allowRelaxedShortKeyword)
                {
                    if (Application.isEditor || Debug.isDebugBuild)
                    {
                        Debug.Log(
                            $"[WakeWord] Accepted exact short local keyword with relaxed mic level. Phrase={transcript}, device={activeMicrophoneDevice}, rms={recentRms:F4}, peak={recentPeak:F4}, peakToRms={recentPeakToRmsRatio:F2}, localScale={localKeywordThresholdScale:F2}");
                    }
                }
                else if (allowNearThresholdShortKeyword)
                {
                    if (Application.isEditor || Debug.isDebugBuild)
                    {
                        Debug.Log(
                            $"[WakeWord] Accepted exact short local keyword near strict threshold. Phrase={transcript}, device={activeMicrophoneDevice}, rms={recentRms:F4}, peak={recentPeak:F4}, peakToRms={recentPeakToRmsRatio:F2}, localScale={localKeywordThresholdScale:F2}");
                    }
                }
                else if (allowStrongLevelShortKeyword)
                {
                    if (Application.isEditor || Debug.isDebugBuild)
                    {
                        Debug.Log(
                            $"[WakeWord] Accepted exact short local keyword with strong level and moderate burst. Phrase={transcript}, device={activeMicrophoneDevice}, rms={recentRms:F4}, peak={recentPeak:F4}, peakToRms={recentPeakToRmsRatio:F2}, localScale={localKeywordThresholdScale:F2}");
                    }
                }
                else if (allowAdaptiveLowLevelShortKeyword)
                {
                    if (Application.isEditor || Debug.isDebugBuild)
                    {
                        Debug.Log(
                            $"[WakeWord] Accepted exact short local keyword with adaptive low-level threshold. Phrase={transcript}, device={activeMicrophoneDevice}, rms={recentRms:F4}, peak={recentPeak:F4}, peakToRms={recentPeakToRmsRatio:F2}, noiseFloorRms={adaptiveNoiseFloorRms:F4}, noiseFloorPeak={adaptiveNoiseFloorPeak:F4}, localScale={localKeywordThresholdScale:F2}, noiseRmsMul={adaptiveNoiseFloorRmsMultiplier:F2}, noisePeakMul={adaptiveNoiseFloorPeakMultiplier:F2}");
                    }
                }
                else if (allowUltraLowCloseTalkShortKeyword)
                {
                    if (Application.isEditor || Debug.isDebugBuild)
                    {
                        Debug.Log(
                            $"[WakeWord] Accepted exact short local keyword with ultra-low close-talk threshold. Phrase={transcript}, device={activeMicrophoneDevice}, rms={recentRms:F4}, peak={recentPeak:F4}, peakToRms={recentPeakToRmsRatio:F2}, noiseFloorRms={ultraLowNoiseFloorRms:F4}, noiseFloorPeak={ultraLowNoiseFloorPeak:F4}, localScale={localKeywordThresholdScale:F2}");
                    }
                }
                else if (allowTunedCloseTalkShortKeyword)
                {
                    if (Application.isEditor || Debug.isDebugBuild)
                    {
                        Debug.Log(
                            $"[WakeWord] Accepted exact short local keyword with tuned close-talk threshold. Phrase={transcript}, device={activeMicrophoneDevice}, rms={recentRms:F4}, peak={recentPeak:F4}, peakToRms={recentPeakToRmsRatio:F2}, localScale={localKeywordThresholdScale:F2}");
                    }
                }
                else if (allowFocusedNearFieldShortKeyword)
                {
                    if (Application.isEditor || Debug.isDebugBuild)
                    {
                        Debug.Log(
                            $"[WakeWord] Accepted exact short local keyword with focused near-field rescue. Phrase={transcript}, device={activeMicrophoneDevice}, rms={recentRms:F4}, peak={recentPeak:F4}, peakToRms={recentPeakToRmsRatio:F2}, localScale={localKeywordThresholdScale:F2}");
                    }
                }
                else if (allowReplyBargeInShortKeyword)
                {
                    if (Application.isEditor || Debug.isDebugBuild)
                    {
                        Debug.Log(
                            $"[WakeWord] Accepted reply-time local keyword with compact close-talk rescue. Phrase={transcript}, device={activeMicrophoneDevice}, rms={recentRms:F4}, peak={recentPeak:F4}, peakToRms={recentPeakToRmsRatio:F2}, localScale={localKeywordThresholdScale:F2}");
                    }
                }
                else if (allowPostWakeRepeatShortKeyword)
                {
                    if (Application.isEditor || Debug.isDebugBuild)
                    {
                        Debug.Log(
                            $"[WakeWord] Accepted exact short local keyword with post-wake repeat rescue. Phrase={transcript}, device={activeMicrophoneDevice}, rms={recentRms:F4}, peak={recentPeak:F4}, peakToRms={recentPeakToRmsRatio:F2}, localScale={localKeywordThresholdScale:F2}, sinceResume={Time.unscaledTime - lastWakeCycleCompletedAt:F2}s");
                    }
                }
                else if (allowEarbudShortKeyword)
                {
                    if (Application.isEditor || Debug.isDebugBuild)
                    {
                        Debug.Log(
                            $"[WakeWord] Accepted exact short local keyword with earbud threshold. Phrase={transcript}, device={activeMicrophoneDevice}, rms={recentRms:F4}, peak={recentPeak:F4}, peakToRms={recentPeakToRmsRatio:F2}, localScale={localKeywordThresholdScale:F2}");
                    }
                }
                else if (allowFlatAmbientRescueShortKeyword)
                {
                    if (Application.isEditor || Debug.isDebugBuild)
                    {
                        Debug.Log(
                            $"[WakeWord] Accepted exact short local keyword with flat-ambient rescue. Phrase={transcript}, device={activeMicrophoneDevice}, rms={recentRms:F4}, peak={recentPeak:F4}, peakToRms={recentPeakToRmsRatio:F2}, localScale={localKeywordThresholdScale:F2}");
                    }
                }
                else if (allowBorderlineCloseTalkShortKeyword)
                {
                    if (Application.isEditor || Debug.isDebugBuild)
                    {
                        Debug.Log(
                            $"[WakeWord] Accepted exact short local keyword with borderline close-talk rescue. Phrase={transcript}, device={activeMicrophoneDevice}, rms={recentRms:F4}, peak={recentPeak:F4}, peakToRms={recentPeakToRmsRatio:F2}, localScale={localKeywordThresholdScale:F2}");
                    }
                }
                else if (allowMediumConfidenceCompactCloseTalkShortKeyword)
                {
                    if (Application.isEditor || Debug.isDebugBuild)
                    {
                        Debug.Log(
                            $"[WakeWord] Accepted exact short local keyword with medium-confidence compact close-talk rescue. Phrase={transcript}, confidence={confidence}, device={activeMicrophoneDevice}, rms={recentRms:F4}, peak={recentPeak:F4}, peakToRms={recentPeakToRmsRatio:F2}, localScale={localKeywordThresholdScale:F2}");
                    }
                }
                else
                {
                    RememberRejectedExactShortLocalKeyword(transcript, recentRms, recentPeak);
                    nextListenAllowedAt = Mathf.Max(
                        nextListenAllowedAt,
                        Time.unscaledTime + IgnoredLocalKeywordBackoffSeconds);
                    EnsureLocalKeywordRecognizerState();

                    if (Application.isEditor || Debug.isDebugBuild)
                    {
                        Debug.Log(
                            $"[WakeWord] Ignored local keyword trigger due to low recent mic level. Phrase={transcript}, device={activeMicrophoneDevice}, rms={recentRms:F4}, peak={recentPeak:F4}, peakToRms={recentPeakToRmsRatio:F2}, noiseFloorRms={adaptiveNoiseFloorRms:F4}, noiseFloorPeak={adaptiveNoiseFloorPeak:F4}, localScale={localKeywordThresholdScale:F2}, noiseRmsMul={adaptiveNoiseFloorRmsMultiplier:F2}, noisePeakMul={adaptiveNoiseFloorPeakMultiplier:F2}");
                    }

                    return;
                }
            }

            if (!allowMediumConfidenceCompactCloseTalkShortKeyword)
            {
                allowMediumConfidenceCompactCloseTalkShortKeyword =
                    CanAcceptMediumConfidenceCompactCloseTalkShortLocalKeyword(
                        transcript,
                        confidence,
                        recentSamples,
                        recentRms,
                        recentPeak,
                        isReplyBargeIn);
            }

            bool passedStrictLocalKeywordLevelGate =
                recentRms >= requiredRms &&
                recentPeak >= requiredPeak;
            bool exactShortStrictLocalKeyword = IsExactShortStrictLocalKeyword(transcript);
            bool hasAnyShortKeywordAcceptancePath =
                passedStrictLocalKeywordLevelGate ||
                allowRelaxedShortKeyword ||
                allowNearThresholdShortKeyword ||
                allowStrongLevelShortKeyword ||
                allowAdaptiveLowLevelShortKeyword ||
                allowUltraLowCloseTalkShortKeyword ||
                allowTunedCloseTalkShortKeyword ||
                allowFocusedNearFieldShortKeyword ||
                allowReplyBargeInShortKeyword ||
                allowPostWakeRepeatShortKeyword ||
                allowEarbudShortKeyword ||
                allowFlatAmbientRescueShortKeyword ||
                allowBorderlineCloseTalkShortKeyword ||
                allowMediumConfidenceCompactCloseTalkShortKeyword;
            if (exactShortStrictLocalKeyword &&
                hasAnyShortKeywordAcceptancePath &&
                !HasReliableNearFieldShortLocalKeywordSignature(
                    recentSamples,
                    recentRms,
                    recentPeak,
                    activeSilenceThreshold) &&
                !allowMediumConfidenceCompactCloseTalkShortKeyword)
            {
                passedStrictLocalKeywordLevelGate = false;
                allowRelaxedShortKeyword = false;
                allowNearThresholdShortKeyword = false;
                allowStrongLevelShortKeyword = false;
                allowAdaptiveLowLevelShortKeyword = false;
                allowUltraLowCloseTalkShortKeyword = false;
                allowTunedCloseTalkShortKeyword = false;
                allowFocusedNearFieldShortKeyword = false;
                allowReplyBargeInShortKeyword = false;
                allowPostWakeRepeatShortKeyword = false;
                allowEarbudShortKeyword = false;
                allowFlatAmbientRescueShortKeyword = false;
                allowBorderlineCloseTalkShortKeyword = false;
                allowMediumConfidenceCompactCloseTalkShortKeyword = false;

                if (Application.isEditor || Debug.isDebugBuild)
                {
                    Debug.Log(
                        $"[WakeWord] Rejected exact short local keyword because audio lacked a near-field wake signature. Phrase={transcript}, device={activeMicrophoneDevice}, rms={recentRms:F4}, peak={recentPeak:F4}, peakToRms={recentPeakToRmsRatio:F2}, strictGate={recentRms >= requiredRms && recentPeak >= requiredPeak}");
                }
            }

            bool acceptedShortKeywordBypass =
                exactShortStrictLocalKeyword &&
                (passedStrictLocalKeywordLevelGate ||
                 allowRelaxedShortKeyword ||
                 allowNearThresholdShortKeyword ||
                 allowStrongLevelShortKeyword ||
                 allowAdaptiveLowLevelShortKeyword ||
                 allowUltraLowCloseTalkShortKeyword ||
                 allowTunedCloseTalkShortKeyword ||
                 allowFocusedNearFieldShortKeyword ||
                 allowReplyBargeInShortKeyword ||
                 allowPostWakeRepeatShortKeyword ||
                 allowEarbudShortKeyword ||
                 allowFlatAmbientRescueShortKeyword ||
                 allowBorderlineCloseTalkShortKeyword ||
                 allowMediumConfidenceCompactCloseTalkShortKeyword) &&
                recentPeakToRmsRatio >= 2.85f;

            if (LooksLikeFlatAmbientWakeAudio(recentSamples, monitoringSampleRate) && !acceptedShortKeywordBypass)
            {
                nextListenAllowedAt = Mathf.Max(
                    nextListenAllowedAt,
                    Time.unscaledTime + IgnoredLocalKeywordBackoffSeconds);
                EnsureLocalKeywordRecognizerState();

                if (Application.isEditor || Debug.isDebugBuild)
                {
                    Debug.Log(
                        $"[WakeWord] Ignored local keyword trigger due to flat ambient audio. Phrase={transcript}");
                }

                return;
            }

            if (acceptedShortKeywordBypass && (Application.isEditor || Debug.isDebugBuild))
            {
                Debug.Log(
                    $"[WakeWord] Accepted exact short local keyword after short-form audio verification. Phrase={transcript}, device={activeMicrophoneDevice}, rms={recentRms:F4}, peak={recentPeak:F4}, peakToRms={recentPeakToRmsRatio:F2}, strictGate={passedStrictLocalKeywordLevelGate}");
            }

            string commandText = transcript;
            NormalizeWakeTriggerForDispatch(ref transcript, ref commandText);
            ClearRejectedExactShortLocalKeyword();

            string dedupeKey = BuildWakeTriggerKey(transcript, string.Empty);
            if (ShouldSuppressDuplicateTrigger(dedupeKey))
            {
                if (Application.isEditor || Debug.isDebugBuild)
                {
                    Debug.Log($"[WakeWord] Suppressed duplicate local trigger: {transcript}");
                }

                return;
            }

            wakeWordTriggerInProgress = true;
            InvalidatePendingWakeRecognition();
            StopMonitoringMicrophone();
            StopLocalKeywordRecognizer();
            lastWakeCycleCompletedAt = -999f;
            lastTriggeredWakeKey = dedupeKey;
            lastTriggeredWakeAt = Time.unscaledTime;
            nextListenAllowedAt = Time.unscaledTime + cooldownSeconds;

            try
            {
                controller?.ArmWakeWordFollowUpSpeakerAnchor(
                    recentSamples,
                    monitoringSampleRate,
                    activeSilenceThreshold,
                    transcript);
                Debug.Log($"[WakeWord] Local keyword triggered: {transcript}");
                await controller.HandleWakeWordTriggerAsync(transcript, commandText, commandWindowSeconds);
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[WakeWord] Local keyword trigger failed. {exception.Message}");
            }
            finally
            {
                wakeWordTriggerInProgress = false;
            }
        }
#else
        private bool IsLocalKeywordRecognizerActive()
        {
            return false;
        }

        private void StartLocalKeywordRecognizer()
        {
        }

        private void EnsureLocalKeywordRecognizerState()
        {
        }

        private void StopLocalKeywordRecognizer()
        {
        }
#endif

        private async Task<string> RecognizeWakeWordTranscriptAsync(byte[] wavData, CancellationToken token, int recognitionGeneration)
        {
            string lowPriorityTranscript = null;
            bool localKeywordActive = IsLocalKeywordRecognizerActive();
            string focusedPromptHint = BuildFocusedWakeWordPromptHint();
            string transcript = await RecognizeWakeWordTranscriptAttemptAsync(
                wavData,
                focusedPromptHint,
                "primary",
                recognitionGeneration,
                token);
            if (ShouldAcceptWakeTranscriptCandidate(transcript, token, recognitionGeneration))
            {
                return transcript;
            }

            if (IsLowPriorityWakeTranscriptCandidate(transcript))
            {
                lowPriorityTranscript = transcript;
                transcript = null;
            }

            bool shouldTryAggressiveRetryWithLocalKeywordActive =
                localKeywordActive &&
                ShouldTryAggressiveWakeRetryWhileLocalKeywordActive(transcript, lowPriorityTranscript);
            if (localKeywordActive && !shouldTryAggressiveRetryWithLocalKeywordActive)
            {
                return !string.IsNullOrWhiteSpace(transcript) ? transcript : lowPriorityTranscript;
            }

            string aggressivePromptHint = BuildAggressiveWakeWordPromptHint();
            if (!string.IsNullOrWhiteSpace(aggressivePromptHint) &&
                !string.Equals(aggressivePromptHint, focusedPromptHint, StringComparison.Ordinal))
            {
                string biasedTranscript = await RecognizeWakeWordTranscriptAttemptAsync(
                    wavData,
                    aggressivePromptHint,
                    "biased",
                    recognitionGeneration,
                    token);
                if (ShouldAcceptWakeTranscriptCandidate(biasedTranscript, token, recognitionGeneration))
                {
                    return biasedTranscript;
                }

                if (IsLowPriorityWakeTranscriptCandidate(biasedTranscript))
                {
                    lowPriorityTranscript = biasedTranscript;
                    biasedTranscript = null;
                }

                if (!string.IsNullOrWhiteSpace(biasedTranscript))
                {
                    transcript = biasedTranscript;
                }
            }

            if (!string.IsNullOrWhiteSpace(transcript) ||
                token.IsCancellationRequested ||
                recognitionGeneration != wakeRecognitionGeneration)
            {
                return transcript;
            }

            if (localKeywordActive)
            {
                return !string.IsNullOrWhiteSpace(transcript) ? transcript : lowPriorityTranscript;
            }

            string fallbackTranscript = await RecognizeWakeWordTranscriptAttemptAsync(
                wavData,
                null,
                "fallback",
                recognitionGeneration,
                token);
            if (ShouldAcceptWakeTranscriptCandidate(fallbackTranscript, token, recognitionGeneration))
            {
                return fallbackTranscript;
            }

            if (!string.IsNullOrWhiteSpace(fallbackTranscript))
            {
                if (IsLowPriorityWakeTranscriptCandidate(fallbackTranscript))
                {
                    lowPriorityTranscript = fallbackTranscript;
                    fallbackTranscript = null;
                }
                else
                {
                    return fallbackTranscript;
                }
            }

            return lowPriorityTranscript;
        }

        private bool ShouldTryAggressiveWakeRetryWhileLocalKeywordActive(string transcript, string lowPriorityTranscript)
        {
            if (!string.IsNullOrWhiteSpace(lowPriorityTranscript) || string.IsNullOrWhiteSpace(transcript))
            {
                return true;
            }

            string normalizedTranscript = NormalizeWakeWordComparableText(transcript);
            if (string.IsNullOrWhiteSpace(normalizedTranscript))
            {
                return true;
            }

            if (normalizedTranscript.Length <= 3)
            {
                return true;
            }

            return CountWakeWordPairHits(normalizedTranscript) > 0;
        }

        private bool ShouldAcceptWakeTranscriptCandidate(string transcript, CancellationToken token, int recognitionGeneration)
        {
            if (token.IsCancellationRequested || recognitionGeneration != wakeRecognitionGeneration)
            {
                return true;
            }

            if (string.IsNullOrWhiteSpace(transcript))
            {
                return false;
            }

            if (TryExtractWakeCommand(transcript, out _))
            {
                return true;
            }

            return LooksLikeWakeOnlyTranscriptWithMinorNoise(transcript);
        }

        private async Task<string> RecognizeWakeWordTranscriptAttemptAsync(
            byte[] wavData,
            string promptHint,
            string attemptLabel,
            int recognitionGeneration,
            CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            System.Diagnostics.Stopwatch timer = System.Diagnostics.Stopwatch.StartNew();
            string transcript = await backendClient.RecognizeWakeWordSilentlyAsync(wavData, promptHint);
            timer.Stop();
            if (token.IsCancellationRequested || recognitionGeneration != wakeRecognitionGeneration)
            {
                return null;
            }

            string sanitizedTranscript = SanitizeWakeTranscriptCandidate(transcript, out string filterReason);

            if ((Application.isEditor || Debug.isDebugBuild) &&
                !string.IsNullOrWhiteSpace(sanitizedTranscript) &&
                string.IsNullOrWhiteSpace(filterReason) &&
                ShouldLogWakeTranscriptCandidateVerbatim(sanitizedTranscript))
            {
                Debug.Log($"[WakeWord] Candidate transcript ({attemptLabel}, {timer.ElapsedMilliseconds} ms): {sanitizedTranscript}");
            }
            else if ((Application.isEditor || Debug.isDebugBuild) && !string.IsNullOrWhiteSpace(transcript))
            {
                string reasonSuffix = string.IsNullOrWhiteSpace(filterReason)
                    ? "."
                    : $": {filterReason}.";
                Debug.Log(
                    $"[WakeWord] Deprioritized remote wake transcript ({attemptLabel}, {timer.ElapsedMilliseconds} ms){reasonSuffix}");
            }
            else if (Application.isEditor || Debug.isDebugBuild)
            {
                Debug.Log($"[WakeWord] Candidate transcript ({attemptLabel}) completed in {timer.ElapsedMilliseconds} ms.");
            }

            return sanitizedTranscript;
        }

        private void InvalidatePendingWakeRecognition()
        {
            wakeRecognitionGeneration++;
            wakeWordRecognitionInProgress = false;
        }

        private bool ShouldUseContinuousMonitoringFallback()
        {
            return controller == null || !controller.ShouldRestrictWakeWordToLocalKeywordOnly;
        }

        private float GetContinuousMonitoringPollIntervalSeconds()
        {
#if (UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN) && !UNITY_WEBGL
            if (localKeywordRecognizer != null && localKeywordRecognizer.IsRunning)
            {
                return Mathf.Max(
                    pollIntervalSeconds,
                    ContinuousFallbackPollIntervalWhenLocalKeywordActiveSeconds);
            }
#endif
            return pollIntervalSeconds;
        }

        private void TryStopMicrophone(string deviceName)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(deviceName))
                {
                    if (Microphone.devices == null)
                    {
                        return;
                    }

                    foreach (string microphone in Microphone.devices)
                    {
                        if (Microphone.IsRecording(microphone))
                        {
                            Microphone.End(microphone);
                        }
                    }
                }
                else if (Microphone.IsRecording(deviceName))
                {
                    Microphone.End(deviceName);
                }
            }
            catch
            {
            }
        }

        private void StopMonitoringMicrophone()
        {
            string deviceName = monitoringDeviceName;
            AudioClip clip = monitoringClip;

            monitoringClip = null;
            monitoringDeviceName = null;
            monitoringSampleRate = 0;
            monitoringLastPosition = 0;
            monitoringLoopCount = 0;
            lastSnippetAbsoluteEndSample = -1;

            if (!string.IsNullOrWhiteSpace(deviceName) || clip != null)
            {
                monitoringRestartNotBefore = Mathf.Max(
                    monitoringRestartNotBefore,
                    Time.unscaledTime + MonitoringRestartSettleSeconds);
            }

            if (!string.IsNullOrWhiteSpace(deviceName))
            {
                TryStopMicrophone(deviceName);
            }

            if (clip != null)
            {
                Destroy(clip);
            }
        }

        private static Task DelaySecondsAsync(float seconds, CancellationToken token)
        {
            int delayMilliseconds = Mathf.Max(1, Mathf.RoundToInt(seconds * 1000f));
            return Task.Delay(delayMilliseconds, token);
        }

        private string BuildWakeWordPromptHint()
        {
            StringBuilder builder = new StringBuilder();
            builder.Append("以下语音可能包含唤醒词：");

            bool appendedAny = false;
            foreach (string alias in EnumerateWakeWords())
            {
                if (string.IsNullOrWhiteSpace(alias))
                {
                    continue;
                }

                if (appendedAny)
                {
                    builder.Append('、');
                }

                builder.Append(alias.Trim());
                appendedAny = true;
            }

            if (!appendedAny)
            {
                builder.Append("爱莉、爱丽");
            }

            string shortPhraseExamples = BuildWakeWordShortPhraseHint();
            if (!string.IsNullOrWhiteSpace(shortPhraseExamples))
            {
                builder.Append("。常见召唤短句例如：");
                builder.Append(shortPhraseExamples);
            }

            builder.Append("。请优先识别这些词和短句，优先输出中文或英文，不要输出阿拉伯文、天城文、泰文等其他文字系统，也不要编造。");
            return builder.ToString();
        }

        private string BuildFocusedWakeWordPromptHint()
        {
            List<string> aliases = EnumeratePreferredShortWakeWords()
                .Where(value => !string.IsNullOrWhiteSpace(value) && value.Trim().Length <= 2)
                .Select(value => value.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            List<string> promptTokens = new List<string>();

            void AddPromptToken(string value)
            {
                string normalized = value?.Trim();
                if (!string.IsNullOrWhiteSpace(normalized) &&
                    normalized.Length <= 4 &&
                    !promptTokens.Any(token => string.Equals(token, normalized, StringComparison.OrdinalIgnoreCase)))
                {
                    promptTokens.Add(normalized);
                }
            }

            string primaryWakeWord = string.IsNullOrWhiteSpace(wakeWord) ? null : wakeWord.Trim();
            AddPromptToken(primaryWakeWord);

            string primaryComparable = NormalizeWakeWordComparableText(primaryWakeWord);
            foreach (string alias in aliases)
            {
                if (promptTokens.Count >= 2)
                {
                    break;
                }

                string comparable = NormalizeWakeWordComparableText(alias);
                if (!string.IsNullOrWhiteSpace(primaryComparable) &&
                    !string.IsNullOrWhiteSpace(comparable) &&
                    comparable.Length > 0 &&
                    primaryComparable.Length > 0 &&
                    comparable[0] == primaryComparable[0])
                {
                    AddPromptToken(alias);
                }
            }

            if (promptTokens.Count == 0)
            {
                AddPromptToken("爱丽");
                AddPromptToken("爱莉");
            }

            foreach (string alias in promptTokens.ToArray())
            {
                AddPromptToken($"{alias}在吗");
                AddPromptToken($"{alias}你好");
            }

            string prompt = string.Join(" ", promptTokens.Distinct(StringComparer.OrdinalIgnoreCase));
            return $"优先识别中文或英文，只输出中文或英文内容，不要输出其他文字系统。{prompt}";
        }

        private string BuildAggressiveWakeWordPromptHint()
        {
            List<string> promptTokens = new List<string>();

            void AddPromptToken(string value)
            {
                string normalized = value?.Trim();
                if (!string.IsNullOrWhiteSpace(normalized) &&
                    normalized.Length <= 4 &&
                    !promptTokens.Any(token => string.Equals(token, normalized, StringComparison.OrdinalIgnoreCase)))
                {
                    promptTokens.Add(normalized);
                }
            }

            string primaryWakeWord = string.IsNullOrWhiteSpace(wakeWord) ? null : wakeWord.Trim();
            AddPromptToken(primaryWakeWord);

            foreach (string alias in EnumeratePreferredShortWakeWords())
            {
                AddPromptToken(alias);
            }

            foreach (string alias in promptTokens.ToArray())
            {
                AddPromptToken($"{alias}在吗");
                AddPromptToken($"{alias}你好");
            }

            if (promptTokens.Count == 0)
            {
                AddPromptToken("爱丽");
                AddPromptToken("爱莉");
                AddPromptToken("爱丽在吗");
                AddPromptToken("爱丽你好");
            }

            string prompt = string.Join(" ", promptTokens.Distinct(StringComparer.OrdinalIgnoreCase));
            return $"优先识别中文或英文，只输出中文或英文内容，不要输出其他文字系统。{prompt}";
        }

        private string BuildWakeWordShortPhraseHint()
        {
            StringBuilder builder = new StringBuilder();
            string[] wakeWords = EnumerateWakeWords()
                .Where(value => !string.IsNullOrWhiteSpace(value) && value.Trim().Length <= 2)
                .Take(6)
                .ToArray();

            if (wakeWords.Length == 0)
            {
                wakeWords = new[] { "爱莉", "爱丽", "艾丽" };
            }

            bool appendedAny = false;
            for (int wakeIndex = 0; wakeIndex < wakeWords.Length; wakeIndex++)
            {
                string wakeWord = wakeWords[wakeIndex].Trim();
                for (int suffixIndex = 0; suffixIndex < DefaultWakeWordShortPhraseSuffixes.Length; suffixIndex++)
                {
                    if (appendedAny)
                    {
                        builder.Append('、');
                    }

                    builder.Append(wakeWord);
                    builder.Append(DefaultWakeWordShortPhraseSuffixes[suffixIndex]);
                    appendedAny = true;
                }
            }

            return builder.ToString();
        }

        private void WriteString(Stream stream, string value)
        {
            byte[] bytes = System.Text.Encoding.ASCII.GetBytes(value);
            stream.Write(bytes, 0, bytes.Length);
        }

        private void WriteInt(Stream stream, int value)
        {
            stream.Write(BitConverter.GetBytes(value), 0, 4);
        }

        private void WriteShort(Stream stream, short value)
        {
            stream.Write(BitConverter.GetBytes(value), 0, 2);
        }
    }
}
