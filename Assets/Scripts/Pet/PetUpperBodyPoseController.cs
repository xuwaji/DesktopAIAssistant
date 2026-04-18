using System;
using UnityEngine;

namespace DesktopAI
{
    [DefaultExecutionOrder(120)]
    public class PetUpperBodyPoseController : MonoBehaviour
    {
        [Header("References")]
        [SerializeField] private Animator animator;
        [SerializeField] private LipSync lipSync;
        [SerializeField] private Transform spineBone;
        [SerializeField] private Transform chestBone;
        [SerializeField] private Transform neckBone;
        [SerializeField] private Transform headBone;
        [SerializeField] private Transform leftUpperArmBone;
        [SerializeField] private Transform rightUpperArmBone;
        [SerializeField] private Transform leftLowerArmBone;
        [SerializeField] private Transform rightLowerArmBone;
        [SerializeField] private Transform leftHandBone;
        [SerializeField] private Transform rightHandBone;

        [Header("Motion")]
        [SerializeField] private float motionBlendSpeed = 6f;
        [SerializeField] private float blinkIntervalMin = 2.8f;
        [SerializeField] private float blinkIntervalMax = 5.2f;

        private PetBehaviorState currentState = PetBehaviorState.Idle;
        private PetOneShotType currentReaction = PetOneShotType.None;
        private float reactionWeight;
        private float reactionDuration = 0.9f;
        private float reactionStartedAt = -10f;
        private float targetSmileWeight = 8f;
        private float currentSmileWeight;
        private float nextBlinkTime;
        private float profileGestureScale = 1f;
        private float profileSmileBias;
        private float speechPulseWeight;

        private Quaternion spineOffset = Quaternion.identity;
        private Quaternion chestOffset = Quaternion.identity;
        private Quaternion neckOffset = Quaternion.identity;
        private Quaternion headOffset = Quaternion.identity;
        private Quaternion leftUpperArmOffset = Quaternion.identity;
        private Quaternion rightUpperArmOffset = Quaternion.identity;
        private Quaternion leftLowerArmOffset = Quaternion.identity;
        private Quaternion rightLowerArmOffset = Quaternion.identity;
        private Quaternion leftHandOffset = Quaternion.identity;
        private Quaternion rightHandOffset = Quaternion.identity;

        private void Awake()
        {
            ResolveReferences();
            ScheduleNextBlink();
        }

        public void SetBehaviorState(PetBehaviorState state)
        {
            currentState = state;
        }

        public void PlayReaction(PetOneShotType reactionType, float duration)
        {
            currentReaction = reactionType;
            reactionDuration = Mathf.Clamp(duration, 0.35f, 1.8f);
            reactionStartedAt = Time.unscaledTime;
            reactionWeight = 1f;
        }

        public void ApplyMotionProfile(PetModeMotionProfile profile)
        {
            if (profile == null)
            {
                profileGestureScale = 1f;
                profileSmileBias = 0f;
                return;
            }

            profileGestureScale = profile.UpperBodyGestureScale;
            profileSmileBias = profile.SmileBias;
        }

        public void TriggerSpeechPulse(float strength)
        {
            speechPulseWeight = Mathf.Clamp(speechPulseWeight + Mathf.Max(0f, strength), 0f, 1.8f);
        }

        private void LateUpdate()
        {
            if (headBone == null && chestBone == null && spineBone == null)
            {
                return;
            }

            speechPulseWeight = Mathf.MoveTowards(speechPulseWeight, 0f, Time.unscaledDeltaTime * 1.8f);
            UpdateBlinking();
            UpdateReactionWeight();
            ApplyPose();
            UpdateExpression();
        }

