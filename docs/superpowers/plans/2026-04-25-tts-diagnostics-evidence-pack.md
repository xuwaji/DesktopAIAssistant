# TTS Diagnostics Evidence Pack Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add anomaly-triggered TTS evidence packs that capture raw audio, frontend-prepared audio, anomaly metrics, and playback events so repeated "electrical noise moved to a different spot" reports can be localized to the backend audio, frontend processing, or runtime playback layer.

**Architecture:** Introduce a shared `SpeechDiagnosticContext` carried on `SpeechPresentationRequest`, then add a `TtsDiagnosticAnalyzer` plus `TtsDiagnosticBuffer`/`TtsDiagnosticArtifactWriter` pair that keep recent records in memory and persist evidence packs when tail/head/mid anomaly thresholds or playback failures are hit. Wire `BackendClient`, `TextSpeechPresenter`, and `AudioManager` into that context so stream metadata, fallback reasons, raw bytes, prepared clip samples, and output-recovery events all land in the same record.

**Tech Stack:** Unity 2022.3 C#, NUnit edit-mode tests, Python `unittest` fixture verification, filesystem diagnostics under `RuntimeDiagnostics`

---

## File Structure

**Create:**

- `Assets/Scripts/Core/SpeechDiagnosticContext.cs`
- `Assets/Scripts/Core/TtsDiagnosticAnalyzer.cs`
- `Assets/Scripts/Core/TtsDiagnosticBuffer.cs`
- `Assets/Scripts/Core/TtsDiagnosticArtifactWriter.cs`
- `Assets/Tests/Editor/TtsDiagnosticAnalyzerEditorTests.cs`
- `Assets/Tests/Editor/TtsDiagnosticBufferEditorTests.cs`
- `Assets/Tests/Editor/TextSpeechPresenterDiagnosticsEditorTests.cs`
- `Python/test_tts_diagnostic_wave_fixtures.py`

**Modify:**

- `Assets/Scripts/Pet/SpeechPresentationModels.cs`
- `Assets/Scripts/Core/BackendClient.cs`
- `Assets/Scripts/Core/AudioManager.cs`
- `Assets/Scripts/Pet/TextSpeechPresenter.cs`
- `Assets/Tests/Editor/SpeechPresentationRequestEditorTests.cs`
- `Assets/Tests/Editor/AudioManagerEditorTests.cs`

**Responsibilities:**

- `SpeechDiagnosticContext.cs`
  - Immutable per-reply / per-chunk metadata
  - Stable `DiagnosticId`, `StreamId`, `ChunkIndex`, boundary, display text, trigger state
- `TtsDiagnosticAnalyzer.cs`
  - Compute boundary metrics and anomaly scores from WAV bytes or float samples
- `TtsDiagnosticBuffer.cs`
  - Keep recent in-memory records
  - Append events
  - Trigger persistence without blocking playback
- `TtsDiagnosticArtifactWriter.cs`
  - Persist `manifest.json`, `metrics.json`, `events.log`, `backend_raw.wav`, `frontend_prepared.wav`, previews
  - Enforce retention cap
- `SpeechPresentationModels.cs`
  - Carry the diagnostic context through `SpeechPresentationRequest`
- `BackendClient.cs`
  - Create diagnostic contexts for standalone and streaming TTS replies
- `AudioManager.cs`
  - Attach raw / prepared audio plus playback recovery events to the diagnostic record
- `TextSpeechPresenter.cs`
  - Record text fallback and stream queue events

### Task 1: Add Diagnostic Context Plumbing

**Files:**
- Create: `Assets/Scripts/Core/SpeechDiagnosticContext.cs`
- Modify: `Assets/Scripts/Pet/SpeechPresentationModels.cs`
- Modify: `Assets/Scripts/Core/BackendClient.cs`
- Test: `Assets/Tests/Editor/SpeechPresentationRequestEditorTests.cs`

- [ ] **Step 1: Write the failing test**

```csharp
[Test]
public void DiagnosticContext_IsPreservedOnAudioAndTextRequests()
{
    SpeechDiagnosticContext context = new SpeechDiagnosticContext(
        diagnosticId: "diag-001",
        streamId: "stream-001",
        chunkIndex: 2,
        boundaryStyle: SpeechAudioBoundaryStyle.StreamEnd,
        displayText: "第二句。");

    SpeechPresentationRequest audioRequest = new SpeechPresentationRequest(
        "第二句。",
        audioData: new byte[] { 1, 2, 3 },
        streamId: "stream-001",
        isStreamContinuation: true,
        isFinalStreamChunk: true,
        diagnosticContext: context);

    SpeechPresentationRequest textRequest = SpeechPresentationRequest.FromText(
        "回退文本。",
        preferredDurationSeconds: 1.2f,
        streamId: "stream-001",
        isStreamContinuation: true,
        isFinalStreamChunk: false,
        diagnosticContext: context);

    Assert.NotNull(audioRequest.DiagnosticContext);
    Assert.AreEqual("diag-001", audioRequest.DiagnosticContext.DiagnosticId);
    Assert.AreEqual(2, audioRequest.DiagnosticContext.ChunkIndex);
    Assert.NotNull(textRequest.DiagnosticContext);
    Assert.AreEqual("stream-001", textRequest.DiagnosticContext.StreamId);
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `python Python/run_unity_tests.py --platform editmode --test-filter DesktopAI.Tests.Editor.SpeechPresentationRequestEditorTests`

Expected: FAIL with a compile error or assertion showing `SpeechPresentationRequest` has no `DiagnosticContext` support yet.

- [ ] **Step 3: Write minimal implementation**

```csharp
using System;

