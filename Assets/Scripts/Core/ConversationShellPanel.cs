using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace DesktopAI
{
    public sealed class ConversationShellPanel : MonoBehaviour
    {
        private const float RefreshIntervalSeconds = 1.25f;
        private const float SessionRefreshIntervalSeconds = 3f;
        private const float ConversationAutoScrollBottomThreshold = 0.025f;
        private const float ConversationAutoScrollBottomThresholdPixels = 18f;
        private const float PreferredEditorDropdownMaxHeight = 152f;
        private const float PreferredEditorDropdownMinHeight = 52f;
        private const float SidebarSessionListMinHeight = 120f;
        private const float SidebarSessionListMaxHeight = 260f;
        private const float SidebarSessionListDefaultHeight = 168f;
        private const float ConversationDisplayMinHeight = 96f;
        private const int SidebarSessionTitleMaxCharacters = 18;
        private static readonly Color ShellBackdropColor = new Color(0.07f, 0.08f, 0.12f, 0.42f);
        private static readonly Color ShellSidebarColor = new Color(0.14f, 0.12f, 0.16f, 0.28f);
        private static readonly Color ShellContentColor = new Color(0.11f, 0.12f, 0.17f, 0.3f);
        private static readonly Color ShellCardColor = new Color(0.15f, 0.16f, 0.22f, 0.42f);
        private static readonly Color ShellCardStrongColor = new Color(0.16f, 0.18f, 0.24f, 0.5f);
        private static readonly Color ShellStrokeColor = new Color(1f, 0.93f, 0.85f, 0.16f);
        private static readonly Color GlassButtonColor = new Color(1f, 0.95f, 0.9f, 0.1f);
        private static readonly Color GlassButtonHoverColor = new Color(1f, 0.96f, 0.92f, 0.17f);
        private static readonly Color GlassButtonPressedColor = new Color(1f, 0.93f, 0.88f, 0.24f);
        private static readonly Color GlassButtonSelectedColor = new Color(0.96f, 0.79f, 0.69f, 0.72f);
        private static readonly Color GlassButtonSelectedHoverColor = new Color(0.98f, 0.83f, 0.72f, 0.8f);
        private static readonly Color GlassBadgeColor = new Color(1f, 0.95f, 0.9f, 0.16f);
        private static readonly Color TextPrimaryColor = new Color(0.98f, 0.97f, 0.95f, 1f);
        private static readonly Color TextSecondaryColor = new Color(0.95f, 0.93f, 0.9f, 0.82f);
        private static readonly Color InputSurfaceColor = new Color(0.09f, 0.1f, 0.15f, 0.56f);
        private static readonly Color InputSelectionColor = new Color(1f, 0.83f, 0.72f, 0.28f);
        private static readonly Color ScrollSurfaceColor = new Color(0.09f, 0.1f, 0.14f, 0.34f);
        private static readonly Color MaskHitAreaColor = new Color(1f, 1f, 1f, 0.0025f);

        [SerializeField] private Canvas targetCanvas;

        private MainSceneController controller;
        private RectTransform panelRoot;
        private RectTransform sidebarSection;
        private RectTransform sidebarViewport;
        private RectTransform sidebarContentRoot;
        private ScrollRect sidebarScrollRect;
        private RectTransform contentSection;
        private RectTransform overviewCard;
        private RectTransform modeCard;
        private RectTransform editorCard;
        private RectTransform actionsCard;
        private RectTransform historyCard;
        private RectTransform conversationCard;
        private RectTransform composerCard;
        private CanvasGroup canvasGroup;
        private GridLayoutGroup modeButtonGrid;
        private GridLayoutGroup actionsButtonGrid;
        private GridLayoutGroup composerButtonGrid;
        private TextMeshProUGUI modeCardTitle;
        private TextMeshProUGUI editorCardTitle;
        private TextMeshProUGUI actionsCardTitle;
        private TextMeshProUGUI historyCardTitle;
        private TextMeshProUGUI statusLabel;
        private TextMeshProUGUI threadLabel;
        private TextMeshProUGUI modeLabel;
        private TextMeshProUGUI modelLabel;
        private TextMeshProUGUI preferredEditorLabel;
        private TextMeshProUGUI fileGenerationPermissionLabel;
        private TextMeshProUGUI conversationText;
        private ScrollRect conversationScrollRect;
        private RectTransform conversationContent;
        private RectTransform conversationViewport;
        private TextMeshProUGUI emptySessionsLabel;
        private TMP_InputField inputField;
        private Button recordButton;
        private Button sendButton;
        private Button newConversationButton;
        private Button returnCurrentButton;
        private readonly List<Button> modeButtons = new List<Button>();
        private readonly List<TextMeshProUGUI> modeButtonLabels = new List<TextMeshProUGUI>();
        private readonly List<Button> preferredEditorButtons = new List<Button>();
        private readonly List<TextMeshProUGUI> preferredEditorButtonLabels = new List<TextMeshProUGUI>();
        private readonly List<TextMeshProUGUI> preferredEditorButtonCheckmarks = new List<TextMeshProUGUI>();
        private readonly List<string> preferredEditorButtonValues = new List<string>();
        private Button preferredEditorSelectorButton;
        private Button preferredEditorDropdownBackdrop;
        private TextMeshProUGUI preferredEditorSelectorBadge;
        private TextMeshProUGUI preferredEditorSelectorText;
        private TextMeshProUGUI preferredEditorSelectorChevron;
        private RectTransform preferredEditorDropdownContainer;
        private RectTransform preferredEditorDropdownContent;
        private ScrollRect preferredEditorDropdownScrollRect;
        private bool preferredEditorDropdownExpanded;
        private bool preferredEditorDropdownVisible;
        private string lastPreferredEditorSignature = string.Empty;
        private Button directFileGenerationPermissionButton;
        private Button overwriteExistingFilesPermissionButton;
        private Button multiFileGenerationPermissionButton;
        private TextMeshProUGUI directFileGenerationPermissionButtonLabel;
        private TextMeshProUGUI overwriteExistingFilesPermissionButtonLabel;
        private TextMeshProUGUI multiFileGenerationPermissionButtonLabel;
        private readonly List<Button> sessionButtons = new List<Button>();
        private readonly List<TextMeshProUGUI> sessionButtonLabels = new List<TextMeshProUGUI>();
        private RectTransform sessionListContainer;
        private ConversationSessionSummary[] recentSessions = Array.Empty<ConversationSessionSummary>();
        private float nextRefreshAt;
        private float nextSessionRefreshAt;
        private bool isRefreshingSessions;
        private bool compactSidebarLayout;
        private string lastObservedThreadId = string.Empty;
        private string lastRenderedConversationThreadId = string.Empty;
        private string lastRenderedConversationText = string.Empty;
        private float lastConversationLayoutWidth = -1f;
        private bool keepConversationPinnedToBottom = true;
        private bool suppressConversationScrollTracking;
        private TMP_FontAsset fontOverride;

        public void Bind(MainSceneController value)
        {
            controller = value;
            RebuildPanelIfLegacyLayoutDetected();
            EnsureBuilt();
            nextRefreshAt = 0f;
            nextSessionRefreshAt = 0f;
            lastRenderedConversationThreadId = string.Empty;
            lastConversationLayoutWidth = -1f;
            keepConversationPinnedToBottom = true;
        }

        public void SetVisible(bool visible)
        {
            RebuildPanelIfLegacyLayoutDetected();
            EnsureBuilt();
            if (canvasGroup != null)
            {
                canvasGroup.alpha = visible ? 1f : 0f;
                canvasGroup.interactable = visible;
                canvasGroup.blocksRaycasts = visible;
            }
        }

        public void RefreshNow()
        {
            RebuildPanelIfLegacyLayoutDetected();
            EnsureBuilt();
            nextRefreshAt = Time.unscaledTime + RefreshIntervalSeconds;
            RefreshUi();
        }

        public void ApplyFont(TMP_FontAsset fontAsset)
        {
            fontOverride = fontAsset;
            if (panelRoot == null || fontAsset == null)
            {
                return;
            }

            TextMeshProUGUI[] labels = panelRoot.GetComponentsInChildren<TextMeshProUGUI>(true);
            for (int index = 0; index < labels.Length; index++)
            {
                if (labels[index] != null)
                {
                    ApplyConfiguredFontToLabel(labels[index]);
                }
            }

            TMP_InputField[] fields = panelRoot.GetComponentsInChildren<TMP_InputField>(true);
            for (int index = 0; index < fields.Length; index++)
            {
                TMP_InputField field = fields[index];
                if (field == null)
                {
                    continue;
                }

                if (field.textComponent != null)
                {
                    field.textComponent.font = fontAsset;
                }

                if (field.placeholder is TextMeshProUGUI placeholder)
                {
                    placeholder.font = fontAsset;
                }
            }
        }

        private void Update()
        {
            if (controller == null)
            {
                return;
            }

            RebuildPanelIfLegacyLayoutDetected();
            EnsureBuilt();
            if (panelRoot == null)
            {
                return;
            }

            if (Time.unscaledTime >= nextRefreshAt)
            {
                nextRefreshAt = Time.unscaledTime + RefreshIntervalSeconds;
                RefreshUi();
            }

            string currentThreadId = controller.CurrentConversationThreadId ?? string.Empty;
            if (!string.Equals(lastObservedThreadId, currentThreadId, StringComparison.Ordinal))
            {
                lastObservedThreadId = currentThreadId;
                nextSessionRefreshAt = 0f;
            }

            if (!isRefreshingSessions && Time.unscaledTime >= nextSessionRefreshAt)
            {
                nextSessionRefreshAt = Time.unscaledTime + SessionRefreshIntervalSeconds;
                _ = RefreshSessionsAsync();
            }
        }

        private void RebuildPanelIfLegacyLayoutDetected()
        {
            ResolveCanvas();
            bool usesLegacySidebarLayout = panelRoot != null &&
                                          (sidebarSection == null ||
                                           sidebarSection.GetComponent<ScrollRect>() == null ||
                                           sidebarContentRoot == null ||
                                           sidebarContentRoot == sidebarSection ||
                                           sidebarScrollRect == null);
            bool usesLegacyEditorDropdownLayout = panelRoot != null &&
                                                  (preferredEditorDropdownContainer == null ||
                                                   preferredEditorDropdownContainer.GetComponent<ScrollRect>() == null ||
                                                   preferredEditorDropdownContainer.parent != editorCard);

            if (panelRoot != null &&
                !usesLegacySidebarLayout &&
                !usesLegacyEditorDropdownLayout)
            {
                return;
            }

            if (panelRoot != null)
            {
                DestroyPanelGameObject(panelRoot.gameObject);
                ResetBuiltPanelReferences();
                return;
            }

            if (targetCanvas == null)
            {
                return;
            }

            Transform existingPanel = targetCanvas.transform.Find("ConversationShellPanel");
            if (existingPanel != null)
            {
                DestroyPanelGameObject(existingPanel.gameObject);
            }
        }

        private void ResetBuiltPanelReferences()
        {
            panelRoot = null;
            sidebarSection = null;
            sidebarViewport = null;
            sidebarContentRoot = null;
            sidebarScrollRect = null;
            contentSection = null;
            overviewCard = null;
            modeCard = null;
            editorCard = null;
            actionsCard = null;
            historyCard = null;
            conversationCard = null;
            composerCard = null;
            canvasGroup = null;
            modeButtonGrid = null;
            actionsButtonGrid = null;
            composerButtonGrid = null;
            modeCardTitle = null;
            editorCardTitle = null;
            actionsCardTitle = null;
            historyCardTitle = null;
            statusLabel = null;
            threadLabel = null;
            modeLabel = null;
            modelLabel = null;
            preferredEditorLabel = null;
            fileGenerationPermissionLabel = null;
            conversationText = null;
            conversationScrollRect = null;
            conversationContent = null;
            conversationViewport = null;
            emptySessionsLabel = null;
            inputField = null;
            recordButton = null;
            sendButton = null;
            newConversationButton = null;
            returnCurrentButton = null;
            preferredEditorSelectorButton = null;
            preferredEditorDropdownBackdrop = null;
            preferredEditorSelectorBadge = null;
            preferredEditorSelectorText = null;
            preferredEditorSelectorChevron = null;
            preferredEditorDropdownContainer = null;
            preferredEditorDropdownContent = null;
            preferredEditorDropdownScrollRect = null;
            preferredEditorDropdownExpanded = false;
            preferredEditorDropdownVisible = false;
            directFileGenerationPermissionButton = null;
            overwriteExistingFilesPermissionButton = null;
            multiFileGenerationPermissionButton = null;
            directFileGenerationPermissionButtonLabel = null;
            overwriteExistingFilesPermissionButtonLabel = null;
            multiFileGenerationPermissionButtonLabel = null;
            sessionListContainer = null;
            modeButtons.Clear();
            modeButtonLabels.Clear();
            preferredEditorButtons.Clear();
            preferredEditorButtonLabels.Clear();
            preferredEditorButtonCheckmarks.Clear();
            preferredEditorButtonValues.Clear();
            sessionButtons.Clear();
            sessionButtonLabels.Clear();
            compactSidebarLayout = false;
        }

        private static void DestroyPanelGameObject(GameObject panelObject)
        {
            if (panelObject == null)
            {
                return;
            }

            panelObject.SetActive(false);

            if (Application.isPlaying)
            {
                Destroy(panelObject);
            }
            else
            {
                DestroyImmediate(panelObject);
            }
        }

        private void EnsureBuilt()
        {
            if (panelRoot != null)
            {
                return;
            }

            ResolveCanvas();
            if (targetCanvas == null)
            {
                return;
            }

            GameObject root = new GameObject("ConversationShellPanel", typeof(RectTransform), typeof(CanvasGroup), typeof(Image));
            root.transform.SetParent(targetCanvas.transform, false);
            panelRoot = root.GetComponent<RectTransform>();
            panelRoot.anchorMin = new Vector2(0.03f, 0.04f);
            panelRoot.anchorMax = new Vector2(0.97f, 0.96f);
            panelRoot.offsetMin = Vector2.zero;
            panelRoot.offsetMax = Vector2.zero;
            panelRoot.SetAsLastSibling();

            canvasGroup = root.GetComponent<CanvasGroup>();

            Image background = root.GetComponent<Image>();
            background.color = ShellBackdropColor;

            HorizontalLayoutGroup horizontalLayout = root.AddComponent<HorizontalLayoutGroup>();
            horizontalLayout.spacing = 18f;
            horizontalLayout.padding = new RectOffset(22, 22, 22, 22);
            horizontalLayout.childForceExpandWidth = true;
            horizontalLayout.childForceExpandHeight = true;
            horizontalLayout.childControlWidth = true;
            horizontalLayout.childControlHeight = true;

            GameObject sidebar = CreateScrollablePanelSection(
                root.transform,
                "Sidebar",
                ShellSidebarColor,
                320f,
                out sidebarViewport,
                out sidebarContentRoot,
                out sidebarScrollRect);
            GameObject content = CreatePanelSection(root.transform, "Content", ShellContentColor, 0f);
            sidebarSection = sidebar.GetComponent<RectTransform>();
            contentSection = content.GetComponent<RectTransform>();

            BuildSidebar(sidebarContentRoot);
            BuildContent(contentSection);
            RebuildPreferredEditorButtons(forceRebuild: true);
            ApplyFont(fontOverride);
            RefreshUi();
            RefreshSidebarLayout(snapToTop: true);
            LayoutRebuilder.ForceRebuildLayoutImmediate(panelRoot);
        }

        private void ResolveCanvas()
        {
            if (targetCanvas != null)
            {
                return;
            }

            targetCanvas = GetComponentInParent<Canvas>() ?? FindObjectOfType<Canvas>();
            if (targetCanvas != null)
            {
                return;
            }

            GameObject canvasObject = new GameObject(
                "ConversationShellCanvas",
                typeof(Canvas),
                typeof(CanvasScaler),
                typeof(GraphicRaycaster));
            Canvas createdCanvas = canvasObject.GetComponent<Canvas>();
            createdCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            createdCanvas.sortingOrder = 80;

            CanvasScaler scaler = canvasObject.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1280f, 720f);
            scaler.matchWidthOrHeight = 0.5f;

            targetCanvas = createdCanvas;
        }

        private static GameObject CreatePanelSection(Transform parent, string name, Color color, float preferredWidth)
        {
            GameObject section = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            section.transform.SetParent(parent, false);
            Image sectionImage = section.GetComponent<Image>();
            sectionImage.color = color;
            ApplySoftOutline(section);

            LayoutElement layoutElement = section.GetComponent<LayoutElement>();
            if (preferredWidth > 0f)
            {
                layoutElement.preferredWidth = preferredWidth;
                layoutElement.flexibleWidth = 0f;
            }
            else
            {
                layoutElement.flexibleWidth = 1f;
            }

            layoutElement.minWidth = preferredWidth > 0f ? preferredWidth : 0f;

            VerticalLayoutGroup verticalLayout = section.AddComponent<VerticalLayoutGroup>();
            verticalLayout.padding = new RectOffset(18, 18, 18, 18);
            verticalLayout.spacing = 16f;
            verticalLayout.childControlWidth = true;
            verticalLayout.childControlHeight = true;
            verticalLayout.childForceExpandWidth = true;
            verticalLayout.childForceExpandHeight = false;
            return section;
        }

        private static GameObject CreateScrollablePanelSection(
            Transform parent,
            string name,
            Color color,
            float preferredWidth,
            out RectTransform viewport,
            out RectTransform content,
            out ScrollRect scrollRect)
        {
            GameObject section = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(LayoutElement), typeof(ScrollRect));
            section.transform.SetParent(parent, false);

            Image sectionImage = section.GetComponent<Image>();
            sectionImage.color = color;
            ApplySoftOutline(section);

            LayoutElement layoutElement = section.GetComponent<LayoutElement>();
            layoutElement.preferredWidth = preferredWidth;
            layoutElement.minWidth = preferredWidth;
            layoutElement.flexibleWidth = 0f;

            viewport = new GameObject("Viewport", typeof(RectTransform), typeof(Image), typeof(RectMask2D)).GetComponent<RectTransform>();
            viewport.SetParent(section.transform, false);
            viewport.anchorMin = Vector2.zero;
            viewport.anchorMax = Vector2.one;
            viewport.offsetMin = Vector2.zero;
            viewport.offsetMax = Vector2.zero;
            viewport.GetComponent<Image>().color = MaskHitAreaColor;

            content = new GameObject(
                "Content",
                typeof(RectTransform),
                typeof(VerticalLayoutGroup),
                typeof(ContentSizeFitter)).GetComponent<RectTransform>();
            content.SetParent(viewport, false);
            content.anchorMin = new Vector2(0f, 1f);
            content.anchorMax = new Vector2(1f, 1f);
            content.pivot = new Vector2(0.5f, 1f);
            content.anchoredPosition = Vector2.zero;
            content.offsetMin = new Vector2(0f, content.offsetMin.y);
            content.offsetMax = new Vector2(0f, 0f);

            VerticalLayoutGroup verticalLayout = content.GetComponent<VerticalLayoutGroup>();
            verticalLayout.padding = new RectOffset(18, 18, 18, 18);
            verticalLayout.spacing = 16f;
            verticalLayout.childControlWidth = true;
            verticalLayout.childControlHeight = true;
            verticalLayout.childForceExpandWidth = true;
            verticalLayout.childForceExpandHeight = false;

            ContentSizeFitter fitter = content.GetComponent<ContentSizeFitter>();
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;

            scrollRect = section.GetComponent<ScrollRect>();
            scrollRect.viewport = viewport;
            scrollRect.content = content;
            scrollRect.horizontal = false;
            scrollRect.vertical = true;
            scrollRect.movementType = ScrollRect.MovementType.Clamped;
            scrollRect.scrollSensitivity = 24f;

            return section;
        }

        private void BuildSidebar(RectTransform parent)
        {
            overviewCard = CreateSectionCard(
                parent,
                "SessionOverviewCard",
                ShellCardStrongColor,
                16,
                16,
                10f);
            CreateLabel(overviewCard, "当前会话", 28f, FontStyles.Bold);
            statusLabel = CreateAutoHeightLabel(overviewCard, "正在初始化...", 17f, FontStyles.Normal, 52f);
            modeLabel = CreateAutoHeightLabel(overviewCard, "模式：聊天", 18f, FontStyles.Normal, 26f);
            threadLabel = CreateAutoHeightLabel(overviewCard, "线程：-", 16f, FontStyles.Normal, 42f);
            threadLabel.enableAutoSizing = true;
            threadLabel.fontSizeMin = 11f;
            threadLabel.fontSizeMax = 16f;
            threadLabel.overflowMode = TextOverflowModes.Overflow;
            modelLabel = CreateAutoHeightLabel(overviewCard, "模型：-", 16f, FontStyles.Normal, 26f);

            editorCard = CreateSectionCard(
                parent,
                "EditorCard",
                ShellCardColor,
                16,
                16,
                10f);
            editorCardTitle = CreateLabel(editorCard, "代码编辑器", 20f, FontStyles.Bold);
            preferredEditorLabel = CreateAutoHeightLabel(editorCard, "代码编辑器：自动", 16f, FontStyles.Normal, 26f);
            preferredEditorSelectorButton = CreatePreferredEditorSelector(editorCard);
            preferredEditorDropdownContainer = CreatePreferredEditorDropdown(editorCard);
            fileGenerationPermissionLabel = CreateAutoHeightLabel(
                editorCard,
                "文件生成权限：单个新文件可直接生成，覆盖和多文件默认先确认。",
                15f,
                FontStyles.Normal,
                44f);
            directFileGenerationPermissionButton = CreateFileGenerationPermissionButton(
                editorCard,
                "新文件直接生成：开启",
                async () => await controller.SetDirectFileGenerationEnabledAsync(!controller.DirectFileGenerationEnabled));
            overwriteExistingFilesPermissionButton = CreateFileGenerationPermissionButton(
                editorCard,
                "覆盖已有文件：需确认",
                async () => await controller.SetAllowOverwriteExistingFilesDirectlyAsync(!controller.AllowOverwriteExistingFilesDirectly),
                childOption: true);
            multiFileGenerationPermissionButton = CreateFileGenerationPermissionButton(
                editorCard,
                "一次生成多个文件：需确认",
                async () => await controller.SetAllowMultiFileGenerationDirectlyAsync(!controller.AllowMultiFileGenerationDirectly),
                childOption: true);
            directFileGenerationPermissionButtonLabel = directFileGenerationPermissionButton != null
                ? directFileGenerationPermissionButton.GetComponentInChildren<TextMeshProUGUI>()
                : null;
            overwriteExistingFilesPermissionButtonLabel = overwriteExistingFilesPermissionButton != null
                ? overwriteExistingFilesPermissionButton.GetComponentInChildren<TextMeshProUGUI>()
                : null;
            multiFileGenerationPermissionButtonLabel = multiFileGenerationPermissionButton != null
                ? multiFileGenerationPermissionButton.GetComponentInChildren<TextMeshProUGUI>()
                : null;

            modeCard = CreateSectionCard(
                parent,
                "ModeCard",
                ShellCardColor,
                16,
                16,
                10f);
            modeCardTitle = CreateLabel(modeCard, "模式切换", 20f, FontStyles.Bold);
            RectTransform modeContainer = CreateHorizontalScrollButtonRow(modeCard, "ModeButtons", 96f, 42f);
            modeButtonGrid = null;
            CreateModeButton(modeContainer, "陪伴", SessionModes.Companion);
            CreateModeButton(modeContainer, "聊天", SessionModes.Chat);
            CreateModeButton(modeContainer, "编程", SessionModes.Coding);

            actionsCard = CreateSectionCard(
                parent,
                "ActionsCard",
                ShellCardColor,
                16,
                16,
                10f);
            actionsCardTitle = CreateLabel(actionsCard, "快捷操作", 20f, FontStyles.Bold);
            RectTransform actions = CreateHorizontalScrollButtonRow(actionsCard, "ActionButtons", 148f, 40f);
            actionsButtonGrid = null;
            newConversationButton = CreateActionButton(actions, "新建对话", async () => await controller.StartNewConversationAsync());
            returnCurrentButton = CreateActionButton(actions, "回到当前", async () => await controller.ReturnToCurrentConversationAsync());
            CreateActionButton(actions, "完整历史", async () => await controller.OpenControlSurfaceAsync("history"));
            CreateActionButton(actions, "设置", async () => await controller.OpenControlSurfaceAsync("settings"));
            CreateActionButton(actions, "任务", async () => await controller.OpenControlSurfaceAsync("tasks"));

            historyCard = CreateSectionCard(
                parent,
                "RecentSessionsCard",
                ShellCardColor,
                16,
                16,
                10f);
            historyCardTitle = CreateLabel(historyCard, "最近会话", 20f, FontStyles.Bold);
            sessionListContainer = CreateScrollableVerticalList(historyCard, "RecentSessions");
            emptySessionsLabel = CreateLabel(sessionListContainer, "暂无会话。", 18f, FontStyles.Italic);
        }

        private void BuildContent(RectTransform parent)
        {
            conversationCard = CreateSectionCard(
                parent,
                "ConversationCard",
                ShellCardStrongColor,
                18,
                18,
                14f,
                minHeight: 220f,
                flexibleHeight: 1f);
            CreateLabel(conversationCard, "当前对话", 28f, FontStyles.Bold);
            conversationText = CreateConversationDisplay(conversationCard);

            composerCard = CreateSectionCard(
                parent,
                "ComposerCard",
                ShellCardStrongColor,
                18,
                18,
                12f);
            CreateLabel(composerCard, "输入与操作", 20f, FontStyles.Bold);
            inputField = CreateInputField(composerCard, "和爱莉聊聊，或说“打开历史 / 切到编程模式”");

            RectTransform buttonRow = CreateGridButtonRow(composerCard, "InputButtons", 3, 128f, 44f, 1);
            composerButtonGrid = buttonRow.GetComponent<GridLayoutGroup>();
            recordButton = CreateActionButton(buttonRow, "开始录音", async () => await controller.ToggleRecordingFromShellAsync());
            sendButton = CreateActionButton(buttonRow, "发送", async () =>
            {
                string text = inputField != null ? inputField.text : string.Empty;
                if (inputField != null)
                {
                    inputField.text = string.Empty;
                }

                await controller.SubmitTextFromShellAsync(text);
            });
            CreateActionButton(buttonRow, "打开控制台", async () => await controller.OpenControlSurfaceAsync("conversation"));
        }

        private void RefreshUi()
        {
            if (controller == null)
            {
                return;
            }

            bool layoutDirty = false;
            bool conversationChanged = false;
            bool conversationThreadChanged = false;
            bool conversationLayoutChanged = false;
            bool shouldAutoScrollConversation = keepConversationPinnedToBottom;
            bool shouldRestoreConversationScroll = false;
            float preservedConversationScrollOffset = 0f;

            if (statusLabel != null)
            {
                statusLabel.text = controller.CurrentStatusText;
                layoutDirty |= RefreshDynamicLabelHeight(statusLabel, 52f);
            }

            if (threadLabel != null)
            {
                string threadId = controller.CurrentConversationThreadId;
                threadLabel.text = string.IsNullOrWhiteSpace(threadId)
                    ? "线程：未激活"
                    : $"线程：{FormatThreadId(threadId)}";
                layoutDirty |= RefreshDynamicLabelHeight(threadLabel, 42f);
            }

            if (modeLabel != null)
            {
                modeLabel.text = $"模式：{controller.CurrentSessionModeDisplayName}";
                layoutDirty |= RefreshDynamicLabelHeight(modeLabel, 30f);
            }

            if (modelLabel != null)
            {
                modelLabel.text = $"模型：{controller.CurrentChatModelDisplayName}";
                layoutDirty |= RefreshDynamicLabelHeight(modelLabel, 30f);
            }

            if (preferredEditorLabel != null)
            {
                preferredEditorLabel.text = $"代码编辑器：{controller.PreferredCodeEditorDisplayName}";
                layoutDirty |= RefreshDynamicLabelHeight(preferredEditorLabel, 30f);
            }

            if (fileGenerationPermissionLabel != null)
            {
                fileGenerationPermissionLabel.text = BuildFileGenerationPermissionSummary(
                    controller.DirectFileGenerationEnabled,
                    controller.AllowOverwriteExistingFilesDirectly,
                    controller.AllowMultiFileGenerationDirectly);
                layoutDirty |= RefreshDynamicLabelHeight(fileGenerationPermissionLabel, 44f);
            }

            RebuildPreferredEditorButtons();
            if (preferredEditorButtons.Count <= 0)
            {
                preferredEditorDropdownExpanded = false;
            }

            if (preferredEditorSelectorBadge != null)
            {
                preferredEditorSelectorBadge.text = BuildPreferredEditorBadgeText(controller.PreferredCodeEditorDisplayName);
            }

            if (preferredEditorSelectorText != null)
            {
                preferredEditorSelectorText.text = controller.PreferredCodeEditorDisplayName;
            }

            if (preferredEditorSelectorChevron != null)
            {
                preferredEditorSelectorChevron.text = preferredEditorDropdownExpanded ? "▴" : "▾";
            }

            if (preferredEditorSelectorButton != null)
            {
                ColorBlock colors = preferredEditorSelectorButton.colors;
                colors.normalColor = preferredEditorDropdownExpanded
                    ? GlassButtonHoverColor
                    : GlassButtonColor;
                colors.highlightedColor = GlassButtonHoverColor;
                colors.pressedColor = GlassButtonPressedColor;
                colors.selectedColor = colors.normalColor;
                preferredEditorSelectorButton.colors = colors;
            }

            UpdateFileGenerationPermissionButton(
                directFileGenerationPermissionButton,
                directFileGenerationPermissionButtonLabel,
                $"新文件直接生成：{(controller.DirectFileGenerationEnabled ? "开启" : "关闭")}",
                controller.DirectFileGenerationEnabled,
                controller.CanConfigureFileGenerationPermissions);
            UpdateFileGenerationPermissionButton(
                overwriteExistingFilesPermissionButton,
                overwriteExistingFilesPermissionButtonLabel,
                $"覆盖已有文件：{(controller.AllowOverwriteExistingFilesDirectly ? "直接覆盖" : "需确认")}",
                controller.DirectFileGenerationEnabled && controller.AllowOverwriteExistingFilesDirectly,
                controller.CanConfigureFileGenerationPermissions && controller.DirectFileGenerationEnabled);
            UpdateFileGenerationPermissionButton(
                multiFileGenerationPermissionButton,
                multiFileGenerationPermissionButtonLabel,
                $"一次生成多个文件：{(controller.AllowMultiFileGenerationDirectly ? "直接生成" : "需确认")}",
                controller.DirectFileGenerationEnabled && controller.AllowMultiFileGenerationDirectly,
                controller.CanConfigureFileGenerationPermissions && controller.DirectFileGenerationEnabled);

            layoutDirty |= ApplyResponsiveLayout();

            UpdatePreferredEditorDropdownState();

            if (conversationText != null)
            {
                string currentConversationThreadId = controller.CurrentConversationThreadId ?? string.Empty;
                conversationThreadChanged = !string.Equals(
                    lastRenderedConversationThreadId,
                    currentConversationThreadId,
                    StringComparison.Ordinal);
                if (conversationThreadChanged)
                {
                    lastRenderedConversationThreadId = currentConversationThreadId;
                    lastConversationLayoutWidth = -1f;
                    keepConversationPinnedToBottom = true;
                }

                shouldAutoScrollConversation = keepConversationPinnedToBottom || conversationThreadChanged;
                preservedConversationScrollOffset = GetConversationScrollOffset();
                shouldRestoreConversationScroll = !shouldAutoScrollConversation && IsConversationScrollable();

                string transcript = controller.CurrentConversationPanelText;
                string nextText = string.IsNullOrWhiteSpace(transcript) ? "当前会话还没有内容。" : transcript;
                if (!string.Equals(lastRenderedConversationText, nextText, StringComparison.Ordinal))
                {
                    lastRenderedConversationText = nextText;
                    conversationText.text = nextText;
                    conversationText.ForceMeshUpdate();
                    conversationChanged = true;
                }

                float conversationLayoutWidth = GetConversationLayoutWidth();
                if (conversationChanged ||
                    Mathf.Abs(lastConversationLayoutWidth - conversationLayoutWidth) > 0.5f)
                {
                    lastConversationLayoutWidth = conversationLayoutWidth;
                    UpdateConversationLayout(conversationLayoutWidth);
                    layoutDirty = true;
                    conversationLayoutChanged = true;
                }
            }

            if (recordButton != null)
            {
                TextMeshProUGUI label = recordButton.GetComponentInChildren<TextMeshProUGUI>();
                if (label != null)
                {
                    label.text = controller.IsRecordingActive ? "停止录音" : "开始录音";
                }
            }

            for (int index = 0; index < modeButtons.Count; index++)
            {
                Button button = modeButtons[index];
                TextMeshProUGUI label = modeButtonLabels[index];
                ConversationModeMarker marker = button.GetComponent<ConversationModeMarker>();
                bool selected = marker != null &&
                                string.Equals(controller.CurrentSessionMode, marker.Mode, StringComparison.OrdinalIgnoreCase);
                ColorBlock colors = button.colors;
                colors.normalColor = selected ? GlassButtonSelectedColor : GlassButtonColor;
                colors.highlightedColor = selected ? GlassButtonSelectedHoverColor : GlassButtonHoverColor;
                colors.pressedColor = selected ? GlassButtonSelectedHoverColor : GlassButtonPressedColor;
                colors.selectedColor = colors.highlightedColor;
                button.colors = colors;
                if (label != null)
                {
                    label.color = selected ? new Color(0.16f, 0.12f, 0.1f, 1f) : TextPrimaryColor;
                }
            }

            for (int index = 0; index < preferredEditorButtons.Count; index++)
            {
                Button button = preferredEditorButtons[index];
                TextMeshProUGUI label = preferredEditorButtonLabels[index];
                TextMeshProUGUI checkmark = index < preferredEditorButtonCheckmarks.Count
                    ? preferredEditorButtonCheckmarks[index]
                    : null;
                string editorValue = preferredEditorButtonValues[index];
                bool selected = PreferredCodeEditors.EqualsSelection(
                    controller.PreferredCodeEditor,
                    editorValue);
                ColorBlock colors = button.colors;
                colors.normalColor = selected ? GlassButtonSelectedColor : GlassButtonColor;
                colors.highlightedColor = selected ? GlassButtonSelectedHoverColor : GlassButtonHoverColor;
                colors.pressedColor = selected ? GlassButtonSelectedHoverColor : GlassButtonPressedColor;
                colors.selectedColor = colors.highlightedColor;
                button.colors = colors;
                if (label != null)
                {
                    label.color = selected
                        ? new Color(0.18f, 0.12f, 0.09f, 1f)
                        : TextPrimaryColor;
                }

                if (checkmark != null)
                {
                    checkmark.color = selected
                        ? new Color(0.22f, 0.14f, 0.1f, 1f)
                        : TextSecondaryColor;
                }
            }

            if (layoutDirty)
            {
                RefreshSidebarLayout();
                if (panelRoot != null)
                {
                    Canvas.ForceUpdateCanvases();
                    LayoutRebuilder.ForceRebuildLayoutImmediate(panelRoot);
                }
            }

            if (conversationChanged || conversationThreadChanged || conversationLayoutChanged)
            {
                if (shouldAutoScrollConversation)
                {
                    ScrollConversationToBottom();
                }
                else if (shouldRestoreConversationScroll)
                {
                    RestoreConversationScrollOffset(preservedConversationScrollOffset);
                }
            }
        }

        private async Task RefreshSessionsAsync()
        {
            if (controller == null || !controller.CanBrowseConversationHistory)
            {
                return;
            }

            isRefreshingSessions = true;
            try
            {
                ConversationHistoryResult result = await controller.GetHistorySessionsAsync(8, 0);
                recentSessions = result != null && result.success && result.sessions != null
                    ? result.sessions
                    : Array.Empty<ConversationSessionSummary>();
                RenderSessionButtons();
            }
            finally
            {
                isRefreshingSessions = false;
            }
        }

        private void RenderSessionButtons()
        {
            if (sessionListContainer == null)
            {
                return;
            }

            for (int index = sessionButtons.Count - 1; index >= 0; index--)
            {
                if (sessionButtons[index] != null)
                {
                    Destroy(sessionButtons[index].gameObject);
                }
            }
            sessionButtons.Clear();
            sessionButtonLabels.Clear();

            if (emptySessionsLabel != null)
            {
                emptySessionsLabel.gameObject.SetActive(recentSessions == null || recentSessions.Length == 0);
            }

            if (recentSessions == null)
            {
                return;
            }

            for (int index = 0; index < recentSessions.Length; index++)
            {
                ConversationSessionSummary session = recentSessions[index];
                if (session == null || string.IsNullOrWhiteSpace(session.thread_id))
                {
                    continue;
                }

                string labelText = $"{ResolveSessionModeLabel(session.mode)} | {ResolveSessionTitle(session)}";
                Button button = CreateSessionButton(sessionListContainer, labelText);
                button.onClick.AddListener(() => _ = controller.ResumeConversationThreadAsync(session.thread_id));
                TextMeshProUGUI sessionLabel = button.GetComponentInChildren<TextMeshProUGUI>();
                ApplyConfiguredFontToLabel(sessionLabel);
                sessionButtons.Add(button);
                sessionButtonLabels.Add(sessionLabel);
            }

            RefreshSidebarLayout();
        }

        private static string ResolveSessionTitle(ConversationSessionSummary session)
        {
            string candidate;
            if (session == null)
            {
                candidate = "会话";
            }
            else if (!string.IsNullOrWhiteSpace(session.display_title))
            {
                candidate = session.display_title;
            }
            else if (!string.IsNullOrWhiteSpace(session.last_message_preview))
            {
                candidate = session.last_message_preview;
            }
            else
            {
                candidate = $"会话 {session.thread_id}";
            }

            string normalized = string.Join(
                " ",
                (candidate ?? string.Empty)
                    .Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                .Trim();
            if (string.IsNullOrWhiteSpace(normalized))
            {
                return "会话";
            }

            if (normalized.Length <= SidebarSessionTitleMaxCharacters)
            {
                return normalized;
            }

            return normalized.Substring(0, SidebarSessionTitleMaxCharacters - 1) + "…";
        }

        private static string ResolveSessionModeLabel(string mode)
        {
            string normalized = SessionModes.Normalize(mode);
            return normalized switch
            {
                SessionModes.Companion => "陪伴",
                SessionModes.Coding => "编程",
                _ => "聊天",
            };
        }

        private void CreateModeButton(RectTransform parent, string label, string mode)
        {
            Button button = CreateSimpleButton(parent, label, 86f, 40f);
            ConversationModeMarker marker = button.gameObject.AddComponent<ConversationModeMarker>();
            marker.Mode = mode;
            button.onClick.AddListener(() => _ = controller.SetSessionModeAsync(mode));
            modeButtons.Add(button);
            modeButtonLabels.Add(button.GetComponentInChildren<TextMeshProUGUI>());
        }

        private Button CreatePreferredEditorSelector(Transform parent)
        {
            GameObject root = new GameObject(
                "PreferredEditorSelector",
                typeof(RectTransform),
                typeof(Image),
                typeof(Button),
                typeof(LayoutElement));
            root.transform.SetParent(parent, false);

            Image background = root.GetComponent<Image>();
            background.color = GlassButtonColor;
            ApplySoftOutline(root);

            Button button = root.GetComponent<Button>();
            ColorBlock colors = button.colors;
            colors.normalColor = background.color;
            colors.highlightedColor = GlassButtonHoverColor;
            colors.pressedColor = GlassButtonPressedColor;
            colors.selectedColor = colors.normalColor;
            button.colors = colors;
            button.onClick.AddListener(TogglePreferredEditorDropdown);

            LayoutElement layout = root.GetComponent<LayoutElement>();
            layout.preferredHeight = 50f;
            layout.minHeight = 50f;

            HorizontalLayoutGroup row = root.AddComponent<HorizontalLayoutGroup>();
            row.padding = new RectOffset(10, 10, 6, 6);
            row.spacing = 8f;
            row.childAlignment = TextAnchor.MiddleLeft;
            row.childControlWidth = true;
            row.childControlHeight = true;
            row.childForceExpandWidth = false;
            row.childForceExpandHeight = false;

            preferredEditorSelectorBadge = CreateSelectorBadge(root.transform);
            preferredEditorSelectorText = CreateSelectorValueLabel(root.transform, "自动");
            preferredEditorSelectorChevron = CreateSelectorChevron(root.transform);
            return button;
        }

        private RectTransform CreatePreferredEditorDropdown(Transform parent)
        {
            GameObject root = new GameObject(
                "PreferredEditorDropdown",
                typeof(RectTransform),
                typeof(Image),
                typeof(LayoutElement),
                typeof(CanvasGroup),
                typeof(NestedScrollRect));
            root.transform.SetParent(parent, false);

            RectTransform rect = root.GetComponent<RectTransform>();
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(1f, 1f);
            rect.pivot = new Vector2(0.5f, 1f);
            rect.anchoredPosition = Vector2.zero;
            rect.sizeDelta = Vector2.zero;

            Image background = root.GetComponent<Image>();
            background.color = new Color(
                ShellCardStrongColor.r,
                ShellCardStrongColor.g,
                ShellCardStrongColor.b,
                0f);
            ApplySoftOutline(root);

            LayoutElement rootLayout = root.GetComponent<LayoutElement>();
            rootLayout.minHeight = 0f;
            rootLayout.preferredHeight = 0f;
            rootLayout.flexibleHeight = 0f;

            CanvasGroup canvasGroup = root.GetComponent<CanvasGroup>();
            canvasGroup.alpha = 0f;
            canvasGroup.interactable = false;
            canvasGroup.blocksRaycasts = false;

            RectTransform viewport = new GameObject(
                "Viewport",
                typeof(RectTransform),
                typeof(Image),
                typeof(RectMask2D)).GetComponent<RectTransform>();
            viewport.SetParent(root.transform, false);
            viewport.anchorMin = Vector2.zero;
            viewport.anchorMax = Vector2.one;
            viewport.offsetMin = new Vector2(8f, 8f);
            viewport.offsetMax = new Vector2(-8f, -8f);
            viewport.GetComponent<Image>().color = MaskHitAreaColor;

            preferredEditorDropdownContent = new GameObject(
                "Content",
                typeof(RectTransform),
                typeof(VerticalLayoutGroup),
                typeof(ContentSizeFitter)).GetComponent<RectTransform>();
            preferredEditorDropdownContent.SetParent(viewport, false);
            preferredEditorDropdownContent.anchorMin = new Vector2(0f, 1f);
            preferredEditorDropdownContent.anchorMax = new Vector2(1f, 1f);
            preferredEditorDropdownContent.pivot = new Vector2(0.5f, 1f);
            preferredEditorDropdownContent.anchoredPosition = Vector2.zero;
            preferredEditorDropdownContent.offsetMin = new Vector2(0f, preferredEditorDropdownContent.offsetMin.y);
            preferredEditorDropdownContent.offsetMax = new Vector2(0f, 0f);

            VerticalLayoutGroup layout = preferredEditorDropdownContent.GetComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(8, 8, 8, 8);
            layout.spacing = 6f;
            layout.childAlignment = TextAnchor.UpperLeft;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;

            ContentSizeFitter fitter = preferredEditorDropdownContent.GetComponent<ContentSizeFitter>();
            fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            NestedScrollRect nestedScrollRect = root.GetComponent<NestedScrollRect>();
            if (nestedScrollRect != null)
            {
                nestedScrollRect.ParentScrollRect = sidebarScrollRect;
            }

            preferredEditorDropdownScrollRect = nestedScrollRect;
            preferredEditorDropdownScrollRect.viewport = viewport;
            preferredEditorDropdownScrollRect.content = preferredEditorDropdownContent;
            preferredEditorDropdownScrollRect.horizontal = false;
            preferredEditorDropdownScrollRect.vertical = true;
            preferredEditorDropdownScrollRect.movementType = ScrollRect.MovementType.Clamped;
            preferredEditorDropdownScrollRect.scrollSensitivity = 22f;
            preferredEditorDropdownScrollRect.enabled = false;
            return rect;
        }

        private Button CreatePreferredEditorDropdownBackdrop(Transform parent)
        {
            GameObject root = new GameObject(
                "PreferredEditorDropdownBackdrop",
                typeof(RectTransform),
                typeof(Image),
                typeof(Button));
            root.transform.SetParent(parent, false);

            RectTransform rect = root.GetComponent<RectTransform>();
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;

            Image background = root.GetComponent<Image>();
            background.color = new Color(0f, 0f, 0f, 0.001f);

            Button button = root.GetComponent<Button>();
            ColorBlock colors = button.colors;
            colors.normalColor = background.color;
            colors.highlightedColor = background.color;
            colors.pressedColor = background.color;
            colors.selectedColor = background.color;
            button.colors = colors;
            button.onClick.AddListener(CollapsePreferredEditorDropdown);

            root.SetActive(false);
            return button;
        }

        private TextMeshProUGUI CreateSelectorBadge(Transform parent)
        {
            GameObject root = new GameObject(
                "Badge",
                typeof(RectTransform),
                typeof(Image),
                typeof(LayoutElement));
            root.transform.SetParent(parent, false);

            Image background = root.GetComponent<Image>();
            background.color = GlassBadgeColor;

            LayoutElement layout = root.GetComponent<LayoutElement>();
            layout.preferredWidth = 28f;
            layout.preferredHeight = 28f;
            layout.minWidth = 28f;
            layout.minHeight = 28f;

            TextMeshProUGUI label = new GameObject("Text", typeof(RectTransform), typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>();
            label.transform.SetParent(root.transform, false);
            label.rectTransform.anchorMin = Vector2.zero;
            label.rectTransform.anchorMax = Vector2.one;
            label.rectTransform.offsetMin = Vector2.zero;
            label.rectTransform.offsetMax = Vector2.zero;
            label.alignment = TextAlignmentOptions.Center;
            label.fontSize = 12f;
            label.fontStyle = FontStyles.Bold;
            label.color = TextPrimaryColor;
            label.raycastTarget = false;
            label.text = "A";
            ApplyConfiguredFontToLabel(label);
            return label;
        }

        private TextMeshProUGUI CreateSelectorValueLabel(Transform parent, string text)
        {
            GameObject root = new GameObject(
                "Value",
                typeof(RectTransform),
                typeof(TextMeshProUGUI),
                typeof(LayoutElement));
            root.transform.SetParent(parent, false);

            LayoutElement layout = root.GetComponent<LayoutElement>();
            layout.flexibleWidth = 1f;
            layout.minWidth = 0f;

            TextMeshProUGUI label = root.GetComponent<TextMeshProUGUI>();
            label.text = text;
            label.fontSize = 16f;
            label.color = TextPrimaryColor;
            label.alignment = TextAlignmentOptions.MidlineLeft;
            label.enableWordWrapping = false;
            label.overflowMode = TextOverflowModes.Ellipsis;
            label.raycastTarget = false;
            ApplyConfiguredFontToLabel(label);
            return label;
        }

        private TextMeshProUGUI CreateSelectorChevron(Transform parent)
        {
            GameObject root = new GameObject(
                "Chevron",
                typeof(RectTransform),
                typeof(TextMeshProUGUI),
                typeof(LayoutElement));
            root.transform.SetParent(parent, false);

            LayoutElement layout = root.GetComponent<LayoutElement>();
            layout.preferredWidth = 20f;
            layout.minWidth = 20f;

            TextMeshProUGUI label = root.GetComponent<TextMeshProUGUI>();
            label.text = "▾";
            label.fontSize = 18f;
            label.color = TextSecondaryColor;
            label.alignment = TextAlignmentOptions.Center;
            label.enableWordWrapping = false;
            label.raycastTarget = false;
            ApplyConfiguredFontToLabel(label);
            return label;
        }

        private void TogglePreferredEditorDropdown()
        {
            if (preferredEditorButtons.Count <= 0)
            {
                preferredEditorDropdownExpanded = false;
                UpdatePreferredEditorDropdownState();
                return;
            }

            preferredEditorDropdownExpanded = !preferredEditorDropdownExpanded;
            UpdatePreferredEditorDropdownState();
        }

        private void CollapsePreferredEditorDropdown()
        {
            if (!preferredEditorDropdownExpanded)
            {
                return;
            }

            preferredEditorDropdownExpanded = false;
            UpdatePreferredEditorDropdownState();
        }

        private void SetPreferredEditorAndCollapse(string editor)
        {
            CollapsePreferredEditorDropdown();
            _ = controller.SetPreferredCodeEditorAsync(editor);
        }

        private static string BuildFileGenerationPermissionSummary(
            bool directFileGenerationEnabled,
            bool allowOverwriteExistingFilesDirectly,
            bool allowMultiFileGenerationDirectly)
        {
            if (!directFileGenerationEnabled)
            {
                return "文件生成权限：当前所有文件落盘都会先请求确认。";
            }

            string overwriteSummary = allowOverwriteExistingFilesDirectly
                ? "覆盖已有文件可直接落盘"
                : "覆盖已有文件需确认";
            string multiFileSummary = allowMultiFileGenerationDirectly
                ? "多文件可直接生成"
                : "多文件生成需确认";
            return $"文件生成权限：单个新文件可直接生成，{overwriteSummary}，{multiFileSummary}。";
        }

        private Button CreateFileGenerationPermissionButton(
            Transform parent,
            string text,
            Func<Task> onClickAsync,
            bool childOption = false)
        {
            GameObject buttonObject = new GameObject(
                childOption ? "FileGenerationPermissionChildButton" : "FileGenerationPermissionButton",
                typeof(RectTransform),
                typeof(Image),
                typeof(Button),
                typeof(LayoutElement));
            buttonObject.transform.SetParent(parent, false);

            Image image = buttonObject.GetComponent<Image>();
            image.color = GlassButtonColor;
            ApplySoftOutline(buttonObject);

            Button button = buttonObject.GetComponent<Button>();
            ColorBlock colors = button.colors;
            colors.normalColor = image.color;
            colors.highlightedColor = GlassButtonHoverColor;
            colors.pressedColor = GlassButtonPressedColor;
            colors.selectedColor = colors.highlightedColor;
            button.colors = colors;
            button.onClick.AddListener(() => _ = onClickAsync());

            LayoutElement layoutElement = buttonObject.GetComponent<LayoutElement>();
            layoutElement.preferredHeight = 36f;
            layoutElement.minHeight = 36f;
            layoutElement.flexibleWidth = 1f;

            HorizontalLayoutGroup row = buttonObject.AddComponent<HorizontalLayoutGroup>();
            row.padding = new RectOffset(childOption ? 18 : 10, 10, 6, 6);
            row.spacing = 8f;
            row.childAlignment = TextAnchor.MiddleLeft;
            row.childControlWidth = true;
            row.childControlHeight = true;
            row.childForceExpandWidth = false;
            row.childForceExpandHeight = false;

            TextMeshProUGUI label = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>();
            label.transform.SetParent(buttonObject.transform, false);
            label.rectTransform.anchorMin = Vector2.zero;
            label.rectTransform.anchorMax = Vector2.one;
            label.rectTransform.offsetMin = Vector2.zero;
            label.rectTransform.offsetMax = Vector2.zero;
            label.text = text;
            label.alignment = TextAlignmentOptions.MidlineLeft;
            label.fontSize = 15f;
            label.enableAutoSizing = false;
            label.enableWordWrapping = false;
            label.overflowMode = TextOverflowModes.Ellipsis;
            label.color = TextPrimaryColor;
            label.raycastTarget = false;
            ApplyConfiguredFontToLabel(label);
            return button;
        }

        private void UpdateFileGenerationPermissionButton(
            Button button,
            TextMeshProUGUI label,
            string text,
            bool selected,
            bool interactive)
        {
            if (button == null)
            {
                return;
            }

            Color baseColor = interactive
                ? (selected ? GlassButtonSelectedColor : GlassButtonColor)
                : new Color(GlassButtonColor.r, GlassButtonColor.g, GlassButtonColor.b, GlassButtonColor.a * 0.55f);
            Color hoverColor = interactive
                ? (selected ? GlassButtonSelectedHoverColor : GlassButtonHoverColor)
                : baseColor;
            Color pressedColor = interactive
                ? (selected ? GlassButtonSelectedHoverColor : GlassButtonPressedColor)
                : baseColor;

            Image background = button.GetComponent<Image>();
            if (background != null)
            {
                background.color = baseColor;
            }

            ColorBlock colors = button.colors;
            colors.normalColor = baseColor;
            colors.highlightedColor = hoverColor;
            colors.pressedColor = pressedColor;
            colors.selectedColor = hoverColor;
            button.colors = colors;
            button.interactable = interactive;

            if (label != null)
            {
                label.text = text;
                label.color = interactive
                    ? (selected ? new Color(0.18f, 0.12f, 0.09f, 1f) : TextPrimaryColor)
                    : new Color(TextSecondaryColor.r, TextSecondaryColor.g, TextSecondaryColor.b, 0.68f);
            }
        }

        private void CreatePreferredEditorButton(RectTransform parent, string label, string editor)
        {
            GameObject root = new GameObject(
                "EditorOption",
                typeof(RectTransform),
                typeof(Image),
                typeof(Button),
                typeof(LayoutElement));
            root.transform.SetParent(parent, false);

            Image background = root.GetComponent<Image>();
            background.color = GlassButtonColor;
            ApplySoftOutline(root);

            Button button = root.GetComponent<Button>();
            ColorBlock colors = button.colors;
            colors.normalColor = background.color;
            colors.highlightedColor = GlassButtonHoverColor;
            colors.pressedColor = GlassButtonPressedColor;
            colors.selectedColor = colors.highlightedColor;
            button.colors = colors;

            LayoutElement layout = root.GetComponent<LayoutElement>();
            layout.preferredHeight = 36f;
            layout.minHeight = 36f;
            layout.flexibleWidth = 1f;

            HorizontalLayoutGroup row = root.AddComponent<HorizontalLayoutGroup>();
            row.padding = new RectOffset(10, 10, 6, 6);
            row.spacing = 8f;
            row.childAlignment = TextAnchor.MiddleLeft;
            row.childControlWidth = true;
            row.childControlHeight = true;
            row.childForceExpandWidth = false;
            row.childForceExpandHeight = false;

            TextMeshProUGUI badgeLabel = CreatePreferredEditorOptionBadge(root.transform, BuildPreferredEditorBadgeText(label));
            TextMeshProUGUI valueLabel = CreatePreferredEditorOptionLabel(root.transform, label);
            TextMeshProUGUI checkmarkLabel = CreatePreferredEditorOptionCheckmark(root.transform);
            ApplyConfiguredFontToLabel(badgeLabel);
            ApplyConfiguredFontToLabel(valueLabel);
            ApplyConfiguredFontToLabel(checkmarkLabel);

            button.onClick.AddListener(() => SetPreferredEditorAndCollapse(editor));
            preferredEditorButtons.Add(button);
            preferredEditorButtonLabels.Add(valueLabel);
            preferredEditorButtonCheckmarks.Add(checkmarkLabel);
            preferredEditorButtonValues.Add(editor);
        }

        private void RebuildPreferredEditorButtons(bool forceRebuild = false)
        {
            if (preferredEditorDropdownContainer == null || preferredEditorDropdownContent == null)
            {
                return;
            }

            string nextSignature = BuildPreferredEditorSignature();
            if (!forceRebuild &&
                string.Equals(lastPreferredEditorSignature, nextSignature, StringComparison.Ordinal))
            {
                return;
            }

            lastPreferredEditorSignature = nextSignature;

            for (int index = preferredEditorDropdownContent.childCount - 1; index >= 0; index--)
            {
                Transform child = preferredEditorDropdownContent.GetChild(index);
                if (child == null)
                {
                    continue;
                }

                child.gameObject.SetActive(false);
                if (Application.isPlaying)
                {
                    Destroy(child.gameObject);
                }
                else
                {
                    DestroyImmediate(child.gameObject);
                }
            }

            preferredEditorButtons.Clear();
            preferredEditorButtonLabels.Clear();
            preferredEditorButtonCheckmarks.Clear();
            preferredEditorButtonValues.Clear();

            CreatePreferredEditorButton(preferredEditorDropdownContent, "自动", PreferredCodeEditors.Auto);

            foreach (CodeEditorOptionData option in GetAvailableCodeEditorOptions())
            {
                CreatePreferredEditorButton(preferredEditorDropdownContent, option.display_name, option.target_path);
            }

            UpdatePreferredEditorContainerLayout();
            UpdatePreferredEditorDropdownState();
            if (panelRoot != null)
            {
                Canvas.ForceUpdateCanvases();
                LayoutRebuilder.ForceRebuildLayoutImmediate(panelRoot);
            }
        }

        private string BuildPreferredEditorSignature()
        {
            if (controller == null)
            {
                return string.Empty;
            }

            List<CodeEditorOptionData> editors = GetAvailableCodeEditorOptions().ToList();
            if (editors.Count == 0)
            {
                return "auto";
            }

            return "auto|" + string.Join(
                "|",
                editors
                    .Select(option => $"{option.display_name}>{option.target_path}"));
        }

        private void UpdatePreferredEditorContainerLayout()
        {
            if (preferredEditorDropdownContainer == null ||
                preferredEditorDropdownContent == null)
            {
                return;
            }

            LayoutElement layout = preferredEditorDropdownContainer.GetComponent<LayoutElement>();
            if (layout == null)
            {
                return;
            }

            if (!preferredEditorDropdownExpanded || preferredEditorDropdownContent.childCount <= 0)
            {
                layout.minHeight = 0f;
                layout.preferredHeight = 0f;
                return;
            }

            StabilizeScrollableContent(preferredEditorDropdownContent);
            Canvas.ForceUpdateCanvases();
            LayoutRebuilder.ForceRebuildLayoutImmediate(preferredEditorDropdownContent);
            LayoutRebuilder.ForceRebuildLayoutImmediate(preferredEditorDropdownContainer);
            float preferredHeight = LayoutUtility.GetPreferredHeight(preferredEditorDropdownContent) + 16f;
            float resolvedHeight = Mathf.Clamp(
                preferredHeight,
                PreferredEditorDropdownMinHeight,
                PreferredEditorDropdownMaxHeight);

            layout.minHeight = resolvedHeight;
            layout.preferredHeight = resolvedHeight;
            layout.flexibleHeight = 0f;
        }

        private bool UpdateMeasuredSidebarHeights()
        {
            bool changed = false;

            changed |= ApplyCompactSidebarLayout(sidebarViewport != null ? GetInnerHeight(sidebarViewport) : 0f);

            RectTransform sessionListRoot = GetScrollableListRoot(sessionListContainer);
            if (sessionListRoot == null)
            {
                return changed;
            }

            float resolvedListHeight = SidebarSessionListDefaultHeight;
            float sidebarHeight = GetInnerHeight(sidebarViewport != null ? sidebarViewport : sidebarSection);
            if (sidebarHeight > 1f)
            {
                VerticalLayoutGroup sidebarLayout = sidebarContentRoot != null
                    ? sidebarContentRoot.GetComponent<VerticalLayoutGroup>()
                    : null;
                VerticalLayoutGroup historyLayout = historyCard != null
                    ? historyCard.GetComponent<VerticalLayoutGroup>()
                    : null;

                float fixedSidebarHeight =
                    GetVisiblePreferredHeight(overviewCard) +
                    GetVisiblePreferredHeight(editorCard) +
                    GetVisiblePreferredHeight(modeCard) +
                    GetVisiblePreferredHeight(actionsCard);

                float sidebarSpacing = sidebarLayout != null ? sidebarLayout.spacing * 4f : 0f;
                float historyChromeHeight =
                    GetVisiblePreferredHeight(historyCardTitle != null ? historyCardTitle.rectTransform : null) +
                    (historyLayout != null ? historyLayout.spacing : 0f) +
                    (historyLayout != null ? historyLayout.padding.top + historyLayout.padding.bottom : 0f);

                resolvedListHeight = Mathf.Clamp(
                    sidebarHeight - fixedSidebarHeight - sidebarSpacing - historyChromeHeight,
                    SidebarSessionListMinHeight,
                    SidebarSessionListMaxHeight);
            }

            changed |= SetAdaptiveHeight(
                sessionListRoot,
                resolvedListHeight,
                SidebarSessionListMinHeight,
                0f);

            return changed;
        }

        private void RefreshSidebarLayout(bool snapToTop = false)
        {
            if (sidebarContentRoot == null)
            {
                return;
            }

            float preservedSidebarScrollOffset = 0f;
            bool shouldRestoreSidebarScroll = !snapToTop && IsSidebarScrollable();
            if (shouldRestoreSidebarScroll)
            {
                preservedSidebarScrollOffset = GetSidebarScrollOffset();
            }

            StabilizeScrollableContent(sidebarContentRoot);
            StabilizeScrollableContent(sessionListContainer);
            StabilizeScrollableContent(preferredEditorDropdownContent);
            Canvas.ForceUpdateCanvases();
            UpdateMeasuredSidebarHeights();
            Canvas.ForceUpdateCanvases();
            LayoutRebuilder.ForceRebuildLayoutImmediate(sidebarContentRoot);

            if (sidebarViewport != null)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(sidebarViewport);
            }

            if (sidebarSection != null)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(sidebarSection);
            }

            if (panelRoot != null)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(panelRoot);
            }

            if (snapToTop && sidebarScrollRect != null)
            {
                sidebarScrollRect.verticalNormalizedPosition = 1f;
            }
            else if (shouldRestoreSidebarScroll)
            {
                RestoreSidebarScrollOffset(preservedSidebarScrollOffset);
            }
        }

        private void RefreshPreferredEditorDropdownLayout()
        {
            RefreshSidebarLayout();
        }

        private void UpdatePreferredEditorDropdownState()
        {
            if (preferredEditorDropdownBackdrop != null)
            {
                preferredEditorDropdownBackdrop.gameObject.SetActive(false);
            }

            if (preferredEditorDropdownContainer == null)
            {
                return;
            }

            bool shouldShow = preferredEditorDropdownExpanded &&
                              preferredEditorDropdownContent != null &&
                              preferredEditorDropdownContent.childCount > 0;
            bool wasVisible = preferredEditorDropdownVisible;
            preferredEditorDropdownVisible = shouldShow;

            Image background = preferredEditorDropdownContainer.GetComponent<Image>();
            if (background != null)
            {
                background.color = shouldShow
                    ? ShellCardStrongColor
                    : new Color(ShellCardStrongColor.r, ShellCardStrongColor.g, ShellCardStrongColor.b, 0f);
            }

            CanvasGroup canvasGroup = preferredEditorDropdownContainer.GetComponent<CanvasGroup>();
            if (canvasGroup != null)
            {
                canvasGroup.alpha = shouldShow ? 1f : 0f;
                canvasGroup.interactable = shouldShow;
                canvasGroup.blocksRaycasts = shouldShow;
            }

            UpdatePreferredEditorContainerLayout();
            if (preferredEditorDropdownScrollRect != null)
            {
                preferredEditorDropdownScrollRect.enabled = shouldShow;
                if (shouldShow && !wasVisible)
                {
                    preferredEditorDropdownScrollRect.verticalNormalizedPosition = 1f;
                }
            }

            RefreshPreferredEditorDropdownLayout();
        }

        private IEnumerable<CodeEditorOptionData> GetAvailableCodeEditorOptions()
        {
            CodeEditorOptionData[] editors = controller != null
                ? controller.AvailableCodeEditors
                : Array.Empty<CodeEditorOptionData>();
            if (editors == null || editors.Length == 0)
            {
                yield break;
            }

            HashSet<string> seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int index = 0; index < editors.Length; index++)
            {
                CodeEditorOptionData option = editors[index];
                if (option == null ||
                    string.IsNullOrWhiteSpace(option.display_name) ||
                    string.IsNullOrWhiteSpace(option.target_path))
                {
                    continue;
                }

                string normalizedTarget = option.target_path.Trim();
                if (!seenTargets.Add(normalizedTarget))
                {
                    continue;
                }

                yield return option;
            }
        }

        private static string BuildPreferredEditorBadgeText(string displayName)
        {
            if (string.IsNullOrWhiteSpace(displayName))
            {
                return "A";
            }

            string trimmed = displayName.Trim();
            if (string.Equals(trimmed, "自动", StringComparison.OrdinalIgnoreCase))
            {
                return "A";
            }

            string[] parts = trimmed.Split(new[] { ' ', '-', '_', ':' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
            {
                return (parts[0][0].ToString() + parts[1][0].ToString()).ToUpperInvariant();
            }

            if (trimmed.Length >= 2)
            {
                return trimmed.Substring(0, 2).ToUpperInvariant();
            }

            return trimmed.Substring(0, 1).ToUpperInvariant();
        }

        private static TextMeshProUGUI CreatePreferredEditorOptionBadge(Transform parent, string text)
        {
            GameObject root = new GameObject(
                "Badge",
                typeof(RectTransform),
                typeof(Image),
                typeof(LayoutElement));
            root.transform.SetParent(parent, false);

            Image background = root.GetComponent<Image>();
            background.color = GlassBadgeColor;

            LayoutElement layout = root.GetComponent<LayoutElement>();
            layout.preferredWidth = 22f;
            layout.preferredHeight = 22f;
            layout.minWidth = 22f;
            layout.minHeight = 22f;

            TextMeshProUGUI label = new GameObject("Text", typeof(RectTransform), typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>();
            label.transform.SetParent(root.transform, false);
            label.rectTransform.anchorMin = Vector2.zero;
            label.rectTransform.anchorMax = Vector2.one;
            label.rectTransform.offsetMin = Vector2.zero;
            label.rectTransform.offsetMax = Vector2.zero;
            label.alignment = TextAlignmentOptions.Center;
            label.fontSize = 10f;
            label.fontStyle = FontStyles.Bold;
            label.color = TextPrimaryColor;
            label.raycastTarget = false;
            label.text = text;
            return label;
        }

        private static TextMeshProUGUI CreatePreferredEditorOptionLabel(Transform parent, string text)
        {
            GameObject root = new GameObject(
                "Label",
                typeof(RectTransform),
                typeof(TextMeshProUGUI),
                typeof(LayoutElement));
            root.transform.SetParent(parent, false);

            LayoutElement layout = root.GetComponent<LayoutElement>();
            layout.flexibleWidth = 1f;
            layout.minWidth = 0f;

            TextMeshProUGUI label = root.GetComponent<TextMeshProUGUI>();
            label.text = text;
            label.fontSize = 15f;
            label.color = TextPrimaryColor;
            label.alignment = TextAlignmentOptions.MidlineLeft;
            label.enableWordWrapping = false;
            label.overflowMode = TextOverflowModes.Ellipsis;
            label.raycastTarget = false;
            return label;
        }

        private static TextMeshProUGUI CreatePreferredEditorOptionCheckmark(Transform parent)
        {
            GameObject root = new GameObject(
                "Checkmark",
                typeof(RectTransform),
                typeof(TextMeshProUGUI),
                typeof(LayoutElement));
            root.transform.SetParent(parent, false);

            LayoutElement layout = root.GetComponent<LayoutElement>();
            layout.preferredWidth = 18f;
            layout.minWidth = 18f;

            TextMeshProUGUI label = root.GetComponent<TextMeshProUGUI>();
            label.text = "✓";
            label.fontSize = 16f;
            label.fontStyle = FontStyles.Bold;
            label.color = TextSecondaryColor;
            label.alignment = TextAlignmentOptions.Center;
            label.enableWordWrapping = false;
            label.raycastTarget = false;
            return label;
        }

        private static RectTransform CreateButtonRow(Transform parent, string name, int columns)
        {
            RectTransform row = new GameObject(name, typeof(RectTransform), typeof(GridLayoutGroup), typeof(LayoutElement)).GetComponent<RectTransform>();
            row.SetParent(parent, false);
            GridLayoutGroup grid = row.GetComponent<GridLayoutGroup>();
            grid.cellSize = new Vector2(columns > 1 ? 102f : 180f, 40f);
            grid.spacing = new Vector2(8f, 8f);
            grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            grid.constraintCount = columns > 1 ? columns : 1;
            LayoutElement element = row.GetComponent<LayoutElement>();
            element.preferredHeight = columns > 1 ? 92f : 236f;
            return row;
        }

        private static RectTransform CreateCompactButtonRow(
            Transform parent,
            string name,
            int columns,
            float cellWidth,
            float cellHeight)
        {
            RectTransform row = new GameObject(name, typeof(RectTransform), typeof(GridLayoutGroup), typeof(LayoutElement)).GetComponent<RectTransform>();
            row.SetParent(parent, false);

            GridLayoutGroup grid = row.GetComponent<GridLayoutGroup>();
            grid.cellSize = new Vector2(cellWidth, cellHeight);
            grid.spacing = new Vector2(8f, 8f);
            grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            grid.constraintCount = Mathf.Max(1, columns);

            LayoutElement element = row.GetComponent<LayoutElement>();
            element.preferredHeight = cellHeight;
            return row;
        }

        private static RectTransform CreateGridButtonRow(
            Transform parent,
            string name,
            int columns,
            float cellWidth,
            float cellHeight,
            int rows)
        {
            RectTransform row = new GameObject(name, typeof(RectTransform), typeof(GridLayoutGroup), typeof(LayoutElement)).GetComponent<RectTransform>();
            row.SetParent(parent, false);

            GridLayoutGroup grid = row.GetComponent<GridLayoutGroup>();
            grid.cellSize = new Vector2(cellWidth, cellHeight);
            grid.spacing = new Vector2(8f, 8f);
            grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            grid.constraintCount = Mathf.Max(1, columns);

            LayoutElement element = row.GetComponent<LayoutElement>();
            int resolvedRows = Mathf.Max(1, rows);
            float resolvedHeight = resolvedRows * cellHeight + Mathf.Max(0, resolvedRows - 1) * grid.spacing.y;
            element.preferredHeight = resolvedHeight;
            element.minHeight = resolvedHeight;
            return row;
        }

        private static RectTransform CreateHorizontalScrollButtonRow(
            Transform parent,
            string name,
            float cellWidth,
            float cellHeight)
        {
            GameObject root = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(ScrollRect), typeof(LayoutElement));
            root.transform.SetParent(parent, false);
            root.GetComponent<Image>().color = ScrollSurfaceColor;
            ApplySoftOutline(root);

            LayoutElement layout = root.GetComponent<LayoutElement>();
            float resolvedHeight = cellHeight + 12f;
            layout.minHeight = resolvedHeight;
            layout.preferredHeight = resolvedHeight;

            RectTransform viewport = new GameObject("Viewport", typeof(RectTransform), typeof(Image), typeof(RectMask2D)).GetComponent<RectTransform>();
            viewport.SetParent(root.transform, false);
            viewport.anchorMin = Vector2.zero;
            viewport.anchorMax = Vector2.one;
            viewport.offsetMin = new Vector2(6f, 6f);
            viewport.offsetMax = new Vector2(-6f, -6f);
            viewport.GetComponent<Image>().color = MaskHitAreaColor;

            RectTransform content = new GameObject(
                "Content",
                typeof(RectTransform),
                typeof(HorizontalLayoutGroup),
                typeof(ContentSizeFitter)).GetComponent<RectTransform>();
            content.SetParent(viewport, false);
            content.anchorMin = new Vector2(0f, 0.5f);
            content.anchorMax = new Vector2(0f, 0.5f);
            content.pivot = new Vector2(0f, 0.5f);
            content.anchoredPosition = Vector2.zero;
            content.sizeDelta = new Vector2(0f, cellHeight);

            HorizontalLayoutGroup row = content.GetComponent<HorizontalLayoutGroup>();
            row.spacing = 8f;
            row.childAlignment = TextAnchor.MiddleLeft;
            row.childControlWidth = true;
            row.childControlHeight = true;
            row.childForceExpandWidth = false;
            row.childForceExpandHeight = false;

            ContentSizeFitter fitter = content.GetComponent<ContentSizeFitter>();
            fitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            ScrollRect scrollRect = root.GetComponent<ScrollRect>();
            scrollRect.viewport = viewport;
            scrollRect.content = content;
            scrollRect.horizontal = true;
            scrollRect.vertical = false;
            scrollRect.movementType = ScrollRect.MovementType.Clamped;
            scrollRect.scrollSensitivity = 24f;
            scrollRect.horizontalNormalizedPosition = 0f;
            return content;
        }

        private static RectTransform CreateSectionCard(
            Transform parent,
            string name,
            Color color,
            int paddingLeft,
            int paddingTop,
            float spacing,
            float preferredHeight = 0f,
            float minHeight = 0f,
            float flexibleHeight = 0f)
        {
            RectTransform root = new GameObject(
                name,
                typeof(RectTransform),
                typeof(Image),
                typeof(VerticalLayoutGroup),
                typeof(LayoutElement)).GetComponent<RectTransform>();
            root.SetParent(parent, false);

            Image background = root.GetComponent<Image>();
            background.color = color;
            ApplySoftOutline(root.gameObject);

            VerticalLayoutGroup layout = root.GetComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(paddingLeft, paddingLeft, paddingTop, paddingTop);
            layout.spacing = spacing;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;

            LayoutElement element = root.GetComponent<LayoutElement>();
            if (preferredHeight > 0f)
            {
                element.preferredHeight = preferredHeight;
            }

            if (minHeight > 0f)
            {
                element.minHeight = minHeight;
            }

            element.flexibleHeight = flexibleHeight;
            return root;
        }

        private static RectTransform CreateVerticalList(Transform parent, string name)
        {
            RectTransform root = new GameObject(name, typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(LayoutElement)).GetComponent<RectTransform>();
            root.SetParent(parent, false);
            VerticalLayoutGroup layout = root.GetComponent<VerticalLayoutGroup>();
            layout.spacing = 8f;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandHeight = false;
            LayoutElement element = root.GetComponent<LayoutElement>();
            element.flexibleHeight = 1f;
            return root;
        }

        private static RectTransform CreateScrollableVerticalList(Transform parent, string name)
        {
            GameObject root = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(ScrollRect), typeof(LayoutElement));
            root.transform.SetParent(parent, false);
            root.GetComponent<Image>().color = ScrollSurfaceColor;
            ApplySoftOutline(root);

            LayoutElement layout = root.GetComponent<LayoutElement>();
            layout.flexibleHeight = 1f;
            layout.minHeight = 96f;
            layout.preferredHeight = 160f;

            RectTransform viewport = new GameObject("Viewport", typeof(RectTransform), typeof(Image), typeof(RectMask2D)).GetComponent<RectTransform>();
            viewport.SetParent(root.transform, false);
            viewport.anchorMin = Vector2.zero;
            viewport.anchorMax = Vector2.one;
            viewport.offsetMin = new Vector2(8f, 8f);
            viewport.offsetMax = new Vector2(-8f, -8f);
            viewport.GetComponent<Image>().color = MaskHitAreaColor;

            RectTransform content = new GameObject("Content", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(ContentSizeFitter)).GetComponent<RectTransform>();
            content.SetParent(viewport, false);
            content.anchorMin = new Vector2(0f, 1f);
            content.anchorMax = new Vector2(1f, 1f);
            content.pivot = new Vector2(0.5f, 1f);
            content.anchoredPosition = Vector2.zero;
            content.offsetMin = new Vector2(0f, content.offsetMin.y);
            content.offsetMax = new Vector2(0f, 0f);

            VerticalLayoutGroup contentLayout = content.GetComponent<VerticalLayoutGroup>();
            contentLayout.spacing = 8f;
            contentLayout.childControlWidth = true;
            contentLayout.childControlHeight = true;
            contentLayout.childForceExpandHeight = false;

            ContentSizeFitter fitter = content.GetComponent<ContentSizeFitter>();
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;

            ScrollRect scrollRect = root.GetComponent<ScrollRect>();
            scrollRect.viewport = viewport;
            scrollRect.content = content;
            scrollRect.horizontal = false;
            scrollRect.vertical = true;
            scrollRect.movementType = ScrollRect.MovementType.Clamped;

            return content;
        }

        private static void ApplySoftOutline(GameObject root)
        {
            if (root == null)
            {
                return;
            }

            Outline outline = root.AddComponent<Outline>();
            outline.effectColor = ShellStrokeColor;
            outline.effectDistance = new Vector2(1f, -1f);
            outline.useGraphicAlpha = true;
        }

        private static TextMeshProUGUI CreateLabel(Transform parent, string text, float fontSize, FontStyles fontStyle)
        {
            GameObject labelObject = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI), typeof(LayoutElement));
            labelObject.transform.SetParent(parent, false);
            TextMeshProUGUI label = labelObject.GetComponent<TextMeshProUGUI>();
            label.text = text;
            label.fontSize = fontSize;
            label.color = TextPrimaryColor;
            label.fontStyle = fontStyle;
            label.enableWordWrapping = false;
            label.overflowMode = TextOverflowModes.Ellipsis;
            label.alignment = TextAlignmentOptions.Left;
            label.raycastTarget = false;
            LayoutElement layoutElement = labelObject.GetComponent<LayoutElement>();
            float resolvedHeight = Mathf.Ceil(Mathf.Max(fontSize * 1.8f, fontSize + 16f));
            layoutElement.minHeight = resolvedHeight;
            layoutElement.preferredHeight = resolvedHeight;
            return label;
        }

        private static TextMeshProUGUI CreateAutoHeightLabel(
            Transform parent,
            string text,
            float fontSize,
            FontStyles fontStyle,
            float minHeight)
        {
            GameObject labelObject = new GameObject(
                "AutoHeightLabel",
                typeof(RectTransform),
                typeof(TextMeshProUGUI),
                typeof(LayoutElement));
            labelObject.transform.SetParent(parent, false);

            TextMeshProUGUI label = labelObject.GetComponent<TextMeshProUGUI>();
            label.text = text;
            label.fontSize = fontSize;
            label.color = fontStyle == FontStyles.Bold ? TextPrimaryColor : TextSecondaryColor;
            label.fontStyle = fontStyle;
            label.enableWordWrapping = true;
            label.overflowMode = TextOverflowModes.Ellipsis;
            label.raycastTarget = false;

            LayoutElement layoutElement = labelObject.GetComponent<LayoutElement>();
            layoutElement.minHeight = minHeight;
            layoutElement.preferredHeight = minHeight;
            return label;
        }

        private TextMeshProUGUI CreateConversationDisplay(Transform parent)
        {
            GameObject container = new GameObject(
                "ConversationDisplay",
                typeof(RectTransform),
                typeof(Image),
                typeof(LayoutElement),
                typeof(ScrollRect));
            container.transform.SetParent(parent, false);
            Image image = container.GetComponent<Image>();
            image.color = InputSurfaceColor;
            ApplySoftOutline(container);
            LayoutElement layoutElement = container.GetComponent<LayoutElement>();
            layoutElement.minHeight = ConversationDisplayMinHeight;
            layoutElement.flexibleHeight = 1f;
            layoutElement.preferredHeight = 0f;

            conversationViewport = new GameObject("Viewport", typeof(RectTransform), typeof(Image), typeof(RectMask2D)).GetComponent<RectTransform>();
            conversationViewport.SetParent(container.transform, false);
            conversationViewport.anchorMin = Vector2.zero;
            conversationViewport.anchorMax = Vector2.one;
            conversationViewport.offsetMin = new Vector2(12f, 12f);
            conversationViewport.offsetMax = new Vector2(-12f, -12f);
            conversationViewport.GetComponent<Image>().color = new Color(1f, 1f, 1f, 0.001f);

            conversationContent = new GameObject(
                "Content",
                typeof(RectTransform)).GetComponent<RectTransform>();
            conversationContent.SetParent(conversationViewport, false);
            conversationContent.anchorMin = new Vector2(0f, 1f);
            conversationContent.anchorMax = new Vector2(1f, 1f);
            conversationContent.pivot = new Vector2(0.5f, 1f);
            conversationContent.anchoredPosition = Vector2.zero;
            conversationContent.offsetMin = new Vector2(0f, -24f);
            conversationContent.offsetMax = Vector2.zero;

            TextMeshProUGUI label = new GameObject(
                "Text",
                typeof(RectTransform),
                typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>();
            label.transform.SetParent(conversationContent, false);
            label.rectTransform.anchorMin = new Vector2(0f, 1f);
            label.rectTransform.anchorMax = new Vector2(1f, 1f);
            label.rectTransform.pivot = new Vector2(0.5f, 1f);
            label.rectTransform.anchoredPosition = Vector2.zero;
            label.rectTransform.offsetMin = new Vector2(0f, -24f);
            label.rectTransform.offsetMax = Vector2.zero;
            label.fontSize = 20f;
            label.color = TextPrimaryColor;
            label.enableWordWrapping = true;
            label.richText = true;
            label.alignment = TextAlignmentOptions.TopLeft;
            label.overflowMode = TextOverflowModes.Overflow;
            label.margin = new Vector4(0f, 0f, 0f, 0f);
            label.raycastTarget = false;

            conversationScrollRect = container.GetComponent<ScrollRect>();
            conversationScrollRect.viewport = conversationViewport;
            conversationScrollRect.content = conversationContent;
            conversationScrollRect.horizontal = false;
            conversationScrollRect.vertical = true;
            conversationScrollRect.movementType = ScrollRect.MovementType.Clamped;
            conversationScrollRect.scrollSensitivity = 24f;
            conversationScrollRect.verticalNormalizedPosition = 0f;
            conversationScrollRect.onValueChanged.AddListener(HandleConversationScrollChanged);

            return label;
        }

        private void ScrollConversationToBottom()
        {
            if (conversationScrollRect == null)
            {
                return;
            }

            Canvas.ForceUpdateCanvases();
            if (conversationContent != null)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(conversationContent);
            }
            LayoutRebuilder.ForceRebuildLayoutImmediate(conversationScrollRect.viewport);
            SetConversationScrollOffset(GetConversationMaxScrollOffset());
        }

        private void RestoreSidebarScrollOffset(float offset)
        {
            if (sidebarScrollRect == null)
            {
                return;
            }

            Canvas.ForceUpdateCanvases();
            if (sidebarContentRoot != null)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(sidebarContentRoot);
            }

            if (sidebarViewport != null)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(sidebarViewport);
            }

            SetSidebarScrollOffset(offset);
        }

        private float GetSidebarScrollOffset()
        {
            if (sidebarScrollRect == null)
            {
                return 0f;
            }

            float maxOffset = GetSidebarMaxScrollOffset();
            if (maxOffset <= 0.5f)
            {
                return 0f;
            }

            return Mathf.Clamp01(1f - sidebarScrollRect.verticalNormalizedPosition) * maxOffset;
        }

        private bool IsSidebarScrollable()
        {
            if (sidebarScrollRect == null || sidebarContentRoot == null || sidebarViewport == null)
            {
                return false;
            }

            return sidebarContentRoot.rect.height > sidebarViewport.rect.height + 2f;
        }

        private void SetSidebarScrollOffset(float offset)
        {
            if (sidebarScrollRect == null)
            {
                return;
            }

            float maxOffset = GetSidebarMaxScrollOffset();
            float normalizedPosition = maxOffset <= 0.5f
                ? 1f
                : 1f - Mathf.Clamp(offset, 0f, maxOffset) / maxOffset;
            sidebarScrollRect.StopMovement();
            sidebarScrollRect.verticalNormalizedPosition = Mathf.Clamp01(normalizedPosition);
        }

        private float GetSidebarMaxScrollOffset()
        {
            if (sidebarContentRoot == null || sidebarViewport == null)
            {
                return 0f;
            }

            return Mathf.Max(0f, sidebarContentRoot.rect.height - sidebarViewport.rect.height);
        }

        private void RestoreConversationScrollOffset(float offset)
        {
            if (conversationScrollRect == null)
            {
                return;
            }

            Canvas.ForceUpdateCanvases();
            if (conversationContent != null)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(conversationContent);
            }

            if (conversationScrollRect.viewport != null)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(conversationScrollRect.viewport);
            }

            SetConversationScrollOffset(offset);
        }

        private float GetConversationScrollOffset()
        {
            if (conversationScrollRect == null)
            {
                return 0f;
            }

            float maxOffset = GetConversationMaxScrollOffset();
            if (maxOffset <= 0.5f)
            {
                return 0f;
            }

            return Mathf.Clamp01(1f - conversationScrollRect.verticalNormalizedPosition) * maxOffset;
        }

        private bool IsConversationScrollable()
        {
            if (conversationScrollRect == null || conversationContent == null || conversationViewport == null)
            {
                return false;
            }

            return conversationContent.rect.height > conversationViewport.rect.height + 2f;
        }

        private bool IsConversationNearBottom()
        {
            if (!IsConversationScrollable() || conversationScrollRect == null)
            {
                return true;
            }

            float maxOffset = GetConversationMaxScrollOffset();
            float remainingOffset = maxOffset - GetConversationScrollOffset();
            return remainingOffset <= Mathf.Max(
                ConversationAutoScrollBottomThresholdPixels,
                maxOffset * ConversationAutoScrollBottomThreshold);
        }

        private void SetConversationScrollOffset(float offset)
        {
            if (conversationScrollRect == null)
            {
                return;
            }

            float maxOffset = GetConversationMaxScrollOffset();
            float normalizedPosition = maxOffset <= 0.5f
                ? 0f
                : 1f - Mathf.Clamp(offset, 0f, maxOffset) / maxOffset;
            suppressConversationScrollTracking = true;
            conversationScrollRect.StopMovement();
            conversationScrollRect.verticalNormalizedPosition = Mathf.Clamp01(normalizedPosition);
            suppressConversationScrollTracking = false;
            keepConversationPinnedToBottom = IsConversationNearBottom();
        }

        private float GetConversationMaxScrollOffset()
        {
            if (conversationContent == null || conversationViewport == null)
            {
                return 0f;
            }

            return Mathf.Max(0f, conversationContent.rect.height - conversationViewport.rect.height);
        }

        private void HandleConversationScrollChanged(Vector2 normalizedPosition)
        {
            if (suppressConversationScrollTracking)
            {
                return;
            }

            keepConversationPinnedToBottom = IsConversationNearBottom();
        }

        private static string FormatThreadId(string threadId)
        {
            string normalized = string.IsNullOrWhiteSpace(threadId) ? string.Empty : threadId.Trim();
            if (normalized.Length <= 18)
            {
                return normalized;
            }

            return $"{normalized.Substring(0, 6)}...{normalized.Substring(normalized.Length - 6)}";
        }

        private float GetConversationLayoutWidth()
        {
            float availableWidth = 0f;
            if (conversationViewport != null)
            {
                availableWidth = conversationViewport.rect.width;
            }

            if (availableWidth <= 1f && conversationScrollRect != null && conversationScrollRect.viewport != null)
            {
                availableWidth = conversationScrollRect.viewport.rect.width;
            }

            if (availableWidth <= 1f && panelRoot != null)
            {
                availableWidth = panelRoot.rect.width * 0.55f;
            }

            return Mathf.Max(220f, availableWidth - 4f);
        }

        private void UpdateConversationLayout(float availableWidth = -1f)
        {
            if (conversationText == null || conversationContent == null)
            {
                return;
            }

            Canvas.ForceUpdateCanvases();
            if (availableWidth <= 1f)
            {
                availableWidth = GetConversationLayoutWidth();
            }

            Vector2 preferred = conversationText.GetPreferredValues(
                string.IsNullOrWhiteSpace(conversationText.text) ? " " : conversationText.text,
                availableWidth,
                0f);
            float resolvedHeight = Mathf.Max(24f, preferred.y + 8f);

            conversationText.rectTransform.offsetMin = new Vector2(0f, -resolvedHeight);
            conversationText.rectTransform.offsetMax = Vector2.zero;
            conversationContent.offsetMin = new Vector2(0f, -resolvedHeight);
            conversationContent.offsetMax = Vector2.zero;
        }

        private static bool RefreshDynamicLabelHeight(TextMeshProUGUI label, float minHeight)
        {
            if (label == null)
            {
                return false;
            }

            LayoutElement layoutElement = label.GetComponent<LayoutElement>();
            if (layoutElement == null)
            {
                return false;
            }

            label.ForceMeshUpdate();
            float availableWidth = label.rectTransform.rect.width;
            if (availableWidth <= 1f && label.rectTransform.parent is RectTransform parentRect)
            {
                availableWidth = parentRect.rect.width - 12f;
            }

            Vector2 preferred = label.GetPreferredValues(label.text, Mathf.Max(220f, availableWidth), 0f);
            float resolvedHeight = Mathf.Max(minHeight, preferred.y + 6f);
            bool changed = Mathf.Abs(layoutElement.preferredHeight - resolvedHeight) > 0.5f ||
                           Mathf.Abs(layoutElement.minHeight - minHeight) > 0.5f;
            layoutElement.minHeight = minHeight;
            layoutElement.preferredHeight = resolvedHeight;
            return changed;
        }

        private bool ApplyResponsiveLayout()
        {
            if (panelRoot == null)
            {
                return false;
            }

            bool changed = false;
            HorizontalLayoutGroup rootLayout = panelRoot.GetComponent<HorizontalLayoutGroup>();
            if (rootLayout == null)
            {
                return false;
            }

            float availablePanelWidth = Mathf.Max(
                520f,
                panelRoot.rect.width - rootLayout.padding.left - rootLayout.padding.right);
            float sidebarWidth = Mathf.Clamp(availablePanelWidth * 0.285f, 228f, 320f);
            float contentWidth = Mathf.Max(0f, availablePanelWidth - sidebarWidth - rootLayout.spacing);
            float contentMinimumWidth = Mathf.Clamp(contentWidth, 0f, 320f);

            changed |= SetFixedWidth(sidebarSection, sidebarWidth);
            changed |= SetMinimumWidth(contentSection, contentMinimumWidth);
            Canvas.ForceUpdateCanvases();
            LayoutRebuilder.ForceRebuildLayoutImmediate(panelRoot);

            float overlap = GetHorizontalOverlap(sidebarSection, contentSection, rootLayout.spacing);
            if (overlap > 0.5f)
            {
                float resolvedSidebarWidth = Mathf.Max(220f, sidebarWidth - overlap - 6f);
                changed |= SetFixedWidth(sidebarSection, resolvedSidebarWidth);
                float resolvedContentWidth = Mathf.Max(0f, availablePanelWidth - resolvedSidebarWidth - rootLayout.spacing);
                changed |= SetMinimumWidth(contentSection, Mathf.Clamp(resolvedContentWidth, 0f, 320f));
                Canvas.ForceUpdateCanvases();
                LayoutRebuilder.ForceRebuildLayoutImmediate(panelRoot);
            }

            changed |= UpdateResponsiveGrid(modeButtonGrid, modeCard, 3, 42f, 64f, 96f);
            changed |= UpdateResponsiveGrid(actionsButtonGrid, actionsCard, 2, 40f, 108f, 160f);
            changed |= UpdateResponsiveGrid(composerButtonGrid, composerCard, 3, 44f, 96f, 168f);

            changed |= ApplyResponsiveHeights();

            if (!changed)
            {
                return false;
            }

            Canvas.ForceUpdateCanvases();
            LayoutRebuilder.ForceRebuildLayoutImmediate(panelRoot);
            return true;
        }

        private bool ApplyResponsiveHeights()
        {
            bool changed = false;

            changed |= UpdateMeasuredSidebarHeights();

            VerticalLayoutGroup contentLayout = contentSection != null ? contentSection.GetComponent<VerticalLayoutGroup>() : null;
            if (contentLayout != null && conversationCard != null && composerCard != null)
            {
                float contentHeight = GetInnerHeight(contentSection);
                float fixedContentHeight =
                    GetPreferredOrCurrentHeight(composerCard) +
                    contentLayout.spacing;
                float conversationHeight = Mathf.Clamp(contentHeight - fixedContentHeight, 180f, 1200f);
                changed |= SetAdaptiveHeight(conversationCard, conversationHeight, 180f, 1f);
            }

            return changed;
        }

        private bool ApplyCompactSidebarLayout(float sidebarHeight)
        {
            bool changed = compactSidebarLayout;
            compactSidebarLayout = false;

            changed |= EnsureSidebarCardOrder();
            changed |= SetGameObjectActive(historyCard != null ? historyCard.gameObject : null, true);
            changed |= SetGameObjectActive(modeCardTitle != null ? modeCardTitle.gameObject : null, true);
            changed |= SetGameObjectActive(actionsCardTitle != null ? actionsCardTitle.gameObject : null, true);
            changed |= SetGameObjectActive(historyCardTitle != null ? historyCardTitle.gameObject : null, true);
            changed |= SetGameObjectActive(preferredEditorLabel != null ? preferredEditorLabel.gameObject : null, true);

            changed |= SetVerticalLayoutDensity(sidebarContentRoot, 18, 16f);
            changed |= SetVerticalLayoutDensity(overviewCard, 16, 10f);
            changed |= SetVerticalLayoutDensity(editorCard, 16, 10f);
            changed |= SetVerticalLayoutDensity(modeCard, 16, 10f);
            changed |= SetVerticalLayoutDensity(actionsCard, 16, 10f);
            changed |= SetVerticalLayoutDensity(historyCard, 16, 10f);

            if (changed && sidebarScrollRect != null)
            {
                Canvas.ForceUpdateCanvases();
                sidebarScrollRect.verticalNormalizedPosition = 1f;
            }

            return changed;
        }

        private static bool UpdateResponsiveGrid(
            GridLayoutGroup grid,
            RectTransform card,
            int maxColumns,
            float cellHeight,
            float minCellWidth,
            float maxCellWidth)
        {
            if (grid == null || card == null)
            {
                return false;
            }

            float availableWidth = GetInnerWidth(card);
            if (availableWidth <= 1f)
            {
                return false;
            }

            int itemCount = grid.transform.childCount;
            if (itemCount <= 0)
            {
                return false;
            }

            int columns = Mathf.Max(1, Mathf.Min(maxColumns, itemCount));
            float cellWidth = availableWidth;
            for (int candidate = columns; candidate >= 1; candidate--)
            {
                float candidateWidth = (availableWidth - grid.spacing.x * Mathf.Max(0, candidate - 1)) / candidate;
                if (candidateWidth >= minCellWidth || candidate == 1)
                {
                    columns = candidate;
                    cellWidth = candidateWidth;
                    break;
                }
            }

            cellWidth = Mathf.Clamp(Mathf.Floor(cellWidth), minCellWidth, maxCellWidth);
            int rows = Mathf.CeilToInt(itemCount / (float)columns);
            float preferredHeight = rows * cellHeight + Mathf.Max(0, rows - 1) * grid.spacing.y;

            bool changed = grid.constraintCount != columns ||
                           Mathf.Abs(grid.cellSize.x - cellWidth) > 0.5f ||
                           Mathf.Abs(grid.cellSize.y - cellHeight) > 0.5f;

            grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            grid.constraintCount = columns;
            grid.cellSize = new Vector2(cellWidth, cellHeight);

            LayoutElement element = grid.GetComponent<LayoutElement>();
            if (element != null)
            {
                changed |= Mathf.Abs(element.preferredHeight - preferredHeight) > 0.5f ||
                           Mathf.Abs(element.minHeight - preferredHeight) > 0.5f;
                element.preferredHeight = preferredHeight;
                element.minHeight = preferredHeight;
            }

            return changed;
        }

        private static float GetInnerWidth(RectTransform rect)
        {
            if (rect == null)
            {
                return 0f;
            }

            float width = rect.rect.width;
            HorizontalOrVerticalLayoutGroup layout = rect.GetComponent<HorizontalOrVerticalLayoutGroup>();
            if (layout != null)
            {
                width -= layout.padding.left + layout.padding.right;
            }

            return Mathf.Max(0f, width);
        }

        private static float GetInnerHeight(RectTransform rect)
        {
            if (rect == null)
            {
                return 0f;
            }

            float height = rect.rect.height;
            HorizontalOrVerticalLayoutGroup layout = rect.GetComponent<HorizontalOrVerticalLayoutGroup>();
            if (layout != null)
            {
                height -= layout.padding.top + layout.padding.bottom;
            }

            return Mathf.Max(0f, height);
        }

        private static float GetPreferredOrCurrentHeight(RectTransform rect)
        {
            if (rect == null)
            {
                return 0f;
            }

            float preferred = LayoutUtility.GetPreferredHeight(rect);
            if (preferred > 0.5f)
            {
                return preferred;
            }

            return Mathf.Max(0f, rect.rect.height);
        }

        private static float GetVisiblePreferredHeight(RectTransform rect)
        {
            if (rect == null || !rect.gameObject.activeSelf)
            {
                return 0f;
            }

            return GetPreferredOrCurrentHeight(rect);
        }

        private static void StabilizeScrollableContent(RectTransform content)
        {
            if (content == null)
            {
                return;
            }

            if (content.anchorMin != new Vector2(0f, 1f))
            {
                content.anchorMin = new Vector2(0f, 1f);
            }

            if (content.anchorMax != new Vector2(1f, 1f))
            {
                content.anchorMax = new Vector2(1f, 1f);
            }

            if (content.pivot != new Vector2(0.5f, 1f))
            {
                content.pivot = new Vector2(0.5f, 1f);
            }

            if (Mathf.Abs(content.anchoredPosition.x) > 0.5f)
            {
                Vector2 anchoredPosition = content.anchoredPosition;
                anchoredPosition.x = 0f;
                content.anchoredPosition = anchoredPosition;
            }

            Vector2 offsetMin = content.offsetMin;
            if (Mathf.Abs(offsetMin.x) > 0.5f)
            {
                offsetMin.x = 0f;
                content.offsetMin = offsetMin;
            }

            Vector2 offsetMax = content.offsetMax;
            if (Mathf.Abs(offsetMax.x) > 0.5f)
            {
                offsetMax.x = 0f;
                content.offsetMax = offsetMax;
            }
        }

        private static RectTransform GetScrollableListRoot(RectTransform content)
        {
            if (content == null)
            {
                return null;
            }

            Transform viewport = content.parent;
            Transform root = viewport != null ? viewport.parent : null;
            return root as RectTransform;
        }

        private static float GetHorizontalOverlap(RectTransform left, RectTransform right, float desiredGap)
        {
            if (left == null || right == null)
            {
                return 0f;
            }

            Vector3[] leftCorners = new Vector3[4];
            Vector3[] rightCorners = new Vector3[4];
            left.GetWorldCorners(leftCorners);
            right.GetWorldCorners(rightCorners);

            float leftRight = leftCorners[3].x;
            float rightLeft = rightCorners[0].x;
            return Mathf.Max(0f, leftRight + desiredGap - rightLeft);
        }

        private static bool SetGameObjectActive(GameObject gameObject, bool active)
        {
            if (gameObject == null || gameObject.activeSelf == active)
            {
                return false;
            }

            gameObject.SetActive(active);
            return true;
        }

        private bool EnsureSidebarCardOrder()
        {
            bool changed = false;
            changed |= SetSiblingIndex(overviewCard, 0);
            changed |= SetSiblingIndex(editorCard, 1);
            changed |= SetSiblingIndex(modeCard, 2);
            changed |= SetSiblingIndex(actionsCard, 3);
            changed |= SetSiblingIndex(historyCard, 4);
            return changed;
        }

        private static bool SetSiblingIndex(RectTransform rect, int index)
        {
            if (rect == null || rect.GetSiblingIndex() == index)
            {
                return false;
            }

            rect.SetSiblingIndex(index);
            return true;
        }

        private static bool SetVerticalLayoutDensity(RectTransform rect, int padding, float spacing)
        {
            if (rect == null)
            {
                return false;
            }

            VerticalLayoutGroup layout = rect.GetComponent<VerticalLayoutGroup>();
            if (layout == null)
            {
                return false;
            }

            bool changed = layout.padding.left != padding ||
                           layout.padding.right != padding ||
                           layout.padding.top != padding ||
                           layout.padding.bottom != padding ||
                           Mathf.Abs(layout.spacing - spacing) > 0.01f;
            if (!changed)
            {
                return false;
            }

            layout.padding = new RectOffset(padding, padding, padding, padding);
            layout.spacing = spacing;
            return true;
        }

        private static bool SetFixedWidth(RectTransform rect, float width)
        {
            if (rect == null)
            {
                return false;
            }

            LayoutElement element = rect.GetComponent<LayoutElement>();
            if (element == null)
            {
                return false;
            }

            bool changed = Mathf.Abs(element.preferredWidth - width) > 0.5f ||
                           Mathf.Abs(element.minWidth - width) > 0.5f ||
                           Mathf.Abs(element.flexibleWidth) > 0.01f;
            element.preferredWidth = width;
            element.minWidth = width;
            element.flexibleWidth = 0f;
            return changed;
        }

        private static bool SetMinimumWidth(RectTransform rect, float width)
        {
            if (rect == null)
            {
                return false;
            }

            LayoutElement element = rect.GetComponent<LayoutElement>();
            if (element == null)
            {
                return false;
            }

            bool changed = Mathf.Abs(element.minWidth - width) > 0.5f || Mathf.Abs(element.flexibleWidth - 1f) > 0.01f;
            element.minWidth = width;
            element.flexibleWidth = 1f;
            return changed;
        }

        private static bool SetAdaptiveHeight(RectTransform rect, float preferredHeight, float minHeight, float flexibleHeight)
        {
            if (rect == null)
            {
                return false;
            }

            LayoutElement element = rect.GetComponent<LayoutElement>();
            if (element == null)
            {
                return false;
            }

            bool changed = Mathf.Abs(element.preferredHeight - preferredHeight) > 0.5f ||
                           Mathf.Abs(element.minHeight - minHeight) > 0.5f ||
                           Mathf.Abs(element.flexibleHeight - flexibleHeight) > 0.01f;
            element.preferredHeight = preferredHeight;
            element.minHeight = minHeight;
            element.flexibleHeight = flexibleHeight;
            return changed;
        }

        private static void CreateSpacer(Transform parent, float height)
        {
            RectTransform spacer = new GameObject("Spacer", typeof(RectTransform), typeof(LayoutElement)).GetComponent<RectTransform>();
            spacer.SetParent(parent, false);
            LayoutElement layout = spacer.GetComponent<LayoutElement>();
            layout.minHeight = height;
            layout.preferredHeight = height;
        }

        private static TMP_InputField CreateInputField(Transform parent, string placeholderText)
        {
            GameObject root = new GameObject("InputField", typeof(RectTransform), typeof(Image), typeof(TMP_InputField), typeof(LayoutElement));
            root.transform.SetParent(parent, false);
            Image background = root.GetComponent<Image>();
            background.color = InputSurfaceColor;
            ApplySoftOutline(root);
            LayoutElement layoutElement = root.GetComponent<LayoutElement>();
            layoutElement.preferredHeight = 68f;

            RectTransform textArea = new GameObject("TextArea", typeof(RectTransform)).GetComponent<RectTransform>();
            textArea.SetParent(root.transform, false);
            textArea.anchorMin = Vector2.zero;
            textArea.anchorMax = Vector2.one;
            textArea.offsetMin = new Vector2(14f, 10f);
            textArea.offsetMax = new Vector2(-14f, -10f);

            TextMeshProUGUI placeholder = new GameObject("Placeholder", typeof(RectTransform), typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>();
            placeholder.transform.SetParent(textArea, false);
            placeholder.rectTransform.anchorMin = Vector2.zero;
            placeholder.rectTransform.anchorMax = Vector2.one;
            placeholder.rectTransform.offsetMin = Vector2.zero;
            placeholder.rectTransform.offsetMax = Vector2.zero;
            placeholder.text = placeholderText;
            placeholder.fontSize = 20f;
            placeholder.color = TextSecondaryColor;
            placeholder.raycastTarget = false;

            TextMeshProUGUI text = new GameObject("Text", typeof(RectTransform), typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>();
            text.transform.SetParent(textArea, false);
            text.rectTransform.anchorMin = Vector2.zero;
            text.rectTransform.anchorMax = Vector2.one;
            text.rectTransform.offsetMin = Vector2.zero;
            text.rectTransform.offsetMax = Vector2.zero;
            text.fontSize = 20f;
            text.color = TextPrimaryColor;
            text.raycastTarget = false;

            TMP_InputField inputField = root.GetComponent<TMP_InputField>();
            inputField.textViewport = textArea;
            inputField.textComponent = text;
            inputField.placeholder = placeholder;
            inputField.lineType = TMP_InputField.LineType.MultiLineNewline;
            inputField.characterLimit = 1200;
            inputField.targetGraphic = background;
            inputField.customCaretColor = true;
            inputField.caretColor = TextPrimaryColor;
            inputField.selectionColor = InputSelectionColor;
            ConversationInputFieldFocusProxy focusProxy = root.AddComponent<ConversationInputFieldFocusProxy>();
            focusProxy.Bind(inputField);
            return inputField;
        }

        private static Button CreateActionButton(Transform parent, string text, Func<Task> onClickAsync)
        {
            Button button = CreateSimpleButton(parent, text, 180f, 40f);
            button.onClick.AddListener(() => _ = onClickAsync());
            return button;
        }

        private static Button CreateSessionButton(Transform parent, string text)
        {
            Button button = CreateSimpleButton(parent, text, 180f, 48f);
            TextMeshProUGUI label = button.GetComponentInChildren<TextMeshProUGUI>();
            if (label != null)
            {
                label.alignment = TextAlignmentOptions.MidlineLeft;
                label.fontSize = 15f;
                label.enableAutoSizing = false;
                label.enableWordWrapping = false;
                label.overflowMode = TextOverflowModes.Ellipsis;
            }

            return button;
        }

        private void ApplyConfiguredFontToLabel(TextMeshProUGUI label)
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

        private static Button CreateSimpleButton(Transform parent, string text, float width, float height)
        {
            GameObject buttonObject = new GameObject("Button", typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement));
            buttonObject.transform.SetParent(parent, false);
            Image image = buttonObject.GetComponent<Image>();
            image.color = GlassButtonColor;
            ApplySoftOutline(buttonObject);
            Button button = buttonObject.GetComponent<Button>();
            ColorBlock colors = button.colors;
            colors.normalColor = image.color;
            colors.highlightedColor = GlassButtonHoverColor;
            colors.pressedColor = GlassButtonPressedColor;
            colors.selectedColor = colors.highlightedColor;
            button.colors = colors;

            LayoutElement layoutElement = buttonObject.GetComponent<LayoutElement>();
            layoutElement.preferredWidth = width;
            layoutElement.preferredHeight = height;
            layoutElement.minHeight = height;

            TextMeshProUGUI label = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>();
            label.transform.SetParent(buttonObject.transform, false);
            label.rectTransform.anchorMin = Vector2.zero;
            label.rectTransform.anchorMax = Vector2.one;
            label.rectTransform.offsetMin = new Vector2(8f, 6f);
            label.rectTransform.offsetMax = new Vector2(-8f, -6f);
            label.text = text;
            label.alignment = TextAlignmentOptions.Center;
            label.fontSize = 18f;
            label.enableAutoSizing = true;
            label.fontSizeMin = 12f;
            label.fontSizeMax = 18f;
            label.color = TextPrimaryColor;
            label.enableWordWrapping = true;
            label.overflowMode = TextOverflowModes.Ellipsis;
            label.raycastTarget = false;
            return button;
        }

    }
}
