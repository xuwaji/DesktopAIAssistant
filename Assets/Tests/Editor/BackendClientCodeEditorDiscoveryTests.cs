using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DesktopAI;
using NUnit.Framework;

namespace DesktopAI.Tests.Editor
{
    public sealed class BackendClientCodeEditorDiscoveryTests
    {
        private static MethodInfo GetRequiredMethod(string name)
        {
            MethodInfo method = typeof(BackendClient).GetMethod(
                name,
                BindingFlags.NonPublic | BindingFlags.Static);

            Assert.NotNull(method, $"Expected BackendClient.{name} to exist.");
            return method;
        }

        [Test]
        public void RegistryCandidate_UsesDisplayIconExecutable_WhenDisplayNameLooksLikeEditor()
        {
            MethodInfo method = GetRequiredMethod("TryCreateCodeEditorOptionFromRegistryCandidate");

            var registryValues = new Dictionary<string, string>
            {
                ["DisplayName"] = "Cursor",
                ["DisplayIcon"] = @"D:\cursor\Cursor.exe,0",
                ["InstallLocation"] = @"D:\cursor",
            };

            object[] args = { registryValues, null };
            object result = method.Invoke(null, args);

            Assert.IsInstanceOf<bool>(result);
            Assert.IsTrue((bool)result);
            Assert.IsInstanceOf<CodeEditorOptionData>(args[1]);
            Assert.AreEqual("Cursor", ((CodeEditorOptionData)args[1]).display_name);
            Assert.AreEqual(@"D:\cursor\Cursor.exe", ((CodeEditorOptionData)args[1]).target_path);
        }

        [Test]
        public void RegistryCandidate_UsesInstallLocation_WhenDisplayIconIsMissing()
        {
            MethodInfo method = GetRequiredMethod("TryCreateCodeEditorOptionFromRegistryCandidate");

            var registryValues = new Dictionary<string, string>
            {
                ["DisplayName"] = "IntelliJ IDEA 2025.3.3",
                ["InstallLocation"] = @"D:\IntelliJ IDEA 2025.3.3\bin",
            };

            object[] args = { registryValues, null };
            object result = method.Invoke(null, args);

            Assert.IsInstanceOf<bool>(result);
            Assert.IsTrue((bool)result);
            Assert.IsInstanceOf<CodeEditorOptionData>(args[1]);
            Assert.AreEqual("IntelliJ IDEA", ((CodeEditorOptionData)args[1]).display_name);
            StringAssert.EndsWith(@"idea64.exe", ((CodeEditorOptionData)args[1]).target_path);
        }

        [Test]
        public void ShortcutCandidate_ParsesResolvedEditorTarget()
        {
            MethodInfo method = GetRequiredMethod("TryCreateCodeEditorOptionFromShortcutTarget");

            object[] args =
            {
                @"C:\Users\asus\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Visual Studio Code\Visual Studio Code.lnk",
                @"D:\vscode\Microsoft VS Code\Code.exe",
                null,
            };

            object result = method.Invoke(null, args);

            Assert.IsInstanceOf<bool>(result);
            Assert.IsTrue((bool)result);
            Assert.IsInstanceOf<CodeEditorOptionData>(args[2]);
            Assert.AreEqual("VS Code", ((CodeEditorOptionData)args[2]).display_name);
            Assert.AreEqual(@"D:\vscode\Microsoft VS Code\Code.exe", ((CodeEditorOptionData)args[2]).target_path);
        }

        [Test]
        public void MergeCandidates_PrefersDirectExecutable_OverShortcutCandidate()
        {
            MethodInfo method = GetRequiredMethod("MergeDetectedCodeEditorOptions");

            var direct = new CodeEditorOptionData
            {
                id = "cursor",
                display_name = "Cursor",
                target_path = @"D:\cursor\Cursor.exe",
            };

            var shortcut = new CodeEditorOptionData
            {
                id = "cursor",
                display_name = "Cursor",
                target_path = @"C:\Users\asus\Desktop\Cursor.lnk",
            };

            object result = method.Invoke(null, new object[]
            {
                new[] { shortcut },
                new[] { direct },
                new CodeEditorOptionData[0],
            });

            Assert.IsInstanceOf<CodeEditorOptionData[]>(result);
            CodeEditorOptionData[] merged = (CodeEditorOptionData[])result;
            Assert.AreEqual(1, merged.Length);
            Assert.AreEqual(direct.target_path, merged[0].target_path);
        }

