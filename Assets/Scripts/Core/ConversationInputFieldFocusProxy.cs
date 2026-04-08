using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;

namespace DesktopAI
{
    public sealed class ConversationInputFieldFocusProxy : MonoBehaviour, IPointerDownHandler
    {
        private TMP_InputField boundField;

        public void Bind(TMP_InputField field)
        {
            boundField = field;
        }

        public void OnPointerDown(PointerEventData eventData)
        {
            if (boundField == null)
            {
                return;
            }

            boundField.Select();
            boundField.ActivateInputField();
            if (EventSystem.current != null)
            {
                EventSystem.current.SetSelectedGameObject(boundField.gameObject, eventData);
            }
        }
    }
}
