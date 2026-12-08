using System;
using UnityEngine;

namespace Inspire.Consult
{
    public static class ConsultDebugKeyBridge
    {
        private static Func<bool> _wasOpenPressed;
        private static Func<bool> _wasClosePressed;

        public static bool HasProvider => _wasOpenPressed != null && _wasClosePressed != null;

        public static void Register(Func<bool> wasOpenPressed, Func<bool> wasClosePressed)
        {
            _wasOpenPressed = wasOpenPressed;
            _wasClosePressed = wasClosePressed;
        }

        public static bool WasOpenKeyPressedThisFrame()
        {
            return _wasOpenPressed != null && _wasOpenPressed();
        }

        public static bool WasCloseKeyPressedThisFrame()
        {
            return _wasClosePressed != null && _wasClosePressed();
        }
    }

    public sealed class ConsultDebugInput : MonoBehaviour
    {
        [SerializeField] private ConsultController _controller;

        public void BindController(ConsultController controller)
        {
            _controller = controller;
        }

        private void Reset()
        {
            _controller = GetComponent<ConsultController>();
        }

        private void Update()
        {
            if (_controller == null)
            {
                return;
            }

            if (WasOpenPressed())
            {
                _controller.OpenConsult();
            }

            if (WasClosePressed())
            {
                _controller.CloseConsult();
            }
        }

        private static bool WasOpenPressed()
        {
            if (ConsultDebugKeyBridge.HasProvider)
            {
                return ConsultDebugKeyBridge.WasOpenKeyPressedThisFrame();
            }

#if ENABLE_LEGACY_INPUT_MANAGER
            return Input.GetKeyDown(KeyCode.Space);
#else
            return false;
#endif
        }

        private static bool WasClosePressed()
        {
            if (ConsultDebugKeyBridge.HasProvider)
            {
                return ConsultDebugKeyBridge.WasCloseKeyPressedThisFrame();
            }

#if ENABLE_LEGACY_INPUT_MANAGER
            return Input.GetKeyDown(KeyCode.Escape);
#else
            return false;
#endif
        }
    }
}
