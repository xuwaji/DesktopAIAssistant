using System;
using System.Collections;
using System.Reflection;
using UnityEngine;
using Random = UnityEngine.Random;

namespace DesktopAI
{
    public class PetBehaviorController : MonoBehaviour
    {
        [SerializeField] private Animator animator;
        [SerializeField] private LookAtTargetController lookAtTargetController;
        [SerializeField] private PetUpperBodyPoseController upperBodyPoseController;
        [SerializeField] private string animatorControllerResourcePath = PetAnimationStateNames.AnimatorControllerResourcePath;
        [SerializeField] private float crossFadeDuration = 0.25f;
        [SerializeField] private float idleMinDuration = 7f;
        [SerializeField] private float idleMaxDuration = 11f;
        [SerializeField] private float passiveCursorWeight = 0.12f;
        [SerializeField] private float hoverCursorWeight = 0.26f;
        [SerializeField] private float listeningCursorWeight = 0.34f;
        [SerializeField] private float thinkingCursorWeight = 0.18f;
        [SerializeField] private float talkingCursorWeight = 0.1f;
        [SerializeField] private bool disableMmdPhysics = true;

        private static readonly int StateParam = Animator.StringToHash("State");
        private static readonly int IdleVariantParam = Animator.StringToHash("IdleVariant");
        private static readonly int HasFocusParam = Animator.StringToHash("HasFocus");

        private PetOneShotType queuedOneShot = PetOneShotType.None;
        private Coroutine oneShotRoutine;
        private Coroutine talkingRoutine;
        private bool hoverActive;
        private bool listeningActive;
        private bool thinkingActive;
        private bool talkingActive;
        private int currentIdleIndex = -1;
        private string currentAnimatorState = string.Empty;
        private float nextIdleSwapTime;
        private bool missingControllerLogged;

        public bool IsBusy => oneShotRoutine != null || listeningActive || thinkingActive || talkingActive;

        private void Awake()
        {
            ResolveReferences();
            DisableLegacyControllers();
            DisableUnstableModelPhysics();
            EnsureAnimatorController();
            idleMinDuration = Mathf.Max(idleMinDuration, 7f);
            idleMaxDuration = Mathf.Max(idleMaxDuration, idleMinDuration + 2f);

            if (animator != null)
            {
                animator.applyRootMotion = false;
            }

            SelectNextIdle();
            RefreshState(immediate: true);
        }

        private void Update()
        {
            if (oneShotRoutine == null && !listeningActive && !thinkingActive && !talkingActive && Time.unscaledTime >= nextIdleSwapTime)
            {
                SelectNextIdle();
                RefreshState();
            }

            FlushQueuedOneShot();
        }

        public void SetHover(bool active)
        {
            hoverActive = active;
            RefreshState();
        }

        public void EnterListening()
        {
            listeningActive = true;
            thinkingActive = false;
            talkingActive = false;
            StopTalkingRoutine();
            RefreshState();
        }

        public void EnterThinking()
        {
            listeningActive = false;
            thinkingActive = true;
            talkingActive = false;
            StopTalkingRoutine();
            RefreshState();
        }

        public void EnterTalking(float duration)
        {
            listeningActive = false;
            thinkingActive = false;
            talkingActive = true;

            StopTalkingRoutine();
            talkingRoutine = StartCoroutine(TalkingCooldown(duration));
            RefreshState();
        }

        public void ReturnToIdle()
        {
            listeningActive = false;
            thinkingActive = false;
            talkingActive = false;
            StopTalkingRoutine();
            SelectNextIdle();
            RefreshState();
        }

        public void PlayStartupGreet()
        {
            RequestOneShot(PetOneShotType.Greet, interruptPersistentState: false);
        }

        public void PlaySingleClickReaction()
        {
            RequestOneShot(PetOneShotType.Greet, interruptPersistentState: false);
        }

        public void PlayDoubleClickReaction()
        {
            RequestOneShot(PetOneShotType.Confirm, interruptPersistentState: false);
        }

        public void PlaySuccessReaction()
        {
            RequestOneShot(PetOneShotType.Success, interruptPersistentState: false);
        }

        public void PlayErrorReaction()
        {
            RequestOneShot(PetOneShotType.Error, interruptPersistentState: true);
        }

        public void PlayOneShot(PetOneShotType type, bool interruptPersistentState = false)
        {
            RequestOneShot(type, interruptPersistentState);
        }

