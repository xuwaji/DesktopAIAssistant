#if UNITY_EDITOR
using System;
using System.Globalization;
using System.IO;
using System.Xml;
using NUnit.Framework.Interfaces;
using UnityEditor;
using UnityEditor.TestTools.TestRunner.Api;
using UnityEngine;

namespace DesktopAI.Editor
{
    [InitializeOnLoad]
    public static class DesktopAiBatchTestRunner
    {
        private const string FilterArgument = "-desktopAiBatchTestFilter";
        private const string ResultsArgument = "-desktopAiBatchTestResults";
        private const string TimeoutArgument = "-desktopAiBatchTestTimeoutSeconds";
        private const int DefaultTimeoutSeconds = 240;

        private static readonly DateTime StartTime = DateTime.UtcNow;
        private static BatchCallbacks activeCallbacks;
        private static bool scheduled;
        private static bool runStarted;
        private static bool runCompleted;

        static DesktopAiBatchTestRunner()
        {
            if (HasArgument(FilterArgument) || HasArgument(ResultsArgument))
            {
                Schedule();
            }
        }

        public static void RunFromCommandLine()
        {
            Schedule();
        }

        private static void Schedule()
        {
            if (scheduled)
            {
                return;
            }

            scheduled = true;
            EditorApplication.update += RunWhenReady;
        }

        private static void RunWhenReady()
        {
            if (runStarted)
            {
                return;
            }

            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                ExitIfTimedOut("Timed out waiting for Unity compilation/import to finish.");
                return;
            }

            runStarted = true;
            EditorApplication.update -= RunWhenReady;

            string[] args = Environment.GetCommandLineArgs();
            string testFilter = GetArgumentValue(args, FilterArgument);
            string resultsPath = GetArgumentValue(args, ResultsArgument);
            if (string.IsNullOrWhiteSpace(resultsPath))
            {
                resultsPath = Path.GetFullPath("batch-test-results.xml");
            }

            Debug.Log($"[DesktopAI BatchTestRunner] Running EditMode test filter: {testFilter}");
            Debug.Log($"[DesktopAI BatchTestRunner] Results path: {resultsPath}");

            try
            {
                TestRunnerApi testRunnerApi = ScriptableObject.CreateInstance<TestRunnerApi>();
                activeCallbacks = new BatchCallbacks(resultsPath);
                testRunnerApi.RegisterCallbacks(activeCallbacks);

                Filter filter = new Filter
                {
                    testMode = TestMode.EditMode,
                };

                if (!string.IsNullOrWhiteSpace(testFilter))
                {
                    filter.testNames = new[] { testFilter };
                }

                ExecutionSettings settings = new ExecutionSettings(filter);

                testRunnerApi.Execute(settings);
                EditorApplication.update += ExitIfRunTimedOut;
            }
            catch (Exception exception)
            {
                WriteFailureFile(resultsPath, exception);
                Debug.LogException(exception);
                EditorApplication.Exit(1);
            }
        }

        private static void ExitIfTimedOut(string message)
        {
            string[] args = Environment.GetCommandLineArgs();
            int timeoutSeconds = ParseTimeoutSeconds(GetArgumentValue(args, TimeoutArgument));
            if ((DateTime.UtcNow - StartTime).TotalSeconds < timeoutSeconds)
            {
                return;
            }

            EditorApplication.update -= RunWhenReady;
            string resultsPath = GetArgumentValue(args, ResultsArgument);
            if (!string.IsNullOrWhiteSpace(resultsPath))
            {
                WriteFailureFile(resultsPath, new TimeoutException(message));
            }

            Debug.LogError($"[DesktopAI BatchTestRunner] {message}");
            EditorApplication.Exit(1);
        }

        private static void ExitIfRunTimedOut()
        {
            if (runCompleted)
            {
                EditorApplication.update -= ExitIfRunTimedOut;
                return;
            }

            string[] args = Environment.GetCommandLineArgs();
            int timeoutSeconds = ParseTimeoutSeconds(GetArgumentValue(args, TimeoutArgument));
            if ((DateTime.UtcNow - StartTime).TotalSeconds < timeoutSeconds)
            {
                return;
            }

            EditorApplication.update -= ExitIfRunTimedOut;
            string resultsPath = GetArgumentValue(args, ResultsArgument);
            if (!string.IsNullOrWhiteSpace(resultsPath))
            {
                WriteFailureFile(resultsPath, new TimeoutException("Timed out waiting for Unity tests to finish."));
            }

            Debug.LogError("[DesktopAI BatchTestRunner] Timed out waiting for Unity tests to finish.");
            EditorApplication.Exit(1);
        }

        private static int ParseTimeoutSeconds(string rawValue)
        {
            return int.TryParse(rawValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) && value > 0
                ? value
                : DefaultTimeoutSeconds;
        }

