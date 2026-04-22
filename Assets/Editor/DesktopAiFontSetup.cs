#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TextCore.LowLevel;

namespace DesktopAI.Editor
{
    [InitializeOnLoad]
    public static class DesktopAiFontSetup
    {
        private const string FontsFolder = "Assets/Fonts";
        private const string ChineseSourceFontPath = FontsFolder + "/msyh.ttc";
        private const string EmojiSourceFontPath = FontsFolder + "/seguiemj.ttf";
        private const string ChineseFontAssetPath = FontsFolder + "/ChineseFont.asset";
        private const string EmojiFontAssetPath = FontsFolder + "/EmojiFallback.asset";
        private const string TargetSceneSuffix = "Assets/爱丽.unity";
        private const string BackupSceneMarker = "Temp/__Backupscenes/";
        private const int ChineseAtlasSize = 2048;
        private const int EmojiAtlasSize = 1024;

        static DesktopAiFontSetup()
        {
            if (Application.isBatchMode)
            {
                return;
            }

            EditorApplication.delayCall += EnsureFontsAndBindings;
            EditorSceneManager.sceneOpened += (_, __) => EditorApplication.delayCall += EnsureFontsAndBindings;
        }

        [MenuItem("Tools/DesktopAI/Repair TMP Fonts")]
        public static void ForceRepair()
        {
            EnsureFontsAndBindings();
        }

        private static void EnsureFontsAndBindings()
        {
            if (ShouldSkipFontBindingWork())
            {
                return;
            }

            if (EnsureEmojiSourceFontImported())
            {
                EditorApplication.delayCall += EnsureFontsAndBindings;
                return;
            }

            TMP_FontAsset chineseFont = EnsureDynamicFontAsset(ChineseFontAssetPath, ChineseSourceFontPath, ChineseAtlasSize);
            TMP_FontAsset emojiFont = EnsureDynamicFontAsset(EmojiFontAssetPath, EmojiSourceFontPath, EmojiAtlasSize);
            if (chineseFont == null)
            {
                return;
            }

            bool changed = false;
            changed |= EnsureFallbackChain(chineseFont, emojiFont);
            changed |= EnsureTmpSettings(chineseFont, emojiFont);

            Scene activeScene = SceneManager.GetActiveScene();
            if (activeScene.IsValid() && IsSupportedLegacyScene(activeScene.path))
            {
                changed |= ApplySceneFonts(activeScene, chineseFont);
            }

            if (changed)
            {
                AssetDatabase.SaveAssets();
            }
        }

        private static bool ShouldSkipFontBindingWork()
        {
            return ShouldSkipFontBindingWork(
                EditorApplication.isCompiling,
                EditorApplication.isPlaying,
                EditorApplication.isPlayingOrWillChangePlaymode,
                BuildPipeline.isBuildingPlayer);
        }

        private static bool ShouldSkipFontBindingWork(
            bool isCompiling,
            bool isPlaying,
            bool isPlayingOrWillChangePlaymode,
            bool isBuildingPlayer)
        {
            return Application.isBatchMode ||
                   isCompiling ||
                   isPlaying ||
                   isPlayingOrWillChangePlaymode ||
                   isBuildingPlayer;
        }

        private static bool EnsureEmojiSourceFontImported()
        {
            Font existingFont = AssetDatabase.LoadAssetAtPath<Font>(EmojiSourceFontPath);
            if (existingFont != null)
            {
                return false;
            }

            string windowsFontPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "seguiemj.ttf");
            if (!File.Exists(windowsFontPath))
            {
                Debug.LogWarning("[DesktopAI] Could not find Windows emoji font at " + windowsFontPath);
                return false;
            }

            Directory.CreateDirectory(Path.Combine(Application.dataPath, "Fonts"));
            string destinationPath = Path.GetFullPath(Path.Combine(Application.dataPath, "Fonts", "seguiemj.ttf"));
            File.Copy(windowsFontPath, destinationPath, true);
            AssetDatabase.ImportAsset(EmojiSourceFontPath, ImportAssetOptions.ForceUpdate);
            Debug.Log("[DesktopAI] Imported seguiemj.ttf for TMP emoji fallback.");
            return true;
        }

        private static TMP_FontAsset EnsureDynamicFontAsset(string assetPath, string sourceFontPath, int atlasSize)
        {
            Font sourceFont = AssetDatabase.LoadAssetAtPath<Font>(sourceFontPath);
            if (sourceFont == null)
            {
                Debug.LogWarning("[DesktopAI] Missing source font: " + sourceFontPath);
                return null;
            }

            TMP_FontAsset fontAsset = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(assetPath);
            if (fontAsset == null)
            {
                return CreateDynamicFontAsset(assetPath, sourceFont, atlasSize);
            }

            bool changed = ConfigureDynamicFontAsset(fontAsset, sourceFont, atlasSize);
            if (changed)
            {
                EditorUtility.SetDirty(fontAsset);
            }

            return fontAsset;
        }

