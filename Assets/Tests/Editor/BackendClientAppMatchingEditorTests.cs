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
    }
}
