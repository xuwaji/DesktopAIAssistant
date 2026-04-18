using System.Collections.Generic;
using System.Reflection;
using Coffee.UIEffects;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using UnityEditor;

namespace DesktopAI.Tests.Editor
{
    public sealed class PetStageShellAndMotionEditorTests
    {
        [Test]
        public void MotionProfiles_DefaultDensity_CompanionIsMostExpressive()
        {
            PetMotionProfileLibrary defaults = PetMotionProfileLibrary.CreateDefault();

            PetModeMotionProfile companion = defaults.Resolve(SessionModes.Companion);
            PetModeMotionProfile chat = defaults.Resolve(SessionModes.Chat);
            PetModeMotionProfile coding = defaults.Resolve(SessionModes.Coding);

            Assert.Greater(companion.SpeechGestureFrequency, chat.SpeechGestureFrequency);
            Assert.Greater(chat.SpeechGestureFrequency, coding.SpeechGestureFrequency);
            Assert.Greater(companion.InteractionResponseChance, coding.InteractionResponseChance);
        }

        [Test]
        public void MotionProfiles_ResolveUnknown_FallsBackToChat()
        {
            PetMotionProfileLibrary defaults = PetMotionProfileLibrary.CreateDefault();

            PetModeMotionProfile unknown = defaults.Resolve("unknown-mode");
            PetModeMotionProfile chat = defaults.Resolve(SessionModes.Chat);

            Assert.AreEqual(chat.ModeId, unknown.ModeId);
            Assert.AreEqual(chat.SpeechGestureFrequency, unknown.SpeechGestureFrequency, 0.0001f);
        }

        [Test]
        public void StageShellStateMachine_ClosePanelExplicitlyHidesEvenWhenPinned()
        {
            PetStageShellStateMachine state = new PetStageShellStateMachine();

            state.SetPointerOverPet(true);
            Assert.True(state.IsRadialVisible);
            Assert.False(state.IsPanelVisible);

            state.SetPinned(true);
            Assert.True(state.IsPinned);
            Assert.True(state.IsPanelVisible);

            state.SetPointerOverPet(false);
            Assert.True(state.IsRadialVisible);
            Assert.True(state.IsPanelVisible);

            state.TogglePanel();
            Assert.False(state.IsPinned);
            Assert.False(state.IsPanelVisible);
        }

        [Test]
        public void SpeechTimeline_Order_StartThenMidThenEnd()
        {
            PetMotionProfileLibrary defaults = PetMotionProfileLibrary.CreateDefault();
            PetModeMotionProfile profile = defaults.Resolve(SessionModes.Chat);

            IReadOnlyList<SpeechCue> timeline = SpeechChoreographyDirector.BuildCueTimeline(profile, 6f, 42);

            Assert.GreaterOrEqual(timeline.Count, 2);
            Assert.AreEqual(SpeechCueType.Start, timeline[0].Type);
            Assert.AreEqual(SpeechCueType.End, timeline[timeline.Count - 1].Type);

            for (int i = 1; i < timeline.Count; i++)
            {
                Assert.GreaterOrEqual(timeline[i].TimeSeconds, timeline[i - 1].TimeSeconds);
            }
        }

        [Test]
        public void SpeechTimeline_CompanionProducesMoreMidCuesThanCoding()
        {
            PetMotionProfileLibrary defaults = PetMotionProfileLibrary.CreateDefault();
            IReadOnlyList<SpeechCue> companionTimeline = SpeechChoreographyDirector.BuildCueTimeline(
                defaults.Resolve(SessionModes.Companion),
                8f,
                7);
            IReadOnlyList<SpeechCue> codingTimeline = SpeechChoreographyDirector.BuildCueTimeline(
                defaults.Resolve(SessionModes.Coding),
                8f,
                7);

            int companionMid = CountType(companionTimeline, SpeechCueType.Mid);
            int codingMid = CountType(codingTimeline, SpeechCueType.Mid);

            Assert.Greater(companionMid, codingMid);
        }

