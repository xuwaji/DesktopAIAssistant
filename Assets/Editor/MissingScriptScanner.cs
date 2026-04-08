using System;
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DesktopAI.Editor
{
    public static class MissingScriptScanner
    {
        [MenuItem("Tools/Desktop AI/Diagnostics/Scan Missing Scripts")]
        public static void ScanMissingScripts()
        {
            var findings = new List<string>();
            var scannedScenePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            ScanOpenScenes(findings, scannedScenePaths);
            ScanSceneAssets(findings, scannedScenePaths);
            ScanPrefabs(findings);

            if (findings.Count == 0)
            {
                Debug.Log("[MissingScriptScanner] No missing scripts found in scene assets, open scenes, or prefabs under Assets.");
                EditorUtility.DisplayDialog("Missing Script Scanner", "No missing scripts found.", "OK");
                return;
            }

            var builder = new StringBuilder();
            builder.AppendLine($"[MissingScriptScanner] Found {findings.Count} missing script reference(s):");
            for (int index = 0; index < findings.Count; index++)
            {
                builder.AppendLine($"- {findings[index]}");
            }

            Debug.LogError(builder.ToString());
            EditorUtility.DisplayDialog("Missing Script Scanner", $"Found {findings.Count} missing script reference(s). Check Console for details.", "OK");
        }

        private static void ScanOpenScenes(List<string> findings, HashSet<string> scannedScenePaths)
        {
            for (int sceneIndex = 0; sceneIndex < SceneManager.sceneCount; sceneIndex++)
            {
                Scene scene = SceneManager.GetSceneAt(sceneIndex);
                if (!scene.IsValid() || !scene.isLoaded)
                {
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(scene.path))
                {
                    scannedScenePaths.Add(scene.path);
                }

                ScanScene(scene, $"Scene:{scene.path}", findings);
            }
        }

        private static void ScanSceneAssets(List<string> findings, HashSet<string> scannedScenePaths)
        {
            string[] sceneGuids = AssetDatabase.FindAssets("t:Scene", new[] { "Assets" });
            for (int index = 0; index < sceneGuids.Length; index++)
            {
                string scenePath = AssetDatabase.GUIDToAssetPath(sceneGuids[index]);
                if (string.IsNullOrWhiteSpace(scenePath) || scannedScenePaths.Contains(scenePath))
                {
                    continue;
                }

                Scene loadedScene = default(Scene);
                bool openedForScan = false;

                try
                {
                    loadedScene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);
                    openedForScan = loadedScene.IsValid() && loadedScene.isLoaded;
                    if (openedForScan)
                    {
                        ScanScene(loadedScene, $"SceneAsset:{scenePath}", findings);
                    }
                }
                finally
                {
                    if (openedForScan && loadedScene.IsValid() && loadedScene.isLoaded)
                    {
                        EditorSceneManager.CloseScene(loadedScene, true);
                    }
                }
            }
        }

        private static void ScanScene(Scene scene, string containerLabel, List<string> findings)
        {
            if (!scene.IsValid() || !scene.isLoaded)
            {
                return;
            }

            GameObject[] roots = scene.GetRootGameObjects();
            for (int rootIndex = 0; rootIndex < roots.Length; rootIndex++)
            {
                ScanGameObjectRecursive(roots[rootIndex], containerLabel, findings);
            }
        }

        private static void ScanPrefabs(List<string> findings)
        {
            string[] prefabGuids = AssetDatabase.FindAssets("t:Prefab", new[] { "Assets" });
            for (int index = 0; index < prefabGuids.Length; index++)
            {
                string prefabPath = AssetDatabase.GUIDToAssetPath(prefabGuids[index]);
                if (string.IsNullOrWhiteSpace(prefabPath))
                {
                    continue;
                }

                GameObject root = null;
                try
                {
                    root = PrefabUtility.LoadPrefabContents(prefabPath);
                    if (root != null)
                    {
                        ScanGameObjectRecursive(root, $"Prefab:{prefabPath}", findings);
                    }
                }
                finally
                {
                    if (root != null)
                    {
                        PrefabUtility.UnloadPrefabContents(root);
                    }
                }
            }
        }

        private static void ScanGameObjectRecursive(GameObject gameObject, string containerLabel, List<string> findings)
        {
            if (gameObject == null)
            {
                return;
            }

            int missingCount = GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(gameObject);
            if (missingCount > 0)
            {
                findings.Add($"{containerLabel} -> {GetHierarchyPath(gameObject.transform)} (missing={missingCount})");
            }

            Transform transform = gameObject.transform;
            for (int childIndex = 0; childIndex < transform.childCount; childIndex++)
            {
                ScanGameObjectRecursive(transform.GetChild(childIndex).gameObject, containerLabel, findings);
            }
        }

        private static string GetHierarchyPath(Transform transform)
        {
            if (transform == null)
            {
                return "<null>";
            }

            var segments = new Stack<string>();
            Transform current = transform;
            while (current != null)
            {
                segments.Push(current.name);
                current = current.parent;
            }

            return string.Join("/", segments.ToArray());
        }
    }
}
