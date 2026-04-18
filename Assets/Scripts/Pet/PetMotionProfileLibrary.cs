using System;
using UnityEngine;

namespace DesktopAI
{
    [Serializable]
    public sealed class PetModeMotionProfile
    {
        [SerializeField] private string modeId = SessionModes.Chat;
        [SerializeField] private float speechGestureFrequency = 0.9f;
        [SerializeField] private float interactionResponseChance = 0.45f;
        [SerializeField] private float startCueChance = 0.9f;
        [SerializeField] private float midCueChance = 0.72f;
        [SerializeField] private float endCueChance = 0.9f;
        [SerializeField] private float gestureMinIntervalSeconds = 0.55f;
        [SerializeField] private float gestureMaxIntervalSeconds = 1.55f;
        [SerializeField] private float upperBodyGestureScale = 1f;
        [SerializeField] private float smileBias = 0f;
        [SerializeField] private float speechPulseStrength = 0.35f;
        [SerializeField] private PetOneShotType startReaction = PetOneShotType.Greet;
        [SerializeField] private PetOneShotType midReaction = PetOneShotType.Confirm;
        [SerializeField] private PetOneShotType endReaction = PetOneShotType.Success;
        [SerializeField] private PetOneShotType interactionReaction = PetOneShotType.Greet;

        public string ModeId => SessionModes.Normalize(modeId);
        public float SpeechGestureFrequency => Mathf.Clamp(speechGestureFrequency, 0.08f, 4f);
        public float InteractionResponseChance => Mathf.Clamp01(interactionResponseChance);
        public float StartCueChance => Mathf.Clamp01(startCueChance);
        public float MidCueChance => Mathf.Clamp01(midCueChance);
        public float EndCueChance => Mathf.Clamp01(endCueChance);
        public float GestureMinIntervalSeconds => Mathf.Clamp(gestureMinIntervalSeconds, 0.15f, 3.2f);
        public float GestureMaxIntervalSeconds => Mathf.Max(GestureMinIntervalSeconds, Mathf.Clamp(gestureMaxIntervalSeconds, 0.2f, 6f));
        public float UpperBodyGestureScale => Mathf.Clamp(upperBodyGestureScale, 0.45f, 2f);
        public float SmileBias => Mathf.Clamp(smileBias, -8f, 14f);
        public float SpeechPulseStrength => Mathf.Clamp(speechPulseStrength, 0.05f, 1.2f);
        public PetOneShotType StartReaction => startReaction;
        public PetOneShotType MidReaction => midReaction;
        public PetOneShotType EndReaction => endReaction;
        public PetOneShotType InteractionReaction => interactionReaction;

        public void ApplyDefaults(string targetMode)
        {
            modeId = SessionModes.Normalize(targetMode);
            switch (modeId)
            {
                case SessionModes.Companion:
                    speechGestureFrequency = 1.7f;
                    interactionResponseChance = 0.95f;
                    startCueChance = 1f;
                    midCueChance = 0.93f;
                    endCueChance = 0.95f;
                    gestureMinIntervalSeconds = 0.42f;
                    gestureMaxIntervalSeconds = 0.95f;
                    upperBodyGestureScale = 1.55f;
                    smileBias = 10f;
                    speechPulseStrength = 0.72f;
                    startReaction = PetOneShotType.Greet;
                    midReaction = PetOneShotType.Success;
                    endReaction = PetOneShotType.Confirm;
                    interactionReaction = PetOneShotType.Greet;
                    return;
                case SessionModes.Coding:
                    speechGestureFrequency = 0.75f;
                    interactionResponseChance = 0.58f;
                    startCueChance = 0.82f;
                    midCueChance = 0.58f;
                    endCueChance = 0.86f;
                    gestureMinIntervalSeconds = 0.9f;
                    gestureMaxIntervalSeconds = 1.9f;
                    upperBodyGestureScale = 0.92f;
                    smileBias = 1.2f;
                    speechPulseStrength = 0.34f;
                    startReaction = PetOneShotType.Confirm;
                    midReaction = PetOneShotType.Confirm;
                    endReaction = PetOneShotType.Success;
                    interactionReaction = PetOneShotType.Confirm;
                    return;
                default:
                    speechGestureFrequency = 1.15f;
                    interactionResponseChance = 0.76f;
                    startCueChance = 0.94f;
                    midCueChance = 0.75f;
                    endCueChance = 0.92f;
                    gestureMinIntervalSeconds = 0.62f;
                    gestureMaxIntervalSeconds = 1.3f;
                    upperBodyGestureScale = 1.22f;
                    smileBias = 5.2f;
                    speechPulseStrength = 0.52f;
                    startReaction = PetOneShotType.Greet;
                    midReaction = PetOneShotType.Confirm;
                    endReaction = PetOneShotType.Success;
                    interactionReaction = PetOneShotType.Greet;
                    return;
            }
        }
    }

    [CreateAssetMenu(menuName = "DesktopAI/Pet Motion Profile Library", fileName = "PetMotionProfiles")]
    public sealed class PetMotionProfileLibrary : ScriptableObject
    {
        [SerializeField] private PetModeMotionProfile companionProfile = new PetModeMotionProfile();
        [SerializeField] private PetModeMotionProfile chatProfile = new PetModeMotionProfile();
        [SerializeField] private PetModeMotionProfile codingProfile = new PetModeMotionProfile();

        public static PetMotionProfileLibrary CreateDefault()
        {
            PetMotionProfileLibrary instance = CreateInstance<PetMotionProfileLibrary>();
            instance.ResetToDefaults();
            return instance;
        }

        public PetModeMotionProfile Resolve(string mode)
        {
            string normalized = SessionModes.Normalize(mode);
            EnsureProfileDefaults();
            return normalized switch
            {
                SessionModes.Companion => companionProfile ?? chatProfile,
                SessionModes.Coding => codingProfile ?? chatProfile,
                _ => chatProfile,
            };
        }

        public void ResetToDefaults()
        {
            companionProfile ??= new PetModeMotionProfile();
            chatProfile ??= new PetModeMotionProfile();
            codingProfile ??= new PetModeMotionProfile();
            companionProfile.ApplyDefaults(SessionModes.Companion);
            chatProfile.ApplyDefaults(SessionModes.Chat);
            codingProfile.ApplyDefaults(SessionModes.Coding);
        }

        private void OnEnable()
        {
            EnsureProfileDefaults();
        }

        private void OnValidate()
        {
            EnsureProfileDefaults();
        }

        private void EnsureProfileDefaults()
        {
            if (chatProfile == null)
            {
                chatProfile = new PetModeMotionProfile();
                chatProfile.ApplyDefaults(SessionModes.Chat);
            }
            else if (!string.Equals(chatProfile.ModeId, SessionModes.Chat, StringComparison.OrdinalIgnoreCase))
            {
                chatProfile.ApplyDefaults(SessionModes.Chat);
            }

            if (companionProfile == null)
            {
                companionProfile = new PetModeMotionProfile();
                companionProfile.ApplyDefaults(SessionModes.Companion);
            }
            else if (!string.Equals(companionProfile.ModeId, SessionModes.Companion, StringComparison.OrdinalIgnoreCase))
            {
                companionProfile.ApplyDefaults(SessionModes.Companion);
            }

            if (codingProfile == null)
            {
                codingProfile = new PetModeMotionProfile();
                codingProfile.ApplyDefaults(SessionModes.Coding);
            }
            else if (!string.Equals(codingProfile.ModeId, SessionModes.Coding, StringComparison.OrdinalIgnoreCase))
            {
                codingProfile.ApplyDefaults(SessionModes.Coding);
            }
        }
    }
}
