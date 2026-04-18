using System;
using System.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using WenZi = TMPro.TextMeshProUGUI;
using AnNiu = UnityEngine.UI.Button;
using TuPian = UnityEngine.UI.Image;
using BuJu = UnityEngine.UI.LayoutElement;
using JuXing = UnityEngine.RectTransform;
using DuiXiang = UnityEngine.GameObject;
using JieDian = UnityEngine.Transform;
using YanSe = UnityEngine.Color;
using ErWei = UnityEngine.Vector2;

namespace DesktopAI
{
    // FaSongAnNiuJieMian: 发送按钮界面，负责创建发送按钮和绑定点击行为。
    public sealed class FaSongAnNiuJieMian
    {
        // button: 发送按钮组件。
        private AnNiu button;

        // wenZi: 发送按钮上的显示文字。
        private WenZi wenZi;

        public AnNiu Button => button;

        public WenZi WenZi => wenZi;

        /// <param name="parent">按钮挂载的父节点。</param>
        /// <param name="text">按钮上显示的文字。</param>
        /// <param name="size">按钮宽高。</param>
        /// <param name="normalColor">按钮普通状态颜色。</param>
        /// <param name="hoverColor">鼠标悬停时按钮颜色。</param>
        /// <param name="pressedColor">按钮按下时颜色。</param>
        /// <param name="textColor">按钮文字颜色。</param>
        /// <param name="outlineColor">按钮描边颜色。</param>
        /// <param name="onClick">按钮点击后的异步行为。</param>
        public AnNiu Create(
            JieDian parent,
            string text,
            ErWei size,
            YanSe normalColor,
            YanSe hoverColor,
            YanSe pressedColor,
            YanSe textColor,
            YanSe outlineColor,
            Func<Task> onClick)
        {
            // root: 发送按钮根对象，承载背景、按钮组件和布局组件。
            DuiXiang root = new DuiXiang(
                "FaSongAnNiu",
                typeof(JuXing),
                typeof(TuPian),
                typeof(AnNiu),
                typeof(BuJu));
            root.transform.SetParent(parent, false);

            // bg: 按钮背景图，用于显示颜色和圆角。
            TuPian bg = root.GetComponent<TuPian>();
            bg.color = normalColor;
            ApplyOutline(root, outlineColor);

            // button: Unity 按钮组件，负责点击事件。
            button = root.GetComponent<AnNiu>();
            ColorBlock colors = button.colors;
            colors.normalColor = normalColor;
            colors.highlightedColor = hoverColor;
            colors.pressedColor = pressedColor;
            colors.selectedColor = hoverColor;
            button.colors = colors;
            if (onClick != null)
            {
                button.onClick.AddListener(() => _ = onClick());
            }

            // buJu: 按钮在父布局里的尺寸设置。
            BuJu buJu = root.GetComponent<BuJu>();
            buJu.preferredWidth = size.x;
            buJu.preferredHeight = size.y;
            buJu.minHeight = size.y;

            // wenZi: 按钮上的文字。
            wenZi = new DuiXiang("WenZi", typeof(JuXing), typeof(WenZi)).GetComponent<WenZi>();
            wenZi.transform.SetParent(root.transform, false);
            wenZi.rectTransform.anchorMin = Vector2.zero;
            wenZi.rectTransform.anchorMax = Vector2.one;
            wenZi.rectTransform.offsetMin = new Vector2(16f, 6f);
            wenZi.rectTransform.offsetMax = new Vector2(-16f, -6f);
            wenZi.text = text;
            wenZi.alignment = TextAlignmentOptions.Center;
            wenZi.fontSize = 15f;
            wenZi.enableAutoSizing = false;
            wenZi.color = textColor;
            wenZi.fontStyle = FontStyles.Bold;
            wenZi.enableWordWrapping = false;
            wenZi.overflowMode = TextOverflowModes.Ellipsis;
            wenZi.raycastTarget = false;
            return button;
        }

        private static void ApplyOutline(DuiXiang root, YanSe outlineColor)
        {
            if (root.TryGetComponent(out TuPian image))
            {
                UiChromeFactory.ApplyRoundedImageChrome(image);
                UiChromeFactory.ApplyGlowEffect(root, new YanSe(1f, 0.74f, 0.84f, 0.36f), new Vector2(0f, -1f));
            }

            // outline: 轻描边组件，用于保持按钮边界清晰。
            Outline outline = root.GetComponent<Outline>() ?? root.AddComponent<Outline>();
            outline.effectColor = outlineColor;
            outline.effectDistance = new Vector2(1f, -1f);
            outline.useGraphicAlpha = true;
        }
    }
}
