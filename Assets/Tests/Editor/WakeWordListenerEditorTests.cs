using System.Reflection;
using DesktopAI;
using NUnit.Framework;

namespace DesktopAI.Tests.Editor
{
    public sealed class WakeWordListenerEditorTests
    {
        private static MethodInfo GetRequiredMethod(string name)
        {
            MethodInfo method = typeof(WakeWordListener).GetMethod(
                name,
                BindingFlags.NonPublic | BindingFlags.Static);

            Assert.NotNull(method, $"Expected WakeWordListener.{name} to exist.");
            return method;
        }

        private static MethodInfo GetRequiredMainSceneControllerMethod(string name)
        {
            MethodInfo method = typeof(MainSceneController).GetMethod(
                name,
                BindingFlags.NonPublic | BindingFlags.Static);

            Assert.NotNull(method, $"Expected MainSceneController.{name} to exist.");
            return method;
        }

        [Test]
        public void MonitoringPriority_PrefersPhysicalArrayMic_OverEarbudsAndVirtualDevices()
        {
            MethodInfo method = GetRequiredMethod("GetMonitoringDevicePriorityScore");

            int arrayScore = (int)method.Invoke(null, new object[] { "麦克风阵列 (Realtek(R) Audio)" });
            int earbudsScore = (int)method.Invoke(null, new object[] { "耳机 (EarPods)" });
            int virtualScore = (int)method.Invoke(null, new object[] { "麦克风阵列 (网易虚拟音频设备)" });

            Assert.Greater(arrayScore, earbudsScore);
            Assert.Greater(earbudsScore, virtualScore);
        }

        [Test]
        public void OutputRecovery_FallbackStops_WhenNoMicrophonesRemainEnumerated()
        {
            MethodInfo method = GetRequiredMethod("CanTryAdditionalMonitoringDevicesAfterOutputRecovery");

            Assert.False((bool)method.Invoke(null, new object[] { true, 0 }));
            Assert.True((bool)method.Invoke(null, new object[] { true, 2 }));
            Assert.False((bool)method.Invoke(null, new object[] { false, 2 }));
        }

        [Test]
        public void TypedTurns_SuspendWakeWordListeningDuringPlayback()
        {
            MethodInfo method = GetRequiredMainSceneControllerMethod("ShouldSuspendWakeWordListeningForInputSource");

            Assert.True((bool)method.Invoke(null, new object[] { "typed" }));
            Assert.True((bool)method.Invoke(null, new object[] { "Typed" }));
            Assert.False((bool)method.Invoke(null, new object[] { "voice" }));
            Assert.False((bool)method.Invoke(null, new object[] { null }));
        }
    }
}