        private void RequestOneShot(PetOneShotType type, bool interruptPersistentState)
        {
            if (type == PetOneShotType.None)
            {
                return;
            }

            if (interruptPersistentState)
            {
                queuedOneShot = PetOneShotType.None;
                listeningActive = false;
                thinkingActive = false;
                talkingActive = false;
                StopTalkingRoutine();
            }

            if (ShouldQueue(type))
            {
                queuedOneShot = type;
                return;
            }

            if (oneShotRoutine != null)
            {
                StopCoroutine(oneShotRoutine);
                oneShotRoutine = null;
            }

            oneShotRoutine = StartCoroutine(PlayOneShot(type));
        }

        private bool ShouldQueue(PetOneShotType type)
        {
            if (type == PetOneShotType.Error)
            {
                return false;
            }

            return oneShotRoutine != null || listeningActive || thinkingActive || talkingActive;
        }

        private IEnumerator PlayOneShot(PetOneShotType type)
        {
            SyncParameters(GetLogicalState(type), currentIdleIndex, hoverActive);

            string stateName = ResolveOneShotState(type);
            if (!string.IsNullOrWhiteSpace(stateName))
            {
                CrossFade(stateName, immediate: false);
            }

            upperBodyPoseController?.PlayReaction(type, GetOneShotDuration(type));

            yield return new WaitForSecondsRealtime(GetOneShotDuration(type));
            oneShotRoutine = null;
            RefreshState();
        }

        private IEnumerator TalkingCooldown(float duration)
        {
            float safeDuration = Mathf.Clamp(duration, 0.1f, 12f);
            yield return new WaitForSecondsRealtime(safeDuration);
            talkingRoutine = null;
            talkingActive = false;
            RefreshState();
        }

        private void RefreshState(bool immediate = false)
        {
            if (oneShotRoutine != null)
            {
                UpdateLookAtWeight();
                return;
            }

            PetBehaviorState logicalState = ResolveBaseLogicalState();
            string stateName = ResolveBaseAnimatorState(logicalState);
            SyncParameters(logicalState, currentIdleIndex, hoverActive);
            upperBodyPoseController?.SetBehaviorState(logicalState);
            CrossFade(stateName, immediate);
            UpdateLookAtWeight();
        }

        private void UpdateLookAtWeight()
        {
            if (lookAtTargetController == null)
            {
                return;
            }

            float weight;
            if (talkingActive)
            {
                weight = talkingCursorWeight;
            }
            else if (thinkingActive)
            {
                weight = thinkingCursorWeight;
            }
            else if (listeningActive)
            {
                weight = listeningCursorWeight;
            }
            else if (hoverActive)
            {
                weight = hoverCursorWeight;
            }
            else
            {
                weight = passiveCursorWeight;
            }

            if (oneShotRoutine != null)
            {
                weight *= 0.7f;
            }

            lookAtTargetController.SetFocus(weight > 0.001f, weight);
        }

        private void CrossFade(string stateName, bool immediate)
        {
            if (!CanDriveAnimator() || string.IsNullOrWhiteSpace(stateName))
            {
                return;
            }

            if (!animator.HasState(0, Animator.StringToHash(stateName)))
            {
                return;
            }

            if (currentAnimatorState == stateName && !immediate)
            {
                return;
            }

            currentAnimatorState = stateName;
            animator.CrossFade(stateName, immediate ? 0.05f : crossFadeDuration);
        }

        private void SyncParameters(PetBehaviorState state, int idleVariant, bool hasFocus)
        {
            if (!CanDriveAnimator())
            {
                return;
            }

            SetIntIfPresent(StateParam, (int)state);
            SetIntIfPresent(IdleVariantParam, Mathf.Max(idleVariant, 0));
            SetBoolIfPresent(HasFocusParam, hasFocus);
        }

        private void SetIntIfPresent(int hash, int value)
        {
            if (HasParameter(hash))
            {
                animator.SetInteger(hash, value);
            }
        }

        private void SetBoolIfPresent(int hash, bool value)
        {
            if (HasParameter(hash))
            {
                animator.SetBool(hash, value);
            }
        }

        private bool HasParameter(int hash)
        {
            if (!CanDriveAnimator())
            {
                return false;
            }

            foreach (AnimatorControllerParameter parameter in animator.parameters)
            {
                if (parameter.nameHash == hash)
                {
                    return true;
                }
            }

            return false;
        }

        private bool CanDriveAnimator()
        {
            if (animator == null)
            {
                return false;
            }

            if (!animator.isActiveAndEnabled || !animator.gameObject.activeInHierarchy)
            {
                return false;
            }

            return animator.runtimeAnimatorController != null;
        }

