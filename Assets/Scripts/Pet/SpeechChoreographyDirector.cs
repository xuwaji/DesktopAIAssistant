using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace DesktopAI
{
    public enum SpeechCueType
    {
        Start = 0,
        Mid = 1,
        End = 2,
    }

    public enum PetInteractionCue
    {
        Hover = 0,
        Click = 1,
        DoubleClick = 2,
        Voice = 3,
    }

    public readonly struct SpeechCue
    {
        public SpeechCue(SpeechCueType type, float timeSeconds)
        {
            Type = type;
            TimeSeconds = Mathf.Max(0f, timeSeconds);
        }

        public SpeechCueType Type { get; }
        public float TimeSeconds { get; }
    }

    public sealed class SpeechChoreographyDirector : MonoBehaviour
    {
        [SerializeField] private PetMotionProfileLibrary motionProfileLibrary;
        [SerializeField] private PetBehaviorController behaviorController;
        [SerializeField] private PetUpperBodyPoseController upperBodyPoseController;

        private Coroutine speechCueRoutine;
        private string currentMode = SessionModes.Chat;

        public void Bind(PetBehaviorController behavior, PetUpperBodyPoseController upperBody, PetMotionProfileLibrary profiles = null)
        {
            behaviorController = behavior;
            upperBodyPoseController = upperBody;
            if (profiles != null)
            {
                motionProfileLibrary = profiles;
            }
        }

        public void SetMode(string mode)
        {
            currentMode = SessionModes.Normalize(mode);
            PetModeMotionProfile profile = ResolveModeProfile(currentMode);
            upperBodyPoseController?.ApplyMotionProfile(profile);
        }

        public void OnSpeechStarted(SpeechPresentationSession session, string mode)
        {
            currentMode = SessionModes.Normalize(mode);
            PetModeMotionProfile profile = ResolveModeProfile(currentMode);
            upperBodyPoseController?.ApplyMotionProfile(profile);

            if (speechCueRoutine != null)
            {
                StopCoroutine(speechCueRoutine);
            }

            float duration = session != null ? session.DurationSeconds : 2.4f;
            int seed = Mathf.Abs((Time.frameCount * 31) + (int)(duration * 100f));
            IReadOnlyList<SpeechCue> timeline = BuildCueTimeline(profile, duration, seed);
            speechCueRoutine = StartCoroutine(PlayCueTimeline(timeline, profile));
        }

        public void OnSpeechFinished()
        {
            if (speechCueRoutine != null)
            {
                StopCoroutine(speechCueRoutine);
                speechCueRoutine = null;
            }

            PetModeMotionProfile profile = ResolveModeProfile(currentMode);
            upperBodyPoseController?.ApplyMotionProfile(profile);
        }

        public void NotifyInteraction(PetInteractionCue cue, string mode)
        {
            currentMode = SessionModes.Normalize(mode);
            PetModeMotionProfile profile = ResolveModeProfile(currentMode);
            upperBodyPoseController?.ApplyMotionProfile(profile);

            float responseChance = profile.InteractionResponseChance;
            switch (cue)
            {
                case PetInteractionCue.DoubleClick:
                    responseChance = Mathf.Clamp01(responseChance + 0.18f);
                    break;
                case PetInteractionCue.Hover:
                    responseChance *= 0.22f;
                    break;
                case PetInteractionCue.Voice:
                    responseChance = Mathf.Clamp01(responseChance + 0.08f);
                    break;
            }

            if (UnityEngine.Random.value <= responseChance)
            {
                if (cue == PetInteractionCue.Hover)
                {
                    // Hover keeps the pet lively but avoids sharp one-shot arm snaps.
                    upperBodyPoseController?.TriggerSpeechPulse(profile.SpeechPulseStrength * 0.18f);
                    return;
                }

                behaviorController?.PlayOneShot(profile.InteractionReaction, interruptPersistentState: false);
                upperBodyPoseController?.TriggerSpeechPulse(profile.SpeechPulseStrength * 0.6f);
            }
        }

        public static IReadOnlyList<SpeechCue> BuildCueTimeline(PetModeMotionProfile profile, float durationSeconds, int seed)
        {
            float safeDuration = Mathf.Clamp(durationSeconds, 0.6f, 30f);
            List<SpeechCue> cues = new List<SpeechCue>
            {
                new SpeechCue(SpeechCueType.Start, 0f),
            };

            if (profile != null && safeDuration > 1.1f)
            {
                System.Random random = new System.Random(seed);
                float minInterval = profile.GestureMinIntervalSeconds;
                float maxInterval = profile.GestureMaxIntervalSeconds;
                float frequencyInterval = 1f / Mathf.Max(0.05f, profile.SpeechGestureFrequency);
                float baseInterval = Mathf.Clamp(frequencyInterval, minInterval, maxInterval);

                float cursor = Mathf.Min(0.26f, safeDuration * 0.22f);
                float limit = Mathf.Max(cursor, safeDuration - 0.32f);
                while (cursor < limit)
                {
                    float jitter = (float)(random.NextDouble() * 0.44f) - 0.22f;
                    float next = cursor + Mathf.Clamp(baseInterval + jitter, minInterval, maxInterval);
                    if (next >= safeDuration - 0.2f)
                    {
                        break;
                    }

                    cues.Add(new SpeechCue(SpeechCueType.Mid, next));
                    cursor = next;
                }
            }

            cues.Add(new SpeechCue(SpeechCueType.End, Mathf.Max(0f, safeDuration - 0.06f)));
            cues.Sort((left, right) => left.TimeSeconds.CompareTo(right.TimeSeconds));
            return cues;
        }

        private IEnumerator PlayCueTimeline(IReadOnlyList<SpeechCue> timeline, PetModeMotionProfile profile)
        {
            if (timeline == null || profile == null)
            {
                speechCueRoutine = null;
                yield break;
            }

            float startedAt = Time.unscaledTime;
            for (int index = 0; index < timeline.Count; index++)
            {
                SpeechCue cue = timeline[index];
                while (Time.unscaledTime - startedAt < cue.TimeSeconds)
                {
                    yield return null;
                }

                DispatchCue(cue.Type, profile);
            }

            speechCueRoutine = null;
        }

        private void DispatchCue(SpeechCueType cueType, PetModeMotionProfile profile)
        {
            float chance;
            PetOneShotType reaction;
            switch (cueType)
            {
                case SpeechCueType.Start:
                    chance = profile.StartCueChance;
                    reaction = profile.StartReaction;
                    break;
                case SpeechCueType.End:
                    chance = profile.EndCueChance;
                    reaction = profile.EndReaction;
                    break;
                default:
                    chance = profile.MidCueChance;
                    reaction = profile.MidReaction;
                    break;
            }

            if (UnityEngine.Random.value <= chance)
            {
                behaviorController?.PlayOneShot(reaction, interruptPersistentState: false);
                upperBodyPoseController?.TriggerSpeechPulse(profile.SpeechPulseStrength);
            }
        }

        private PetModeMotionProfile ResolveModeProfile(string mode)
        {
            if (motionProfileLibrary == null)
            {
                motionProfileLibrary = PetMotionProfileLibrary.CreateDefault();
            }

            return motionProfileLibrary.Resolve(mode);
        }
    }
}