        private void ResolveReferences()
        {
            if (animator == null)
            {
                animator = GetComponent<Animator>() ?? GetComponentInChildren<Animator>(true);
            }

            if (lipSync == null)
            {
                lipSync = GetComponent<LipSync>() ?? GetComponentInChildren<LipSync>(true);
            }

            if (animator != null && animator.isHuman)
            {
                spineBone = animator.GetBoneTransform(HumanBodyBones.Spine);
                chestBone = animator.GetBoneTransform(HumanBodyBones.UpperChest) ??
                            animator.GetBoneTransform(HumanBodyBones.Chest);
                neckBone = animator.GetBoneTransform(HumanBodyBones.Neck);
                headBone = animator.GetBoneTransform(HumanBodyBones.Head);
                leftUpperArmBone = animator.GetBoneTransform(HumanBodyBones.LeftUpperArm);
                rightUpperArmBone = animator.GetBoneTransform(HumanBodyBones.RightUpperArm);
                leftLowerArmBone = animator.GetBoneTransform(HumanBodyBones.LeftLowerArm);
                rightLowerArmBone = animator.GetBoneTransform(HumanBodyBones.RightLowerArm);
                leftHandBone = animator.GetBoneTransform(HumanBodyBones.LeftHand);
                rightHandBone = animator.GetBoneTransform(HumanBodyBones.RightHand);
            }

            spineBone = spineBone ?? FindBone("joint_Spine", "Spine");
            chestBone = chestBone ?? FindBone("joint_UpperChest", "UpperChest", "joint_Chest", "Chest");
            neckBone = neckBone ?? FindBone("joint_Neck", "Neck");
            headBone = headBone ?? FindBone("joint_Head", "Head");
            leftUpperArmBone = leftUpperArmBone ?? FindBone("joint_LeftUpperArm", "LeftUpperArm", "Left Arm", "Upper Arm_L");
            rightUpperArmBone = rightUpperArmBone ?? FindBone("joint_RightUpperArm", "RightUpperArm", "Right Arm", "Upper Arm_R");
            leftLowerArmBone = leftLowerArmBone ?? FindBone("joint_LeftLowerArm", "LeftLowerArm", "Left Elbow", "Lower Arm_L");
            rightLowerArmBone = rightLowerArmBone ?? FindBone("joint_RightLowerArm", "RightLowerArm", "Right Elbow", "Lower Arm_R");
            leftHandBone = leftHandBone ?? FindBone("joint_LeftHand", "LeftHand", "Left Wrist", "Hand_L");
            rightHandBone = rightHandBone ?? FindBone("joint_RightHand", "RightHand", "Right Wrist", "Hand_R");
        }

        private Transform FindBone(params string[] names)
        {
            foreach (Transform candidate in GetComponentsInChildren<Transform>(true))
            {
                foreach (string name in names)
                {
                    if (candidate.name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return candidate;
                    }
                }
            }

            return null;
        }

        private void UpdateBlinking()
        {
            if (Time.unscaledTime < nextBlinkTime)
            {
                return;
            }

            lipSync?.Blink();
            ScheduleNextBlink();
        }

        private void ScheduleNextBlink()
        {
            nextBlinkTime = Time.unscaledTime + UnityEngine.Random.Range(blinkIntervalMin, blinkIntervalMax);
        }

        private void UpdateReactionWeight()
        {
            if (currentReaction == PetOneShotType.None)
            {
                reactionWeight = Mathf.MoveTowards(reactionWeight, 0f, Time.unscaledDeltaTime * 4f);
                return;
            }

            float elapsed = Mathf.Max(0f, Time.unscaledTime - reactionStartedAt);
            float normalized = reactionDuration > 0.001f ? elapsed / reactionDuration : 1f;
            reactionWeight = 1f - Mathf.Clamp01(normalized);

            if (normalized >= 1f)
            {
                currentReaction = PetOneShotType.None;
                reactionWeight = 0f;
            }
        }