        private static TMP_FontAsset CreateDynamicFontAsset(string assetPath, Font sourceFont, int atlasSize)
        {
            TMP_FontAsset fontAsset = TMP_FontAsset.CreateFontAsset(
                sourceFont,
                90,
                9,
                GlyphRenderMode.SDFAA,
                atlasSize,
                atlasSize,
                AtlasPopulationMode.Dynamic,
                true);

            if (fontAsset == null)
            {
                return null;
            }

            fontAsset.name = Path.GetFileNameWithoutExtension(assetPath);
            if (fontAsset.atlasTextures != null && fontAsset.atlasTextures.Length > 0 && fontAsset.atlasTextures[0] != null)
            {
                fontAsset.atlasTextures[0].name = fontAsset.name + " Atlas";
            }

            if (fontAsset.material != null)
            {
                fontAsset.material.name = fontAsset.name + " Material";
            }

            AssetDatabase.CreateAsset(fontAsset, assetPath);
            if (fontAsset.atlasTextures != null && fontAsset.atlasTextures.Length > 0 && fontAsset.atlasTextures[0] != null)
            {
                AssetDatabase.AddObjectToAsset(fontAsset.atlasTextures[0], fontAsset);
            }

            if (fontAsset.material != null)
            {
                AssetDatabase.AddObjectToAsset(fontAsset.material, fontAsset);
            }

            EditorUtility.SetDirty(fontAsset);
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
            AssetDatabase.SaveAssets();
            return fontAsset;
        }

        private static bool ConfigureDynamicFontAsset(TMP_FontAsset fontAsset, Font sourceFont, int atlasSize)
        {
            SerializedObject serializedFont = new SerializedObject(fontAsset);
            bool changed = false;
            string sourceGuid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(sourceFont));

            changed |= SetObjectReference(serializedFont, "m_SourceFontFile", sourceFont);
            changed |= SetObjectReference(serializedFont, "m_SourceFontFile_EditorRef", sourceFont);
            changed |= SetString(serializedFont, "m_SourceFontFileGUID", sourceGuid);
            changed |= SetInt(serializedFont, "m_AtlasPopulationMode", (int)AtlasPopulationMode.Dynamic);
            changed |= SetInt(serializedFont, "m_AtlasWidth", atlasSize);
            changed |= SetInt(serializedFont, "m_AtlasHeight", atlasSize);
            changed |= SetInt(serializedFont, "m_AtlasPadding", 9);
            changed |= SetInt(serializedFont, "m_AtlasRenderMode", (int)GlyphRenderMode.SDFAA);
            changed |= SetBool(serializedFont, "m_IsMultiAtlasTexturesEnabled", true);
            changed |= SetBool(serializedFont, "m_ClearDynamicDataOnBuild", false);

            if (changed)
            {
                serializedFont.ApplyModifiedPropertiesWithoutUndo();
            }

            bool needsReset = fontAsset.atlasPopulationMode != AtlasPopulationMode.Dynamic
                              || !fontAsset.isMultiAtlasTexturesEnabled
                              || fontAsset.atlasWidth != atlasSize
                              || fontAsset.atlasHeight != atlasSize;

            if (needsReset)
            {
                fontAsset.ClearFontAssetData(true);
                changed = true;
            }

            if (fontAsset.material != null && fontAsset.atlasTextures != null && fontAsset.atlasTextures.Length > 0 && fontAsset.atlasTextures[0] != null)
            {
                Shader mobileDistanceFieldShader = Shader.Find("TextMeshPro/Mobile/Distance Field");
                if (mobileDistanceFieldShader != null)
                {
                    fontAsset.material.shader = mobileDistanceFieldShader;
                }

                fontAsset.material.SetTexture(ShaderUtilities.ID_MainTex, fontAsset.atlasTextures[0]);
                fontAsset.material.SetFloat(ShaderUtilities.ID_TextureWidth, atlasSize);
                fontAsset.material.SetFloat(ShaderUtilities.ID_TextureHeight, atlasSize);
                fontAsset.material.SetFloat(ShaderUtilities.ID_GradientScale, 10f);
                changed = true;
            }