        [Test]
        public void StageDockPlacement_NearRightEdge_OpensToLeftAndStaysInside()
        {
            MethodInfo method = typeof(ConversationShellPanel).GetMethod(
                "ComputeStageDockPlacement",
                BindingFlags.NonPublic | BindingFlags.Static);
            Assert.NotNull(method, "Expected ConversationShellPanel.ComputeStageDockPlacement to exist.");

            object placement = method.Invoke(
                null,
                new object[]
                {
                    new Rect(0f, 0f, 1280f, 720f),
                    new Vector2(0.5f, 0.5f),
                    new Vector2(0.88f, 0.5f),
                    new Vector2(360f, 560f),
                    32f,
                    12f,
                    false,
                });

            PropertyInfo pivotProperty = placement.GetType().GetProperty("Pivot");
            PropertyInfo anchoredPositionProperty = placement.GetType().GetProperty("AnchoredPosition");
            Assert.NotNull(pivotProperty);
            Assert.NotNull(anchoredPositionProperty);

            Vector2 pivot = (Vector2)pivotProperty.GetValue(placement);
            Vector2 anchoredPosition = (Vector2)anchoredPositionProperty.GetValue(placement);

            Assert.AreEqual(1f, pivot.x, 0.001f);
            Assert.Less(anchoredPosition.x, 0f);
        }

