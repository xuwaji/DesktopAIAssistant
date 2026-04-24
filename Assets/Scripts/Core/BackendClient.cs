using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Debug = UnityEngine.Debug;
using Process = System.Diagnostics.Process;
using ProcessStartInfo = System.Diagnostics.ProcessStartInfo;
using UnityEngine;
using UnityEngine.Networking;

namespace DesktopAI
{
    public class BackendClient : MonoBehaviour
    {
        private const int StablePreferredSampleRate = 16000;
        private const float StableMicrophoneStartTimeoutSeconds = 3f;
        private const float StableSpeechAutoGainTargetPeak = 0.88f;
        private const double CodeEditorDetectionCacheLifetimeSeconds = 90d;
        private const float StableSpeechAutoGainVeryQuietPeak = 0.18f;
        private const float StableSpeechAutoGainMinChange = 1.08f;
        private const float StableSpeechAutoGainMax = 8f;
        private const int StableRequestTimeoutSeconds = 300;
        private const int StableChatRequestTimeoutSeconds = 60;
        private const int RecommendedLocalChatRequestTimeoutSeconds = 90;
        private const int PanelRequestTimeoutSeconds = 20;
        private const int WakeWordRecognitionTimeoutSeconds = 7;
        private const float ShortTransientRejectDurationSeconds = 0.62f;
        private const float VeryShortTransientRejectDurationSeconds = 0.36f;
        private const float ShortTransientRejectPeakToRmsRatio = 18f;
        private const float ShortTransientRejectMinPeak = 0.32f;
        private const float VeryShortTransientRejectMaxRms = 0.01f;
        private const float VeryShortTransientRejectMaxPeak = 0.24f;
        private static readonly Regex FirstFencedCodeBlockRegex = new Regex(
            @"```([^\n`]*)\n(.*?)```",
            RegexOptions.Compiled | RegexOptions.Singleline);
        private static readonly Regex[] RequestedFilePathPatterns =
        {
            new Regex(@"`([^`\r\n]+\.[A-Za-z0-9_+\-]+)`", RegexOptions.Compiled),
            new Regex(@"([A-Za-z]:[\\/][^\s""'`<>|?*]+\.[A-Za-z0-9_+\-]+)", RegexOptions.Compiled),
            new Regex(@"((?:[A-Za-z0-9_.\-]+[\\/])*[A-Za-z0-9_.\-]+\.[A-Za-z0-9_+\-]+)", RegexOptions.Compiled),
        };
        private static readonly string[] FileMaterializationKeywords =
        {
            "文件",
            "保存",
            "写入",
            "生成",
            "创建",
            "新建",
            "脚本",
            "file",
            "save",
            "write",
            "create",
            "generate",
        };
        private static readonly string[] ProgramCreationKeywords =
        {
            "程序",
            "项目",
            "代码",
            "编译",
            "工程",
            "program",
            "project",
            "source code",
            "starter",
            "scaffold",
        };

        [Header("Backend Server")]
        [SerializeField] private string serverUrl = Config.BACKEND_URL;
        [SerializeField] private bool autoInitializeOnStart = true;
        [SerializeField] private float backendReadyTimeoutSeconds = 45f;

        [Header("Settings")]
        [SerializeField] private float recordDuration = 5f;
        [SerializeField] private string preferredMicrophoneDevice = "";
        [SerializeField] private int preferredSampleRate = 16000;
        [SerializeField] private bool preferDeviceNativeHighSampleRate = false;
        [SerializeField] private float microphoneStartTimeoutSeconds = 3f;
        [SerializeField] private int speechRecognitionTimeoutSeconds = 300;
        [SerializeField] private int chatRequestTimeoutSeconds = 300;
        [SerializeField] private int oneShotTimeoutSeconds = 300;
        [SerializeField] private bool preferSequentialSpeechPipeline = false;
        [SerializeField] private bool dumpRecentRecordingInDebugBuilds = true;
        [SerializeField] private bool useExperimentalAgentChat = false;
        [SerializeField] private bool useStreamingTts = true;

        private static BackendClient instance;

        private AudioClip recordedClip;
        private bool isRecording;
        private bool isStartingRecording;
        private bool isInitialized;
        private Task<bool> initializationTask;
        private AppSettingsData settings;
        private HealthResponse lastHealthResponse;
        private ChatModelCatalogResponse chatModelCatalog;
        private string lastReportedBackendIssue;
        private string activeMicrophoneDevice;
        private string lastMicrophoneStartFailureReason;
        private string selectedChatModelId;
        private string selectedAgentModelId;
        private string backendClientToken;
        private string preferredCodeEditor = PreferredCodeEditors.Auto;
        private bool directFileGenerationEnabled = true;
        private bool allowOverwriteExistingFilesDirectly;
        private bool allowMultiFileGenerationDirectly;
        private CodeEditorOptionData[] detectedCodeEditors = Array.Empty<CodeEditorOptionData>();
        private DateTime detectedCodeEditorsRefreshedAtUtc = DateTime.MinValue;
        private Task<CodeEditorOptionData[]> detectedCodeEditorsRefreshTask;
        private readonly object detectedCodeEditorsSync = new object();
        private string conversationThreadId;
        private string currentSessionMode = SessionModes.Chat;
        private string pendingSessionMode = string.Empty;
        private string currentAvatarPresetId = string.Empty;
        private PanelBootstrapResult cachedPanelBootstrap;
        private int activeRecordingSampleRate = 16000;
        private int activeRecordingSampleCount;
        private byte[] lastRecordedWav;
        private float lastAppliedRecordingGain = 1f;
        private string lastErrorCode;
        private int raisedErrorSequence;
        private readonly Dictionary<string, BufferedAssistantStream> bufferedAssistantStreams = new Dictionary<string, BufferedAssistantStream>();

        public event Action<string> OnSpeechRecognized;
        public event Action<AssistantReply> OnAssistantReply;
        public event Action<string> OnAIResponse;
        public event Action<string> OnCommandExecuted;
        public event Action<string> OnError;
        public event Action OnInitialized;

        public static BackendClient Instance => instance;
        public bool IsRecording => isRecording || isStartingRecording;
        public bool AutoInitializeOnStart => autoInitializeOnStart;
        public bool IsInitialized => isInitialized;
        public string ServerUrl => serverUrl;
        public string SelectedChatModelId => ResolveActiveSelectedModelId();
        public string SelectedStandardChatModelId => selectedChatModelId;
        public string SelectedAgentModelId => selectedAgentModelId;
        public ChatModelOptionData[] AvailableChatModels => chatModelCatalog?.models ?? Array.Empty<ChatModelOptionData>();
        public string SelectedChatModelName => ResolveSelectedChatModelName();
        public string PreferredCodeEditor => PreferredCodeEditors.Normalize(preferredCodeEditor);
        public string PreferredCodeEditorDisplayName => PreferredCodeEditors.ToDisplayName(PreferredCodeEditor);
        public bool DirectFileGenerationEnabled => directFileGenerationEnabled;
        public bool AllowOverwriteExistingFilesDirectly => allowOverwriteExistingFilesDirectly;
        public bool AllowMultiFileGenerationDirectly => allowMultiFileGenerationDirectly;
        public CodeEditorOptionData[] AvailableCodeEditors => GetDetectedCodeEditorsSnapshot();
        public bool UseExperimentalAgentChat => useExperimentalAgentChat;
        public string ConversationThreadId => EnsureConversationThreadId();
        public string CurrentSessionMode => GetEffectiveSessionMode();
        public string CurrentAvatarPresetId => currentAvatarPresetId;
        public PanelBootstrapResult CurrentPanelBootstrap => cachedPanelBootstrap;
        public string LastErrorCode => lastErrorCode;
        public string PreferredMicrophoneDeviceName => ResolveMicrophoneDevice();
        public string[] AvailableMicrophoneDevices => GetAvailableMicrophoneDevices();
        public string CurrentMicrophoneDeviceName => ResolveCurrentMicrophoneDevice();
        public bool UsesLocalSpeechRecognition =>
            string.IsNullOrWhiteSpace(lastHealthResponse?.stt_provider) ||
            string.Equals(lastHealthResponse.stt_provider, "local", StringComparison.OrdinalIgnoreCase);
        public bool HasPreferredMicrophoneSelection => !string.IsNullOrWhiteSpace(preferredMicrophoneDevice);
        public float MicrophoneStartTimeoutSeconds => Mathf.Max(StableMicrophoneStartTimeoutSeconds, microphoneStartTimeoutSeconds);
        public float ManualRecordDurationSeconds => Mathf.Max(1f, recordDuration);
        public int ActiveRecordingSampleRate =>
            activeRecordingSampleRate > 0
                ? activeRecordingSampleRate
                : (recordedClip != null ? recordedClip.frequency : 16000);
        public float LastCapturedRecordingDurationSeconds =>
            activeRecordingSampleRate > 0 && activeRecordingSampleCount > 0
                ? activeRecordingSampleCount / (float)activeRecordingSampleRate
                : 0f;
        public string CurrentMicrophoneDisplayName =>
            string.IsNullOrWhiteSpace(CurrentMicrophoneDeviceName)
                ? (HasPreferredMicrophoneSelection ? $"{preferredMicrophoneDevice} (不可用)" : "未检测到麦克风")
                : CurrentMicrophoneDeviceName;

        private void Awake()
        {
            if (!RegisterSingleton())
            {
                return;
            }

            NormalizeRuntimeAudioSettings();
            LoadSettings();
        }

        private void Start()
        {
            if (autoInitializeOnStart)
            {
                Initialize();
            }
        }

        public void Initialize()
        {
            if (initializationTask == null || initializationTask.IsFaulted || initializationTask.IsCanceled)
            {
                initializationTask = InitializeInternalAsync();
            }
        }

        public async Task<bool> EnsureInitializedAsync()
        {
            if (isInitialized)
            {
                return true;
            }

            Initialize();
            return initializationTask != null && await initializationTask;
        }

        public void StartRecording()
        {
            _ = StartRecordingAsync();
        }

        public async Task<bool> StartRecordingAsync(float maxDurationSeconds = -1f)
        {
            if (isRecording || isStartingRecording)
            {
                return true;
            }

            if (Microphone.devices.Length == 0)
            {
                RaiseError("No microphone found");
                return false;
            }

            string[] candidateDevices = GetRecordingStartDeviceCandidates();
            if (candidateDevices == null || candidateDevices.Length == 0)
            {
                RaiseError(BuildUnavailableMicrophoneMessage());
                return false;
            }

            string lastFailureReason = null;
            lastMicrophoneStartFailureReason = null;
            string requestedDevice = ResolveMicrophoneDevice();
            for (int deviceIndex = 0; deviceIndex < candidateDevices.Length; deviceIndex++)
            {
                string candidateDevice = candidateDevices[deviceIndex];
                activeMicrophoneDevice = candidateDevice;
                activeRecordingSampleRate = ResolveRecordingSampleRate(activeMicrophoneDevice);
                activeRecordingSampleCount = 0;
                lastRecordedWav = null;

                try
                {
                    isStartingRecording = true;
                    int clipLengthSeconds = ResolveRecordingClipLengthSeconds(maxDurationSeconds);
                    bool microphoneReady = await TryStartRecordingClipAsync(activeMicrophoneDevice, clipLengthSeconds);
                    if (!microphoneReady)
                    {
                        lastFailureReason = string.IsNullOrWhiteSpace(lastMicrophoneStartFailureReason)
                            ? BuildMicrophoneStartTimeoutMessage(activeMicrophoneDevice)
                            : lastMicrophoneStartFailureReason;
                        if (IsOutputDeviceFailureMessage(lastFailureReason))
                        {
                            break;
                        }

                        continue;
                    }

                    isStartingRecording = false;
                    isRecording = true;
                    lastMicrophoneStartFailureReason = null;

                    if (!string.IsNullOrWhiteSpace(requestedDevice) &&
                        !string.Equals(requestedDevice, activeMicrophoneDevice, StringComparison.OrdinalIgnoreCase))
                    {
                        Debug.LogWarning(
                            $"[Backend] Preferred microphone {FormatDeviceName(requestedDevice)} failed to start. " +
                            $"Fell back to {FormatDeviceName(activeMicrophoneDevice)}.");
                    }

                    Debug.Log(
                        $"[Backend] Recording started. Device={FormatDeviceName(activeMicrophoneDevice)}, " +
                        $"sampleRate={activeRecordingSampleRate}Hz, channels={(recordedClip != null ? recordedClip.channels : 1)}");

                    return true;
                }
                catch (Exception exception)
                {
                    isStartingRecording = false;
                    recordedClip = null;
                    lastFailureReason = string.IsNullOrWhiteSpace(lastMicrophoneStartFailureReason)
                        ? exception.Message
                        : lastMicrophoneStartFailureReason;
                    Debug.LogWarning(
                        $"[Backend] Failed to start microphone {FormatDeviceName(activeMicrophoneDevice)}. {exception.Message}");
                    if (IsOutputDeviceFailureMessage(lastFailureReason))
                    {
                        break;
                    }
                }
            }

            activeMicrophoneDevice = !string.IsNullOrWhiteSpace(requestedDevice)
                ? requestedDevice
                : candidateDevices[0];
            RaiseError(BuildMicrophoneStartFailureMessage(candidateDevices, lastFailureReason));
            return false;
        }

        public async Task<string> StopRecordingAndProcessAsync()
        {
            byte[] wavData = await StopRecordingAndBuildWavAsync(reportErrors: true);
            if (wavData == null)
            {
                return null;
            }

            if (!await EnsureInitializedAsync())
            {
                return null;
            }

            System.Diagnostics.Stopwatch processTimer = System.Diagnostics.Stopwatch.StartNew();
            string result;

            if (preferSequentialSpeechPipeline)
            {
                Debug.Log("[Backend] Processing captured audio with staged STT -> Chat pipeline.");
                result = await ProcessAudioSequentiallyAsync(wavData);
            }
            else
            {
                result = await SendOneShotAsync(wavData);
            }

            processTimer.Stop();
            Debug.Log($"[Backend] Speech pipeline finished in {processTimer.ElapsedMilliseconds} ms.");
            return result;
        }

        public async Task<string> StopRecordingAndRecognizeAsync(bool notifyRecognized = false)
        {
            byte[] wavData = await StopRecordingAndBuildWavAsync(reportErrors: true);
            if (wavData == null)
            {
                return null;
            }

            System.Diagnostics.Stopwatch processTimer = System.Diagnostics.Stopwatch.StartNew();
            string result = await RecognizeSpeechInternalAsync(wavData, notifyRecognized, true, null, null, null);
            processTimer.Stop();
            Debug.Log($"[Backend] Speech recognition pipeline finished in {processTimer.ElapsedMilliseconds} ms.");
            return result;
        }

        public async Task<string> StopRecordingAndRecognizeSilentlyAsync()
        {
            byte[] wavData = await StopRecordingAndBuildWavAsync(reportErrors: false);
            if (wavData == null)
            {
                return null;
            }

            System.Diagnostics.Stopwatch processTimer = System.Diagnostics.Stopwatch.StartNew();
            string result = await RecognizeSpeechInternalAsync(wavData, false, false, null, null, null);
            processTimer.Stop();
            Debug.Log($"[Backend] Silent speech recognition pipeline finished in {processTimer.ElapsedMilliseconds} ms.");
            return result;
        }

        public async Task<string> StopRecordingAndRecognizeSilentlyAsync(string promptHint, int timeoutSeconds)
        {
            return await StopRecordingAndRecognizeSilentlyAsync(promptHint, null, timeoutSeconds);
        }

        public async Task<string> StopRecordingAndRecognizeSilentlyAsync(string promptHint, string sttPurpose, int timeoutSeconds)
        {
            byte[] wavData = await StopRecordingAndBuildWavAsync(reportErrors: false);
            if (wavData == null)
            {
                return null;
            }

            System.Diagnostics.Stopwatch processTimer = System.Diagnostics.Stopwatch.StartNew();
            string result = await RecognizeSpeechInternalAsync(wavData, false, false, promptHint, sttPurpose, timeoutSeconds);
            processTimer.Stop();
            Debug.Log($"[Backend] Silent speech recognition pipeline finished in {processTimer.ElapsedMilliseconds} ms.");
            return result;
        }

        public async Task<byte[]> StopRecordingAndBuildWavSilentlyAsync()
        {
            return await StopRecordingAndBuildWavAsync(reportErrors: false);
        }

        public Task<string> RecognizeSpeechAsync(byte[] audioData)
        {
            return RecognizeSpeechInternalAsync(audioData, true, true, null, null, null);
        }

        public Task<string> RecognizeSpeechSilentlyAsync(byte[] audioData)
        {
            return RecognizeSpeechInternalAsync(audioData, false, false, null, null, null);
        }

        public Task<string> RecognizeSpeechSilentlyWithHintAsync(byte[] audioData, string promptHint)
        {
            return RecognizeSpeechSilentlyWithHintAsync(audioData, promptHint, null, null);
        }

        public Task<string> RecognizeSpeechSilentlyWithHintAsync(byte[] audioData, string promptHint, int timeoutSeconds)
        {
            return RecognizeSpeechSilentlyWithHintAsync(audioData, promptHint, null, timeoutSeconds);
        }

        public Task<string> RecognizeSpeechSilentlyWithHintAsync(
            byte[] audioData,
            string promptHint,
            string sttPurpose,
            int? timeoutSeconds = null)
        {
            return RecognizeSpeechInternalAsync(audioData, false, false, promptHint, sttPurpose, timeoutSeconds);
        }

        public Task<string> RecognizeWakeWordSilentlyAsync(byte[] audioData, string promptHint)
        {
            return RecognizeSpeechInternalAsync(audioData, false, false, promptHint, "wakeword", null);
        }

        public int ResolvePreferredRecordingSampleRate(string deviceName = null)
        {
            string resolvedDevice = string.IsNullOrWhiteSpace(deviceName)
                ? ResolveMicrophoneDevice()
                : deviceName;

            return ResolveRecordingSampleRate(resolvedDevice);
        }

        public int[] GetRecordingSampleRateCandidates(string deviceName = null)
        {
            string resolvedDevice = string.IsNullOrWhiteSpace(deviceName)
                ? ResolveMicrophoneDevice()
                : deviceName;

            List<int> candidates = new List<int>();
            AddRecordingSampleRateCandidate(candidates, ResolveRecordingSampleRate(resolvedDevice));
            AddRecordingSampleRateCandidate(candidates, ClampSampleRateToDevice(resolvedDevice, preferredSampleRate > 0 ? preferredSampleRate : 16000));
            AddRecordingSampleRateCandidate(candidates, ClampSampleRateToDevice(resolvedDevice, 16000));
            AddRecordingSampleRateCandidate(candidates, ClampSampleRateToDevice(resolvedDevice, 24000));
            AddRecordingSampleRateCandidate(candidates, ClampSampleRateToDevice(resolvedDevice, 32000));
            AddRecordingSampleRateCandidate(candidates, ClampSampleRateToDevice(resolvedDevice, 44100));
            AddRecordingSampleRateCandidate(candidates, ClampSampleRateToDevice(resolvedDevice, 48000));
            return candidates.ToArray();
        }

        public int[] GetWakeWordMonitoringSampleRateCandidates(string deviceName = null)
        {
            string resolvedDevice = string.IsNullOrWhiteSpace(deviceName)
                ? ResolveMicrophoneDevice()
                : deviceName;

            List<int> candidates = new List<int>();
            AddRecordingSampleRateCandidate(candidates, ClampSampleRateToDevice(resolvedDevice, 16000));
            AddRecordingSampleRateCandidate(candidates, ClampSampleRateToDevice(resolvedDevice, 24000));
            AddRecordingSampleRateCandidate(candidates, ClampSampleRateToDevice(resolvedDevice, 32000));
            AddRecordingSampleRateCandidate(candidates, 16000);
            AddRecordingSampleRateCandidate(candidates, 24000);
            AddRecordingSampleRateCandidate(candidates, 32000);

            int resolvedPreferredRate = ResolveRecordingSampleRate(resolvedDevice);
            int configuredPreferredRate = preferredSampleRate > 0 ? preferredSampleRate : StablePreferredSampleRate;
            if (configuredPreferredRate > 0 && configuredPreferredRate <= 32000)
            {
                AddRecordingSampleRateCandidate(candidates, ClampSampleRateToDevice(resolvedDevice, configuredPreferredRate));
            }

            if (resolvedPreferredRate > 0 && resolvedPreferredRate <= 32000)
            {
                AddRecordingSampleRateCandidate(candidates, resolvedPreferredRate);
            }

            AddRecordingSampleRateCandidate(candidates, ClampSampleRateToDevice(resolvedDevice, 44100));
            AddRecordingSampleRateCandidate(candidates, ClampSampleRateToDevice(resolvedDevice, 48000));

            if (configuredPreferredRate > 32000)
            {
                AddRecordingSampleRateCandidate(candidates, ClampSampleRateToDevice(resolvedDevice, configuredPreferredRate));
            }

            if (resolvedPreferredRate > 32000)
            {
                AddRecordingSampleRateCandidate(candidates, resolvedPreferredRate);
            }

            return candidates.ToArray();
        }

        public bool TryGetRecentRecordingLevels(float recentSeconds, out float rms, out float peak, out float capturedSeconds)
        {
            rms = 0f;
            peak = 0f;
            capturedSeconds = 0f;

            if ((!isRecording && !isStartingRecording) || recordedClip == null || string.IsNullOrWhiteSpace(activeMicrophoneDevice))
            {
                return false;
            }

            try
            {
                int currentSampleCount = GetRecordedSampleCount(activeMicrophoneDevice, recordedClip);
                int sampleRate = activeRecordingSampleRate > 0 ? activeRecordingSampleRate : recordedClip.frequency;
                if (currentSampleCount <= 0 || sampleRate <= 0)
                {
                    return false;
                }

                capturedSeconds = currentSampleCount / (float)sampleRate;
                int channels = Mathf.Max(1, recordedClip.channels);
                int recentFrameCount = Mathf.Clamp(
                    Mathf.CeilToInt(Mathf.Max(0.15f, recentSeconds) * sampleRate),
                    1,
                    currentSampleCount);

                float[] interleavedSamples = new float[recentFrameCount * channels];
                int startFrame = Mathf.Max(0, currentSampleCount - recentFrameCount);
                recordedClip.GetData(interleavedSamples, startFrame);

                AudioLevelStats stats = AnalyzeSampleLevels(interleavedSamples, recentFrameCount, channels);
                rms = stats.Rms;
                peak = stats.Peak;
                return true;
            }
            catch
            {
                return false;
            }
        }

        public bool TryGetRecentRecordingSamples(float recentSeconds, out float[] monoSamples, out float capturedSeconds)
        {
            monoSamples = null;
            capturedSeconds = 0f;

            if ((!isRecording && !isStartingRecording) || recordedClip == null || string.IsNullOrWhiteSpace(activeMicrophoneDevice))
            {
                return false;
            }

            try
            {
                int currentSampleCount = GetRecordedSampleCount(activeMicrophoneDevice, recordedClip);
                int sampleRate = ActiveRecordingSampleRate;
                if (currentSampleCount <= 0 || sampleRate <= 0)
                {
                    return false;
                }

                capturedSeconds = currentSampleCount / (float)sampleRate;
                int channels = Mathf.Max(1, recordedClip.channels);
                int recentFrameCount = Mathf.Clamp(
                    Mathf.CeilToInt(Mathf.Max(0.15f, recentSeconds) * sampleRate),
                    1,
                    currentSampleCount);

                float[] interleavedSamples = new float[recentFrameCount * channels];
                int startFrame = Mathf.Max(0, currentSampleCount - recentFrameCount);
                recordedClip.GetData(interleavedSamples, startFrame);
                monoSamples = ConvertToMono(interleavedSamples, recentFrameCount, channels);
                return monoSamples != null && monoSamples.Length > 0;
            }
            catch
            {
                monoSamples = null;
                return false;
            }
        }

        public bool TryGetRecordingProgress(out int sampleFrames, out float capturedSeconds)
        {
            sampleFrames = 0;
            capturedSeconds = 0f;

            if ((!isRecording && !isStartingRecording) || recordedClip == null || string.IsNullOrWhiteSpace(activeMicrophoneDevice))
            {
                return false;
            }

            try
            {
                sampleFrames = GetRecordedSampleCount(activeMicrophoneDevice, recordedClip);
                int sampleRate = ActiveRecordingSampleRate;
                if (sampleFrames <= 0 || sampleRate <= 0)
                {
                    sampleFrames = 0;
                    return false;
                }

                capturedSeconds = sampleFrames / (float)sampleRate;
                return true;
            }
            catch
            {
                sampleFrames = 0;
                capturedSeconds = 0f;
                return false;
            }
        }

        public bool TryBuildRecordingSegmentWav(
            int startSampleFrameInclusive,
            int endSampleFrameExclusive,
            out byte[] wavData,
            out float durationSeconds)
        {
            wavData = null;
            durationSeconds = 0f;

            if ((!isRecording && !isStartingRecording) || recordedClip == null || string.IsNullOrWhiteSpace(activeMicrophoneDevice))
            {
                return false;
            }

            try
            {
                int currentSampleCount = GetRecordedSampleCount(activeMicrophoneDevice, recordedClip);
                int sampleRate = ActiveRecordingSampleRate;
                if (currentSampleCount <= 0 || sampleRate <= 0)
                {
                    return false;
                }

                int clampedStart = Mathf.Clamp(startSampleFrameInclusive, 0, currentSampleCount);
                int clampedEnd = Mathf.Clamp(endSampleFrameExclusive, clampedStart, currentSampleCount);
                int segmentSampleFrames = clampedEnd - clampedStart;
                if (segmentSampleFrames <= 0)
                {
                    return false;
                }

                wavData = AudioClipToWav(recordedClip, clampedStart, segmentSampleFrames);
                durationSeconds = segmentSampleFrames / (float)sampleRate;
                return wavData != null && wavData.Length > 44;
            }
            catch
            {
                wavData = null;
                durationSeconds = 0f;
                return false;
            }
        }

        public void ResetAudioCaptureState()
        {
            try
            {
                if ((isRecording || isStartingRecording) && !string.IsNullOrWhiteSpace(activeMicrophoneDevice))
                {
                    Microphone.End(activeMicrophoneDevice);
                }
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[Backend] Failed to end microphone cleanly during reset. {exception.Message}");
            }

            recordedClip = null;
            isRecording = false;
            isStartingRecording = false;
            activeRecordingSampleCount = 0;
        }

        private async Task<byte[]> StopRecordingAndBuildWavAsync(bool reportErrors)
        {
            if (!isRecording)
            {
                return null;
            }

            activeRecordingSampleCount = GetRecordedSampleCount(activeMicrophoneDevice, recordedClip);
            Microphone.End(activeMicrophoneDevice);
            isRecording = false;
            isStartingRecording = false;

            await Task.Delay(30);

            if (recordedClip == null || activeRecordingSampleCount <= 0)
            {
                if (reportErrors)
                {
                    RaiseError("Recording failed");
                }

                return null;
            }

            byte[] wavData = AudioClipToWav(recordedClip, activeRecordingSampleCount);
            lastRecordedWav = wavData;
            TryDumpRecentRecording(wavData);

            float recordedSeconds = activeRecordingSampleRate > 0
                ? activeRecordingSampleCount / (float)activeRecordingSampleRate
                : 0f;
            AudioLevelStats audioStats = AnalyzeWavLevels(wavData);

            Debug.Log(
                $"[Backend] Captured recording. Device={FormatDeviceName(activeMicrophoneDevice)}, " +
                $"sampleRate={activeRecordingSampleRate}Hz, sourceChannels={recordedClip.channels}, " +
                $"sampleFrames={activeRecordingSampleCount}, duration={recordedSeconds:F2}s, wavBytes={wavData.Length}, " +
                $"gain={lastAppliedRecordingGain:F2}x");

            if (Application.isEditor || Debug.isDebugBuild)
            {
                Debug.Log(
                    $"[Backend] Recording audio stats. Device={FormatDeviceName(activeMicrophoneDevice)}, " +
                    $"sampleRate={activeRecordingSampleRate}Hz, duration={recordedSeconds:F2}s, " +
                    $"peak={audioStats.Peak:F4}, rms={audioStats.Rms:F4}, peakToRms={audioStats.PeakToRmsRatio:F2}, gain={lastAppliedRecordingGain:F2}x");
            }

            if (ShouldRejectTransientCapturedRecording(audioStats, recordedSeconds))
            {
                const string transientRejectMessage = "No speech recognized";
                lastErrorCode = "stt_no_speech";
                Debug.Log(
                    $"[Backend] Rejected captured recording before STT as transient noise. " +
                    $"duration={recordedSeconds:F2}s, peak={audioStats.Peak:F4}, rms={audioStats.Rms:F4}, peakToRms={audioStats.PeakToRmsRatio:F2}");
                if (reportErrors)
                {
                    RaiseError(transientRejectMessage, "stt_no_speech");
                }

                return null;
            }

            lastErrorCode = null;
            return wavData;
        }

        private async Task<string> RecognizeSpeechInternalAsync(
            byte[] audioData,
            bool notifyRecognized,
            bool notifyErrors,
            string promptHint,
            string sttPurpose,
            int? timeoutSecondsOverride)
        {
            if (!await EnsureInitializedAsync())
            {
                return null;
            }

            try
            {
                System.Diagnostics.Stopwatch requestTimer = System.Diagnostics.Stopwatch.StartNew();
                WWWForm form = new WWWForm();
                form.AddBinaryData("file", audioData, "audio.wav", "audio/wav");
                if (!string.IsNullOrWhiteSpace(promptHint))
                {
                    form.AddField("sttPrompt", promptHint.Trim());
                }

                if (!string.IsNullOrWhiteSpace(sttPurpose))
                {
                    form.AddField("sttPurpose", sttPurpose.Trim());
                }

                UnityWebRequest request = UnityWebRequest.Post($"{serverUrl}/stt", form);
                ApplyBackendAuthorizationHeaders(request);
                bool wakeWordRecognition = string.Equals(sttPurpose, "wakeword", StringComparison.OrdinalIgnoreCase);
                int resolvedTimeoutSeconds = timeoutSecondsOverride.HasValue
                    ? Mathf.Clamp(timeoutSecondsOverride.Value, 5, StableRequestTimeoutSeconds)
                    : wakeWordRecognition
                        ? Mathf.Clamp(WakeWordRecognitionTimeoutSeconds, 2, 10)
                        : Mathf.Clamp(speechRecognitionTimeoutSeconds, 20, StableRequestTimeoutSeconds);
                request.timeout = resolvedTimeoutSeconds;
                await request.SendWebRequest();
                requestTimer.Stop();

                if (request.result == UnityWebRequest.Result.Success)
                {
                    Debug.Log($"[Backend] STT request completed in {requestTimer.ElapsedMilliseconds} ms.");
                    STTResponse response = JsonUtility.FromJson<STTResponse>(request.downloadHandler.text);
                    if (response.success)
                    {
                        lastErrorCode = null;
                        if (notifyRecognized)
                        {
                            OnSpeechRecognized?.Invoke(response.text);
                        }
                        return response.text;
                    }

                    lastErrorCode = InferSpeechErrorCodeFromMessage(response.error, response.code);
                    if (notifyErrors)
                    {
                        RaiseError(response.error);
                    }
                    else if (!string.IsNullOrWhiteSpace(response.error))
                    {
                        Debug.LogWarning($"[Backend] Speech recognition returned error: {response.error}");
                    }
                    return null;
                }

                RequestErrorInfo errorInfo = GetRequestErrorInfo(request, "Speech recognition");
                lastErrorCode = errorInfo.Code;
                if (notifyErrors)
                {
                    if (!IsRecoverableRequestErrorCode(errorInfo.Code))
                    {
                        Debug.LogWarning($"[Backend] STT request failed after {requestTimer.ElapsedMilliseconds} ms.");
                    }

                    ReportRequestError(request, "Speech recognition", errorInfo);
                }
                else
                {
                    Debug.LogWarning($"[Backend] {errorInfo.Message}");
                }
            }
            catch (Exception exception)
            {
                lastErrorCode = InferSpeechErrorCodeFromMessage(exception.Message);
                if (notifyErrors)
                {
                    RaiseError(exception.Message);
                }
                else
                {
                    Debug.LogWarning($"[Backend] Silent speech recognition exception: {exception.Message}");
                }
            }

            return null;
        }