namespace DesktopAI
{
    public sealed class SpeechDiagnosticContext
    {
        public SpeechDiagnosticContext(
            string diagnosticId,
            string streamId,
            int chunkIndex,
            SpeechAudioBoundaryStyle boundaryStyle,
            string displayText)
        {
            DiagnosticId = string.IsNullOrWhiteSpace(diagnosticId)
                ? Guid.NewGuid().ToString("N")
                : diagnosticId.Trim();
            StreamId = string.IsNullOrWhiteSpace(streamId) ? string.Empty : streamId.Trim();
            ChunkIndex = Math.Max(0, chunkIndex);
            BoundaryStyle = boundaryStyle;
            DisplayText = displayText ?? string.Empty;
        }

        public string DiagnosticId { get; }
        public string StreamId { get; }
        public int ChunkIndex { get; }
        public SpeechAudioBoundaryStyle BoundaryStyle { get; }
        public string DisplayText { get; }
    }
}
```

```csharp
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
        bool isFinalStreamChunk = true,
        SpeechDiagnosticContext diagnosticContext = null)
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
        DiagnosticContext = diagnosticContext;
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
    public SpeechDiagnosticContext DiagnosticContext { get; }

    public static SpeechPresentationRequest FromText(
        string text,
        float? preferredDurationSeconds = null,
        string streamId = null,
        bool isStreamContinuation = false,
        bool isFinalStreamChunk = true,
        SpeechDiagnosticContext diagnosticContext = null)
    {
        return new SpeechPresentationRequest(
            text,
            preferredDurationSeconds: preferredDurationSeconds,
            streamId: streamId,
            isStreamContinuation: isStreamContinuation,
            isFinalStreamChunk: isFinalStreamChunk,
            diagnosticContext: diagnosticContext);
    }
}
```

```csharp
private readonly Dictionary<string, int> ttsDiagnosticChunkIndices = new Dictionary<string, int>();

private SpeechDiagnosticContext BuildSpeechDiagnosticContext(
    string presentationText,
    string streamId,
    bool isStreamContinuation,
    bool isFinalStreamChunk)
{
    int chunkIndex = 0;
    if (!string.IsNullOrWhiteSpace(streamId))
    {
        ttsDiagnosticChunkIndices.TryGetValue(streamId, out chunkIndex);
        ttsDiagnosticChunkIndices[streamId] = chunkIndex + 1;
        if (isFinalStreamChunk)
        {
            ttsDiagnosticChunkIndices.Remove(streamId);
        }
    }

    SpeechAudioBoundaryStyle boundaryStyle = new SpeechPresentationRequest(
        presentationText,
        streamId: streamId,
        isStreamContinuation: isStreamContinuation,
        isFinalStreamChunk: isFinalStreamChunk).AudioBoundaryStyle;

    return new SpeechDiagnosticContext(
        Guid.NewGuid().ToString("N"),
        streamId,
        chunkIndex,
        boundaryStyle,
        presentationText);
}
```

- [ ] **Step 4: Run test to verify it passes**

Run: `python Python/run_unity_tests.py --platform editmode --test-filter DesktopAI.Tests.Editor.SpeechPresentationRequestEditorTests`

Expected: PASS with both existing stream-boundary tests and the new diagnostic-context test green.

- [ ] **Step 5: Commit**

```bash
git add Assets/Scripts/Core/SpeechDiagnosticContext.cs Assets/Scripts/Pet/SpeechPresentationModels.cs Assets/Scripts/Core/BackendClient.cs Assets/Tests/Editor/SpeechPresentationRequestEditorTests.cs
git commit -m "feat: add tts diagnostic context plumbing"
```

### Task 2: Add Analyzer and Artifact Persistence Core

**Files:**
- Create: `Assets/Scripts/Core/TtsDiagnosticAnalyzer.cs`
- Create: `Assets/Scripts/Core/TtsDiagnosticBuffer.cs`
- Create: `Assets/Scripts/Core/TtsDiagnosticArtifactWriter.cs`
- Test: `Assets/Tests/Editor/TtsDiagnosticAnalyzerEditorTests.cs`
- Test: `Assets/Tests/Editor/TtsDiagnosticBufferEditorTests.cs`

- [ ] **Step 1: Write the failing tests**

```csharp
[Test]
public void AnalyzeSamples_IgnoresNormalSentenceTail()
{
    float[] samples = BuildNormalSentenceTailSamples(32000);

    TtsDiagnosticMetrics metrics = TtsDiagnosticAnalyzer.AnalyzeSamples(samples, 32000, 1);

    Assert.Less(metrics.TailDoubleTapScore, 0.25f);
    Assert.LessOrEqual(metrics.TailImpulseCount, 1);
    Assert.False(metrics.ShouldPersistArtifact);
}

