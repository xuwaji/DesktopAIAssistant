#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;

namespace DesktopAI.Editor
{
    [InitializeOnLoad]
    public static class DesktopAiSceneSanitizer
    {
        private const string LegacyScenePath = "Assets/爱丽.unity";
        private const string BackupSceneMarker = "Temp/__Backupscenes/";
        private static readonly string[] StaleBackupMarkers =
        {
            "ConversationShellPanel/InputFieldFocusProxy",
            "ConversationShellPanel/ModeMarker",
        };

        private static bool legacySceneAssetSanitizedThisSession;
        private static bool repairQueued;

        static DesktopAiSceneSanitizer()
        {
            if (ShouldSkipSceneRepairWork())
            {
                return;
            }

            QueueRepair();
            EditorSceneManager.sceneOpened += (_, __) => QueueRepair();
        }

        [MenuItem("Tools/Desktop AI/Diagnostics/Repair Legacy Scenes")]
        public static void ForceRepairLegacyScenes()
        {
            legacySceneAssetSanitizedThisSession = false;
            QueueRepair();
        }

        [MenuItem("Tools/Desktop AI/Open Main Scene")]
        public static void OpenMainScene()
        {
            OpenCanonicalScene("manual menu command");
        }

        private static void QueueRepair()
        {
            if (ShouldSkipSceneRepairWork())
            {
                return;
            }

            if (repairQueued)
            {
                return;
            }

            repairQueued = true;
            EditorApplication.delayCall += RunQueuedRepair;
        }

        private static void RunQueuedRepair()
        {
            repairQueued = false;
            if (ShouldSkipSceneRepairWork() ||
                EditorApplication.isCompiling ||
                EditorApplication.isPlayingOrWillChangePlaymode)
            {
                return;
            }

            PruneStaleBackupScenes();
            EnsureLegacySceneAssetSanitized();
            RestoreCanonicalSceneIfBackupLoaded();
            EnsureCanonicalSceneOpenForEmptyEditorScene();
            TrySanitizeActiveScene();
        }

        private static bool ShouldSkipSceneRepairWork()
        {
            return Application.isBatchMode;
        }

        private static void TrySanitizeActiveScene()
        {
            Scene activeScene = SceneManager.GetActiveScene();
            if (!ShouldSanitizeScene(activeScene))
            {
                return;
            }

            SanitizeScene(activeScene);
        }

        private static void EnsureLegacySceneAssetSanitized()
        {
            if (legacySceneAssetSanitizedThisSession)
            {
                return;
            }

            SceneAsset sceneAsset = AssetDatabase.LoadAssetAtPath<SceneAsset>(LegacyScenePath);
            if (sceneAsset == null)
            {
                legacySceneAssetSanitizedThisSession = true;
                return;
            }

            Scene previousActiveScene = SceneManager.GetActiveScene();
            Scene legacyScene = FindLoadedScene(LegacyScenePath);
            bool openedForRepair = false;

            try
            {
                if (!legacyScene.IsValid() || !legacyScene.isLoaded)
                {
                    legacyScene = EditorSceneManager.OpenScene(LegacyScenePath, OpenSceneMode.Additive);
                    openedForRepair = legacyScene.IsValid() && legacyScene.isLoaded;
                }

                if (ShouldSanitizeScene(legacyScene))
                {
                    SanitizeScene(legacyScene);
                }

                legacySceneAssetSanitizedThisSession = true;
            }
            catch (Exception exception)
            {
                legacySceneAssetSanitizedThisSession = false;
                Debug.LogWarning($"[DesktopAI] Failed to sanitize legacy scene asset '{LegacyScenePath}'. {exception.Message}");
            }
            finally
            {
                if (openedForRepair && legacyScene.IsValid() && legacyScene.isLoaded)
                {
                    EditorSceneManager.CloseScene(legacyScene, true);
                }

                if (previousActiveScene.IsValid() && previousActiveScene.isLoaded)
                {
                    SceneManager.SetActiveScene(previousActiveScene);
                }
            }
        }

