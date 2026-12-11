using Nspire.Character;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

namespace KomariAR.ConsultCharacter
{
    /// <summary>
    /// 手がキャラのすぐ近くにある間（つまんでいる間も）、その手の遠くを指す光線を止める。
    /// キャラをつまんだときに、光線の先の窓をつかんだり押したりしないようにする。
    /// 近くを押す操作（チャット窓の × など）はそのまま使える。
    /// </summary>
    public sealed class CharacterTouchRayGuard : MonoBehaviour
    {
        [SerializeField] NspireTouch m_Touch = null;
        [SerializeField] NearFarInteractor m_LeftInteractor = null;
        [SerializeField] NearFarInteractor m_RightInteractor = null;

        bool m_LeftBlocked;
        bool m_RightBlocked;

        void Update()
        {
            Apply(NspireHandSide.Left, m_LeftInteractor, ref m_LeftBlocked);
            Apply(NspireHandSide.Right, m_RightInteractor, ref m_RightBlocked);
        }

        void OnDisable()
        {
            Unblock(m_LeftInteractor, ref m_LeftBlocked);
            Unblock(m_RightInteractor, ref m_RightBlocked);
        }

        void Apply(NspireHandSide side, NearFarInteractor interactor, ref bool blocked)
        {
            if (interactor == null)
                return;

            // IsHandNear はキャラが隠れている間は false を返す。
            var near = m_Touch != null && m_Touch.IsHandNear(side);
            if (near && !blocked && interactor.enableFarCasting)
            {
                interactor.enableFarCasting = false;
                blocked = true;
            }
            else if (!near)
            {
                Unblock(interactor, ref blocked);
            }
        }

        /// <summary>自分で止めた光線だけを戻す（もともと止まっていたものは触らない）。</summary>
        static void Unblock(NearFarInteractor interactor, ref bool blocked)
        {
            if (blocked && interactor != null)
                interactor.enableFarCasting = true;
            blocked = false;
        }
    }
}
