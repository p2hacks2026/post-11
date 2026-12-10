using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace KomariAR.FistGrab
{
    /// <summary>
    /// 割れた窓のガラス片の演出。割れた点から放射状のひびと同心円のひびで不規則な多角形に割り、
    /// 破片を窓の面内の外向きへ散らしながら回し、0.6〜0.9 秒で縮めて薄れさせて消す（重力・床での跳ねはなし）。
    /// 破片とフラッシュは 1 つのメッシュにまとめ、1 回の描画で済ませる。頂点配列は初期化時に確保し、毎フレームは書き換えるだけ。
    /// 窓本体は閉じられるため、独立したルート GameObject として動く。
    /// </summary>
    public sealed class WindowShatterEffect : MonoBehaviour
    {
        struct Shard
        {
            public int firstVertex;
            public int vertexCount;
            public Vector3 centroid;
            public Vector3 velocity;
            public Vector3 spinAxis;
            public float spinDegreesPerSecond;
            public float delaySeconds;
            public float lifetimeSeconds;
        }

        // 破片の数の安全上限。ふだんは光線の数で 35〜55 個程度に収まり、ここには届かない。
        const int k_MaxShards = 80;
        // ひびの同心円の数。内側ほど細かくなるよう半径を累乗で配る。
        const int k_RingCount = 4;
        const float k_RingRadiusExponent = 1.4f;
        // 破片の縁の光る帯の幅 [m]。
        const float k_RimWidthMeters = 0.004f;
        // 破片の寿命 [秒]（破片ごとにこの範囲でばらす）。
        const float k_MinLifetimeSeconds = 0.6f;
        const float k_MaxLifetimeSeconds = 0.9f;
        // ひびが割れた点から外へ走るように見せる、外周の破片の動き出しの遅れ [秒]。
        const float k_MaxCrackDelaySeconds = 0.07f;
        // 散る速さ [m/s]（割れた点に近い破片ほど速い）と、減速の強さ [1/s]。
        const float k_NearSpeedMetersPerSecond = 1.5f;
        const float k_FarSpeedMetersPerSecond = 0.55f;
        const float k_Drag = 2.2f;
        // 面の手前・奥へ混ぜる速さの割合。
        const float k_NormalSpeedRatio = 0.35f;
        // 回る速さ [度/秒]。
        const float k_MinSpinDegrees = 60f;
        const float k_MaxSpinDegrees = 240f;
        // フラッシュ。
        const int k_FlashSegments = 16;
        const float k_FlashDurationSeconds = 0.22f;
        const float k_FlashStartRadiusMeters = 0.03f;
        const float k_FlashEndRadiusMeters = 0.22f;
        // ガラスの透け具合と、ガラスらしく少し青白く寄せる割合。
        const float k_FaceAlpha = 0.6f;
        const float k_GlassTintRatio = 0.25f;
        static readonly Color k_GlassTint = new Color(0.78f, 0.9f, 1f, 1f);

        readonly List<Shard> m_Shards = new List<Shard>(k_MaxShards);
        Mesh m_Mesh;
        Vector3[] m_RestPositions;   // 破片の重心からの相対位置（フラッシュは割れた点からの相対位置）
        Vector3[] m_Positions;
        Color[] m_BaseColors;
        Color32[] m_Colors;
        int m_FlashFirstVertex;
        Vector3 m_ImpactPoint;
        Transform m_Camera;
        float m_ElapsedSeconds;
        float m_TotalDurationSeconds;
        bool m_Initialized;

        /// <summary>
        /// 窓の姿勢・大きさ・色と割れた点（窓のローカル平面上の座標 [m]）から破片を作って演出を始める。
        /// </summary>
        /// <param name="localImpactPoint">窓の中心を原点とする、窓の面内の割れた点 [m]。</param>
        /// <param name="titleBarRatio">窓の高さに対するタイトルバーの高さの割合（なければ 0）。</param>
        public void Initialize(
            Material material,
            Vector3 windowPosition,
            Quaternion windowRotation,
            float width,
            float height,
            Vector2 localImpactPoint,
            Color bodyColor,
            Color titleBarColor,
            float titleBarRatio,
            Color frameColor)
        {
            if (material == null)
            {
                Destroy(gameObject);
                return;
            }

            transform.SetPositionAndRotation(windowPosition, windowRotation);
            width = Mathf.Max(0.05f, width);
            height = Mathf.Max(0.05f, height);
            var halfSize = new Vector2(width * 0.5f, height * 0.5f);
            var impact = new Vector2(
                Mathf.Clamp(localImpactPoint.x, -halfSize.x * 0.97f, halfSize.x * 0.97f),
                Mathf.Clamp(localImpactPoint.y, -halfSize.y * 0.97f, halfSize.y * 0.97f));
            m_ImpactPoint = impact;

            var polygons = GlassFracture.Build(impact, halfSize, k_MaxShards);
            BuildMesh(polygons, impact, halfSize, bodyColor, titleBarColor, titleBarRatio, frameColor);

            var filter = gameObject.AddComponent<MeshFilter>();
            filter.sharedMesh = m_Mesh;
            var meshRenderer = gameObject.AddComponent<MeshRenderer>();
            meshRenderer.sharedMaterial = material;
            meshRenderer.shadowCastingMode = ShadowCastingMode.Off;
            meshRenderer.receiveShadows = false;

            m_Camera = Camera.main != null ? Camera.main.transform : null;
            m_ElapsedSeconds = 0f;
            m_Initialized = true;
            UpdateMesh();
        }

        void BuildMesh(
            List<List<Vector2>> polygons,
            Vector2 impact,
            Vector2 halfSize,
            Color bodyColor,
            Color titleBarColor,
            float titleBarRatio,
            Color frameColor)
        {
            var estimatedVertexCount = 1 + k_FlashSegments;
            foreach (var polygon in polygons)
                estimatedVertexCount += 1 + polygon.Count * 2;

            var positions = new List<Vector3>(estimatedVertexCount);
            var baseColors = new List<Color>(estimatedVertexCount);
            var triangles = new List<int>(estimatedVertexCount * 6);

            var maxImpactDistance = MaxCornerDistance(impact, halfSize);
            var titleBarBottomY = halfSize.y - halfSize.y * 2f * Mathf.Clamp01(titleBarRatio);
            var rimColor = ToRenderColor(Color.Lerp(Color.white, frameColor, 0.3f), 0.95f);

            foreach (var polygon in polygons)
            {
                var centroid = Centroid(polygon);
                var isTitleBar = titleBarRatio > 0f && centroid.y > titleBarBottomY;
                var windowColor = isTitleBar ? titleBarColor : bodyColor;
                var faceColor = ToRenderColor(
                    Color.Lerp(windowColor, k_GlassTint, k_GlassTintRatio) * Random.Range(0.92f, 1.12f),
                    k_FaceAlpha);

                var firstVertex = positions.Count;
                AddShardGeometry(polygon, centroid, faceColor, rimColor, positions, baseColors, triangles);
                var shard = CreateShardMotion(centroid, impact, maxImpactDistance);
                shard.firstVertex = firstVertex;
                shard.vertexCount = positions.Count - firstVertex;
                m_Shards.Add(shard);
                m_TotalDurationSeconds = Mathf.Max(m_TotalDurationSeconds, shard.delaySeconds + shard.lifetimeSeconds);
            }

            // フラッシュは破片の後に描いて上に重ねる。
            m_FlashFirstVertex = positions.Count;
            AddFlashGeometry(positions, baseColors, triangles);
            m_TotalDurationSeconds = Mathf.Max(m_TotalDurationSeconds, k_FlashDurationSeconds);

            m_RestPositions = positions.ToArray();
            m_BaseColors = baseColors.ToArray();
            m_Positions = new Vector3[m_RestPositions.Length];
            m_Colors = new Color32[m_RestPositions.Length];

            m_Mesh = new Mesh { name = "WindowShatterGlass" };
            m_Mesh.MarkDynamic();
            m_Mesh.SetVertices(m_RestPositions);
            m_Mesh.SetColors(m_Colors);
            m_Mesh.SetTriangles(triangles, 0, false);
            // 破片は最大でも 2 m 程度しか動かないので、境界は固定で広めに取り、毎フレームの再計算をしない。
            m_Mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 4f);
        }

        /// <summary>
        /// 破片 1 枚の頂点（重心からの相対位置）と三角形を足す。
        /// 頂点は「重心・内側の輪（面の色）・外側の輪（明るい縁）」の順で、内側と外側の間の帯が光る縁になる。
        /// </summary>
        static void AddShardGeometry(
            List<Vector2> polygon,
            Vector2 centroid,
            Color faceColor,
            Color rimColor,
            List<Vector3> positions,
            List<Color> baseColors,
            List<int> triangles)
        {
            var firstVertex = positions.Count;
            var cornerCount = polygon.Count;
            var firstInner = firstVertex + 1;
            var firstOuter = firstInner + cornerCount;

            positions.Add(Vector3.zero);
            baseColors.Add(faceColor);
            foreach (var corner in polygon)
            {
                Vector3 outer = corner - centroid;
                var inset = Mathf.Min(k_RimWidthMeters, outer.magnitude * 0.4f);
                positions.Add(outer - outer.normalized * inset);
                baseColors.Add(faceColor);
            }
            foreach (var corner in polygon)
            {
                positions.Add(corner - centroid);
                baseColors.Add(rimColor);
            }

            for (var j = 0; j < cornerCount; j++)
            {
                var next = (j + 1) % cornerCount;
                triangles.Add(firstVertex); triangles.Add(firstInner + j); triangles.Add(firstInner + next);
                triangles.Add(firstInner + j); triangles.Add(firstOuter + j); triangles.Add(firstOuter + next);
                triangles.Add(firstInner + j); triangles.Add(firstOuter + next); triangles.Add(firstInner + next);
            }
        }

        /// <summary>割れた点から外向き（面内）に、少し手前・奥の成分を混ぜて散る動きを決める。</summary>
        static Shard CreateShardMotion(Vector2 centroid, Vector2 impact, float maxImpactDistance)
        {
            var fromImpact = centroid - impact;
            var distanceRatio = Mathf.Clamp01(fromImpact.magnitude / maxImpactDistance);
            var radial = fromImpact.sqrMagnitude > 1e-8f ? fromImpact.normalized : Random.insideUnitCircle.normalized;
            var speed = Mathf.Lerp(k_NearSpeedMetersPerSecond, k_FarSpeedMetersPerSecond, distanceRatio) * Random.Range(0.8f, 1.2f);
            var normalRatio = Random.Range(-k_NormalSpeedRatio, k_NormalSpeedRatio);

            return new Shard
            {
                centroid = centroid,
                velocity = new Vector3(radial.x, radial.y, normalRatio) * speed,
                spinAxis = Random.onUnitSphere,
                spinDegreesPerSecond = Random.Range(k_MinSpinDegrees, k_MaxSpinDegrees),
                delaySeconds = distanceRatio * k_MaxCrackDelaySeconds,
                lifetimeSeconds = Random.Range(k_MinLifetimeSeconds, k_MaxLifetimeSeconds),
            };
        }

        /// <summary>割れた点の白い円（中心が明るく外周は透明）。半径 1 の円で作り、毎フレーム広げる。</summary>
        static void AddFlashGeometry(List<Vector3> positions, List<Color> baseColors, List<int> triangles)
        {
            var center = positions.Count;
            positions.Add(Vector3.zero);
            baseColors.Add(ToRenderColor(Color.white, 1f));
            for (var i = 0; i < k_FlashSegments; i++)
            {
                var angle = i * Mathf.PI * 2f / k_FlashSegments;
                positions.Add(new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0f));
                baseColors.Add(ToRenderColor(Color.white, 0f));
                triangles.Add(center);
                triangles.Add(center + 1 + i);
                triangles.Add(center + 1 + (i + 1) % k_FlashSegments);
            }
        }

        void Update()
        {
            if (!m_Initialized)
                return;

            m_ElapsedSeconds += Time.deltaTime;
            if (m_ElapsedSeconds >= m_TotalDurationSeconds)
            {
                Destroy(gameObject);
                return;
            }

            UpdateMesh();
        }

        void UpdateMesh()
        {
            var toCameraLocal = m_Camera != null
                ? transform.InverseTransformDirection((m_Camera.position - transform.position).normalized)
                : Vector3.back;

            for (var s = 0; s < m_Shards.Count; s++)
            {
                var shard = m_Shards[s];
                var ageSeconds = Mathf.Max(0f, m_ElapsedSeconds - shard.delaySeconds);
                var lifeRatio = Mathf.Clamp01(ageSeconds / shard.lifetimeSeconds);

                // 減速しながら外へ流れる（重力なし）。
                var travelSeconds = (1f - Mathf.Exp(-k_Drag * ageSeconds)) / k_Drag;
                var center = shard.centroid + shard.velocity * travelSeconds;
                var spin = Quaternion.AngleAxis(shard.spinDegreesPerSecond * ageSeconds, shard.spinAxis);
                var scale = 1f - Smooth(0.3f, 1f, lifeRatio);
                var alpha = 1f - Smooth(0.2f, 1f, lifeRatio);

                // 面が視線に対して傾いたときに明るく光る簡単なハイライト（角度で光るガラスのきらめき）。
                var normal = spin * Vector3.back;
                var facing = Mathf.Abs(Vector3.Dot(normal, toCameraLocal));
                var glint = Mathf.Pow(1f - facing, 3f) * 0.6f + (ageSeconds <= 0f ? 0.25f : 0f);

                var end = shard.firstVertex + shard.vertexCount;
                for (var v = shard.firstVertex; v < end; v++)
                {
                    m_Positions[v] = center + spin * (m_RestPositions[v] * scale);
                    var c = m_BaseColors[v];
                    m_Colors[v] = new Color(
                        Mathf.Min(1f, c.r + glint),
                        Mathf.Min(1f, c.g + glint),
                        Mathf.Min(1f, c.b + glint),
                        c.a * alpha);
                }
            }

            // フラッシュ: 素早く広がりながら消える。
            var flashRatio = Mathf.Clamp01(m_ElapsedSeconds / k_FlashDurationSeconds);
            var flashRadius = Mathf.Lerp(k_FlashStartRadiusMeters, k_FlashEndRadiusMeters, 1f - (1f - flashRatio) * (1f - flashRatio));
            var flashAlpha = (1f - flashRatio) * (1f - flashRatio);
            var flashEnd = m_FlashFirstVertex + 1 + k_FlashSegments;
            for (var v = m_FlashFirstVertex; v < flashEnd; v++)
            {
                // 破片より少し手前に置き、破片に埋もれないようにする。
                m_Positions[v] = m_ImpactPoint + m_RestPositions[v] * flashRadius + Vector3.back * 0.002f;
                var c = m_BaseColors[v];
                c.a *= flashAlpha;
                m_Colors[v] = c;
            }

            m_Mesh.SetVertices(m_Positions);
            m_Mesh.SetColors(m_Colors);
        }

        void OnDestroy()
        {
            if (m_Mesh != null)
                Destroy(m_Mesh);
        }

        static float Smooth(float from, float to, float value)
        {
            var x = Mathf.Clamp01((value - from) / (to - from));
            return x * x * (3f - 2f * x);
        }

        /// <summary>頂点カラーはシェーダーでそのまま使われるため、リニア空間ではガンマの色を変換しておく。</summary>
        static Color ToRenderColor(Color color, float alpha)
        {
            var result = QualitySettings.activeColorSpace == ColorSpace.Linear ? color.linear : color;
            result.a = alpha;
            return result;
        }

        static Vector2 Centroid(List<Vector2> polygon)
        {
            var sum = Vector2.zero;
            foreach (var point in polygon)
                sum += point;
            return sum / polygon.Count;
        }

        static float MaxCornerDistance(Vector2 point, Vector2 halfSize)
        {
            var dx = Mathf.Abs(point.x) + halfSize.x;
            var dy = Mathf.Abs(point.y) + halfSize.y;
            return Mathf.Max(0.01f, Mathf.Sqrt(dx * dx + dy * dy));
        }

        /// <summary>
        /// 割れた点からの放射状のひびと同心円のひびで、窓の長方形を不規則な多角形に分ける。
        /// </summary>
        static class GlassFracture
        {
            public static List<List<Vector2>> Build(Vector2 impact, Vector2 halfSize, int maxPieces)
            {
                var maxRadius = MaxCornerDistance(impact, halfSize);

                // 縁で割れたときは半分の光線が窓の外へ出るので、光線を増やして破片の数をそろえる。
                var edgeDistance = Mathf.Min(halfSize.x - Mathf.Abs(impact.x), halfSize.y - Mathf.Abs(impact.y));
                var nearEdge = edgeDistance < Mathf.Min(halfSize.x, halfSize.y) * 0.3f;
                var rayCount = nearEdge ? Random.Range(16, 19) : Random.Range(10, 12);
                var angleStep = Mathf.PI * 2f / rayCount;
                var baseAngle = Random.Range(0f, Mathf.PI * 2f);

                var rayAngles = new float[rayCount];
                for (var i = 0; i < rayCount; i++)
                    rayAngles[i] = baseAngle + i * angleStep + Random.Range(-0.3f, 0.3f) * angleStep;

                // grid[ray, ring]: 光線と同心円の交点を少しずらした点（ring 0 は割れた点）。
                var grid = new Vector2[rayCount, k_RingCount + 1];
                for (var i = 0; i < rayCount; i++)
                {
                    grid[i, 0] = impact;
                    for (var k = 1; k <= k_RingCount; k++)
                    {
                        float radius;
                        if (k == k_RingCount)
                            radius = maxRadius * 1.3f; // 外周は窓の角まで必ず覆う
                        else
                            radius = maxRadius * Mathf.Pow((float)k / k_RingCount, k_RingRadiusExponent) * Random.Range(0.82f, 1.18f);
                        var angle = rayAngles[i] + Random.Range(-0.08f, 0.08f) * angleStep;
                        grid[i, k] = impact + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius;
                    }
                }

                var pieces = new List<List<Vector2>>(maxPieces);
                var cell = new List<Vector2>(4);
                for (var k = 1; k <= k_RingCount; k++)
                {
                    for (var i = 0; i < rayCount; i++)
                    {
                        var next = (i + 1) % rayCount;
                        cell.Clear();
                        if (k == 1)
                        {
                            cell.Add(impact);
                            cell.Add(grid[i, 1]);
                            cell.Add(grid[next, 1]);
                            AddClipped(cell, halfSize, pieces, maxPieces);
                        }
                        else if (k >= 3 && Random.value < 0.35f)
                        {
                            // 外側の大きな破片は、ときどき対角で 2 枚の三角に割って形をばらす。
                            cell.Add(grid[i, k - 1]); cell.Add(grid[i, k]); cell.Add(grid[next, k]);
                            AddClipped(cell, halfSize, pieces, maxPieces);
                            cell.Clear();
                            cell.Add(grid[i, k - 1]); cell.Add(grid[next, k]); cell.Add(grid[next, k - 1]);
                            AddClipped(cell, halfSize, pieces, maxPieces);
                        }
                        else
                        {
                            cell.Add(grid[i, k - 1]); cell.Add(grid[i, k]); cell.Add(grid[next, k]); cell.Add(grid[next, k - 1]);
                            AddClipped(cell, halfSize, pieces, maxPieces);
                        }
                    }
                }

                return pieces;
            }

            static void AddClipped(List<Vector2> polygon, Vector2 halfSize, List<List<Vector2>> pieces, int maxPieces)
            {
                if (pieces.Count >= maxPieces)
                    return;

                var clipped = ClipToRect(polygon, halfSize);
                // 3 mm 角より小さい欠片は見えないので捨てる。
                if (clipped.Count >= 3 && Mathf.Abs(SignedArea(clipped)) > 0.00001f)
                    pieces.Add(clipped);
            }

            /// <summary>Sutherland–Hodgman 法で多角形を窓の長方形（中心原点）に切り取る。</summary>
            static List<Vector2> ClipToRect(List<Vector2> polygon, Vector2 halfSize)
            {
                var result = new List<Vector2>(polygon);
                result = ClipAxis(result, 0, halfSize.x, 1f);
                result = ClipAxis(result, 0, -halfSize.x, -1f);
                result = ClipAxis(result, 1, halfSize.y, 1f);
                result = ClipAxis(result, 1, -halfSize.y, -1f);
                return result;
            }

            // axis 成分が limit の内側（sign=1 なら limit 以下、sign=-1 なら limit 以上）の部分を残す。
            static List<Vector2> ClipAxis(List<Vector2> input, int axis, float limit, float sign)
            {
                var output = new List<Vector2>(input.Count + 2);
                for (var i = 0; i < input.Count; i++)
                {
                    var current = input[i];
                    var previous = input[(i + input.Count - 1) % input.Count];
                    var currentInside = (current[axis] - limit) * sign <= 0f;
                    var previousInside = (previous[axis] - limit) * sign <= 0f;

                    if (currentInside != previousInside)
                    {
                        var ratio = (limit - previous[axis]) / (current[axis] - previous[axis]);
                        output.Add(Vector2.Lerp(previous, current, ratio));
                    }
                    if (currentInside)
                        output.Add(current);
                }
                return output;
            }

            static float SignedArea(List<Vector2> polygon)
            {
                var area = 0f;
                for (var i = 0; i < polygon.Count; i++)
                {
                    var a = polygon[i];
                    var b = polygon[(i + 1) % polygon.Count];
                    area += a.x * b.y - b.x * a.y;
                }
                return area * 0.5f;
            }
        }
    }
}
