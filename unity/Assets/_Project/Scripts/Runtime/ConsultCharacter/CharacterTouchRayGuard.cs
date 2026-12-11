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
        /// <summary>片手ぶんの状態。光線のオン・オフはリグの「つつき」の検出も切り替えるので、その希望を覚えておく。</summary>
        struct HandState
        {
            public bool blocked;
            public bool wantedFarCasting;
        }

        [SerializeField] NspireTouch m_Touch = null;
        [SerializeField] NearFarInteractor m_LeftInteractor = null;
        [SerializeField] NearFarInteractor m_RightInteractor = null;

        HandState m_Left;
        HandState m_Right;

        void Update()
        {
            Apply(NspireHandSide.Left, m_LeftInteractor, ref m_Left);
            Apply(NspireHandSide.Right, m_RightInteractor, ref m_Right);
        }

        void OnDisable()
        {
            Unblock(m_LeftInteractor, ref m_Left);
            Unblock(m_RightInteractor, ref m_Right);
        }

        void Apply(NspireHandSide side, NearFarInteractor interactor, ref HandState hand)
        {
            if (interactor == null)
                return;

            // IsHandNear はキャラが隠れている間は false を返す。
            var near = m_Touch != null && m_Touch.IsHandNear(side);
            if (!hand.blocked)
            {
                // 光線で押している・つかんでいる途中に止めると「離した」が届かず押しっぱなしになるので、終わるまで待つ。
                if (near && !IsInteracting(interactor))
                {
                    hand.wantedFarCasting = interactor.enableFarCasting;
                    hand.blocked = true;
                    interactor.enableFarCasting = false;
                }
                return;
            }

            // 止めている間に、ほかの部品（つつきの終わり）が光線を戻したら、その希望を覚えて止め直す。
            // つつきの始まり（オフにする）は止めている間は見分けられないので、離れたときに光線が出ることがある。
            if (interactor.enableFarCasting)
            {
                hand.wantedFarCasting = true;
                interactor.enableFarCasting = false;
            }
            if (!near)
                Unblock(interactor, ref hand);
        }

        /// <summary>自分で止めた光線だけを、止める前（またはその後に希望された）状態に戻す。</summary>
        static void Unblock(NearFarInteractor interactor, ref HandState hand)
        {
            if (hand.blocked && interactor != null)
                interactor.enableFarCasting = hand.wantedFarCasting;
            hand.blocked = false;
        }

        /// <summary>その手が何かをつかんでいるか、光線で UI を押している途中か。</summary>
        static bool IsInteracting(NearFarInteractor interactor) =>
            interactor.hasSelection || (interactor.TryGetUIModel(out var model) && model.select);
    }
}
