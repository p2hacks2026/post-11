using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

namespace KomariAR.FistGrab
{
    /// <summary>
    /// 遠くの窓を、中身（ボタンやブラウザの画面など、光線を受ける UI）の上からでもグーでつかめるようにする。
    /// XRI の Near-Far Interactor は、光線が UI に当たっていると、窓の当たり判定（UI の 2 mm 奥）より UI を優先して
    /// 窓を選ばない。そこで、グーを握り始めたフレームに XRI が何も選ばず、光線が窓の UI に当たっていれば、その窓を選ぶ。
    /// 選ぶと XRI は光線の当たった点をつかむ点にし（遠くのつかみ）、以後はふつうのつかみと同じに動く。
    /// ピンチでボタンを押す操作には触れない。Interactor が止まっている間（丸いメニュー、ペンを持っている間）は何もしない。
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(NearFarInteractor))]
    public sealed class FarWindowGrabAssist : MonoBehaviour
    {
        [SerializeField] NearFarInteractor m_Interactor;
        [SerializeField] FistGrabInput m_FistInput;

        void Awake()
        {
            if (m_Interactor == null)
                m_Interactor = GetComponent<NearFarInteractor>();
            if (m_FistInput == null)
                m_FistInput = GetComponent<FistGrabInput>();
        }

        // XRI は Update で選択を決めるので、そのあとの LateUpdate で、XRI が何も選ばなかったときだけ補う。
        void LateUpdate()
        {
            if (m_Interactor == null || m_FistInput == null)
                return;
            if (!m_Interactor.isActiveAndEnabled || m_Interactor.hasSelection)
                return;
            if (!m_FistInput.ReadWasPerformedThisFrame())
                return;
            if (!m_Interactor.TryGetCurrentUIRaycastResult(out var uiHit) || uiHit.gameObject == null)
                return;

            var window = uiHit.gameObject.GetComponentInParent<XRGrabInteractable>();
            if (window == null || !window.isActiveAndEnabled)
                return;

            // 古い型の多重定義（非推奨）を避けるため、インターフェースとして渡す。
            var interactor = (IXRSelectInteractor)m_Interactor;
            var interactable = (IXRSelectInteractable)window;
            var manager = m_Interactor.interactionManager;
            if (manager == null || !m_Interactor.CanSelect(interactable) || !window.IsSelectableBy(interactor))
                return;

            manager.SelectEnter(interactor, interactable);
            if (m_Interactor.IsSelecting(interactable))
            {
                Debug.Log(
                    $"[KomariAR] FarWindowGrab 中身の上からつかんだ: hand={m_FistInput.handedness} window={window.name} distance={uiHit.distance:F2}m");
            }
        }
    }
}
