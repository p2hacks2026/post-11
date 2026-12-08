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
    ///
    /// 全面のパススルーがオフでも、手元の窓(DeskPassthrough)が出ている間はパススルーの映像を有効にしておく。
    /// そのときカメラの背景はスカイボックスのままで、窓の面だけがアルファ 0 になって現実が見える。
    /// </summary>
    public class PassthroughController : MonoBehaviour
    {
        [Tooltip("背景を透明にするカメラ。空なら Camera.main を使う")]
        [SerializeField] Camera m_Camera;
        [SerializeField] bool m_EnableOnStart = true;
        [Tooltip("パススルーをオフにしたときの背景色")]
        [SerializeField] Color m_OpaqueBackground = Color.black;

        bool m_SeeThrough;

        public bool isPassthroughEnabled { get; private set; }

        void Start()
        {
            SetPassthrough(m_EnableOnStart);
        }

        void Update()
        {
            // 手元の窓の出し入れに合わせる。
            if (m_SeeThrough != WantsSeeThrough())
                ApplySeeThrough();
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
        }

        bool WantsSeeThrough() => isPassthroughEnabled || DeskPassthrough.activeCount > 0;

        void ApplySeeThrough()
        {
            m_SeeThrough = WantsSeeThrough();
#if KOMARI_PICO_SDK && !PICO_OPENXR_SDK && UNITY_ANDROID && !UNITY_EDITOR
            PXR_Manager.EnableVideoSeeThrough = m_SeeThrough;
#endif
        }
    }
}
