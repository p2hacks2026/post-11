using UnityEngine;

namespace KomariAR.WristMenu
{
    /// <summary>
    /// 手首の関節付近（肘方向へ約 1 cm）かつ体の中心側の手首の脇（横へ約 3.3 cm、手のひら面から約 1 cm 浮かせた位置）に出す鍵マークの輪。
    /// 切れ目が 1 か所あるランドルト環（C の字の輪）と、視線滞留の進み具合を示す外周円弧を
    /// コード生成メッシュで描画する。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class WristKeyRing : MonoBehaviour
    {
        static readonly int k_BaseColorId = Shader.PropertyToID("_BaseColor");
        const int k_RingSegments = 48;
        const int k_ProgressSegments = 48;

        [Header("描画コンポーネント（WristMenuBuilder が設定）")]
        [SerializeField] MeshFilter m_RingMeshFilter = null;
        [SerializeField] MeshRenderer m_RingRenderer = null;
        [SerializeField] MeshFilter m_ProgressMeshFilter = null;
        [SerializeField] MeshRenderer m_ProgressRenderer = null;
        [SerializeField] MeshFilter m_GearMeshFilter = null;
        [SerializeField] MeshRenderer m_GearRenderer = null;
        [SerializeField] Material m_RingMaterial = null;
        [SerializeField] Material m_ProgressMaterial = null;
        [SerializeField] Material m_GearMaterial = null;

        [Header("配置（手首からのオフセット）[m]")]
        // 手首の関節付近（肘方向へ約 1 cm）に寄せることで、指に近い自然な視線位置で輪を捉えやすくする。
        [Tooltip("手首から肘の方へずらす距離 [m]（負の値で指側。既定 1 cm）")]
        [SerializeField] float m_ElbowOffset = 0.01f;

        // 手首の幅の半分（約 2.5〜3 cm）より少し外の 3.3 cm に出し、体の中心側（左右の内側）の脇に配置する。
        [Tooltip("体の中心に近い側（手首の左右の内側）へずらす距離 [m]（既定 3.3 cm）")]
        [SerializeField, Min(0f)] float m_InwardSideOffset = 0.033f;

        // 手首の脇へ出したため、手のひら面からの浮かせは 1 cm に抑えて手首のそばに自然に浮かぶようにする。
        [Tooltip("手のひら法線方向へ浮かせる距離 [m]（既定 1 cm）")]
        [SerializeField, Min(0f)] float m_PalmNormalOffset = 0.01f;

        [Header("輪の形（ランドルト環）[m / 度]")]
        // 要件「直径 約 4 cm」より半径 2 cm。視認しやすく視線の印（直径 1 cm）を入れやすい大きさ。
        [Tooltip("輪の外半径 [m]（既定 0.02 m = 直径 4 cm）")]
        [SerializeField, Min(0.005f)] float m_OuterRadius = 0.020f;

        // 線幅約 5.5 mm とし、内径（約 2.9 cm）を保ちつつ遠目でも C の字の切れ目が判別できる太さにする。
        [Tooltip("輪の内半径 [m]")]
        [SerializeField, Min(0.002f)] float m_InnerRadius = 0.0145f;

        // ランドルト環の切れ目幅。48° にすると C の字の形が明瞭で鍵マークらしい輪郭になる。
        [Tooltip("C の字の切れ目の角度幅 [度]")]
        [SerializeField, Range(15f, 120f)] float m_GapAngleDeg = 48f;

        // 進捗円弧は鍵の輪のすぐ外周に細い帯として描き、輪の形を隠さずに進み具合を伝える。
        [Tooltip("進捗円弧の内半径 [m]")]
        [SerializeField, Min(0.005f)] float m_ProgressInnerRadius = 0.022f;

        [Tooltip("進捗円弧の外半径 [m]")]
        [SerializeField, Min(0.006f)] float m_ProgressOuterRadius = 0.025f;

        // 輪の内半径（1.45 cm）より一回り小さい 1.1 cm とし、C の輪と適度な余白を保って視認しやすくする。
        [Tooltip("輪の内側に出す歯車アイコンの可視半径 [m]")]
        [SerializeField, Min(0.002f)] float m_GearRadius = 0.011f;

        // 視線の目マークを邪魔しない半透明（0.35〜0.5 の範囲）で設定アイコンであることを示す。
        [Tooltip("通常時の歯車アイコンの不透明度")]
        [SerializeField, Range(0f, 1f)] float m_GearOpacity = 0.42f;

        [Tooltip("視線の印が輪に入っているときの歯車アイコンの不透明度")]
        [SerializeField, Range(0f, 1f)] float m_GearHighlightOpacity = 0.50f;

        [Header("アニメーションと色")]
        // 要件通り 0.15 秒で滑らかに拡大・フェードイン／縮小・フェードアウトする。
        [Tooltip("出るとき・消えるときのスケール／透明度の変化時間 [秒]")]
        [SerializeField, Min(0.01f)] float m_FadeDuration = 0.15f;

        [Tooltip("出現開始・消滅終了時の最小スケール倍率")]
        [SerializeField, Range(0.1f, 1f)] float m_HiddenScaleRatio = 0.65f;

        // 落ち着いた明るいアイスブルー系（VR スカイボックスでも現実のパススルー映像でも視認しやすい）。
        [Tooltip("通常時の輪の色（落ち着いた明るい色）")]
        [SerializeField] Color m_NormalColor = new Color(0.78f, 0.89f, 0.96f, 0.90f);

        // 視線の印が輪に入ったときの強調色（シアン系でフォーカス中であることが一目で分かる）。
        [Tooltip("視線の印が入ったときの強調色")]
        [SerializeField] Color m_HighlightColor = new Color(0.28f, 0.92f, 0.98f, 1.00f);

        // トリガー成立時に短く白く光らせ、音なしで明確な完了フィードバックを返す。
        [Tooltip("開閉の合図を出した瞬間のフラッシュ色")]
        [SerializeField] Color m_FlashColor = new Color(1.00f, 1.00f, 1.00f, 1.00f);

        [Tooltip("開閉成功時のフラッシュ持続時間 [秒]")]
        [SerializeField, Min(0.02f)] float m_FlashDuration = 0.18f;

        Mesh m_RingMesh;
        Mesh m_ProgressMesh;
        Mesh m_GearMesh;
        Vector3[] m_ProgressVertices;
        Vector3[] m_ProgressNormals;
        int[] m_ProgressTriangles;
        MaterialPropertyBlock m_RingBlock;
        MaterialPropertyBlock m_ProgressBlock;
        MaterialPropertyBlock m_GearBlock;

        bool m_TargetVisible;
        float m_Visibility;
        bool m_IsHighlighted;
        float m_Progress;
        float m_LastBuiltProgress = -1f;
        float m_FlashRemaining;

        /// <summary>輪の半径 [m]（既定 0.02 m = 直径 4 cm）。</summary>
        public float Radius => m_OuterRadius;

        /// <summary>現在の表示進行度（0 = 完全に非表示, 1 = 完全に表示）。</summary>
        public float Visibility => m_Visibility;

        /// <summary>輪のワールド中心座標。</summary>
        public Vector3 RingCenter => transform.position;

        /// <summary>輪の面から頭側を向く法線ベクトル。</summary>
        public Vector3 PlaneNormal => -transform.forward;

        void Awake()
        {
            InitializeMeshes();
            ApplyVisuals(force: true);
        }

        void OnDestroy()
        {
            if (m_RingMesh != null)
                Destroy(m_RingMesh);
            if (m_ProgressMesh != null)
                Destroy(m_ProgressMesh);
            if (m_GearMesh != null)
                Destroy(m_GearMesh);
        }

        void Update()
        {
            var dt = Time.unscaledDeltaTime;
            var changed = false;

            var target = m_TargetVisible ? 1f : 0f;
            if (!Mathf.Approximately(m_Visibility, target))
            {
                var step = m_FadeDuration > 1e-4f ? dt / m_FadeDuration : 1f;
                m_Visibility = Mathf.MoveTowards(m_Visibility, target, step);
                changed = true;
            }

            if (m_FlashRemaining > 0f)
            {
                m_FlashRemaining = Mathf.Max(0f, m_FlashRemaining - dt);
                changed = true;
            }

            if (changed)
                ApplyVisuals(force: false);
        }

        /// <summary>表示目標を切り替える（0.15 秒かけてスケールと透明度を遷移する）。</summary>
        public void SetTargetVisible(bool visible)
        {
            if (m_TargetVisible == visible)
                return;

            m_TargetVisible = visible;
            if (!visible)
            {
                m_IsHighlighted = false;
                m_Progress = 0f;
            }

            ApplyVisuals(force: false);
        }

        /// <summary>
        /// 手首の位置・肘方向・手のひら法線・指付け根の位置・頭の位置と上方向から、
        /// 輪の位置（小指側＝体の中心側の手首の脇）と頭向きの姿勢を更新する。
        /// </summary>
        public void UpdatePose(
            Vector3 wristPosition,
            Vector3 wristToElbowDirection,
            Vector3 palmNormal,
            Vector3 indexProximalPosition,
            Vector3 littleProximalPosition,
            WristHandSide handSide,
            Vector3 headPosition,
            Vector3 headUp)
        {
            var ringPos = WristMenuMath.ComputeRingPosition(
                wristPosition,
                wristToElbowDirection,
                palmNormal,
                indexProximalPosition,
                littleProximalPosition,
                handSide,
                m_ElbowOffset,
                m_InwardSideOffset,
                m_PalmNormalOffset);

            var headToRing = ringPos - headPosition;
            var up = headUp.sqrMagnitude > 1e-8f ? headUp.normalized : Vector3.up;

            if (headToRing.sqrMagnitude > 1e-8f)
            {
                // ローカル -Z が頭を向く姿勢にする（メッシュ表面の法線 -Z と一致させる）。
                var rot = Quaternion.LookRotation(headToRing.normalized, up);
                transform.SetPositionAndRotation(ringPos, rot);
            }
            else
            {
                transform.position = ringPos;
            }
        }

        /// <summary>視線の印が入っているか・滞留進捗（0〜1）を反映する。</summary>
        public void SetInteractionState(bool highlighted, float progress)
        {
            var clamped = Mathf.Clamp01(progress);
            if (m_IsHighlighted == highlighted && Mathf.Abs(m_Progress - clamped) < 1e-4f)
                return;

            m_IsHighlighted = highlighted;
            m_Progress = clamped;
            ApplyVisuals(force: false);
        }

        /// <summary>合図を出した瞬間の短い光り演出を開始する。</summary>
        public void PlayTriggerFlash()
        {
            m_FlashRemaining = m_FlashDuration;
            ApplyVisuals(force: true);
        }

        /// <summary>即座に非表示状態へ戻す（無効化時のクリーンアップ用）。</summary>
        public void ResetImmediate()
        {
            m_TargetVisible = false;
            m_Visibility = 0f;
            m_IsHighlighted = false;
            m_Progress = 0f;
            m_FlashRemaining = 0f;
            ApplyVisuals(force: true);
        }

        void InitializeMeshes()
        {
            if (m_RingMeshFilter == null)
                m_RingMeshFilter = GetComponent<MeshFilter>();
            if (m_RingRenderer == null)
                m_RingRenderer = GetComponent<MeshRenderer>();

            if (m_RingMaterial != null && m_RingRenderer != null)
                m_RingRenderer.sharedMaterial = m_RingMaterial;
            if (m_ProgressMaterial != null && m_ProgressRenderer != null)
                m_ProgressRenderer.sharedMaterial = m_ProgressMaterial;
            if (m_GearMaterial != null && m_GearRenderer != null)
                m_GearRenderer.sharedMaterial = m_GearMaterial;

            var safeInner = Mathf.Min(m_InnerRadius, m_OuterRadius - 0.001f);
            m_RingMesh = WristMenuMeshUtility.CreateLandoltRingMesh(safeInner, m_OuterRadius, m_GapAngleDeg, k_RingSegments);
            if (m_RingMeshFilter != null)
                m_RingMeshFilter.sharedMesh = m_RingMesh;

            var safeGearRadius = Mathf.Min(m_GearRadius, Mathf.Max(0.002f, safeInner - 0.001f));
            var gearHalfSize = safeGearRadius / WristMenuMeshUtility.GearIconRadiusRatio;
            m_GearMesh = WristMenuMeshUtility.CreateQuadMesh(gearHalfSize, gearHalfSize, "WristGearIconMesh");
            if (m_GearMeshFilter != null)
                m_GearMeshFilter.sharedMesh = m_GearMesh;

            m_ProgressMesh = new Mesh { name = "WristProgressArcMesh" };
            m_ProgressMesh.MarkDynamic();
            m_ProgressVertices = new Vector3[(k_ProgressSegments + 1) * 2];
            m_ProgressNormals = new Vector3[(k_ProgressSegments + 1) * 2];
            m_ProgressTriangles = new int[k_ProgressSegments * 6];
            if (m_ProgressMeshFilter != null)
                m_ProgressMeshFilter.sharedMesh = m_ProgressMesh;

            m_RingBlock = new MaterialPropertyBlock();
            m_ProgressBlock = new MaterialPropertyBlock();
            m_GearBlock = new MaterialPropertyBlock();
        }

        void ApplyVisuals(bool force)
        {
            var isVisible = m_Visibility > 0.001f;
            var eased = WristMenuMath.SmoothStep01(m_Visibility);
            var flashRatio = m_FlashDuration > 1e-4f ? Mathf.Clamp01(m_FlashRemaining / m_FlashDuration) : 0f;

            // 出現・消滅時のスケール変化＋成功時のごく軽い膨張フィードバック
            var scale = Mathf.Lerp(m_HiddenScaleRatio, 1f, eased) * (1f + flashRatio * 0.12f);
            transform.localScale = Vector3.one * scale;

            ApplyRingVisuals(isVisible, eased, flashRatio);
            ApplyGearVisuals(isVisible, eased, flashRatio);
            ApplyProgressVisuals(isVisible, eased, flashRatio, force);
        }

        void ApplyGearVisuals(bool isVisible, float easedAlpha, float flashRatio)
        {
            if (m_GearRenderer == null)
                return;

            m_GearRenderer.enabled = isVisible;
            if (!isVisible)
                return;

            var baseColor = m_IsHighlighted ? m_HighlightColor : m_NormalColor;
            var gearColor = Color.Lerp(baseColor, m_FlashColor, flashRatio);
            var targetOpacity = m_IsHighlighted ? m_GearHighlightOpacity : m_GearOpacity;
            gearColor.a = Mathf.Lerp(targetOpacity, Mathf.Clamp01(targetOpacity + 0.25f), flashRatio) * easedAlpha;
            m_GearBlock.SetColor(k_BaseColorId, gearColor);
            m_GearRenderer.SetPropertyBlock(m_GearBlock);
        }

        void ApplyRingVisuals(bool isVisible, float easedAlpha, float flashRatio)
        {
            if (m_RingRenderer == null)
                return;

            m_RingRenderer.enabled = isVisible;
            if (!isVisible)
                return;

            var baseColor = m_IsHighlighted ? m_HighlightColor : m_NormalColor;
            var finalColor = Color.Lerp(baseColor, m_FlashColor, flashRatio);
            finalColor.a *= easedAlpha;
            m_RingBlock.SetColor(k_BaseColorId, finalColor);
            m_RingRenderer.SetPropertyBlock(m_RingBlock);
        }

        void ApplyProgressVisuals(bool isVisible, float easedAlpha, float flashRatio, bool force)
        {
            if (m_ProgressRenderer == null)
                return;

            var showProgress = isVisible && (m_Progress > 0.001f || flashRatio > 0.001f);
            m_ProgressRenderer.enabled = showProgress;
            if (!showProgress)
            {
                m_LastBuiltProgress = -1f;
                return;
            }

            var displayedProgress = flashRatio > 0.001f ? 1f : m_Progress;
            if (force || Mathf.Abs(displayedProgress - m_LastBuiltProgress) > 0.002f)
            {
                RebuildProgressArc(displayedProgress);
                m_LastBuiltProgress = displayedProgress;
            }

            var arcColor = Color.Lerp(m_HighlightColor, m_FlashColor, flashRatio);
            arcColor.a *= easedAlpha;
            m_ProgressBlock.SetColor(k_BaseColorId, arcColor);
            m_ProgressRenderer.SetPropertyBlock(m_ProgressBlock);
        }

        void RebuildProgressArc(float progress)
        {
            if (m_ProgressMesh == null)
                return;

            // 上端（90°）から時計回りに伸びるよう、[90° - sweep, 90°] の区間を描画する。
            var sweepDeg = Mathf.Clamp01(progress) * 360f;
            var startDeg = 90f - sweepDeg;
            var endDeg = 90f;
            var safeInner = Mathf.Min(m_ProgressInnerRadius, m_ProgressOuterRadius - 0.0005f);

            WristMenuMeshUtility.FillArcMesh(
                m_ProgressMesh,
                safeInner,
                m_ProgressOuterRadius,
                startDeg,
                endDeg,
                k_ProgressSegments,
                m_ProgressVertices,
                m_ProgressNormals,
                m_ProgressTriangles);
        }
    }
}