[Test]
public void AnalyzeSamples_FlagsSparseDoubleTapTailAsTailAnomaly()
{
    float[] samples = BuildSparseDoubleTapTailSamples(32000);

    TtsDiagnosticMetrics metrics = TtsDiagnosticAnalyzer.AnalyzeSamples(samples, 32000, 1);

    Assert.Greater(metrics.TailDoubleTapScore, 0.75f);
    Assert.Greater(metrics.TailImpulseCount, 1);
    Assert.True(metrics.ShouldPersistArtifact);
}

[Test]
public void PersistRecord_EnforcesRetentionCap()
{
    string root = Path.Combine(Path.GetTempPath(), "TtsDiagnosticBufferEditorTests");
    TtsDiagnosticBuffer.OverrideStorageRootForTests(root, retentionCap: 2);

    TtsDiagnosticBuffer.PersistForTests(BuildRecord("diag-a"));
    TtsDiagnosticBuffer.PersistForTests(BuildRecord("diag-b"));
    TtsDiagnosticBuffer.PersistForTests(BuildRecord("diag-c"));

    string[] artifactDirs = Directory.GetDirectories(root);
    Assert.AreEqual(2, artifactDirs.Length);
    CollectionAssert.DoesNotContain(artifactDirs, Path.Combine(root, "diag-a"));
}

private static float[] BuildSparseDoubleTapTailSamples(int sampleRate)
{
    float[] lead = CreateSine(sampleRate, 960, 0.22f, 330f);
    float[] release = CreateSine(sampleRate, 224, 0.028f, 260f);
    float[] tap = CreateSine(sampleRate, 12, 0.027f, 5200f);
    return Concat(lead, release, tap, new float[16], tap);
}

private static float[] BuildNormalSentenceTailSamples(int sampleRate)
{
    float[] lead = CreateSine(sampleRate, 960, 0.22f, 330f);
    float[] release = CreateSine(sampleRate, 224, 0.028f, 260f);
    float[] tail = CreateSine(sampleRate, 48, 0.006f, 240f);
    return Concat(lead, release, tail);
}

private static TtsDiagnosticRecord BuildRecord(string diagnosticId)
{
    return new TtsDiagnosticRecord(
        new SpeechDiagnosticContext(diagnosticId, diagnosticId, 0, SpeechAudioBoundaryStyle.StreamEnd, "测试"),
        "boundary_anomaly")
    {
        BackendRawAudio = new byte[] { 1, 2, 3 },
        FrontendPreparedAudio = new byte[] { 4, 5, 6 },
        PreparedMetrics = new TtsDiagnosticMetrics(0.01f, 0.02f, 0.03f, 0.8f, 2, true),
    };
}

private static float[] CreateSine(int sampleRate, int sampleCount, float amplitude, float frequencyHz)
{
    float[] samples = new float[sampleCount];
    for (int index = 0; index < sampleCount; index++)
    {
        samples[index] = amplitude * Mathf.Sin(2f * Mathf.PI * frequencyHz * index / sampleRate);
    }
    return samples;
}

private static float[] Concat(params float[][] spans)
{
    List<float> result = new List<float>();
    foreach (float[] span in spans)
    {
        result.AddRange(span);
    }
    return result.ToArray();
}
```

- [ ] **Step 2: Run tests to verify they fail**

Run: `python Python/run_unity_tests.py --platform editmode --test-filter DesktopAI.Tests.Editor.TtsDiagnosticAnalyzerEditorTests`

Expected: FAIL because analyzer and persistence types do not exist yet.

Run: `python Python/run_unity_tests.py --platform editmode --test-filter DesktopAI.Tests.Editor.TtsDiagnosticBufferEditorTests`

Expected: FAIL because buffer / writer APIs are missing.

- [ ] **Step 3: Write minimal implementation**

```csharp
using System;
using UnityEngine;

namespace DesktopAI
{
    public readonly struct TtsDiagnosticMetrics
    {
        public TtsDiagnosticMetrics(
            float headRms,
            float tailRms,
            float tailPeak,
            float tailDoubleTapScore,
            int tailImpulseCount,
            bool shouldPersistArtifact)
        {
            HeadRms = headRms;
            TailRms = tailRms;
            TailPeak = tailPeak;
            TailDoubleTapScore = tailDoubleTapScore;
            TailImpulseCount = tailImpulseCount;
            ShouldPersistArtifact = shouldPersistArtifact;
        }

        public float HeadRms { get; }
        public float TailRms { get; }
        public float TailPeak { get; }
        public float TailDoubleTapScore { get; }
        public int TailImpulseCount { get; }
        public bool ShouldPersistArtifact { get; }
    }

