using Coffee.UIEffects;
using TMPro;
using TMPEffects.Components;
using UnityEngine;
using UnityEngine.UI;

namespace DesktopAI
{
    internal static class UiChromeFactory
    {
        private static Sprite roundedSprite;

        public static void ApplyRoundedImageChrome(Image image)
        {
            if (image == null)
            {
                return;
            }

            image.sprite = ResolveRoundedSprite();
            image.type = Image.Type.Sliced;
            image.preserveAspect = false;
        }

        public static UIEffect ApplyGlowEffect(
            GameObject root,
            Color glowColor,
            Vector2 shadowDistance,
            int shadowIteration = 2,
            float blurIntensity = 0.85f)
        {
            if (root == null)
            {
                return null;
            }

            UIEffect effect = root.GetComponent<UIEffect>();
            if (effect == null)
            {
                effect = root.AddComponent<UIEffect>();
            }

            effect.shadowMode = ShadowMode.Outline8;
            effect.shadowDistance = shadowDistance;
            effect.shadowIteration = Mathf.Clamp(shadowIteration, 1, 5);
            effect.shadowFade = 0.92f;
            effect.shadowBlurIntensity = Mathf.Clamp(blurIntensity, 0f, 1f);
            effect.shadowColor = glowColor;
            effect.shadowColorGlow = true;
            effect.toneFilter = ToneFilter.None;
            return effect;
        }

        public static TMPAnimator AttachTextAnimator(TextMeshProUGUI label)
        {
            if (label == null)
            {
                return null;
            }

            if (Resources.Load<Object>("TMPEffects Settings") == null)
            {
                return null;
            }

            TMPAnimator animator = label.GetComponent<TMPAnimator>();
            if (animator == null)
            {
                animator = label.gameObject.AddComponent<TMPAnimator>();
            }

            animator.AnimateOnStart = true;
            return animator;
        }

        private static Sprite ResolveRoundedSprite()
        {
            if (roundedSprite != null)
            {
                return roundedSprite;
            }

            roundedSprite = BuildRoundedSprite();
            roundedSprite.name = "UiChromeRounded";
            roundedSprite.hideFlags = HideFlags.HideAndDontSave;
            return roundedSprite;
        }

        private static Sprite BuildRoundedSprite()
        {
            const int textureSize = 64;
            const float radius = 18f;
            const float feather = 1.65f;

            Texture2D texture = new Texture2D(textureSize, textureSize, TextureFormat.RGBA32, false);
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.filterMode = FilterMode.Bilinear;
            texture.hideFlags = HideFlags.HideAndDontSave;

            float halfSize = textureSize * 0.5f;
            float innerHalfExtent = halfSize - radius - 1f;

            for (int y = 0; y < textureSize; y++)
            {
                for (int x = 0; x < textureSize; x++)
                {
                    float sampleX = Mathf.Abs((x + 0.5f) - halfSize);
                    float sampleY = Mathf.Abs((y + 0.5f) - halfSize);
                    float dx = Mathf.Max(sampleX - innerHalfExtent, 0f);
                    float dy = Mathf.Max(sampleY - innerHalfExtent, 0f);
                    float distance = Mathf.Sqrt(dx * dx + dy * dy);
                    float alpha = Mathf.InverseLerp(radius + feather, radius - feather, distance);
                    texture.SetPixel(x, y, new Color(1f, 1f, 1f, Mathf.Clamp01(alpha)));
                }
            }

            texture.Apply(false, false);
            return Sprite.Create(
                texture,
                new Rect(0f, 0f, texture.width, texture.height),
                new Vector2(0.5f, 0.5f),
                textureSize,
                0u,
                SpriteMeshType.FullRect,
                new Vector4(radius, radius, radius, radius));
        }
    }
}