        public async Task<string> SendChatAsync(string message)
        {
            AssistantReply reply = await SendChatReplyAsync(message, null, true, true);
            return reply != null ? reply.DisplayText : null;
        }

        public async Task<AssistantReply> BuildAssistantReplyFromTextAsync(
            string message,
            string threadIdOverride = null,
            string modelIdOverride = null,
            string modelNameOverride = null,
            string spokenPrefix = null)
        {
            string displayResponse = AIResponseSanitizer.SanitizeForDisplay(message, "……");
            if (string.IsNullOrWhiteSpace(displayResponse))
            {
                return AssistantReply.CreateTextOnly(displayResponse, threadId: threadIdOverride);
            }

            string resolvedThreadId = string.IsNullOrWhiteSpace(threadIdOverride)
                ? EnsureConversationThreadId()
                : threadIdOverride.Trim();
            string resolvedModelId = string.IsNullOrWhiteSpace(modelIdOverride)
                ? ResolveSelectedModelIdForCurrentRoute()
                : modelIdOverride.Trim();
            string resolvedModelName = string.IsNullOrWhiteSpace(modelNameOverride)
                ? SelectedChatModelName
                : modelNameOverride.Trim();

            try
            {
                return await BuildAssistantReplyAsync(
                    displayResponse,
                    null,
                    null,
                    resolvedThreadId,
                    resolvedModelId,
                    resolvedModelName,
                    spokenPrefix);
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[Backend] Failed to build local assistant reply with TTS fallback. {exception.Message}");
                return AssistantReply.CreateTextOnly(displayResponse, threadId: resolvedThreadId);
            }
        }

        public async Task<AssistantReply> SendChatReplyAsync(
            string message,
            string threadIdOverride = null,
            bool emitAssistantEvents = false,
            bool reportErrors = true,
            string spokenPrefix = null)
        {
            if (!await EnsureInitializedAsync())
            {
                return null;
            }

            if (!ShouldUseAgentRoute() &&
                (chatModelCatalog == null || chatModelCatalog.models == null || chatModelCatalog.models.Length == 0))
            {
                await RefreshChatModelsAsync(true);
            }

            try
            {
                string selectedModelId = ResolveSelectedModelIdForCurrentRoute();
                ChatAttemptResult attempt = await SendChatRequestAttemptAsync(
                    message,
                    selectedModelId,
                    threadIdOverride,
                    emitAssistantEvents,
                    spokenPrefix);
                if (!attempt.Success &&
                    ShouldRetryChatWithFallback(attempt.ErrorInfo, selectedModelId, out ChatModelOptionData fallbackModel))
                {
                    Debug.Log(
                        $"[Backend] Chat timed out with model {FormatChatModelLabel(selectedModelId)}. " +
                        $"Retrying once with faster model {FormatChatModelLabel(fallbackModel.id)}.");

                    ChatAttemptResult fallbackAttempt = await SendChatRequestAttemptAsync(
                        message,
                        fallbackModel.id,
                        threadIdOverride,
                        emitAssistantEvents,
                        spokenPrefix);
                    if (fallbackAttempt.Success)
                    {
                        OnCommandExecuted?.Invoke($"已自动改用更快模型：{fallbackModel.DisplayName}");
                        return fallbackAttempt.Reply;
                    }

                    attempt = fallbackAttempt;
                }

                if (attempt.Success)
                {
                    return attempt.Reply;
                }

                RequestErrorInfo errorInfo = attempt.ErrorInfo;
                if (errorInfo == null)
                {
                    if (reportErrors)
                    {
                        RaiseError("Chat failed");
                    }
                    else
                    {
                        Debug.LogWarning("[Backend] Chat request failed without detailed error info.");
                    }
                    return null;
                }

                if (IsRecoverableRequestErrorCode(errorInfo.Code))
                {
                    Debug.Log($"[Backend] Chat request ended without response after {attempt.ElapsedMilliseconds} ms. {errorInfo.Message}");
                }
                else
                {
                    Debug.LogWarning($"[Backend] Chat request failed after {attempt.ElapsedMilliseconds} ms.");
                }

                if (reportErrors)
                {
                    ReportRequestError(attempt.Request, "Chat", errorInfo);
                }
            }
            catch (Exception exception)
            {
                if (reportErrors)
                {
                    RaiseError(exception.Message);
                }
                else
                {
                    Debug.LogWarning($"[Backend] Chat request exception (suppressed): {exception.Message}");
                }
            }

            return null;
        }

        private async Task<ChatAttemptResult> SendChatRequestAttemptAsync(
            string message,
            string modelIdOverride,
            string threadIdOverride,
            bool emitAssistantEvents,
            string spokenPrefix)
        {
            System.Diagnostics.Stopwatch requestTimer = System.Diagnostics.Stopwatch.StartNew();
            string requestedMode = GetEffectiveSessionMode();
            ChatRequest payload = new ChatRequest
            {
                message = message,
                mode = requestedMode,
            };
            payload.modelId = string.IsNullOrWhiteSpace(modelIdOverride) ? ResolveSelectedModelIdForCurrentRoute() : modelIdOverride.Trim();
            payload.threadId = string.IsNullOrWhiteSpace(threadIdOverride)
                ? EnsureConversationThreadId()
                : threadIdOverride.Trim();
            payload.includeTts = useStreamingTts ? "false" : string.Empty;
            string json = JsonUtility.ToJson(payload);
            byte[] body = System.Text.Encoding.UTF8.GetBytes(json);

            string route = ShouldUseAgentRoute() ? "/agent/chat" : "/chat";
            Debug.Log(
                $"[Backend] Sending chat request. Mode={requestedMode}, Route={route}, " +
                $"Model={FormatChatModelLabel(payload.modelId)}, Thread={payload.threadId}");
            UnityWebRequest request = new UnityWebRequest($"{serverUrl}{route}", "POST");
            request.uploadHandler = new UploadHandlerRaw(body);
            request.downloadHandler = new DownloadHandlerBuffer();
            request.SetRequestHeader("Content-Type", "application/json");
            ApplyBackendAuthorizationHeaders(request);
            request.timeout = ResolveChatRequestTimeoutSeconds(payload.modelId);

            await request.SendWebRequest();
            requestTimer.Stop();

            if (request.result == UnityWebRequest.Result.Success)
            {
                Debug.Log(
                    $"[Backend] Chat request completed in {requestTimer.ElapsedMilliseconds} ms. " +
                    $"Model={FormatChatModelLabel(payload.modelId)}, Mode={requestedMode}, Route={route}");

                ChatResponse response = JsonUtility.FromJson<ChatResponse>(request.downloadHandler.text);
                if (response != null && response.success)
                {
                    CommandInfo[] effectiveCommands = BuildEffectiveCommandBatchWithClientFileFallback(
                        message,
                        requestedMode,
                        response.mode,
                        response.route_strategy,
                        response.response,
                        response.commands,
                        "Chat");
                    LogCommandBatch("Chat", route, requestedMode, response.mode, response.route_strategy, effectiveCommands);
                    if (string.IsNullOrWhiteSpace(threadIdOverride) && !string.IsNullOrWhiteSpace(response.thread_id))
                    {
                        conversationThreadId = response.thread_id.Trim();
                    }

                    string displayResponse = AIResponseSanitizer.SanitizeForDisplay(response.response, "……");
                    AssistantReply reply = await BuildAssistantReplyAsync(
                        displayResponse,
                        response.spoken_text,
                        response.tts,
                        response.thread_id,
                        response.model_id,
                        response.model_name,
                        spokenPrefix);
                    if (emitAssistantEvents)
                    {
                        OnAssistantReply?.Invoke(reply);
                        OnAIResponse?.Invoke(displayResponse);
                    }
                    RaiseCommandEvents(effectiveCommands);
                    return ChatAttemptResult.SuccessResult(request, displayResponse, reply, requestTimer.ElapsedMilliseconds);
                }

                string responseError = response != null ? response.error : "Chat response parse failed";
                return ChatAttemptResult.FailureResult(
                    request,
                    new RequestErrorInfo(responseError, responseError, null),
                    requestTimer.ElapsedMilliseconds);
            }

            RequestErrorInfo errorInfo = GetRequestErrorInfo(request, "Chat");
            return ChatAttemptResult.FailureResult(request, errorInfo, requestTimer.ElapsedMilliseconds);
        }

        public async Task<string> ExecuteCommandAsync(string command)
        {
            if (!await EnsureInitializedAsync())
            {
                return null;
            }

            try
            {
                CommandRequest payload = new CommandRequest { command = command };
                string json = JsonUtility.ToJson(payload);
                byte[] body = System.Text.Encoding.UTF8.GetBytes(json);

                UnityWebRequest request = new UnityWebRequest($"{serverUrl}/command", "POST");
                request.uploadHandler = new UploadHandlerRaw(body);
                request.downloadHandler = new DownloadHandlerBuffer();
                request.SetRequestHeader("Content-Type", "application/json");
                ApplyBackendAuthorizationHeaders(request);
                request.timeout = Mathf.Max(120, Mathf.CeilToInt(backendReadyTimeoutSeconds) + 60);

                await request.SendWebRequest();

                if (request.result == UnityWebRequest.Result.Success)
                {
                    CommandResponse response = JsonUtility.FromJson<CommandResponse>(request.downloadHandler.text);
                    string result = !string.IsNullOrWhiteSpace(response.output) ? response.output : response.error;
                    OnCommandExecuted?.Invoke(result);
                    return result;
                }

                ReportRequestError(request, "Command execution");
            }
            catch (Exception exception)
            {
                RaiseError(exception.Message);
            }

            return null;
        }

        public async Task<bool> IsServerRunningAsync()
        {
            return await CheckHealthAsync();
        }

        public async Task<string> GetSystemInfoAsync()
        {
            if (!await EnsureInitializedAsync())
            {
                return null;
            }

            try
            {
                UnityWebRequest request = UnityWebRequest.Get($"{serverUrl}/system_info");
                ApplyBackendAuthorizationHeaders(request);
                request.timeout = 10;
                await request.SendWebRequest();

                if (request.result == UnityWebRequest.Result.Success)
                {
                    return request.downloadHandler.text;
                }
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[Backend] Failed to query system info. {exception.Message}");
            }

            return null;
        }

        public async Task<bool> RefreshChatModelsAsync(bool silent = false)
        {
            if (!await EnsureInitializedAsync())
            {
                return false;
            }

            try
            {
                UnityWebRequest request = UnityWebRequest.Get($"{serverUrl}/chat_models");
                ApplyBackendAuthorizationHeaders(request);
                request.timeout = 10;
                await request.SendWebRequest();

                if (request.result == UnityWebRequest.Result.Success)
                {
                    ChatModelCatalogResponse response = TryParseJson<ChatModelCatalogResponse>(request.downloadHandler.text);
                    if (response != null && response.success)
                    {
                        response.models ??= Array.Empty<ChatModelOptionData>();
                        chatModelCatalog = response;
                        NormalizeSelectedModelsAgainstCatalog();
                        return true;
                    }

                    if (!silent)
                    {
                        RaiseError(response != null ? response.error : "Chat model catalog parse failed");
                    }

                    return false;
                }

                if (!silent)
                {
                    ReportRequestError(request, "Chat model catalog");
                }
            }
            catch (Exception exception)
            {
                if (!silent)
                {
                    RaiseError(exception.Message);
                }
            }

            return false;
        }

        public async Task<ConversationHistoryResult> GetHistorySessionsAsync(int limit = 30, int offset = 0, bool reportErrors = false)
        {
            if (!await EnsureInitializedAsync())
            {
                return CreateHistoryErrorResult("Backend unavailable");
            }

            try
            {
                int normalizedLimit = Mathf.Max(0, limit);
                int normalizedOffset = Mathf.Max(0, offset);
                string route = $"{serverUrl}/history/sessions?limit={normalizedLimit}&offset={normalizedOffset}";
                UnityWebRequest request = UnityWebRequest.Get(route);
                ApplyBackendAuthorizationHeaders(request);
                request.timeout = 10;
                await request.SendWebRequest();

                if (request.result == UnityWebRequest.Result.Success)
                {
                    ConversationHistoryResult response = TryParseJson<ConversationHistoryResult>(request.downloadHandler.text);
                    if (response != null && response.success)
                    {
                        response.sessions ??= Array.Empty<ConversationSessionSummary>();
                        response.messages ??= Array.Empty<ConversationHistoryMessage>();
                        return response;
                    }

                    string error = response != null && !string.IsNullOrWhiteSpace(response.error)
                        ? response.error
                        : "Conversation history sessions parse failed";
                    if (reportErrors)
                    {
                        RaiseError(error);
                    }
                    else
                    {
                        Debug.LogWarning($"[Backend] {error}");
                    }

                    return CreateHistoryErrorResult(error);
                }

                RequestErrorInfo errorInfo = GetRequestErrorInfo(request, "Conversation history sessions");
                if (reportErrors)
                {
                    ReportRequestError(request, "Conversation history sessions", errorInfo);
                }
                else
                {
                    Debug.LogWarning($"[Backend] {errorInfo.Message}");
                }

                return CreateHistoryErrorResult(errorInfo.BackendError ?? errorInfo.Message);
            }
            catch (Exception exception)
            {
                if (reportErrors)
                {
                    RaiseError(exception.Message);
                }
                else
                {
                    Debug.LogWarning($"[Backend] History sessions request exception (suppressed): {exception.Message}");
                }

                return CreateHistoryErrorResult(exception.Message);
            }
        }

        public async Task<ConversationHistoryResult> GetHistoryMessagesAsync(string threadId, int limit = 0, bool reportErrors = false)
        {
            string normalizedThreadId = string.IsNullOrWhiteSpace(threadId) ? string.Empty : threadId.Trim();
            if (string.IsNullOrWhiteSpace(normalizedThreadId))
            {
                return CreateHistoryErrorResult("threadId is required");
            }

            if (!await EnsureInitializedAsync())
            {
                return CreateHistoryErrorResult("Backend unavailable");
            }

            try
            {
                int normalizedLimit = Mathf.Max(0, limit);
                string route =
                    $"{serverUrl}/history/messages?thread_id={UnityWebRequest.EscapeURL(normalizedThreadId)}&limit={normalizedLimit}";
                UnityWebRequest request = UnityWebRequest.Get(route);
                ApplyBackendAuthorizationHeaders(request);
                request.timeout = 10;
                await request.SendWebRequest();

                if (request.result == UnityWebRequest.Result.Success)
                {
                    ConversationHistoryResult response = TryParseJson<ConversationHistoryResult>(request.downloadHandler.text);
                    if (response != null && response.success)
                    {
                        response.sessions ??= Array.Empty<ConversationSessionSummary>();
                        response.messages ??= Array.Empty<ConversationHistoryMessage>();
                        return response;
                    }

                    string error = response != null && !string.IsNullOrWhiteSpace(response.error)
                        ? response.error
                        : "Conversation history messages parse failed";
                    if (reportErrors)
                    {
                        RaiseError(error);
                    }
                    else
                    {
                        Debug.LogWarning($"[Backend] {error}");
                    }

                    return CreateHistoryErrorResult(error);
                }

                RequestErrorInfo errorInfo = GetRequestErrorInfo(request, "Conversation history messages");
                if (reportErrors)
                {
                    ReportRequestError(request, "Conversation history messages", errorInfo);
                }
                else
                {
                    Debug.LogWarning($"[Backend] {errorInfo.Message}");
                }

                return CreateHistoryErrorResult(errorInfo.BackendError ?? errorInfo.Message);
            }
            catch (Exception exception)
            {
                if (reportErrors)
                {
                    RaiseError(exception.Message);
                }
                else
                {
                    Debug.LogWarning($"[Backend] History messages request exception (suppressed): {exception.Message}");
                }

                return CreateHistoryErrorResult(exception.Message);
            }
        }

        public async Task<PanelBootstrapResult> GetPanelBootstrapAsync(bool reportErrors = false)
        {
            if (!await EnsureInitializedAsync())
            {
                return CreatePanelBootstrapErrorResult("Backend unavailable");
            }

            try
            {
                UnityWebRequest request = UnityWebRequest.Get($"{serverUrl}/panel/bootstrap");
                ApplyBackendAuthorizationHeaders(request);
                request.timeout = PanelRequestTimeoutSeconds;
                await request.SendWebRequest();

                if (request.result == UnityWebRequest.Result.Success)
                {
                    PanelBootstrapResult response = TryParseJson<PanelBootstrapResult>(request.downloadHandler.text);
                    if (response != null && response.success)
                    {
                        ApplyPanelBootstrap(response);
                        return response;
                    }

                    string error = response != null && !string.IsNullOrWhiteSpace(response.error)
                        ? response.error
                        : "Panel bootstrap parse failed";
                    if (reportErrors)
                    {
                        RaiseError(error);
                    }
                    else
                    {
                        Debug.LogWarning($"[Backend] {error}");
                    }

                    return CreatePanelBootstrapErrorResult(error);
                }

                RequestErrorInfo errorInfo = GetRequestErrorInfo(request, "Panel bootstrap");
                if (reportErrors)
                {
                    ReportRequestError(request, "Panel bootstrap", errorInfo);
                }
                else
                {
                    Debug.LogWarning($"[Backend] {errorInfo.Message}");
                }

                return CreatePanelBootstrapErrorResult(errorInfo.BackendError ?? errorInfo.Message);
            }
            catch (Exception exception)
            {
                if (reportErrors)
                {
                    RaiseError(exception.Message);
                }
                else
                {
                    Debug.LogWarning($"[Backend] Panel bootstrap request exception (suppressed): {exception.Message}");
                }

                return CreatePanelBootstrapErrorResult(exception.Message);
            }
        }

        public async Task<PanelBootstrapResult> SendPanelCommandAsync(
            string command,
            string panel = null,
            string section = null,
            string mode = null,
            string threadId = null,
            string presetId = null,
            string taskId = null,
            bool reportErrors = false)
        {
            if (string.IsNullOrWhiteSpace(command))
            {
                return CreatePanelBootstrapErrorResult("command is required");
            }

            if (!await EnsureInitializedAsync())
            {
                return CreatePanelBootstrapErrorResult("Backend unavailable");
            }

            string previousPendingSessionMode = pendingSessionMode;
            bool isModeSwitchCommand = false;
            try
            {
                PanelCommandRequest payload = new PanelCommandRequest
                {
                    command = command.Trim(),
                    panel = string.IsNullOrWhiteSpace(panel) ? string.Empty : panel.Trim(),
                    section = string.IsNullOrWhiteSpace(section) ? string.Empty : section.Trim(),
                    mode = string.IsNullOrWhiteSpace(mode) ? string.Empty : SessionModes.Normalize(mode),
                    thread_id = string.IsNullOrWhiteSpace(threadId) ? string.Empty : threadId.Trim(),
                    preset_id = string.IsNullOrWhiteSpace(presetId) ? string.Empty : presetId.Trim(),
                    task_id = string.IsNullOrWhiteSpace(taskId) ? string.Empty : taskId.Trim(),
                };
                isModeSwitchCommand =
                    string.Equals(payload.command, "set_mode", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(payload.mode);
                if (isModeSwitchCommand)
                {
                    SetPendingSessionMode(payload.mode);
                    Debug.Log($"[Backend] Pending session mode switched to {GetEffectiveSessionMode()} before server confirmation.");
                }

                UnityWebRequest request = new UnityWebRequest($"{serverUrl}/panel/commands", "POST");
                request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(JsonUtility.ToJson(payload)));
                request.downloadHandler = new DownloadHandlerBuffer();
                request.SetRequestHeader("Content-Type", "application/json");
                ApplyBackendAuthorizationHeaders(request);
                request.timeout = PanelRequestTimeoutSeconds;
                await request.SendWebRequest();

                if (request.result == UnityWebRequest.Result.Success)
                {
                    PanelBootstrapResult response = TryParseJson<PanelBootstrapResult>(request.downloadHandler.text);
                    if (response != null && response.success)
                    {
                        ApplyPanelBootstrap(response);
                        return response;
                    }

                    if (isModeSwitchCommand)
                    {
                        pendingSessionMode = previousPendingSessionMode;
                    }

                    string error = response != null && !string.IsNullOrWhiteSpace(response.error)
                        ? response.error
                        : "Panel command parse failed";
                    if (reportErrors)
                    {
                        RaiseError(error);
                    }
                    else
                    {
                        Debug.LogWarning($"[Backend] {error}");
                    }

                    return CreatePanelBootstrapErrorResult(error);
                }

                if (isModeSwitchCommand)
                {
                    pendingSessionMode = previousPendingSessionMode;
                }

                RequestErrorInfo errorInfo = GetRequestErrorInfo(request, $"Panel command {command}");
                if (reportErrors)
                {
                    ReportRequestError(request, $"Panel command {command}", errorInfo);
                }
                else
                {
                    Debug.LogWarning($"[Backend] {errorInfo.Message}");
                }

                return CreatePanelBootstrapErrorResult(errorInfo.BackendError ?? errorInfo.Message);
            }
            catch (Exception exception)
            {
                if (isModeSwitchCommand)
                {
                    pendingSessionMode = previousPendingSessionMode;
                }
                if (reportErrors)
                {
                    RaiseError(exception.Message);
                }
                else
                {
                    Debug.LogWarning($"[Backend] Panel command exception (suppressed): {exception.Message}");
                }

                return CreatePanelBootstrapErrorResult(exception.Message);
            }
        }

        public async Task<PanelBootstrapResult> SendControlIntentAsync(string text, bool reportErrors = false)
        {
            if (!await EnsureInitializedAsync())
            {
                return CreatePanelBootstrapErrorResult("Backend unavailable");
            }

            try
            {
                ControlIntentRequest payload = new ControlIntentRequest
                {
                    text = string.IsNullOrWhiteSpace(text) ? string.Empty : text.Trim(),
                };

                UnityWebRequest request = new UnityWebRequest($"{serverUrl}/control/intent", "POST");
                request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(JsonUtility.ToJson(payload)));
                request.downloadHandler = new DownloadHandlerBuffer();
                request.SetRequestHeader("Content-Type", "application/json");
                ApplyBackendAuthorizationHeaders(request);
                request.timeout = PanelRequestTimeoutSeconds;
                await request.SendWebRequest();

                if (request.result == UnityWebRequest.Result.Success)
                {
                    PanelBootstrapResult response = TryParseJson<PanelBootstrapResult>(request.downloadHandler.text);
                    if (response != null && response.success)
                    {
                        ApplyPanelBootstrap(response);
                        return response;
                    }

                    string error = response != null && !string.IsNullOrWhiteSpace(response.error)
                        ? response.error
                        : "Control intent parse failed";
                    if (reportErrors)
                    {
                        RaiseError(error);
                    }
                    else
                    {
                        Debug.LogWarning($"[Backend] {error}");
                    }

                    return CreatePanelBootstrapErrorResult(error);
                }

                RequestErrorInfo errorInfo = GetRequestErrorInfo(request, "Control intent");
                if (reportErrors)
                {
                    ReportRequestError(request, "Control intent", errorInfo);
                }
                else
                {
                    Debug.LogWarning($"[Backend] {errorInfo.Message}");
                }

                return CreatePanelBootstrapErrorResult(errorInfo.BackendError ?? errorInfo.Message);
            }
            catch (Exception exception)
            {
                if (reportErrors)
                {
                    RaiseError(exception.Message);
                }
                else
                {
                    Debug.LogWarning($"[Backend] Control intent exception (suppressed): {exception.Message}");
                }

                return CreatePanelBootstrapErrorResult(exception.Message);
            }
        }

        private async Task<AvatarPresetCatalogResult> GetAvatarPresetsAsync(bool reportErrors = false)
        {
            if (!await EnsureInitializedAsync())
            {
                return CreateAvatarPresetCatalogErrorResult("Backend unavailable");
            }

            try
            {
                UnityWebRequest request = UnityWebRequest.Get($"{serverUrl}/avatar/presets");
                ApplyBackendAuthorizationHeaders(request);
                request.timeout = 10;
                await request.SendWebRequest();

                if (request.result == UnityWebRequest.Result.Success)
                {
                    AvatarPresetCatalogResult response = TryParseJson<AvatarPresetCatalogResult>(request.downloadHandler.text);
                    if (response != null && response.success)
                    {
                        currentAvatarPresetId = string.IsNullOrWhiteSpace(response.current_avatar_preset_id)
                            ? currentAvatarPresetId
                            : response.current_avatar_preset_id.Trim();
                        return response;
                    }

                    string error = response != null && !string.IsNullOrWhiteSpace(response.error)
                        ? response.error
                        : "Avatar presets parse failed";
                    if (reportErrors)
                    {
                        RaiseError(error);
                    }
                    else
                    {
                        Debug.LogWarning($"[Backend] {error}");
                    }

                    return CreateAvatarPresetCatalogErrorResult(error);
                }

                RequestErrorInfo errorInfo = GetRequestErrorInfo(request, "Avatar presets");
                if (reportErrors)
                {
                    ReportRequestError(request, "Avatar presets", errorInfo);
                }
                else
                {
                    Debug.LogWarning($"[Backend] {errorInfo.Message}");
                }

                return CreateAvatarPresetCatalogErrorResult(errorInfo.BackendError ?? errorInfo.Message);
            }
            catch (Exception exception)
            {
                if (reportErrors)
                {
                    RaiseError(exception.Message);
                }
                else
                {
                    Debug.LogWarning($"[Backend] Avatar presets request exception (suppressed): {exception.Message}");
                }

                return CreateAvatarPresetCatalogErrorResult(exception.Message);
            }
        }

        private async Task<AvatarPresetApplyResult> ApplyAvatarPresetAsync(string presetId, bool reportErrors = false)
        {
            string normalizedPresetId = string.IsNullOrWhiteSpace(presetId) ? string.Empty : presetId.Trim();
            if (string.IsNullOrWhiteSpace(normalizedPresetId))
            {
                return CreateAvatarPresetApplyErrorResult("presetId is required");
            }

            if (!await EnsureInitializedAsync())
            {
                return CreateAvatarPresetApplyErrorResult("Backend unavailable");
            }

            try
            {
                UnityWebRequest request = new UnityWebRequest($"{serverUrl}/avatar/presets/{UnityWebRequest.EscapeURL(normalizedPresetId)}/apply", "POST");
                request.downloadHandler = new DownloadHandlerBuffer();
                request.uploadHandler = new UploadHandlerRaw(Array.Empty<byte>());
                request.SetRequestHeader("Content-Type", "application/json");
                ApplyBackendAuthorizationHeaders(request);
                request.timeout = 10;
                await request.SendWebRequest();

                if (request.result == UnityWebRequest.Result.Success)
                {
                    AvatarPresetApplyResult response = TryParseJson<AvatarPresetApplyResult>(request.downloadHandler.text);
                    if (response != null && response.success)
                    {
                        if (response.state != null)
                        {
                            ApplyPanelBootstrap(response.state);
                        }
                        else if (response.preset != null && !string.IsNullOrWhiteSpace(response.preset.id))
                        {
                            currentAvatarPresetId = response.preset.id.Trim();
                        }

                        return response;
                    }

                    string error = response != null && !string.IsNullOrWhiteSpace(response.error)
                        ? response.error
                        : "Apply avatar preset parse failed";
                    if (reportErrors)
                    {
                        RaiseError(error);
                    }
                    else
                    {
                        Debug.LogWarning($"[Backend] {error}");
                    }

                    return CreateAvatarPresetApplyErrorResult(error);
                }

                RequestErrorInfo errorInfo = GetRequestErrorInfo(request, "Apply avatar preset");
                if (reportErrors)
                {
                    ReportRequestError(request, "Apply avatar preset", errorInfo);
                }
                else
                {
                    Debug.LogWarning($"[Backend] {errorInfo.Message}");
                }

                return CreateAvatarPresetApplyErrorResult(errorInfo.BackendError ?? errorInfo.Message);
            }
            catch (Exception exception)
            {
                if (reportErrors)
                {
                    RaiseError(exception.Message);
                }
                else
                {
                    Debug.LogWarning($"[Backend] Apply avatar preset exception (suppressed): {exception.Message}");
                }

                return CreateAvatarPresetApplyErrorResult(exception.Message);
            }
        }

        private async Task<bool> InitializeInternalAsync()
        {
            LoadSettings();

            bool backendAvailable = await EnsureBackendReadyAsync();
            if (!backendAvailable)
            {
                RaiseError($"Backend unavailable: {serverUrl}", "backend_unavailable");
                initializationTask = null;
                return false;
            }

            try
            {
                UnityWebRequest request = new UnityWebRequest($"{serverUrl}/init", "POST");
                request.downloadHandler = new DownloadHandlerBuffer();
                ApplyBackendAuthorizationHeaders(request);
                request.timeout = Mathf.Max(120, Mathf.CeilToInt(backendReadyTimeoutSeconds) + 60);
                await request.SendWebRequest();

                if (request.result == UnityWebRequest.Result.Success)
                {
                    InitResponse response = TryParseJson<InitResponse>(request.downloadHandler.text);
                    isInitialized = true;
                    ApplyInitResponse(response);
                    _ = WarmAfterInitializationAsync();
                    Debug.Log("[Backend] Initialized successfully");
                    OnInitialized?.Invoke();
                    return true;
                }

                ReportRequestError(request, "Initialization");
            }
            catch (Exception exception)
            {
                Debug.LogError($"[Backend] Init error: {exception.Message}");
                RaiseError(exception.Message);
            }

            initializationTask = null;
            return false;
        }

