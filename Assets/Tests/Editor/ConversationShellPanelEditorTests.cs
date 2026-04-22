using System.Linq;
using System.Reflection;
using Coffee.UIEffects;
using DesktopAI;
using NUnit.Framework;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.UI.Extensions;

namespace DesktopAI.Tests.Editor
{
    public sealed class ConversationShellPanelEditorTests
    {
        [Test]
        public void ResolveSessionTitle_SanitizesLongPreviewIntoSingleLine()
        {
            MethodInfo method = typeof(ConversationShellPanel).GetMethod(
                "ResolveSessionTitle",
                BindingFlags.NonPublic | BindingFlags.Static);

            Assert.NotNull(method, "Expected ConversationShellPanel.ResolveSessionTitle to exist.");

            ConversationSessionSummary session = new ConversationSessionSummary
            {
                last_message_preview = "请用一句话确认人物、任务和配套路由都已经可用，\n不要调用 TTS，另外把当前的任务模式说明也顺手带上。"
            };

            object result = method.Invoke(null, new object[] { session });

            Assert.IsInstanceOf<string>(result);
            string title = (string)result;
            Assert.False(string.IsNullOrWhiteSpace(title));
            Assert.False(title.Contains("\n"));
            Assert.False(title.Contains("\r"));
            Assert.LessOrEqual(title.Length, 18);
        }

        [Test]
        public void CreateSessionButton_UsesFixedSingleLineEllipsisLabel()
        {
            MethodInfo method = typeof(ConversationShellPanel).GetMethod(
                "CreateSessionButton",
                BindingFlags.NonPublic | BindingFlags.Static);

            Assert.NotNull(method, "Expected ConversationShellPanel.CreateSessionButton to exist.");

            GameObject parent = new GameObject("SessionButtons", typeof(RectTransform));
            try
            {
                object result = method.Invoke(null, new object[] { parent.transform, "聊天 | 很长很长的最近会话标题用于测试显示效果" });

                Assert.IsInstanceOf<UnityEngine.UI.Button>(result);
                UnityEngine.UI.Button button = (UnityEngine.UI.Button)result;
                TextMeshProUGUI label = button.GetComponentInChildren<TextMeshProUGUI>();

                Assert.NotNull(label);
                Assert.False(label.enableAutoSizing);
                Assert.False(label.enableWordWrapping);
                Assert.AreEqual(TextOverflowModes.Ellipsis, label.overflowMode);
            }
            finally
            {
                Object.DestroyImmediate(parent);
            }
        }

        [Test]
        public void CreateHorizontalScrollButtonRow_UsesHorizontalScrollRect()
        {
            MethodInfo method = typeof(ConversationShellPanel).GetMethod(
                "CreateHorizontalScrollButtonRow",
                BindingFlags.NonPublic | BindingFlags.Static);

            Assert.NotNull(method, "Expected ConversationShellPanel.CreateHorizontalScrollButtonRow to exist.");

            GameObject parent = new GameObject("ButtonsCard", typeof(RectTransform));
            try
            {
                object result = method.Invoke(null, new object[] { parent.transform, "HorizontalButtons", 120f, 40f });

                Assert.IsInstanceOf<RectTransform>(result);
                RectTransform content = (RectTransform)result;
                ScrollRect scrollRect = content.parent.parent.GetComponent<ScrollRect>();
                HorizontalLayoutGroup layout = content.GetComponent<HorizontalLayoutGroup>();

                Assert.NotNull(scrollRect);
                Assert.True(scrollRect.horizontal);
                Assert.False(scrollRect.vertical);
                Assert.NotNull(layout);
            }
            finally
            {
                Object.DestroyImmediate(parent);
            }
        }