        private static bool HasArgument(string argument)
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int index = 0; index < args.Length; index++)
            {
                if (string.Equals(args[index], argument, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static string GetArgumentValue(string[] args, string argument)
        {
            for (int index = 0; index < args.Length - 1; index++)
            {
                if (string.Equals(args[index], argument, StringComparison.OrdinalIgnoreCase))
                {
                    return args[index + 1];
                }
            }

            return string.Empty;
        }

        private static void WriteFailureFile(string resultsPath, Exception exception)
        {
            EnsureDirectoryExists(resultsPath);
            File.WriteAllText(
                resultsPath,
                "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
                "<test-run total=\"1\" passed=\"0\" failed=\"1\" inconclusive=\"0\" skipped=\"0\" result=\"Failed\">\n" +
                "  <test-case fullname=\"DesktopAI.Editor.BatchTestRunner\" result=\"Failed\">\n" +
                $"    <failure><message>{SecurityElementEscape(exception.Message)}</message></failure>\n" +
                "  </test-case>\n" +
                "</test-run>\n");
        }

        private static string SecurityElementEscape(string value)
        {
            return System.Security.SecurityElement.Escape(value) ?? string.Empty;
        }

        private static void WriteResultsToFile(ITestResultAdaptor result, string filePath)
        {
            EnsureDirectoryExists(filePath);
            XmlWriterSettings settings = new XmlWriterSettings
            {
                Indent = true,
                NewLineOnAttributes = false,
            };

            using (XmlWriter xmlWriter = XmlWriter.Create(filePath, settings))
            {
                TNode testRunNode = new TNode("test-run");
                int total = result.PassCount + result.FailCount + result.SkipCount + result.InconclusiveCount;
                testRunNode.AddAttribute("id", "desktop-ai-batch");
                testRunNode.AddAttribute("testcasecount", total.ToString(CultureInfo.InvariantCulture));
                testRunNode.AddAttribute("result", result.ResultState);
                testRunNode.AddAttribute("total", total.ToString(CultureInfo.InvariantCulture));
                testRunNode.AddAttribute("passed", result.PassCount.ToString(CultureInfo.InvariantCulture));
                testRunNode.AddAttribute("failed", result.FailCount.ToString(CultureInfo.InvariantCulture));
                testRunNode.AddAttribute("inconclusive", result.InconclusiveCount.ToString(CultureInfo.InvariantCulture));
                testRunNode.AddAttribute("skipped", result.SkipCount.ToString(CultureInfo.InvariantCulture));
                testRunNode.AddAttribute("asserts", result.AssertCount.ToString(CultureInfo.InvariantCulture));
                testRunNode.AddAttribute("start-time", result.StartTime.ToString("u", CultureInfo.InvariantCulture));
                testRunNode.AddAttribute("end-time", result.EndTime.ToString("u", CultureInfo.InvariantCulture));
                testRunNode.AddAttribute("duration", result.Duration.ToString(CultureInfo.InvariantCulture));
                testRunNode.ChildNodes.Add(result.ToXml());
                testRunNode.WriteTo(xmlWriter);
            }
        }

        private static void EnsureDirectoryExists(string filePath)
        {
            string directoryPath = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrWhiteSpace(directoryPath))
            {
                Directory.CreateDirectory(directoryPath);
            }
        }

        private sealed class BatchCallbacks : ICallbacks
        {
            private readonly string resultsPath;

            public BatchCallbacks(string resultsPath)
            {
                this.resultsPath = resultsPath;
            }

            public void RunStarted(ITestAdaptor testsToRun)
            {
                Debug.Log($"[DesktopAI BatchTestRunner] Run started: {testsToRun.FullName}");
            }

            public void RunFinished(ITestResultAdaptor result)
            {
                runCompleted = true;
                EditorApplication.update -= ExitIfRunTimedOut;
                WriteResultsToFile(result, resultsPath);
                int total = result.PassCount + result.FailCount + result.SkipCount + result.InconclusiveCount;
                int exitCode = result.FailCount == 0 && total > 0 ? 0 : 1;
                Debug.Log(
                    $"[DesktopAI BatchTestRunner] Run finished. total={total} passed={result.PassCount} failed={result.FailCount}");
                EditorApplication.Exit(exitCode);
            }

            public void TestStarted(ITestAdaptor test)
            {
                Debug.Log($"[DesktopAI BatchTestRunner] Test started: {test.FullName}");
            }

            public void TestFinished(ITestResultAdaptor result)
            {
                if (result.TestStatus == UnityEditor.TestTools.TestRunner.Api.TestStatus.Failed)
                {
                    Debug.LogError($"[DesktopAI BatchTestRunner] Failed {result.FullName}: {result.Message}");
                }
            }
        }
    }
}
#endif