            return changed;
        }

        private static bool EnsureFallbackChain(TMP_FontAsset primaryFont, TMP_FontAsset emojiFont)
        {
            bool changed = false;

            if (primaryFont.fallbackFontAssetTable == null)
            {
                primaryFont.fallbackFontAssetTable = new List<TMP_FontAsset>();
                changed = true;
            }

            if (emojiFont != null && !primaryFont.fallbackFontAssetTable.Contains(emojiFont))
            {
                primaryFont.fallbackFontAssetTable.Add(emojiFont);
                changed = true;
            }

            if (changed)
            {
                EditorUtility.SetDirty(primaryFont);
            }

            return changed;
        }

        private static bool EnsureTmpSettings(TMP_FontAsset defaultFont, TMP_FontAsset emojiFont)
        {
            TMP_Settings settings = TMP_Settings.instance;
            if (settings == null)
            {
                return false;
            }

            SerializedObject serializedSettings = new SerializedObject(settings);
            bool changed = false;
            changed |= SetObjectReference(serializedSettings, "m_defaultFontAsset", defaultFont);

            SerializedProperty fallbackFonts = serializedSettings.FindProperty("m_fallbackFontAssets");
            if (fallbackFonts != null && emojiFont != null)
            {
                bool hasEmojiFallback = false;
                for (int index = 0; index < fallbackFonts.arraySize; index++)
                {
                    if (fallbackFonts.GetArrayElementAtIndex(index).objectReferenceValue == emojiFont)
                    {
                        hasEmojiFallback = true;
                        break;
                    }
                }

                if (!hasEmojiFallback)
                {
                    fallbackFonts.InsertArrayElementAtIndex(fallbackFonts.arraySize);
                    fallbackFonts.GetArrayElementAtIndex(fallbackFonts.arraySize - 1).objectReferenceValue = emojiFont;
                    changed = true;
                }
            }

            if (changed)
            {
                serializedSettings.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(settings);
            }

            return changed;
        }

        private static bool ApplySceneFonts(Scene scene, TMP_FontAsset primaryFont)
        {
            if (!scene.IsValid() || primaryFont == null || !CanPersistSceneChanges())
            {
                return false;
            }

            bool changed = false;

            foreach (GameObject root in scene.GetRootGameObjects())
            {
                foreach (TMP_Text text in root.GetComponentsInChildren<TMP_Text>(true))
                {
                    if (text == null)
                    {
                        continue;
                    }

                    if (text.font != primaryFont)
                    {
                        text.font = primaryFont;
                        EditorUtility.SetDirty(text);
                        changed = true;
                    }

                    if (text.spriteAsset == null && TMP_Settings.defaultSpriteAsset != null)
                    {
                        text.spriteAsset = TMP_Settings.defaultSpriteAsset;
                        EditorUtility.SetDirty(text);
                        changed = true;
                    }
                }

                foreach (MainSceneController controller in root.GetComponentsInChildren<MainSceneController>(true))
                {
                    SerializedObject serializedController = new SerializedObject(controller);
                    if (SetObjectReference(serializedController, "sharedUiFont", primaryFont))
                    {
                        serializedController.ApplyModifiedPropertiesWithoutUndo();
                        EditorUtility.SetDirty(controller);
                        changed = true;
                    }
                }
            }

            if (changed)
            {
                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene);
            }

            return changed;
        }

        private static bool CanPersistSceneChanges()
        {
            return CanPersistSceneChanges(EditorApplication.isPlaying, EditorApplication.isPlayingOrWillChangePlaymode);
        }

        private static bool CanPersistSceneChanges(bool isPlaying, bool isPlayingOrWillChangePlaymode)
        {
            return !isPlaying && !isPlayingOrWillChangePlaymode;
        }

        private static bool SetInt(SerializedObject serializedObject, string propertyPath, int value)
        {
            SerializedProperty property = serializedObject.FindProperty(propertyPath);
            if (property == null || property.intValue == value)
            {
                return false;
            }

            property.intValue = value;
            return true;
        }

        private static bool SetBool(SerializedObject serializedObject, string propertyPath, bool value)
        {
            SerializedProperty property = serializedObject.FindProperty(propertyPath);
            if (property == null || property.boolValue == value)
            {
                return false;
            }

            property.boolValue = value;
            return true;
        }

        private static bool SetString(SerializedObject serializedObject, string propertyPath, string value)
        {
            SerializedProperty property = serializedObject.FindProperty(propertyPath);
            if (property == null || property.stringValue == value)
            {
                return false;
            }

            property.stringValue = value;
            return true;
        }

        private static bool SetObjectReference(SerializedObject serializedObject, string propertyPath, UnityEngine.Object value)
        {
            SerializedProperty property = serializedObject.FindProperty(propertyPath);
            if (property == null || property.objectReferenceValue == value)
            {
                return false;
            }

            property.objectReferenceValue = value;
            return true;
        }

        private static bool IsSupportedLegacyScene(string scenePath)
        {
            if (string.IsNullOrWhiteSpace(scenePath))
            {
                return false;
            }

            return scenePath.EndsWith(TargetSceneSuffix, StringComparison.OrdinalIgnoreCase) ||
                   scenePath.IndexOf(BackupSceneMarker, StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
#endif