        private static Scene FindLoadedScene(string scenePath)
        {
            for (int sceneIndex = 0; sceneIndex < SceneManager.sceneCount; sceneIndex++)
            {
                Scene scene = SceneManager.GetSceneAt(sceneIndex);
                if (!scene.IsValid() || !scene.isLoaded)
                {
                    continue;
                }

                if (string.Equals(scene.path, scenePath, StringComparison.OrdinalIgnoreCase))
                {
                    return scene;
                }
            }

            return default(Scene);
        }

        private static bool ShouldSanitizeScene(Scene scene)
        {
            if (!scene.IsValid() || !scene.isLoaded)
            {
                return false;
            }

            string scenePath = scene.path ?? string.Empty;
            return IsLegacyScenePath(scenePath) || IsBackupScenePath(scenePath);
        }

        private static void SanitizeScene(Scene scene)
        {
            if (!scene.IsValid() || !scene.isLoaded)
            {
                return;
            }

            bool dirty = false;

            MainSceneController[] mainControllers = GetSceneComponents<MainSceneController>(scene);
            MainSceneController mainController = mainControllers
                .OrderByDescending(GetMainControllerScore)
                .FirstOrDefault();

            foreach (MainSceneController candidate in mainControllers)
            {
                if (candidate == null || candidate == mainController)
                {
                    continue;
                }

                Undo.DestroyObjectImmediate(candidate);
                dirty = true;
            }

            BackendClient[] backendClients = GetSceneComponents<BackendClient>(scene);
            BackendClient backendClient = backendClients
                .OrderByDescending(GetBackendScore)
                .FirstOrDefault();

            foreach (BackendClient candidate in backendClients)
            {
                if (candidate == null || candidate == backendClient)
                {
                    continue;
                }

                Undo.DestroyObjectImmediate(candidate);
                dirty = true;
            }

            LipSync lipSync = GetSceneComponents<LipSync>(scene).FirstOrDefault();
            Animator animator = mainController != null && mainController.characterAnimator != null
                ? mainController.characterAnimator
                : (lipSync != null
                    ? lipSync.GetComponentInParent<Animator>()
                    : GetSceneComponents<Animator>(scene).FirstOrDefault());

            Transform modelRoot = animator != null
                ? animator.transform.root
                : (lipSync != null ? lipSync.transform.root : null);

            if (modelRoot != null)
            {
                dirty |= TryStabilizeLegacyModelInstance(modelRoot.gameObject);
                dirty |= EnsureComponent<LookAtTargetController>(modelRoot.gameObject) != null;
                dirty |= EnsureComponent<PetBehaviorController>(modelRoot.gameObject) != null;
                dirty |= EnsureComponent<PetInteractionController>(modelRoot.gameObject) != null;

                dirty |= RemoveLegacyComponents<CodeAnimController>(modelRoot.gameObject);
                dirty |= RemoveLegacyComponents<RealisticAnimController>(modelRoot.gameObject);
                dirty |= RemoveLegacyComponents<HumanoidAnimController>(modelRoot.gameObject);
                dirty |= RemoveLegacyComponents<SkirtAnimController>(modelRoot.gameObject);
                dirty |= RemoveLegacyComponents<ElysiaIdleAnim>(modelRoot.gameObject);
                dirty |= DisableMmdPhysics(modelRoot.gameObject);
            }

            Canvas sceneCanvas = mainController != null
                ? (mainController.GetComponent<Canvas>() ?? mainController.GetComponentInParent<Canvas>())
                : GetSceneComponents<Canvas>(scene).FirstOrDefault();

            dirty |= SanitizeCanvases(scene, sceneCanvas);
            dirty |= SanitizeEventSystems(scene);

            if (sceneCanvas != null)
            {
                dirty |= EnsureCanvasVisible(sceneCanvas);
                dirty |= EnsureComponent<SpeechBubbleController>(sceneCanvas.gameObject) != null;
                dirty |= EnsureComponent<TextSpeechPresenter>(sceneCanvas.gameObject) != null;
                dirty |= EnsureComponent<ConversationShellPanel>(sceneCanvas.gameObject) != null;
            }

            if (mainController != null)
            {
                if (mainController.backendClient != backendClient)
                {
                    mainController.backendClient = backendClient;
                    dirty = true;
                }

                if (mainController.characterAnimator != animator)
                {
                    mainController.characterAnimator = animator;
                    dirty = true;
                }

                if (mainController.lipSync != lipSync)
                {
                    mainController.lipSync = lipSync;
                    dirty = true;
                }

                if (mainController.idleAnim != null)
                {
                    mainController.idleAnim = null;
                    dirty = true;
                }

                dirty |= SetMemberValue(mainController, "showConversationShell", true);
                dirty |= HideLegacyUi(sceneCanvas);
                EditorUtility.SetDirty(mainController);
            }

            dirty |= RemoveMissingScripts(scene);

            if (!dirty)
            {
                return;
            }

            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            Debug.Log($"[DesktopAI] Sanitized scene '{scene.path}'.");
        }