        private void ApplyPose()
        {
            float time = Time.unscaledTime;
            float sway = Mathf.Sin(time * 0.9f);
            float breath = Mathf.Sin(time * 1.2f);
            float dynamicGestureScale = Mathf.Max(0.35f, profileGestureScale + (speechPulseWeight * 0.45f));
            float gesture = Mathf.Sin(time * (2.2f + (dynamicGestureScale * 0.5f)));

            Vector3 spineEuler = new Vector3(breath * 0.35f, sway * 0.4f, sway * 0.25f);
            Vector3 chestEuler = new Vector3(breath * 0.8f, sway * 0.7f, sway * 0.35f);
            Vector3 neckEuler = Vector3.zero;
            Vector3 headEuler = new Vector3(0f, sway * 1.1f, breath * 0.35f);
            Vector3 leftUpperArmEuler = new Vector3(2f, 0f, -3f);
            Vector3 rightUpperArmEuler = new Vector3(2f, 0f, 3f);
            Vector3 leftLowerArmEuler = new Vector3(0f, 0f, -4f);
            Vector3 rightLowerArmEuler = new Vector3(0f, 0f, 4f);
            Vector3 leftHandEuler = Vector3.zero;
            Vector3 rightHandEuler = Vector3.zero;

            switch (currentState)
            {
                case PetBehaviorState.HoverAttention:
                    chestEuler += new Vector3(-0.55f, 0.48f, 0f);
                    headEuler += new Vector3(-0.2f, 0.65f, -0.28f);
                    targetSmileWeight = 16f;
                    break;
                case PetBehaviorState.Listening:
                    spineEuler += new Vector3(-1.6f, 0f, 0f);
                    chestEuler += new Vector3(-3.2f, 0f, 0f);
                    headEuler += new Vector3(1.4f, 0.4f, -1.5f);
                    rightUpperArmEuler += new Vector3(-2.5f, 0f, 8f);
                    rightLowerArmEuler += new Vector3(0f, 0f, 12f);
                    targetSmileWeight = 10f;
                    break;
                case PetBehaviorState.Thinking:
                    chestEuler += new Vector3(-0.8f, 0f, -1f);
                    neckEuler += new Vector3(0f, 0f, -1.6f);
                    headEuler += new Vector3(0.6f, -0.8f, -4f);
                    rightUpperArmEuler += new Vector3(-4f, 2f, 10f);
                    rightLowerArmEuler += new Vector3(0f, 0f, 14f);
                    rightHandEuler += new Vector3(0f, 0f, 6f);
                    targetSmileWeight = 5f;
                    break;
                case PetBehaviorState.TalkingPlaceholder:
                    chestEuler += new Vector3(-0.3f + gesture * 0.45f * dynamicGestureScale, gesture * 1.1f * dynamicGestureScale, 0f);
                    headEuler += new Vector3(gesture * 0.25f * dynamicGestureScale, gesture * 1.5f * dynamicGestureScale, 0f);
                    rightUpperArmEuler += new Vector3(-4f, 0f, 8f + gesture * 4f * dynamicGestureScale);
                    rightLowerArmEuler += new Vector3(0f, 0f, 14f + gesture * 8f * dynamicGestureScale);
                    leftUpperArmEuler += new Vector3(-1f, 0f, -2f - gesture * 2f * dynamicGestureScale);
                    leftLowerArmEuler += new Vector3(0f, 0f, -5f - gesture * 2.5f * dynamicGestureScale);
                    rightHandEuler += new Vector3(0f, 0f, gesture * 4f * dynamicGestureScale);
                    targetSmileWeight = 12f + profileSmileBias;
                    break;
                default:
                    targetSmileWeight = 8f + (profileSmileBias * 0.55f);
                    break;
            }

            if (reactionWeight > 0.001f)
            {
                ApplyReactionOverlay(
                    ref spineEuler,
                    ref chestEuler,
                    ref headEuler,
                    ref leftUpperArmEuler,
                    ref rightUpperArmEuler,
                    ref leftLowerArmEuler,
                    ref rightLowerArmEuler,
                    ref leftHandEuler,
                    ref rightHandEuler);
            }

            float blend = 1f - Mathf.Exp(-motionBlendSpeed * Time.unscaledDeltaTime);
            ApplyBoneOffset(spineBone, ref spineOffset, Quaternion.Euler(spineEuler), blend * 0.65f);
            ApplyBoneOffset(chestBone, ref chestOffset, Quaternion.Euler(chestEuler), blend * 0.8f);
            ApplyBoneOffset(neckBone, ref neckOffset, Quaternion.Euler(neckEuler), blend * 0.9f);
            ApplyBoneOffset(headBone, ref headOffset, Quaternion.Euler(headEuler), blend);
            ApplyBoneOffset(leftUpperArmBone, ref leftUpperArmOffset, Quaternion.Euler(leftUpperArmEuler), blend * 0.9f);
            ApplyBoneOffset(rightUpperArmBone, ref rightUpperArmOffset, Quaternion.Euler(rightUpperArmEuler), blend * 0.9f);
            ApplyBoneOffset(leftLowerArmBone, ref leftLowerArmOffset, Quaternion.Euler(leftLowerArmEuler), blend * 0.95f);
            ApplyBoneOffset(rightLowerArmBone, ref rightLowerArmOffset, Quaternion.Euler(rightLowerArmEuler), blend * 0.95f);
            ApplyBoneOffset(leftHandBone, ref leftHandOffset, Quaternion.Euler(leftHandEuler), blend);
            ApplyBoneOffset(rightHandBone, ref rightHandOffset, Quaternion.Euler(rightHandEuler), blend);
        }