        private async Task<bool> EnsureBackendReadyAsync()
        {
            if (settings == null)
            {
                LoadSettings();
            }

            float deadline = Time.realtimeSinceStartup + Mathf.Max(backendReadyTimeoutSeconds, 5f);
            int embeddedStartAttempts = 0;
            bool waitingForExistingBackend = false;
            while (Time.realtimeSinceStartup < deadline)
            {
                if (await CheckHealthAsync())
                {
                    return true;
                }

                if (settings != null && settings.UseEmbeddedBackend)
                {
                    bool hostAlreadyRunning = BackendProcessHost.Shared.IsRunning;
                    bool backendPortOccupied = BackendProcessHost.Shared.IsServerPortOccupied(serverUrl);
                    if (!hostAlreadyRunning && !backendPortOccupied && embeddedStartAttempts < 2)
                    {
                        embeddedStartAttempts++;
                        bool started = BackendProcessHost.Shared.EnsureStarted(settings);
                        if (!started)
                        {
                            return false;
                        }

                        waitingForExistingBackend = false;
                    }
                    else if (!hostAlreadyRunning && backendPortOccupied && !waitingForExistingBackend)
                    {
                        waitingForExistingBackend = true;
                        Debug.Log($"[Backend] Backend port is already occupied. Waiting for existing service at {serverUrl} to become ready.");
                    }
                }

                await Task.Delay(500);
            }

            return false;
        }