        private static void PruneStaleBackupScenes()
        {
            string projectRoot = GetProjectRootPath();
            if (string.IsNullOrWhiteSpace(projectRoot))
            {
                return;
            }

            string backupDirectory = Path.Combine(projectRoot, "Temp", "__Backupscenes");
            if (!Directory.Exists(backupDirectory))
            {
                return;
            }

            string[] backupPaths;
            try
            {
                backupPaths = Directory.GetFiles(backupDirectory, "*.backup", SearchOption.TopDirectoryOnly);
            }
            catch
            {
                return;
            }

            for (int index = 0; index < backupPaths.Length; index++)
            {
                string backupPath = backupPaths[index];
                if (string.IsNullOrWhiteSpace(backupPath) ||
                    IsLoadedBackupScene(backupPath) ||
                    !BackupSceneContainsStaleMarkers(backupPath))
                {
                    continue;
                }

                TryDeleteBackupSceneFile(backupPath);
            }
        }

        private static void RestoreCanonicalSceneIfBackupLoaded()
        {
            List<Scene> loadedBackupScenes = new List<Scene>();
            for (int sceneIndex = 0; sceneIndex < SceneManager.sceneCount; sceneIndex++)
            {
                Scene scene = SceneManager.GetSceneAt(sceneIndex);
                if (!scene.IsValid() || !scene.isLoaded || !IsBackupScenePath(scene.path))
                {
                    continue;
                }

                loadedBackupScenes.Add(scene);
            }

            if (loadedBackupScenes.Count == 0)
            {
                return;
            }

            SceneAsset legacySceneAsset = AssetDatabase.LoadAssetAtPath<SceneAsset>(LegacyScenePath);
            if (legacySceneAsset == null)
            {
                return;
            }

            Scene legacyScene = FindLoadedScene(LegacyScenePath);
            if (!legacyScene.IsValid() || !legacyScene.isLoaded)
            {
                legacyScene = EditorSceneManager.OpenScene(LegacyScenePath, OpenSceneMode.Additive);
            }

            if (!legacyScene.IsValid() || !legacyScene.isLoaded)
            {
                return;
            }

            foreach (Scene backupScene in loadedBackupScenes)
            {
                if (!backupScene.IsValid() || !backupScene.isLoaded)
                {
                    continue;
                }

                if (string.Equals(
                        NormalizeAbsolutePath(SceneManager.GetActiveScene().path),
                        NormalizeAbsolutePath(backupScene.path),
                        StringComparison.OrdinalIgnoreCase))
                {
                    SceneManager.SetActiveScene(legacyScene);
                }

                string backupPath = backupScene.path;
                EditorSceneManager.CloseScene(backupScene, true);
                Debug.Log(
                    $"[DesktopAI] Closed recovered backup scene '{backupPath}' and restored '{LegacyScenePath}'.");
                TryDeleteBackupSceneFile(backupPath);
            }
        }

