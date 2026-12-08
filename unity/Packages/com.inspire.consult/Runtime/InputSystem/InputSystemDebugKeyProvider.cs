using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Scripting;

namespace Inspire.Consult.InputSystemBridge
{
    [Preserve]
    internal static class InputSystemDebugKeyProvider
    {
        [Preserve]
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Register()
        {
            ConsultDebugKeyBridge.Register(
                wasOpenPressed: () => Keyboard.current != null && Keyboard.current.spaceKey.wasPressedThisFrame,
                wasClosePressed: () => Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame);
        }
    }
}