        [Test]
        public void MergeCandidates_OnlyKeepsSupportedEditors()
        {
            MethodInfo method = GetRequiredMethod("MergeDetectedCodeEditorOptions");

            object result = method.Invoke(null, new object[]
            {
                new[]
                {
                    new CodeEditorOptionData
                    {
                        id = "cursor",
                        display_name = "Cursor",
                        target_path = @"D:\cursor\Cursor.exe",
                    },
                    new CodeEditorOptionData
                    {
                        id = "python",
                        display_name = "Python",
                        target_path = @"C:\Python311\python.exe",
                    },
                },
                Array.Empty<CodeEditorOptionData>(),
                new[]
                {
                    new CodeEditorOptionData
                    {
                        id = "vscode",
                        display_name = "VS Code",
                        target_path = @"D:\vscode\Microsoft VS Code\Code.exe",
                    },
                },
            });

            Assert.IsInstanceOf<CodeEditorOptionData[]>(result);
            CodeEditorOptionData[] merged = (CodeEditorOptionData[])result;
            CollectionAssert.AreEquivalent(new[] { "Cursor", "VS Code" }, merged.Select(item => item.display_name));
        }

        [Test]
        public void DetectedCodeEditorCache_RecentlyRefreshedSnapshotIsReusable()
        {
            MethodInfo method = GetRequiredMethod("ShouldReuseDetectedCodeEditorsSnapshot");

            object result = method.Invoke(null, new object[]
            {
                false,
                DateTime.UtcNow.AddSeconds(-10),
            });

            Assert.IsInstanceOf<bool>(result);
            Assert.IsTrue((bool)result);
        }

        [Test]
        public void DetectedCodeEditorCache_ExpiredSnapshotMustRefresh()
        {
            MethodInfo method = GetRequiredMethod("ShouldReuseDetectedCodeEditorsSnapshot");

            object result = method.Invoke(null, new object[]
            {
                false,
                DateTime.UtcNow.AddMinutes(-5),
            });

            Assert.IsInstanceOf<bool>(result);
            Assert.IsFalse((bool)result);
        }

        [Test]
        public void PreferredSelection_KeepsNormalizedChoice_WhenNoSnapshotAvailable()
        {
            MethodInfo method = GetRequiredMethod("ResolvePreferredCodeEditorSelectionFromSnapshot");

            object result = method.Invoke(null, new object[]
            {
                "VS Code",
                Array.Empty<CodeEditorOptionData>(),
            });

            Assert.IsInstanceOf<string>(result);
            Assert.AreEqual(PreferredCodeEditors.VSCode, (string)result);
        }

        [Test]
        public void PreferredSelection_UsesDetectedTargetPath_WhenSnapshotMatchesSelection()
        {
            MethodInfo method = GetRequiredMethod("ResolvePreferredCodeEditorSelectionFromSnapshot");

            object result = method.Invoke(null, new object[]
            {
                "VS Code",
                new[]
                {
                    new CodeEditorOptionData
                    {
                        id = "vscode",
                        display_name = "VS Code",
                        target_path = @"D:\Apps\Microsoft VS Code\Code.exe",
                    },
                },
            });

            Assert.IsInstanceOf<string>(result);
            Assert.AreEqual(@"D:\Apps\Microsoft VS Code\Code.exe", (string)result);
        }

        [Test]
        public void RecordingPriority_PrefersPhysicalArrayMic_OverEarbudsAndVirtualDevices()
        {
            MethodInfo method = GetRequiredMethod("GetMicrophonePriorityScore");

            int arrayScore = (int)method.Invoke(null, new object[] { "麦克风阵列 (Realtek(R) Audio)" });
            int earbudsScore = (int)method.Invoke(null, new object[] { "耳机 (EarPods)" });
            int virtualScore = (int)method.Invoke(null, new object[] { "麦克风阵列 (网易虚拟音频设备)" });

            Assert.Greater(arrayScore, earbudsScore);
            Assert.Greater(earbudsScore, virtualScore);
        }

        [Test]
        public void FileFallback_ExtractsRequestedPath_FromBacktickedPrompt()
        {
            MethodInfo method = GetRequiredMethod("TryExtractRequestedFilePath");
            object[] args =
            {
                "请创建 `scripts/main.py` 并保存",
                null,
            };

            object result = method.Invoke(null, args);

            Assert.IsInstanceOf<bool>(result);
            Assert.IsTrue((bool)result);
            Assert.AreEqual("scripts/main.py", (string)args[1]);
        }

        [Test]
        public void FileFallback_DefaultPath_UsesLanguageHint_WhenPromptHasNoFilename()
        {
            MethodInfo method = GetRequiredMethod("ResolveRequestedOrDefaultFilePath");

            object result = method.Invoke(null, new object[]
            {
                "帮我写一个 Python 示例程序",
                "python",
            });

            Assert.IsInstanceOf<string>(result);
            Assert.AreEqual("main.py", (string)result);
        }

        [Test]
        public void FileFallback_ParsesFirstFencedCodeBlock()
        {
            MethodInfo method = GetRequiredMethod("TryExtractFirstFencedCodeBlockParts");
            object[] args =
            {
                "下面是代码：\n```python\nprint('hello')\n```\n还有说明",
                null,
                null,
            };

            object result = method.Invoke(null, args);

            Assert.IsInstanceOf<bool>(result);
            Assert.IsTrue((bool)result);
            Assert.AreEqual("python", (string)args[2]);
            StringAssert.Contains("print('hello')", (string)args[1]);
        }
    }
}