        [Test]
        public void StabilizeScrollableContent_KeepsVerticalScrollOffset()
        {
            MethodInfo method = typeof(ConversationShellPanel).GetMethod(
                "StabilizeScrollableContent",
                BindingFlags.NonPublic | BindingFlags.Static);

            Assert.NotNull(method, "Expected ConversationShellPanel.StabilizeScrollableContent to exist.");

            GameObject root = new GameObject("ScrollableContent", typeof(RectTransform));
            try
            {
                RectTransform rect = root.GetComponent<RectTransform>();
                rect.anchorMin = new Vector2(0f, 1f);
                rect.anchorMax = new Vector2(1f, 1f);
                rect.pivot = new Vector2(0.5f, 1f);
                rect.sizeDelta = new Vector2(280f, 960f);
                rect.anchoredPosition = new Vector2(12f, 184f);
                float expectedOffsetMinY = rect.offsetMin.y;
                float expectedOffsetMaxY = rect.offsetMax.y;

                method.Invoke(null, new object[] { rect });

                Assert.AreEqual(0f, rect.anchoredPosition.x, 0.01f);
                Assert.AreEqual(184f, rect.anchoredPosition.y, 0.01f);
                Assert.AreEqual(expectedOffsetMinY, rect.offsetMin.y, 0.01f);
                Assert.AreEqual(expectedOffsetMaxY, rect.offsetMax.y, 0.01f);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void CreateConversationDisplay_UsesFlexibleHeightInsteadOfFixedTallPreferredHeight()
        {
            MethodInfo method = typeof(ConversationShellPanel).GetMethod(
                "CreateConversationDisplay",
                BindingFlags.NonPublic | BindingFlags.Instance);

            Assert.NotNull(method, "Expected ConversationShellPanel.CreateConversationDisplay to exist.");

            GameObject panelObject = new GameObject("ConversationShellPanel", typeof(RectTransform));
            GameObject parent = new GameObject("ConversationCard", typeof(RectTransform));
            try
            {
                ConversationShellPanel panel = panelObject.AddComponent<ConversationShellPanel>();
                object result = method.Invoke(panel, new object[] { parent.transform });

                Assert.IsInstanceOf<TextMeshProUGUI>(result);
                TextMeshProUGUI label = (TextMeshProUGUI)result;
                LayoutElement layout = label.transform.parent.parent.parent.GetComponent<LayoutElement>();

                Assert.NotNull(layout);
                Assert.AreEqual(1f, layout.flexibleHeight, 0.01f);
                Assert.AreEqual(0f, layout.preferredHeight, 0.01f);
                Assert.AreEqual(144f, layout.minHeight, 0.01f);
                Assert.AreEqual(12f, label.fontSize, 0.01f);
            }
            finally
            {
                Object.DestroyImmediate(parent);
                Object.DestroyImmediate(panelObject);
            }
        }

        [Test]
        public void CreateConversationDisplay_UsesTranslucentWhiteSurfaceWithDarkText()
        {
            MethodInfo method = typeof(ConversationShellPanel).GetMethod(
                "CreateConversationDisplay",
                BindingFlags.NonPublic | BindingFlags.Instance);

            Assert.NotNull(method, "Expected ConversationShellPanel.CreateConversationDisplay to exist.");

            GameObject panelObject = new GameObject("ConversationShellPanel", typeof(RectTransform));
            GameObject parent = new GameObject("ConversationCard", typeof(RectTransform));
            try
            {
                ConversationShellPanel panel = panelObject.AddComponent<ConversationShellPanel>();
                TextMeshProUGUI label = (TextMeshProUGUI)method.Invoke(panel, new object[] { parent.transform });
                Image background = label.transform.parent.parent.parent.GetComponent<Image>();

                Assert.NotNull(background);
                Assert.AreEqual(1f, background.color.r, 0.001f);
                Assert.AreEqual(1f, background.color.g, 0.001f);
                Assert.AreEqual(1f, background.color.b, 0.001f);
                Assert.AreEqual(0.58f, background.color.a, 0.001f);

                Assert.AreEqual(0.08f, label.color.r, 0.001f);
                Assert.AreEqual(0.08f, label.color.g, 0.001f);
                Assert.AreEqual(0.08f, label.color.b, 0.001f);
                Assert.AreEqual(0.96f, label.color.a, 0.001f);
            }
            finally
            {
                Object.DestroyImmediate(parent);
                Object.DestroyImmediate(panelObject);
            }
        }

        [Test]
        public void CreateConversationDisplay_UsesStaticChromeWithoutMeshGlow()
        {
            MethodInfo method = typeof(ConversationShellPanel).GetMethod(
                "CreateConversationDisplay",
                BindingFlags.NonPublic | BindingFlags.Instance);

            Assert.NotNull(method, "Expected ConversationShellPanel.CreateConversationDisplay to exist.");

            GameObject panelObject = new GameObject("ConversationShellPanel", typeof(RectTransform));
            GameObject parent = new GameObject("ConversationCard", typeof(RectTransform));
            try
            {
                ConversationShellPanel panel = panelObject.AddComponent<ConversationShellPanel>();
                TextMeshProUGUI label = (TextMeshProUGUI)method.Invoke(panel, new object[] { parent.transform });
                GameObject display = label.transform.parent.parent.parent.gameObject;

                Assert.IsNull(
                    display.GetComponent<UIEffect>(),
                    "The conversation record frame should use static chrome so its right edge does not twitch on fractional canvas scales.");
                Assert.NotNull(display.GetComponent<Outline>());
            }
            finally
            {
                Object.DestroyImmediate(parent);
                Object.DestroyImmediate(panelObject);
            }
        }

        [Test]
        public void UpdateConversationLayout_AddsBottomSafetyPaddingToPreventLastLineClipping()
        {
            MethodInfo createMethod = typeof(ConversationShellPanel).GetMethod(
                "CreateConversationDisplay",
                BindingFlags.NonPublic | BindingFlags.Instance);
            MethodInfo updateLayoutMethod = typeof(ConversationShellPanel).GetMethod(
                "UpdateConversationLayout",
                BindingFlags.NonPublic | BindingFlags.Instance);
            FieldInfo conversationContentField = typeof(ConversationShellPanel).GetField(
                "conversationContent",
                BindingFlags.NonPublic | BindingFlags.Instance);

            Assert.NotNull(createMethod, "Expected ConversationShellPanel.CreateConversationDisplay to exist.");
            Assert.NotNull(updateLayoutMethod, "Expected ConversationShellPanel.UpdateConversationLayout to exist.");
            Assert.NotNull(conversationContentField, "Expected ConversationShellPanel.conversationContent to exist.");

            GameObject panelObject = new GameObject("ConversationShellPanel", typeof(RectTransform));
            GameObject parent = new GameObject("ConversationCard", typeof(RectTransform));
            try
            {
                ConversationShellPanel panel = panelObject.AddComponent<ConversationShellPanel>();
                TextMeshProUGUI label = (TextMeshProUGUI)createMethod.Invoke(panel, new object[] { parent.transform });
                label.text =
                    "**（Windows/macOS 需确保默认用 Python 打开 `.py` 文件，或通过终端执行更可靠）\n\n" +
                    "小提示：\n`range(1,6)` 是左闭右开区间，所以包含 1，不包含 6。\n" +
                    "正好是 1~5；\n使用 `if __name__ == \"__main__\"` 可以避免导入时自动执行。";

                const float LayoutWidth = 280f;
                updateLayoutMethod.Invoke(panel, new object[] { LayoutWidth });

                RectTransform content = conversationContentField.GetValue(panel) as RectTransform;
                Assert.NotNull(content);

                float preferredHeight = label.GetPreferredValues(label.text, LayoutWidth, 0f).y;
                float resolvedHeight = -content.offsetMin.y;
                Assert.GreaterOrEqual(
                    resolvedHeight + 0.5f,
                    preferredHeight + 16f,
                    "Expected extra bottom safety padding so the last conversation line remains fully visible.");
            }
            finally
            {
                Object.DestroyImmediate(parent);
                Object.DestroyImmediate(panelObject);
            }
        }

        [Test]
        public void BuildContent_ReservesEnoughHeightForAtLeastOneConversationExchange()
        {
            MethodInfo method = typeof(ConversationShellPanel).GetMethod(
                "BuildContent",
                BindingFlags.NonPublic | BindingFlags.Instance);

            Assert.NotNull(method, "Expected ConversationShellPanel.BuildContent to exist.");

            GameObject panelObject = new GameObject("ConversationShellPanel", typeof(RectTransform));
            GameObject contentRoot = new GameObject("ContentRoot", typeof(RectTransform));
            try
            {
                ConversationShellPanel panel = panelObject.AddComponent<ConversationShellPanel>();
                method.Invoke(panel, new object[] { contentRoot.GetComponent<RectTransform>() });

                FieldInfo conversationCardField = typeof(ConversationShellPanel).GetField(
                    "conversationCard",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                Assert.NotNull(conversationCardField);

                RectTransform conversationCard = conversationCardField.GetValue(panel) as RectTransform;
                Assert.NotNull(conversationCard);

                LayoutElement layout = conversationCard.GetComponent<LayoutElement>();
                Assert.NotNull(layout);
                Assert.AreEqual(232f, layout.minHeight, 0.01f);

                FieldInfo composerCardField = typeof(ConversationShellPanel).GetField(
                    "composerCard",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                FieldInfo inputFieldField = typeof(ConversationShellPanel).GetField(
                    "inputField",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                Assert.NotNull(composerCardField);
                Assert.NotNull(inputFieldField);

                RectTransform composerCard = composerCardField.GetValue(panel) as RectTransform;
                TMP_InputField inputField = inputFieldField.GetValue(panel) as TMP_InputField;
                Assert.NotNull(composerCard);
                Assert.NotNull(inputField);

                VerticalLayoutGroup composerLayout = composerCard.GetComponent<VerticalLayoutGroup>();
                LayoutElement inputLayout = inputField.GetComponent<LayoutElement>();
                Assert.NotNull(composerLayout);
                Assert.NotNull(inputLayout);
                Assert.AreEqual(16, composerLayout.padding.left);
                Assert.AreEqual(16, composerLayout.padding.right);
                Assert.AreEqual(44f, inputLayout.minHeight, 0.01f);
            }
            finally
            {
                Object.DestroyImmediate(contentRoot);
                Object.DestroyImmediate(panelObject);
            }
        }

        [Test]
        public void BuildContent_UsesCompactDarkConversationTitle()
        {
            MethodInfo method = typeof(ConversationShellPanel).GetMethod(
                "BuildContent",
                BindingFlags.NonPublic | BindingFlags.Instance);

            Assert.NotNull(method, "Expected ConversationShellPanel.BuildContent to exist.");

            GameObject panelObject = new GameObject("ConversationShellPanel", typeof(RectTransform));
            GameObject contentRoot = new GameObject("ContentRoot", typeof(RectTransform));
            try
            {
                ConversationShellPanel panel = panelObject.AddComponent<ConversationShellPanel>();
                method.Invoke(panel, new object[] { contentRoot.GetComponent<RectTransform>() });

                FieldInfo conversationCardField = typeof(ConversationShellPanel).GetField(
                    "conversationCard",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                Assert.NotNull(conversationCardField);

                RectTransform conversationCard = conversationCardField.GetValue(panel) as RectTransform;
                Assert.NotNull(conversationCard);

                TextMeshProUGUI title = conversationCard
                    .GetComponentsInChildren<TextMeshProUGUI>(true)
                    .FirstOrDefault(label => label.text == "当前对话");

                Assert.NotNull(title);
                Assert.AreEqual(18f, title.fontSize, 0.01f);
                Assert.AreEqual(0.08f, title.color.r, 0.001f);
                Assert.AreEqual(0.08f, title.color.g, 0.001f);
                Assert.AreEqual(0.08f, title.color.b, 0.001f);
                Assert.AreEqual(0.96f, title.color.a, 0.001f);
            }
            finally
            {
                Object.DestroyImmediate(contentRoot);
                Object.DestroyImmediate(panelObject);
            }
        }

        [Test]
        public void CreatePreferredEditorButton_AppliesConfiguredFontToAllVisibleLabels()
        {
            MethodInfo method = typeof(ConversationShellPanel).GetMethod(
                "CreatePreferredEditorButton",
                BindingFlags.NonPublic | BindingFlags.Instance);

            Assert.NotNull(method, "Expected ConversationShellPanel.CreatePreferredEditorButton to exist.");

            GameObject panelObject = new GameObject("ConversationShellPanel", typeof(RectTransform));
            GameObject parent = new GameObject("PreferredEditorContent", typeof(RectTransform));
            TMP_FontAsset fontAsset = null;
            try
            {
                fontAsset = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>("Assets/Fonts/ChineseFont.asset");
                Assert.NotNull(fontAsset, "Expected ChineseFont asset to exist for the dropdown font propagation test.");

                ConversationShellPanel panel = panelObject.AddComponent<ConversationShellPanel>();
                panel.ApplyFont(fontAsset);

                object result = method.Invoke(panel, new object[]
                {
                    parent.transform,
                    "Cursor",
                    "cursor"
                });

                Assert.IsInstanceOf<Button>(result);
                Button button = (Button)result;
                TextMeshProUGUI[] labels = button.GetComponentsInChildren<TextMeshProUGUI>(includeInactive: true);

                Assert.AreEqual(3, labels.Length, "Expected badge, value label, and checkmark label.");
                Assert.That(labels.Select(label => label.font).All(font => font == fontAsset), Is.True);
            }
            finally
            {
                Object.DestroyImmediate(parent);
                Object.DestroyImmediate(panelObject);
            }
        }

        [Test]
        public void CreatePreferredEditorDropdown_UsesNestedScrollRectWithSidebarFallback()
        {
            MethodInfo method = typeof(ConversationShellPanel).GetMethod(
                "CreatePreferredEditorDropdown",
                BindingFlags.NonPublic | BindingFlags.Instance);

            Assert.NotNull(method, "Expected ConversationShellPanel.CreatePreferredEditorDropdown to exist.");

            GameObject panelObject = new GameObject("ConversationShellPanel", typeof(RectTransform));
            GameObject sidebarObject = new GameObject("Sidebar", typeof(RectTransform), typeof(ScrollRect));
            GameObject parent = new GameObject("EditorCard", typeof(RectTransform));
            try
            {
                parent.transform.SetParent(sidebarObject.transform, false);

                ConversationShellPanel panel = panelObject.AddComponent<ConversationShellPanel>();
                typeof(ConversationShellPanel).GetField(
                    "sidebarScrollRect",
                    BindingFlags.NonPublic | BindingFlags.Instance)?.SetValue(panel, sidebarObject.GetComponent<ScrollRect>());

                object result = method.Invoke(panel, new object[] { parent.transform });

                Assert.IsInstanceOf<RectTransform>(result);
                RectTransform dropdown = (RectTransform)result;
                NestedScrollRect nestedScrollRect = dropdown.GetComponent<NestedScrollRect>();

                Assert.NotNull(nestedScrollRect, "Expected the dropdown to use the nested scroll rect helper.");
                Assert.AreSame(
                    sidebarObject.GetComponent<ScrollRect>(),
                    nestedScrollRect.ParentScrollRect,
                    "Expected the dropdown scroll rect to fall back to the sidebar scroll rect.");
            }
            finally
            {
                Object.DestroyImmediate(parent);
                Object.DestroyImmediate(sidebarObject);
                Object.DestroyImmediate(panelObject);
            }
        }

        [Test]
        public void CreateSimpleButton_UsesUiEffectAndKeepsLabelStaticAndReadable()
        {
            MethodInfo method = typeof(ConversationShellPanel).GetMethod(
                "CreateSimpleButton",
                BindingFlags.NonPublic | BindingFlags.Static);

            Assert.NotNull(method, "Expected ConversationShellPanel.CreateSimpleButton to exist.");

            GameObject parent = new GameObject("Buttons", typeof(RectTransform));
            try
            {
                object result = method.Invoke(null, new object[] { parent.transform, "开面板", 188f, 46f });

                Assert.IsInstanceOf<Button>(result);
                Button button = (Button)result;
                Image background = button.GetComponent<Image>();
                TextMeshProUGUI label = button.GetComponentInChildren<TextMeshProUGUI>();

                Assert.NotNull(button.GetComponent<UIEffect>(), "Expected UIEffect on the button root.");
                Assert.NotNull(background);
                Assert.NotNull(background.sprite, "Expected a real sprite so the button can render as a rounded pill.");
                Assert.AreEqual(Image.Type.Sliced, background.type);
                Assert.NotNull(label);
                Assert.IsNull(label.GetComponent("TMPAnimator"), "Expected button labels to stay static so Chinese text remains readable.");
                Assert.NotNull(label.font);
                Assert.AreEqual(14f, label.fontSize);
                Assert.False(label.enableAutoSizing);
                Assert.False(label.enableWordWrapping);
                Assert.AreEqual(FontStyles.Normal, label.fontStyle);
            }
            finally
            {
                Object.DestroyImmediate(parent);
            }
        }

        [Test]
        public void BuildSidebar_UsesSegmentedControlForModeSwitch()
        {
            MethodInfo method = typeof(ConversationShellPanel).GetMethod(
                "BuildSidebar",
                BindingFlags.NonPublic | BindingFlags.Instance);

            Assert.NotNull(method, "Expected ConversationShellPanel.BuildSidebar to exist.");

            GameObject panelObject = new GameObject("ConversationShellPanel", typeof(RectTransform));
            GameObject sidebarRoot = new GameObject(
                "SidebarContent",
                typeof(RectTransform),
                typeof(VerticalLayoutGroup),
                typeof(ContentSizeFitter));
            try
            {
                ConversationShellPanel panel = panelObject.AddComponent<ConversationShellPanel>();

                method.Invoke(panel, new object[] { sidebarRoot.GetComponent<RectTransform>() });

                SegmentedControl segmentedControl = sidebarRoot.GetComponentInChildren<SegmentedControl>(true);
                Assert.NotNull(segmentedControl, "Expected the mode switch to use Unity UI Extensions segmented control.");
                Assert.AreEqual(3, segmentedControl.GetComponentsInChildren<Button>(true).Length);
                Assert.AreEqual(3, segmentedControl.GetComponentsInChildren<Segment>(true).Length);
            }
            finally
            {
                Object.DestroyImmediate(sidebarRoot);
                Object.DestroyImmediate(panelObject);
            }
        }

        [Test]
        public void EnsureModeSegmentSprites_ReassignsMissingSpritesBeforeSegmentedLayout()
        {
            MethodInfo buildSidebarMethod = typeof(ConversationShellPanel).GetMethod(
                "BuildSidebar",
                BindingFlags.NonPublic | BindingFlags.Instance);
            MethodInfo ensureSpritesMethod = typeof(ConversationShellPanel).GetMethod(
                "EnsureModeSegmentSprites",
                BindingFlags.NonPublic | BindingFlags.Instance);

            Assert.NotNull(buildSidebarMethod, "Expected ConversationShellPanel.BuildSidebar to exist.");
            Assert.NotNull(ensureSpritesMethod, "Expected ConversationShellPanel.EnsureModeSegmentSprites to exist.");

            GameObject panelObject = new GameObject("ConversationShellPanel", typeof(RectTransform));
            GameObject sidebarRoot = new GameObject(
                "SidebarContent",
                typeof(RectTransform),
                typeof(VerticalLayoutGroup),
                typeof(ContentSizeFitter));
            try
            {
                ConversationShellPanel panel = panelObject.AddComponent<ConversationShellPanel>();
                buildSidebarMethod.Invoke(panel, new object[] { sidebarRoot.GetComponent<RectTransform>() });

                SegmentedControl segmentedControl = sidebarRoot.GetComponentInChildren<SegmentedControl>(true);
                Assert.NotNull(segmentedControl, "Expected segmented control to exist before sprite repair.");

                Image containerImage = segmentedControl.GetComponent<Image>();
                Button[] segmentButtons = segmentedControl.GetComponentsInChildren<Button>(true);
                Assert.GreaterOrEqual(segmentButtons.Length, 2, "Expected at least two segment buttons.");

                if (containerImage != null)
                {
                    containerImage.sprite = null;
                }

                segmentButtons[0].image.sprite = null;
                segmentButtons[1].image.sprite = null;

                ensureSpritesMethod.Invoke(panel, null);

                if (containerImage != null)
                {
                    Assert.NotNull(containerImage.sprite, "Expected segmented control container sprite to be restored.");
                }

                Assert.That(
                    segmentButtons.All(button => button.image != null && button.image.sprite != null),
                    Is.True,
                    "Expected all segment buttons to have a valid sprite after repair.");
                Assert.DoesNotThrow(
                    segmentedControl.LayoutSegments,
                    "Expected segmented control layout to handle repaired button sprites without throwing.");
            }
            finally
            {
                Object.DestroyImmediate(sidebarRoot);
                Object.DestroyImmediate(panelObject);
            }
        }

        [TestCase("conversation", null, "ConversationCard")]
        [TestCase("history", null, "RecentSessionsCard")]
        [TestCase("settings", null, "EditorCard")]
        [TestCase("settings", "avatar", "EditorCard")]
        [TestCase("tasks", null, "ModeCard")]
        public void ResolveInlineFocusCardKey_MapsKnownPanelsToVisibleCards(string panel, string section, string expectedCardKey)
        {
            MethodInfo method = typeof(ConversationShellPanel).GetMethod(
                "ResolveInlineFocusCardKey",
                BindingFlags.NonPublic | BindingFlags.Static);

            Assert.NotNull(method, "Expected ConversationShellPanel.ResolveInlineFocusCardKey to exist.");

            object result = method.Invoke(null, new object[] { panel, section });

            Assert.IsInstanceOf<string>(result);
            Assert.AreEqual(expectedCardKey, (string)result);
        }

        [Test]
        public void CreateSimpleButton_UsesConfiguredChineseFontWhenApplied()
        {
            MethodInfo createMethod = typeof(ConversationShellPanel).GetMethod(
                "CreateSimpleButton",
                BindingFlags.NonPublic | BindingFlags.Static);
            MethodInfo applyMethod = typeof(ConversationShellPanel).GetMethod(
                "ApplyConfiguredFont",
                BindingFlags.NonPublic | BindingFlags.Static);

            Assert.NotNull(createMethod, "Expected ConversationShellPanel.CreateSimpleButton to exist.");
            Assert.NotNull(applyMethod, "Expected ConversationShellPanel.ApplyConfiguredFont to exist.");

            TMP_FontAsset fontAsset = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>("Assets/Fonts/ChineseFont.asset");
            Assert.NotNull(fontAsset, "Expected ChineseFont asset to exist for UI readability.");

            GameObject parent = new GameObject("Buttons", typeof(RectTransform));
            try
            {
                Button button = (Button)createMethod.Invoke(null, new object[] { parent.transform, "开面板", 188f, 46f });
                TextMeshProUGUI label = button.GetComponentInChildren<TextMeshProUGUI>();
                Assert.NotNull(label);

                applyMethod.Invoke(null, new object[] { label, fontAsset });

                Assert.AreSame(fontAsset, label.font);
            }
            finally
            {
                Object.DestroyImmediate(parent);
            }
        }

        [Test]
        public void CreateLabel_KeepsStaticTextEvenWhenTmpeffectsResourcesAreAvailable()
        {
            MethodInfo method = typeof(ConversationShellPanel).GetMethod(
                "CreateLabel",
                BindingFlags.NonPublic | BindingFlags.Static);

            Assert.NotNull(method, "Expected ConversationShellPanel.CreateLabel to exist.");
            GameObject parent = new GameObject("Labels", typeof(RectTransform));
            try
            {
                TextMeshProUGUI label = (TextMeshProUGUI)method.Invoke(
                    null,
                    new object[] { parent.transform, "当前对话", 20f, FontStyles.Bold });

                Assert.NotNull(label);
                Assert.IsNull(label.GetComponent("TMPAnimator"), "Expected panel labels to stay static so conversation records do not flicker.");
            }
            finally
            {
                Object.DestroyImmediate(parent);
            }
        }

        [Test]
        public void ResolveStageDockOpenSide_KeepsCurrentSideUntilAlternateSideIsClearlyBetter()
        {
            MethodInfo method = typeof(ConversationShellPanel).GetMethod(
                "ResolveStageDockOpenSide",
                BindingFlags.NonPublic | BindingFlags.Static);

            Assert.NotNull(method, "Expected ConversationShellPanel.ResolveStageDockOpenSide to exist.");

            Assert.True((bool)method.Invoke(null, new object[] { true, 288f, 328f, 420f, 56f }));
            Assert.False((bool)method.Invoke(null, new object[] { true, 132f, 364f, 420f, 56f }));
            Assert.False((bool)method.Invoke(null, new object[] { false, 304f, 274f, 420f, 56f }));
            Assert.True((bool)method.Invoke(null, new object[] { false, 398f, 148f, 420f, 56f }));
        }

        [Test]
        public void ComputeStageDockPanelSize_ClampsDetailWidthOnNarrowCanvas()
        {
            MethodInfo method = typeof(ConversationShellPanel).GetMethod(
                "ComputeStageDockPanelSize",
                BindingFlags.NonPublic | BindingFlags.Static);

            Assert.NotNull(method, "Expected ConversationShellPanel.ComputeStageDockPanelSize to exist.");

            Vector2 largeCanvasDetail = (Vector2)method.Invoke(
                null,
                new object[] { new Rect(0f, 0f, 1920f, 1080f), true, 16f });
            Vector2 narrowCanvasDetail = (Vector2)method.Invoke(
                null,
                new object[] { new Rect(0f, 0f, 960f, 620f), true, 16f });

            Assert.AreEqual(320f, largeCanvasDetail.x, 0.01f);
            Assert.AreEqual(500f, largeCanvasDetail.y, 0.01f);
            Assert.Less(narrowCanvasDetail.x, 320f);
            Assert.Less(narrowCanvasDetail.y, 520f);
            Assert.GreaterOrEqual(narrowCanvasDetail.x, 272f);
            Assert.GreaterOrEqual(narrowCanvasDetail.y, 360f);
        }

        [Test]
        public void ShouldUseSingleColumnStageLayout_FallsBackWhenDetailPanelGetsTooNarrow()
        {
            MethodInfo method = typeof(ConversationShellPanel).GetMethod(
                "ShouldUseSingleColumnStageLayout",
                BindingFlags.NonPublic | BindingFlags.Static);

            Assert.NotNull(method, "Expected ConversationShellPanel.ShouldUseSingleColumnStageLayout to exist.");

            Assert.True((bool)method.Invoke(null, new object[] { false, 300f }));
            Assert.True((bool)method.Invoke(null, new object[] { true, 320f }));
            Assert.True((bool)method.Invoke(null, new object[] { true, 336f }));
            Assert.False((bool)method.Invoke(null, new object[] { true, 440f }));
        }

        [Test]
        public void ComputeStageDockPlacement_LeftPanelLeavesProtectedModelCenterGap()
        {
            MethodInfo method = typeof(ConversationShellPanel).GetMethod(
                "ComputeStageDockPlacement",
                BindingFlags.NonPublic | BindingFlags.Static);

            Assert.NotNull(method, "Expected ConversationShellPanel.ComputeStageDockPlacement to exist.");

            object placement = method.Invoke(
                null,
                new object[]
                {
                    new Rect(0f, 0f, 750f, 1000f),
                    new Vector2(0.5f, 0.5f),
                    new Vector2(0.52f, 0.5f),
                    new Vector2(320f, 500f),
                    260f,
                    16f,
                    false,
                });

            PropertyInfo pivotProperty = placement.GetType().GetProperty("Pivot");
            PropertyInfo anchoredPositionProperty = placement.GetType().GetProperty("AnchoredPosition");
            Assert.NotNull(pivotProperty);
            Assert.NotNull(anchoredPositionProperty);

            Vector2 pivot = (Vector2)pivotProperty.GetValue(placement);
            Vector2 anchoredPosition = (Vector2)anchoredPositionProperty.GetValue(placement);
            Assert.AreEqual(1f, pivot.x, 0.001f);

            float anchorLocalX = (0.52f - 0.5f) * 750f;
            float panelRightEdge = anchorLocalX + anchoredPosition.x;
            Assert.LessOrEqual(panelRightEdge, -20f);
        }

        [Test]
        public void SetStageState_SingleColumnStageLocksContentWidth()
        {
            MethodInfo applyResponsiveLayoutMethod = typeof(ConversationShellPanel).GetMethod(
                "ApplyResponsiveLayout",
                BindingFlags.NonPublic | BindingFlags.Instance);
            FieldInfo targetCanvasField = typeof(ConversationShellPanel).GetField(
                "targetCanvas",
                BindingFlags.NonPublic | BindingFlags.Instance);
            FieldInfo panelRootField = typeof(ConversationShellPanel).GetField(
                "panelRoot",
                BindingFlags.NonPublic | BindingFlags.Instance);
            FieldInfo contentSectionField = typeof(ConversationShellPanel).GetField(
                "contentSection",
                BindingFlags.NonPublic | BindingFlags.Instance);
            FieldInfo composerCardField = typeof(ConversationShellPanel).GetField(
                "composerCard",
                BindingFlags.NonPublic | BindingFlags.Instance);
            FieldInfo composerButtonGridField = typeof(ConversationShellPanel).GetField(
                "composerButtonGrid",
                BindingFlags.NonPublic | BindingFlags.Instance);

            Assert.NotNull(applyResponsiveLayoutMethod, "Expected ConversationShellPanel.ApplyResponsiveLayout to exist.");
            Assert.NotNull(targetCanvasField, "Expected ConversationShellPanel.targetCanvas to exist.");
            Assert.NotNull(panelRootField, "Expected ConversationShellPanel.panelRoot to exist.");
            Assert.NotNull(contentSectionField, "Expected ConversationShellPanel.contentSection to exist.");
            Assert.NotNull(composerCardField, "Expected ConversationShellPanel.composerCard to exist.");
            Assert.NotNull(composerButtonGridField, "Expected ConversationShellPanel.composerButtonGrid to exist.");

            GameObject canvasObject = new GameObject(
                "StageCanvas",
                typeof(RectTransform),
                typeof(Canvas),
                typeof(CanvasScaler),
                typeof(GraphicRaycaster));
            GameObject panelObject = new GameObject("ConversationShellPanelDriver", typeof(RectTransform));
            try
            {
                RectTransform canvasRect = canvasObject.GetComponent<RectTransform>();
                canvasRect.pivot = new Vector2(0.5f, 0.5f);
                canvasRect.sizeDelta = new Vector2(750f, 1000f);

                Canvas canvas = canvasObject.GetComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                panelObject.transform.SetParent(canvasObject.transform, false);

                ConversationShellPanel panel = panelObject.AddComponent<ConversationShellPanel>();
                targetCanvasField.SetValue(panel, canvas);

                panel.SetStageState(true, false, true, new Vector2(0.52f, 0.5f));

                RectTransform panelRoot = panelRootField.GetValue(panel) as RectTransform;
                RectTransform contentSection = contentSectionField.GetValue(panel) as RectTransform;
                RectTransform composerCard = composerCardField.GetValue(panel) as RectTransform;
                GridLayoutGroup composerButtonGrid = composerButtonGridField.GetValue(panel) as GridLayoutGroup;
                Assert.NotNull(panelRoot);
                Assert.NotNull(contentSection);
                Assert.NotNull(composerCard);
                Assert.NotNull(composerButtonGrid);

                HorizontalLayoutGroup rootLayout = panelRoot.GetComponent<HorizontalLayoutGroup>();
                LayoutElement contentLayout = contentSection.GetComponent<LayoutElement>();
                VerticalLayoutGroup contentVerticalLayout = contentSection.GetComponent<VerticalLayoutGroup>();
                Assert.NotNull(rootLayout);
                Assert.NotNull(contentLayout);
                Assert.NotNull(contentVerticalLayout);

                composerButtonGrid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
                composerButtonGrid.constraintCount = 3;
                composerButtonGrid.cellSize = new Vector2(116f, 38f);
                Canvas.ForceUpdateCanvases();
                LayoutRebuilder.ForceRebuildLayoutImmediate(panelRoot);

                applyResponsiveLayoutMethod.Invoke(panel, null);
                Canvas.ForceUpdateCanvases();
                LayoutRebuilder.ForceRebuildLayoutImmediate(panelRoot);

                float expectedContentWidth = panelRoot.rect.width - rootLayout.padding.left - rootLayout.padding.right;
                Assert.False(rootLayout.childForceExpandWidth);
                Assert.AreEqual(expectedContentWidth, contentLayout.minWidth, 0.01f);
                Assert.AreEqual(expectedContentWidth, contentLayout.preferredWidth, 0.01f);
                Assert.AreEqual(0f, contentLayout.flexibleWidth, 0.01f);

                float expectedComposerWidth = contentSection.rect.width -
                    contentVerticalLayout.padding.left -
                    contentVerticalLayout.padding.right;
                Assert.LessOrEqual(
                    composerCard.rect.width,
                    expectedComposerWidth + 0.01f,
                    "The compact composer card should stay inside the content column instead of stretching toward the character model.");
                Assert.LessOrEqual(
                    composerButtonGrid.constraintCount,
                    2,
                    "The compact composer actions should wrap instead of forcing a three-column row wider than the dock.");
            }
            finally
            {
                Object.DestroyImmediate(panelObject);
                Object.DestroyImmediate(canvasObject);
            }
        }

        [Test]
        public void SetVisible_DirectShowUsesStageDockGeometryInsteadOfFullscreenFallback()
        {
            FieldInfo targetCanvasField = typeof(ConversationShellPanel).GetField(
                "targetCanvas",
                BindingFlags.NonPublic | BindingFlags.Instance);
            FieldInfo panelRootField = typeof(ConversationShellPanel).GetField(
                "panelRoot",
                BindingFlags.NonPublic | BindingFlags.Instance);

            Assert.NotNull(targetCanvasField, "Expected ConversationShellPanel.targetCanvas to exist.");
            Assert.NotNull(panelRootField, "Expected ConversationShellPanel.panelRoot to exist.");

            GameObject canvasObject = new GameObject(
                "StageCanvas",
                typeof(RectTransform),
                typeof(Canvas),
                typeof(CanvasScaler),
                typeof(GraphicRaycaster));
            GameObject panelObject = new GameObject("ConversationShellPanelDriver", typeof(RectTransform));
            try
            {
                RectTransform canvasRect = canvasObject.GetComponent<RectTransform>();
                canvasRect.pivot = new Vector2(0.5f, 0.5f);
                canvasRect.sizeDelta = new Vector2(1110f, 948f);

                Canvas canvas = canvasObject.GetComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                panelObject.transform.SetParent(canvasObject.transform, false);

                ConversationShellPanel panel = panelObject.AddComponent<ConversationShellPanel>();
                targetCanvasField.SetValue(panel, canvas);

                panel.SetStageState(false, false, false, new Vector2(0.76f, 0.52f));
                panel.SetVisible(true);
                Canvas.ForceUpdateCanvases();

                RectTransform panelRoot = panelRootField.GetValue(panel) as RectTransform;
                Assert.NotNull(panelRoot);
                Assert.AreEqual(panelRoot.anchorMin, panelRoot.anchorMax, "Direct show should keep the shell docked to one stage anchor.");
                Assert.LessOrEqual(panelRoot.sizeDelta.x, 320f, "Direct show should not stretch into the character model area.");
            }
            finally
            {
                Object.DestroyImmediate(panelObject);
                Object.DestroyImmediate(canvasObject);
            }
        }

        [Test]
        public void SetVisible_ReappliesStageDockGeometryWhenBuiltHiddenFirst()
        {
            FieldInfo targetCanvasField = typeof(ConversationShellPanel).GetField(
                "targetCanvas",
                BindingFlags.NonPublic | BindingFlags.Instance);
            FieldInfo panelRootField = typeof(ConversationShellPanel).GetField(
                "panelRoot",
                BindingFlags.NonPublic | BindingFlags.Instance);
            FieldInfo stageDockEnabledField = typeof(ConversationShellPanel).GetField(
                "stageDockEnabled",
                BindingFlags.NonPublic | BindingFlags.Instance);
            FieldInfo stageDetailExpandedField = typeof(ConversationShellPanel).GetField(
                "stageDetailExpanded",
                BindingFlags.NonPublic | BindingFlags.Instance);
            FieldInfo stageDockViewportAnchorField = typeof(ConversationShellPanel).GetField(
                "stageDockViewportAnchor",
                BindingFlags.NonPublic | BindingFlags.Instance);

            Assert.NotNull(targetCanvasField, "Expected ConversationShellPanel.targetCanvas to exist.");
            Assert.NotNull(panelRootField, "Expected ConversationShellPanel.panelRoot to exist.");
            Assert.NotNull(stageDockEnabledField, "Expected ConversationShellPanel.stageDockEnabled to exist.");
            Assert.NotNull(stageDetailExpandedField, "Expected ConversationShellPanel.stageDetailExpanded to exist.");
            Assert.NotNull(stageDockViewportAnchorField, "Expected ConversationShellPanel.stageDockViewportAnchor to exist.");

            GameObject canvasObject = new GameObject(
                "StageCanvas",
                typeof(RectTransform),
                typeof(Canvas),
                typeof(CanvasScaler),
                typeof(GraphicRaycaster));
            GameObject panelObject = new GameObject("ConversationShellPanelDriver", typeof(RectTransform));
            try
            {
                RectTransform canvasRect = canvasObject.GetComponent<RectTransform>();
                canvasRect.pivot = new Vector2(0.5f, 0.5f);
                canvasRect.sizeDelta = new Vector2(1110f, 948f);

                Canvas canvas = canvasObject.GetComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                panelObject.transform.SetParent(canvasObject.transform, false);

                ConversationShellPanel panel = panelObject.AddComponent<ConversationShellPanel>();
                targetCanvasField.SetValue(panel, canvas);

                panel.SetVisible(false);

                RectTransform panelRoot = panelRootField.GetValue(panel) as RectTransform;
                Assert.NotNull(panelRoot);
                Assert.AreNotEqual(panelRoot.anchorMin, panelRoot.anchorMax);

                stageDockEnabledField.SetValue(panel, true);
                stageDetailExpandedField.SetValue(panel, true);
                stageDockViewportAnchorField.SetValue(panel, new Vector2(0.76f, 0.52f));

                panel.SetVisible(true);
                Canvas.ForceUpdateCanvases();

                Assert.AreEqual(panelRoot.anchorMin, panelRoot.anchorMax);
                Assert.LessOrEqual(panelRoot.sizeDelta.x, 320f);
            }
            finally
            {
                Object.DestroyImmediate(panelObject);
                Object.DestroyImmediate(canvasObject);
            }
        }

        [Test]
        public void UpdatePreferredEditorDropdownState_DoesNotResetScrollWhenAlreadyVisible()
        {
            MethodInfo method = typeof(ConversationShellPanel).GetMethod(
                "UpdatePreferredEditorDropdownState",
                BindingFlags.NonPublic | BindingFlags.Instance);

            Assert.NotNull(method, "Expected ConversationShellPanel.UpdatePreferredEditorDropdownState to exist.");

            GameObject panelObject = new GameObject("ConversationShellPanel", typeof(RectTransform));
            GameObject dropdownObject = new GameObject(
                "PreferredEditorDropdown",
                typeof(RectTransform),
                typeof(Image),
                typeof(LayoutElement),
                typeof(CanvasGroup),
                typeof(NestedScrollRect));
            GameObject contentObject = new GameObject(
                "PreferredEditorContent",
                typeof(RectTransform),
                typeof(VerticalLayoutGroup),
                typeof(ContentSizeFitter));
            GameObject viewportObject = new GameObject(
                "Viewport",
                typeof(RectTransform),
                typeof(Image),
                typeof(RectMask2D));
            GameObject optionObject = new GameObject("Option", typeof(RectTransform));
            try
            {
                RectTransform viewport = viewportObject.GetComponent<RectTransform>();
                viewport.SetParent(dropdownObject.transform, false);
                viewport.anchorMin = Vector2.zero;
                viewport.anchorMax = Vector2.one;
                viewport.sizeDelta = new Vector2(180f, 64f);

                RectTransform content = contentObject.GetComponent<RectTransform>();
                content.SetParent(viewport, false);
                content.anchorMin = new Vector2(0f, 1f);
                content.anchorMax = new Vector2(1f, 1f);
                content.pivot = new Vector2(0.5f, 1f);
                content.sizeDelta = new Vector2(180f, 220f);
                optionObject.transform.SetParent(contentObject.transform, false);

                ConversationShellPanel panel = panelObject.AddComponent<ConversationShellPanel>();
                NestedScrollRect dropdownScrollRect = dropdownObject.GetComponent<NestedScrollRect>();
                dropdownScrollRect.viewport = viewport;
                dropdownScrollRect.content = content;
                dropdownScrollRect.verticalNormalizedPosition = 0.38f;

                typeof(ConversationShellPanel).GetField(
                    "preferredEditorDropdownContainer",
                    BindingFlags.NonPublic | BindingFlags.Instance)?.SetValue(panel, dropdownObject.GetComponent<RectTransform>());
                typeof(ConversationShellPanel).GetField(
                    "preferredEditorDropdownContent",
                    BindingFlags.NonPublic | BindingFlags.Instance)?.SetValue(panel, contentObject.GetComponent<RectTransform>());
                typeof(ConversationShellPanel).GetField(
                    "preferredEditorDropdownScrollRect",
                    BindingFlags.NonPublic | BindingFlags.Instance)?.SetValue(panel, dropdownScrollRect);
                typeof(ConversationShellPanel).GetField(
                    "preferredEditorDropdownExpanded",
                    BindingFlags.NonPublic | BindingFlags.Instance)?.SetValue(panel, true);
                typeof(ConversationShellPanel).GetField(
                    "preferredEditorDropdownVisible",
                    BindingFlags.NonPublic | BindingFlags.Instance)?.SetValue(panel, true);

                method.Invoke(panel, null);

                Assert.AreEqual(0.38f, dropdownScrollRect.verticalNormalizedPosition, 0.001f);
            }
            finally
            {
                Object.DestroyImmediate(optionObject);
                Object.DestroyImmediate(contentObject);
                Object.DestroyImmediate(viewportObject);
                Object.DestroyImmediate(dropdownObject);
                Object.DestroyImmediate(panelObject);
            }
        }
    }
}
