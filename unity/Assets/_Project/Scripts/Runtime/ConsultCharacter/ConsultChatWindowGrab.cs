using KomariAR.FistGrab;
using Nspire.Chat;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace KomariAR.ConsultCharacter
{
    /// <summary>
    /// キャラのチャット窓を、開いている間だけほかの窓と同じようにつかむ・投げることができるようにする。
    /// 閉じている窓は見えないので、当たり判定を残さず（光線を止めない）、投げた途中の動きも止める。
    /// </summary>
    public sealed class ConsultChatWindowGrab : MonoBehaviour
    {
        [SerializeField] NspireChatWindow m_Window = null;
        [SerializeField] XRGrabInteractable m_Grab = null;
        [SerializeField] Collider m_Collider = null;
        [SerializeField] WindowThrow m_Throw = null;

        void OnEnable()
        {
            if (m_Window == null)
                return;
            m_Window.openChanged += SetGrabbable;
            SetGrabbable(m_Window.IsOpen);
        }

        void OnDisable()
        {
            if (m_Window != null)
                m_Window.openChanged -= SetGrabbable;
        }

        void SetGrabbable(bool open)
        {
            // つかんでいる途中で閉じたら、XRI がつかみを取り消す（WindowThrow は取り消しでは投げない）。
            if (m_Grab != null)
                m_Grab.enabled = open;
            if (m_Collider != null)
                m_Collider.enabled = open;
            if (m_Throw != null)
                m_Throw.enabled = open;
        }
    }
}
