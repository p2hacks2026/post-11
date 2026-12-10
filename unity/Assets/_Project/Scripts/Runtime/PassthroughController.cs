using System;
using UnityEngine;
#if KOMARI_PICO_SDK
using Unity.XR.PXR;
#endif

namespace KomariAR
{
    /// <summary>
    /// カラーパススルー(現実の映像の上に重ねて表示)をオン/オフする。
    /// カメラ背景を透明にし、PICO のパススルー(Video See-Through)を有効にする。
    /// PICO では同じシーンに PXR_Manager が必要(アプリ復帰時の再有効化は PXR_Manager が行う)。
    /// </summary>
    public class PassthroughController : MonoBehaviour
    {
        [Tooltip("背景を透明にするカメラ。空なら Camera.main を使う")]
        [SerializeField] Camera m_Camera;
        [SerializeField] bool m_EnableOnStart = true;
        [Tooltip("パススルーをオフにしたときの背景色")]
        [SerializeField] Color m_OpaqueBackground = Color.black;

        public bool isPassthroughEnabled { get; private set; }

        /// <summary>パススルー（MR）の有効状態が設定されたときに通知する。</summary>
        public event Action<bool> passthroughChanged;

        void Awake()
        {
            isPassthroughEnabled = m_EnableOnStart;
        }

        void Start()
        {
            SetPassthrough(m_EnableOnStart);
        }

        public void TogglePassthrough() => SetPassthrough(!isPassthroughEnabled);

        public void SetPassthrough(bool enable)
        {
            isPassthroughEnabled = enable;

            var cam = m_Camera != null ? m_Camera : Camera.main;
            if (cam != null)
            {
                // パススルーはアルファ 0 の部分に現実の映像が合成される。
                // オフのときは、シーンにスカイボックスがあればそれを背景にする。
                var useSkybox = !enable && RenderSettings.skybox != null;
                cam.clearFlags = useSkybox ? CameraClearFlags.Skybox : CameraClearFlags.SolidColor;
                cam.backgroundColor = enable ? new Color(0f, 0f, 0f, 0f) : m_OpaqueBackground;
            }

            ApplySeeThrough();
            passthroughChanged?.Invoke(isPassthroughEnabled);
        }

        void ApplySeeThrough()
        {
#if KOMARI_PICO_SDK && !PICO_OPENXR_SDK && UNITY_ANDROID && !UNITY_EDITOR
            PXR_Manager.EnableVideoSeeThrough = isPassthroughEnabled;
#endif
        }
    }
}
