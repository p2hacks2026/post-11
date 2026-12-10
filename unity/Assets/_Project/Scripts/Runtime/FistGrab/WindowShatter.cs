using KomariAR.Settings;
using UnityEngine;
using UnityEngine.UI;

namespace KomariAR.FistGrab
{
    /// <summary>
    /// 投げた窓が床に当たった、または頭から 1.5 m の外へ出たときに、破片を散らして窓を閉じるコンポーネント。
    /// 閉じ方は窓の種類で変える（相談の窓は隠す、ふつうの窓と Mac の画面は FloatingWindow.Close()、設定は SettingsMenu.Close()）。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class WindowShatter : MonoBehaviour
    {
        [Header("参照（ビルダーで設定済み）")]
        [SerializeField] FloatingWindow m_Window = null;
        [SerializeField] RectTransform m_CanvasRect = null;
        [Tooltip("破片用の半透明マテリアルアセット（実行時に Shader.Find を使わない）")]
        [SerializeField] Material m_ShardMaterial = null;

        [Header("割れる設定")]
        [Tooltip("オフにすると、この窓は投げても割れずに止まる")]
        [SerializeField] bool m_CanShatter = true;
        [Tooltip("窓の一番低い縁が床からこの高さ [m] 以内なら、床に当たった点から割れる（それ以外は窓の中心から）")]
        [SerializeField, Min(0f)] float m_FloorImpactHeight = 0.15f;

        [Header("破片の色（窓の Image が見つからないときの既定値）")]
        [SerializeField] Color m_BodyFallbackColor = new Color(0.09f, 0.10f, 0.13f, 0.94f);
        [SerializeField] Color m_TitleBarFallbackColor = new Color(0.17f, 0.19f, 0.24f, 1f);
        [SerializeField] Color m_FrameFallbackColor = new Color(0.55f, 0.80f, 1f, 0.85f);

        bool m_HasShattered;

        /// <summary>この窓が投げられたときに割れてよいかどうか（閉じるボタンの有無は見ない）。</summary>
        public bool canShatter => m_CanShatter && !m_HasShattered;

        /// <summary>割れない理由をログ出力用に返す。</summary>
        public string GetCannotShatterReason()
        {
            if (m_HasShattered)
                return "既に割れ済み";
            if (!m_CanShatter)
                return "割れない窓設定";
            return "なし";
        }

        /// <summary>隠した窓を出し直したときに、また割れるよう状態を戻す。</summary>
        public void ResetShattered()
        {
            m_HasShattered = false;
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
        }

        void OnEnable()
        {
            // 設定の窓は閉じると SetActive(false) になり、開き直すと OnEnable が呼ばれる。そのときにまた割れるよう戻す。
            m_HasShattered = false;
        }

        /// <summary>
        /// 窓を破片に割って散らし、窓の種類に合った方法で閉じる。
        /// 破片は落ちずに外へ散って消える演出なので、impactVelocity は使わない（呼び出し側との互換のために残している）。
        /// </summary>
        public void Shatter(Vector3 impactVelocity, float floorY)
        {
            if (!canShatter)
                return;
            m_HasShattered = true;

            SpawnShatterEffect(floorY);
            var closedBy = CloseAfterShatter();
            Debug.Log($"[KomariAR] WindowShatter 割れた: window={gameObject.name} closedBy={closedBy}");
        }

        /// <summary>窓の種類に合った方法で閉じ、使った方法の名前を返す（ログ用）。</summary>
        string CloseAfterShatter()
        {
            // 相談の窓: 消さずに隠す（設定の「表示」ページから出し直せる）。FloatingWindow も持つので先に見る。
            var recallable = GetComponent<RecallableWindow>();
            if (recallable != null)
            {
                recallable.Hide();
                return "RecallableWindow.Hide";
            }

            // ブラウザ・テキストの窓と Mac の画面: 閉じるボタンと同じ経路。
            // Mac の画面は closed → MacDisplaySurface.OnWindowClosed → MacLink.OnWindowClosed に届く。
            if (m_Window != null)
            {
                m_Window.Close();
                return "FloatingWindow.Close";
            }

            // 設定の窓: 閉じるだけ（手首の輪からまた開ける）。
            var settingsMenu = GetComponentInParent<SettingsMenu>(true);
            if (settingsMenu != null)
            {
                settingsMenu.Close();
                return "SettingsMenu.Close";
            }

            Destroy(gameObject);
            return "Destroy";
        }

        void SpawnShatterEffect(float floorY)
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

            var impactPoint = ComputeImpactPoint(center, rotation, width, height, floorY, out var fromFloor);
            // 設定の窓は本体の画像が "Background" という名前なので、"Body" がなければそちらを使う。
            var bodyColor = ReadGraphicColor("Body", ReadGraphicColor("Background", m_BodyFallbackColor));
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
                impactPoint,
                bodyColor,
                titleBarColor,
                ReadTitleBarRatio(),
                frameColor);
            Debug.Log(
                $"[KomariAR] WindowShatter 破片: window={gameObject.name} impact={(fromFloor ? "床" : "中心")} local=({impactPoint.x:F2},{impactPoint.y:F2})");
        }

        /// <summary>
        /// 割れた点を窓の面内の座標 [m]（窓の中心が原点）で返す。
        /// 窓の一番低い縁が床に近ければその縁の点、そうでなければ窓の中心。
        /// </summary>
        Vector2 ComputeImpactPoint(Vector3 center, Quaternion rotation, float width, float height, float floorY, out bool fromFloor)
        {
            fromFloor = false;
            var downLocal = Quaternion.Inverse(rotation) * Vector3.down;
            var downInPlane = new Vector2(downLocal.x, downLocal.y);
            // 窓がほぼ水平に寝ているときは、面内に「一番低い縁」がないので中心から割る。
            if (downInPlane.sqrMagnitude < 0.01f)
                return Vector2.zero;

            downInPlane.Normalize();
            var distanceToEdgeX = Mathf.Abs(downInPlane.x) > 1e-4f ? width * 0.5f / Mathf.Abs(downInPlane.x) : float.MaxValue;
            var distanceToEdgeY = Mathf.Abs(downInPlane.y) > 1e-4f ? height * 0.5f / Mathf.Abs(downInPlane.y) : float.MaxValue;
            var lowestPoint = downInPlane * Mathf.Min(distanceToEdgeX, distanceToEdgeY);
            var lowestWorldY = center.y + (rotation * lowestPoint).y;
            if (lowestWorldY - floorY > m_FloorImpactHeight)
                return Vector2.zero;

            fromFloor = true;
            // 縁ちょうどだと破片が片側にしか出ないので、少し内側を割れた点にする。
            return lowestPoint * 0.9f;
        }

        float ReadTitleBarRatio()
        {
            var titleBar = FindDescendant(transform, "TitleBar") as RectTransform;
            if (titleBar == null || m_CanvasRect == null || m_CanvasRect.rect.height <= 0f)
                return 0f;
            return Mathf.Clamp01(titleBar.rect.height / m_CanvasRect.rect.height);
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