        private void ApplyReactionOverlay(
            ref Vector3 spineEuler,
            ref Vector3 chestEuler,
            ref Vector3 headEuler,
            ref Vector3 leftUpperArmEuler,
            ref Vector3 rightUpperArmEuler,
            ref Vector3 leftLowerArmEuler,
            ref Vector3 rightLowerArmEuler,
            ref Vector3 leftHandEuler,
            ref Vector3 rightHandEuler)
        {
            float pulse = Mathf.Sin((Time.unscaledTime - reactionStartedAt) * 7.2f);
            float weight = reactionWeight;

            switch (currentReaction)
            {
                case PetOneShotType.Greet:
                    chestEuler += new Vector3(-0.5f, 0.7f, 0f) * weight;
                    headEuler += new Vector3(0f, 1.2f, -0.8f) * weight;
                    rightUpperArmEuler += new Vector3(-4f, 0f, 12f + pulse * 3f) * weight;
                    rightLowerArmEuler += new Vector3(0f, 0f, 18f + pulse * 6f) * weight;
                    rightHandEuler += new Vector3(0f, 0f, pulse * 6f) * weight;
                    targetSmileWeight = Mathf.Max(targetSmileWeight, 18f);
                    break;
                case PetOneShotType.Confirm:
                    chestEuler += new Vector3(0.9f + pulse * 0.5f, 0f, 0f) * weight;
                    headEuler += new Vector3(2.6f + pulse, 0f, 0f) * weight;
                    targetSmileWeight = Mathf.Max(targetSmileWeight, 12f);
                    break;
                case PetOneShotType.Success:
                    chestEuler += new Vector3(-1f, 0f, 0f) * weight;
                    leftUpperArmEuler += new Vector3(-3f, 0f, -7f) * weight;
                    rightUpperArmEuler += new Vector3(-3f, 0f, 7f) * weight;
                    leftLowerArmEuler += new Vector3(0f, 0f, -8f) * weight;
                    rightLowerArmEuler += new Vector3(0f, 0f, 8f) * weight;
                    targetSmileWeight = Mathf.Max(targetSmileWeight, 20f);
                    break;
                case PetOneShotType.Error:
                    spineEuler += new Vector3(0.7f, 0f, 0f) * weight;
                    chestEuler += new Vector3(0.8f, -1f, 0f) * weight;
                    headEuler += new Vector3(0f, pulse * 3.8f, -1.6f) * weight;
                    rightUpperArmEuler += new Vector3(-1.5f, 0f, 7f) * weight;
                    rightLowerArmEuler += new Vector3(0f, 0f, 10f) * weight;
                    targetSmileWeight = Mathf.Min(targetSmileWeight, 3f);
                    break;
            }
        }

        private void UpdateExpression()
        {
            currentSmileWeight = Mathf.Lerp(currentSmileWeight, targetSmileWeight, 1f - Mathf.Exp(-5f * Time.unscaledDeltaTime));
            lipSync?.SetSmileWeight(currentSmileWeight);
        }

        private void ApplyBoneOffset(Transform bone, ref Quaternion appliedOffset, Quaternion targetOffset, float blend)
        {
            if (bone == null)
            {
                appliedOffset = Quaternion.identity;
                return;
            }

            Quaternion animationPose = bone.localRotation * Quaternion.Inverse(appliedOffset);
            appliedOffset = Quaternion.Slerp(appliedOffset, targetOffset, Mathf.Clamp01(blend));
            bone.localRotation = animationPose * appliedOffset;
        }

        private void OnDisable()
        {
            RestoreBone(spineBone, ref spineOffset);
            RestoreBone(chestBone, ref chestOffset);
            RestoreBone(neckBone, ref neckOffset);
            RestoreBone(headBone, ref headOffset);
            RestoreBone(leftUpperArmBone, ref leftUpperArmOffset);
            RestoreBone(rightUpperArmBone, ref rightUpperArmOffset);
            RestoreBone(leftLowerArmBone, ref leftLowerArmOffset);
            RestoreBone(rightLowerArmBone, ref rightLowerArmOffset);
            RestoreBone(leftHandBone, ref leftHandOffset);
            RestoreBone(rightHandBone, ref rightHandOffset);
            lipSync?.SetSmileWeight(0f);
        }

        private void RestoreBone(Transform bone, ref Quaternion appliedOffset)
        {
            if (bone != null)
            {
                bone.localRotation *= Quaternion.Inverse(appliedOffset);
            }

            appliedOffset = Quaternion.identity;
        }
    }
}
