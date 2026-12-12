using Unity.Collections;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace KomariAR
{
    /// <summary>
    /// Mac のディスプレイ 1 枚を RawImage に映し、つまんだ位置を Mac のクリック / ドラッグとして送る。
    /// 映像は Y 面と UV 面の 2 枚のテクスチャで受け取り、シェーダー(KomariAR/MacDisplay)で RGB にする。
    /// 生成と破棄は MacLink が行う。
    /// </summary>
    [RequireComponent(typeof(RawImage))]
    public class MacDisplaySurface : MonoBehaviour,
        IPointerDownHandler, IPointerUpHandler, IDragHandler, IInitializePotentialDragHandler
    {
        const int k_ActionDown = 1;
        const int k_ActionUp = 2;
        const int k_ActionDrag = 3;

        static readonly int k_UVTex = Shader.PropertyToID("_UVTex");

        [Header("参照(プレハブ内で設定済み)")]
        [SerializeField] FloatingWindow m_Window;
        [SerializeField] RectTransform m_CanvasRect;
        [SerializeField] BoxCollider m_GrabCollider;

        [Header("レイアウト(プレハブを作ったときの値)")]
        [Tooltip("キャンバスの高さのうち、映像以外(タイトルバーと枠)が占める分 [キャンバス単位]")]
        [SerializeField] float m_ChromeHeight = 84f;
        [Tooltip("掴める帯(タイトルバー)の高さ [キャンバス単位]")]
        [SerializeField] float m_GripHeight = 78f;

        RawImage m_Image;
        Material m_Material;
        Texture2D m_Luma;
        Texture2D m_Chroma;
        MacLink m_Link;

        bool m_Pressed;
        int m_PointerId;
        Vector2 m_LastPoint;

#if UNITY_ANDROID && !UNITY_EDITOR
        AndroidJavaObject m_Decoder;
        AndroidJavaObject m_BufferObject;
        NativeArray<byte> m_Buffer;
#endif

        public int displayId { get; private set; }
        public string displayName { get; private set; } = string.Empty;
        public bool isVirtual { get; private set; }
        public FloatingWindow window => m_Window;

        void Awake()
        {
            m_Image = GetComponent<RawImage>();
            m_Image.raycastTarget = true;
            // 映像は上の行から届くので、上下を反転して表示する。
            m_Image.uvRect = new Rect(0f, 1f, 1f, -1f);
            // UV 面はウィンドウごとに違うので、マテリアルを複製して持つ。
            m_Material = new Material(m_Image.material);
            m_Image.material = m_Material;
            CreateTextures(2, 2);
        }

        public void Initialize(MacLink link, MacLink.DisplayInfo info, AndroidJavaObject decoder)
        {
            m_Link = link;
            displayId = info.id;
            displayName = info.name ?? string.Empty;
            isVirtual = info.isVirtual;
            m_Window.title = info.name;
            m_Window.closed.AddListener(OnWindowClosed);
            if (info.w > 0 && info.h > 0)
                ApplyAspect(info.w, info.h);
#if UNITY_ANDROID && !UNITY_EDITOR
            m_Decoder = decoder;
#endif
        }

        void Update()
        {
            // 両手での拡大縮小が始まったら、押していたクリックは離す。
            if (m_Pressed && WindowGrab.WindowOwnerScaleTransformer.isScaling)
                Release();

#if UNITY_ANDROID && !UNITY_EDITOR
            if (m_Decoder == null)
                return;

            var result = m_Decoder.Call<int>("consume");
            if (result == 0)
                return;

            if (result == 2)
            {
                var width = m_Decoder.Call<int>("getFrameWidth");
                var height = m_Decoder.Call<int>("getFrameHeight");
                m_BufferObject?.Dispose();
                m_BufferObject = m_Decoder.Call<AndroidJavaObject>("getBuffer");
                m_Buffer = AndroidJNI.GetDirectByteBuffer(m_BufferObject.GetRawObject());
                CreateTextures(width, height);
                ApplyAspect(width, height);
            }

            if (!m_Buffer.IsCreated)
                return;

            var lumaSize = m_Luma.width * m_Luma.height;
            m_Luma.SetPixelData(m_Buffer, 0, 0);
            m_Luma.Apply(false);
            m_Chroma.SetPixelData(m_Buffer, 0, lumaSize);
            m_Chroma.Apply(false);
#endif
        }

        /// <summary>
        /// 画面の読み取り(ScreenContextUploader)用に、最新のフレームを NV12(Y 面の後に UV 面)のまま複製する。
        /// まだ映像が届いていなければ false。
        /// </summary>
        public bool TryCopyFrame(out byte[] nv12, out int width, out int height)
        {
            nv12 = null;
            width = 0;
            height = 0;
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!m_Buffer.IsCreated || m_Luma == null || m_Luma.width < 2 || m_Luma.height < 2)
                return false;

            width = m_Luma.width;
            height = m_Luma.height;
            var length = width * height + m_Chroma.width * m_Chroma.height * 2;
            if (m_Buffer.Length < length)
                return false;

            nv12 = new byte[length];
            NativeArray<byte>.Copy(m_Buffer, nv12, length);
            return true;
#else
            return false;
#endif
        }

        void OnDestroy()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            m_BufferObject?.Dispose();
            m_Decoder?.Dispose();
            m_Decoder = null;
#endif
            if (m_Luma != null)
                Destroy(m_Luma);
            if (m_Chroma != null)
                Destroy(m_Chroma);
            if (m_Material != null)
                Destroy(m_Material);
        }

        void OnDisable()
        {
            if (m_Pressed)
                Release();
        }

        void OnWindowClosed()
        {
            if (m_Pressed)
                Release();
            if (m_Link != null)
                m_Link.OnWindowClosed(this);
        }

        // ------------------------------------------------------------------
        // 表示
        // ------------------------------------------------------------------

        void CreateTextures(int width, int height)
        {
            if (m_Luma != null)
                Destroy(m_Luma);
            if (m_Chroma != null)
                Destroy(m_Chroma);

            m_Luma = new Texture2D(width, height, TextureFormat.R8, false, true)
            {
                name = "MacDisplay Y",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
            };
            m_Chroma = new Texture2D(width / 2, height / 2, TextureFormat.RG16, false, true)
            {
                name = "MacDisplay UV",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
            };

            // 映像が届くまでは黒(Y = 16, UV = 128)。
            var luma = m_Luma.GetRawTextureData<byte>();
            for (var i = 0; i < luma.Length; i++)
                luma[i] = 16;
            m_Luma.Apply(false);
            var chroma = m_Chroma.GetRawTextureData<byte>();
            for (var i = 0; i < chroma.Length; i++)
                chroma[i] = 128;
            m_Chroma.Apply(false);

            m_Image.texture = m_Luma;
            m_Material.SetTexture(k_UVTex, m_Chroma);
        }

        /// <summary>ウィンドウの横幅はそのままに、映像の縦横比に合わせて高さを変える。</summary>
        void ApplyAspect(int width, int height)
        {
            if (m_CanvasRect == null || width <= 0 || height <= 0)
                return;

            var size = m_CanvasRect.sizeDelta;
            var imageWidth = ((RectTransform)transform).rect.width;
            size.y = Mathf.Round(imageWidth * height / width) + m_ChromeHeight;
            m_CanvasRect.sizeDelta = size;

            // 掴めるのは上のタイトルバーの帯だけ(映像の上でのピンチは Mac のクリックにする)。
            if (m_GrabCollider != null)
            {
                var scale = m_CanvasRect.localScale.x;
                m_GrabCollider.size = new Vector3(size.x * scale, m_GripHeight * scale, m_GrabCollider.size.z);
                m_GrabCollider.center = new Vector3(0f, (size.y - m_GripHeight) * 0.5f * scale, m_GrabCollider.center.z);
            }
        }

        // ------------------------------------------------------------------
        // ポインタ → Mac のマウス
        // ------------------------------------------------------------------

        public void OnInitializePotentialDrag(PointerEventData eventData)
        {
            eventData.useDragThreshold = false;
        }

        public void OnPointerDown(PointerEventData eventData)
        {
            if (m_Pressed || WindowGrab.WindowOwnerScaleTransformer.isScaling || m_Link == null || !m_Link.handClicks)
                return;
            if (!TryGetPoint(eventData, out var point))
                return;

            m_Pressed = true;
            m_PointerId = eventData.pointerId;
            m_LastPoint = point;
            m_Link.SendPointer(displayId, k_ActionDown, point.x, point.y);
        }

        public void OnDrag(PointerEventData eventData)
        {
            if (!m_Pressed || eventData.pointerId != m_PointerId)
                return;
            if (!TryGetPoint(eventData, out var point))
                return;

            m_LastPoint = point;
            m_Link.SendPointer(displayId, k_ActionDrag, point.x, point.y);
        }

        public void OnPointerUp(PointerEventData eventData)
        {
            if (m_Pressed && eventData.pointerId == m_PointerId)
                Release();
        }

        void Release()
        {
            m_Pressed = false;
            if (m_Link != null)
                m_Link.SendPointer(displayId, k_ActionUp, m_LastPoint.x, m_LastPoint.y);
        }

        /// <summary>ポインタの位置を、画面の左上を (0, 0)、右下を (1, 1) とした値にする。</summary>
        bool TryGetPoint(PointerEventData eventData, out Vector2 point)
        {
            var rect = (RectTransform)transform;
            Vector2 local;

            var hit = eventData.pointerCurrentRaycast;
            if (hit.gameObject == gameObject)
            {
                local = rect.InverseTransformPoint(hit.worldPosition);
            }
            else if (hit.gameObject != null ||
                     !RectTransformUtility.ScreenPointToLocalPointInRectangle(rect, eventData.position, eventData.pressEventCamera, out local))
            {
                point = default;
                return false;
            }

            var area = rect.rect;
            point = new Vector2(
                Mathf.Clamp01((local.x - area.xMin) / area.width),
                Mathf.Clamp01((area.yMax - local.y) / area.height));
            return true;
        }
    }
}
