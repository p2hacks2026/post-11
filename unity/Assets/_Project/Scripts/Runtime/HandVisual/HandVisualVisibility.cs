using UnityEngine;

namespace KomariAR.HandVisual
{
    /// <summary>
    /// パススルー（MR）の有効状態に合わせて、SagyoHands の手の見た目（Renderer）だけを隠す・出す。
    /// AvatarHandDriver は追跡状態に応じて Renderer.enabled を更新するため、
    /// 競合しない Renderer.forceRenderingOff を切り替えて描画だけを止める。
    /// XR Hands の追跡やグー・つまむの判定には影響しない。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class HandVisualVisibility : MonoBehaviour
    {
        [Tooltip("MR / VR の状態を持つ PassthroughController。空ならシーンから自動で探す")]
        [SerializeField] PassthroughController m_Passthrough;

        Renderer[] m_Renderers;
        PassthroughController m_SubscribedController;
        bool m_HasApplied;
        bool m_LastHidden;

        void Awake()
        {
            m_Renderers = GetComponentsInChildren<Renderer>(true);
        }

        void OnEnable()
        {
            EnsureSubscribed();
            SyncFromPassthrough();
        }

        void OnDisable()
        {
            Unsubscribe();
            // コンポーネント自体が無効化されたときは描画強制オフを戻す。
            SetRenderersHidden(false);
            m_HasApplied = false;
        }

        void Update()
        {
            if (m_SubscribedController == null)
                EnsureSubscribed();
            SyncFromPassthrough();
        }

        void EnsureSubscribed()
        {
            if (m_Passthrough == null)
                m_Passthrough = FindFirstObjectByType<PassthroughController>(FindObjectsInactive.Include);

            if (m_Passthrough == m_SubscribedController)
                return;

            Unsubscribe();
            m_SubscribedController = m_Passthrough;
            if (m_SubscribedController != null)
                m_SubscribedController.passthroughChanged += OnPassthroughChanged;
        }

        void Unsubscribe()
        {
            if (m_SubscribedController != null)
            {
                m_SubscribedController.passthroughChanged -= OnPassthroughChanged;
                m_SubscribedController = null;
            }
        }

        void OnPassthroughChanged(bool isPassthroughEnabled)
        {
            ApplyVisibility(isPassthroughEnabled);
        }

        void SyncFromPassthrough()
        {
            if (m_Passthrough == null)
                return;

            var shouldHide = m_Passthrough.isPassthroughEnabled;
            if (!m_HasApplied || m_LastHidden != shouldHide)
                ApplyVisibility(shouldHide);
        }

        void ApplyVisibility(bool hide)
        {
            if (m_HasApplied && m_LastHidden == hide)
                return;

            m_HasApplied = true;
            m_LastHidden = hide;
            SetRenderersHidden(hide);

            var count = m_Renderers != null ? m_Renderers.Length : 0;
            Debug.Log($"[KomariAR] HandVisualVisibility: visible={!hide} (passthrough={hide}, renderers={count})");
        }

        void SetRenderersHidden(bool hide)
        {
            if (m_Renderers == null)
                return;

            for (var i = 0; i < m_Renderers.Length; i++)
            {
                var renderer = m_Renderers[i];
                if (renderer != null)
                    renderer.forceRenderingOff = hide;
            }
        }
    }
}
