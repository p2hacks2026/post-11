using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace KomariAR.FistGrab
{
    /// <summary>
    /// 投げて割れたときに消さずに隠し、設定から正面へ出し直せる窓（相談の窓）に付ける部品。
    /// GameObject を SetActive(false) にすると窓のスクリプト（独り言の記録など）まで止まるため、
    /// 見た目（Canvas）・当たり判定・つかみだけを無効にして隠す。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class RecallableWindow : MonoBehaviour
    {
        [Header("出し直すときの配置")]
        [Tooltip("配置の基準になる頭（カメラ）。空なら Camera.main を使う")]
        [SerializeField] Transform m_Head = null;
        [Tooltip("頭から窓までの水平距離 [m]")]
        [SerializeField, Min(0.2f)] float m_ShowDistance = 0.8f;
        [Tooltip("目線からの高さのずれ [m]。マイナスで目線より少し下")]
        [SerializeField] float m_ShowHeightOffset = -0.1f;

        /// <summary>窓を隠す（割れたときに WindowShatter から呼ばれる）。</summary>
        public void Hide()
        {
            // 相談の途中で割れたときは相談を閉じる（見えないまま音を PC へ送り続けないように）。
            var consult = FindActiveConsult();
            if (consult != null)
                consult.CloseConsult();

            SetVisible(false);
            Debug.Log($"[KomariAR] RecallableWindow 隠した: window={gameObject.name}");
        }

        /// <summary>頭の正面へ置き直して表示する（設定の「表示」ページや相談を開くときに呼ばれる）。</summary>
        public void ShowInFront()
        {
            // 相談中に隠れているのは、キャラクターで相談を見せている間だけ（割れたときは相談を閉じる）。
            // 同じ会話が2か所に出ないよう、相談が終わって窓が戻るまでは出し直さない。
            if (FindActiveConsult() != null)
            {
                Debug.Log($"[KomariAR] RecallableWindow 相談中なので出し直さない: window={gameObject.name}");
                return;
            }

            PlaceInFrontOfHead();
            SetVisible(true);
            Debug.Log($"[KomariAR] RecallableWindow 出し直した: window={gameObject.name}");
        }

        /// <summary>見た目が出ているか。</summary>
        public bool IsVisible
        {
            get
            {
                var canvas = GetComponentInChildren<Canvas>(true);
                return canvas != null && canvas.enabled;
            }
        }

        /// <summary>
        /// 相談は続けたまま、見た目・当たり判定・つかみだけを切り替える。
        /// 相談をキャラクターで見せている間、同じ会話が2か所に出ないように元の窓を隠すのに使う。
        /// </summary>
        public void SetVisibleKeepingConsult(bool visible) => SetVisible(visible);

        /// <summary>この窓の相談が進んでいれば、その相談。していなければ null。</summary>
        Inspire.Consult.ConsultController FindActiveConsult()
        {
            var consult = GetComponentInChildren<Inspire.Consult.ConsultController>(true);
            return consult != null && consult.CurrentState != Inspire.Consult.Core.ConsultState.Idle ? consult : null;
        }

        void SetVisible(bool visible)
        {
            foreach (var canvas in GetComponentsInChildren<Canvas>(true))
                canvas.enabled = visible;
            foreach (var hitCollider in GetComponentsInChildren<Collider>(true))
                hitCollider.enabled = visible;

            var grab = GetComponent<XRGrabInteractable>();
            if (grab != null)
                grab.enabled = visible;

            // 割れた状態を戻し、次にまた投げて割れるようにする。
            var shatter = GetComponent<WindowShatter>();
            if (visible && shatter != null)
                shatter.ResetShattered();
        }

        void PlaceInFrontOfHead()
        {
            if (m_Head == null && Camera.main != null)
                m_Head = Camera.main.transform;
            if (m_Head == null)
                return;

            // 上下の視線に引きずられないよう水平方向の正面だけを使う。
            var flatForward = Vector3.ProjectOnPlane(m_Head.forward, Vector3.up);
            if (flatForward.sqrMagnitude < 1e-6f)
                flatForward = Vector3.forward;
            flatForward.Normalize();

            var position = m_Head.position + flatForward * m_ShowDistance + Vector3.up * m_ShowHeightOffset;
            // World Space Canvas は +Z が奥。読める向きにするには「頭→窓」方向を forward にする。
            transform.SetPositionAndRotation(position, Quaternion.LookRotation(flatForward, Vector3.up));
        }
    }
}