        private static void EnsureCanonicalSceneOpenForEmptyEditorScene()
        {
            SceneAsset legacySceneAsset = AssetDatabase.LoadAssetAtPath<SceneAsset>(LegacyScenePath);
            bool canonicalSceneAssetExists = legacySceneAsset != null;
            Scene canonicalScene = FindLoadedScene(LegacyScenePath);
            bool canonicalSceneLoaded = canonicalScene.IsValid() && canonicalScene.isLoaded;
            Scene activeScene = SceneManager.GetActiveScene();
            bool activeSceneCanBeReplaced = CanReplaceActiveUntitledScene(activeScene);

            if (!ShouldOpenCanonicalSceneInEditor(
                    activeScene.path ?? string.Empty,
                    activeScene.name ?? string.Empty,
                    activeScene.isDirty,
                    activeSceneCanBeReplaced,
                    canonicalSceneLoaded,
                    canonicalSceneAssetExists))
            {
                return;
            }

            try
            {
                OpenCanonicalScene("the editor was on an empty Untitled scene");
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[DesktopAI] Failed to open canonical scene '{LegacyScenePath}'. {exception.Message}");
            }
        }

        private static void OpenCanonicalScene(string reason)
        {
            SceneAsset legacySceneAsset = AssetDatabase.LoadAssetAtPath<SceneAsset>(LegacyScenePath);
            if (legacySceneAsset == null)
            {
                Debug.LogWarning($"[DesktopAI] Cannot open canonical scene because '{LegacyScenePath}' does not exist.");
                return;
            }

            Scene openedScene = EditorSceneManager.OpenScene(LegacyScenePath, OpenSceneMode.Single);
            if (openedScene.IsValid() && openedScene.isLoaded)
            {
                SceneManager.SetActiveScene(openedScene);
                Debug.Log($"[DesktopAI] Opened canonical scene '{LegacyScenePath}' because {reason}.");
            }
        }