        [Test]
        public void StageShell_BuildsReadableSideButtonsInsteadOfRoundTextDots()
        {
            GameObject canvasObject = new GameObject("Canvas", typeof(RectTransform), typeof(Canvas));
            GameObject shellObject = new GameObject("PetShell", typeof(RectTransform));
            GameObject anchorObject = new GameObject("Anchor");
            try
            {
                Canvas canvas = canvasObject.GetComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;

                PetStageShellController shell = shellObject.AddComponent<PetStageShellController>();
                shell.Bind(null, canvas, anchorObject.transform, null);

                FieldInfo panelButtonField = typeof(PetStageShellController).GetField(
                    "panelToggleButton",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                Assert.NotNull(panelButtonField, "Expected panelToggleButton field to exist.");

                Button panelButton = panelButtonField.GetValue(shell) as Button;
                Assert.NotNull(panelButton, "Expected the shell to build the panel toggle button.");

                RectTransform rect = panelButton.GetComponent<RectTransform>();
                TextMeshProUGUI label = panelButton.GetComponentInChildren<TextMeshProUGUI>();

                Assert.Greater(rect.sizeDelta.x, rect.sizeDelta.y, "Expected a horizontal pill button instead of a circular ring.");
                Assert.NotNull(panelButton.GetComponent<UIEffect>(), "Expected the shell button root to use UIEffect.");
                Assert.NotNull(label);
                Assert.IsNull(label.GetComponent("TMPAnimator"), "Expected shell button labels to stay static for readable Chinese text.");
                Assert.False(label.enableWordWrapping);
            }
            finally
            {
                Object.DestroyImmediate(anchorObject);
                Object.DestroyImmediate(shellObject);
                Object.DestroyImmediate(canvasObject);
            }
        }

        [Test]
        public void StageShell_RecordButtonDefaultsToExplicitStartLabel()
        {
            GameObject canvasObject = new GameObject("Canvas", typeof(RectTransform), typeof(Canvas));
            GameObject shellObject = new GameObject("PetShell", typeof(RectTransform));
            GameObject anchorObject = new GameObject("Anchor");
            try
            {
                Canvas canvas = canvasObject.GetComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;

                PetStageShellController shell = shellObject.AddComponent<PetStageShellController>();
                shell.Bind(null, canvas, anchorObject.transform, null);

                FieldInfo recordButtonField = typeof(PetStageShellController).GetField(
                    "recordButton",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                Assert.NotNull(recordButtonField, "Expected recordButton field to exist.");

                Button recordButton = recordButtonField.GetValue(shell) as Button;
                Assert.NotNull(recordButton, "Expected the shell to build the record button.");

                TextMeshProUGUI label = recordButton.GetComponentInChildren<TextMeshProUGUI>();
                Assert.NotNull(label);
                Assert.AreEqual("开始录音", label.text);
            }
            finally
            {
                Object.DestroyImmediate(anchorObject);
                Object.DestroyImmediate(shellObject);
                Object.DestroyImmediate(canvasObject);
            }
        }

        [Test]
        public void StageShell_UsesCompactDesktopSizingForSideButtons()
        {
            GameObject canvasObject = new GameObject("Canvas", typeof(RectTransform), typeof(Canvas));
            GameObject shellObject = new GameObject("PetShell", typeof(RectTransform));
            GameObject anchorObject = new GameObject("Anchor");
            try
            {
                Canvas canvas = canvasObject.GetComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;

                PetStageShellController shell = shellObject.AddComponent<PetStageShellController>();
                shell.Bind(null, canvas, anchorObject.transform, null);

                FieldInfo radialRootField = typeof(PetStageShellController).GetField(
                    "radialRoot",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                FieldInfo panelButtonField = typeof(PetStageShellController).GetField(
                    "panelToggleButton",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                FieldInfo pinButtonField = typeof(PetStageShellController).GetField(
                    "alwaysPinButton",
                    BindingFlags.NonPublic | BindingFlags.Instance);

                Assert.NotNull(radialRootField);
                Assert.NotNull(panelButtonField);
                Assert.NotNull(pinButtonField);

                RectTransform radialRoot = radialRootField.GetValue(shell) as RectTransform;
                Button panelButton = panelButtonField.GetValue(shell) as Button;
                Button pinButton = pinButtonField.GetValue(shell) as Button;

                Assert.NotNull(radialRoot);
                Assert.NotNull(panelButton);
                Assert.NotNull(pinButton);

                Assert.AreEqual(new Vector2(148f, 380f), radialRoot.sizeDelta);
                Assert.AreEqual(new Vector2(140f, 42f), panelButton.GetComponent<RectTransform>().sizeDelta);
                Assert.AreEqual(new Vector2(128f, 40f), pinButton.GetComponent<RectTransform>().sizeDelta);
                Assert.AreEqual(14f, panelButton.GetComponentInChildren<TextMeshProUGUI>().fontSize, 0.01f);
            }
            finally
            {
                Object.DestroyImmediate(anchorObject);
                Object.DestroyImmediate(shellObject);
                Object.DestroyImmediate(canvasObject);
            }
        }

        [Test]
        public void StageShell_MovesSideButtonListFartherFromPet()
        {
            GameObject canvasObject = new GameObject("Canvas", typeof(RectTransform), typeof(Canvas));
            GameObject shellObject = new GameObject("PetShell", typeof(RectTransform));
            GameObject anchorObject = new GameObject("Anchor");
            try
            {
                Canvas canvas = canvasObject.GetComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;

                PetStageShellController shell = shellObject.AddComponent<PetStageShellController>();
                shell.Bind(null, canvas, anchorObject.transform, null);

                FieldInfo radialRootField = typeof(PetStageShellController).GetField(
                    "radialRoot",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                Assert.NotNull(radialRootField);

                RectTransform radialRoot = radialRootField.GetValue(shell) as RectTransform;
                Assert.NotNull(radialRoot);
                Assert.AreEqual(216f, radialRoot.anchoredPosition.x, 0.01f);
            }
            finally
            {
                Object.DestroyImmediate(anchorObject);
                Object.DestroyImmediate(shellObject);
                Object.DestroyImmediate(canvasObject);
            }
        }

        [TestCase(true, 0.52f)]
        [TestCase(false, 0.48f)]
        public void StageShell_PanelDockAnchorStaysCloseToPetCenter(bool clusterOnRight, float expectedX)
        {
            MethodInfo method = typeof(PetStageShellController).GetMethod(
                "ResolvePanelDockAnchor",
                BindingFlags.NonPublic | BindingFlags.Static);
            Assert.NotNull(method, "Expected PetStageShellController.ResolvePanelDockAnchor to expose the panel dock anchor calculation.");

            Vector2 anchor = (Vector2)method.Invoke(null, new object[] { new Vector2(0.5f, 0.5f), clusterOnRight });

            Assert.AreEqual(expectedX, anchor.x, 0.001f);
            Assert.AreEqual(0.52f, anchor.y, 0.001f);
        }

        [Test]
        public void StageShell_ApplyFontOverride_UpdatesButtonLabels()
        {
            MethodInfo method = typeof(PetStageShellController).GetMethod(
                "ApplyFontOverride",
                BindingFlags.Public | BindingFlags.Instance);
            Assert.NotNull(method, "Expected PetStageShellController.ApplyFontOverride to exist.");

            TMP_FontAsset fontAsset = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>("Assets/Fonts/ChineseFont.asset");
            Assert.NotNull(fontAsset, "Expected ChineseFont asset to exist for shell button readability.");

            GameObject canvasObject = new GameObject("Canvas", typeof(RectTransform), typeof(Canvas));
            GameObject shellObject = new GameObject("PetShell", typeof(RectTransform));
            GameObject anchorObject = new GameObject("Anchor");
            try
            {
                Canvas canvas = canvasObject.GetComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;

                PetStageShellController shell = shellObject.AddComponent<PetStageShellController>();
                shell.Bind(null, canvas, anchorObject.transform, null);
                method.Invoke(shell, new object[] { fontAsset });

                FieldInfo panelButtonField = typeof(PetStageShellController).GetField(
                    "panelToggleButton",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                Assert.NotNull(panelButtonField);

                Button panelButton = panelButtonField.GetValue(shell) as Button;
                Assert.NotNull(panelButton);

                TextMeshProUGUI label = panelButton.GetComponentInChildren<TextMeshProUGUI>();
                Assert.NotNull(label);
                Assert.AreSame(fontAsset, label.font);
            }
            finally
            {
                Object.DestroyImmediate(anchorObject);
                Object.DestroyImmediate(shellObject);
                Object.DestroyImmediate(canvasObject);
            }
        }

        [Test]
        public void ResolveClusterSide_KeepsCurrentSideUntilViewportCrossesHysteresis()
        {
            MethodInfo method = typeof(PetStageShellController).GetMethod(
                "ResolveClusterSide",
                BindingFlags.NonPublic | BindingFlags.Static);
            Assert.NotNull(method, "Expected PetStageShellController.ResolveClusterSide to exist.");

            bool stillRight = (bool)method.Invoke(null, new object[] { true, 0.52f });
            bool switchLeft = (bool)method.Invoke(null, new object[] { true, 0.58f });
            bool stillLeft = (bool)method.Invoke(null, new object[] { false, 0.48f });
            bool switchRight = (bool)method.Invoke(null, new object[] { false, 0.42f });

            Assert.True(stillRight, "Expected shell buttons to stay on the current side near the center line.");
            Assert.False(switchLeft, "Expected shell buttons to flip only after clearly crossing away from the center.");
            Assert.False(stillLeft, "Expected shell buttons to stay on the left while still near the center.");
            Assert.True(switchRight, "Expected shell buttons to return to the right only after clearly crossing back.");
        }

        [Test]
        public void ShouldPropagateDockAnchor_IgnoresTinyViewportJitter()
        {
            MethodInfo method = typeof(PetStageShellController).GetMethod(
                "ShouldPropagateDockAnchor",
                BindingFlags.NonPublic | BindingFlags.Static);
            Assert.NotNull(method, "Expected PetStageShellController.ShouldPropagateDockAnchor to exist.");

            bool tinyMovement = (bool)method.Invoke(
                null,
                new object[]
                {
                    new Vector2(0.50f, 0.50f),
                    new Vector2(0.501f, 0.501f),
                    new Vector2(1280f, 720f),
                });
            bool largeMovement = (bool)method.Invoke(
                null,
                new object[]
                {
                    new Vector2(0.50f, 0.50f),
                    new Vector2(0.515f, 0.50f),
                    new Vector2(1280f, 720f),
                });

            Assert.False(tinyMovement, "Expected sub-pixel and tiny idle drift to not re-dock the side panel every frame.");
            Assert.True(largeMovement, "Expected real movement to still move the side panel with the pet.");
        }

        [Test]
        public void ShouldPropagateDockAnchor_IgnoresMinorVerticalBobbing()
        {
            MethodInfo method = typeof(PetStageShellController).GetMethod(
                "ShouldPropagateDockAnchor",
                BindingFlags.NonPublic | BindingFlags.Static);
            Assert.NotNull(method, "Expected PetStageShellController.ShouldPropagateDockAnchor to exist.");

            bool verticalBobbing = (bool)method.Invoke(
                null,
                new object[]
                {
                    new Vector2(0.50f, 0.50f),
                    new Vector2(0.50f, 0.517f),
                    new Vector2(1280f, 720f),
                });

            Assert.False(verticalBobbing, "Expected small idle up/down motion to not keep nudging the docked panel.");
        }

        private static int CountType(IReadOnlyList<SpeechCue> cues, SpeechCueType cueType)
        {
            int count = 0;
            for (int index = 0; index < cues.Count; index++)
            {
                if (cues[index].Type == cueType)
                {
                    count++;
                }
            }

            return count;
        }
    }
}
