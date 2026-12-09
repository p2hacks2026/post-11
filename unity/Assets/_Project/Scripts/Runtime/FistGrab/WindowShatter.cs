using UnityEngine;
using UnityEngine.UI;

namespace KomariAR.FistGrab
{
    /// <summary>
    /// 投げた窓が床に当たったときに、破片を散らして FloatingWindow.Close() で閉じるコンポーネント。
    /// 閉じるボタン（CloseButton）が無い、または非表示の窓は割らずに床の上で止める。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class WindowShatter : MonoBehaviour
    {
        [Header("参照（ビルダーで設定済み）")]
        [SerializeField] FloatingWindow m_Window = null;
        [SerializeField] RectTransform m_CanvasRect = null;
        [Tooltip("タイトルバーの閉じるボタン。非表示の窓（相談の窓・Mac 操作パネル等）は割らない")]
        [SerializeField] GameObject m_CloseButton = null;
        [Tooltip("破片用の半透明マテリアルアセット（実行時に Shader.Find を使わない）")]
        [SerializeField] Material m_ShardMaterial = null;

        [Header("割れる設定")]
        // 実行時の可否（canShatter）は m_CanShatter に加えて m_CloseButton.activeSelf も必ず見る。
        // そのため CreateWindowShell 後に閉じるボタンを隠す ConsultWindow.prefab は、
        // シリアライズ上の m_CanShatter が true でも実行時は割れない。
        [Tooltip("オフにすると、この窓は床に投げても割れずに止まる（実際の可否は CloseButton の表示状態も合わせて判定する）")]
        [SerializeField] bool m_CanShatter = true;
        [Tooltip("横方向の分割数（既定 5 × 4 = 20 個の破片）")]
        [SerializeField, Range(2, 8)] int m_Columns = 5;
        [Tooltip("縦方向の分割数（既定 5 × 4 = 20 個の破片）")]
        [SerializeField, Range(2, 8)] int m_Rows = 4;
        [Tooltip("破片が透明になって消えるまでの時間 [秒]")]
        [SerializeField, Min(0.1f)] float m_FadeDuration = 1.2f;

        [Header("破片の色（窓の Image が見つからないときの既定値）")]
        [SerializeField] Color m_BodyFallbackColor = new Color(0.09f, 0.10f, 0.13f, 0.94f);
        [SerializeField] Color m_TitleBarFallbackColor = new Color(0.17f, 0.19f, 0.24f, 1f);
        [SerializeField] Color m_FrameFallbackColor = new Color(0.55f, 0.80f, 1f, 0.85f);

        bool m_HasShattered;

        /// <summary>
        /// この窓が床衝突時に割れてよいかどうか。
        /// 閉じるボタンがある（表示されている）窓だけを割る。
        /// </summary>
        public bool canShatter =>
            m_CanShatter && !m_HasShattered && m_CloseButton != null && m_CloseButton.activeSelf;

        /// <summary>割れない理由をログ出力用に返す。</summary>
        public string GetCannotShatterReason()
        {
            if (m_HasShattered)
                return "既に割れ済み";
            if (!m_CanShatter)
                return "割れない窓設定";
            if (m_CloseButton == null)
                return "閉じるボタンがない(未設定)";
            if (!m_CloseButton.activeSelf)
                return "閉じるボタンがない(非表示)";
            return "なし";
        }

        void Awake()
        {
            if (m_Window == null)
                m_Window = GetComponent<FloatingWindow>();
            if (m_CanvasRect == null)
            {
                var canvas = GetComponentInChildren<Canvas>(true);
                if (canvas != null)
                    m_CanvasRect = canvas.transform as RectTransform;
            }
            if (m_CloseButton == null)
            {
                var closeTransform = FindDescendant(transform, "CloseButton");
                if (closeTransform != null)
                    m_CloseButton = closeTransform.gameObject;
            }
        }

        /// <summary>
        /// 窓を破片に割って散らし、既存の閉じる処理（FloatingWindow.Close）で閉じる。
        /// </summary>
        public void Shatter(Vector3 impactVelocity, float floorY)
        {
            if (!canShatter || m_HasShattered)
                return;
            m_HasShattered = true;

            SpawnShatterEffect(impactVelocity, floorY);

            if (m_Window != null)
                m_Window.Close();
            else
                Destroy(gameObject);
        }

        void SpawnShatterEffect(Vector3 impactVelocity, float floorY)
        {
            if (m_ShardMaterial == null)
            {
                Debug.LogWarning("[KomariAR] WindowShatter: 破片用マテリアルが未設定のため破片演出を省略します。", this);
                return;
            }

            var width = 0.4f;
            var height = 0.3f;
            var center = transform.position;
            var rotation = transform.rotation;

            if (m_CanvasRect != null)
            {
                var scale = m_CanvasRect.lossyScale;
                width = Mathf.Max(0.05f, m_CanvasRect.rect.width * Mathf.Abs(scale.x));
                height = Mathf.Max(0.05f, m_CanvasRect.rect.height * Mathf.Abs(scale.y));
                center = m_CanvasRect.position;
                rotation = m_CanvasRect.rotation;
            }

            var bodyColor = ReadGraphicColor("Body", m_BodyFallbackColor);
            var titleBarColor = ReadGraphicColor("TitleBar", m_TitleBarFallbackColor);
            var frameColor = ReadGraphicColor("Frame", m_FrameFallbackColor);

            var effectGo = new GameObject("WindowShatterEffect");
            var effect = effectGo.AddComponent<WindowShatterEffect>();
            effect.Initialize(
                m_ShardMaterial,
                center,
                rotation,
                width,
                height,
                bodyColor,
                titleBarColor,
                frameColor,
                impactVelocity,
                floorY,
                m_Columns,
                m_Rows,
                m_FadeDuration);
        }

        Color ReadGraphicColor(string childName, Color fallback)
        {
            var target = FindDescendant(transform, childName);
            if (target == null)
                return fallback;
            var graphic = target.GetComponent<Graphic>();
            return graphic != null ? graphic.color : fallback;
        }

        static Transform FindDescendant(Transform root, string name)
        {
            foreach (var child in root.GetComponentsInChildren<Transform>(true))
            {
                if (child.name == name)
                    return child;
            }
            return null;
        }
    }
}
