using TMPro;
using UnityEngine;
using UnityEngine.UI;
using WenZi = TMPro.TextMeshProUGUI;
using ShuRuKuang = TMPro.TMP_InputField;
using TuPian = UnityEngine.UI.Image;
using BuJu = UnityEngine.UI.LayoutElement;
using JuXing = UnityEngine.RectTransform;
using DuiXiang = UnityEngine.GameObject;
using JieDian = UnityEngine.Transform;
using YanSe = UnityEngine.Color;

namespace DesktopAI
{
    // ShuRuKuangJieMian: 输入框界面，负责创建输入框、占位文字、输入文字和焦点代理。
    public sealed class ShuRuKuangJieMian
    {
        // input: 用户输入框组件。
        private ShuRuKuang input;

        // zhanWeiWenZi: 输入框为空时显示的提示文字。
        private WenZi zhanWeiWenZi;

        // shuRuWenZi: 用户实际输入内容的文字组件。
        private WenZi shuRuWenZi;

        public ShuRuKuang Input => input;

        public WenZi ZhanWeiWenZi => zhanWeiWenZi;

        public WenZi ShuRuWenZi => shuRuWenZi;

        /// <param name="parent">输入框挂载的父节点。</param>
        /// <param name="placeholderText">输入框为空时显示的提示文字。</param>
        /// <param name="bgColor">输入框背景颜色。</param>
        /// <param name="textColor">用户输入文字颜色。</param>
        /// <param name="placeholderColor">占位提示文字颜色。</param>
        /// <param name="selectionColor">选中文本时显示的颜色。</param>
        /// <param name="outlineColor">输入框描边颜色。</param>
        public ShuRuKuang Create(
            JieDian parent,
            string placeholderText,
            YanSe bgColor,
            YanSe textColor,
            YanSe placeholderColor,
            YanSe selectionColor,
            YanSe outlineColor)
        {
            // root: 输入框最外层对象，承载背景、输入组件和布局组件。
            DuiXiang root = new DuiXiang(
                "ShuRuKuang",
                typeof(JuXing),
                typeof(TuPian),
                typeof(ShuRuKuang),
                typeof(BuJu));
            root.transform.SetParent(parent, false);

            // bg: 输入框背景图，用于显示底色和圆角描边。
            TuPian bg = root.GetComponent<TuPian>();
            bg.color = bgColor;
            ApplyOutline(root, outlineColor);

            // buJu: 输入框在父布局里的尺寸设置。
            BuJu buJu = root.GetComponent<BuJu>();
            buJu.preferredHeight = 44f;
            buJu.minHeight = 44f;
            buJu.flexibleWidth = 1f;

            // textArea: 输入框内部文字区域，placeholder 和真实输入文字都放在这里。
            JuXing textArea = new DuiXiang("TextArea", typeof(JuXing)).GetComponent<JuXing>();
            textArea.SetParent(root.transform, false);
            textArea.anchorMin = Vector2.zero;
            textArea.anchorMax = Vector2.one;
            textArea.offsetMin = new Vector2(12f, 8f);
            textArea.offsetMax = new Vector2(-12f, -8f);

            // zhanWeiWenZi: 输入为空时的提示文字。
            zhanWeiWenZi = new DuiXiang("ZhanWeiWenZi", typeof(JuXing), typeof(WenZi)).GetComponent<WenZi>();
            zhanWeiWenZi.transform.SetParent(textArea, false);
            zhanWeiWenZi.rectTransform.anchorMin = Vector2.zero;
            zhanWeiWenZi.rectTransform.anchorMax = Vector2.one;
            zhanWeiWenZi.rectTransform.offsetMin = Vector2.zero;
            zhanWeiWenZi.rectTransform.offsetMax = Vector2.zero;
            zhanWeiWenZi.text = placeholderText;
            zhanWeiWenZi.fontSize = 14f;
            zhanWeiWenZi.color = placeholderColor;
            zhanWeiWenZi.raycastTarget = false;

            // shuRuWenZi: 用户实际输入内容的文字。
            shuRuWenZi = new DuiXiang("ShuRuWenZi", typeof(JuXing), typeof(WenZi)).GetComponent<WenZi>();
            shuRuWenZi.transform.SetParent(textArea, false);
            shuRuWenZi.rectTransform.anchorMin = Vector2.zero;
            shuRuWenZi.rectTransform.anchorMax = Vector2.one;
            shuRuWenZi.rectTransform.offsetMin = Vector2.zero;
            shuRuWenZi.rectTransform.offsetMax = Vector2.zero;
            shuRuWenZi.fontSize = 14f;
            shuRuWenZi.color = textColor;
            shuRuWenZi.raycastTarget = false;

            // input: TMP 输入组件本体，别名后代码里只显示 ShuRuKuang。
            input = root.GetComponent<ShuRuKuang>();
            input.textViewport = textArea;
            input.textComponent = shuRuWenZi;
            input.placeholder = zhanWeiWenZi;
            input.lineType = ShuRuKuang.LineType.MultiLineNewline;
            input.characterLimit = 1200;
            input.targetGraphic = bg;
            input.customCaretColor = true;
            input.caretColor = textColor;
            input.selectionColor = selectionColor;

            // focusProxy: 点击输入框背景时也能聚焦到输入框。
            ConversationInputFieldFocusProxy focusProxy = root.AddComponent<ConversationInputFieldFocusProxy>();
            focusProxy.Bind(input);
            return input;
        }

        private static void ApplyOutline(DuiXiang root, YanSe outlineColor)
        {
            if (root.TryGetComponent(out TuPian image))
            {
                UiChromeFactory.ApplyRoundedImageChrome(image);
                UiChromeFactory.ApplyGlowEffect(root, new YanSe(1f, 0.74f, 0.84f, 0.36f), new Vector2(0f, -1f));
            }

            // outline: 轻描边组件，用于保持输入框边界清晰。
            Outline outline = root.GetComponent<Outline>() ?? root.AddComponent<Outline>();
            outline.effectColor = outlineColor;
            outline.effectDistance = new Vector2(1f, -1f);
            outline.useGraphicAlpha = true;
        }
    }
}