        private PetBehaviorState ResolveBaseLogicalState()
        {
            if (talkingActive)
            {
                return PetBehaviorState.TalkingPlaceholder;
            }

            if (thinkingActive)
            {
                return PetBehaviorState.Thinking;
            }

            if (listeningActive)
            {
                return PetBehaviorState.Listening;
            }

            if (hoverActive)
            {
                return PetBehaviorState.HoverAttention;
            }

            return PetBehaviorState.Idle;
        }

        private string ResolveBaseAnimatorState(PetBehaviorState logicalState)
        {
            switch (logicalState)
            {
                case PetBehaviorState.HoverAttention:
                    return PetAnimationStateNames.HoverAttention;
                case PetBehaviorState.Listening:
                    return PetAnimationStateNames.Listening;
                case PetBehaviorState.Thinking:
                    return PetAnimationStateNames.Thinking;
                case PetBehaviorState.TalkingPlaceholder:
                    return PetAnimationStateNames.TalkingPrimary;
                default:
                    if (currentIdleIndex < 0 || currentIdleIndex >= PetAnimationStateNames.IdleStates.Length)
                    {
                        currentIdleIndex = 0;
                    }

                    return PetAnimationStateNames.IdleStates[currentIdleIndex];
            }
        }

        private string ResolveOneShotState(PetOneShotType type)
        {
            switch (type)
            {
                case PetOneShotType.Greet:
                    return PetAnimationStateNames.GreetWave;
                case PetOneShotType.Confirm:
                    return PetAnimationStateNames.GreetBow;
                case PetOneShotType.Success:
                    return PetAnimationStateNames.SuccessCheers;
                case PetOneShotType.Error:
                    return PetAnimationStateNames.ErrorShyRefusal;
                default:
                    return null;
            }
        }

        private PetBehaviorState GetLogicalState(PetOneShotType type)
        {
            switch (type)
            {
                case PetOneShotType.Greet:
                    return PetBehaviorState.Greet;
                case PetOneShotType.Confirm:
                    return PetBehaviorState.Confirm;
                case PetOneShotType.Success:
                    return PetBehaviorState.Success;
                case PetOneShotType.Error:
                    return PetBehaviorState.Error;
                default:
                    return ResolveBaseLogicalState();
            }
        }

        private float GetOneShotDuration(PetOneShotType type)
        {
            switch (type)
            {
                case PetOneShotType.Greet:
                    return 1.35f;
                case PetOneShotType.Confirm:
                    return 1.45f;
                case PetOneShotType.Success:
                    return 1.5f;
                case PetOneShotType.Error:
                    return 1.45f;
                default:
                    return 1f;
            }
        }

        private void SelectNextIdle()
        {
            if (PetAnimationStateNames.IdleStates.Length == 0)
            {
                currentIdleIndex = 0;
                return;
            }

            int nextIndex = Random.Range(0, PetAnimationStateNames.IdleStates.Length);
            if (PetAnimationStateNames.IdleStates.Length > 1)
            {
                while (nextIndex == currentIdleIndex)
                {
                    nextIndex = Random.Range(0, PetAnimationStateNames.IdleStates.Length);
                }
            }

            currentIdleIndex = nextIndex;
            nextIdleSwapTime = Time.unscaledTime + Random.Range(idleMinDuration, idleMaxDuration);
        }

        private void FlushQueuedOneShot()
        {
            if (queuedOneShot == PetOneShotType.None)
            {
                return;
            }

            if (oneShotRoutine != null || listeningActive || thinkingActive || talkingActive)
            {
                return;
            }

            PetOneShotType nextAction = queuedOneShot;
            queuedOneShot = PetOneShotType.None;
            RequestOneShot(nextAction, interruptPersistentState: false);
        }

        private void ResolveReferences()
        {
            if (animator == null)
            {
                animator = GetComponent<Animator>() ?? GetComponentInChildren<Animator>(true);
            }

            if (lookAtTargetController == null)
            {
                lookAtTargetController = GetComponent<LookAtTargetController>() ?? GetComponentInChildren<LookAtTargetController>(true);
            }

            if (upperBodyPoseController == null)
            {
                upperBodyPoseController = GetComponent<PetUpperBodyPoseController>();
                if (upperBodyPoseController == null)
                {
                    upperBodyPoseController = gameObject.AddComponent<PetUpperBodyPoseController>();
                }
            }
        }