    internal static class TtsDiagnosticAnalyzer
    {
        public static TtsDiagnosticMetrics AnalyzeSamples(float[] samples, int sampleRate, int channels)
        {
            int safeChannels = Mathf.Max(1, channels);
            int tailFrames = Mathf.Min(samples.Length / safeChannels, Mathf.RoundToInt(sampleRate * 0.08f));
            int tailOffset = Mathf.Max(0, (samples.Length / safeChannels) - tailFrames);
            float tailPeak = 0f;
            int tailImpulseCount = 0;
            bool inImpulse = false;
            double tailEnergy = 0.0;

            for (int frame = tailOffset; frame < tailOffset + tailFrames; frame++)
            {
                float sample = samples[frame * safeChannels];
                float magnitude = Mathf.Abs(sample);
                tailPeak = Mathf.Max(tailPeak, magnitude);
                tailEnergy += sample * sample;
                bool active = magnitude >= 0.018f;
                if (active && !inImpulse)
                {
                    tailImpulseCount++;
                }
                inImpulse = active;
            }

            float tailRms = tailFrames <= 0 ? 0f : Mathf.Sqrt((float)(tailEnergy / tailFrames));
            float tailDoubleTapScore = tailImpulseCount >= 2 && tailPeak >= 0.02f
                ? Mathf.Clamp01((tailRms * 12f) + (tailImpulseCount * 0.2f))
                : 0f;
            return new TtsDiagnosticMetrics(
                headRms: MeasureWindowRms(samples, 0, Mathf.RoundToInt(sampleRate * 0.04f), safeChannels),
                tailRms: tailRms,
                tailPeak: tailPeak,
                tailDoubleTapScore: tailDoubleTapScore,
                tailImpulseCount: tailImpulseCount,
                shouldPersistArtifact: tailDoubleTapScore >= 0.75f);
        }

        private static float MeasureWindowRms(float[] samples, int startFrame, int frameCount, int channels)
        {
            int safeChannels = Mathf.Max(1, channels);
            if (samples == null || samples.Length == 0 || frameCount <= 0)
            {
                return 0f;
            }

            int totalFrames = samples.Length / safeChannels;
            int clampedStart = Mathf.Clamp(startFrame, 0, totalFrames);
            int clampedEnd = Mathf.Clamp(clampedStart + frameCount, clampedStart, totalFrames);
            if (clampedEnd <= clampedStart)
            {
                return 0f;
            }

            double energy = 0.0;
            int countedFrames = 0;
            for (int frame = clampedStart; frame < clampedEnd; frame++)
            {
                float sample = samples[frame * safeChannels];
                energy += sample * sample;
                countedFrames++;
            }

            return countedFrames <= 0 ? 0f : Mathf.Sqrt((float)(energy / countedFrames));
        }
    }
}
```

```csharp
internal static class TtsDiagnosticBuffer
{
    private static readonly Dictionary<string, TtsDiagnosticRecord> Records = new Dictionary<string, TtsDiagnosticRecord>();
    private static string overrideStorageRoot = string.Empty;
    private static int artifactRetentionCap = 40;

    public static void RecordRawAudio(SpeechDiagnosticContext context, byte[] wavBytes, string contentType)
    {
        if (context == null || wavBytes == null || wavBytes.Length == 0)
        {
            return;
        }

        TtsDiagnosticRecord record = GetOrCreate(context, "raw_audio");
        record.ContentType = string.IsNullOrWhiteSpace(contentType) ? "audio/wav" : contentType.Trim();
        record.BackendRawAudio = wavBytes;
    }

    public static void RecordPreparedAudio(SpeechDiagnosticContext context, byte[] wavBytes, TtsDiagnosticMetrics metrics)
    {
        if (context == null || wavBytes == null || wavBytes.Length == 0)
        {
            return;
        }

        TtsDiagnosticRecord record = GetOrCreate(context, "prepared_audio");
        record.FrontendPreparedAudio = wavBytes;
        record.PreparedMetrics = metrics;
    }

    public static void RecordEvent(SpeechDiagnosticContext context, string eventType, string details)
    {
        if (context == null || string.IsNullOrWhiteSpace(eventType))
        {
            return;
        }

        TtsDiagnosticRecord record = GetOrCreate(context, eventType);
        record.Events.Add(string.IsNullOrWhiteSpace(details) ? eventType : $"{eventType}|{details}");
    }

    public static TtsDiagnosticRecord GetRecordForTests(string diagnosticId)
    {
        return Records.TryGetValue(diagnosticId, out TtsDiagnosticRecord record) ? record : null;
    }

    public static void PersistIfTriggered(SpeechDiagnosticContext context, string triggerReason)
    {
        if (context == null)
        {
            return;
        }

        TtsDiagnosticRecord record = GetOrCreate(context, triggerReason);
        record.TriggerReason = triggerReason;
        if (record.PreparedMetrics.ShouldPersistArtifact ||
            string.Equals(triggerReason, "fallback_to_text", StringComparison.Ordinal) ||
            string.Equals(triggerReason, "parse_failed", StringComparison.Ordinal))
        {
            new TtsDiagnosticArtifactWriter(GetStorageRoot(), artifactRetentionCap).TryWriteArtifact(record, out _);
        }
    }

    public static void PersistForTests(TtsDiagnosticRecord record)
    {
        Records[record.Context.DiagnosticId] = record;
        new TtsDiagnosticArtifactWriter(GetStorageRoot(), artifactRetentionCap).TryWriteArtifact(record, out _);
    }

    public static void OverrideStorageRootForTests(string root, int retentionCap)
    {
        overrideStorageRoot = root;
        artifactRetentionCap = retentionCap;
        Records.Clear();
        if (Directory.Exists(root))
        {
            Directory.Delete(root, true);
        }
        Directory.CreateDirectory(root);
    }

