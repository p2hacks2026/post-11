using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace KomariAR.Whiteboard
{
    /// <summary>
    /// ホワイトボード 1 枚の描画・消去・付属ペン管理を行うコンポーネント。
    /// 描いた線は SurfaceRoot（ボードの子、ローカル座標）の LineRenderer で保持するため、
    /// ボードを動かしたり両手で大きさを変えたりしても線が一緒に追従する。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class WhiteboardSurface : MonoBehaviour
    {
        // 板の表の面（ローカル -Z が手前）から線を少し手前に浮かせ、Z ファイティングを防ぐ。
        const float k_BaseStrokeLocalZ = -0.0015f;
        const float k_StrokeLayerStepZ = 0.000004f;
        const int k_StrokeLayerWrap = 200;
        const float k_InitialDotOffsetMeters = 0.0005f;
        const float k_BoardInnerMarginMeters = 0.003f;

        static readonly List<WhiteboardSurface> s_ActiveBoards = new List<WhiteboardSurface>();

        [Header("参照（WhiteboardBuilder が設定）")]
        [SerializeField] FloatingWindow m_Window = null;
        [SerializeField] Transform m_SurfaceRoot = null;
        [Tooltip("5 色分の線用マテリアルアセット（Black, Red, Blue, Green, Orange の順）")]
        [SerializeField] Material[] m_StrokeMaterials = null;

        [Header("描く面の大きさ（SurfaceRoot のローカル座標 [m]）")]
        [SerializeField, Min(0.1f)] float m_SurfaceWidth = 0.886f;
        [SerializeField, Min(0.1f)] float m_SurfaceHeight = 0.532f;

        [Header("線と消しゴムの設定")]
        [Tooltip("線の太さ [m]（ボード倍率 1.0 の基準値。既定 4.5 mm）")]
        [SerializeField, Range(0.002f, 0.015f)] float m_StrokeWidth = 0.0045f;
        [Tooltip("線を間引く最小点間隔 [m]（物理距離 4 mm）")]
        [SerializeField, Range(0.001f, 0.02f)] float m_MinPointSpacing = 0.004f;
        [Tooltip("ペン先が板の表の面から描ける手前側の最大距離 [m]（既定 1.0 cm）。奥へはペンの中ほどまでめり込んでも描ける")]
        [SerializeField, Range(0.003f, 0.03f)] float m_DrawFrontDistance = 0.010f;
        [Tooltip("消しゴムが板の表の面から消せる手前側の最大距離 [m]（既定 1.5 cm）。奥へはペンの中ほどまでめり込んでも消せる")]
        [SerializeField, Range(0.005f, 0.04f)] float m_EraseFrontDistance = 0.015f;
        [Tooltip("PICO での負荷を抑える最大同時ストローク数")]
        [SerializeField, Min(32)] int m_MaxStrokes = 256;

        internal sealed class StrokeRecord
        {
            public GameObject gameObject;
            public LineRenderer lineRenderer;
            public WhiteboardPenColor color;
            public readonly List<Vector3> points = new List<Vector3>(64);
            public Vector2 boundsMin;
            public Vector2 boundsMax;
            public float localZ;
            public bool hasInitialDotPlaceholder;
            public bool isBeingDrawn;
        }

        struct PointRun
        {
            public int start;
            public int count;
        }

        readonly List<StrokeRecord> m_ActiveStrokes = new List<StrokeRecord>(64);
        readonly Stack<StrokeRecord> m_StrokePool = new Stack<StrokeRecord>(32);
        readonly List<WhiteboardPen> m_OwnedPens = new List<WhiteboardPen>(WhiteboardColorPalette.ColorCount);

        // 消しゴム時のヒープ確保を避けるための再利用バッファ。
        readonly List<PointRun> m_ScratchRuns = new List<PointRun>(16);
        readonly List<Vector3> m_ScratchPoints = new List<Vector3>(128);
        Vector3[] m_UploadBuffer = new Vector3[128];

        int m_StrokeSequence;
        float m_LastAppliedScale = -1f;
        bool m_PensDestroyed;

        /// <summary>現在シーン上で有効なホワイトボード一覧。</summary>
        public static IReadOnlyList<WhiteboardSurface> ActiveBoards => s_ActiveBoards;

        public float surfaceWidth => m_SurfaceWidth;
        public float surfaceHeight => m_SurfaceHeight;
        public Transform surfaceRoot => m_SurfaceRoot != null ? m_SurfaceRoot : transform;
        public int activeStrokeCount => m_ActiveStrokes.Count;

        /// <summary>
        /// 1 本の進行中ストロークを参照するハンドル。ペン側が保持する。
        /// </summary>
        public readonly struct StrokeHandle
        {
            internal readonly StrokeRecord record;
            internal StrokeHandle(StrokeRecord record) => this.record = record;
            public bool isValid => record != null && record.isBeingDrawn;
        }

        void Awake()
        {
            if (m_Window == null)
                m_Window = GetComponent<FloatingWindow>();
            if (m_SurfaceRoot == null)
                m_SurfaceRoot = transform;
        }

        void OnEnable()
        {
            if (!s_ActiveBoards.Contains(this))
                s_ActiveBoards.Add(this);

            if (m_Window != null)
                m_Window.closed.AddListener(OnWindowClosed);

            RefreshStrokeWidthsIfNeeded(force: true);
        }

        void OnDisable()
        {
            s_ActiveBoards.Remove(this);

            if (m_Window != null)
                m_Window.closed.RemoveListener(OnWindowClosed);
        }

        void OnDestroy()
        {
            s_ActiveBoards.Remove(this);
            DestroyOwnedPens();
        }

        void LateUpdate()
        {
            RefreshStrokeWidthsIfNeeded(force: false);
        }

        /// <summary>このボードに付属するペンを登録する（ボードが閉じる・割れるときに一緒に消す）。</summary>
        public void RegisterPen(WhiteboardPen pen)
        {
            if (pen == null)
                return;
            if (!m_OwnedPens.Contains(pen))
                m_OwnedPens.Add(pen);
            pen.FollowBoard(this);
        }

        /// <summary>
        /// ペン先で描ける位置かを判定する。ペン先が表の面から 1 cm 以内の手前にあるか、
        /// ペンの中ほどまでの間で板にめり込んでいて、その点が板の範囲内なら描く点を返す。
        /// signedDistance は表の面からペン先までの距離（めり込むと負）。
        /// </summary>
        public bool TryProjectForDraw(
            Vector3 tipWorld,
            Vector3 penMiddleWorld,
            out Vector2 localXY,
            out Vector3 surfaceWorldPoint,
            out float signedDistance)
        {
            return TryProjectPenEnd(
                tipWorld,
                penMiddleWorld,
                m_DrawFrontDistance,
                extraEdgeMarginLocal: -k_BoardInnerMarginMeters,
                out localXY,
                out surfaceWorldPoint,
                out signedDistance);
        }

        /// <summary>
        /// 消しゴムで消せる位置かを判定する（表の面から 1.5 cm 以内の手前か、ペンの中ほどまでのめり込み。
        /// 板の範囲＋消しゴム半径内）。
        /// </summary>
        public bool TryProjectForErase(
            Vector3 eraserWorld,
            Vector3 penMiddleWorld,
            float eraseRadiusWorld,
            out Vector2 localXY,
            out Vector3 surfaceWorldPoint,
            out float signedDistance)
        {
            var scale = GetSurfaceScale();
            var radiusLocal = eraseRadiusWorld / scale;
            return TryProjectPenEnd(
                eraserWorld,
                penMiddleWorld,
                m_EraseFrontDistance,
                extraEdgeMarginLocal: radiusLocal,
                out localXY,
                out surfaceWorldPoint,
                out signedDistance);
        }

        /// <summary>新しい線を開始する。</summary>
        public StrokeHandle BeginStroke(WhiteboardPenColor color, Vector2 startLocalXY)
        {
            EnforceStrokeCapacity();

            var stroke = AcquireStroke(color);
            stroke.isBeingDrawn = true;
            stroke.hasInitialDotPlaceholder = true;
            stroke.points.Clear();

            var p0 = new Vector3(startLocalXY.x, startLocalXY.y, stroke.localZ);
            var p1 = new Vector3(startLocalXY.x + k_InitialDotOffsetMeters, startLocalXY.y, stroke.localZ);
            stroke.points.Add(p0);
            stroke.points.Add(p1);
            stroke.boundsMin = new Vector2(Mathf.Min(p0.x, p1.x), Mathf.Min(p0.y, p1.y));
            stroke.boundsMax = new Vector2(Mathf.Max(p0.x, p1.x), Mathf.Max(p0.y, p1.y));

            stroke.lineRenderer.positionCount = 2;
            stroke.lineRenderer.SetPosition(0, p0);
            stroke.lineRenderer.SetPosition(1, p1);
            m_ActiveStrokes.Add(stroke);

            return new StrokeHandle(stroke);
        }

        /// <summary>進行中の線に点を追加する（最小点間隔で間引く）。</summary>
        public void AppendStrokePoint(StrokeHandle handle, Vector2 localXY)
        {
            var stroke = handle.record;
            if (stroke == null || !stroke.isBeingDrawn || !stroke.gameObject.activeSelf)
                return;

            var scale = GetSurfaceScale();
            var minSpacingLocal = m_MinPointSpacing / scale;
            var minSpacingSqr = minSpacingLocal * minSpacingLocal;

            var point = new Vector3(localXY.x, localXY.y, stroke.localZ);
            var anchorIndex = stroke.hasInitialDotPlaceholder ? 0 : stroke.points.Count - 1;
            var prev = stroke.points[anchorIndex];
            var dx = point.x - prev.x;
            var dy = point.y - prev.y;
            if (dx * dx + dy * dy < minSpacingSqr)
                return;

            if (stroke.hasInitialDotPlaceholder)
            {
                stroke.hasInitialDotPlaceholder = false;
                stroke.points[1] = point;
                stroke.lineRenderer.SetPosition(1, point);
            }
            else
            {
                stroke.points.Add(point);
                var count = stroke.points.Count;
                stroke.lineRenderer.positionCount = count;
                stroke.lineRenderer.SetPosition(count - 1, point);
            }

            ExpandBounds(stroke, point);
        }

        /// <summary>進行中の線を確定して終了する。</summary>
        public void EndStroke(StrokeHandle handle)
        {
            var stroke = handle.record;
            if (stroke != null)
                stroke.isBeingDrawn = false;
        }

        /// <summary>
        /// 指定したボードローカル位置を中心とする半径内の線を消去し、必要なら線を分割する。
        /// </summary>
        public bool EraseAtLocalPosition(Vector2 centerLocalXY, float eraseRadiusWorld)
        {
            if (m_ActiveStrokes.Count == 0)
                return false;

            var scale = GetSurfaceScale();
            var radiusLocal = eraseRadiusWorld / scale;
            var radiusSqr = radiusLocal * radiusLocal;
            var erasedAny = false;

            // 後ろから走査して安全に削除・分割する（追加される分割片は末尾に積むため未走査と混ざらない）。
            var originalCount = m_ActiveStrokes.Count;
            for (var i = originalCount - 1; i >= 0; i--)
            {
                var stroke = m_ActiveStrokes[i];
                if (!OverlapsCircle(stroke.boundsMin, stroke.boundsMax, centerLocalXY, radiusLocal))
                    continue;

                if (!EraseStrokeInCircle(stroke, i, centerLocalXY, radiusSqr))
                    continue;

                erasedAny = true;
            }

            return erasedAny;
        }

        /// <summary>
        /// ボード上のすべての線を消去する（タイトルバーの「全部消す」ボタンから呼ばれる）。
        /// </summary>
        public void ClearAll()
        {
            var clearedCount = m_ActiveStrokes.Count;
            for (var i = m_ActiveStrokes.Count - 1; i >= 0; i--)
                RecycleStroke(m_ActiveStrokes[i]);

            m_ActiveStrokes.Clear();
            m_StrokeSequence = 0;
            Debug.Log($"[KomariAR] Whiteboard 全消去: board={gameObject.name} clearedStrokes={clearedCount}");
        }

        void OnWindowClosed()
        {
            DestroyOwnedPens();
        }

        void DestroyOwnedPens()
        {
            if (m_PensDestroyed)
                return;
            m_PensDestroyed = true;

            var destroyedCount = 0;
            for (var i = 0; i < m_OwnedPens.Count; i++)
            {
                var pen = m_OwnedPens[i];
                if (pen == null)
                    continue;

                pen.ReleaseAndDestroy();
                destroyedCount++;
            }

            m_OwnedPens.Clear();
            if (destroyedCount > 0)
                Debug.Log($"[KomariAR] Whiteboard 付属ペン消去: board={gameObject.name} pens={destroyedCount}");
        }

        // ペンの端（ペン先か消しゴム）が板に触れている点を求める。
        // 端が表の手前 frontDistanceMeters 以内なら端を板へ投影した点、
        // 端がめり込んでいても中ほどが表の手前に残っていれば、ペンの軸が表の面を通る点を使う。
        bool TryProjectPenEnd(
            Vector3 endWorld,
            Vector3 penMiddleWorld,
            float frontDistanceMeters,
            float extraEdgeMarginLocal,
            out Vector2 localXY,
            out Vector3 surfaceWorldPoint,
            out float signedDistance)
        {
            localXY = default;
            surfaceWorldPoint = default;
            signedDistance = float.PositiveInfinity;

            var root = surfaceRoot;
            var frontNormal = -root.forward;
            var endDist = Vector3.Dot(endWorld - root.position, frontNormal);
            var middleDist = Vector3.Dot(penMiddleWorld - root.position, frontNormal);
            // 中ほどより深くめり込んだとき、裏から当てたとき、表から離れすぎているときは触れていない。
            if (endDist > frontDistanceMeters || middleDist < 0f)
                return false;

            var contactWorld = endWorld;
            if (endDist < 0f)
            {
                var t = middleDist / (middleDist - endDist);
                contactWorld = Vector3.Lerp(penMiddleWorld, endWorld, t);
            }

            var local = root.InverseTransformPoint(contactWorld);
            var halfW = m_SurfaceWidth * 0.5f + extraEdgeMarginLocal;
            var halfH = m_SurfaceHeight * 0.5f + extraEdgeMarginLocal;
            if (Mathf.Abs(local.x) > halfW || Mathf.Abs(local.y) > halfH)
                return false;

            var clampedHalfW = Mathf.Max(0.01f, m_SurfaceWidth * 0.5f - k_BoardInnerMarginMeters);
            var clampedHalfH = Mathf.Max(0.01f, m_SurfaceHeight * 0.5f - k_BoardInnerMarginMeters);
            localXY = new Vector2(
                Mathf.Clamp(local.x, -clampedHalfW, clampedHalfW),
                Mathf.Clamp(local.y, -clampedHalfH, clampedHalfH));
            surfaceWorldPoint = root.TransformPoint(new Vector3(localXY.x, localXY.y, k_BaseStrokeLocalZ - 0.001f));
            signedDistance = endDist;
            return true;
        }

        bool EraseStrokeInCircle(StrokeRecord stroke, int activeIndex, Vector2 center, float radiusSqr)
        {
            var points = stroke.points;
            if (points.Count == 0)
                return false;

            if (!CollectSurvivingRuns(points, center, radiusSqr))
                return false;

            if (m_ScratchRuns.Count == 0)
            {
                m_ActiveStrokes.RemoveAt(activeIndex);
                RecycleStroke(stroke);
                return true;
            }

            // 元の点列を退避してから、最初の区間を既存ストロークへ反映し、残りを分割ストロークとして生成する。
            m_ScratchPoints.Clear();
            m_ScratchPoints.AddRange(points);

            var firstRun = m_ScratchRuns[0];
            ApplyPointsFromScratch(stroke, firstRun.start, firstRun.count);
            stroke.isBeingDrawn = false;
            stroke.hasInitialDotPlaceholder = false;

            for (var r = 1; r < m_ScratchRuns.Count; r++)
            {
                var run = m_ScratchRuns[r];
                var splitStroke = AcquireStroke(stroke.color);
                splitStroke.localZ = stroke.localZ;
                ApplyPointsFromScratch(splitStroke, run.start, run.count);
                m_ActiveStrokes.Add(splitStroke);
            }

            return true;
        }

        bool CollectSurvivingRuns(List<Vector3> points, Vector2 center, float radiusSqr)
        {
            var count = points.Count;
            m_ScratchRuns.Clear();
            var anyRemoved = false;
            var runStart = -1;

            for (var i = 0; i < count; i++)
            {
                var p = new Vector2(points[i].x, points[i].y);
                var pointHit = (p - center).sqrMagnitude <= radiusSqr;
                var segmentHit = false;

                if (!pointHit && runStart >= 0 && i > 0)
                {
                    var prev = new Vector2(points[i - 1].x, points[i - 1].y);
                    segmentHit = WhiteboardGeometry.SqrDistancePointToSegment2D(center, prev, p) <= radiusSqr;
                }

                if (pointHit)
                {
                    anyRemoved = true;
                    if (runStart >= 0)
                    {
                        AddRunIfRenderable(runStart, i - runStart);
                        runStart = -1;
                    }
                }
                else if (segmentHit)
                {
                    // 2 点とも円外だが線分が円を横切っている場合は、そこで線を分断する。
                    anyRemoved = true;
                    if (runStart >= 0)
                        AddRunIfRenderable(runStart, i - runStart);
                    runStart = i;
                }
                else if (runStart < 0)
                {
                    runStart = i;
                }
            }

            if (runStart >= 0)
                AddRunIfRenderable(runStart, count - runStart);

            return anyRemoved;
        }

        void AddRunIfRenderable(int start, int length)
        {
            if (length >= 2)
                m_ScratchRuns.Add(new PointRun { start = start, count = length });
        }

        void ApplyPointsFromScratch(StrokeRecord stroke, int start, int count)
        {
            stroke.points.Clear();
            if (m_UploadBuffer.Length < count)
                m_UploadBuffer = new Vector3[Mathf.NextPowerOfTwo(count)];

            var minX = float.PositiveInfinity;
            var minY = float.PositiveInfinity;
            var maxX = float.NegativeInfinity;
            var maxY = float.NegativeInfinity;

            for (var i = 0; i < count; i++)
            {
                var pt = m_ScratchPoints[start + i];
                stroke.points.Add(pt);
                m_UploadBuffer[i] = pt;
                if (pt.x < minX) minX = pt.x;
                if (pt.y < minY) minY = pt.y;
                if (pt.x > maxX) maxX = pt.x;
                if (pt.y > maxY) maxY = pt.y;
            }

            stroke.boundsMin = new Vector2(minX, minY);
            stroke.boundsMax = new Vector2(maxX, maxY);
            stroke.lineRenderer.positionCount = count;
            stroke.lineRenderer.SetPositions(m_UploadBuffer);
        }

        void EnforceStrokeCapacity()
        {
            while (m_ActiveStrokes.Count >= m_MaxStrokes)
            {
                // 描画中でない最も古いストロークを回収する。
                var victimIndex = -1;
                for (var i = 0; i < m_ActiveStrokes.Count; i++)
                {
                    if (!m_ActiveStrokes[i].isBeingDrawn)
                    {
                        victimIndex = i;
                        break;
                    }
                }

                if (victimIndex < 0)
                    break;

                var victim = m_ActiveStrokes[victimIndex];
                m_ActiveStrokes.RemoveAt(victimIndex);
                RecycleStroke(victim);
            }
        }

        StrokeRecord AcquireStroke(WhiteboardPenColor color)
        {
            StrokeRecord stroke;
            if (m_StrokePool.Count > 0)
            {
                stroke = m_StrokePool.Pop();
                stroke.gameObject.SetActive(true);
            }
            else
            {
                stroke = CreateStrokeRecord();
            }

            stroke.color = color;
            stroke.localZ = k_BaseStrokeLocalZ - (m_StrokeSequence % k_StrokeLayerWrap) * k_StrokeLayerStepZ;
            m_StrokeSequence++;
            stroke.isBeingDrawn = false;
            stroke.hasInitialDotPlaceholder = false;
            stroke.points.Clear();

            var material = ResolveStrokeMaterial(color);
            if (material != null)
                stroke.lineRenderer.sharedMaterial = material;

            stroke.lineRenderer.widthMultiplier = m_StrokeWidth * GetSurfaceScale();
            stroke.lineRenderer.positionCount = 0;
            return stroke;
        }

        StrokeRecord CreateStrokeRecord()
        {
            var go = new GameObject("Stroke");
            go.transform.SetParent(surfaceRoot, false);
            go.transform.localPosition = Vector3.zero;
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = Vector3.one;

            var lr = go.AddComponent<LineRenderer>();
            lr.useWorldSpace = false;
            lr.alignment = LineAlignment.TransformZ;
            lr.numCapVertices = 4;
            lr.numCornerVertices = 4;
            lr.shadowCastingMode = ShadowCastingMode.Off;
            lr.receiveShadows = false;
            lr.lightProbeUsage = LightProbeUsage.Off;
            lr.reflectionProbeUsage = ReflectionProbeUsage.Off;
            lr.textureMode = LineTextureMode.Stretch;
            lr.widthMultiplier = m_StrokeWidth * GetSurfaceScale();
            lr.positionCount = 0;

            return new StrokeRecord
            {
                gameObject = go,
                lineRenderer = lr,
            };
        }

        void RecycleStroke(StrokeRecord stroke)
        {
            if (stroke == null)
                return;

            stroke.isBeingDrawn = false;
            stroke.hasInitialDotPlaceholder = false;
            stroke.points.Clear();
            if (stroke.lineRenderer != null)
                stroke.lineRenderer.positionCount = 0;
            if (stroke.gameObject != null)
                stroke.gameObject.SetActive(false);

            m_StrokePool.Push(stroke);
        }

        Material ResolveStrokeMaterial(WhiteboardPenColor color)
        {
            if (m_StrokeMaterials == null || m_StrokeMaterials.Length == 0)
                return null;

            var index = (int)color;
            if (index < 0 || index >= m_StrokeMaterials.Length)
                index = 0;
            return m_StrokeMaterials[index];
        }

        void RefreshStrokeWidthsIfNeeded(bool force)
        {
            var scale = GetSurfaceScale();
            if (!force && Mathf.Abs(scale - m_LastAppliedScale) < 1e-4f)
                return;

            m_LastAppliedScale = scale;
            var width = m_StrokeWidth * scale;
            for (var i = 0; i < m_ActiveStrokes.Count; i++)
            {
                var lr = m_ActiveStrokes[i].lineRenderer;
                if (lr != null)
                    lr.widthMultiplier = width;
            }
        }

        float GetSurfaceScale()
        {
            var lossy = surfaceRoot.lossyScale;
            return Mathf.Max(0.05f, (Mathf.Abs(lossy.x) + Mathf.Abs(lossy.y)) * 0.5f);
        }

        static void ExpandBounds(StrokeRecord stroke, Vector3 point)
        {
            if (point.x < stroke.boundsMin.x) stroke.boundsMin.x = point.x;
            if (point.y < stroke.boundsMin.y) stroke.boundsMin.y = point.y;
            if (point.x > stroke.boundsMax.x) stroke.boundsMax.x = point.x;
            if (point.y > stroke.boundsMax.y) stroke.boundsMax.y = point.y;
        }

        static bool OverlapsCircle(Vector2 min, Vector2 max, Vector2 center, float radius)
        {
            return center.x + radius >= min.x &&
                   center.x - radius <= max.x &&
                   center.y + radius >= min.y &&
                   center.y - radius <= max.y;
        }
    }
}