        private void EnsureAnimatorController()
        {
            if (animator == null)
            {
                return;
            }

            RuntimeAnimatorController controller = Resources.Load<RuntimeAnimatorController>(animatorControllerResourcePath);
            if (controller == null)
            {
                if (!missingControllerLogged)
                {
                    Debug.LogWarning($"[PetBehavior] Missing animator controller at Resources/{animatorControllerResourcePath}. The editor generator will create it after Unity reloads.");
                    missingControllerLogged = true;
                }

                return;
            }

            animator.runtimeAnimatorController = controller;
        }

        private void DisableLegacyControllers()
        {
            foreach (CodeAnimController controller in GetComponentsInChildren<CodeAnimController>(true))
            {
                controller.enabled = false;
            }

            foreach (RealisticAnimController controller in GetComponentsInChildren<RealisticAnimController>(true))
            {
                controller.enabled = false;
            }

            foreach (HumanoidAnimController controller in GetComponentsInChildren<HumanoidAnimController>(true))
            {
                controller.enabled = false;
            }

            foreach (SkirtAnimController controller in GetComponentsInChildren<SkirtAnimController>(true))
            {
                controller.enabled = false;
            }

            foreach (ElysiaIdleAnim controller in GetComponentsInChildren<ElysiaIdleAnim>(true))
            {
                controller.enabled = false;
            }
        }

        private void DisableUnstableModelPhysics()
        {
            if (!disableMmdPhysics)
            {
                return;
            }

            bool changed = false;
            MonoBehaviour[] components = GetComponentsInChildren<MonoBehaviour>(true);
            foreach (MonoBehaviour component in components)
            {
                if (component == null)
                {
                    continue;
                }

                string typeName = component.GetType().Name;
                if (string.Equals(typeName, "MMD4MecanimModel", StringComparison.Ordinal))
                {
                    changed |= SetMemberValue(component, "physicsEngine", 0);
                    changed |= SetMemberValue(component, "pphEnabled", false);
                    changed |= SetMemberValue(component, "pphEnabledNoAnimation", false);
                    changed |= SetMemberValue(component, "pphShoulderEnabled", false);
                    continue;
                }

                if (string.Equals(typeName, "MMD4MecanimBulletPhysics", StringComparison.Ordinal) ||
                    string.Equals(typeName, "MMD4MecanimRigidBody", StringComparison.Ordinal))
                {
                    if (component.enabled)
                    {
                        component.enabled = false;
                        changed = true;
                    }
                }
            }

            if (changed)
            {
                Debug.Log("[PetBehavior] Disabled unstable MMD cloth physics for desktop pet mode.");
            }
        }

        private bool SetMemberValue(object target, string memberName, object value)
        {
            if (target == null)
            {
                return false;
            }

            const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            Type targetType = target.GetType();

            FieldInfo field = targetType.GetField(memberName, Flags);
            if (field != null)
            {
                object convertedValue = ConvertValue(value, field.FieldType);
                if (convertedValue != null && !Equals(field.GetValue(target), convertedValue))
                {
                    field.SetValue(target, convertedValue);
                    return true;
                }

                return false;
            }

            PropertyInfo property = targetType.GetProperty(memberName, Flags);
            if (property != null && property.CanWrite)
            {
                object convertedValue = ConvertValue(value, property.PropertyType);
                if (convertedValue != null && !Equals(property.GetValue(target, null), convertedValue))
                {
                    property.SetValue(target, convertedValue, null);
                    return true;
                }
            }

            return false;
        }

        private object ConvertValue(object value, Type targetType)
        {
            if (targetType == null || value == null)
            {
                return null;
            }

            Type underlyingType = Nullable.GetUnderlyingType(targetType) ?? targetType;
            if (underlyingType.IsInstanceOfType(value))
            {
                return value;
            }

            try
            {
                if (underlyingType.IsEnum)
                {
                    return Enum.ToObject(underlyingType, value);
                }

                if (underlyingType == typeof(bool))
                {
                    return Convert.ToBoolean(value);
                }

                if (underlyingType == typeof(int))
                {
                    return Convert.ToInt32(value);
                }

                if (underlyingType == typeof(float))
                {
                    return Convert.ToSingle(value);
                }

                return Convert.ChangeType(value, underlyingType);
            }
            catch
            {
                return null;
            }
        }

        private void StopTalkingRoutine()
        {
            if (talkingRoutine == null)
            {
                return;
            }

            StopCoroutine(talkingRoutine);
            talkingRoutine = null;
        }

        private void OnDisable()
        {
            StopAllCoroutines();
            oneShotRoutine = null;
            talkingRoutine = null;
        }
    }
}
