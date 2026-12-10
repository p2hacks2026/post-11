using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactors.Casters;

namespace KomariAR.HandVisual
{
    /// <summary>
    /// 左右ハンドの Near-Far Interactor の遠距離光線（CurveInteractionCaster）を、
    /// 手の向き（Aim Pose）より下方向へ傾けるコンポーネント。
    /// 追跡で毎フレーム上書きされる Aim Pose は直接回さず、その子 Transform を作って castOrigin に差し替える。
    /// </summary>
    [DefaultExecutionOrder(-50)]
    [DisallowMultipleComponent]
    public sealed class HandRayPitchOffset : MonoBehaviour
    {
        public const float DefaultDownwardPitchDegrees = 15f;
        public const string TiltedOriginName = "FarRayCastOrigin";

        [Tooltip("手の向き（Aim Pose）から下方向へ傾ける角度 [度]。正の値で下向き")]
        [SerializeField, Range(-45f, 45f)] float m_DownwardPitchDegrees = DefaultDownwardPitchDegrees;

        [Tooltip("角度を適用する遠距離キャスター。空なら同じ GameObject から取得する")]
        [SerializeField] CurveInteractionCaster m_FarCaster;

        [Tooltip("Aim Pose の子として配置する回転済みキャスト原点。空なら起動時に自動作成する")]
        [SerializeField] Transform m_TiltedOrigin;

        bool m_LoggedApplied;

        public float downwardPitchDegrees
        {
            get => m_DownwardPitchDegrees;
            set
            {
                m_DownwardPitchDegrees = Mathf.Clamp(value, -45f, 45f);
                ApplyPitch();
            }
        }

        void Awake()
        {
            EnsureSetup();
            ApplyPitch();
            LogAppliedOnce();
        }

        void OnEnable()
        {
            EnsureSetup();
            ApplyPitch();
        }

        void OnValidate()
        {
            ApplyPitch();
        }

        public static Transform FindOrCreateTiltedOrigin(Transform baseOrigin)
        {
            if (baseOrigin == null)
                return null;
            if (baseOrigin.name == TiltedOriginName)
                return baseOrigin;

            var existing = baseOrigin.Find(TiltedOriginName);
            if (existing != null)
                return existing;

            var child = new GameObject(TiltedOriginName);
            var tilted = child.transform;
            tilted.SetParent(baseOrigin, false);
            return tilted;
        }

        void EnsureSetup()
        {
            if (m_FarCaster == null)
                m_FarCaster = GetComponent<CurveInteractionCaster>();
            if (m_FarCaster == null)
                return;

            if (m_TiltedOrigin == null)
            {
                var baseOrigin = m_FarCaster.castOrigin != null ? m_FarCaster.castOrigin : m_FarCaster.transform;
                m_TiltedOrigin = FindOrCreateTiltedOrigin(baseOrigin);
            }

            if (m_FarCaster.castOrigin != m_TiltedOrigin)
                m_FarCaster.castOrigin = m_TiltedOrigin;
        }

        void ApplyPitch()
        {
            if (m_TiltedOrigin == null)
                return;

            m_TiltedOrigin.localPosition = Vector3.zero;
            m_TiltedOrigin.localRotation = Quaternion.Euler(m_DownwardPitchDegrees, 0f, 0f);
            m_TiltedOrigin.localScale = Vector3.one;
        }

        void LogAppliedOnce()
        {
            if (m_LoggedApplied || m_TiltedOrigin == null)
                return;

            m_LoggedApplied = true;
            var parentName = m_TiltedOrigin.parent != null ? m_TiltedOrigin.parent.name : "none";
            Debug.Log($"[KomariAR] HandRayPitchOffset: downwardPitch={m_DownwardPitchDegrees:F1}deg (interactor={name}, parent={parentName})");
        }
    }
}
