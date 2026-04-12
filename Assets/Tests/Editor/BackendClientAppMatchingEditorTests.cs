using System.Reflection;
using DesktopAI;
using NUnit.Framework;

namespace DesktopAI.Tests.Editor
{
    public sealed class BackendClientAppMatchingEditorTests
    {
        private static bool InvokeIsApplicationCandidateCompatible(
            string requestedAppName,
            string compactFileName,
            string compactFullPath)
        {
            MethodInfo method = typeof(BackendClient).GetMethod(
                "IsApplicationCandidateCompatible",
                BindingFlags.NonPublic | BindingFlags.Static);

            Assert.NotNull(method, "Expected BackendClient.IsApplicationCandidateCompatible to exist.");
            object result = method.Invoke(null, new object[] { requestedAppName, compactFileName, compactFullPath });
            Assert.IsInstanceOf<bool>(result);
            return (bool)result;
        }

        private static bool InvokeAreEquivalentApplicationCandidates(string firstPath, string secondPath)
        {
            MethodInfo method = typeof(BackendClient).GetMethod(
                "AreEquivalentApplicationCandidates",
                BindingFlags.NonPublic | BindingFlags.Static);

            Assert.NotNull(method, "Expected BackendClient.AreEquivalentApplicationCandidates to exist.");
            object result = method.Invoke(null, new object[] { firstPath, secondPath });
            Assert.IsInstanceOf<bool>(result);
            return (bool)result;
        }

        private static bool InvokeLooksLikeCodeEditorCandidate(string filePath)
        {
            MethodInfo method = typeof(BackendClient).GetMethod(
                "LooksLikeCodeEditorCandidate",
                BindingFlags.NonPublic | BindingFlags.Static);

            Assert.NotNull(method, "Expected BackendClient.LooksLikeCodeEditorCandidate to exist.");
            object result = method.Invoke(null, new object[] { filePath });
            Assert.IsInstanceOf<bool>(result);
            return (bool)result;
        }

        private static string InvokeResolveDetectedCodeEditorDisplayName(string filePath)
        {
            MethodInfo method = typeof(BackendClient).GetMethod(
                "ResolveDetectedCodeEditorDisplayName",
                BindingFlags.NonPublic | BindingFlags.Static);

            Assert.NotNull(method, "Expected BackendClient.ResolveDetectedCodeEditorDisplayName to exist.");
            object result = method.Invoke(null, new object[] { filePath });
            Assert.IsInstanceOf<string>(result);
            return (string)result;
        }

        [Test]
        public void AppCompatibility_AllowsQqMusicChineseShortcutForEnglishRequest()
        {
            bool allowed = InvokeIsApplicationCandidateCompatible(
                "QQ Music",
                "qq音乐",
                "programs/腾讯软件/qq音乐/qq音乐.lnk");

            Assert.IsTrue(allowed);
        }

        [Test]
        public void AppCompatibility_KeepsQqSeparatedFromQqMusic()
        {
            bool allowed = InvokeIsApplicationCandidateCompatible(
                "QQ",
                "qqmusic",
                "programs/腾讯软件/qq音乐/qqmusic.exe");

            Assert.IsFalse(allowed);
        }

        [Test]
        public void AppCompatibility_AllowsCloudMusicChineseShortcut()
        {
            bool allowed = InvokeIsApplicationCandidateCompatible(
                "网易云音乐",
                "网易云音乐",
                "programs/网易云音乐/网易云音乐.lnk");

            Assert.IsTrue(allowed);
        }

        [Test]
        public void AppCompatibility_AllowsWeChatChineseShortcutForEnglishRequest()
        {
            bool allowed = InvokeIsApplicationCandidateCompatible(
                "WeChat",
                "微信",
                "programs/微信/微信.lnk");

            Assert.IsTrue(allowed);
        }

        [Test]
        public void NormalizeApplicationNameForLocalLaunch_MapsGoogleAliasesToChrome()
        {
            Assert.AreEqual("Chrome", BackendClient.NormalizeApplicationNameForLocalLaunch("Google"));
            Assert.AreEqual("Chrome", BackendClient.NormalizeApplicationNameForLocalLaunch("Google 的浏览器"));
            Assert.AreEqual("Chrome", BackendClient.NormalizeApplicationNameForLocalLaunch("谷歌浏览器"));
        }

