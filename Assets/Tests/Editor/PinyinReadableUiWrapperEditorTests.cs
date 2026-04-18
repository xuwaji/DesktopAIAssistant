using System;
using System.Reflection;
using System.Threading.Tasks;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace DesktopAI.Tests.Editor
{
    public sealed class PinyinReadableUiWrapperEditorTests
    {
        [Test]
        public void ShuRuKuangJieMian_Create_BuildsReadableInputField()
        {
            Type type = Type.GetType("DesktopAI.ShuRuKuangJieMian, Assembly-CSharp");
            Assert.NotNull(type, "Expected ShuRuKuangJieMian wrapper class to exist.");

            object instance = Activator.CreateInstance(type);
            MethodInfo createMethod = type.GetMethod("Create", BindingFlags.Public | BindingFlags.Instance);
            Assert.NotNull(createMethod, "Expected ShuRuKuangJieMian.Create to expose the readable input builder.");

            GameObject parent = new GameObject("Parent", typeof(RectTransform));
            try
            {
                object result = createMethod.Invoke(instance, new object[]
                {
                    parent.transform,
                    "请输入内容",
                    new Color(0.09f, 0.1f, 0.15f, 0.56f),
                    Color.white,
                    new Color(1f, 1f, 1f, 0.72f),
                    new Color(1f, 0.83f, 0.72f, 0.28f),
                    new Color(1f, 0.93f, 0.85f, 0.16f),
                });

                Assert.IsInstanceOf<TMP_InputField>(result);
                TMP_InputField input = (TMP_InputField)result;
                Assert.AreEqual("ShuRuKuang", input.gameObject.name);
                Assert.NotNull(input.GetComponent<ConversationInputFieldFocusProxy>());
                Assert.AreEqual(TMP_InputField.LineType.MultiLineNewline, input.lineType);
                Assert.AreEqual(1200, input.characterLimit);
                LayoutElement inputLayout = input.GetComponent<LayoutElement>();
                Assert.NotNull(inputLayout);
                Assert.AreEqual(44f, inputLayout.minHeight, 0.01f);
                Assert.AreEqual(44f, inputLayout.preferredHeight, 0.01f);

                TextMeshProUGUI placeholder = input.placeholder as TextMeshProUGUI;
                Assert.NotNull(placeholder);
                Assert.AreEqual("请输入内容", placeholder.text);
                Assert.AreEqual(14f, placeholder.fontSize, 0.01f);
                Assert.AreEqual(14f, input.textComponent.fontSize, 0.01f);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(parent);
            }
        }

        [Test]
        public void FaSongAnNiuJieMian_Create_BuildsReadableSendButton()
        {
            Type type = Type.GetType("DesktopAI.FaSongAnNiuJieMian, Assembly-CSharp");
            Assert.NotNull(type, "Expected FaSongAnNiuJieMian wrapper class to exist.");

            object instance = Activator.CreateInstance(type);
            MethodInfo createMethod = type.GetMethod("Create", BindingFlags.Public | BindingFlags.Instance);
            Assert.NotNull(createMethod, "Expected FaSongAnNiuJieMian.Create to expose the readable send button builder.");

            bool clicked = false;
            Func<Task> onClick = () =>
            {
                clicked = true;
                return Task.CompletedTask;
            };

            GameObject parent = new GameObject("Parent", typeof(RectTransform));
            try
            {
                object result = createMethod.Invoke(instance, new object[]
                {
                    parent.transform,
                    "发送",
                    new Vector2(152f, 38f),
                    new Color(1f, 0.78f, 0.87f, 0.24f),
                    new Color(1f, 0.82f, 0.9f, 0.34f),
                    new Color(1f, 0.7f, 0.84f, 0.46f),
                    Color.white,
                    new Color(1f, 0.93f, 0.85f, 0.16f),
                    onClick,
                });

                Assert.IsInstanceOf<Button>(result);
                Button button = (Button)result;
                TextMeshProUGUI label = button.GetComponentInChildren<TextMeshProUGUI>();

                Assert.AreEqual("FaSongAnNiu", button.gameObject.name);
                Assert.NotNull(label);
                Assert.AreEqual("发送", label.text);

                button.onClick.Invoke();
                Assert.True(clicked);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(parent);
            }
        }
    }
}