    private static TtsDiagnosticRecord GetOrCreate(SpeechDiagnosticContext context, string triggerReason)
    {
        if (!Records.TryGetValue(context.DiagnosticId, out TtsDiagnosticRecord record))
        {
            record = new TtsDiagnosticRecord(context, triggerReason);
            Records[context.DiagnosticId] = record;
        }

        return record;
    }

    private static string GetStorageRoot()
    {
        if (!string.IsNullOrWhiteSpace(overrideStorageRoot))
        {
            return overrideStorageRoot;
        }

        return Path.Combine(Application.dataPath, "..", "RuntimeDiagnostics", "tts-artifacts");
    }
}

internal sealed class TtsDiagnosticRecord
{
    public TtsDiagnosticRecord(SpeechDiagnosticContext context, string triggerReason)
    {
        Context = context;
        TriggerReason = triggerReason;
    }

    public SpeechDiagnosticContext Context { get; }
    public string TriggerReason { get; set; }
    public string ContentType { get; set; }
    public byte[] BackendRawAudio { get; set; }
    public byte[] FrontendPreparedAudio { get; set; }
    public TtsDiagnosticMetrics PreparedMetrics { get; set; }
    public List<string> Events { get; } = new List<string>();
}
```

```csharp
internal sealed class TtsDiagnosticArtifactWriter
{
    private readonly string rootDirectory;
    private readonly int retentionCap;

    public TtsDiagnosticArtifactWriter(string rootDirectory, int retentionCap)
    {
        this.rootDirectory = rootDirectory;
        this.retentionCap = Mathf.Max(1, retentionCap);
    }

    public bool TryWriteArtifact(TtsDiagnosticRecord record, out string artifactDirectory)
    {
        artifactDirectory = ResolveArtifactDirectory(record);
        Directory.CreateDirectory(artifactDirectory);
        File.WriteAllLines(Path.Combine(artifactDirectory, "manifest.json"), new[]
        {
            "{",
            $"  \"diagnosticId\": \"{record.Context.DiagnosticId}\",",
            $"  \"streamId\": \"{record.Context.StreamId}\",",
            $"  \"chunkIndex\": {record.Context.ChunkIndex},",
            $"  \"boundary\": \"{record.Context.BoundaryStyle}\",",
            $"  \"triggerReason\": \"{record.TriggerReason}\"",
            "}",
        });
        File.WriteAllLines(Path.Combine(artifactDirectory, "metrics.json"), new[]
        {
            "{",
            $"  \"tailRms\": {record.PreparedMetrics.TailRms:F6},",
            $"  \"tailPeak\": {record.PreparedMetrics.TailPeak:F6},",
            $"  \"tailDoubleTapScore\": {record.PreparedMetrics.TailDoubleTapScore:F6},",
            $"  \"tailImpulseCount\": {record.PreparedMetrics.TailImpulseCount}",
            "}",
        });
        File.WriteAllLines(Path.Combine(artifactDirectory, "events.log"), record.Events);
        File.WriteAllBytes(Path.Combine(artifactDirectory, "backend_raw.wav"), record.BackendRawAudio);
        File.WriteAllBytes(Path.Combine(artifactDirectory, "frontend_prepared.wav"), record.FrontendPreparedAudio);
        TrimOldArtifacts();
        return true;
    }

    private string ResolveArtifactDirectory(TtsDiagnosticRecord record)
    {
        Directory.CreateDirectory(rootDirectory);
        return Path.Combine(rootDirectory, record.Context.DiagnosticId);
    }

