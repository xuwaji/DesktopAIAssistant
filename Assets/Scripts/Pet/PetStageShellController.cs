using System.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace DesktopAI
{
    public sealed class PetStageShellController : MonoBehaviour
    {
        private const float HudVerticalOffset = -12f;
        private const float DockSideOffset = 0.02f;
        private const float ClusterSwitchBackToRightViewportX = 0.44f;
        private const float ClusterSwitchToLeftViewportX = 0.56f;
        private const float DockAnchorUpdateMinPixelDelta = 18f;
        private const float RadialClusterSideOffsetX = 216f;
        private const float RadialClusterVerticalOffset = 10f;
        private const float PinButtonSideOffsetX = 216f;
        private const float PinButtonVerticalOffset = 182f;
        private const float StageButtonWidth = 140f;
        private const float StageButtonHeight = 42f;
        private const float StagePinButtonWidth = 128f;
        private const float StagePinButtonHeight = 40f;
        private const float StageButtonLabelFontSize = 14f;
        private const float StageClusterHeight = 380f;
        private static readonly Color StageButtonFillColor = new Color(1f, 0.76f, 0.88f, 0.26f);
        private static readonly Color StageButtonHoverColor = new Color(1f, 0.82f, 0.9f, 0.34f);
        private static readonly Color StageButtonPressedColor = new Color(1f, 0.7f, 0.84f, 0.46f);
        private static readonly Color StageButtonLabelColor = new Color(0.34f, 0.08f, 0.22f, 1f);
        private static readonly Color StageRecordButtonActiveColor = new Color(1f, 0.62f, 0.76f, 0.58f);
        private static readonly Color StageRecordButtonActiveHoverColor = new Color(1f, 0.7f, 0.82f, 0.66f);
        private static readonly Color StageRecordButtonActivePressedColor = new Color(1f, 0.58f, 0.73f, 0.74f);
        private static readonly Color StageRecordButtonActiveLabelColor = new Color(0.46f, 0.04f, 0.18f, 1f);

        [SerializeField] private Canvas targetCanvas;
        [SerializeField] private Camera worldCamera;
        [SerializeField] private MainSceneController controller;
        [SerializeField] private PetInteractionController interactionController;
        [SerializeField] private Transform anchor;
        [SerializeField] private float radialDistance = 78f;
        [SerializeField] private TMP_FontAsset fontOverride;

        private readonly PetStageShellStateMachine stateMachine = new PetStageShellStateMachine();

        private RectTransform hudRoot;
        private RectTransform radialRoot;
        private CanvasGroup radialCanvasGroup;
        private Button alwaysPinButton;
        private TextMeshProUGUI alwaysPinLabel;
        private Button panelToggleButton;
        private TextMeshProUGUI panelToggleLabel;
        private Button detailToggleButton;
        private TextMeshProUGUI detailToggleLabel;
        private Button companionModeButton;
        private Button chatModeButton;
        private Button codingModeButton;
        private TextMeshProUGUI companionModeLabel;
        private TextMeshProUGUI chatModeLabel;
        private TextMeshProUGUI codingModeLabel;
        private Button recordButton;
        private TextMeshProUGUI recordLabel;
        private bool clusterOnRight = true;

        private bool isBound;
        private bool lastPanelVisible;
        private bool lastPinned;
        private bool lastDetailExpanded;
        private Vector2 lastDockAnchorViewport;

        public void Bind(
            MainSceneController owner,
            Canvas canvas,
            Transform shellAnchor,
            PetInteractionController petInteractionController)
        {
            controller = owner;
            targetCanvas = canvas;
            anchor = shellAnchor;
            interactionController = petInteractionController;
            worldCamera = Camera.main ?? FindObjectOfType<Camera>();

            if (!isBound && interactionController != null)
            {
                interactionController.HoverChanged += OnHoverChanged;
            }

            isBound = true;
            if (controller != null && controller.IsConversationShellPinned)
            {
                stateMachine.SetPinned(true);
            }

            EnsureBuilt();
            RefreshLabels();
            ApplyFontOverride(fontOverride);
        }

        public void ApplyExternalState(bool panelVisible, bool pinned, bool detailExpanded)
        {
            stateMachine.SetPinned(pinned);
            stateMachine.SetPanelVisible(panelVisible || pinned);
            stateMachine.SetDetailExpanded(detailExpanded);
            RefreshLabels();
            ApplyRadialVisibility();
        }

        public void ApplyFontOverride(TMP_FontAsset value)
        {
            fontOverride = value;
            if (hudRoot == null)
            {
                return;
            }

            ApplyFont(alwaysPinLabel);
            ApplyFont(panelToggleLabel);
            ApplyFont(detailToggleLabel);
            ApplyFont(companionModeLabel);
            ApplyFont(chatModeLabel);
            ApplyFont(codingModeLabel);
            ApplyFont(recordLabel);
        }

        private void Update()
        {
            if (!isBound || controller == null)
            {
                return;
            }

            EnsureBuilt();
            Vector2 petViewport = ResolvePetViewport();
            Vector2 petLocal = ConvertViewportToCanvasLocal(petViewport);
            Vector2 hudTargetLocal = petLocal + new Vector2(0f, HudVerticalOffset);
            if (hudRoot != null)
            {
                hudRoot.anchoredPosition = SnapToCanvasPixels(ClampHudLocalPosition(hudTargetLocal));
            }

            bool shouldClusterOnRight = ResolveClusterSide(clusterOnRight, petViewport.x);
            if (shouldClusterOnRight != clusterOnRight)
            {
                clusterOnRight = shouldClusterOnRight;
                ApplyClusterLayout();
            }

            ApplyRadialVisibility();
            UpdateModeLabelColors();
            RefreshRecordButtonVisualState();

            Vector2 dockAnchor = SnapViewportToCanvasPixels(ResolvePanelDockAnchor(petViewport, shouldClusterOnRight));
            PushShellStateToMainController(dockAnchor);
        }

        private void OnDisable()
        {
            if (interactionController != null)
            {
                interactionController.HoverChanged -= OnHoverChanged;
            }

            isBound = false;
        }

        private void OnHoverChanged(bool isHovered)
        {
            stateMachine.SetPointerOverPet(isHovered);
            RefreshLabels();
        }

        private void EnsureBuilt()
        {
            if (hudRoot != null || targetCanvas == null)
            {
                return;
            }

            GameObject root = new GameObject("PetStageShellHUD", typeof(RectTransform));
            root.transform.SetParent(targetCanvas.transform, false);
            hudRoot = root.GetComponent<RectTransform>();
            hudRoot.anchorMin = new Vector2(0.5f, 0.5f);
            hudRoot.anchorMax = new Vector2(0.5f, 0.5f);
            hudRoot.pivot = new Vector2(0.5f, 0.5f);
            hudRoot.sizeDelta = Vector2.zero;

            alwaysPinButton = CreateStagePillButton(hudRoot, "PinButton", "常驻", StagePinButtonWidth, StagePinButtonHeight, OnAlwaysPinButtonClicked);
            alwaysPinLabel = alwaysPinButton.GetComponentInChildren<TextMeshProUGUI>();

            GameObject radial = new GameObject("Radial", typeof(RectTransform), typeof(CanvasGroup));
            radial.transform.SetParent(hudRoot, false);
            radialRoot = radial.GetComponent<RectTransform>();
            radialRoot.anchorMin = new Vector2(0.5f, 0.5f);
            radialRoot.anchorMax = new Vector2(0.5f, 0.5f);
            radialRoot.pivot = new Vector2(0.5f, 0.5f);
            radialRoot.sizeDelta = new Vector2(148f, StageClusterHeight);
            radialCanvasGroup = radial.GetComponent<CanvasGroup>();

            panelToggleButton = CreateStagePillButton(radialRoot, "PanelToggle", "开面板", StageButtonWidth, StageButtonHeight, OnPanelButtonClicked);
            panelToggleLabel = panelToggleButton.GetComponentInChildren<TextMeshProUGUI>();

            detailToggleButton = CreateStagePillButton(radialRoot, "DetailToggle", "详情", StageButtonWidth, StageButtonHeight, OnDetailButtonClicked);
            detailToggleLabel = detailToggleButton.GetComponentInChildren<TextMeshProUGUI>();

            companionModeButton = CreateStagePillButton(radialRoot, "CompanionMode", "陪伴", StageButtonWidth, StageButtonHeight, () => _ = SetModeAsync(SessionModes.Companion));
            companionModeLabel = companionModeButton.GetComponentInChildren<TextMeshProUGUI>();

            chatModeButton = CreateStagePillButton(radialRoot, "ChatMode", "聊天", StageButtonWidth, StageButtonHeight, () => _ = SetModeAsync(SessionModes.Chat));
            chatModeLabel = chatModeButton.GetComponentInChildren<TextMeshProUGUI>();

            codingModeButton = CreateStagePillButton(radialRoot, "CodingMode", "编程", StageButtonWidth, StageButtonHeight, () => _ = SetModeAsync(SessionModes.Coding));
            codingModeLabel = codingModeButton.GetComponentInChildren<TextMeshProUGUI>();

            recordButton = CreateStagePillButton(radialRoot, "Record", "录音", StageButtonWidth, StageButtonHeight, () => _ = ToggleRecordingAsync());
            recordLabel = recordButton.GetComponentInChildren<TextMeshProUGUI>();

            ApplyClusterLayout();
        }

        private Button CreateStagePillButton(
            Transform parent,
            string name,
            string label,
            float width,
            float height,
            UnityEngine.Events.UnityAction onClick)
        {
            GameObject root = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button), typeof(Outline));
            root.transform.SetParent(parent, false);
            RectTransform rect = root.GetComponent<RectTransform>();
            rect.anchorMin = new Vector2(0.5f, 0.5f);
            rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.sizeDelta = new Vector2(width, height);

            Image image = root.GetComponent<Image>();
            UiChromeFactory.ApplyRoundedImageChrome(image);
            image.color = StageButtonFillColor;
            image.raycastTarget = true;
            UiChromeFactory.ApplyGlowEffect(
                root,
                new Color(1f, 0.68f, 0.84f, 0.4f),
                new Vector2(0f, -1.25f),
                shadowIteration: 2,
                blurIntensity: 0.82f);

            Outline outline = root.GetComponent<Outline>();
            outline.effectColor = new Color(1f, 0.82f, 0.9f, 0.22f);
            outline.effectDistance = new Vector2(1f, -1f);

            Button button = root.GetComponent<Button>();
            ColorBlock colors = button.colors;
            colors.normalColor = image.color;
            colors.highlightedColor = StageButtonHoverColor;
            colors.pressedColor = StageButtonPressedColor;
            colors.selectedColor = colors.highlightedColor;
            colors.disabledColor = new Color(1f, 0.72f, 0.84f, 0.22f);
            button.colors = colors;
            if (onClick != null)
            {
                button.onClick.AddListener(onClick);
            }

            GameObject labelObject = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI));
            labelObject.transform.SetParent(root.transform, false);
            RectTransform labelRect = labelObject.GetComponent<RectTransform>();
            labelRect.anchorMin = Vector2.zero;
            labelRect.anchorMax = Vector2.one;
            labelRect.offsetMin = new Vector2(16f, 4f);
            labelRect.offsetMax = new Vector2(-16f, -4f);

            TextMeshProUGUI text = labelObject.GetComponent<TextMeshProUGUI>();
            text.text = label;
            text.fontSize = StageButtonLabelFontSize;
            text.enableAutoSizing = false;
            text.fontStyle = FontStyles.Normal;
            text.alignment = TextAlignmentOptions.Center;
            text.color = StageButtonLabelColor;
            text.raycastTarget = false;
            text.enableWordWrapping = false;
            text.overflowMode = TextOverflowModes.Ellipsis;
            ApplyFont(text);
            return button;
        }

        private void ApplyFont(TextMeshProUGUI label)
        {
            if (label == null || fontOverride == null)
            {
                return;
            }

            label.font = fontOverride;
            if (fontOverride.material != null)
            {
                label.fontSharedMaterial = fontOverride.material;
            }

            label.SetAllDirty();
        }

        private Vector2 ResolvePetViewport()
        {
            if (anchor == null || worldCamera == null)
            {
                return new Vector2(0.5f, 0.5f);
            }

            Vector3 viewport = worldCamera.WorldToViewportPoint(anchor.position);
            if (viewport.z <= 0f)
            {
                return new Vector2(0.5f, 0.5f);
            }

            return new Vector2(
                Mathf.Clamp(viewport.x, 0.05f, 0.95f),
                Mathf.Clamp(viewport.y, 0.08f, 0.92f));
        }

        private Vector2 ConvertViewportToCanvasLocal(Vector2 viewport)
        {
            if (targetCanvas == null)
            {
                return Vector2.zero;
            }

            RectTransform canvasRect = targetCanvas.transform as RectTransform;
            float x = (viewport.x - canvasRect.pivot.x) * canvasRect.rect.width;
            float y = (viewport.y - canvasRect.pivot.y) * canvasRect.rect.height;
            return new Vector2(x, y);
        }

        private Vector2 ClampHudLocalPosition(Vector2 localPosition)
        {
            if (targetCanvas == null)
            {
                return localPosition;
            }

            RectTransform canvasRect = targetCanvas.transform as RectTransform;
            float halfWidth = canvasRect.rect.width * 0.5f;
            float halfHeight = canvasRect.rect.height * 0.5f;
            float horizontalMargin = RadialClusterSideOffsetX + radialDistance + 70f;
            float verticalMargin = 236f;

            return new Vector2(
                Mathf.Clamp(localPosition.x, -halfWidth + horizontalMargin, halfWidth - horizontalMargin),
                Mathf.Clamp(localPosition.y, -halfHeight + verticalMargin, halfHeight - verticalMargin));
        }

        private Vector2 SnapViewportToCanvasPixels(Vector2 viewport)
        {
            if (targetCanvas == null)
            {
                return viewport;
            }

            RectTransform canvasRect = targetCanvas.transform as RectTransform;
            if (canvasRect == null || canvasRect.rect.width <= 0.01f || canvasRect.rect.height <= 0.01f)
            {
                return viewport;
            }

            Vector2 local = ConvertViewportToCanvasLocal(viewport);
            Vector2 snappedLocal = SnapToCanvasPixels(local);
            return new Vector2(
                snappedLocal.x / canvasRect.rect.width + canvasRect.pivot.x,
                snappedLocal.y / canvasRect.rect.height + canvasRect.pivot.y);
        }

        private static Vector2 SnapToCanvasPixels(Vector2 localPosition)
        {
            return new Vector2(
                Mathf.Round(localPosition.x),
                Mathf.Round(localPosition.y));
        }

        private static bool ResolveClusterSide(bool currentOnRight, float viewportX)
        {
            if (currentOnRight)
            {
                return viewportX < ClusterSwitchToLeftViewportX;
            }

            return viewportX <= ClusterSwitchBackToRightViewportX;
        }

        private static Vector2 ResolvePanelDockAnchor(Vector2 petViewport, bool clusterOnRight)
        {
            float sideOffset = clusterOnRight ? DockSideOffset : -DockSideOffset;
            return new Vector2(
                Mathf.Clamp01(petViewport.x + sideOffset),
                Mathf.Clamp01(petViewport.y + 0.02f));
        }

        private static bool ShouldPropagateDockAnchor(Vector2 previousDockAnchor, Vector2 currentDockAnchor, Vector2 canvasPixelSize)
        {
            if (canvasPixelSize.x <= 0.01f || canvasPixelSize.y <= 0.01f)
            {
                return Vector2.Distance(previousDockAnchor, currentDockAnchor) > 0.002f;
            }

            Vector2 pixelDelta = new Vector2(
                (currentDockAnchor.x - previousDockAnchor.x) * canvasPixelSize.x,
                (currentDockAnchor.y - previousDockAnchor.y) * canvasPixelSize.y);
            return pixelDelta.sqrMagnitude >= DockAnchorUpdateMinPixelDelta * DockAnchorUpdateMinPixelDelta;
        }

        private void ApplyClusterLayout()
        {
            float side = clusterOnRight ? 1f : -1f;
            if (radialRoot != null)
            {
                radialRoot.anchoredPosition = new Vector2(
                    RadialClusterSideOffsetX * side,
                    RadialClusterVerticalOffset);
            }

            if (alwaysPinButton != null)
            {
                RectTransform pinRect = alwaysPinButton.GetComponent<RectTransform>();
                pinRect.anchoredPosition = new Vector2(PinButtonSideOffsetX * side, PinButtonVerticalOffset);
            }

            SetButtonLayout(panelToggleButton, 0f, 122f);
            SetButtonLayout(detailToggleButton, 0f, 74f);
            SetButtonLayout(recordButton, 0f, 26f);
            SetButtonLayout(companionModeButton, 0f, -22f);
            SetButtonLayout(chatModeButton, 0f, -70f);
            SetButtonLayout(codingModeButton, 0f, -118f);
        }

        private void SetButtonLayout(Button button, float offsetX, float offsetY)
        {
            if (button == null)
            {
                return;
            }

            float side = clusterOnRight ? 1f : -1f;
            RectTransform rect = button.GetComponent<RectTransform>();
            rect.anchoredPosition = new Vector2(offsetX * side, offsetY);
        }

        private async Task ToggleRecordingAsync()
        {
            if (controller != null)
            {
                await controller.ToggleRecordingFromShellAsync();
            }
        }

        private async Task SetModeAsync(string mode)
        {
            if (controller != null)
            {
                await controller.SetSessionModeAsync(mode);
            }
        }

        private void OnAlwaysPinButtonClicked()
        {
            stateMachine.TogglePinned();
            PushShellStateToMainController(lastDockAnchorViewport);
            RefreshLabels();
        }

        private void OnPanelButtonClicked()
        {
            stateMachine.TogglePanel();
            PushShellStateToMainController(lastDockAnchorViewport);
            RefreshLabels();
        }

        private void OnDetailButtonClicked()
        {
            stateMachine.ToggleDetailExpanded();
            PushShellStateToMainController(lastDockAnchorViewport);
            RefreshLabels();
        }

        private void RefreshLabels()
        {
            if (alwaysPinLabel != null)
            {
                alwaysPinLabel.text = stateMachine.IsPinned ? "取消常驻" : "常驻";
            }

            if (panelToggleLabel != null)
            {
                panelToggleLabel.text = stateMachine.IsPanelVisible ? "收面板" : "开面板";
            }

            if (detailToggleLabel != null)
            {
                detailToggleLabel.text = stateMachine.IsDetailExpanded ? "简版" : "详情";
            }

            if (recordLabel != null)
            {
                recordLabel.text = ResolveRecordButtonLabel(controller != null && controller.IsRecordingActive);
            }

            RefreshRecordButtonVisualState();
        }

        private void ApplyRadialVisibility()
        {
            if (radialCanvasGroup == null)
            {
                return;
            }

            bool visible = ShouldKeepRadialVisibleWhileRecording(
                stateMachine.IsRadialVisible,
                controller != null && controller.IsRecordingActive);
            radialCanvasGroup.alpha = visible ? 1f : 0f;
            radialCanvasGroup.interactable = visible;
            radialCanvasGroup.blocksRaycasts = visible;
        }

        private void RefreshRecordButtonVisualState()
        {
            if (recordButton == null)
            {
                return;
            }

            bool isRecording = controller != null && controller.IsRecordingActive;
            if (recordLabel != null)
            {
                recordLabel.text = ResolveRecordButtonLabel(isRecording);
                recordLabel.color = isRecording ? StageRecordButtonActiveLabelColor : StageButtonLabelColor;
                recordLabel.fontStyle = isRecording ? FontStyles.Bold : FontStyles.Normal;
            }

            Image background = recordButton.GetComponent<Image>();
            Color normal = isRecording ? StageRecordButtonActiveColor : StageButtonFillColor;
            Color hover = isRecording ? StageRecordButtonActiveHoverColor : StageButtonHoverColor;
            Color pressed = isRecording ? StageRecordButtonActivePressedColor : StageButtonPressedColor;
            if (background != null)
            {
                background.color = normal;
            }

            ColorBlock colors = recordButton.colors;
            colors.normalColor = normal;
            colors.highlightedColor = hover;
            colors.pressedColor = pressed;
            colors.selectedColor = hover;
            recordButton.colors = colors;
        }

        private static string ResolveRecordButtonLabel(bool isRecording)
        {
            return isRecording ? "停止录音" : "开始录音";
        }

        private static bool ShouldKeepRadialVisibleWhileRecording(bool radialVisible, bool isRecording)
        {
            return radialVisible || isRecording;
        }

        private void PushShellStateToMainController(Vector2 dockAnchor)
        {
            if (controller == null)
            {
                return;
            }

            Vector2 canvasPixelSize = Vector2.zero;
            if (targetCanvas != null)
            {
                RectTransform canvasRect = targetCanvas.transform as RectTransform;
                if (canvasRect != null)
                {
                    canvasPixelSize = canvasRect.rect.size;
                }
            }

            bool changed =
                lastPanelVisible != stateMachine.IsPanelVisible ||
                lastPinned != stateMachine.IsPinned ||
                lastDetailExpanded != stateMachine.IsDetailExpanded ||
                ShouldPropagateDockAnchor(lastDockAnchorViewport, dockAnchor, canvasPixelSize);

            if (!changed)
            {
                return;
            }

            lastPanelVisible = stateMachine.IsPanelVisible;
            lastPinned = stateMachine.IsPinned;
            lastDetailExpanded = stateMachine.IsDetailExpanded;
            lastDockAnchorViewport = dockAnchor;
            controller.SetConversationShellStageState(
                stateMachine.IsPanelVisible,
                stateMachine.IsPinned,
                stateMachine.IsDetailExpanded,
                dockAnchor);
        }

        private void UpdateModeLabelColors()
        {
            if (controller == null)
            {
                return;
            }

            string mode = controller.CurrentSessionMode;
            UpdateModeButton(companionModeButton, companionModeLabel, string.Equals(mode, SessionModes.Companion));
            UpdateModeButton(chatModeButton, chatModeLabel, string.Equals(mode, SessionModes.Chat));
            UpdateModeButton(codingModeButton, codingModeLabel, string.Equals(mode, SessionModes.Coding));
        }

        private static void UpdateModeButton(Button button, TextMeshProUGUI label, bool selected)
        {
            if (button == null)
            {
                return;
            }

            Color normal = selected
                ? new Color(1f, 0.76f, 0.87f, 0.42f)
                : new Color(1f, 0.76f, 0.88f, 0.26f);
            Color hover = selected
                ? new Color(1f, 0.82f, 0.9f, 0.5f)
                : new Color(1f, 0.82f, 0.9f, 0.34f);
            Color pressed = selected
                ? hover
                : new Color(1f, 0.7f, 0.84f, 0.46f);

            Image background = button.GetComponent<Image>();
            if (background != null)
            {
                background.color = normal;
            }

            ColorBlock colors = button.colors;
            colors.normalColor = normal;
            colors.highlightedColor = hover;
            colors.pressedColor = pressed;
            colors.selectedColor = hover;
            button.colors = colors;

            if (label != null)
            {
                label.color = selected
                    ? new Color(0.55f, 0.07f, 0.34f, 1f)
                    : new Color(0.34f, 0.08f, 0.23f, 0.98f);
            }
        }
    }
}