        private async Task<bool> CheckHealthAsync()
        {
            try
            {
                UnityWebRequest request = UnityWebRequest.Get($"{serverUrl}/health");
                request.timeout = 5;
                await request.SendWebRequest();

                if (request.result != UnityWebRequest.Result.Success)
                {
                    return false;
                }

                lastHealthResponse = TryParseJson<HealthResponse>(request.downloadHandler?.text);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private async Task<string> SendOneShotAsync(byte[] audioData)
        {
            try
            {
                string requestedMode = GetEffectiveSessionMode();
                WWWForm form = new WWWForm();
                form.AddBinaryData("file", audioData, "audio.wav", "audio/wav");
                ApplySelectedModelForCurrentRoute(form);
                ApplySessionMode(form);
                ApplyConversationThreadId(form);
                if (useStreamingTts)
                {
                    form.AddField("includeTts", "false");
                }

                string route = ShouldUseAgentRoute() ? "/agent/one_shot" : "/one_shot";
                Debug.Log(
                    $"[Backend] Sending one-shot request. Mode={requestedMode}, Route={route}, " +
                    $"Model={FormatChatModelLabel(ResolveSelectedModelIdForCurrentRoute())}, Thread={ConversationThreadId}");
                UnityWebRequest request = UnityWebRequest.Post($"{serverUrl}{route}", form);
                ApplyBackendAuthorizationHeaders(request);
                request.timeout = Mathf.Max(60, oneShotTimeoutSeconds);
                await request.SendWebRequest();

                if (request.result == UnityWebRequest.Result.Success)
                {
                    string responseText = request.downloadHandler.text;
                    Debug.Log($"[Backend] One-shot response: {responseText}");

                    OneShotResponse response = JsonUtility.FromJson<OneShotResponse>(responseText);
                    if (response.success)
                    {
                        CommandInfo[] effectiveCommands = BuildEffectiveCommandBatchWithClientFileFallback(
                            response.text,
                            requestedMode,
                            response.mode,
                            response.route_strategy,
                            response.response,
                            response.commands,
                            "One-shot");
                        LogCommandBatch("One-shot", route, requestedMode, response.mode, response.route_strategy, effectiveCommands);
                        if (!string.IsNullOrWhiteSpace(response.thread_id))
                        {
                            conversationThreadId = response.thread_id.Trim();
                        }

                        OnSpeechRecognized?.Invoke(response.text);
                        string displayResponse = AIResponseSanitizer.SanitizeForDisplay(response.response, "……");
                        AssistantReply reply = await BuildAssistantReplyAsync(
                            displayResponse,
                            response.spoken_text,
                            response.tts,
                            response.thread_id,
                            response.model_id,
                            response.model_name);
                        OnAssistantReply?.Invoke(reply);
                        OnAIResponse?.Invoke(displayResponse);
                        RaiseCommandEvents(effectiveCommands);
                        return displayResponse;
                    }

                    RaiseError(response.error);
                    return null;
                }

                RequestErrorInfo errorInfo = GetRequestErrorInfo(request, "One-shot");
                if (IsRetryableSpeechErrorCode(errorInfo.Code))
                {
                    RaiseError(
                        !string.IsNullOrWhiteSpace(errorInfo.BackendError) ? errorInfo.BackendError : errorInfo.Message,
                        errorInfo.Code);
                    return null;
                }

                Debug.LogWarning($"[Backend] {errorInfo.Message}. Falling back to step-by-step processing.");

                int errorSequenceBeforeFallback = raisedErrorSequence;
                string fallbackResponse = await ProcessAudioSequentiallyAsync(audioData);
                if (!string.IsNullOrWhiteSpace(fallbackResponse))
                {
                    return fallbackResponse;
                }

                if (raisedErrorSequence != errorSequenceBeforeFallback)
                {
                    return null;
                }

                ReportRequestError(request, "One-shot", errorInfo);
            }
            catch (Exception exception)
            {
                Debug.LogError($"[Backend] One-shot exception: {exception.Message}");

                int errorSequenceBeforeFallback = raisedErrorSequence;
                string fallbackResponse = await ProcessAudioSequentiallyAsync(audioData);
                if (!string.IsNullOrWhiteSpace(fallbackResponse))
                {
                    return fallbackResponse;
                }

                if (raisedErrorSequence != errorSequenceBeforeFallback)
                {
                    return null;
                }

                RaiseError(exception.Message);
            }

            return null;
        }

        private async Task<string> ProcessAudioSequentiallyAsync(byte[] audioData)
        {
            Debug.Log("[Backend] Starting staged speech pipeline.");
            string recognizedText = await RecognizeSpeechInternalAsync(audioData, true, false, null, null, null);
            if (string.IsNullOrWhiteSpace(recognizedText))
            {
                Debug.Log("[Backend] Staged speech pipeline ended because STT returned empty text.");
                return null;
            }

            Debug.Log("[Backend] STT finished, sending recognized text to chat.");
            return await SendChatAsync(recognizedText);
        }

        private async Task<AssistantReply> BuildAssistantReplyAsync(
            string displayResponse,
            string spokenText,
            TtsPayload ttsPayload,
            string threadId,
            string modelId,
            string modelName,
            string spokenPrefix = null)
        {
            string speechText = BuildAssistantSpeechText(displayResponse, spokenText, spokenPrefix);
            if (!string.IsNullOrWhiteSpace(spokenPrefix))
            {
                ttsPayload = null;
            }

            if (ShouldUseStreamingTts(speechText))
            {
                AssistantReply streamReply = await TryBuildStreamedAssistantReplyAsync(
                    displayResponse,
                    speechText,
                    threadId,
                    modelId,
                    modelName);
                if (streamReply != null)
                {
                    return streamReply;
                }

                if (ttsPayload == null)
                {
                    ttsPayload = await RequestTtsPayloadAsync(speechText, threadId);
                }
            }
            else if (ttsPayload == null && !string.IsNullOrWhiteSpace(spokenPrefix))
            {
                ttsPayload = await RequestTtsPayloadAsync(speechText, threadId);
            }

            SpeechPresentationRequest presentationRequest = BuildSpeechPresentationRequest(speechText, ttsPayload);
            return new AssistantReply(displayResponse, presentationRequest, threadId, modelId, modelName);
        }

        private static string BuildAssistantSpeechText(string displayResponse, string spokenText, string spokenPrefix)
        {
            string displayFallback = AIResponseSanitizer.SanitizeForDisplay(displayResponse, "……");
            string resolvedSpeech = AIResponseSanitizer.SanitizeForDisplay(spokenText, displayFallback);
            if (string.IsNullOrWhiteSpace(resolvedSpeech))
            {
                resolvedSpeech = displayFallback;
            }

            string resolvedPrefix = AIResponseSanitizer.SanitizeForDisplay(spokenPrefix, string.Empty);
            if (string.IsNullOrWhiteSpace(resolvedPrefix))
            {
                return resolvedSpeech;
            }

            resolvedPrefix = resolvedPrefix.Trim();
            if (resolvedSpeech.StartsWith(resolvedPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return resolvedSpeech;
            }

            return $"{resolvedPrefix}{resolvedSpeech}";
        }

        private bool ShouldUseStreamingTts(string speechText)
        {
            return useStreamingTts && !string.IsNullOrWhiteSpace(speechText);
        }

        private async Task<TtsPayload> RequestTtsPayloadAsync(string text, string threadId)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            try
            {
                TtsRequest payload = new TtsRequest
                {
                    text = text,
                    threadId = threadId,
                };

                string json = JsonUtility.ToJson(payload);
                byte[] body = Encoding.UTF8.GetBytes(json);
                UnityWebRequest request = new UnityWebRequest($"{serverUrl}/tts", "POST");
                request.uploadHandler = new UploadHandlerRaw(body);
                request.downloadHandler = new DownloadHandlerBuffer();
                request.SetRequestHeader("Content-Type", "application/json");
                ApplyBackendAuthorizationHeaders(request);
                request.timeout = ResolveChatRequestTimeoutSeconds(ResolveSelectedModelIdForCurrentRoute());

                await request.SendWebRequest();
                if (request.result != UnityWebRequest.Result.Success)
                {
                    RequestErrorInfo errorInfo = GetRequestErrorInfo(request, "TTS fallback");
                    Debug.LogWarning($"[Backend] {errorInfo.Message}");
                    return null;
                }

                TtsResponse response = TryParseJson<TtsResponse>(request.downloadHandler.text);
                if (response == null || !response.success)
                {
                    Debug.LogWarning($"[Backend] TTS fallback parse failed. {response?.error}");
                    return null;
                }

                return new TtsPayload
                {
                    audio_base64 = response.audio_base64,
                    audio_format = response.audio_format,
                    duration_seconds = response.duration_seconds,
                    lip_sync = response.lip_sync,
                    lip_sync_format = response.lip_sync_format,
                };
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[Backend] TTS fallback request failed. {exception.Message}");
                return null;
            }
        }

        private async Task<AssistantReply> TryBuildStreamedAssistantReplyAsync(
            string displayResponse,
            string speechText,
            string threadId,
            string modelId,
            string modelName)
        {
            string streamId = Guid.NewGuid().ToString("N");
            HttpWebRequest request = null;
            HttpWebResponse response = null;
            Stream responseStream = null;
            StreamReader reader = null;

            try
            {
                TtsRequest payload = new TtsRequest
                {
                    text = speechText,
                    threadId = threadId,
                    responseMode = "stream",
                };

                request = CreateJsonRequest("/tts", ResolveChatRequestTimeoutSeconds(ResolveSelectedModelIdForCurrentRoute()));
                await WriteJsonRequestBodyAsync(request, JsonUtility.ToJson(payload));
                response = (HttpWebResponse)await request.GetResponseAsync();
                responseStream = response.GetResponseStream();
                if (responseStream == null)
                {
                    return null;
                }

                reader = new StreamReader(responseStream, Encoding.UTF8);
                RegisterBufferedAssistantStream(streamId);

                while (true)
                {
                    string line = await reader.ReadLineAsync();
                    if (line == null)
                    {
                        break;
                    }

                    if (string.IsNullOrWhiteSpace(line))
                    {
                        continue;
                    }

                    TtsStreamEvent streamEvent = TryParseJson<TtsStreamEvent>(line);
                    if (streamEvent == null)
                    {
                        continue;
                    }

                    if (string.Equals(streamEvent.type, "tts_chunk", StringComparison.OrdinalIgnoreCase))
                    {
                        AssistantReply initialReply = BuildStreamChunkAssistantReply(
                            displayResponse,
                            streamEvent.text,
                            streamEvent,
                            threadId,
                            modelId,
                            modelName,
                            streamId,
                            false);
                        _ = ContinueStreamingAssistantReplyAsync(reader, response, streamId, threadId, modelId, modelName);
                        return initialReply;
                    }

                    if (string.Equals(streamEvent.type, "error", StringComparison.OrdinalIgnoreCase))
                    {
                        Debug.LogWarning($"[Backend] Sentence streaming TTS failed before first chunk. {streamEvent.error}");
                        break;
                    }

                    if (string.Equals(streamEvent.type, "done", StringComparison.OrdinalIgnoreCase))
                    {
                        break;
                    }
                }
            }
            catch (WebException exception)
            {
                string backendError = await TryReadWebExceptionAsync(exception);
                Debug.LogWarning(
                    $"[Backend] Sentence streaming TTS request failed. " +
                    $"{(!string.IsNullOrWhiteSpace(backendError) ? backendError : exception.Message)}");
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[Backend] Sentence streaming TTS request failed. {exception.Message}");
            }

            reader?.Dispose();
            responseStream?.Dispose();
            response?.Dispose();
            CompleteBufferedAssistantStream(streamId, acknowledgedOnly: false);
            return null;
        }

        private async Task ContinueStreamingAssistantReplyAsync(
            StreamReader reader,
            HttpWebResponse response,
            string streamId,
            string threadId,
            string modelId,
            string modelName)
        {
            try
            {
                while (true)
                {
                    string line = await reader.ReadLineAsync();
                    if (line == null)
                    {
                        break;
                    }

                    if (string.IsNullOrWhiteSpace(line))
                    {
                        continue;
                    }

                    TtsStreamEvent streamEvent = TryParseJson<TtsStreamEvent>(line);
                    if (streamEvent == null)
                    {
                        continue;
                    }

                    if (string.Equals(streamEvent.type, "tts_chunk", StringComparison.OrdinalIgnoreCase))
                    {
                        AssistantReply continuationReply = BuildStreamChunkAssistantReply(
                            streamEvent.text,
                            streamEvent.text,
                            streamEvent,
                            threadId,
                            modelId,
                            modelName,
                            streamId,
                            true);
                        BufferOrDispatchAssistantReply(continuationReply);
                        continue;
                    }

                    if (string.Equals(streamEvent.type, "error", StringComparison.OrdinalIgnoreCase))
                    {
                        Debug.LogWarning($"[Backend] Sentence streaming TTS chunk failed. {streamEvent.error}");
                        break;
                    }

                    if (string.Equals(streamEvent.type, "done", StringComparison.OrdinalIgnoreCase))
                    {
                        break;
                    }
                }
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[Backend] Sentence streaming continuation ended early. {exception.Message}");
            }
            finally
            {
                reader?.Dispose();
                response?.Dispose();
                CompleteBufferedAssistantStream(streamId, acknowledgedOnly: true);
            }
        }

        private AssistantReply BuildStreamChunkAssistantReply(
            string conversationText,
            string presentationText,
            TtsStreamEvent streamEvent,
            string threadId,
            string modelId,
            string modelName,
            string streamId,
            bool skipConversationLine)
        {
            string resolvedConversationText = AIResponseSanitizer.SanitizeForDisplay(conversationText, "……");
            string resolvedPresentationText = AIResponseSanitizer.SanitizeForDisplay(presentationText, resolvedConversationText);
            bool isFinalStreamChunk = streamEvent != null && streamEvent.is_final;
            SpeechPresentationRequest presentationRequest = BuildSpeechPresentationRequest(
                resolvedPresentationText,
                streamEvent != null ? streamEvent.tts : null,
                streamId,
                skipConversationLine,
                isFinalStreamChunk);
            return new AssistantReply(
                resolvedConversationText,
                presentationRequest,
                threadId,
                modelId,
                modelName,
                streamId,
                skipConversationLine,
                isFinalStreamChunk);
        }

        private SpeechPresentationRequest BuildSpeechPresentationRequest(
            string displayResponse,
            TtsPayload ttsPayload,
            string streamId = null,
            bool isStreamContinuation = false,
            bool isFinalStreamChunk = true)
        {
            float? preferredDuration = ResolvePreferredDuration(ttsPayload != null ? ttsPayload.duration_seconds : 0f);
            string presentationText = BuildModeAwarePresentationText(displayResponse);
            if (ttsPayload == null || string.IsNullOrWhiteSpace(ttsPayload.audio_base64))
            {
                return SpeechPresentationRequest.FromText(
                    presentationText,
                    preferredDuration,
                    streamId,
                    isStreamContinuation,
                    isFinalStreamChunk);
            }

            byte[] audioData = TryDecodeBase64Audio(ttsPayload.audio_base64);
            if (audioData == null || audioData.Length == 0)
            {
                return SpeechPresentationRequest.FromText(
                    presentationText,
                    preferredDuration,
                    streamId,
                    isStreamContinuation,
                    isFinalStreamChunk);
            }

            return new SpeechPresentationRequest(
                presentationText,
                audioData,
                ResolveAudioContentType(ttsPayload.audio_format),
                preferredDuration,
                ttsPayload.lip_sync,
                ttsPayload.lip_sync_format,
                streamId,
                isStreamContinuation,
                isFinalStreamChunk);
        }

        private string BuildModeAwarePresentationText(string displayResponse)
        {
            int maxChars = SessionModes.Normalize(currentSessionMode) switch
            {
                SessionModes.Companion => 180,
                SessionModes.Coding => 72,
                _ => 110,
            };

            return AIResponseSanitizer.CreateBubbleText(displayResponse, maxChars);
        }

        private static byte[] TryDecodeBase64Audio(string encodedAudio)
        {
            if (string.IsNullOrWhiteSpace(encodedAudio))
            {
                return null;
            }

            try
            {
                return Convert.FromBase64String(encodedAudio);
            }
            catch (FormatException exception)
            {
                Debug.LogWarning($"[Backend] Failed to decode TTS audio payload. {exception.Message}");
                return null;
            }
        }

        private static float? ResolvePreferredDuration(float durationSeconds)
        {
            return durationSeconds > 0.05f ? durationSeconds : (float?)null;
        }

        private static string ResolveAudioContentType(string audioFormat)
        {
            string normalized = string.IsNullOrWhiteSpace(audioFormat) ? "wav" : audioFormat.Trim().ToLowerInvariant();
            if (normalized.Contains("/"))
            {
                return normalized;
            }

            switch (normalized)
            {
                case "wav":
                case "wave":
                    return "audio/wav";
                case "mp3":
                    return "audio/mpeg";
                case "ogg":
                    return "audio/ogg";
                default:
                    return $"audio/{normalized}";
            }
        }

        private void RaiseCommandEvents(CommandInfo[] commands)
        {
            if (commands == null)
            {
                return;
            }

            foreach (CommandInfo command in commands)
            {
                _ = HandleCommandEventAsync(command);
            }
        }

        private async Task HandleCommandEventAsync(CommandInfo command)
        {
            if (command == null)
            {
                return;
            }

            if (command.requires_confirmation)
            {
                string requestId = string.IsNullOrWhiteSpace(command.request_id) ? "unknown" : command.request_id;
                OnCommandExecuted?.Invoke($"待确认命令: {command.value} (requestId={requestId})");
                return;
            }

            if (await TryExecuteQueuedSafeCommandLocallyAsync(command))
            {
                return;
            }

            OnCommandExecuted?.Invoke($"{command.type}: {command.value} -> {command.output}");
        }

        private static bool IsQueuedCommand(CommandInfo command)
        {
            if (command == null)
            {
                return false;
            }

            if (command.queued)
            {
                return true;
            }

            return !string.IsNullOrWhiteSpace(command.output) &&
                   command.output.StartsWith("Queued ", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsRemoteQueueFailure(CommandInfo command)
        {
            if (command == null)
            {
                return false;
            }

            return !string.IsNullOrWhiteSpace(command.output) &&
                   command.output.IndexOf("Failed to queue", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsLocallyRunnableSafeCommand(CommandInfo command)
        {
            if (command == null || string.IsNullOrWhiteSpace(command.value))
            {
                return false;
            }

            string normalizedType = string.IsNullOrWhiteSpace(command.type)
                ? string.Empty
                : command.type.Trim().ToLowerInvariant();
            return normalizedType == "open" ||
                   normalizedType == "open_application" ||
                   normalizedType == "url" ||
                   normalizedType == "open_url" ||
                   normalizedType == "folder" ||
                   normalizedType == "open_folder" ||
                   normalizedType == "search" ||
                   normalizedType == "search_files" ||
                   normalizedType == "write_file" ||
                   normalizedType == "writefile";
        }

        private static bool IsRemoteExecutionUnavailableOutput(string output)
        {
            if (string.IsNullOrWhiteSpace(output))
            {
                return false;
            }

            string normalized = output.Trim();
            return normalized.IndexOf("Failed to queue", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   normalized.IndexOf("Executor bridge is disabled", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   normalized.IndexOf("remote desktop actions are unavailable", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   normalized.IndexOf("executor_default_device_id is not configured", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   normalized.IndexOf("远端执行链路未能完成", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   normalized.IndexOf("远端仅返回了排队结果", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool ShouldTryLocalSafeCommandFallback(CommandInfo command)
        {
            if (!IsLocallyRunnableSafeCommand(command) ||
                command == null ||
                command.blocked ||
                command.requires_confirmation ||
                command.executed)
            {
                return false;
            }

            return IsQueuedCommand(command) ||
                   IsRemoteQueueFailure(command) ||
                   IsRemoteExecutionUnavailableOutput(command.output);
        }

        private async Task<bool> TryExecuteQueuedSafeCommandLocallyAsync(CommandInfo command)
        {
            if (!ShouldTryLocalSafeCommandFallback(command))
            {
                return false;
            }

            Debug.Log(
                $"[Backend] Attempting local safe-command fallback. type={command.type}, value={command.value}, " +
                $"success={command.success}, queued={command.queued}, executed={command.executed}, output={command.output}");

            (bool success, string output) = await ExecuteSafeCommandLocallyAsync(command);
            string remoteOutput = string.IsNullOrWhiteSpace(command.output)
                ? (IsQueuedCommand(command) ? "远端仅返回了排队结果。" : "远端执行链路未能完成。")
                : command.output;

            if (success)
            {
                OnCommandExecuted?.Invoke($"本机兜底已执行 {command.type}: {command.value} -> {output} | 远端: {remoteOutput}");
            }
            else
            {
                OnCommandExecuted?.Invoke($"{command.type}: {command.value} -> {remoteOutput} | 本机补执行失败: {output}");
            }

            return true;
        }

        private async Task<(bool success, string output)> ExecuteSafeCommandLocallyAsync(CommandInfo command)
        {
            string normalizedType = string.IsNullOrWhiteSpace(command?.type)
                ? string.Empty
                : command.type.Trim().ToLowerInvariant();
            string value = command?.value?.Trim() ?? string.Empty;
            switch (normalizedType)
            {
                case "open":
                case "open_application":
                    return await OpenApplicationLocallyAsync(value);
                case "url":
                case "open_url":
                    return OpenUrlLocally(value);
                case "folder":
                case "open_folder":
                    return OpenFolderLocally(value);
                case "search":
                case "search_files":
                    return await SearchFilesLocallyAsync(value);
                case "write_file":
                case "writefile":
                    return await WriteFileLocallyAsync(command);
                default:
                    return (false, $"Unsupported local command type: {normalizedType}");
            }
        }

        public static string NormalizeApplicationNameForLocalLaunch(string value)
        {
            return NormalizeApplicationLookupText(value);
        }

        public async Task<(bool success, string normalizedTarget, string output)> OpenApplicationLocallyDirectAsync(string appName)
        {
            string normalizedTarget = NormalizeApplicationNameForLocalLaunch(appName);
            (bool success, string output) result = await OpenApplicationLocallyAsync(normalizedTarget);
            string displayTarget = string.IsNullOrWhiteSpace(normalizedTarget) ? appName : normalizedTarget;

            OnCommandExecuted?.Invoke(
                result.success
                    ? $"本机直开应用: {displayTarget} -> {result.output}"
                    : $"本机直开应用失败: {displayTarget} -> {result.output}");

            return (result.success, displayTarget, result.output);
        }

        private static Task<(bool success, string output)> OpenApplicationLocallyAsync(string appName)
        {
            string normalizedAppName = NormalizeKnownApplicationAlias(appName);
            if (string.IsNullOrWhiteSpace(normalizedAppName))
            {
                return Task.FromResult((false, "应用名称不能为空"));
            }

            bool explicitShellTarget = LooksLikeExplicitShellTarget(normalizedAppName);
            if (explicitShellTarget && TryStartShellTarget(normalizedAppName, out string directOutput))
            {
                return Task.FromResult((true, directOutput));
            }

            string resolvedTarget = TryResolveLocalApplicationTarget(normalizedAppName);
            if (!string.IsNullOrWhiteSpace(resolvedTarget) && TryStartShellTarget(resolvedTarget, out string resolvedOutput))
            {
                return Task.FromResult((true, $"{resolvedOutput} (匹配: {Path.GetFileName(resolvedTarget)})"));
            }

            Debug.LogWarning(
                $"[Backend] Refused low-confidence app launch request. requested={normalizedAppName}");
            return Task.FromResult((false, $"未找到高置信应用匹配，为避免误打开其他程序，已取消这次启动：{normalizedAppName}"));
        }

        private static bool TryStartShellTarget(string target, out string output)
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = target,
                    UseShellExecute = true
                });
                output = $"已打开: {target}";
                return true;
            }
            catch (Exception exception)
            {
                output = exception.Message;
                return false;
            }
        }

        private static bool TryStartApplicationWithArguments(
            string target,
            string arguments,
            string workingDirectory,
            out string output)
        {
            try
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = target,
                    UseShellExecute = true
                };

                if (!string.IsNullOrWhiteSpace(arguments))
                {
                    startInfo.Arguments = arguments;
                }

                if (!string.IsNullOrWhiteSpace(workingDirectory))
                {
                    startInfo.WorkingDirectory = workingDirectory;
                }

                Process.Start(startInfo);
                output = $"已打开: {target}";
                return true;
            }
            catch (Exception exception)
            {
                output = exception.Message;
                return false;
            }
        }

        private CodeEditorOptionData[] GetDetectedCodeEditorsSnapshot()
        {
            EnsureDetectedCodeEditors();
            lock (detectedCodeEditorsSync)
            {
                if (detectedCodeEditors == null || detectedCodeEditors.Length == 0)
                {
                    return Array.Empty<CodeEditorOptionData>();
                }

                return detectedCodeEditors.ToArray();
            }
        }

        private void EnsureDetectedCodeEditors(bool forceRefresh = false)
        {
            lock (detectedCodeEditorsSync)
            {
                if (ShouldReuseDetectedCodeEditorsSnapshot(forceRefresh, detectedCodeEditorsRefreshedAtUtc))
                {
                    return;
                }

                if (detectedCodeEditorsRefreshTask != null && !detectedCodeEditorsRefreshTask.IsCompleted)
                {
                    return;
                }

                detectedCodeEditorsRefreshTask = Task.Run(() =>
                {
                    CodeEditorOptionData[] results;
                    try
                    {
                        results = DetectInstalledCodeEditors();
                    }
                    catch (Exception exception)
                    {
                        RuntimeDiagnosticLog.AddNote($"[Backend] Code editor discovery failed: {exception.Message}");
                        results = Array.Empty<CodeEditorOptionData>();
                    }

                    lock (detectedCodeEditorsSync)
                    {
                        detectedCodeEditors = results ?? Array.Empty<CodeEditorOptionData>();
                        detectedCodeEditorsRefreshedAtUtc = DateTime.UtcNow;
                        detectedCodeEditorsRefreshTask = null;
                    }

                    return results;
                });
            }
        }

        private static bool ShouldReuseDetectedCodeEditorsSnapshot(bool forceRefresh, DateTime refreshedAtUtc)
        {
            if (forceRefresh)
            {
                return false;
            }

            if (refreshedAtUtc == DateTime.MinValue)
            {
                return false;
            }

            return (DateTime.UtcNow - refreshedAtUtc).TotalSeconds < CodeEditorDetectionCacheLifetimeSeconds;
        }

        private CodeEditorOptionData[] DetectInstalledCodeEditors()
        {
            System.Diagnostics.Stopwatch detectionTimer = System.Diagnostics.Stopwatch.StartNew();
            CodeEditorOptionData[] directoryCandidates = DetectCodeEditorsFromDirectories();
            CodeEditorOptionData[] shortcutCandidates = DetectCodeEditorsFromShortcuts();
            CodeEditorOptionData[] registryCandidates = DetectCodeEditorsFromRegistry();

            var options = MergeDetectedCodeEditorOptions(directoryCandidates, shortcutCandidates, registryCandidates)
                .Where(option => option != null &&
                                 !string.IsNullOrWhiteSpace(option.target_path) &&
                                 (File.Exists(option.target_path) ||
                                  option.target_path.EndsWith(".appref-ms", StringComparison.OrdinalIgnoreCase)))
                .OrderBy(option => GetDetectedCodeEditorSortOrder(option.display_name, option.target_path))
                .ThenBy(option => option.display_name, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            detectionTimer.Stop();
            RuntimeDiagnosticLog.AddNote(
                $"[Backend] Code editor discovery completed in {detectionTimer.ElapsedMilliseconds}ms. found={options.Length}");
            return options;
        }

        private CodeEditorOptionData[] DetectCodeEditorsFromDirectories()
        {
            var optionsByKey = new Dictionary<string, CodeEditorOptionData>(StringComparer.OrdinalIgnoreCase);
            foreach (string rootPath in GetCommonApplicationRoots(includeStartMenuRoots: false))
            {
                ScanCodeEditorsInDirectory(rootPath, GetApplicationSearchDepth(rootPath), optionsByKey);
            }

            return optionsByKey.Values.ToArray();
        }

        private static CodeEditorOptionData[] DetectCodeEditorsFromShortcuts()
        {
            var candidates = new List<CodeEditorOptionData>();
            foreach (string rootPath in GetEditorShortcutRoots())
            {
                ScanCodeEditorShortcutsInDirectory(rootPath, GetApplicationSearchDepth(rootPath), candidates);
            }

            return candidates.ToArray();
        }

        private static CodeEditorOptionData[] DetectCodeEditorsFromRegistry()
        {
            var candidates = new List<CodeEditorOptionData>();
            foreach (Dictionary<string, string> values in EnumerateEditorRegistryCandidateMaps())
            {
                if (TryCreateCodeEditorOptionFromRegistryCandidate(values, out CodeEditorOptionData option))
                {
                    candidates.Add(option);
                }
            }

            return candidates.ToArray();
        }

        private static void ScanCodeEditorsInDirectory(
            string rootPath,
            int depthRemaining,
            Dictionary<string, CodeEditorOptionData> optionsByKey)
        {
            if (string.IsNullOrWhiteSpace(rootPath) ||
                optionsByKey == null ||
                depthRemaining < 0 ||
                !Directory.Exists(rootPath))
            {
                return;
            }

            try
            {
                foreach (string filePath in Directory.EnumerateFiles(rootPath))
                {
                    if (!TryCreateDetectedCodeEditorOption(filePath, out CodeEditorOptionData option))
                    {
                        continue;
                    }

                    MergeDetectedCodeEditorOption(optionsByKey, option);
                }
            }
            catch
            {
                // Ignore inaccessible directories while scanning common editor roots.
            }

            if (depthRemaining == 0)
            {
                return;
            }

            try
            {
                foreach (string directoryPath in Directory.EnumerateDirectories(rootPath))
                {
                    ScanCodeEditorsInDirectory(directoryPath, depthRemaining - 1, optionsByKey);
                }
            }
            catch
            {
                // Ignore inaccessible directories while scanning common editor roots.
            }
        }

        private static void ScanCodeEditorShortcutsInDirectory(
            string rootPath,
            int depthRemaining,
            IList<CodeEditorOptionData> candidates)
        {
            if (string.IsNullOrWhiteSpace(rootPath) ||
                candidates == null ||
                depthRemaining < 0 ||
                !Directory.Exists(rootPath))
            {
                return;
            }

            try
            {
                foreach (string filePath in Directory.EnumerateFiles(rootPath))
                {
                    if (!string.Equals(Path.GetExtension(filePath), ".lnk", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    string targetPath = TryResolveShortcutTarget(filePath);
                    if (TryCreateCodeEditorOptionFromShortcutTarget(filePath, targetPath, out CodeEditorOptionData option))
                    {
                        candidates.Add(option);
                    }
                }
            }
            catch
            {
                // Ignore inaccessible shortcut roots while scanning editor launchers.
            }

            if (depthRemaining == 0)
            {
                return;
            }

            try
            {
                foreach (string directoryPath in Directory.EnumerateDirectories(rootPath))
                {
                    ScanCodeEditorShortcutsInDirectory(directoryPath, depthRemaining - 1, candidates);
                }
            }
            catch
            {
                // Ignore inaccessible shortcut roots while scanning editor launchers.
            }
        }

        private static bool TryCreateDetectedCodeEditorOption(string filePath, out CodeEditorOptionData option)
        {
            option = null;
            string normalizedFilePath = NormalizeDetectedCodeEditorCandidatePath(filePath);
            if (!LooksLikeCodeEditorCandidate(normalizedFilePath))
            {
                return false;
            }

            string displayName = ResolveDetectedCodeEditorDisplayName(normalizedFilePath);
            if (string.IsNullOrWhiteSpace(displayName))
            {
                return false;
            }

            option = new CodeEditorOptionData
            {
                id = PreferredCodeEditors.GetCompactIdentity(displayName),
                display_name = displayName,
                target_path = normalizedFilePath,
            };
            return true;
        }

        private static bool TryCreateCodeEditorOptionFromShortcutTarget(
            string shortcutPath,
            string targetPath,
            out CodeEditorOptionData option)
        {
            option = null;
            if (string.IsNullOrWhiteSpace(shortcutPath) || string.IsNullOrWhiteSpace(targetPath))
            {
                return false;
            }

            return TryCreateDetectedCodeEditorOption(targetPath, out option);
        }

        private static bool TryCreateCodeEditorOptionFromRegistryCandidate(
            IReadOnlyDictionary<string, string> values,
            out CodeEditorOptionData option)
        {
            option = null;
            if (values == null || values.Count <= 0)
            {
                return false;
            }

            string displayName = TryGetRegistryValue(
                values,
                "DisplayName",
                "DisplayNameLocalized",
                "QuietDisplayName",
                "FriendlyAppName",
                "AppName",
                "KeyName");

            string appName = TryGetRegistryValue(values, "AppName", "KeyName", "DisplayName");
            string directTargetPath = TryResolveCodeEditorPathFromRegistryValues(values, displayName, appName);
            if (!string.IsNullOrWhiteSpace(directTargetPath) &&
                TryCreateDetectedCodeEditorOption(directTargetPath, out option))
            {
                return true;
            }

            if (!LooksLikeCodeEditorDisplayName(displayName))
            {
                return false;
            }

            string installLocation = TryGetRegistryValue(values, "InstallLocation", "Path");
            string guessedTargetPath = TryBuildLikelyCodeEditorExecutablePath(installLocation, displayName, appName);
            return !string.IsNullOrWhiteSpace(guessedTargetPath) &&
                   TryCreateDetectedCodeEditorOption(guessedTargetPath, out option);
        }

        private static bool LooksLikeCodeEditorCandidate(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return false;
            }

            string normalizedFilePath = NormalizeDetectedCodeEditorCandidatePath(filePath);
            string extension = Path.GetExtension(normalizedFilePath);
            if (!string.Equals(extension, ".exe", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(extension, ".appref-ms", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string compactFullPath = CompactApplicationToken(normalizedFilePath);
            string compactFileName = CompactApplicationToken(Path.GetFileNameWithoutExtension(normalizedFilePath));
            if (string.IsNullOrWhiteSpace(compactFileName) || string.IsNullOrWhiteSpace(compactFullPath))
            {
                return false;
            }

            string[] excludedKeywords =
            {
                "uninstall",
                "installer",
                "update",
                "updater",
                "repair",
                "crash",
                "report",
                "helper",
                "servicehub",
                "telemetry",
                "license",
                "diagnostic",
                "feedback",
                "assistant",
                "bootstrapper",
                "python",
                "node",
                "java",
                "gcc",
                "clang",
                "mingw",
                "toolchain",
                "runtime",
                "redistributable",
                "languagepack",
                "sdk",
                "monitor",
                "service",
            };

            for (int index = 0; index < excludedKeywords.Length; index++)
            {
                if (compactFullPath.Contains(excludedKeywords[index], StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return TryResolveDetectedCodeEditorDisplayName(normalizedFilePath, out _);
        }

        private static string ResolveDetectedCodeEditorDisplayName(string filePath)
        {
            return TryResolveDetectedCodeEditorDisplayName(filePath, out string displayName)
                ? displayName
                : string.Empty;
        }

        private static bool TryResolveDetectedCodeEditorDisplayName(string filePath, out string displayName)
        {
            displayName = string.Empty;
            string rawName = Path.GetFileNameWithoutExtension(filePath);
            string compactFullPath = CompactApplicationToken(filePath);
            string compactName = CompactApplicationToken(rawName);
            if (string.IsNullOrWhiteSpace(compactFullPath))
            {
                return false;
            }

            if (compactName == "cursor")
            {
                displayName = "Cursor";
                return true;
            }

            if (compactName == "windsurf")
            {
                displayName = "Windsurf";
                return true;
            }

            if (compactName == "codeinsiders")
            {
                displayName = "VS Code Insiders";
                return true;
            }

            if (compactName == "code" ||
                compactName == "vscode" ||
                compactName == "visualstudiocode" ||
                compactName == "codium" ||
                compactName == "vscodium")
            {
                displayName = "VS Code";
                return true;
            }

            if (compactName == "devenv")
            {
                if (filePath.IndexOf("2022", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    displayName = "Visual Studio 2022";
                    return true;
                }

                if (filePath.IndexOf("2019", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    displayName = "Visual Studio 2019";
                    return true;
                }

                displayName = "Visual Studio";
                return true;
            }

            if (compactName == "studio64" || compactName == "studio")
            {
                if (compactFullPath.Contains("androidstudio", StringComparison.OrdinalIgnoreCase))
                {
                    displayName = "Android Studio";
                    return true;
                }

                if (compactFullPath.Contains("deveco", StringComparison.OrdinalIgnoreCase))
                {
                    displayName = "DevEco Studio";
                    return true;
                }
            }

            if (compactName == "idea64" || compactName == "idea" || compactName == "intellijidea")
            {
                displayName = "IntelliJ IDEA";
                return true;
            }

            if (compactName == "rider64" || compactName == "rider")
            {
                displayName = "JetBrains Rider";
                return true;
            }

            if (compactName == "pycharm64" || compactName == "pycharm")
            {
                displayName = "PyCharm";
                return true;
            }

            if (compactName == "webstorm64" || compactName == "webstorm")
            {
                displayName = "WebStorm";
                return true;
            }

            if (compactName == "goland64" || compactName == "goland")
            {
                displayName = "GoLand";
                return true;
            }

            if (compactName == "clion64" || compactName == "clion")
            {
                displayName = "CLion";
                return true;
            }

            if (compactName == "phpstorm64" || compactName == "phpstorm")
            {
                displayName = "PhpStorm";
                return true;
            }

            if (compactName == "fleet")
            {
                displayName = "Fleet";
                return true;
            }

            if (compactName == "hbuilderx")
            {
                displayName = "HBuilderX";
                return true;
            }

            if (compactName == "devecostudio" || compactName == "devecostudio64")
            {
                displayName = "DevEco Studio";
                return true;
            }

            if (compactName == "arduino" || compactName == "arduinoide")
            {
                displayName = "Arduino IDE";
                return true;
            }

            if (compactName == "notepad++" || compactName == "notepadplusplus")
            {
                displayName = "Notepad++";
                return true;
            }

            if (compactName == "sublimetext")
            {
                displayName = "Sublime Text";
                return true;
            }

            if (compactName == "eclipse")
            {
                displayName = "Eclipse";
                return true;
            }

            if (compactName == "netbeans" || compactName == "netbeans64")
            {
                displayName = "NetBeans";
                return true;
            }

            if (compactName == "qtcreator")
            {
                displayName = "Qt Creator";
                return true;
            }

            if (compactName == "codeblocks")
            {
                displayName = "Code::Blocks";
                return true;
            }

            if (compactName == "devcpp")
            {
                displayName = "Dev-C++";
                return true;
            }

            if (compactName == "trae" || compactName == "traecn")
            {
                displayName = "Trae CN";
                return true;
            }

            if (compactName == "zed")
            {
                displayName = "Zed";
                return true;
            }

            return false;
        }

        private static int GetDetectedCodeEditorCandidateScore(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return 0;
            }

            string normalizedFilePath = NormalizeDetectedCodeEditorCandidatePath(filePath);
            string extension = Path.GetExtension(normalizedFilePath);
            int score = string.Equals(extension, ".exe", StringComparison.OrdinalIgnoreCase) ? 40 : 25;
            if (File.Exists(normalizedFilePath))
            {
                score += 20;
            }

            string compactPath = CompactApplicationToken(normalizedFilePath);
            if (compactPath.Contains("\\programfiles", StringComparison.OrdinalIgnoreCase) ||
                compactPath.Contains("/programfiles", StringComparison.OrdinalIgnoreCase))
            {
                score += 15;
            }

            if (compactPath.Contains("jetbrains", StringComparison.OrdinalIgnoreCase) ||
                compactPath.Contains("microsoftvscode", StringComparison.OrdinalIgnoreCase) ||
                compactPath.Contains("visualstudio", StringComparison.OrdinalIgnoreCase))
            {
                score += 12;
            }

            return score;
        }

        private static int GetDetectedCodeEditorSortOrder(string displayName, string targetPath)
        {
            string identity = PreferredCodeEditors.GetCompactIdentity(displayName);
            if (identity.Contains("cursor", StringComparison.OrdinalIgnoreCase))
            {
                return 0;
            }

            if (identity.Contains("windsurf", StringComparison.OrdinalIgnoreCase))
            {
                return 1;
            }

            if (identity.Contains("vscode", StringComparison.OrdinalIgnoreCase))
            {
                return 2;
            }

            if (identity.Contains("visualstudio", StringComparison.OrdinalIgnoreCase))
            {
                return 3;
            }

            if (identity.Contains("androidstudio", StringComparison.OrdinalIgnoreCase))
            {
                return 4;
            }

            if (identity.Contains("intellijidea", StringComparison.OrdinalIgnoreCase))
            {
                return 5;
            }

            if (identity.Contains("rider", StringComparison.OrdinalIgnoreCase))
            {
                return 6;
            }

            if (identity.Contains("pycharm", StringComparison.OrdinalIgnoreCase) ||
                identity.Contains("webstorm", StringComparison.OrdinalIgnoreCase) ||
                identity.Contains("goland", StringComparison.OrdinalIgnoreCase) ||
                identity.Contains("clion", StringComparison.OrdinalIgnoreCase) ||
                identity.Contains("phpstorm", StringComparison.OrdinalIgnoreCase))
            {
                return 7;
            }

            if (identity.Contains("fleet", StringComparison.OrdinalIgnoreCase))
            {
                return 8;
            }

            if (identity.Contains("notepad++", StringComparison.OrdinalIgnoreCase) ||
                identity.Contains("notepadplusplus", StringComparison.OrdinalIgnoreCase) ||
                identity.Contains("sublimetext", StringComparison.OrdinalIgnoreCase) ||
                identity.Contains("zed", StringComparison.OrdinalIgnoreCase))
            {
                return 9;
            }

            return 20;
        }

        private static CodeEditorOptionData[] MergeDetectedCodeEditorOptions(
            IReadOnlyCollection<CodeEditorOptionData> directoryCandidates,
            IReadOnlyCollection<CodeEditorOptionData> shortcutCandidates,
            IReadOnlyCollection<CodeEditorOptionData> registryCandidates)
        {
            var merged = new Dictionary<string, CodeEditorOptionData>(StringComparer.OrdinalIgnoreCase);

            void MergeCollection(IReadOnlyCollection<CodeEditorOptionData> candidates)
            {
                if (candidates == null)
                {
                    return;
                }

                foreach (CodeEditorOptionData candidate in candidates)
                {
                    MergeDetectedCodeEditorOption(merged, candidate);
                }
            }

            MergeCollection(directoryCandidates);
            MergeCollection(shortcutCandidates);
            MergeCollection(registryCandidates);

            return merged.Values
                .OrderBy(option => GetDetectedCodeEditorSortOrder(option.display_name, option.target_path))
                .ThenBy(option => option.display_name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        private static void MergeDetectedCodeEditorOption(
            IDictionary<string, CodeEditorOptionData> optionsByKey,
            CodeEditorOptionData option)
        {
            if (optionsByKey == null ||
                option == null ||
                string.IsNullOrWhiteSpace(option.target_path) ||
                !LooksLikeCodeEditorCandidate(option.target_path))
            {
                return;
            }

            string optionKey =
                $"{PreferredCodeEditors.GetCompactIdentity(option.display_name)}|{GetEquivalentApplicationCandidateIdentity(option.target_path)}";
            if (optionsByKey.TryGetValue(optionKey, out CodeEditorOptionData existingOption))
            {
                int existingScore = GetDetectedCodeEditorCandidateScore(existingOption.target_path);
                int nextScore = GetDetectedCodeEditorCandidateScore(option.target_path);
                if (nextScore <= existingScore)
                {
                    return;
                }
            }

            optionsByKey[optionKey] = option;
        }

        private static string[] GetCommonApplicationRoots(bool includeStartMenuRoots)
        {
            var roots = new List<string>();

            void AddRoot(string path)
            {
                if (string.IsNullOrWhiteSpace(path))
                {
                    return;
                }

                if (roots.Any(existing => string.Equals(existing, path, StringComparison.OrdinalIgnoreCase)))
                {
                    return;
                }

                roots.Add(path);
            }

            if (includeStartMenuRoots)
            {
                AddRoot(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs"));
                AddRoot(Environment.GetFolderPath(Environment.SpecialFolder.Programs));
                AddRoot(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms));
                AddRoot(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
                AddRoot(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory));
            }

            AddRoot(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
            AddRoot(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
            AddRoot(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
            AddRoot(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"));
            return roots.ToArray();
        }

        private static string[] GetEditorShortcutRoots()
        {
            var roots = new List<string>();

            void AddRoot(string path)
            {
                if (string.IsNullOrWhiteSpace(path))
                {
                    return;
                }

                if (roots.Any(existing => string.Equals(existing, path, StringComparison.OrdinalIgnoreCase)))
                {
                    return;
                }

                roots.Add(path);
            }

            AddRoot(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs"));
            AddRoot(Environment.GetFolderPath(Environment.SpecialFolder.Programs));
            AddRoot(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms));
            AddRoot(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
            AddRoot(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory));
            return roots.ToArray();
        }

        private static string TryResolveShortcutTarget(string shortcutPath)
        {
            if (string.IsNullOrWhiteSpace(shortcutPath) ||
                !string.Equals(Path.GetExtension(shortcutPath), ".lnk", StringComparison.OrdinalIgnoreCase))
            {
                return string.Empty;
            }

            object shell = null;
            object shortcut = null;

            try
            {
                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null)
                {
                    return string.Empty;
                }

                shell = Activator.CreateInstance(shellType);
                MethodInfo createShortcut = shellType.GetMethod("CreateShortcut");
                if (createShortcut == null)
                {
                    return string.Empty;
                }

                shortcut = createShortcut.Invoke(shell, new object[] { shortcutPath });
                if (shortcut == null)
                {
                    return string.Empty;
                }

                PropertyInfo targetPathProperty = shortcut.GetType().GetProperty("TargetPath");
                string targetPath = targetPathProperty?.GetValue(shortcut, null) as string;
                if (string.IsNullOrWhiteSpace(targetPath))
                {
                    object lateBoundTarget = shortcut.GetType().InvokeMember(
                        "TargetPath",
                        BindingFlags.GetProperty,
                        null,
                        shortcut,
                        null);
                    targetPath = lateBoundTarget as string;
                }

                return NormalizeDetectedCodeEditorCandidatePath(targetPath);
            }
            catch
            {
                return string.Empty;
            }
            finally
            {
                ReleaseComObject(shortcut);
                ReleaseComObject(shell);
            }
        }

        private static List<Dictionary<string, string>> EnumerateEditorRegistryCandidateMaps()
        {
            var maps = new List<Dictionary<string, string>>();
            string[] registryRoots =
            {
                @"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
                @"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths",
                @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths",
                @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths",
            };

            for (int index = 0; index < registryRoots.Length; index++)
            {
                string registryRoot = registryRoots[index];
                AppendRegistrySubKeyCandidates(
                    maps,
                    registryRoot,
                    includeAppName: registryRoot.IndexOf("App Paths", StringComparison.OrdinalIgnoreCase) >= 0);
            }

            return maps;
        }

        private static void AppendRegistrySubKeyCandidates(
            IList<Dictionary<string, string>> maps,
            string registryPath,
            bool includeAppName = false)
        {
            if (maps == null || string.IsNullOrWhiteSpace(registryPath))
            {
                return;
            }

            try
            {
                foreach (Dictionary<string, string> candidate in ParseRegistryQueryOutput(
                             ExecuteRegistryQuery(registryPath),
                             includeAppName))
                {
                    if (candidate != null && candidate.Count > 0)
                    {
                        maps.Add(candidate);
                    }
                }
            }
            catch
            {
                // Ignore registry hives that are unavailable in the current runtime environment.
            }
        }

        private static IEnumerable<Dictionary<string, string>> ParseRegistryQueryOutput(
            string output,
            bool includeAppName)
        {
            if (string.IsNullOrWhiteSpace(output))
            {
                yield break;
            }

            Dictionary<string, string> current = null;
            string[] lines = output.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
            for (int index = 0; index < lines.Length; index++)
            {
                string line = lines[index];
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                string trimmed = line.Trim();
                if (trimmed.StartsWith("HKEY_", StringComparison.OrdinalIgnoreCase))
                {
                    if (current != null && current.Count > 0)
                    {
                        yield return current;
                    }

                    current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["KeyPath"] = trimmed,
                    };

                    string keyName = trimmed;
                    int separatorIndex = Math.Max(trimmed.LastIndexOf('\\'), trimmed.LastIndexOf('/'));
                    if (separatorIndex >= 0 && separatorIndex < trimmed.Length - 1)
                    {
                        keyName = trimmed.Substring(separatorIndex + 1);
                    }

                    current["KeyName"] = keyName;
                    if (includeAppName)
                    {
                        current["AppName"] = Path.GetFileNameWithoutExtension(keyName);
                    }

                    continue;
                }

                if (current == null)
                {
                    continue;
                }

                string[] parts = Regex.Split(trimmed, @"\s{2,}");
                if (parts.Length < 3)
                {
                    continue;
                }

                string valueName = string.IsNullOrWhiteSpace(parts[0]) ? "Default" : parts[0].Trim();
                string valueData = string.Join(" ", parts.Skip(2)).Trim();
                if (!string.IsNullOrWhiteSpace(valueData))
                {
                    current[valueName] = valueData;
                }
            }

            if (current != null && current.Count > 0)
            {
                yield return current;
            }
        }

        private static string ExecuteRegistryQuery(string registryPath)
        {
            if (string.IsNullOrWhiteSpace(registryPath))
            {
                return string.Empty;
            }

            try
            {
                var processInfo = new ProcessStartInfo
                {
                    FileName = "reg.exe",
                    Arguments = $"query \"{registryPath}\" /s",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };

                using (Process process = Process.Start(processInfo))
                {
                    if (process == null)
                    {
                        return string.Empty;
                    }

                    string output = process.StandardOutput.ReadToEnd();
                    string error = process.StandardError.ReadToEnd();
                    process.WaitForExit();
                    return process.ExitCode == 0 || !string.IsNullOrWhiteSpace(output)
                        ? output
                        : error;
                }
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string TryResolveCodeEditorPathFromRegistryValues(
            IReadOnlyDictionary<string, string> values,
            string displayName,
            string appName)
        {
            string[] directPathKeys =
            {
                "DisplayIcon",
                "QuietDisplayIcon",
                "Default",
                "ExecutablePath",
                "Path",
            };

            for (int index = 0; index < directPathKeys.Length; index++)
            {
                string normalizedPath = NormalizeDetectedCodeEditorCandidatePath(
                    TryGetRegistryValue(values, directPathKeys[index]));
                if (string.IsNullOrWhiteSpace(normalizedPath))
                {
                    continue;
                }

                if (LooksLikeCodeEditorCandidate(normalizedPath))
                {
                    return normalizedPath;
                }

                string guessedPath = TryBuildLikelyCodeEditorExecutablePath(normalizedPath, displayName, appName);
                if (!string.IsNullOrWhiteSpace(guessedPath) &&
                    LooksLikeCodeEditorCandidate(guessedPath))
                {
                    return guessedPath;
                }
            }

            string installLocation = TryGetRegistryValue(values, "InstallLocation");
            string fallbackPath = TryBuildLikelyCodeEditorExecutablePath(installLocation, displayName, appName);
            return !string.IsNullOrWhiteSpace(fallbackPath) && LooksLikeCodeEditorCandidate(fallbackPath)
                ? fallbackPath
                : string.Empty;
        }

        private static string TryBuildLikelyCodeEditorExecutablePath(
            string basePath,
            params string[] hints)
        {
            string normalizedBasePath = NormalizeDetectedCodeEditorCandidatePath(basePath);
            if (string.IsNullOrWhiteSpace(normalizedBasePath))
            {
                return string.Empty;
            }

            if (string.Equals(Path.GetExtension(normalizedBasePath), ".exe", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Path.GetExtension(normalizedBasePath), ".appref-ms", StringComparison.OrdinalIgnoreCase))
            {
                return normalizedBasePath;
            }

            string[] candidateExecutableNames = GetLikelyCodeEditorExecutableNames(hints);
            if (candidateExecutableNames.Length <= 0)
            {
                return string.Empty;
            }

            var searchRoots = new List<string> { normalizedBasePath };
            if (!normalizedBasePath.EndsWith("\\bin", StringComparison.OrdinalIgnoreCase) &&
                !normalizedBasePath.EndsWith("/bin", StringComparison.OrdinalIgnoreCase))
            {
                searchRoots.Add(Path.Combine(normalizedBasePath, "bin"));
            }

            string compactBase = CompactApplicationToken(normalizedBasePath);
            if (!compactBase.Contains("\\current", StringComparison.OrdinalIgnoreCase) &&
                !compactBase.Contains("/current", StringComparison.OrdinalIgnoreCase))
            {
                searchRoots.Add(Path.Combine(normalizedBasePath, "current"));
            }

            for (int rootIndex = 0; rootIndex < searchRoots.Count; rootIndex++)
            {
                string root = searchRoots[rootIndex];
                for (int fileIndex = 0; fileIndex < candidateExecutableNames.Length; fileIndex++)
                {
                    string candidatePath = Path.Combine(root, candidateExecutableNames[fileIndex]);
                    if (File.Exists(candidatePath) || LooksLikeCodeEditorCandidate(candidatePath))
                    {
                        return candidatePath;
                    }
                }
            }

            return Path.Combine(searchRoots[0], candidateExecutableNames[0]);
        }

        private static string[] GetLikelyCodeEditorExecutableNames(params string[] hints)
        {
            string joinedHints = string.Join(" ", hints.Where(hint => !string.IsNullOrWhiteSpace(hint)));
            string normalized = PreferredCodeEditors.Normalize(joinedHints);
            switch (normalized)
            {
                case PreferredCodeEditors.Cursor:
                    return new[] { "Cursor.exe" };
                case PreferredCodeEditors.Windsurf:
                    return new[] { "Windsurf.exe" };
                case PreferredCodeEditors.VSCode:
                    return new[] { "Code.exe", "Code - Insiders.exe" };
                case PreferredCodeEditors.VisualStudio:
                    return new[] { "devenv.exe" };
                case PreferredCodeEditors.AndroidStudio:
                    return new[] { "studio64.exe", "studio.exe" };
                case PreferredCodeEditors.IntelliJIdea:
                    return new[] { "idea64.exe", "idea.exe" };
                case PreferredCodeEditors.Rider:
                    return new[] { "rider64.exe", "rider.exe" };
                case PreferredCodeEditors.PyCharm:
                    return new[] { "pycharm64.exe", "pycharm.exe" };
                case PreferredCodeEditors.WebStorm:
                    return new[] { "webstorm64.exe", "webstorm.exe" };
                case PreferredCodeEditors.GoLand:
                    return new[] { "goland64.exe", "goland.exe" };
                case PreferredCodeEditors.CLion:
                    return new[] { "clion64.exe", "clion.exe" };
                case PreferredCodeEditors.PhpStorm:
                    return new[] { "phpstorm64.exe", "phpstorm.exe" };
                case PreferredCodeEditors.Fleet:
                    return new[] { "Fleet.exe" };
                case PreferredCodeEditors.HBuilderX:
                    return new[] { "HBuilderX.exe" };
                case PreferredCodeEditors.DevEcoStudio:
                    return new[] { "devecostudio64.exe", "devecostudio.exe", "studio64.exe", "studio.exe" };
                case PreferredCodeEditors.ArduinoIDE:
                    return new[] { "arduino.exe", "Arduino IDE.exe" };
                case PreferredCodeEditors.NotepadPlusPlus:
                    return new[] { "notepad++.exe" };
                case PreferredCodeEditors.SublimeText:
                    return new[] { "sublime_text.exe" };
                case PreferredCodeEditors.Eclipse:
                    return new[] { "eclipse.exe" };
                case PreferredCodeEditors.NetBeans:
                    return new[] { "netbeans64.exe", "netbeans.exe" };
                case PreferredCodeEditors.QtCreator:
                    return new[] { "qtcreator.exe" };
                case PreferredCodeEditors.CodeBlocks:
                    return new[] { "codeblocks.exe" };
                case PreferredCodeEditors.DevCpp:
                    return new[] { "devcpp.exe" };
                case PreferredCodeEditors.Zed:
                    return new[] { "Zed.exe" };
                case PreferredCodeEditors.TraeCN:
                    return new[] { "Trae.exe", "Trae CN.exe" };
                default:
                    return Array.Empty<string>();
            }
        }

        private static string TryGetRegistryValue(
            IReadOnlyDictionary<string, string> values,
            params string[] keys)
        {
            if (values == null || keys == null)
            {
                return string.Empty;
            }

            for (int index = 0; index < keys.Length; index++)
            {
                string key = keys[index];
                if (string.IsNullOrWhiteSpace(key))
                {
                    continue;
                }

                if (values.TryGetValue(key, out string value) && !string.IsNullOrWhiteSpace(value))
                {
                    return value.Trim();
                }
            }

            return string.Empty;
        }

        private static bool LooksLikeCodeEditorDisplayName(string displayName)
        {
            if (string.IsNullOrWhiteSpace(displayName))
            {
                return false;
            }

            string lowered = displayName.Trim().ToLowerInvariant();
            string[] excludedTerms =
            {
                "installer",
                "runtime",
                "language pack",
                "languagepack",
                "tools for office",
                "redistributable",
                "sdk",
                "monitor",
                "telemetry",
                "uninstall",
                "update",
                "driver",
                "nsight",
            };

            for (int index = 0; index < excludedTerms.Length; index++)
            {
                if (lowered.Contains(excludedTerms[index], StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            if (lowered.Contains("microsoft visual studio", StringComparison.OrdinalIgnoreCase))
            {
                return lowered.Contains("community", StringComparison.OrdinalIgnoreCase) ||
                       lowered.Contains("professional", StringComparison.OrdinalIgnoreCase) ||
                       lowered.Contains("enterprise", StringComparison.OrdinalIgnoreCase);
            }

            return !string.Equals(PreferredCodeEditors.Normalize(displayName), PreferredCodeEditors.Auto, StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizeDetectedCodeEditorCandidatePath(string candidatePath)
        {
            if (string.IsNullOrWhiteSpace(candidatePath))
            {
                return string.Empty;
            }

            string normalized = Environment.ExpandEnvironmentVariables(candidatePath.Trim());
            while (normalized.StartsWith("@", StringComparison.Ordinal))
            {
                normalized = normalized.Substring(1).Trim();
            }

            normalized = normalized.Trim().Trim('"').Trim();
            string[] supportedExtensions = { ".exe", ".appref-ms", ".lnk" };
            for (int index = 0; index < supportedExtensions.Length; index++)
            {
                string extension = supportedExtensions[index];
                int extensionIndex = normalized.IndexOf(extension, StringComparison.OrdinalIgnoreCase);
                if (extensionIndex >= 0)
                {
                    return normalized.Substring(0, extensionIndex + extension.Length).Trim().Trim('"');
                }
            }

            return normalized.TrimEnd('\\', '/').Trim();
        }

        private static void ReleaseComObject(object value)
        {
            try
            {
                if (value != null && Marshal.IsComObject(value))
                {
                    Marshal.ReleaseComObject(value);
                }
            }
            catch
            {
                // Ignore COM cleanup failures while resolving editor shortcuts.
            }
        }

        private string ResolvePreferredCodeEditorSelection(string editorValue)
        {
            CodeEditorOptionData[] snapshot;
            lock (detectedCodeEditorsSync)
            {
                snapshot = detectedCodeEditors != null && detectedCodeEditors.Length > 0
                    ? detectedCodeEditors.ToArray()
                    : Array.Empty<CodeEditorOptionData>();
            }

            return ResolvePreferredCodeEditorSelectionFromSnapshot(editorValue, snapshot);
        }

        private static string ResolvePreferredCodeEditorSelectionFromSnapshot(
            string editorValue,
            IReadOnlyCollection<CodeEditorOptionData> detectedEditors)
        {
            string normalizedEditor = PreferredCodeEditors.Normalize(editorValue);
            if (PreferredCodeEditors.IsAuto(normalizedEditor))
            {
                return PreferredCodeEditors.Auto;
            }

            if (PreferredCodeEditors.IsExplicitTarget(normalizedEditor))
            {
                return normalizedEditor;
            }

            if (detectedEditors == null)
            {
                return normalizedEditor;
            }

            foreach (CodeEditorOptionData option in detectedEditors)
            {
                if (option == null || string.IsNullOrWhiteSpace(option.target_path))
                {
                    continue;
                }

                if (PreferredCodeEditors.EqualsSelection(option.display_name, normalizedEditor) ||
                    PreferredCodeEditors.EqualsSelection(option.target_path, normalizedEditor))
                {
                    return option.target_path;
                }
            }

            return normalizedEditor;
        }

        private static string TryResolveCodeEditorTarget(string editorValue)
        {
            string normalizedEditor = PreferredCodeEditors.Normalize(editorValue);
            if (PreferredCodeEditors.IsExplicitTarget(normalizedEditor))
            {
                return normalizedEditor;
            }

            if (instance != null)
            {
                CodeEditorOptionData[] availableEditors = instance.GetDetectedCodeEditorsSnapshot();
                for (int index = 0; index < availableEditors.Length; index++)
                {
                    CodeEditorOptionData option = availableEditors[index];
                    if (option == null || string.IsNullOrWhiteSpace(option.target_path))
                    {
                        continue;
                    }

                    if (PreferredCodeEditors.EqualsSelection(option.display_name, normalizedEditor) ||
                        PreferredCodeEditors.EqualsSelection(option.target_path, normalizedEditor))
                    {
                        return option.target_path;
                    }
                }
            }

            return TryResolveLocalApplicationTarget(normalizedEditor);
        }

        private static string TryResolveLocalApplicationTarget(string appName)
        {
            HashSet<string> tokens = BuildApplicationSearchTokens(appName);
            if (tokens.Count == 0)
            {
                return string.Empty;
            }

            string[] roots = GetCommonApplicationRoots(includeStartMenuRoots: true);

            int bestScore = 0;
            string bestMatchPath = string.Empty;
            int secondBestScore = 0;
            string secondBestPath = string.Empty;
            foreach (string root in roots)
            {
                TryFindApplicationTargetInDirectory(
                    root,
                    tokens,
                    appName,
                    depthRemaining: GetApplicationSearchDepth(root),
                    ref bestScore,
                    ref bestMatchPath,
                    ref secondBestScore,
                    ref secondBestPath);
            }

            if (!string.IsNullOrWhiteSpace(bestMatchPath))
            {
                int minimumAcceptedScore = GetMinimumAcceptedApplicationMatchScore(appName);
                int minimumScoreGap = GetMinimumAcceptedApplicationScoreGap(appName, bestScore, secondBestScore);
                int scoreGap = bestScore - secondBestScore;
                bool equivalentTopCandidates = AreEquivalentApplicationCandidates(bestMatchPath, secondBestPath);
                if (bestScore >= minimumAcceptedScore &&
                    (equivalentTopCandidates || scoreGap >= minimumScoreGap))
                {
                    return bestMatchPath;
                }

                Debug.LogWarning(
                    $"[Backend] Rejected low-confidence or ambiguous application match. requested={appName}, score={bestScore}, threshold={minimumAcceptedScore}, second={secondBestScore}, gap={scoreGap}, minGap={minimumScoreGap}, equivalentTopCandidates={equivalentTopCandidates}, candidate={bestMatchPath}, secondCandidate={secondBestPath}");
            }

            return string.Empty;
        }

        private static HashSet<string> BuildApplicationSearchTokens(string appName)
        {
            var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void AddToken(string candidate)
            {
                string compact = CompactApplicationToken(candidate);
                if (!string.IsNullOrWhiteSpace(compact))
                {
                    tokens.Add(compact);
                }
            }

            string normalized = string.IsNullOrWhiteSpace(appName) ? string.Empty : appName.Trim();
            AddToken(normalized);
            AddToken(Path.GetFileNameWithoutExtension(normalized));
            AddToken(NormalizeApplicationLookupText(normalized));

            string compactNormalized = CompactApplicationToken(normalized);
            string lowered = normalized.ToLowerInvariant();
            if (lowered.Contains("qq音乐") || lowered.Contains("qqmusic") || lowered.Contains("qq music"))
            {
                AddToken("QQMusic");
                AddToken("QQMusic.exe");
                AddToken("qqmusic");
            }

            if (lowered.Contains("微信") || lowered.Contains("wechat"))
            {
                AddToken("WeChat");
                AddToken("Weixin");
            }

            if (lowered == "qq" || lowered.Contains("腾讯qq"))
            {
                AddToken("QQ");
                AddToken("TencentQQ");
            }

            if (lowered.Contains("网易云音乐") || lowered.Contains("cloudmusic"))
            {
                AddToken("CloudMusic");
                AddToken("NeteaseCloudMusic");
                AddToken("NetEase Cloud Music");
            }

            if (lowered.Contains("vscode") || lowered.Contains("vs code") || lowered.Contains("visual studio code"))
            {
                AddToken("Code");
                AddToken("Code.exe");
                AddToken("VSCode");
            }

            if (lowered.Contains("cursor"))
            {
                AddToken("Cursor");
                AddToken("Cursor.exe");
            }

            if (lowered.Contains("android studio") || lowered.Contains("androidstudio") || lowered.Contains("studio64"))
            {
                AddToken("Android Studio");
                AddToken("studio64");
                AddToken("studio");
            }

            if (lowered.Contains("visual studio") && !lowered.Contains("code"))
            {
                AddToken("VisualStudio");
                AddToken("devenv");
            }

            if (IsKnownChromeAlias(compactNormalized) ||
                lowered.Contains("chrome") ||
                lowered.Contains("google") ||
                lowered.Contains("谷歌"))
            {
                AddToken("Chrome");
                AddToken("GoogleChrome");
                AddToken("Google Chrome");
            }

            if (lowered.Contains("edge"))
            {
                AddToken("msedge");
                AddToken("Edge");
            }

            if (lowered.Contains("steam"))
            {
                AddToken("steam");
            }

            if (lowered.Contains("trae"))
            {
                AddToken("TraeCN");
                AddToken("Trae CN");
                AddToken("Trae");
            }

            return tokens;
        }

        private static string NormalizeApplicationLookupText(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            string normalized = value.Trim();
            string[] removableFragments =
            {
                "客户端",
                "应用程序",
                "应用",
                "程序",
                "软件",
                "助手",
                "桌面版",
                "最新版",
                "app",
                "application",
                "client",
            };

            for (int index = 0; index < removableFragments.Length; index++)
            {
                normalized = ReplaceIgnoreCase(normalized, removableFragments[index], string.Empty);
            }

            return NormalizeKnownApplicationAlias(normalized);
        }

        private static string NormalizeKnownApplicationAlias(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            string normalized = value.Trim();
            string compact = CompactApplicationToken(normalized);
            if (string.IsNullOrWhiteSpace(compact))
            {
                return normalized;
            }

            if (IsKnownQqMusicAlias(compact))
            {
                return "QQ音乐";
            }

            if (IsKnownQqAlias(compact))
            {
                return "QQ";
            }

            if (IsKnownWeChatAlias(compact))
            {
                return "微信";
            }

            if (IsKnownCloudMusicAlias(compact))
            {
                return "网易云音乐";
            }

            if (IsKnownChromeAlias(compact))
            {
                return "Chrome";
            }

            if (IsKnownTraeCnAlias(compact))
            {
                return "Trae CN";
            }

            if (IsKnownCursorAlias(compact))
            {
                return "Cursor";
            }

            if (IsKnownAndroidStudioAlias(compact))
            {
                return "Android Studio";
            }

            return normalized;
        }

        private static bool IsKnownQqAlias(string compact)
        {
            if (string.IsNullOrWhiteSpace(compact))
            {
                return false;
            }

            string[] exactAliases =
            {
                "qq",
                "腾讯qq",
                "腾讯扣扣",
                "扣扣",
                "秋秋",
                "球球",
                "你这个对",
                "你这个队",
                "你这个堆",
                "你这个q",
                "你这个扣",
            };

            for (int index = 0; index < exactAliases.Length; index++)
            {
                if (string.Equals(compact, exactAliases[index], StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsKnownQqMusicAlias(string compact)
        {
            if (string.IsNullOrWhiteSpace(compact))
            {
                return false;
            }

            string[] exactAliases =
            {
                "qq音乐",
                "qqmusic",
                "扣扣音乐",
                "秋秋音乐",
                "球球音乐",
                "腾讯音乐",
                "q音乐",
                "qmusic",
                "你这个对音乐",
                "你这个队音乐",
            };

            for (int index = 0; index < exactAliases.Length; index++)
            {
                if (string.Equals(compact, exactAliases[index], StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return compact.Contains("qqmusic") ||
                   compact.Contains("qq音乐");
        }

        private static bool IsKnownWeChatAlias(string compact)
        {
            if (string.IsNullOrWhiteSpace(compact))
            {
                return false;
            }

            string[] exactAliases =
            {
                "微信",
                "wechat",
                "weixin",
                "微讯",
                "微星",
                "vx",
            };

            for (int index = 0; index < exactAliases.Length; index++)
            {
                if (string.Equals(compact, exactAliases[index], StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsKnownCloudMusicAlias(string compact)
        {
            if (string.IsNullOrWhiteSpace(compact))
            {
                return false;
            }

            string[] exactAliases =
            {
                "网易云音乐",
                "cloudmusic",
                "neteasecloudmusic",
                "网易云",
                "云音乐",
            };

            for (int index = 0; index < exactAliases.Length; index++)
            {
                if (string.Equals(compact, exactAliases[index], StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsKnownChromeAlias(string compact)
        {
            if (string.IsNullOrWhiteSpace(compact))
            {
                return false;
            }

            string[] exactAliases =
            {
                "chrome",
                "google",
                "googlechrome",
                "googlebrowser",
                "google浏览器",
                "google的浏览器",
                "谷歌",
                "谷歌浏览器",
                "谷歌的浏览器",
                "chrome浏览器",
            };

            for (int index = 0; index < exactAliases.Length; index++)
            {
                if (string.Equals(compact, exactAliases[index], StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return compact.Contains("googlechrome", StringComparison.OrdinalIgnoreCase) ||
                   compact.Contains("googlebrowser", StringComparison.OrdinalIgnoreCase) ||
                   compact.Contains("google浏览器", StringComparison.OrdinalIgnoreCase) ||
                   compact.Contains("谷歌浏览器", StringComparison.OrdinalIgnoreCase) ||
                   compact.Contains("chrome浏览器", StringComparison.OrdinalIgnoreCase) ||
                   (compact.Contains("google", StringComparison.OrdinalIgnoreCase) &&
                    compact.Contains("浏览器", StringComparison.OrdinalIgnoreCase));
        }

        private static bool IsKnownTraeCnAlias(string compact)
        {
            if (string.IsNullOrWhiteSpace(compact))
            {
                return false;
            }

            string[] exactAliases =
            {
                "traecn",
                "trae",
                "trae中国",
                "traecn中国",
                "翠西快",
                "崔西快",
                "脆西快",
                "翠西开",
                "崔西开",
            };

            for (int index = 0; index < exactAliases.Length; index++)
            {
                if (string.Equals(compact, exactAliases[index], StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return compact.IndexOf("traecn", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   (compact.IndexOf("trae", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    compact.IndexOf("cn", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static bool IsKnownCursorAlias(string compact)
        {
            if (string.IsNullOrWhiteSpace(compact))
            {
                return false;
            }

            string[] exactAliases =
            {
                "cursor",
                "cursoreditor"
            };

            for (int index = 0; index < exactAliases.Length; index++)
            {
                if (string.Equals(compact, exactAliases[index], StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return compact.Contains("cursor", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsKnownAndroidStudioAlias(string compact)
        {
            if (string.IsNullOrWhiteSpace(compact))
            {
                return false;
            }

            string[] exactAliases =
            {
                "androidstudio",
                "androidstudioide",
                "studio64",
                "studio"
            };

            for (int index = 0; index < exactAliases.Length; index++)
            {
                if (string.Equals(compact, exactAliases[index], StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return compact.Contains("androidstudio", StringComparison.OrdinalIgnoreCase) ||
                   compact.Contains("studio64", StringComparison.OrdinalIgnoreCase);
        }

        private static string ReplaceIgnoreCase(string source, string oldValue, string newValue)
        {
            if (string.IsNullOrEmpty(source) ||
                string.IsNullOrEmpty(oldValue) ||
                string.Equals(oldValue, newValue, StringComparison.Ordinal))
            {
                return source;
            }

            var builder = new StringBuilder(source.Length);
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

        private static string CompactApplicationToken(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            var builder = new StringBuilder(value.Length);
            foreach (char character in value)
            {
                if (!char.IsWhiteSpace(character) && character != '-' && character != '_' && character != '.')
                {
                    builder.Append(char.ToLowerInvariant(character));
                }
            }

            return builder.ToString();
        }

        private static void TryFindApplicationTargetInDirectory(
            string rootPath,
            HashSet<string> tokens,
            string requestedAppName,
            int depthRemaining,
            ref int bestScore,
            ref string bestMatchPath,
            ref int secondBestScore,
            ref string secondBestPath)
        {
            if (string.IsNullOrWhiteSpace(rootPath) || !Directory.Exists(rootPath) || depthRemaining < 0)
            {
                return;
            }

            try
            {
                foreach (string filePath in Directory.EnumerateFiles(rootPath))
                {
                    int score = GetApplicationCandidateMatchScore(filePath, tokens, requestedAppName);
                    UpdateTopApplicationMatches(
                        filePath,
                        score,
                        ref bestScore,
                        ref bestMatchPath,
                        ref secondBestScore,
                        ref secondBestPath);
                }
            }
            catch
            {
                // Ignore inaccessible directories while scanning common application roots.
            }

            if (depthRemaining == 0)
            {
                return;
            }

            try
            {
                foreach (string directoryPath in Directory.EnumerateDirectories(rootPath))
                {
                    TryFindApplicationTargetInDirectory(
                        directoryPath,
                        tokens,
                        requestedAppName,
                        depthRemaining - 1,
                        ref bestScore,
                        ref bestMatchPath,
                        ref secondBestScore,
                        ref secondBestPath);
                }
            }
            catch
            {
                // Ignore inaccessible directories while scanning common application roots.
            }
        }

        private static void UpdateTopApplicationMatches(
            string filePath,
            int score,
            ref int bestScore,
            ref string bestMatchPath,
            ref int secondBestScore,
            ref string secondBestPath)
        {
            if (score <= 0 || string.IsNullOrWhiteSpace(filePath))
            {
                return;
            }

            if (string.Equals(filePath, bestMatchPath, StringComparison.OrdinalIgnoreCase))
            {
                if (score > bestScore)
                {
                    bestScore = score;
                }

                return;
            }

            if (score > bestScore)
            {
                secondBestScore = bestScore;
                secondBestPath = bestMatchPath;
                bestScore = score;
                bestMatchPath = filePath;
                return;
            }

            if (string.Equals(filePath, secondBestPath, StringComparison.OrdinalIgnoreCase))
            {
                if (score > secondBestScore)
                {
                    secondBestScore = score;
                }

                return;
            }

            if (score > secondBestScore)
            {
                secondBestScore = score;
                secondBestPath = filePath;
            }
        }

        private static int GetApplicationCandidateMatchScore(string filePath, HashSet<string> tokens, string requestedAppName)
        {
            string extension = Path.GetExtension(filePath);
            if (!string.Equals(extension, ".lnk", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(extension, ".exe", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(extension, ".appref-ms", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(extension, ".url", StringComparison.OrdinalIgnoreCase))
            {
                return 0;
            }

            string compactFileName = CompactApplicationToken(Path.GetFileNameWithoutExtension(filePath));
            string compactFullPath = CompactApplicationToken(filePath);
            if (string.IsNullOrWhiteSpace(compactFileName))
            {
                return 0;
            }

            if (!IsApplicationCandidateCompatible(requestedAppName, compactFileName, compactFullPath))
            {
                return 0;
            }

            int bestScore = GetApplicationContainerScore(extension, compactFullPath);
            foreach (string token in tokens)
            {
                if (string.IsNullOrWhiteSpace(token))
                {
                    continue;
                }

                if (string.Equals(compactFileName, token, StringComparison.OrdinalIgnoreCase))
                {
                    bestScore = Math.Max(bestScore, 1000 + token.Length);
                    continue;
                }

                if (compactFileName.StartsWith(token, StringComparison.OrdinalIgnoreCase))
                {
                    bestScore = Math.Max(bestScore, 700 + token.Length);
                    continue;
                }

                if (compactFileName.Contains(token))
                {
                    bestScore = Math.Max(bestScore, 400 + token.Length);
                }
            }

            if (bestScore > 0)
            {
                bestScore -= GetApplicationPenaltyScore(compactFileName, compactFullPath);
            }

            return bestScore;
        }

        private static int GetApplicationSearchDepth(string rootPath)
        {
            if (string.IsNullOrWhiteSpace(rootPath))
            {
                return 4;
            }

            string normalized = rootPath.Replace('\\', '/');
            if (normalized.IndexOf("/AppData/Local", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return 6;
            }

            if (normalized.IndexOf("/Program Files", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return 5;
            }

            return 4;
        }

        private static int GetMinimumAcceptedApplicationMatchScore(string requestedAppName)
        {
            string normalizedRequest = CompactApplicationToken(NormalizeApplicationLookupText(requestedAppName));
            if (string.IsNullOrWhiteSpace(normalizedRequest))
            {
                return 520;
            }

            if (normalizedRequest.Length <= 3)
            {
                return 700;
            }

            return 520;
        }

        private static int GetMinimumAcceptedApplicationScoreGap(string requestedAppName, int bestScore, int secondBestScore)
        {
            string normalizedRequest = CompactApplicationToken(NormalizeApplicationLookupText(requestedAppName));
            if (string.IsNullOrWhiteSpace(normalizedRequest))
            {
                return 160;
            }

            if (bestScore >= 1000 && secondBestScore <= 0)
            {
                return 0;
            }

            if (normalizedRequest.Length <= 3)
            {
                return 180;
            }

            return 120;
        }

        private static bool IsApplicationCandidateCompatible(string requestedAppName, string compactFileName, string compactFullPath)
        {
            string normalizedRequest = CompactApplicationToken(NormalizeApplicationLookupText(requestedAppName));
            if (string.IsNullOrWhiteSpace(normalizedRequest))
            {
                return true;
            }

            string candidate = $"{compactFileName} {compactFullPath}";
            bool requestedSystemTool =
                normalizedRequest.Contains("powershell", StringComparison.OrdinalIgnoreCase) ||
                normalizedRequest.Contains("cmd", StringComparison.OrdinalIgnoreCase) ||
                normalizedRequest.Contains("terminal", StringComparison.OrdinalIgnoreCase) ||
                normalizedRequest.Contains("命令提示符", StringComparison.OrdinalIgnoreCase) ||
                normalizedRequest.Contains("控制面板", StringComparison.OrdinalIgnoreCase) ||
                normalizedRequest.Contains("任务管理器", StringComparison.OrdinalIgnoreCase) ||
                normalizedRequest.Contains("设备管理器", StringComparison.OrdinalIgnoreCase) ||
                normalizedRequest.Contains("注册表", StringComparison.OrdinalIgnoreCase);
            bool candidateLooksSystemTool =
                candidate.Contains("powershell", StringComparison.OrdinalIgnoreCase) ||
                candidate.Contains("windowsterminal", StringComparison.OrdinalIgnoreCase) ||
                candidate.Contains("cmd", StringComparison.OrdinalIgnoreCase) ||
                candidate.Contains("controlpanel", StringComparison.OrdinalIgnoreCase) ||
                candidate.Contains("taskmanager", StringComparison.OrdinalIgnoreCase) ||
                candidate.Contains("devmgmt", StringComparison.OrdinalIgnoreCase) ||
                candidate.Contains("regedit", StringComparison.OrdinalIgnoreCase) ||
                candidate.Contains("命令提示符", StringComparison.OrdinalIgnoreCase) ||
                candidate.Contains("控制面板", StringComparison.OrdinalIgnoreCase) ||
                candidate.Contains("任务管理器", StringComparison.OrdinalIgnoreCase) ||
                candidate.Contains("设备管理器", StringComparison.OrdinalIgnoreCase);
            if (candidateLooksSystemTool && !requestedSystemTool)
            {
                return false;
            }

            bool requestedRemoteDesktop =
                normalizedRequest.Contains("远程桌面", StringComparison.OrdinalIgnoreCase) ||
                normalizedRequest.Contains("remotedesktop", StringComparison.OrdinalIgnoreCase) ||
                normalizedRequest.Contains("mstsc", StringComparison.OrdinalIgnoreCase) ||
                normalizedRequest.Contains("远程", StringComparison.OrdinalIgnoreCase);
            bool candidateLooksRemoteDesktop =
                candidate.Contains("remotedesktop", StringComparison.OrdinalIgnoreCase) ||
                candidate.Contains("mstsc", StringComparison.OrdinalIgnoreCase) ||
                candidate.Contains("远程桌面", StringComparison.OrdinalIgnoreCase) ||
                candidate.Contains("uu远程", StringComparison.OrdinalIgnoreCase) ||
                candidate.Contains("远程", StringComparison.OrdinalIgnoreCase);
            if (candidateLooksRemoteDesktop && !requestedRemoteDesktop)
            {
                return false;
            }

            bool requestedQqMusic = normalizedRequest.Contains("qq音乐") || normalizedRequest.Contains("qqmusic");
            if (requestedQqMusic)
            {
                return CandidateContainsKnownAlias(candidate, "QQMusic", "QQ音乐", "腾讯音乐", "QQ Music");
            }

            bool requestedQq = string.Equals(normalizedRequest, "qq", StringComparison.OrdinalIgnoreCase) ||
                               normalizedRequest.Contains("腾讯qq");
            if (requestedQq && candidate.Contains("qqmusic"))
            {
                return false;
            }

            bool requestedCloudMusic = normalizedRequest.Contains("网易云音乐") ||
                                       normalizedRequest.Contains("cloudmusic") ||
                                       normalizedRequest.Contains("neteasecloudmusic");
            if (requestedCloudMusic)
            {
                return CandidateContainsKnownAlias(
                    candidate,
                    "CloudMusic",
                    "NetEase Cloud Music",
                    "NeteaseCloudMusic",
                    "网易云音乐",
                    "网易云",
                    "云音乐");
            }

            bool requestedChrome = IsKnownChromeAlias(normalizedRequest) ||
                                   normalizedRequest.Contains("chrome", StringComparison.OrdinalIgnoreCase);
            if (requestedChrome)
            {
                return CandidateContainsKnownAlias(
                    candidate,
                    "Chrome",
                    "GoogleChrome",
                    "Google Chrome",
                    "谷歌浏览器");
            }

            bool requestedCursor = IsKnownCursorAlias(normalizedRequest);
            if (requestedCursor)
            {
                return CandidateContainsKnownAlias(candidate, "Cursor", "Cursor.exe");
            }

            bool requestedAndroidStudio = IsKnownAndroidStudioAlias(normalizedRequest);
            if (requestedAndroidStudio)
            {
                return CandidateContainsKnownAlias(candidate, "Android Studio", "studio64", "studio.exe", "AndroidStudio");
            }

            return true;
        }

        private static bool CandidateContainsKnownAlias(string candidate, params string[] aliases)
        {
            if (string.IsNullOrWhiteSpace(candidate) || aliases == null || aliases.Length == 0)
            {
                return false;
            }

            for (int index = 0; index < aliases.Length; index++)
            {
                string compactAlias = CompactApplicationToken(aliases[index]);
                if (!string.IsNullOrWhiteSpace(compactAlias) &&
                    candidate.Contains(compactAlias, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool AreEquivalentApplicationCandidates(string firstPath, string secondPath)
        {
            string firstIdentity = GetEquivalentApplicationCandidateIdentity(firstPath);
            string secondIdentity = GetEquivalentApplicationCandidateIdentity(secondPath);
            if (string.IsNullOrWhiteSpace(firstIdentity) || string.IsNullOrWhiteSpace(secondIdentity))
            {
                return false;
            }

            return string.Equals(firstIdentity, secondIdentity, StringComparison.OrdinalIgnoreCase);
        }

        private static string GetEquivalentApplicationCandidateIdentity(string applicationPath)
        {
            if (string.IsNullOrWhiteSpace(applicationPath))
            {
                return string.Empty;
            }

            string fileName = Path.GetFileNameWithoutExtension(applicationPath);
            if (string.IsNullOrWhiteSpace(fileName))
            {
                return string.Empty;
            }

            string normalizedName = NormalizeApplicationLookupText(fileName);
            string compactIdentity = CompactApplicationToken(normalizedName);
            return string.IsNullOrWhiteSpace(compactIdentity)
                ? CompactApplicationToken(fileName)
                : compactIdentity;
        }

        private static bool LooksLikeExplicitShellTarget(string target)
        {
            if (string.IsNullOrWhiteSpace(target))
            {
                return false;
            }

            string normalized = target.Trim();
            return Path.IsPathRooted(normalized) ||
                   normalized.IndexOf('\\') >= 0 ||
                   normalized.IndexOf('/') >= 0 ||
                   normalized.IndexOf("://", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   normalized.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) ||
                   normalized.StartsWith("ms-", StringComparison.OrdinalIgnoreCase) ||
                   normalized.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                   normalized.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ||
                   normalized.EndsWith(".appref-ms", StringComparison.OrdinalIgnoreCase) ||
                   normalized.EndsWith(".url", StringComparison.OrdinalIgnoreCase);
        }

        private static int GetApplicationContainerScore(string extension, string compactFullPath)
        {
            int score = 0;
            if (string.Equals(extension, ".lnk", StringComparison.OrdinalIgnoreCase))
            {
                score += 120;
            }
            else if (string.Equals(extension, ".appref-ms", StringComparison.OrdinalIgnoreCase))
            {
                score += 100;
            }
            else if (string.Equals(extension, ".exe", StringComparison.OrdinalIgnoreCase))
            {
                score += 60;
            }
            else if (string.Equals(extension, ".url", StringComparison.OrdinalIgnoreCase))
            {
                score += 40;
            }

            if (!string.IsNullOrWhiteSpace(compactFullPath))
            {
                if (compactFullPath.Contains("startmenu") || compactFullPath.Contains("programs"))
                {
                    score += 60;
                }

                if (compactFullPath.Contains("desktop"))
                {
                    score += 20;
                }
            }

            return score;
        }

        private static int GetApplicationPenaltyScore(string compactFileName, string compactFullPath)
        {
            string candidate = $"{compactFileName} {compactFullPath}";
            string[] severePenaltyKeywords =
            {
                "uninstall",
                "unins",
                "setup",
                "installer",
                "install",
                "repair",
                "remove",
            };
            string[] mediumPenaltyKeywords =
            {
                "update",
                "updater",
                "upgrade",
                "helper",
                "service",
                "broker",
                "crash",
                "report",
                "reporter",
                "feedback",
                "assistant",
                "elevation",
                "runtime",
            };

            int penalty = 0;
            for (int index = 0; index < severePenaltyKeywords.Length; index++)
            {
                if (candidate.Contains(severePenaltyKeywords[index], StringComparison.OrdinalIgnoreCase))
                {
                    penalty += 600;
                }
            }

            for (int index = 0; index < mediumPenaltyKeywords.Length; index++)
            {
                if (candidate.Contains(mediumPenaltyKeywords[index], StringComparison.OrdinalIgnoreCase))
                {
                    penalty += 180;
                }
            }

            return penalty;
        }

        private static (bool success, string output) OpenUrlLocally(string url)
        {
            try
            {
                string normalizedUrl = string.IsNullOrWhiteSpace(url) ? string.Empty : url.Trim();
                if (!normalizedUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                    !normalizedUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    normalizedUrl = "https://" + normalizedUrl;
                }

                Process.Start(new ProcessStartInfo
                {
                    FileName = normalizedUrl,
                    UseShellExecute = true
                });
                return (true, $"已打开链接: {normalizedUrl}");
            }
            catch (Exception exception)
            {
                return (false, $"无法打开链接: {exception.Message}");
            }
        }

        private static (bool success, string output) OpenFolderLocally(string path)
        {
            try
            {
                string normalizedPath = Path.GetFullPath(Environment.ExpandEnvironmentVariables(path.Trim()));
                if (!Directory.Exists(normalizedPath))
                {
                    return (false, $"文件夹不存在: {normalizedPath}");
                }

                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"\"{normalizedPath}\"",
                    UseShellExecute = true
                });
                return (true, $"已打开文件夹: {normalizedPath}");
            }
            catch (Exception exception)
            {
                return (false, $"无法打开文件夹: {exception.Message}");
            }
        }

        private static async Task<(bool success, string output)> WriteFileLocallyAsync(CommandInfo command)
        {
            if (command == null)
            {
                return (false, "写文件命令不能为空");
            }

            string requestedPath = string.IsNullOrWhiteSpace(command.path) ? command.value : command.path;
            if (!TryResolveSafeWriteTargetPath(requestedPath, out string normalizedPath, out string error))
            {
                LogLocalWriteFileOutcome(
                    requestedPath,
                    command?.editor,
                    command != null && command.open_in_editor,
                    openSucceeded: false,
                    failureReason: error);
                return (false, error);
            }

            if (File.Exists(normalizedPath) && !command.overwrite)
            {
                LogLocalWriteFileOutcome(
                    normalizedPath,
                    command.editor,
                    command.open_in_editor,
                    openSucceeded: false,
                    failureReason: $"overwrite=false for existing file: {normalizedPath}");
                return (false, $"文件已存在，且 overwrite=false：{normalizedPath}");
            }

            string directoryPath = Path.GetDirectoryName(normalizedPath);
            if (!string.IsNullOrWhiteSpace(directoryPath))
            {
                Directory.CreateDirectory(directoryPath);
            }

            string content = command.content ?? string.Empty;
            await Task.Run(() => File.WriteAllText(normalizedPath, content, new UTF8Encoding(false)));

            string savedOutput = $"已写入文件: {normalizedPath}";
            if (!command.open_in_editor)
            {
                LogLocalWriteFileOutcome(
                    normalizedPath,
                    command.editor,
                    openRequested: false,
                    openSucceeded: false);
                return (true, savedOutput);
            }

            (bool openSucceeded, string openOutput) = OpenWrittenFileInEditor(normalizedPath, command.editor, command.open_in_editor);
            LogLocalWriteFileOutcome(
                normalizedPath,
                command.editor,
                command.open_in_editor,
                openSucceeded,
                openSucceeded ? string.Empty : openOutput);
            if (openSucceeded)
            {
                return (true, $"{savedOutput}；{openOutput}");
            }

            return (true, $"{savedOutput}；{openOutput}");
        }

        private static void LogLocalWriteFileOutcome(
            string path,
            string editorHint,
            bool openRequested,
            bool openSucceeded,
            string failureReason = "")
        {
            string normalizedPath = string.IsNullOrWhiteSpace(path) ? string.Empty : path.Trim();
            string normalizedEditor = NormalizeEditorHint(editorHint);
            RuntimeDiagnosticLog.AddNote(
                $"[WriteFile] path={normalizedPath}, editor={normalizedEditor}, openRequested={openRequested}, " +
                $"openSucceeded={openSucceeded}, failure={(string.IsNullOrWhiteSpace(failureReason) ? "-" : failureReason)}");
        }

        private static string GetWorkspaceRootPath()
        {
            string root = Directory.GetParent(Application.dataPath)?.FullName;
            return string.IsNullOrWhiteSpace(root) ? Environment.CurrentDirectory : root;
        }

        private static string ExpandHomeDirectory(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !path.StartsWith("~", StringComparison.Ordinal))
            {
                return path;
            }

            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrWhiteSpace(home))
            {
                return path;
            }

            if (path == "~")
            {
                return home;
            }

            if (path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal))
            {
                return Path.Combine(home, path.Substring(2));
            }

            return path;
        }

        private static string EnsureTrailingDirectorySeparator(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return string.Empty;
            }

            char separator = Path.DirectorySeparatorChar;
            string normalized = Path.GetFullPath(path);
            return normalized.EndsWith(separator.ToString(), StringComparison.Ordinal)
                ? normalized
                : normalized + separator;
        }

        private static bool IsPathWithinRoot(string candidatePath, string rootPath)
        {
            if (string.IsNullOrWhiteSpace(candidatePath) || string.IsNullOrWhiteSpace(rootPath))
            {
                return false;
            }

            try
            {
                string normalizedCandidate = Path.GetFullPath(candidatePath);
                string normalizedRoot = EnsureTrailingDirectorySeparator(rootPath);
                return normalizedCandidate.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(
                           normalizedCandidate.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                           normalizedRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                           StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static bool PathContainsSegment(string fullPath, string segment)
        {
            if (string.IsNullOrWhiteSpace(fullPath) || string.IsNullOrWhiteSpace(segment))
            {
                return false;
            }

            string[] parts = fullPath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            for (int index = 0; index < parts.Length; index++)
            {
                if (string.Equals(parts[index], segment, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool TryResolveSafeWriteTargetPath(string rawPath, out string normalizedPath, out string error)
        {
            normalizedPath = string.Empty;
            error = string.Empty;

            string trimmed = string.IsNullOrWhiteSpace(rawPath)
                ? string.Empty
                : rawPath.Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(trimmed))
            {
                error = "写入路径不能为空";
                return false;
            }

            try
            {
                string expanded = ExpandHomeDirectory(Environment.ExpandEnvironmentVariables(trimmed));
                string fullPath = Path.IsPathRooted(expanded)
                    ? Path.GetFullPath(expanded)
                    : Path.GetFullPath(Path.Combine(GetWorkspaceRootPath(), expanded));
                if (string.IsNullOrWhiteSpace(Path.GetFileName(fullPath)))
                {
                    error = $"写入目标必须包含文件名：{fullPath}";
                    return false;
                }

                if (PathContainsSegment(fullPath, ".git"))
                {
                    error = $"为避免修改 Git 元数据，已拦截该路径：{fullPath}";
                    return false;
                }

                string[] protectedRoots =
                {
                    Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
                };

                for (int index = 0; index < protectedRoots.Length; index++)
                {
                    if (IsPathWithinRoot(fullPath, protectedRoots[index]))
                    {
                        error = $"为避免写入系统目录，已拦截：{fullPath}";
                        return false;
                    }
                }

                normalizedPath = fullPath;
                return true;
            }
            catch (Exception exception)
            {
                error = $"无法解析写入路径：{exception.Message}";
                return false;
            }
        }

        private static string ResolveConfiguredCodeEditorHint()
        {
            return instance != null
                ? instance.PreferredCodeEditor
                : PreferredCodeEditors.Auto;
        }

        private static string NormalizeEditorHint(string editorHint)
        {
            return PreferredCodeEditors.Normalize(editorHint);
        }

        private static string[] BuildEditorPreferenceOrder(string editorHint, string normalizedPath)
        {
            string normalizedEditorHint = NormalizeEditorHint(editorHint);
            if (PreferredCodeEditors.IsAuto(normalizedEditorHint))
            {
                normalizedEditorHint = ResolveConfiguredCodeEditorHint();
            }

            if (!PreferredCodeEditors.IsAuto(normalizedEditorHint))
            {
                string resolvedTarget = TryResolveCodeEditorTarget(normalizedEditorHint);
                if (!string.IsNullOrWhiteSpace(resolvedTarget))
                {
                    return new[] { resolvedTarget };
                }

                return new[] { normalizedEditorHint };
            }

            string loweredPath = string.IsNullOrWhiteSpace(normalizedPath)
                ? string.Empty
                : normalizedPath.ToLowerInvariant();
            bool looksLikeAndroidFile =
                loweredPath.EndsWith(".kt", StringComparison.OrdinalIgnoreCase) ||
                loweredPath.EndsWith(".kts", StringComparison.OrdinalIgnoreCase) ||
                loweredPath.EndsWith(".java", StringComparison.OrdinalIgnoreCase) ||
                loweredPath.EndsWith(".gradle", StringComparison.OrdinalIgnoreCase) ||
                loweredPath.Contains("\\app\\src\\", StringComparison.OrdinalIgnoreCase) ||
                loweredPath.Contains("/app/src/", StringComparison.OrdinalIgnoreCase);

            if (instance != null)
            {
                CodeEditorOptionData[] detectedEditors = instance.GetDetectedCodeEditorsSnapshot();
                if (detectedEditors.Length > 0)
                {
                    return detectedEditors
                        .Where(option => option != null && !string.IsNullOrWhiteSpace(option.target_path))
                        .OrderBy(option => GetDetectedCodeEditorFilePreferenceOrder(option.display_name, looksLikeAndroidFile))
                        .ThenBy(option => option.display_name, StringComparer.OrdinalIgnoreCase)
                        .Select(option => option.target_path)
                        .ToArray();
                }
            }

            return looksLikeAndroidFile
                ? new[] { PreferredCodeEditors.AndroidStudio, PreferredCodeEditors.IntelliJIdea, PreferredCodeEditors.Rider, PreferredCodeEditors.Cursor, PreferredCodeEditors.VSCode }
                : new[] { PreferredCodeEditors.Cursor, PreferredCodeEditors.Windsurf, PreferredCodeEditors.VSCode, PreferredCodeEditors.VisualStudio, PreferredCodeEditors.Rider, PreferredCodeEditors.AndroidStudio };
        }

        private static int GetDetectedCodeEditorFilePreferenceOrder(string editorValue, bool looksLikeAndroidFile)
        {
            string identity = PreferredCodeEditors.GetCompactIdentity(editorValue);
            if (looksLikeAndroidFile)
            {
                if (identity.Contains("androidstudio", StringComparison.OrdinalIgnoreCase))
                {
                    return 0;
                }

                if (identity.Contains("intellijidea", StringComparison.OrdinalIgnoreCase))
                {
                    return 1;
                }

                if (identity.Contains("rider", StringComparison.OrdinalIgnoreCase))
                {
                    return 2;
                }
            }

            if (identity.Contains("cursor", StringComparison.OrdinalIgnoreCase))
            {
                return 3;
            }

            if (identity.Contains("windsurf", StringComparison.OrdinalIgnoreCase))
            {
                return 4;
            }

            if (identity.Contains("vscode", StringComparison.OrdinalIgnoreCase))
            {
                return 5;
            }

            if (identity.Contains("visualstudio", StringComparison.OrdinalIgnoreCase))
            {
                return 6;
            }

            if (identity.Contains("androidstudio", StringComparison.OrdinalIgnoreCase))
            {
                return 7;
            }

            if (identity.Contains("intellijidea", StringComparison.OrdinalIgnoreCase) ||
                identity.Contains("rider", StringComparison.OrdinalIgnoreCase))
            {
                return 8;
            }

            return 20;
        }

        private static (bool success, string output) OpenWrittenFileInEditor(string normalizedPath, string editorHint, bool openInEditor)
        {
            if (!openInEditor)
            {
                return (false, "未请求打开编辑器");
            }

            string requestedEditor = NormalizeEditorHint(editorHint);
            string configuredEditor = ResolveConfiguredCodeEditorHint();
            bool hasPinnedEditorSelection =
                !string.Equals(requestedEditor, PreferredCodeEditors.Auto, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(configuredEditor, PreferredCodeEditors.Auto, StringComparison.OrdinalIgnoreCase);
            string pinnedEditorDisplayName = PreferredCodeEditors.ToDisplayName(
                !string.Equals(requestedEditor, PreferredCodeEditors.Auto, StringComparison.OrdinalIgnoreCase)
                    ? requestedEditor
                    : configuredEditor);

            string[] preferredEditors = BuildEditorPreferenceOrder(editorHint, normalizedPath);
            string arguments = $"\"{normalizedPath}\"";
            string workingDirectory = Path.GetDirectoryName(normalizedPath);
            for (int index = 0; index < preferredEditors.Length; index++)
            {
                string editorName = preferredEditors[index];
                string resolvedTarget = TryResolveCodeEditorTarget(editorName);
                if (!string.IsNullOrWhiteSpace(resolvedTarget) &&
                    TryStartApplicationWithArguments(resolvedTarget, arguments, workingDirectory, out string _))
                {
                    return (true, $"已在 {PreferredCodeEditors.ToDisplayName(editorName)} 中打开: {normalizedPath}");
                }
            }

            if (hasPinnedEditorSelection)
            {
                return (false, $"文件已保存，但未能自动在 {pinnedEditorDisplayName} 中打开：{normalizedPath}");
            }

            if (TryStartApplicationWithArguments(normalizedPath, string.Empty, workingDirectory, out string _))
            {
                return (true, $"已使用默认程序打开文件: {normalizedPath}");
            }

            return (false, $"文件已保存，但未能自动在编辑器中打开：{normalizedPath}");
        }

        private static async Task<(bool success, string output)> SearchFilesLocallyAsync(string query)
        {
            try
            {
                string normalizedQuery = string.IsNullOrWhiteSpace(query) ? string.Empty : query.Trim().Replace("\"", string.Empty);
                if (string.IsNullOrWhiteSpace(normalizedQuery))
                {
                    return (false, "搜索关键词不能为空");
                }

                string searchRoot = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                var processInfo = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = $"/c dir /s /b \"{searchRoot}\\*{normalizedQuery}*\" 2>nul",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                using (var process = Process.Start(processInfo))
                {
                    if (process == null)
                    {
                        return (false, "未能启动本地搜索进程");
                    }

                    string output = await process.StandardOutput.ReadToEndAsync();
                    string error = await process.StandardError.ReadToEndAsync();
                    await process.WaitForExitAsync();

                    if (!string.IsNullOrWhiteSpace(error))
                    {
                        return (false, error.Trim());
                    }

                    string[] results = output
                        .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                        .Take(8)
                        .ToArray();
                    if (results.Length == 0)
                    {
                        return (true, $"没有找到包含“{normalizedQuery}”的文件");
                    }

                    return (true, $"找到 {results.Length} 个结果: {string.Join(" | ", results)}");
                }
            }
            catch (Exception exception)
            {
                return (false, $"搜索失败: {exception.Message}");
            }
        }

        private async Task ReportBackendHealthWarningsAsync()
        {
            if (lastHealthResponse == null)
            {
                await CheckHealthAsync();
            }

            string configurationIssue = GetBackendConfigurationIssue(lastHealthResponse);
            if (string.IsNullOrWhiteSpace(configurationIssue) || string.Equals(configurationIssue, lastReportedBackendIssue, StringComparison.Ordinal))
            {
                return;
            }

            lastReportedBackendIssue = configurationIssue;
            Debug.LogWarning($"[Backend] {configurationIssue}");
            RaiseError(configurationIssue);
        }

        private string GetBackendConfigurationIssue(HealthResponse health)
        {
            if (health == null)
            {
                return null;
            }

            if (useExperimentalAgentChat && !health.agent_available && !string.IsNullOrWhiteSpace(health.agent_reason))
            {
                return health.agent_reason;
            }

            if (!string.IsNullOrWhiteSpace(health.configuration_error))
            {
                return health.configuration_error;
            }

            if (!health.chat_configured)
            {
                return "聊天模型未配置。请在 Python/backend_config.json 中填写 chat_profiles[].api_key，或继续使用旧字段 chat_api_key / DESKTOP_AI_CHAT_API_KEY。";
            }

            return null;
        }

        private void RaiseError(string message, string code = null)
        {
            lastErrorCode = string.IsNullOrWhiteSpace(code) ? null : code.Trim();
            raisedErrorSequence++;
            OnError?.Invoke(message);
        }

        private bool IsRetryableSpeechErrorCode(string code)
        {
            return string.Equals(code, "stt_no_speech", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(code, "stt_retryable_audio", StringComparison.OrdinalIgnoreCase);
        }

        private string InferSpeechErrorCodeFromMessage(string message, string existingCode = null)
        {
            if (!string.IsNullOrWhiteSpace(existingCode))
            {
                return existingCode;
            }

            if (string.IsNullOrWhiteSpace(message))
            {
                return null;
            }

            if (message.IndexOf("No speech recognized", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "stt_no_speech";
            }

            if (message.IndexOf("Audio signal is silent", StringComparison.OrdinalIgnoreCase) >= 0 ||
                message.IndexOf("Audio data is empty", StringComparison.OrdinalIgnoreCase) >= 0 ||
                message.IndexOf("未识别清楚", StringComparison.OrdinalIgnoreCase) >= 0 ||
                message.IndexOf("音量过低", StringComparison.OrdinalIgnoreCase) >= 0 ||
                message.IndexOf("噪声过大", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "stt_retryable_audio";
            }

            if (message.IndexOf("对话请求超时", StringComparison.OrdinalIgnoreCase) >= 0 ||
                message.IndexOf("Chat request timed out", StringComparison.OrdinalIgnoreCase) >= 0 ||
                message.IndexOf("Chat timed out", StringComparison.OrdinalIgnoreCase) >= 0 ||
                message.IndexOf("chat timeout", StringComparison.OrdinalIgnoreCase) >= 0 ||
                (message.IndexOf("Chat error", StringComparison.OrdinalIgnoreCase) >= 0 &&
                 message.IndexOf("timed out", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                return "chat_timeout";
            }

            if (message.IndexOf("后端处理超时", StringComparison.OrdinalIgnoreCase) >= 0 ||
                message.IndexOf("backend timeout", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "backend_timeout";
            }

            return null;
        }

        private bool IsRecoverableRequestErrorCode(string code)
        {
            return IsRetryableSpeechErrorCode(code) ||
                   string.Equals(code, "stt_timeout", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(code, "chat_timeout", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(code, "backend_timeout", StringComparison.OrdinalIgnoreCase);
        }

        private void ReportRequestError(UnityWebRequest request, string operationName, RequestErrorInfo errorInfo = null)
        {
            errorInfo ??= GetRequestErrorInfo(request, operationName);
            string errorMessage = errorInfo.Message;
            if (IsRecoverableRequestErrorCode(errorInfo.Code))
            {
                Debug.Log($"[Backend] {errorMessage}");
                RaiseError(
                    !string.IsNullOrWhiteSpace(errorInfo.BackendError) ? errorInfo.BackendError : errorMessage,
                    errorInfo.Code);
                return;
            }

            Debug.LogError($"[Backend] {errorMessage}");
            RaiseError(errorMessage, errorInfo.Code);
        }

        private string BuildRequestErrorMessage(UnityWebRequest request, string operationName)
        {
            return GetRequestErrorInfo(request, operationName).Message;
        }

        private RequestErrorInfo GetRequestErrorInfo(UnityWebRequest request, string operationName)
        {
            string responseBody = request?.downloadHandler?.text;
            ErrorResponse errorResponse = TryParseJson<ErrorResponse>(responseBody);
            string backendError = errorResponse != null ? errorResponse.error : null;
            string errorCode = errorResponse != null ? errorResponse.code : null;
            errorCode = InferSpeechErrorCodeFromMessage(backendError, errorCode);
            string statusLabel = request != null && request.responseCode > 0
                ? $"HTTP {request.responseCode}"
                : request != null
                    ? request.error
                    : "Request failed";

            if (!string.IsNullOrWhiteSpace(backendError))
            {
                return new RequestErrorInfo($"{operationName} failed ({statusLabel}): {backendError}", backendError, errorCode);
            }

            if (!string.IsNullOrWhiteSpace(request?.error) &&
                request.error.IndexOf("timeout", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                string timeoutCode = string.IsNullOrWhiteSpace(errorCode) ? "backend_timeout" : errorCode;
                if (operationName.IndexOf("Speech recognition", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return new RequestErrorInfo(
                        "Speech recognition failed: 语音识别超时。录音已成功上传，但本地 Whisper/云端 STT 未在时限内返回。",
                        null,
                        string.IsNullOrWhiteSpace(errorCode) ? "stt_timeout" : errorCode);
                }

                if (operationName.IndexOf("Chat", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return new RequestErrorInfo(
                        "Chat failed: 对话请求超时。语音识别可能已经完成，但聊天模型未在时限内返回。",
                        null,
                        string.IsNullOrWhiteSpace(errorCode) ? "chat_timeout" : errorCode);
                }

                if (operationName.IndexOf("Panel", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    operationName.IndexOf("Control intent", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return new RequestErrorInfo(
                        $"{operationName} failed: 控制面板请求超时。后端没有在时限内返回最新状态，请稍后重试。",
                        null,
                        timeoutCode);
                }

                return new RequestErrorInfo(
                    $"{operationName} failed: 后端处理超时。录音已上传，但 STT/聊天阶段未在时限内完成。",
                    null,
                    timeoutCode);
            }

            if (!string.IsNullOrWhiteSpace(request?.error))
            {
                return new RequestErrorInfo($"{operationName} failed: {request.error}", null, errorCode);
            }

            return new RequestErrorInfo($"{operationName} failed", null, errorCode);
        }

        private T TryParseJson<T>(string json) where T : class
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }

            try
            {
                return JsonUtility.FromJson<T>(json);
            }
            catch
            {
                return null;
            }
        }

        private HttpWebRequest CreateJsonRequest(string route, int timeoutSeconds)
        {
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create($"{serverUrl}{route}");
            request.Method = "POST";
            request.ContentType = "application/json";
            request.Accept = "application/json, application/x-ndjson";
            request.Timeout = Mathf.Max(5, timeoutSeconds) * 1000;
            request.ReadWriteTimeout = Mathf.Max(5, timeoutSeconds) * 1000;
            request.Proxy = null;
            ApplyBackendAuthorizationHeaders(request);
            return request;
        }

        private async Task WriteJsonRequestBodyAsync(HttpWebRequest request, string json)
        {
            byte[] body = Encoding.UTF8.GetBytes(string.IsNullOrWhiteSpace(json) ? "{}" : json);
            using Stream requestStream = await request.GetRequestStreamAsync();
            await requestStream.WriteAsync(body, 0, body.Length);
        }

        private async Task<string> TryReadWebExceptionAsync(WebException exception)
        {
            if (exception?.Response == null)
            {
                return null;
            }

            try
            {
                using Stream responseStream = exception.Response.GetResponseStream();
                if (responseStream == null)
                {
                    return null;
                }

                using StreamReader reader = new StreamReader(responseStream, Encoding.UTF8);
                return (await reader.ReadToEndAsync())?.Trim();
            }
            catch
            {
                return null;
            }
        }

        private void ApplyBackendAuthorizationHeaders(UnityWebRequest request)
        {
            if (request == null || string.IsNullOrWhiteSpace(backendClientToken))
            {
                return;
            }

            request.SetRequestHeader("X-Executor-Client-Token", backendClientToken);
        }

        private void ApplyBackendAuthorizationHeaders(HttpWebRequest request)
        {
            if (request == null || string.IsNullOrWhiteSpace(backendClientToken))
            {
                return;
            }

            request.Headers["X-Executor-Client-Token"] = backendClientToken;
        }

        public void AcknowledgeAssistantReplyStream(string streamId)
        {
            if (string.IsNullOrWhiteSpace(streamId))
            {
                return;
            }

            PruneExpiredBufferedAssistantStreams();
            if (!bufferedAssistantStreams.TryGetValue(streamId, out BufferedAssistantStream stream))
            {
                return;
            }

            List<AssistantReply> pendingReplies;
            bool removeAfterFlush;
            lock (stream.SyncRoot)
            {
                stream.Acknowledged = true;
                stream.LastTouchedUtc = DateTime.UtcNow;
                pendingReplies = new List<AssistantReply>(stream.PendingReplies);
                stream.PendingReplies.Clear();
                removeAfterFlush = stream.Completed;
            }

            foreach (AssistantReply reply in pendingReplies)
            {
                OnAssistantReply?.Invoke(reply);
            }

            if (removeAfterFlush)
            {
                bufferedAssistantStreams.Remove(streamId);
            }
        }

        private void RegisterBufferedAssistantStream(string streamId)
        {
            if (string.IsNullOrWhiteSpace(streamId))
            {
                return;
            }

            PruneExpiredBufferedAssistantStreams();
            bufferedAssistantStreams[streamId] = new BufferedAssistantStream
            {
                LastTouchedUtc = DateTime.UtcNow,
            };
        }

        private void BufferOrDispatchAssistantReply(AssistantReply reply)
        {
            if (reply == null || string.IsNullOrWhiteSpace(reply.StreamId))
            {
                OnAssistantReply?.Invoke(reply);
                return;
            }

            if (!bufferedAssistantStreams.TryGetValue(reply.StreamId, out BufferedAssistantStream stream))
            {
                OnAssistantReply?.Invoke(reply);
                return;
            }

            bool shouldDispatchImmediately;
            lock (stream.SyncRoot)
            {
                stream.LastTouchedUtc = DateTime.UtcNow;
                shouldDispatchImmediately = stream.Acknowledged;
                if (!shouldDispatchImmediately)
                {
                    stream.PendingReplies.Add(reply);
                }
            }

            if (shouldDispatchImmediately)
            {
                OnAssistantReply?.Invoke(reply);
            }
        }

        private void CompleteBufferedAssistantStream(string streamId, bool acknowledgedOnly)
        {
            if (string.IsNullOrWhiteSpace(streamId) || !bufferedAssistantStreams.TryGetValue(streamId, out BufferedAssistantStream stream))
            {
                return;
            }

            bool removeImmediately;
            lock (stream.SyncRoot)
            {
                stream.Completed = true;
                stream.LastTouchedUtc = DateTime.UtcNow;
                removeImmediately = stream.Acknowledged || !acknowledgedOnly;
            }

            if (removeImmediately)
            {
                bufferedAssistantStreams.Remove(streamId);
            }
        }

        private void PruneExpiredBufferedAssistantStreams()
        {
            if (bufferedAssistantStreams.Count == 0)
            {
                return;
            }

            DateTime cutoffUtc = DateTime.UtcNow.AddMinutes(-2);
            List<string> expiredIds = null;
            foreach (KeyValuePair<string, BufferedAssistantStream> entry in bufferedAssistantStreams)
            {
                if (entry.Value == null)
                {
                    expiredIds ??= new List<string>();
                    expiredIds.Add(entry.Key);
                    continue;
                }

                if (entry.Value.LastTouchedUtc <= cutoffUtc && entry.Value.Completed)
                {
                    expiredIds ??= new List<string>();
                    expiredIds.Add(entry.Key);
                }
            }

            if (expiredIds == null)
            {
                return;
            }

            foreach (string expiredId in expiredIds)
            {
                bufferedAssistantStreams.Remove(expiredId);
            }
        }

        private ConversationHistoryResult CreateHistoryErrorResult(string error)
        {
            return new ConversationHistoryResult
            {
                success = false,
                error = string.IsNullOrWhiteSpace(error) ? "History request failed" : error,
                sessions = Array.Empty<ConversationSessionSummary>(),
                messages = Array.Empty<ConversationHistoryMessage>(),
            };
        }

        private PanelBootstrapResult CreatePanelBootstrapErrorResult(string error)
        {
            return new PanelBootstrapResult
            {
                success = false,
                error = string.IsNullOrWhiteSpace(error) ? "Panel request failed" : error,
                sessions = Array.Empty<ConversationSessionSummary>(),
                recent_sessions = Array.Empty<ConversationSessionSummary>(),
                current_messages = Array.Empty<ConversationHistoryMessage>(),
                models = Array.Empty<ChatModelOptionData>(),
                avatar_presets = Array.Empty<AvatarPresetOptionData>(),
            };
        }

        private AvatarPresetCatalogResult CreateAvatarPresetCatalogErrorResult(string error)
        {
            return new AvatarPresetCatalogResult
            {
                success = false,
                error = string.IsNullOrWhiteSpace(error) ? "Avatar preset request failed" : error,
                presets = Array.Empty<AvatarPresetOptionData>(),
            };
        }

        private AvatarPresetApplyResult CreateAvatarPresetApplyErrorResult(string error)
        {
            return new AvatarPresetApplyResult
            {
                success = false,
                error = string.IsNullOrWhiteSpace(error) ? "Apply avatar preset failed" : error,
                state = CreatePanelBootstrapErrorResult(error),
            };
        }

        private void ApplyInitResponse(InitResponse response)
        {
            if (response == null)
            {
                return;
            }

            if (response.panel_state != null)
            {
                ApplyPanelBootstrap(response.panel_state);
            }
        }

        private async Task WarmAfterInitializationAsync()
        {
            try
            {
                if (chatModelCatalog == null || chatModelCatalog.models == null || chatModelCatalog.models.Length == 0)
                {
                    await RefreshChatModelsAsync(true);
                }

                EnsureDetectedCodeEditors();
                await GetPanelBootstrapAsync(false);
                await ReportBackendHealthWarningsAsync();
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[Backend] Background warm-up failed. {exception.Message}");
            }
        }

        private void ApplyPanelBootstrap(PanelBootstrapResult bootstrap)
        {
            if (bootstrap == null)
            {
                return;
            }

            cachedPanelBootstrap = bootstrap;
            currentSessionMode = SessionModes.Normalize(
                !string.IsNullOrWhiteSpace(bootstrap.current_mode)
                    ? bootstrap.current_mode
                    : bootstrap.current_session != null
                        ? bootstrap.current_session.mode
                        : currentSessionMode);
            ClearPendingSessionMode();

            string resolvedThreadId = !string.IsNullOrWhiteSpace(bootstrap.active_thread_id)
                ? bootstrap.active_thread_id
                : bootstrap.current_session != null
                    ? bootstrap.current_session.thread_id
                    : conversationThreadId;
            if (!string.IsNullOrWhiteSpace(resolvedThreadId))
            {
                conversationThreadId = resolvedThreadId.Trim();
            }

            string resolvedAvatarPresetId = !string.IsNullOrWhiteSpace(bootstrap.current_avatar_preset_id)
                ? bootstrap.current_avatar_preset_id
                : bootstrap.current_session != null
                    ? bootstrap.current_session.avatar_preset_id
                    : currentAvatarPresetId;
            currentAvatarPresetId = string.IsNullOrWhiteSpace(resolvedAvatarPresetId)
                ? string.Empty
                : resolvedAvatarPresetId.Trim();

            if (bootstrap.models != null && bootstrap.models.Length > 0)
            {
                chatModelCatalog = new ChatModelCatalogResponse
                {
                    success = true,
                    default_model_id = bootstrap.default_model_id,
                    default_model_name = bootstrap.default_model_name,
                    default_agent_model_id = bootstrap.default_agent_model_id,
                    default_agent_model_name = bootstrap.default_agent_model_name,
                    models = bootstrap.models,
                };
            }

            if (string.IsNullOrWhiteSpace(selectedChatModelId) && !string.IsNullOrWhiteSpace(bootstrap.default_model_id))
            {
                selectedChatModelId = bootstrap.default_model_id.Trim();
            }

            if (string.IsNullOrWhiteSpace(selectedAgentModelId) && !string.IsNullOrWhiteSpace(bootstrap.default_agent_model_id))
            {
                selectedAgentModelId = bootstrap.default_agent_model_id.Trim();
            }

            NormalizeSelectedModelsAgainstCatalog();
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
            if (!string.IsNullOrWhiteSpace(serverUrl))
            {
                score += 1;
            }

            if (gameObject.name.IndexOf("Backend", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                score += 3;
            }

            if (transform.parent == null)
            {
                score += 2;
            }

            return score;
        }

        private void LoadSettings()
        {
            settings = AppSettingsLoader.Load();
            if (settings?.backend != null && !string.IsNullOrWhiteSpace(settings.backend.url))
            {
                serverUrl = settings.backend.url.TrimEnd('/');
            }
            else
            {
                serverUrl = Config.BACKEND_URL;
            }

            backendClientToken = settings?.backend != null && !string.IsNullOrWhiteSpace(settings.backend.clientToken)
                ? settings.backend.clientToken.Trim()
                : string.Empty;

            selectedChatModelId = settings?.chat != null && !string.IsNullOrWhiteSpace(settings.chat.defaultModelId)
                ? settings.chat.defaultModelId.Trim()
                : string.Empty;
            selectedAgentModelId = settings?.chat != null && !string.IsNullOrWhiteSpace(settings.chat.defaultAgentModelId)
                ? settings.chat.defaultAgentModelId.Trim()
                : string.Empty;
            useExperimentalAgentChat = settings?.chat != null && settings.chat.useExperimentalAgentChat;
            useStreamingTts = settings?.chat == null || settings.chat.useStreamingTts;
            preferredMicrophoneDevice = settings != null && !string.IsNullOrWhiteSpace(settings.preferredMicrophoneDevice)
                ? settings.preferredMicrophoneDevice.Trim()
                : preferredMicrophoneDevice;
            preferredCodeEditor = settings != null
                ? ResolvePreferredCodeEditorSelection(settings.preferredCodeEditor)
                : PreferredCodeEditors.Auto;
            directFileGenerationEnabled = settings?.fileGenerationPermissions == null || settings.fileGenerationPermissions.enabled;
            allowOverwriteExistingFilesDirectly =
                settings?.fileGenerationPermissions != null && settings.fileGenerationPermissions.allowOverwriteExistingFiles;
            allowMultiFileGenerationDirectly =
                settings?.fileGenerationPermissions != null && settings.fileGenerationPermissions.allowMultiFileGeneration;
            currentSessionMode = useExperimentalAgentChat ? SessionModes.Coding : SessionModes.Chat;
        }

        public bool SetPreferredMicrophoneDevice(string deviceName, bool persist = false)
        {
            string normalizedDeviceName = string.IsNullOrWhiteSpace(deviceName) ? string.Empty : deviceName.Trim();
            if (!string.IsNullOrWhiteSpace(normalizedDeviceName))
            {
                normalizedDeviceName = FindAvailableMicrophoneDevice(normalizedDeviceName);
                if (string.IsNullOrWhiteSpace(normalizedDeviceName))
                {
                    Debug.LogWarning($"[Backend] Preferred microphone '{deviceName}' is not currently available.");
                    return false;
                }
            }

            preferredMicrophoneDevice = normalizedDeviceName;
            if (persist)
            {
                settings ??= AppSettingsLoader.Load();
                settings.preferredMicrophoneDevice = preferredMicrophoneDevice;
                AppSettingsLoader.Save(settings);
            }

            string resolvedDeviceName = ResolveMicrophoneDevice();
            string appliedMessage = string.IsNullOrWhiteSpace(resolvedDeviceName)
                ? "[Backend] Preferred microphone updated, but no microphone is currently available."
                : $"[Backend] Preferred microphone set to {FormatDeviceName(resolvedDeviceName)}.";
            Debug.Log(appliedMessage);
            return true;
        }

        public bool SetPreferredCodeEditor(string editorName, bool persist = false)
        {
            string normalizedEditor = ResolvePreferredCodeEditorSelection(editorName);
            preferredCodeEditor = normalizedEditor;
            if (persist)
            {
                settings ??= AppSettingsLoader.Load();
                settings.preferredCodeEditor = normalizedEditor;
                AppSettingsLoader.Save(settings);
            }

            Debug.Log($"[Backend] Preferred code editor set to {PreferredCodeEditors.ToDisplayName(normalizedEditor)}.");
            return true;
        }

        public bool SetDirectFileGenerationEnabled(bool enabled, bool persist = false)
        {
            directFileGenerationEnabled = enabled;
            if (persist)
            {
                settings ??= AppSettingsLoader.Load();
                settings.fileGenerationPermissions ??= new FileGenerationPermissionSettingsData();
                settings.fileGenerationPermissions.enabled = enabled;
                AppSettingsLoader.Save(settings);
            }

            Debug.Log($"[Backend] Direct file generation {(enabled ? "enabled" : "disabled")}.");
            return true;
        }

        public bool SetAllowOverwriteExistingFilesDirectly(bool enabled, bool persist = false)
        {
            allowOverwriteExistingFilesDirectly = enabled;
            if (persist)
            {
                settings ??= AppSettingsLoader.Load();
                settings.fileGenerationPermissions ??= new FileGenerationPermissionSettingsData();
                settings.fileGenerationPermissions.allowOverwriteExistingFiles = enabled;
                AppSettingsLoader.Save(settings);
            }

            Debug.Log($"[Backend] Direct overwrite of existing files {(enabled ? "enabled" : "disabled")}.");
            return true;
        }

        public bool SetAllowMultiFileGenerationDirectly(bool enabled, bool persist = false)
        {
            allowMultiFileGenerationDirectly = enabled;
            if (persist)
            {
                settings ??= AppSettingsLoader.Load();
                settings.fileGenerationPermissions ??= new FileGenerationPermissionSettingsData();
                settings.fileGenerationPermissions.allowMultiFileGeneration = enabled;
                AppSettingsLoader.Save(settings);
            }

            Debug.Log($"[Backend] Direct multi-file generation {(enabled ? "enabled" : "disabled")}.");
            return true;
        }

        public void SetSelectedChatModel(string modelId, bool persist = false)
        {
            selectedChatModelId = string.IsNullOrWhiteSpace(modelId) ? string.Empty : modelId.Trim();
            ResetConversationThread();

            if (!persist)
            {
                return;
            }

            settings ??= AppSettingsLoader.Load();
            settings.chat ??= new ChatSettingsData();
            settings.chat.defaultModelId = selectedChatModelId;
            AppSettingsLoader.Save(settings);
        }

        public void SetSelectedAgentModel(string modelId, bool persist = false)
        {
            selectedAgentModelId = string.IsNullOrWhiteSpace(modelId) ? string.Empty : modelId.Trim();
            ResetConversationThread();

            if (!persist)
            {
                return;
            }

            settings ??= AppSettingsLoader.Load();
            settings.chat ??= new ChatSettingsData();
            settings.chat.defaultAgentModelId = selectedAgentModelId;
            AppSettingsLoader.Save(settings);
        }

        public ChatModelOptionData GetSelectedChatModelOption()
        {
            return GetSelectedModelOption(ShouldUseAgentRoute());
        }

        private void NormalizeSelectedModelsAgainstCatalog()
        {
            ChatModelOptionData[] models = AvailableChatModels;
            if (models == null || models.Length == 0)
            {
                selectedChatModelId = string.Empty;
                selectedAgentModelId = string.Empty;
                return;
            }

            if (!HasEnabledModel(models, selectedChatModelId))
            {
                selectedChatModelId = ResolveDefaultModelId(models, false);
            }

            if (!HasEnabledModel(models, selectedAgentModelId))
            {
                selectedAgentModelId = ResolveDefaultModelId(models, true);
            }
        }

        private bool HasEnabledModel(ChatModelOptionData[] models, string modelId)
        {
            if (models == null || models.Length == 0 || string.IsNullOrWhiteSpace(modelId))
            {
                return false;
            }

            string normalizedModelId = modelId.Trim();
            return models.Any(model =>
                model != null &&
                model.enabled &&
                string.Equals(model.id, normalizedModelId, StringComparison.OrdinalIgnoreCase));
        }

        private string ResolveDefaultModelId(ChatModelOptionData[] models, bool agentMode)
        {
            if (models == null || models.Length == 0)
            {
                return string.Empty;
            }

            string responseDefaultId = agentMode
                ? chatModelCatalog?.default_agent_model_id
                : chatModelCatalog?.default_model_id;
            if (HasEnabledModel(models, responseDefaultId))
            {
                return responseDefaultId.Trim();
            }

            ChatModelOptionData preferredModel = models.FirstOrDefault(model =>
                model != null &&
                model.enabled &&
                (agentMode ? model.is_agent_default : model.is_default));
            if (preferredModel != null && !string.IsNullOrWhiteSpace(preferredModel.id))
            {
                return preferredModel.id.Trim();
            }

            ChatModelOptionData firstEnabledModel = models.FirstOrDefault(model =>
                model != null &&
                model.enabled &&
                !string.IsNullOrWhiteSpace(model.id));
            return firstEnabledModel != null ? firstEnabledModel.id.Trim() : string.Empty;
        }

        public void SetExperimentalAgentChatEnabled(bool enabled, bool persist = false)
        {
            useExperimentalAgentChat = enabled;
            currentSessionMode = enabled ? SessionModes.Coding : SessionModes.Chat;
            ResetConversationThread();

            if (!persist)
            {
                return;
            }

            settings ??= AppSettingsLoader.Load();
            settings.chat ??= new ChatSettingsData();
            settings.chat.useExperimentalAgentChat = enabled;
            AppSettingsLoader.Save(settings);
        }

        public async Task<string> ConfirmPendingAgentCommandAsync(string requestId)
        {
            if (string.IsNullOrWhiteSpace(requestId))
            {
                RaiseError("Pending agent requestId is required");
                return null;
            }

            if (!await EnsureInitializedAsync())
            {
                return null;
            }

            try
            {
                PendingCommandRequest payload = new PendingCommandRequest { requestId = requestId.Trim() };
                string json = JsonUtility.ToJson(payload);
                byte[] body = System.Text.Encoding.UTF8.GetBytes(json);

                UnityWebRequest request = new UnityWebRequest($"{serverUrl}/agent/confirm_command", "POST");
                request.uploadHandler = new UploadHandlerRaw(body);
                request.downloadHandler = new DownloadHandlerBuffer();
                request.SetRequestHeader("Content-Type", "application/json");
                request.timeout = 60;

                await request.SendWebRequest();

                if (request.result == UnityWebRequest.Result.Success)
                {
                    PendingCommandResponse response = JsonUtility.FromJson<PendingCommandResponse>(request.downloadHandler.text);
                    string result = !string.IsNullOrWhiteSpace(response.output) ? response.output : response.error;
                    OnCommandExecuted?.Invoke($"已确认命令: {response.command} -> {result}");
                    return result;
                }

                ReportRequestError(request, "Confirm agent command");
            }
            catch (Exception exception)
            {
                RaiseError(exception.Message);
            }

            return null;
        }

        public async Task<string> RequestPendingAgentCommandAsync(string command)
        {
            if (string.IsNullOrWhiteSpace(command))
            {
                RaiseError("Agent command is required");
                return null;
            }

            if (!await EnsureInitializedAsync())
            {
                return null;
            }

            try
            {
                CommandRequest payload = new CommandRequest { command = command.Trim() };
                string json = JsonUtility.ToJson(payload);
                byte[] body = System.Text.Encoding.UTF8.GetBytes(json);

                UnityWebRequest request = new UnityWebRequest($"{serverUrl}/agent/request_command", "POST");
                request.uploadHandler = new UploadHandlerRaw(body);
                request.downloadHandler = new DownloadHandlerBuffer();
                request.SetRequestHeader("Content-Type", "application/json");
                request.timeout = 30;

                await request.SendWebRequest();

                if (request.result == UnityWebRequest.Result.Success)
                {
                    PendingCommandResponse response = JsonUtility.FromJson<PendingCommandResponse>(request.downloadHandler.text);
                    OnCommandExecuted?.Invoke($"已创建待确认命令: {response.command} (requestId={response.request_id})");
                    return response.request_id;
                }

                ReportRequestError(request, "Request agent command");
            }
            catch (Exception exception)
            {
                RaiseError(exception.Message);
            }

            return null;
        }

        public async Task<bool> RejectPendingAgentCommandAsync(string requestId)
        {
            if (string.IsNullOrWhiteSpace(requestId))
            {
                RaiseError("Pending agent requestId is required");
                return false;
            }

            if (!await EnsureInitializedAsync())
            {
                return false;
            }

            try
            {
                PendingCommandRequest payload = new PendingCommandRequest { requestId = requestId.Trim() };
                string json = JsonUtility.ToJson(payload);
                byte[] body = System.Text.Encoding.UTF8.GetBytes(json);

                UnityWebRequest request = new UnityWebRequest($"{serverUrl}/agent/reject_command", "POST");
                request.uploadHandler = new UploadHandlerRaw(body);
                request.downloadHandler = new DownloadHandlerBuffer();
                request.SetRequestHeader("Content-Type", "application/json");
                request.timeout = 30;

                await request.SendWebRequest();

                if (request.result == UnityWebRequest.Result.Success)
                {
                    PendingCommandResponse response = JsonUtility.FromJson<PendingCommandResponse>(request.downloadHandler.text);
                    OnCommandExecuted?.Invoke($"已拒绝命令: {response.command}");
                    return response.success;
                }

                ReportRequestError(request, "Reject agent command");
            }
            catch (Exception exception)
            {
                RaiseError(exception.Message);
            }

            return false;
        }

        private string ResolveSelectedChatModelId()
        {
            return string.IsNullOrWhiteSpace(selectedChatModelId) ? null : selectedChatModelId.Trim();
        }

        private string ResolveSelectedAgentModelId()
        {
            return string.IsNullOrWhiteSpace(selectedAgentModelId) ? null : selectedAgentModelId.Trim();
        }

        private bool ShouldUseAgentRoute()
        {
            return SessionModes.UsesAgentRoute(GetEffectiveSessionMode()) || useExperimentalAgentChat;
        }

        private string GetEffectiveSessionMode()
        {
            if (!string.IsNullOrWhiteSpace(pendingSessionMode))
            {
                return SessionModes.Normalize(pendingSessionMode);
            }

            return SessionModes.Normalize(currentSessionMode);
        }

        private void SetPendingSessionMode(string mode)
        {
            pendingSessionMode = string.IsNullOrWhiteSpace(mode) ? string.Empty : SessionModes.Normalize(mode);
        }

        private void ClearPendingSessionMode()
        {
            pendingSessionMode = string.Empty;
        }

        private void LogCommandBatch(
            string operationName,
            string route,
            string requestedMode,
            string responseMode,
            string routeStrategy,
            CommandInfo[] commands)
        {
            string normalizedRequestedMode = SessionModes.Normalize(requestedMode);
            string normalizedResponseMode = string.IsNullOrWhiteSpace(responseMode)
                ? "(missing)"
                : SessionModes.Normalize(responseMode);

            if (commands == null)
            {
                Debug.Log(
                    $"[Backend] {operationName} response contained no commands array. " +
                    $"RequestedMode={normalizedRequestedMode}, ResponseMode={normalizedResponseMode}, " +
                    $"RouteStrategy={routeStrategy}, Route={route}");
                return;
            }

            Debug.Log(
                $"[Backend] {operationName} response command count={commands.Length}. " +
                $"RequestedMode={normalizedRequestedMode}, ResponseMode={normalizedResponseMode}, " +
                $"RouteStrategy={routeStrategy}, Route={route}");

            for (int index = 0; index < commands.Length; index++)
            {
                CommandInfo command = commands[index];
                if (command == null)
                {
                    Debug.Log($"[Backend] {operationName} command[{index}] is null.");
                    continue;
                }

                Debug.Log(
                    $"[Backend] {operationName} command[{index}] type={command.type}, value={command.value}, " +
                    $"success={command.success}, blocked={command.blocked}, requiresConfirmation={command.requires_confirmation}, " +
                    $"approved={command.approved}, executed={command.executed}, queued={command.queued}, output={command.output}, " +
                    $"path={command.path}, editor={command.editor}, contentLength={(command.content == null ? 0 : command.content.Length)}");
            }
        }

        private CommandInfo[] BuildEffectiveCommandBatchWithClientFileFallback(
            string userMessage,
            string requestedMode,
            string responseMode,
            string routeStrategy,
            string responseText,
            CommandInfo[] commands,
            string operationName)
        {
            if (commands != null && commands.Length > 0)
            {
                return commands;
            }

            if (!ShouldAttemptClientWriteFileFallback(
                    userMessage,
                    requestedMode,
                    responseMode,
                    routeStrategy,
                    responseText))
            {
                return commands;
            }

            if (!TrySynthesizeWriteFileCommandFromResponse(
                    userMessage,
                    responseText,
                    out CommandInfo synthesizedCommand,
                    out string fallbackReason))
            {
                Debug.Log($"[Backend] {operationName} client write_file fallback skipped. {fallbackReason}");
                return commands;
            }

            Debug.Log(
                $"[Backend] {operationName} synthesized local write_file fallback. " +
                $"path={synthesizedCommand.path}, reason={fallbackReason}, " +
                $"requestedMode={SessionModes.Normalize(requestedMode)}, responseMode={SessionModes.Normalize(responseMode)}, routeStrategy={routeStrategy}");
            return new[] { synthesizedCommand };
        }

        private bool ShouldAttemptClientWriteFileFallback(
            string userMessage,
            string requestedMode,
            string responseMode,
            string routeStrategy,
            string responseText)
        {
            if (!directFileGenerationEnabled ||
                string.IsNullOrWhiteSpace(responseText) ||
                responseText.IndexOf("```", StringComparison.Ordinal) < 0)
            {
                return false;
            }

            bool codingLikeMode =
                string.Equals(SessionModes.Normalize(requestedMode), SessionModes.Coding, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(SessionModes.Normalize(responseMode), SessionModes.Coding, StringComparison.OrdinalIgnoreCase);
            bool codingLikeRoute =
                !string.IsNullOrWhiteSpace(routeStrategy) &&
                routeStrategy.IndexOf("coding", StringComparison.OrdinalIgnoreCase) >= 0;
            if (!codingLikeMode && !codingLikeRoute)
            {
                return false;
            }

            return LooksLikeFileMaterializationRequest(userMessage) ||
                   LooksLikeProgramCreationRequest(userMessage) ||
                   TryExtractRequestedFilePath(userMessage, out _);
        }

        private bool TrySynthesizeWriteFileCommandFromResponse(
            string userMessage,
            string responseText,
            out CommandInfo command,
            out string reason)
        {
            command = null;
            reason = string.Empty;

            if (!TryExtractFirstFencedCodeBlockParts(responseText, out string codeBlock, out string languageHint))
            {
                reason = "response has no fenced code block";
                return false;
            }

            string targetPath = ResolveRequestedOrDefaultFilePath(userMessage, languageHint);
            if (string.IsNullOrWhiteSpace(targetPath))
            {
                reason = "failed to infer target path";
                return false;
            }

            command = new CommandInfo
            {
                type = "write_file",
                value = targetPath,
                path = targetPath,
                content = codeBlock,
                editor = InferRequestedEditorHintFromText(userMessage),
                open_in_editor = true,
                overwrite = true,
                queued = true,
                output = "Queued local write_file fallback synthesized from markdown response.",
            };
            reason = $"materialized {targetPath}";
            return true;
        }

        private static bool LooksLikeFileMaterializationRequest(string userMessage)
        {
            return ContainsAnyKeyword(userMessage, FileMaterializationKeywords);
        }

        private static bool LooksLikeProgramCreationRequest(string userMessage)
        {
            return ContainsAnyKeyword(userMessage, ProgramCreationKeywords);
        }

        private static bool ContainsAnyKeyword(string text, string[] keywords)
        {
            if (string.IsNullOrWhiteSpace(text) || keywords == null || keywords.Length == 0)
            {
                return false;
            }

            string haystack = text.Trim();
            for (int index = 0; index < keywords.Length; index++)
            {
                string keyword = keywords[index];
                if (string.IsNullOrWhiteSpace(keyword))
                {
                    continue;
                }

                if (haystack.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        private static string ResolveRequestedOrDefaultFilePath(string userMessage, string languageHint)
        {
            if (TryExtractRequestedFilePath(userMessage, out string requestedPath))
            {
                return requestedPath;
            }

            string extension = InferExtensionFromContext(userMessage, languageHint);
            return BuildDefaultFileName(extension);
        }

        private static bool TryExtractRequestedFilePath(string text, out string requestedPath)
        {
            requestedPath = string.Empty;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            for (int patternIndex = 0; patternIndex < RequestedFilePathPatterns.Length; patternIndex++)
            {
                MatchCollection matches = RequestedFilePathPatterns[patternIndex].Matches(text);
                for (int matchIndex = 0; matchIndex < matches.Count; matchIndex++)
                {
                    Match match = matches[matchIndex];
                    if (!match.Success || match.Groups.Count < 2)
                    {
                        continue;
                    }

                    string candidate = (match.Groups[1].Value ?? string.Empty)
                        .Trim()
                        .Trim('"', '\'', '`', '<', '>', '[', ']', '(', ')', '{', '}', '，', '。', '！', '？', ',', '.', ';', '；', ':', '：');
                    if (!TryNormalizeRequestedPathCandidate(candidate, out requestedPath))
                    {
                        continue;
                    }

                    return true;
                }
            }

            return false;
        }

        private static bool TryNormalizeRequestedPathCandidate(string candidate, out string normalizedPath)
        {
            normalizedPath = string.Empty;
            if (string.IsNullOrWhiteSpace(candidate))
            {
                return false;
            }

            string normalized = candidate.Trim().Replace("\\\\", "\\");
            if (normalized.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                normalized.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                normalized.IndexOf("://", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return false;
            }

            if (normalized.EndsWith("\\", StringComparison.Ordinal) ||
                normalized.EndsWith("/", StringComparison.Ordinal))
            {
                return false;
            }

            if (normalized.IndexOfAny(new[] { '"', '<', '>', '|', '*', '?' }) >= 0)
            {
                return false;
            }

            string extension = Path.GetExtension(normalized);
            if (string.IsNullOrWhiteSpace(extension) || extension.Length > 12)
            {
                return false;
            }

            normalizedPath = normalized;
            return true;
        }

        private static bool TryExtractFirstFencedCodeBlockParts(
            string responseText,
            out string codeBlock,
            out string languageHint)
        {
            codeBlock = string.Empty;
            languageHint = string.Empty;

            if (string.IsNullOrWhiteSpace(responseText))
            {
                return false;
            }

            Match match = FirstFencedCodeBlockRegex.Match(responseText);
            if (!match.Success || match.Groups.Count < 3)
            {
                return false;
            }

            languageHint = (match.Groups[1].Value ?? string.Empty).Trim().ToLowerInvariant();
            codeBlock = NormalizeWriteFileContent(match.Groups[2].Value ?? string.Empty);
            return !string.IsNullOrWhiteSpace(codeBlock);
        }

        private static string NormalizeWriteFileContent(string content)
        {
            if (string.IsNullOrEmpty(content))
            {
                return string.Empty;
            }

            string normalized = content.Replace("\r\n", "\n");
            if (normalized.StartsWith("\n", StringComparison.Ordinal))
            {
                normalized = normalized.Substring(1);
            }

            return normalized;
        }

        private static string InferExtensionFromContext(string userMessage, string languageHint)
        {
            string normalizedHint = string.IsNullOrWhiteSpace(languageHint)
                ? string.Empty
                : languageHint.Trim().ToLowerInvariant();
            string normalizedMessage = string.IsNullOrWhiteSpace(userMessage)
                ? string.Empty
                : userMessage.Trim().ToLowerInvariant();

            switch (normalizedHint)
            {
                case "py":
                case "python":
                    return "py";
                case "c#":
                case "csharp":
                case "cs":
                    return "cs";
                case "java":
                    return "java";
                case "kotlin":
                case "kt":
                    return "kt";
                case "kts":
                    return "kts";
                case "javascript":
                case "js":
                    return "js";
                case "typescript":
                case "ts":
                    return "ts";
                case "tsx":
                    return "tsx";
                case "jsx":
                    return "jsx";
                case "go":
                case "golang":
                    return "go";
                case "rust":
                case "rs":
                    return "rs";
                case "cpp":
                case "c++":
                case "cc":
                    return "cpp";
                case "c":
                    return "c";
                case "swift":
                    return "swift";
                case "html":
                    return "html";
                case "css":
                    return "css";
                case "scss":
                    return "scss";
                case "json":
                    return "json";
                case "yaml":
                    return "yaml";
                case "yml":
                    return "yml";
                case "xml":
                    return "xml";
                case "sql":
                    return "sql";
                case "bash":
                case "shell":
                case "sh":
                    return "sh";
                case "powershell":
                case "ps1":
                    return "ps1";
            }

            if (normalizedMessage.IndexOf("python", StringComparison.OrdinalIgnoreCase) >= 0) return "py";
            if (normalizedMessage.IndexOf("c#", StringComparison.OrdinalIgnoreCase) >= 0 ||
                normalizedMessage.IndexOf("csharp", StringComparison.OrdinalIgnoreCase) >= 0) return "cs";
            if (normalizedMessage.IndexOf("kotlin", StringComparison.OrdinalIgnoreCase) >= 0) return "kt";
            if (normalizedMessage.IndexOf("java", StringComparison.OrdinalIgnoreCase) >= 0) return "java";
            if (normalizedMessage.IndexOf("typescript", StringComparison.OrdinalIgnoreCase) >= 0) return "ts";
            if (normalizedMessage.IndexOf("javascript", StringComparison.OrdinalIgnoreCase) >= 0) return "js";
            if (normalizedMessage.IndexOf("rust", StringComparison.OrdinalIgnoreCase) >= 0) return "rs";
            if (normalizedMessage.IndexOf("golang", StringComparison.OrdinalIgnoreCase) >= 0 ||
                normalizedMessage.IndexOf("go ", StringComparison.OrdinalIgnoreCase) >= 0) return "go";
            if (normalizedMessage.IndexOf("swift", StringComparison.OrdinalIgnoreCase) >= 0) return "swift";
            if (normalizedMessage.IndexOf("html", StringComparison.OrdinalIgnoreCase) >= 0) return "html";
            if (normalizedMessage.IndexOf("css", StringComparison.OrdinalIgnoreCase) >= 0) return "css";
            if (normalizedMessage.IndexOf("json", StringComparison.OrdinalIgnoreCase) >= 0) return "json";
            if (normalizedMessage.IndexOf("yaml", StringComparison.OrdinalIgnoreCase) >= 0) return "yaml";
            if (normalizedMessage.IndexOf("xml", StringComparison.OrdinalIgnoreCase) >= 0) return "xml";
            if (normalizedMessage.IndexOf("sql", StringComparison.OrdinalIgnoreCase) >= 0) return "sql";
            if (normalizedMessage.IndexOf("bash", StringComparison.OrdinalIgnoreCase) >= 0 ||
                normalizedMessage.IndexOf("shell", StringComparison.OrdinalIgnoreCase) >= 0) return "sh";
            if (normalizedMessage.IndexOf("powershell", StringComparison.OrdinalIgnoreCase) >= 0) return "ps1";

            return "txt";
        }

        private static string BuildDefaultFileName(string extension)
        {
            string normalizedExtension = string.IsNullOrWhiteSpace(extension)
                ? "txt"
                : extension.Trim().ToLowerInvariant();
            return normalizedExtension switch
            {
                "py" => "main.py",
                "cs" => "Program.cs",
                "java" => "Main.java",
                "kt" => "Main.kt",
                "kts" => "main.kts",
                "js" => "main.js",
                "ts" => "main.ts",
                "tsx" => "main.tsx",
                "jsx" => "main.jsx",
                "go" => "main.go",
                "rs" => "main.rs",
                "cpp" => "main.cpp",
                "c" => "main.c",
                "swift" => "main.swift",
                "html" => "index.html",
                "css" => "styles.css",
                "scss" => "styles.scss",
                "json" => "data.json",
                "yaml" => "data.yaml",
                "yml" => "data.yml",
                "xml" => "layout.xml",
                "sql" => "query.sql",
                "sh" => "main.sh",
                "ps1" => "main.ps1",
                _ => $"main.{normalizedExtension}",
            };
        }

        private static string InferRequestedEditorHintFromText(string text)
        {
            string normalized = string.IsNullOrWhiteSpace(text)
                ? string.Empty
                : text.Trim().ToLowerInvariant();
            if (normalized.IndexOf("cursor", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return PreferredCodeEditors.Cursor;
            }

            if (normalized.IndexOf("vs code", StringComparison.OrdinalIgnoreCase) >= 0 ||
                normalized.IndexOf("vscode", StringComparison.OrdinalIgnoreCase) >= 0 ||
                normalized.IndexOf("visual studio code", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return PreferredCodeEditors.VSCode;
            }

            if (normalized.IndexOf("android studio", StringComparison.OrdinalIgnoreCase) >= 0 ||
                normalized.IndexOf("androidstudio", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return PreferredCodeEditors.AndroidStudio;
            }

            return PreferredCodeEditors.Auto;
        }

        private string ResolveSelectedModelIdForCurrentRoute()
        {
            return ShouldUseAgentRoute()
                ? ResolveSelectedAgentModelId()
                : ResolveSelectedChatModelId();
        }

        private string ResolveActiveSelectedModelId()
        {
            return ShouldUseAgentRoute()
                ? (string.IsNullOrWhiteSpace(selectedAgentModelId) ? string.Empty : selectedAgentModelId)
                : (string.IsNullOrWhiteSpace(selectedChatModelId) ? string.Empty : selectedChatModelId);
        }

        private ChatModelOptionData GetSelectedModelOption(bool agentMode)
        {
            string desiredModelId = agentMode ? ResolveSelectedAgentModelId() : ResolveSelectedChatModelId();
            ChatModelOptionData[] models = AvailableChatModels;
            if (models == null || models.Length == 0)
            {
                return null;
            }

            if (!string.IsNullOrWhiteSpace(desiredModelId))
            {
                ChatModelOptionData selected = models.FirstOrDefault(model =>
                    model != null &&
                    string.Equals(model.id, desiredModelId, StringComparison.OrdinalIgnoreCase));
                if (selected != null)
                {
                    return selected;
                }
            }

            ChatModelOptionData defaultModel = models.FirstOrDefault(model =>
                model != null &&
                (agentMode ? model.is_agent_default : model.is_default));

            return defaultModel ?? models.FirstOrDefault(model => model != null && model.enabled);
        }

        private string ResolveSelectedChatModelName()
        {
            ChatModelOptionData selected = GetSelectedModelOption(ShouldUseAgentRoute());
            if (selected != null)
            {
                return selected.DisplayName;
            }

            if (ShouldUseAgentRoute())
            {
                if (!string.IsNullOrWhiteSpace(lastHealthResponse?.agent_model_name))
                {
                    return lastHealthResponse.agent_model_name;
                }

                if (!string.IsNullOrWhiteSpace(lastHealthResponse?.agent_model_id))
                {
                    return lastHealthResponse.agent_model_id;
                }

                return string.IsNullOrWhiteSpace(selectedAgentModelId) ? string.Empty : selectedAgentModelId;
            }

            if (!string.IsNullOrWhiteSpace(lastHealthResponse?.chat_model_name))
            {
                return lastHealthResponse.chat_model_name;
            }

            if (!string.IsNullOrWhiteSpace(lastHealthResponse?.chat_model))
            {
                return lastHealthResponse.chat_model;
            }

            return string.IsNullOrWhiteSpace(selectedChatModelId) ? string.Empty : selectedChatModelId;
        }

        private int ResolveChatRequestTimeoutSeconds(string modelId)
        {
            int configuredTimeoutSeconds = Mathf.Max(StableChatRequestTimeoutSeconds, chatRequestTimeoutSeconds);
            ChatModelOptionData model = AvailableChatModels.FirstOrDefault(option =>
                option != null &&
                string.Equals(option.id, modelId, StringComparison.OrdinalIgnoreCase));
            if (IsLikelyLocalChatModel(model))
            {
                return Mathf.Min(configuredTimeoutSeconds, RecommendedLocalChatRequestTimeoutSeconds);
            }

            return configuredTimeoutSeconds;
        }

        private bool IsLikelyLocalChatModel(ChatModelOptionData model)
        {
            if (model == null)
            {
                return false;
            }

            string haystack = string.Join(
                " ",
                new[]
                {
                    model.id,
                    model.name,
                    model.model,
                    model.provider,
                }.Where(value => !string.IsNullOrWhiteSpace(value)))
                .ToLowerInvariant();

            return haystack.Contains("local") ||
                   haystack.Contains("ollama") ||
                   haystack.Contains("127.0.0.1") ||
                   haystack.Contains("localhost");
        }

        private bool ShouldRetryChatWithFallback(RequestErrorInfo errorInfo, string attemptedModelId, out ChatModelOptionData fallbackModel)
        {
            fallbackModel = null;
            if (ShouldUseAgentRoute() || errorInfo == null)
            {
                return false;
            }

            if (!string.Equals(errorInfo.Code, "chat_timeout", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(errorInfo.Code, "backend_timeout", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            fallbackModel = FindFastFallbackChatModel(attemptedModelId);
            return fallbackModel != null;
        }

        private ChatModelOptionData FindFastFallbackChatModel(string attemptedModelId)
        {
            ChatModelOptionData[] models = AvailableChatModels;
            if (models == null || models.Length == 0)
            {
                return null;
            }

            string normalizedAttemptedId = string.IsNullOrWhiteSpace(attemptedModelId)
                ? ResolveSelectedModelIdForCurrentRoute()
                : attemptedModelId.Trim();

            int attemptedScore = GetChatModelSpeedScore(models.FirstOrDefault(model =>
                model != null &&
                string.Equals(model.id, normalizedAttemptedId, StringComparison.OrdinalIgnoreCase)));

            ChatModelOptionData bestCandidate = null;
            int bestScore = int.MinValue;
            for (int index = 0; index < models.Length; index++)
            {
                ChatModelOptionData model = models[index];
                if (model == null || !model.enabled)
                {
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(normalizedAttemptedId) &&
                    string.Equals(model.id, normalizedAttemptedId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                int score = GetChatModelSpeedScore(model);
                if (score <= attemptedScore || score < bestScore)
                {
                    continue;
                }

                bestCandidate = model;
                bestScore = score;
            }

            return bestCandidate;
        }

        private int GetChatModelSpeedScore(ChatModelOptionData model)
        {
            if (model == null || !model.enabled)
            {
                return int.MinValue;
            }

            string haystack = string.Join(
                " ",
                new[]
                {
                    model.id,
                    model.name,
                    model.model,
                    model.provider,
                }.Where(value => !string.IsNullOrWhiteSpace(value)))
                .ToLowerInvariant();

            int score = 0;
            if (haystack.Contains("flash")) score += 140;
            if (haystack.Contains("turbo")) score += 130;
            if (haystack.Contains("haiku")) score += 120;
            if (haystack.Contains("mini")) score += 110;
            if (haystack.Contains("lite")) score += 100;
            if (haystack.Contains("small")) score += 90;
            if (haystack.Contains("fast")) score += 80;
            if (haystack.Contains("speed")) score += 70;
            if (haystack.Contains("sonnet")) score += 25;
            if (haystack.Contains("pro")) score -= 10;
            if (haystack.Contains("max")) score -= 15;
            if (haystack.Contains("reasoning")) score -= 20;
            if (model.is_default) score += 5;
            return score;
        }

        private string FormatChatModelLabel(string modelId)
        {
            if (string.IsNullOrWhiteSpace(modelId))
            {
                return "<default>";
            }

            ChatModelOptionData match = AvailableChatModels.FirstOrDefault(model =>
                model != null &&
                string.Equals(model.id, modelId, StringComparison.OrdinalIgnoreCase));
            return match != null ? $"{match.DisplayName} ({match.id})" : modelId;
        }

        public void ResetConversationThread()
        {
            conversationThreadId = Guid.NewGuid().ToString("N");
        }

        public bool ResumeConversationThread(string threadId)
        {
            string normalizedThreadId = string.IsNullOrWhiteSpace(threadId) ? string.Empty : threadId.Trim();
            if (string.IsNullOrWhiteSpace(normalizedThreadId))
            {
                return false;
            }

            conversationThreadId = normalizedThreadId;
            return true;
        }

        private string EnsureConversationThreadId()
        {
            if (string.IsNullOrWhiteSpace(conversationThreadId))
            {
                ResetConversationThread();
            }

            return conversationThreadId;
        }

        private void ApplySelectedModelForCurrentRoute(WWWForm form)
        {
            string modelId = ResolveSelectedModelIdForCurrentRoute();
            if (form == null || string.IsNullOrWhiteSpace(modelId))
            {
                return;
            }

            form.AddField("modelId", modelId);
        }

        private void ApplySessionMode(WWWForm form)
        {
            if (form == null)
            {
                return;
            }

            form.AddField("mode", GetEffectiveSessionMode());
        }

        private void ApplyConversationThreadId(WWWForm form)
        {
            if (form == null)
            {
                return;
            }

            form.AddField("threadId", EnsureConversationThreadId());
        }

        private string ResolveMicrophoneDevice()
        {
            string explicitPreferredDevice = FindAvailableMicrophoneDevice(preferredMicrophoneDevice);
            if (!string.IsNullOrWhiteSpace(explicitPreferredDevice))
            {
                return explicitPreferredDevice;
            }

            return ResolveBestAvailableMicrophoneDevice();
        }

        private string ResolveCurrentMicrophoneDevice()
        {
            if (isRecording || isStartingRecording)
            {
                string activeDevice = FindAvailableMicrophoneDevice(activeMicrophoneDevice);
                if (!string.IsNullOrWhiteSpace(activeDevice))
                {
                    return activeDevice;
                }
            }

            return ResolveMicrophoneDevice();
        }

        private string BuildUnavailableMicrophoneMessage()
        {
            return !string.IsNullOrWhiteSpace(preferredMicrophoneDevice)
                ? $"选中的麦克风不可用：{preferredMicrophoneDevice}"
                : "未检测到麦克风";
        }

        private string BuildMicrophoneStartTimeoutMessage(string deviceName)
        {
            string displayName = string.IsNullOrWhiteSpace(deviceName) ? CurrentMicrophoneDisplayName : deviceName;
            return $"麦克风启动超时：{displayName}。请检查设备连接，或切换到其他麦克风后重试。";
        }

        private string BuildMicrophoneStartFailureMessage(string[] attemptedDevices, string lastFailureReason)
        {
            string attemptedSummary = attemptedDevices == null || attemptedDevices.Length == 0
                ? "未找到可尝试的麦克风设备。"
                : $"已尝试：{string.Join("、", attemptedDevices.Where(device => !string.IsNullOrWhiteSpace(device)))}。";

            if (IsOutputDeviceFailureMessage(lastFailureReason))
            {
                string outputTail = string.IsNullOrWhiteSpace(lastFailureReason)
                    ? "请检查当前扬声器、耳机或虚拟声卡是否可用后重试。"
                    : $"请检查当前扬声器、耳机或虚拟声卡是否可用后重试。最后一次失败原因：{lastFailureReason}";
                return $"Unity 音频输出设备初始化失败。{attemptedSummary}{outputTail}";
            }

            string tail = string.IsNullOrWhiteSpace(lastFailureReason)
                ? "请切换到其他麦克风后重试。"
                : $"最后一次失败原因：{lastFailureReason}";

            return $"麦克风启动失败。{attemptedSummary}{tail}";
        }

        private string BuildMicrophoneImmediateStartFailureMessage(string deviceName, int sampleRate, string details)
        {
            string displayName = string.IsNullOrWhiteSpace(deviceName) ? CurrentMicrophoneDisplayName : deviceName;
            string normalizedDetails = string.IsNullOrWhiteSpace(details) ? "Microphone.Start returned no clip." : details.Trim();
            string prefix = RuntimeAudioRecovery.IsOutputDeviceInitializationFailure(normalizedDetails)
                ? "Unity 音频输出设备初始化失败"
                : "麦克风启动失败";
            return $"{prefix}：{displayName}，采样率 {sampleRate}Hz。{normalizedDetails}";
        }

        private static bool IsOutputDeviceFailureMessage(string message)
        {
            return RuntimeAudioRecovery.IsOutputDeviceInitializationFailure(message) ||
                   (!string.IsNullOrWhiteSpace(message) &&
                    message.IndexOf("Unity 音频输出设备初始化失败", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private string[] GetAvailableMicrophoneDevices()
        {
            return Microphone.devices == null
                ? Array.Empty<string>()
                : Microphone.devices
                    .Where(device => !string.IsNullOrWhiteSpace(device))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
        }

        private string[] GetRecordingStartDeviceCandidates()
        {
            string[] availableDevices = GetAvailableMicrophoneDevices();
            if (availableDevices == null || availableDevices.Length == 0)
            {
                return Array.Empty<string>();
            }

            List<string> candidates = new List<string>();

            void AddCandidate(string deviceName)
            {
                if (!string.IsNullOrWhiteSpace(deviceName) &&
                    !candidates.Any(existing => string.Equals(existing, deviceName, StringComparison.OrdinalIgnoreCase)))
                {
                    candidates.Add(deviceName);
                }
            }

            string preferredDevice = ResolveMicrophoneDevice();
            AddCandidate(preferredDevice);

            foreach (string rankedDevice in OrderMicrophoneDevicesByPriority(availableDevices))
            {
                AddCandidate(rankedDevice);
            }

            return candidates.ToArray();
        }

        private string ResolveBestAvailableMicrophoneDevice()
        {
            string[] availableDevices = GetAvailableMicrophoneDevices();
            if (availableDevices == null || availableDevices.Length == 0)
            {
                return null;
            }

            return OrderMicrophoneDevicesByPriority(availableDevices).FirstOrDefault();
        }

        private IEnumerable<string> OrderMicrophoneDevicesByPriority(IEnumerable<string> devices)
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

            if (indexedDevices.Count == 0)
            {
                return Array.Empty<string>();
            }

            return indexedDevices
                .OrderByDescending(entry => GetMicrophonePriorityScore(entry.DeviceName))
                .ThenBy(entry => entry.Index)
                .Select(entry => entry.DeviceName)
                .ToArray();
        }

        private static int GetMicrophonePriorityScore(string deviceName)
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

        private string FindAvailableMicrophoneDevice(string deviceName)
        {
            if (string.IsNullOrWhiteSpace(deviceName))
            {
                return null;
            }

            string[] devices = GetAvailableMicrophoneDevices();
            for (int index = 0; index < devices.Length; index++)
            {
                if (string.Equals(devices[index], deviceName, StringComparison.OrdinalIgnoreCase))
                {
                    return devices[index];
                }
            }

            return null;
        }

        private int ResolveRecordingSampleRate(string deviceName)
        {
            int requestedRate = preferredSampleRate > 0 ? preferredSampleRate : StablePreferredSampleRate;
            GetMicrophoneFrequencyCaps(deviceName, out int minFreq, out int maxFreq);

            if (minFreq == 0 && maxFreq == 0)
            {
                return requestedRate;
            }

            if (maxFreq > 0 && requestedRate > maxFreq)
            {
                return maxFreq;
            }

            if (minFreq > 0 && requestedRate < minFreq)
            {
                return minFreq;
            }

            return requestedRate;
        }

        private int ClampSampleRateToDevice(string deviceName, int requestedRate)
        {
            int resolvedRate = requestedRate > 0 ? requestedRate : StablePreferredSampleRate;
            GetMicrophoneFrequencyCaps(deviceName, out int minFreq, out int maxFreq);

            if (minFreq == 0 && maxFreq == 0)
            {
                return resolvedRate;
            }

            if (maxFreq > 0 && resolvedRate > maxFreq)
            {
                resolvedRate = maxFreq;
            }

            if (minFreq > 0 && resolvedRate < minFreq)
            {
                resolvedRate = minFreq;
            }

            return resolvedRate;
        }

        private void GetMicrophoneFrequencyCaps(string deviceName, out int minFreq, out int maxFreq)
        {
            minFreq = 0;
            maxFreq = 0;

            if (string.IsNullOrWhiteSpace(deviceName))
            {
                return;
            }

            try
            {
                Microphone.GetDeviceCaps(deviceName, out minFreq, out maxFreq);
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[Backend] Failed to query microphone caps for {FormatDeviceName(deviceName)}. {exception.Message}");
            }
        }

        private void NormalizeRuntimeAudioSettings()
        {
            if (preferredSampleRate <= 0)
            {
                preferredSampleRate = StablePreferredSampleRate;
            }

            if (microphoneStartTimeoutSeconds < StableMicrophoneStartTimeoutSeconds)
            {
                microphoneStartTimeoutSeconds = StableMicrophoneStartTimeoutSeconds;
            }

            if (preferDeviceNativeHighSampleRate && preferredSampleRate <= StablePreferredSampleRate)
            {
                preferDeviceNativeHighSampleRate = false;
            }

            if (speechRecognitionTimeoutSeconds < StableRequestTimeoutSeconds)
            {
                speechRecognitionTimeoutSeconds = StableRequestTimeoutSeconds;
            }

            if (chatRequestTimeoutSeconds < StableChatRequestTimeoutSeconds)
            {
                chatRequestTimeoutSeconds = StableChatRequestTimeoutSeconds;
            }

            if (oneShotTimeoutSeconds < StableRequestTimeoutSeconds)
            {
                oneShotTimeoutSeconds = StableRequestTimeoutSeconds;
            }
        }

        private int ResolveRecordingClipLengthSeconds(float requestedDurationSeconds)
        {
            float resolvedDurationSeconds = Mathf.Max(1f, recordDuration);
            if (requestedDurationSeconds > 0f)
            {
                resolvedDurationSeconds = Mathf.Max(resolvedDurationSeconds, requestedDurationSeconds);
            }

            return Mathf.Clamp(Mathf.CeilToInt(resolvedDurationSeconds), 1, 90);
        }

        private void AddRecordingSampleRateCandidate(List<int> candidates, int sampleRate)
        {
            if (sampleRate <= 0 || candidates == null)
            {
                return;
            }

            if (!candidates.Contains(sampleRate))
            {
                candidates.Add(sampleRate);
            }
        }

        private async Task<bool> TryStartRecordingClipAsync(string deviceName, int clipLengthSeconds)
        {
            lastMicrophoneStartFailureReason = null;
            foreach (int sampleRate in GetRecordingSampleRateCandidates(deviceName))
            {
                bool attemptedOutputRecovery = false;
                for (int attemptIndex = 0; attemptIndex < 2; attemptIndex++)
                {
                    AudioClip attemptClip = null;

                    try
                    {
                        Debug.Log(
                            $"[Backend] Trying microphone start. Device={FormatDeviceName(deviceName)}, " +
                            $"sampleRate={sampleRate}Hz, attempt={attemptIndex + 1}");
                        string recoveryDetails = string.Empty;
                        attemptClip = Microphone.Start(deviceName, false, Mathf.Max(1, clipLengthSeconds), sampleRate);
                        if (attemptClip == null)
                        {
                            if (!attemptedOutputRecovery &&
                                RuntimeAudioRecovery.TryRecoverOutputDevice("[Backend]", out recoveryDetails))
                            {
                                attemptedOutputRecovery = true;
                                Debug.LogWarning(
                                    $"[Backend] Microphone.Start returned null for {FormatDeviceName(deviceName)} at {sampleRate}Hz. " +
                                    $"Retrying after Unity audio recovery. {recoveryDetails}");
                                await Task.Delay(220);
                                continue;
                            }

                            lastMicrophoneStartFailureReason = BuildMicrophoneImmediateStartFailureMessage(
                                deviceName,
                                sampleRate,
                                string.IsNullOrWhiteSpace(recoveryDetails)
                                    ? "Microphone.Start returned null."
                                    : $"Microphone.Start returned null. {recoveryDetails}");
                            break;
                        }

                        bool microphoneReady = await WaitForMicrophoneReadyAsync(deviceName);
                        if (microphoneReady)
                        {
                            recordedClip = attemptClip;
                            activeRecordingSampleRate = sampleRate;
                            return true;
                        }

                        Debug.LogWarning(
                            $"[Backend] Microphone start timed out. Device={FormatDeviceName(deviceName)}, sampleRate={sampleRate}Hz, timeout={MicrophoneStartTimeoutSeconds:F1}s");
                        lastMicrophoneStartFailureReason = BuildMicrophoneStartTimeoutMessage(deviceName);
                        break;
                    }
                    catch (Exception exception)
                    {
                        string recoveryDetails = string.Empty;
                        bool recoveredOutput =
                            !attemptedOutputRecovery &&
                            RuntimeAudioRecovery.IsOutputDeviceInitializationFailure(exception) &&
                            RuntimeAudioRecovery.TryRecoverOutputDevice("[Backend]", out recoveryDetails);

                        Debug.LogWarning(
                            $"[Backend] Microphone start attempt failed. Device={FormatDeviceName(deviceName)}, sampleRate={sampleRate}Hz. {exception.Message}" +
                            (recoveredOutput ? $" Retrying after Unity audio recovery. {recoveryDetails}" : string.Empty));
                        lastMicrophoneStartFailureReason = BuildMicrophoneImmediateStartFailureMessage(
                            deviceName,
                            sampleRate,
                            exception.Message);

                        if (recoveredOutput)
                        {
                            attemptedOutputRecovery = true;
                            await Task.Delay(220);
                            continue;
                        }
                    }
                    finally
                    {
                        if (recordedClip != attemptClip)
                        {
                            TryStopMicrophone(deviceName);
                        }
                    }

                    break;
                }

                await Task.Delay(80);
            }

            recordedClip = null;
            return false;
        }

        private async Task<bool> WaitForMicrophoneReadyAsync(string deviceName)
        {
            float deadline = Time.realtimeSinceStartup + MicrophoneStartTimeoutSeconds;
            while (Time.realtimeSinceStartup < deadline)
            {
                int position = Microphone.GetPosition(deviceName);
                if (position > 0)
                {
                    return true;
                }

                await Task.Delay(10);
            }

            return false;
        }

        private void TryStopMicrophone(string deviceName)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(deviceName))
                {
                    Microphone.End(deviceName);
                }
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[Backend] Failed to stop microphone {FormatDeviceName(deviceName)} cleanly. {exception.Message}");
            }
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

        private byte[] AudioClipToWav(AudioClip clip, int sampleFrames)
        {
            return AudioClipToWav(clip, 0, sampleFrames);
        }

        private byte[] AudioClipToWav(AudioClip clip, int startFrame, int sampleFrames)
        {
            using (MemoryStream stream = new MemoryStream())
            {
                int sourceChannels = Mathf.Max(1, clip.channels);
                int sampleRate = clip.frequency;
                int clampedStartFrame = Mathf.Clamp(startFrame, 0, Mathf.Max(0, clip.samples - 1));
                int frameCount = Mathf.Clamp(sampleFrames, 1, clip.samples - clampedStartFrame);
                float[] interleavedSamples = new float[frameCount * sourceChannels];
                clip.GetData(interleavedSamples, clampedStartFrame);
                float[] monoSamples = ConvertToMono(interleavedSamples, frameCount, sourceChannels);
                monoSamples = ApplySpeechCaptureGain(monoSamples, out float appliedGain);
                lastAppliedRecordingGain = appliedGain;

                WriteWavHeader(stream, 1, sampleRate, monoSamples);
                return stream.ToArray();
            }
        }

        private float[] ConvertToMono(float[] interleavedSamples, int frameCount, int channels)
        {
            if (channels <= 1)
            {
                return interleavedSamples;
            }

            float[] monoSamples = new float[frameCount];
            for (int frame = 0; frame < frameCount; frame++)
            {
                float sum = 0f;
                int sampleOffset = frame * channels;
                for (int channel = 0; channel < channels; channel++)
                {
                    sum += interleavedSamples[sampleOffset + channel];
                }

                monoSamples[frame] = sum / channels;
            }

            return monoSamples;
        }

        private void WriteWavHeader(MemoryStream stream, int channels, int sampleRate, float[] samples)
        {
            int bitsPerSample = 16;
            int byteRate = sampleRate * channels * bitsPerSample / 8;
            int blockAlign = channels * bitsPerSample / 8;
            int dataSize = samples.Length * bitsPerSample / 8;

            WriteString(stream, "RIFF");
            WriteInt(stream, 36 + dataSize);
            WriteString(stream, "WAVE");

            WriteString(stream, "fmt ");
            WriteInt(stream, 16);
            WriteShort(stream, 1);
            WriteShort(stream, (short)channels);
            WriteInt(stream, sampleRate);
            WriteInt(stream, byteRate);
            WriteShort(stream, (short)blockAlign);
            WriteShort(stream, (short)bitsPerSample);

            WriteString(stream, "data");
            WriteInt(stream, dataSize);

            foreach (float sample in samples)
            {
                short value = (short)(sample * short.MaxValue);
                WriteShort(stream, value);
            }
        }

        private AudioLevelStats AnalyzeWavLevels(byte[] wavData)
        {
            if (wavData == null || wavData.Length <= 44)
            {
                return default;
            }

            int sampleCount = (wavData.Length - 44) / 2;
            if (sampleCount <= 0)
            {
                return default;
            }

            short peakSample = 0;
            double sumSquares = 0d;
            for (int index = 44; index + 1 < wavData.Length; index += 2)
            {
                short sample = BitConverter.ToInt16(wavData, index);
                int absoluteSample = Math.Abs((int)sample);
                if (absoluteSample > peakSample)
                {
                    peakSample = (short)Math.Min(absoluteSample, short.MaxValue);
                }

                sumSquares += sample * (double)sample;
            }

            return new AudioLevelStats
            {
                Peak = peakSample / (float)short.MaxValue,
                Rms = Mathf.Sqrt((float)(sumSquares / sampleCount)) / short.MaxValue
            };
        }

        private bool ShouldRejectTransientCapturedRecording(AudioLevelStats audioStats, float recordedSeconds)
        {
            if (recordedSeconds <= 0f)
            {
                return true;
            }

            if (recordedSeconds <= VeryShortTransientRejectDurationSeconds)
            {
                return audioStats.Peak <= VeryShortTransientRejectMaxPeak &&
                       audioStats.Rms <= VeryShortTransientRejectMaxRms;
            }

            if (recordedSeconds > ShortTransientRejectDurationSeconds)
            {
                return false;
            }

            return audioStats.Peak >= ShortTransientRejectMinPeak &&
                   audioStats.PeakToRmsRatio >= ShortTransientRejectPeakToRmsRatio;
        }

        private AudioLevelStats AnalyzeSampleLevels(float[] interleavedSamples, int frameCount, int channels)
        {
            if (interleavedSamples == null || interleavedSamples.Length == 0 || frameCount <= 0)
            {
                return default;
            }

            float[] monoSamples = ConvertToMono(interleavedSamples, frameCount, Mathf.Max(1, channels));
            int sampleCount = Mathf.Min(frameCount, monoSamples.Length);
            if (sampleCount <= 0)
            {
                return default;
            }

            float peak = 0f;
            double sumSquares = 0d;
            for (int index = 0; index < sampleCount; index++)
            {
                float sample = monoSamples[index];
                float absoluteSample = Mathf.Abs(sample);
                if (absoluteSample > peak)
                {
                    peak = absoluteSample;
                }

                sumSquares += sample * sample;
            }

            return new AudioLevelStats
            {
                Peak = peak,
                Rms = Mathf.Sqrt((float)(sumSquares / sampleCount))
            };
        }

        private float[] ApplySpeechCaptureGain(float[] monoSamples, out float appliedGain)
        {
            appliedGain = 1f;
            if (monoSamples == null || monoSamples.Length == 0)
            {
                return monoSamples;
            }

            AudioLevelStats stats = AnalyzeMonoSampleLevels(monoSamples);
            if (stats.Peak <= 0.0005f)
            {
                return monoSamples;
            }

            float targetPeak = stats.Peak < StableSpeechAutoGainVeryQuietPeak
                ? 0.92f
                : StableSpeechAutoGainTargetPeak;
            float desiredGain = Mathf.Clamp(targetPeak / Mathf.Max(stats.Peak, 0.0001f), 1f, StableSpeechAutoGainMax);
            if (desiredGain < StableSpeechAutoGainMinChange)
            {
                return monoSamples;
            }

            float[] boostedSamples = new float[monoSamples.Length];
            for (int index = 0; index < monoSamples.Length; index++)
            {
                boostedSamples[index] = Mathf.Clamp(monoSamples[index] * desiredGain, -1f, 1f);
            }

            appliedGain = desiredGain;
            return boostedSamples;
        }

        private AudioLevelStats AnalyzeMonoSampleLevels(float[] monoSamples)
        {
            if (monoSamples == null || monoSamples.Length == 0)
            {
                return default;
            }

            float peak = 0f;
            double sumSquares = 0d;
            for (int index = 0; index < monoSamples.Length; index++)
            {
                float sample = monoSamples[index];
                float absoluteSample = Mathf.Abs(sample);
                if (absoluteSample > peak)
                {
                    peak = absoluteSample;
                }

                sumSquares += sample * sample;
            }

            return new AudioLevelStats
            {
                Peak = peak,
                Rms = Mathf.Sqrt((float)(sumSquares / monoSamples.Length))
            };
        }

        private void TryDumpRecentRecording(byte[] wavData)
        {
            if (!dumpRecentRecordingInDebugBuilds || wavData == null || wavData.Length == 0)
            {
                return;
            }

            if (!Application.isEditor && !Debug.isDebugBuild)
            {
                return;
            }

            try
            {
                string dumpDirectory = Application.isEditor
                    ? Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Logs"))
                    : Path.Combine(Application.persistentDataPath, "Logs");

                Directory.CreateDirectory(dumpDirectory);
                string dumpPath = Path.Combine(dumpDirectory, "last_microphone.wav");
                File.WriteAllBytes(dumpPath, wavData);
                Debug.Log($"[Backend] Saved recent recording to {dumpPath}");
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[Backend] Failed to dump recent recording. {exception.Message}");
            }
        }

        private string FormatDeviceName(string deviceName)
        {
            return string.IsNullOrWhiteSpace(deviceName) ? "<default>" : deviceName;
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

        private void OnDestroy()
        {
            if (instance == this && settings != null && settings.UseEmbeddedBackend)
            {
                BackendProcessHost.Shared.Stop();
            }

            if (instance == this)
            {
                instance = null;
            }
        }

        private void OnApplicationQuit()
        {
            if (settings != null && settings.UseEmbeddedBackend)
            {
                BackendProcessHost.Shared.Stop();
            }
        }

        [Serializable]
        private class STTResponse
        {
            public bool success;
            public string text;
            public string error;
            public string code;
            public string stt_provider;
            public string stt_fallback_provider;
            public SttDiagnostics diagnostics;
        }

        [Serializable]
        private class OneShotResponse
        {
            public bool success;
            public string text;
            public string response;
            public string spoken_text;
            public CommandInfo[] commands;
            public string error;
            public string code;
            public string model_id;
            public string model_name;
            public string thread_id;
            public string mode;
            public string route_strategy;
            public string stt_provider;
            public string stt_fallback_provider;
            public SttDiagnostics diagnostics;
            public TtsPayload tts;
        }

        [Serializable]
        private class TtsResponse
        {
            public bool success;
            public string error;
            public string code;
            public string audio_base64;
            public string audio_format;
            public float duration_seconds;
            public string lip_sync;
            public string lip_sync_format;
            public string thread_id;
            public string voice;
        }

        [Serializable]
        private class TtsPayload
        {
            public string audio_base64;
            public string audio_format;
            public float duration_seconds;
            public string lip_sync;
            public string lip_sync_format;
        }

        [Serializable]
        private class ErrorResponse
        {
            public bool success;
            public string error;
            public string code;
        }

        private sealed class RequestErrorInfo
        {
            public RequestErrorInfo(string message, string backendError, string code)
            {
                Message = message;
                BackendError = backendError;
                Code = code;
            }

            public string Message { get; }
            public string BackendError { get; }
            public string Code { get; }
        }

        private sealed class ChatAttemptResult
        {
            public UnityWebRequest Request { get; private set; }
            public RequestErrorInfo ErrorInfo { get; private set; }
            public string Response { get; private set; }
            public AssistantReply Reply { get; private set; }
            public long ElapsedMilliseconds { get; private set; }
            public bool Success { get; private set; }

            public static ChatAttemptResult SuccessResult(UnityWebRequest request, string response, AssistantReply reply, long elapsedMilliseconds)
            {
                return new ChatAttemptResult
                {
                    Request = request,
                    Response = response,
                    Reply = reply,
                    ElapsedMilliseconds = elapsedMilliseconds,
                    Success = true,
                };
            }

            public static ChatAttemptResult FailureResult(UnityWebRequest request, RequestErrorInfo errorInfo, long elapsedMilliseconds)
            {
                return new ChatAttemptResult
                {
                    Request = request,
                    ErrorInfo = errorInfo,
                    ElapsedMilliseconds = elapsedMilliseconds,
                    Success = false,
                };
            }
        }

        private struct AudioLevelStats
        {
            public float Peak;
            public float Rms;
            public float PeakToRmsRatio => Peak / Mathf.Max(Rms, 0.0001f);
        }

        [Serializable]
        private class ChatRequest
        {
            public string message;
            public string modelId;
            public string threadId;
            public string mode;
            public string includeTts;
        }

        [Serializable]
        private class TtsRequest
        {
            public string text;
            public string threadId;
            public string responseMode;
        }

        [Serializable]
        private class ChatResponse
        {
            public bool success;
            public string response;
            public string spoken_text;
            public CommandInfo[] commands;
            public string error;
            public string code;
            public string model_id;
            public string model_name;
            public string thread_id;
            public string mode;
            public string route_strategy;
            public TtsPayload tts;
        }

        [Serializable]
        private class TtsStreamEvent
        {
            public string type;
            public string text;
            public string error;
            public int chunk_index;
            public int chunk_total;
            public bool is_final;
            public TtsPayload tts;
        }

        [Serializable]
        private class CommandInfo
        {
            public string type;
            public string value;
            public string path;
            public string content;
            public string editor;
            public bool open_in_editor;
            public bool overwrite;
            public bool success;
            public string output;
            public bool blocked;
            public bool requires_confirmation;
            public bool approved;
            public bool executed;
            public bool queued;
            public string request_id;
            public int expires_at_unix;
        }

        [Serializable]
        private class CommandRequest
        {
            public string command;
        }

        [Serializable]
        private class CommandResponse
        {
            public bool success;
            public string output;
            public string error;
        }

        [Serializable]
        private class PendingCommandRequest
        {
            public string requestId;
        }

        [Serializable]
        private class PendingCommandResponse
        {
            public bool success;
            public string request_id;
            public string command;
            public bool approved;
            public bool executed;
            public string output;
            public string error;
            public string message;
        }

        private sealed class BufferedAssistantStream
        {
            public readonly object SyncRoot = new object();
            public readonly List<AssistantReply> PendingReplies = new List<AssistantReply>();
            public bool Acknowledged;
            public bool Completed;
            public DateTime LastTouchedUtc;
        }

        [Serializable]
        private class InitResponse
        {
            public bool success;
            public string error;
            public PanelBootstrapResult panel_state;
        }

        [Serializable]
        private class PanelCommandRequest
        {
            public string command;
            public string panel;
            public string section;
            public string mode;
            public string thread_id;
            public string preset_id;
            public string task_id;
        }

        [Serializable]
        private class ControlIntentRequest
        {
            public string text;
        }

        [Serializable]
        private class AvatarPresetCatalogResult
        {
            public bool success;
            public string error;
            public string current_avatar_preset_id;
            public AvatarPresetOptionData[] presets;
        }

        [Serializable]
        private class AvatarPresetApplyResult
        {
            public bool success;
            public string error;
            public AvatarPresetOptionData preset;
            public PanelBootstrapResult state;
        }

        [Serializable]
        private class HealthResponse
        {
            public string status;
            public bool ready;
            public bool chat_configured;
            public bool config_exists;
            public string configuration_error;
            public string config_path;
            public string chat_model;
            public string chat_model_id;
            public string chat_model_name;
            public string agent_model_id;
            public string agent_model_name;
            public int available_chat_models;
            public string whisper_model;
            public string stt_provider;
            public string stt_fallback_provider;
            public bool agent_enabled;
            public bool agent_available;
            public bool agent_dependencies_installed;
            public string agent_reason;
            public int pending_agent_confirmations;
            public SttDiagnostics last_stt_diagnostics;
        }

        [Serializable]
        private class SttDiagnostics
        {
            public string provider;
            public string fallback_provider;
            public bool fallback_used;
            public int input_sample_rate;
            public int output_sample_rate;
            public int channels;
            public int sample_width;
            public int sample_count;
            public float duration_seconds;
            public float peak;
            public float rms;
            public float applied_gain;
        }
    }
}