    private void TrimOldArtifacts()
    {
        DirectoryInfo directory = new DirectoryInfo(rootDirectory);
        DirectoryInfo[] children = directory.GetDirectories();
        Array.Sort(children, (left, right) => left.CreationTimeUtc.CompareTo(right.CreationTimeUtc));
        for (int index = 0; index < children.Length - retentionCap; index++)
        {
            children[index].Delete(true);
        }
    }
}
```

- [ ] **Step 4: Run tests to verify they pass**

Run: `python Python/run_unity_tests.py --platform editmode --test-filter DesktopAI.Tests.Editor.TtsDiagnosticAnalyzerEditorTests`

Expected: PASS with tail-anomaly and normal-tail tests green.

Run: `python Python/run_unity_tests.py --platform editmode --test-filter DesktopAI.Tests.Editor.TtsDiagnosticBufferEditorTests`

Expected: PASS with artifact persistence and retention-cap tests green.

- [ ] **Step 5: Commit**

```bash
git add Assets/Scripts/Core/TtsDiagnosticAnalyzer.cs Assets/Scripts/Core/TtsDiagnosticBuffer.cs Assets/Scripts/Core/TtsDiagnosticArtifactWriter.cs Assets/Tests/Editor/TtsDiagnosticAnalyzerEditorTests.cs Assets/Tests/Editor/TtsDiagnosticBufferEditorTests.cs
git commit -m "feat: add tts diagnostic analyzer and artifact persistence"
```

### Task 3: Integrate AudioManager Raw/Prepared Capture and Playback Events

**Files:**
- Modify: `Assets/Scripts/Core/AudioManager.cs`
- Modify: `Assets/Tests/Editor/AudioManagerEditorTests.cs`

- [ ] **Step 1: Write the failing tests**

```csharp
[Test]
public void CreateClipAsync_StoresRawAndPreparedAudioForDiagnosticContext()
{
    GameObject gameObject = new GameObject("AudioManagerEditorTests_Diagnostics");
    try
    {
        AudioManager audioManager = gameObject.AddComponent<AudioManager>();
        SpeechDiagnosticContext context = new SpeechDiagnosticContext(
            "diag-audio",
            "stream-audio",
            0,
            SpeechAudioBoundaryStyle.StreamEnd,
            "句尾样本。");
        byte[] wavBytes = BuildMonoPcm16Wav(CreateSentenceEndingSyllableSamples(32000), 32000);

        AudioClip clip = audioManager.CreateClipAsync(
            wavBytes,
            "audio/wav",
            SpeechAudioBoundaryStyle.StreamEnd,
            context).GetAwaiter().GetResult();

        Assert.NotNull(clip);
        TtsDiagnosticRecord record = TtsDiagnosticBuffer.GetRecordForTests("diag-audio");
        Assert.NotNull(record);
        Assert.NotNull(record.BackendRawAudio);
        Assert.NotNull(record.FrontendPreparedAudio);
        Assert.Greater(record.PreparedMetrics.TailRms, 0f);
    }
    finally
    {
        UnityEngine.Object.DestroyImmediate(gameObject);
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `python Python/run_unity_tests.py --platform editmode --test-filter DesktopAI.Tests.Editor.AudioManagerEditorTests`

Expected: FAIL because `AudioManager.CreateClipAsync` does not accept or use a diagnostic context yet.

- [ ] **Step 3: Write minimal implementation**

```csharp
public async Task<AudioClip> CreateClipAsync(
    byte[] audioData,
    string audioContentType,
    SpeechAudioBoundaryStyle boundaryStyle,
    SpeechDiagnosticContext diagnosticContext,
    CancellationToken cancellationToken = default)
{
    if (diagnosticContext != null && audioData != null && audioData.Length > 0)
    {
        TtsDiagnosticBuffer.RecordRawAudio(diagnosticContext, audioData, audioContentType);
    }

    ParsedWavData parsed = await ParseWavAsync(audioData, audioContentType, cancellationToken);
    if (parsed == null)
    {
        TtsDiagnosticBuffer.RecordEvent(diagnosticContext, "parse_failed", $"contentType={audioContentType}");
        TtsDiagnosticBuffer.PersistIfTriggered(diagnosticContext, "parse_failed");
        return null;
    }

    AudioClip clip = CreateAudioClip(parsed, boundaryStyle);
    byte[] preparedWav = BuildPcm16WavFromParsedData(parsed);
    TtsDiagnosticMetrics metrics = TtsDiagnosticAnalyzer.AnalyzeSamples(parsed.Samples, parsed.SampleRate, parsed.Channels);
    TtsDiagnosticBuffer.RecordPreparedAudio(diagnosticContext, preparedWav, metrics);
    if (metrics.ShouldPersistArtifact)
    {
        TtsDiagnosticBuffer.PersistIfTriggered(diagnosticContext, "boundary_anomaly");
    }

    return clip;
}

private static byte[] BuildPcm16WavFromParsedData(ParsedWavData parsed)
{
    using MemoryStream stream = new MemoryStream();
    using BinaryWriter writer = new BinaryWriter(stream);
    int bitsPerSample = 16;
    int blockAlign = parsed.Channels * (bitsPerSample / 8);
    int byteRate = parsed.SampleRate * blockAlign;
    int dataSize = parsed.FrameCount * blockAlign;

    writer.Write("RIFF".ToCharArray());
    writer.Write(36 + dataSize);
    writer.Write("WAVE".ToCharArray());
    writer.Write("fmt ".ToCharArray());
    writer.Write(16);
    writer.Write((short)1);
    writer.Write((short)parsed.Channels);
    writer.Write(parsed.SampleRate);
    writer.Write(byteRate);
    writer.Write((short)blockAlign);
    writer.Write((short)bitsPerSample);
    writer.Write("data".ToCharArray());
    writer.Write(dataSize);

    foreach (float sample in parsed.Samples)
    {
        writer.Write((short)Mathf.Clamp(Mathf.RoundToInt(sample * 32767f), short.MinValue, short.MaxValue));
    }

    return stream.ToArray();
}
```

```csharp
private void StartPlaybackWithRecovery(int activePlaybackVersion, AudioClip clip, SpeechDiagnosticContext diagnosticContext)
{
    try
    {
        audioSource.Play();
        TtsDiagnosticBuffer.RecordEvent(diagnosticContext, "play_started", $"clipLength={clip.length:F3}");
    }
    catch (Exception exception) when (RuntimeAudioRecovery.IsOutputDeviceInitializationFailure(exception))
    {
        string recoveryDetails = string.Empty;
        bool recovered = RuntimeAudioRecovery.TryRecoverOutputDevice("[AudioManager]", out recoveryDetails);
        TtsDiagnosticBuffer.RecordEvent(diagnosticContext, "output_recovery", $"recovered={recovered}; {recoveryDetails}");
        if (activePlaybackVersion != playbackVersion)
        {
            return;
        }

        EnsureOutputSourceReady();
        audioSource.clip = clip;
        audioSource.Play();
    }
}
```

- [ ] **Step 4: Run test to verify it passes**

Run: `python Python/run_unity_tests.py --platform editmode --test-filter DesktopAI.Tests.Editor.AudioManagerEditorTests`

Expected: PASS with the new diagnostic-capture test and existing fade / preservation tests still green.

- [ ] **Step 5: Commit**

```bash
git add Assets/Scripts/Core/AudioManager.cs Assets/Tests/Editor/AudioManagerEditorTests.cs
git commit -m "feat: capture tts diagnostics in audio manager"
```

### Task 4: Integrate Backend and Presenter Events

**Files:**
- Modify: `Assets/Scripts/Core/BackendClient.cs`
- Modify: `Assets/Scripts/Pet/TextSpeechPresenter.cs`
- Test: `Assets/Tests/Editor/TextSpeechPresenterDiagnosticsEditorTests.cs`

- [ ] **Step 1: Write the failing test**

```csharp
[Test]
public async Task PresentAsync_RecordsFallbackEventWhenClipCreationFails()
{
    GameObject gameObject = new GameObject("TextSpeechPresenterDiagnosticsEditorTests");
    try
    {
        AudioManager audioManager = gameObject.AddComponent<AudioManager>();
        TextSpeechPresenter presenter = gameObject.AddComponent<TextSpeechPresenter>();
        SpeechDiagnosticContext context = new SpeechDiagnosticContext(
            "diag-fallback",
            "stream-fallback",
            1,
            SpeechAudioBoundaryStyle.StreamMiddle,
            "无效音频。");

        await presenter.PresentAsync(new SpeechPresentationRequest(
            "无效音频。",
            audioData: new byte[] { 9, 9, 9 },
            audioContentType: "audio/wav",
            streamId: "stream-fallback",
            isStreamContinuation: true,
            isFinalStreamChunk: false,
            diagnosticContext: context));

        TtsDiagnosticRecord record = TtsDiagnosticBuffer.GetRecordForTests("diag-fallback");
        Assert.NotNull(record);
        Assert.True(record.Events.Exists(entry => entry.StartsWith("fallback_to_text|", StringComparison.Ordinal)));
    }
    finally
    {
        UnityEngine.Object.DestroyImmediate(gameObject);
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `python Python/run_unity_tests.py --platform editmode --test-filter DesktopAI.Tests.Editor.TextSpeechPresenterDiagnosticsEditorTests`

Expected: FAIL because presenter does not currently write fallback events into a shared diagnostic record.

- [ ] **Step 3: Write minimal implementation**

```csharp
float fallbackDuration = request != null && request.PreferredDurationSeconds.HasValue
    ? Mathf.Max(0.1f, request.PreferredDurationSeconds.Value)
    : EstimateDuration(displayText);
AudioClip clip = await audioManager.CreateClipAsync(
    request.AudioData,
    request.AudioContentType,
    request.AudioBoundaryStyle,
    request.DiagnosticContext,
    token);
if (clip == null)
{
    TtsDiagnosticBuffer.RecordEvent(
        request.DiagnosticContext,
        "fallback_to_text",
        $"boundary={request.AudioBoundaryStyle}; bytes={(request.AudioData != null ? request.AudioData.Length : 0)}");
    TtsDiagnosticBuffer.PersistIfTriggered(request.DiagnosticContext, "fallback_to_text");
    return new PreparedPresentation(
        new SpeechPresentationSession(
            displayText,
            fallbackDuration,
            SpeechPresentationMode.TextEstimate,
            lipSyncPayload: request.LipSyncPayload,
            lipSyncPayloadFormat: request.LipSyncPayloadFormat),
        null);
}
```

```csharp
private SpeechPresentationRequest BuildSpeechPresentationRequest(
    string displayResponse,
    TtsPayload ttsPayload,
    string streamId = null,
    bool isStreamContinuation = false,
    bool isFinalStreamChunk = true)
{
    string presentationText = BuildModeAwarePresentationText(displayResponse);
    SpeechDiagnosticContext diagnosticContext = BuildSpeechDiagnosticContext(
        presentationText,
        streamId,
        isStreamContinuation,
        isFinalStreamChunk);
    float? preferredDuration = ResolvePreferredDuration(ttsPayload != null ? ttsPayload.duration_seconds : 0f);
    if (ttsPayload == null || string.IsNullOrWhiteSpace(ttsPayload.audio_base64))
    {
        return SpeechPresentationRequest.FromText(
            presentationText,
            preferredDuration,
            streamId,
            isStreamContinuation,
            isFinalStreamChunk,
            diagnosticContext);
    }

    byte[] audioData = TryDecodeBase64Audio(ttsPayload.audio_base64);
    return new SpeechPresentationRequest(
        presentationText,
        audioData,
        ResolveAudioContentType(ttsPayload.audio_format),
        preferredDuration,
        ttsPayload.lip_sync,
        ttsPayload.lip_sync_format,
        streamId,
        isStreamContinuation,
        isFinalStreamChunk,
        diagnosticContext);
}
```

- [ ] **Step 4: Run test to verify it passes**

Run: `python Python/run_unity_tests.py --platform editmode --test-filter DesktopAI.Tests.Editor.TextSpeechPresenterDiagnosticsEditorTests`

Expected: PASS with the fallback-event test green.

Run: `python Python/run_unity_tests.py --platform editmode --test-filter DesktopAI.Tests.Editor.SpeechPresentationRequestEditorTests,DesktopAI.Tests.Editor.AudioManagerEditorTests`

Expected: PASS, confirming the request/context plumbing still works after presenter wiring.

- [ ] **Step 5: Commit**

```bash
git add Assets/Scripts/Core/BackendClient.cs Assets/Scripts/Pet/TextSpeechPresenter.cs Assets/Tests/Editor/TextSpeechPresenterDiagnosticsEditorTests.cs
git commit -m "feat: wire backend and presenter tts diagnostic events"
```

### Task 5: Add Python Fixture Verification and Full Regression Pass

**Files:**
- Create: `Python/test_tts_diagnostic_wave_fixtures.py`
- Modify: `Python/test_gptsovits_tts.py`

- [ ] **Step 1: Write the failing tests**

```python
import math
import unittest


def count_tail_impulses(samples, threshold=0.018):
    impulse_count = 0
    in_impulse = False
    for sample in samples:
        active = abs(sample) >= threshold
        if active and not in_impulse:
            impulse_count += 1
        in_impulse = active
    return impulse_count


class TtsDiagnosticWaveFixtureTests(unittest.TestCase):
    def test_sparse_double_tap_tail_has_two_impulses(self):
        samples = build_sparse_double_tap_tail_fixture()
        self.assertGreaterEqual(count_tail_impulses(samples[-96:]), 2)

    def test_normal_sentence_tail_has_single_decay(self):
        samples = build_normal_sentence_tail_fixture()
        self.assertLessEqual(count_tail_impulses(samples[-96:]), 1)
```

- [ ] **Step 2: Run tests to verify they fail**

Run: `python -m unittest Python.test_tts_diagnostic_wave_fixtures`

Expected: FAIL because the new fixture helpers and test module do not exist yet.

- [ ] **Step 3: Write minimal implementation**

```python
import math
import unittest


def build_sparse_double_tap_tail_fixture(sample_rate: int = 32000):
    lead = [0.22 * math.sin(2.0 * math.pi * 330.0 * i / sample_rate) for i in range(960)]
    release = [0.028 * math.sin(2.0 * math.pi * 260.0 * i / sample_rate) for i in range(224)]
    tap = [0.027 * math.sin(2.0 * math.pi * 5200.0 * i / sample_rate) for i in range(12)]
    return lead + release + tap + ([0.0] * 16) + tap


def build_normal_sentence_tail_fixture(sample_rate: int = 32000):
    lead = [0.22 * math.sin(2.0 * math.pi * 330.0 * i / sample_rate) for i in range(960)]
    release = [0.028 * math.sin(2.0 * math.pi * 260.0 * i / sample_rate) for i in range(224)]
    tail = [0.006 * math.sin(2.0 * math.pi * 240.0 * i / sample_rate) for i in range(48)]
    return lead + release + tail
```

- [ ] **Step 4: Run the complete regression pass**

Run: `python -m unittest Python.test_tts_diagnostic_wave_fixtures`

Expected: PASS

Run: `python -m unittest Python.test_gptsovits_tts`

Expected: PASS

Run: `python Python/test_cloud_runtime.py`

Expected: PASS

Run: `python Python/run_unity_tests.py --platform editmode --test-filter DesktopAI.Tests.Editor.TtsDiagnosticAnalyzerEditorTests,DesktopAI.Tests.Editor.TtsDiagnosticBufferEditorTests,DesktopAI.Tests.Editor.TextSpeechPresenterDiagnosticsEditorTests,DesktopAI.Tests.Editor.AudioManagerEditorTests,DesktopAI.Tests.Editor.SpeechPresentationRequestEditorTests`

Expected: PASS

- [ ] **Step 5: Commit**

```bash
git add Python/test_tts_diagnostic_wave_fixtures.py Python/test_gptsovits_tts.py
git commit -m "test: add tts diagnostic wave fixture regressions"
```

## Self-Review

### Spec coverage

- Diagnostic context across replies / chunks:
  - Covered by Task 1
- Raw audio + prepared audio + metrics capture:
  - Covered by Tasks 2 and 3
- Playback recovery / fallback event capture:
  - Covered by Tasks 3 and 4
- Artifact persistence and retention:
  - Covered by Task 2
- Python auxiliary verification:
  - Covered by Task 5

### Placeholder scan

- No `TODO`, `TBD`, or "handle appropriately" placeholders remain.
- Every task has explicit files, code snippets, commands, and expected outcomes.

### Type consistency

- Shared type names are consistent across tasks:
  - `SpeechDiagnosticContext`
  - `TtsDiagnosticAnalyzer`
  - `TtsDiagnosticBuffer`
  - `TtsDiagnosticArtifactWriter`
  - `DiagnosticContext`