        [Test]
        public void AppCompatibility_RequiresChromeLikeCandidateForGoogleAlias()
        {
            bool allowed = InvokeIsApplicationCandidateCompatible(
                "Google",
                "googledrive",
                "programs/google/google drive.lnk");

            Assert.IsFalse(allowed);
        }

        [Test]
        public void EquivalentCandidates_TreatDuplicateChromeShortcutsAsSameApp()
        {
            bool equivalent = InvokeAreEquivalentApplicationCandidates(
                @"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\Google Chrome.lnk",
                @"C:\Users\Public\Desktop\Chrome.lnk");

            Assert.IsTrue(equivalent);
        }

        [Test]
        public void DetectedCodeEditor_RecognizesVsCodeMainExecutable()
        {
            const string filePath = @"C:\Users\asus\AppData\Local\Programs\Microsoft VS Code\Code.exe";

            Assert.IsTrue(InvokeLooksLikeCodeEditorCandidate(filePath));
            Assert.AreEqual("VS Code", InvokeResolveDetectedCodeEditorDisplayName(filePath));
        }

        [Test]
        public void DetectedCodeEditor_RecognizesTraeMainExecutableOnly()
        {
            const string filePath = @"C:\Users\asus\AppData\Local\Programs\Trae CN\Trae.exe";

            Assert.IsTrue(InvokeLooksLikeCodeEditorCandidate(filePath));
            Assert.AreEqual("Trae CN", InvokeResolveDetectedCodeEditorDisplayName(filePath));
        }

        [Test]
        public void DetectedCodeEditor_RecognizesCursorAndNotepadPlusPlusExecutables()
        {
            const string cursorPath = @"D:\cursor\Cursor.exe";
            const string notepadPlusPlusPath = @"C:\Program Files\Notepad++\notepad++.exe";

            Assert.IsTrue(InvokeLooksLikeCodeEditorCandidate(cursorPath));
            Assert.AreEqual("Cursor", InvokeResolveDetectedCodeEditorDisplayName(cursorPath));

            Assert.IsTrue(InvokeLooksLikeCodeEditorCandidate(notepadPlusPlusPath));
            Assert.AreEqual("Notepad++", InvokeResolveDetectedCodeEditorDisplayName(notepadPlusPlusPath));
        }

        [Test]
        public void DetectedCodeEditor_RejectsBundledBrowserHelpersInsideEditorFolders()
        {
            const string edgePath = @"C:\Users\asus\AppData\Local\Programs\Trae CN\msedge.exe";
            const string helperPath = @"C:\Users\asus\AppData\Local\Programs\PyCharm\cookie_exporter.exe";
            const string toolchainPath = @"C:\mingw64\bin\gcc.exe";
            const string pythonPath = @"C:\Python311\python.exe";
            const string updaterPath = @"D:\cursor\Update.exe";

            Assert.IsFalse(InvokeLooksLikeCodeEditorCandidate(edgePath));
            Assert.IsFalse(InvokeLooksLikeCodeEditorCandidate(helperPath));
            Assert.IsFalse(InvokeLooksLikeCodeEditorCandidate(toolchainPath));
            Assert.IsFalse(InvokeLooksLikeCodeEditorCandidate(pythonPath));
            Assert.IsFalse(InvokeLooksLikeCodeEditorCandidate(updaterPath));
            Assert.AreEqual(string.Empty, InvokeResolveDetectedCodeEditorDisplayName(edgePath));
            Assert.AreEqual(string.Empty, InvokeResolveDetectedCodeEditorDisplayName(helperPath));
            Assert.AreEqual(string.Empty, InvokeResolveDetectedCodeEditorDisplayName(toolchainPath));
            Assert.AreEqual(string.Empty, InvokeResolveDetectedCodeEditorDisplayName(pythonPath));
            Assert.AreEqual(string.Empty, InvokeResolveDetectedCodeEditorDisplayName(updaterPath));
        }
    }
}