        private static bool ShouldOpenCanonicalSceneInEditor(
            string activeScenePath,
            string activeSceneName,
            bool activeSceneIsDirty,
            bool activeSceneCanBeReplaced,
            bool canonicalSceneLoaded,
            bool canonicalSceneAssetExists)
        {
            if (!canonicalSceneAssetExists || canonicalSceneLoaded)
            {
                return false;
            }

            if (!string.IsNullOrWhiteSpace(activeScenePath) ||
                !string.Equals(activeSceneName, "Untitled", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return !activeSceneIsDirty || activeSceneCanBeReplaced;
        }

        private static bool CanReplaceActiveUntitledScene(Scene scene)
        {
            if (!scene.IsValid() || !scene.isLoaded)
            {
                return false;
            }

            if (!string.IsNullOrWhiteSpace(scene.path) ||
                !string.Equals(scene.name, "Untitled", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            GameObject[] rootObjects = scene.GetRootGameObjects();
            if (rootObjects.Length == 0)
            {
                return true;
            }

            foreach (GameObject rootObject in rootObjects)
            {
                if (rootObject == null)
                {
                    continue;
                }

                string rootName = rootObject.name ?? string.Empty;
                if (!string.Equals(rootName, "Main Camera", StringComparison.Ordinal) &&
                    !string.Equals(rootName, "Directional Light", StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }

        private static int GetMainControllerScore(MainSceneController controller)
        {
            if (controller == null)
            {
                return 0;
            }

            int score = 0;
            if (controller.backendClient != null) score += 1;
            if (controller.characterAnimator != null) score += 1;
            if (controller.lipSync != null) score += 1;
            if (controller.GetComponentInParent<Canvas>() != null) score += 3;
            return score;
        }

        private static int GetBackendScore(BackendClient client)
        {
            if (client == null)
            {
                return 0;
            }

            int score = 0;
            if (client.gameObject.name.IndexOf("Backend", StringComparison.OrdinalIgnoreCase) >= 0) score += 3;
            if (client.transform.parent == null) score += 2;
            if (!string.IsNullOrWhiteSpace(client.ServerUrl)) score += 1;
            return score;
        }

        private static T[] GetSceneComponents<T>(Scene scene) where T : Component
        {
            if (!scene.IsValid() || !scene.isLoaded)
            {
                return Array.Empty<T>();
            }

            List<T> results = new List<T>();
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                results.AddRange(root.GetComponentsInChildren<T>(true));
            }

            return results
                .Where(component => component != null)
                .ToArray();
        }

        private static bool TryStabilizeLegacyModelInstance(GameObject modelRoot)
        {
            if (modelRoot == null)
            {
                return false;
            }

            GameObject prefabRoot = PrefabUtility.GetNearestPrefabInstanceRoot(modelRoot);
            if (prefabRoot == null || !PrefabUtility.IsPartOfPrefabInstance(prefabRoot))
            {
                return false;
            }

            string prefabAssetPath = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(prefabRoot) ?? string.Empty;
            if (!prefabAssetPath.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            PrefabUtility.UnpackPrefabInstance(prefabRoot, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
            EditorUtility.SetDirty(prefabRoot);
            Debug.Log($"[DesktopAI] Unpacked legacy model prefab instance '{prefabAssetPath}' in scene '{prefabRoot.scene.path}'.");
            return true;
        }

        private static bool SanitizeCanvases(Scene scene, Canvas primaryCanvas)
        {
            bool changed = false;
            Canvas[] canvases = GetSceneComponents<Canvas>(scene);
            foreach (Canvas candidate in canvases)
            {
                if (candidate == null || candidate == primaryCanvas)
                {
                    continue;
                }

                Undo.DestroyObjectImmediate(candidate.gameObject);
                changed = true;
            }

            return changed;
        }

        private static bool SanitizeEventSystems(Scene scene)
        {
            bool changed = false;
            EventSystem[] eventSystems = GetSceneComponents<EventSystem>(scene);
            EventSystem primary = eventSystems
                .OrderByDescending(system => system != null && system.gameObject.activeInHierarchy)
                .ThenBy(system => system.transform.GetSiblingIndex())
                .FirstOrDefault();

            foreach (EventSystem candidate in eventSystems)
            {
                if (candidate == null || candidate == primary)
                {
                    continue;
                }

                Undo.DestroyObjectImmediate(candidate.gameObject);
                changed = true;
            }

            if (primary == null)
            {
                GameObject eventSystemObject = new GameObject("EventSystem", typeof(EventSystem), typeof(StandaloneInputModule));
                Undo.RegisterCreatedObjectUndo(eventSystemObject, "Create EventSystem");
                SceneManager.MoveGameObjectToScene(eventSystemObject, scene);
                changed = true;
            }

            return changed;
        }

        private static bool EnsureCanvasVisible(Canvas canvas)
        {
            if (canvas == null)
            {
                return false;
            }

            bool changed = false;
            RectTransform rectTransform = canvas.GetComponent<RectTransform>();
            if (rectTransform != null && rectTransform.localScale != Vector3.one)
            {
                rectTransform.localScale = Vector3.one;
                EditorUtility.SetDirty(rectTransform);
                changed = true;
            }

            if (!canvas.gameObject.activeSelf)
            {
                canvas.gameObject.SetActive(true);
                EditorUtility.SetDirty(canvas.gameObject);
                changed = true;
            }

            return changed;
        }

        private static bool HideLegacyUi(Canvas canvas)
        {
            if (canvas == null)
            {
                return false;
            }

            bool changed = false;
            string[] legacyNames =
            {
                "DebugControlPanel",
                "InitButton",
                "RecordButton",
                "RrcordButton",
                "RefreshModelsButton",
                "StatusText",
                "ConversationText",
                "ResponseText",
                "DialogText",
                "SystemInfoText",
                "StatusLabel",
                "ModelTitleLabel",
                "MicrophoneTitleLabel",
                "ModelGrid",
                "MicrophoneGrid",
            };

            foreach (Transform child in canvas.GetComponentsInChildren<Transform>(true))
            {
                if (child == null || Array.IndexOf(legacyNames, child.gameObject.name) < 0)
                {
                    continue;
                }

                if (string.Equals(child.gameObject.name, "DebugControlPanel", StringComparison.Ordinal) &&
                    child.gameObject != canvas.gameObject)
                {
                    Undo.DestroyObjectImmediate(child.gameObject);
                    changed = true;
                    continue;
                }

                changed |= SetActive(child.gameObject, false);
            }

            return changed;
        }

        private static bool SetActive(GameObject gameObject, bool value)
        {
            if (gameObject == null || gameObject.activeSelf == value)
            {
                return false;
            }

            gameObject.SetActive(value);
            EditorUtility.SetDirty(gameObject);
            return true;
        }

        private static T EnsureComponent<T>(GameObject target) where T : Component
        {
            if (target == null)
            {
                return null;
            }

            T existing = target.GetComponent<T>();
            if (existing != null)
            {
                return null;
            }

            return Undo.AddComponent<T>(target);
        }

        private static bool RemoveLegacyComponents<T>(GameObject root) where T : Behaviour
        {
            bool removed = false;
            foreach (T component in root.GetComponentsInChildren<T>(true))
            {
                Undo.DestroyObjectImmediate(component);
                removed = true;
            }

            return removed;
        }

        private static bool RemoveMissingScripts(Scene scene)
        {
            bool removed = false;
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                removed |= RemoveMissingScriptsRecursive(root);
            }

            return removed;
        }

        private static bool RemoveMissingScriptsRecursive(GameObject gameObject)
        {
            bool removed = false;
            int count = GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(gameObject);
            if (count > 0)
            {
                GameObjectUtility.RemoveMonoBehavioursWithMissingScript(gameObject);
                removed = true;
            }

            foreach (Transform child in gameObject.transform)
            {
                removed |= RemoveMissingScriptsRecursive(child.gameObject);
            }

            return removed;
        }

        private static bool DisableMmdPhysics(GameObject root)
        {
            bool changed = false;
            foreach (MonoBehaviour component in root.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (component == null)
                {
                    continue;
                }

                string typeName = component.GetType().Name;
                if (string.Equals(typeName, "MMD4MecanimModel", StringComparison.Ordinal))
                {
                    changed |= SetMemberValue(component, "physicsEngine", 0);
                    changed |= SetMemberValue(component, "pphEnabled", false);
                    changed |= SetMemberValue(component, "pphEnabledNoAnimation", false);
                    changed |= SetMemberValue(component, "pphShoulderEnabled", false);
                    if (changed)
                    {
                        EditorUtility.SetDirty(component);
                    }

                    continue;
                }

                if ((string.Equals(typeName, "MMD4MecanimBulletPhysics", StringComparison.Ordinal) ||
                     string.Equals(typeName, "MMD4MecanimRigidBody", StringComparison.Ordinal)) && component.enabled)
                {
                    component.enabled = false;
                    EditorUtility.SetDirty(component);
                    changed = true;
                }
            }

            return changed;
        }

        private static bool SetMemberValue(object target, string memberName, object value)
        {
            const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            Type targetType = target.GetType();

            FieldInfo field = targetType.GetField(memberName, Flags);
            if (field != null)
            {
                object convertedValue = ConvertValue(value, field.FieldType);
                if (convertedValue != null && !Equals(field.GetValue(target), convertedValue))
                {
                    field.SetValue(target, convertedValue);
                    return true;
                }

                return false;
            }

            PropertyInfo property = targetType.GetProperty(memberName, Flags);
            if (property != null && property.CanWrite)
            {
                object convertedValue = ConvertValue(value, property.PropertyType);
                if (convertedValue != null && !Equals(property.GetValue(target, null), convertedValue))
                {
                    property.SetValue(target, convertedValue, null);
                    return true;
                }
            }

            return false;
        }

        private static object ConvertValue(object value, Type targetType)
        {
            if (targetType == null || value == null)
            {
                return null;
            }

            Type underlyingType = Nullable.GetUnderlyingType(targetType) ?? targetType;
            if (underlyingType.IsInstanceOfType(value))
            {
                return value;
            }

            try
            {
                if (underlyingType.IsEnum)
                {
                    return Enum.ToObject(underlyingType, value);
                }

                if (underlyingType == typeof(bool))
                {
                    return Convert.ToBoolean(value);
                }

                if (underlyingType == typeof(int))
                {
                    return Convert.ToInt32(value);
                }

                if (underlyingType == typeof(float))
                {
                    return Convert.ToSingle(value);
                }

                return Convert.ChangeType(value, underlyingType);
            }
            catch
            {
                return null;
            }
        }

        private static string GetProjectRootPath()
        {
            try
            {
                return Directory.GetParent(Application.dataPath)?.FullName;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static void TryDeleteBackupSceneFile(string backupPath)
        {
            if (string.IsNullOrWhiteSpace(backupPath))
            {
                return;
            }

            string normalizedPath = NormalizeAbsolutePath(backupPath);
            if (string.IsNullOrWhiteSpace(normalizedPath) || !File.Exists(normalizedPath))
            {
                return;
            }

            try
            {
                File.Delete(normalizedPath);
                Debug.Log($"[DesktopAI] Removed stale backup scene '{normalizedPath}'.");
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[DesktopAI] Failed to remove stale backup scene '{normalizedPath}'. {exception.Message}");
            }
        }

        private static bool IsLoadedBackupScene(string backupPath)
        {
            if (string.IsNullOrWhiteSpace(backupPath))
            {
                return false;
            }

            string normalizedBackupPath = NormalizeAbsolutePath(backupPath);
            for (int sceneIndex = 0; sceneIndex < SceneManager.sceneCount; sceneIndex++)
            {
                Scene scene = SceneManager.GetSceneAt(sceneIndex);
                if (!scene.IsValid() || !scene.isLoaded)
                {
                    continue;
                }

                if (string.Equals(NormalizeAbsolutePath(scene.path), normalizedBackupPath, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool BackupSceneContainsStaleMarkers(string backupPath)
        {
            if (string.IsNullOrWhiteSpace(backupPath) || !File.Exists(backupPath))
            {
                return false;
            }

            try
            {
                string content = File.ReadAllText(backupPath);
                for (int index = 0; index < StaleBackupMarkers.Length; index++)
                {
                    string marker = StaleBackupMarkers[index];
                    if (!string.IsNullOrWhiteSpace(marker) &&
                        content.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return true;
                    }
                }
            }
            catch
            {
                // Ignore unreadable recovery files.
            }

            return false;
        }

        private static string NormalizeAbsolutePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return string.Empty;
            }

            string candidate = path;
            if (!Path.IsPathRooted(candidate))
            {
                string projectRoot = GetProjectRootPath();
                if (!string.IsNullOrWhiteSpace(projectRoot))
                {
                    candidate = Path.Combine(projectRoot, candidate.Replace('/', Path.DirectorySeparatorChar));
                }
            }

            try
            {
                return Path.GetFullPath(candidate);
            }
            catch
            {
                return candidate;
            }
        }

        private static bool IsLegacyScenePath(string scenePath)
        {
            return !string.IsNullOrWhiteSpace(scenePath) &&
                   scenePath.EndsWith(LegacyScenePath, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsBackupScenePath(string scenePath)
        {
            return !string.IsNullOrWhiteSpace(scenePath) &&
                   scenePath.IndexOf(BackupSceneMarker, StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
#endif
