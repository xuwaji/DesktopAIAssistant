using System.Linq;
using System.Reflection;
using DesktopAI;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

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
                Assert.AreEqual(96f, layout.minHeight, 0.01f);
            }
            finally
            {
                Object.DestroyImmediate(parent);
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
            Font sourceFont = null;
            TMP_FontAsset fontAsset = null;
            try
            {
                sourceFont = Font.CreateDynamicFontFromOSFont("Arial", 16);
                Assert.NotNull(sourceFont, "Expected a dynamic OS font for the TMP test.");
                fontAsset = TMP_FontAsset.CreateFontAsset(sourceFont);
                Assert.NotNull(fontAsset, "Expected to create a TMP font asset for the dropdown test.");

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
                if (fontAsset != null)
                {
                    Object.DestroyImmediate(fontAsset);
                }

                if (sourceFont != null)
                {
                    Object.DestroyImmediate(sourceFont);
                }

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
            GameObject optionObject = new GameObject("Option", typeof(RectTransform));
            try
            {
                contentObject.transform.SetParent(dropdownObject.transform, false);
                optionObject.transform.SetParent(contentObject.transform, false);

                ConversationShellPanel panel = panelObject.AddComponent<ConversationShellPanel>();
                NestedScrollRect dropdownScrollRect = dropdownObject.GetComponent<NestedScrollRect>();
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
                Object.DestroyImmediate(dropdownObject);
                Object.DestroyImmediate(panelObject);
            }
        }
    }
}
