using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace KomariAR.FistGrab
{
    /// <summary>
    /// 割れた窓の破片（約 20 枚の薄い四角板）を生成し、跳ねて散りながら 1.2 秒で透明になって消える演出。
    /// 窓本体は FloatingWindow.Close() で破棄されるため、独立したルート GameObject として動作する。
    /// </summary>
    public sealed class WindowShatterEffect : MonoBehaviour
    {
        struct ShardState
        {
            public Transform transform;
            public Vector3 velocity;
            public Vector3 angularAxis;
            public float angularSpeedDegrees;
        }

        static readonly int k_BaseColorId = Shader.PropertyToID("_BaseColor");

        const float k_ShardGravity = 6f;
        const float k_FloorRestitution = 0.35f;
        const float k_FloorFriction = 0.7f;
        const float k_FloorClearance = 0.005f;
        const float k_FadeStartRatio = 0.2f;

        readonly List<ShardState> m_Shards = new List<ShardState>(24);
        readonly List<Mesh> m_Meshes = new List<Mesh>(24);
        Material[] m_Materials;
        Color[] m_InitialColors;
        float m_FloorY;
        float m_Duration = 1.2f;
        float m_Elapsed;
        bool m_Initialized;

        /// <summary>
        /// 窓の姿勢・大きさ・色・衝突速度から破片群を初期化して演出を開始する。
        /// </summary>
        public void Initialize(
            Material baseMaterial,
            Vector3 windowPosition,
            Quaternion windowRotation,
            float width,
            float height,
            Color bodyColor,
            Color titleBarColor,
            Color accentColor,
            Vector3 impactVelocity,
            float floorY,
            int columns,
            int rows,
            float duration)
        {
            if (baseMaterial == null)
            {
                Destroy(gameObject);
                return;
            }

            columns = Mathf.Max(2, columns);
            rows = Mathf.Max(2, rows);
            width = Mathf.Max(0.05f, width);
            height = Mathf.Max(0.05f, height);
            m_FloorY = floorY;
            m_Duration = Mathf.Max(0.1f, duration);
            m_Elapsed = 0f;

            // 破片の見た目が窓の色に近く、かつ個々の破片が識別しやすいよう 3 色を用意する。
            m_InitialColors = new[]
            {
                EnsureVisibleShardColor(bodyColor, 0.92f),
                EnsureVisibleShardColor(titleBarColor, 0.96f),
                EnsureVisibleShardColor(Color.Lerp(bodyColor, accentColor, 0.45f), 0.90f),
            };
            m_Materials = new Material[m_InitialColors.Length];
            for (var i = 0; i < m_Materials.Length; i++)
            {
                m_Materials[i] = new Material(baseMaterial) { name = "WindowShardMat_" + i };
                m_Materials[i].SetColor(k_BaseColorId, m_InitialColors[i]);
            }

            // 窓の平面上に格子点を作り、内側の頂点を少しずらしてひび割れた破片の形にする。
            var grid = BuildJitteredGrid(columns, rows, width, height);
            var horizontalImpact = new Vector3(impactVelocity.x, 0f, impactVelocity.z) * 0.45f;
            var bounceBase = Mathf.Clamp(Mathf.Abs(impactVelocity.y) * 0.35f, 0.4f, 1.1f);

            for (var r = 0; r < rows; r++)
            {
                for (var c = 0; c < columns; c++)
                {
                    var p00 = grid[r * (columns + 1) + c];
                    var p10 = grid[r * (columns + 1) + (c + 1)];
                    var p11 = grid[(r + 1) * (columns + 1) + (c + 1)];
                    var p01 = grid[(r + 1) * (columns + 1) + c];

                    var localCenter = (p00 + p10 + p11 + p01) * 0.25f;
                    var mesh = CreateShardMesh(p00 - localCenter, p10 - localCenter, p11 - localCenter, p01 - localCenter);
                    m_Meshes.Add(mesh);

                    var shardGo = new GameObject($"Shard_{r}_{c}");
                    shardGo.transform.SetParent(transform, false);
                    var worldPos = windowPosition + windowRotation * localCenter;
                    if (worldPos.y < floorY + k_FloorClearance)
                        worldPos.y = floorY + k_FloorClearance;
                    shardGo.transform.SetPositionAndRotation(worldPos, windowRotation);

                    var filter = shardGo.AddComponent<MeshFilter>();
                    filter.sharedMesh = mesh;
                    var meshRenderer = shardGo.AddComponent<MeshRenderer>();
                    meshRenderer.sharedMaterial = PickMaterial(r, rows, c, columns);
                    meshRenderer.shadowCastingMode = ShadowCastingMode.Off;
                    meshRenderer.receiveShadows = false;

                    // 窓の中心から外向きへ散り、少し上に跳ねる初速を付ける。
                    var worldRadial = windowRotation * new Vector3(localCenter.x, localCenter.y * 0.4f, Random.Range(-0.12f, 0.12f));
                    var radialDir = worldRadial.sqrMagnitude > 1e-6f ? worldRadial.normalized : Random.onUnitSphere;
                    var velocity = horizontalImpact
                        + radialDir * Random.Range(0.35f, 1.15f)
                        + Vector3.up * (bounceBase + Random.Range(0.25f, 0.9f));

                    var axis = Random.onUnitSphere;
                    if (axis.sqrMagnitude < 1e-4f)
                        axis = Vector3.right;

                    m_Shards.Add(new ShardState
                    {
                        transform = shardGo.transform,
                        velocity = velocity,
                        angularAxis = axis.normalized,
                        angularSpeedDegrees = Random.Range(180f, 520f),
                    });
                }
            }

            m_Initialized = true;
        }

        void Update()
        {
            if (!m_Initialized)
                return;

            var dt = Time.deltaTime;
            m_Elapsed += dt;
            if (m_Elapsed >= m_Duration)
            {
                Destroy(gameObject);
                return;
            }

            var minY = m_FloorY + k_FloorClearance;
            for (var i = 0; i < m_Shards.Count; i++)
            {
                var shard = m_Shards[i];
                shard.velocity.y -= k_ShardGravity * dt;

                var pos = shard.transform.position + shard.velocity * dt;
                if (pos.y < minY)
                {
                    pos.y = minY;
                    if (shard.velocity.y < 0f)
                    {
                        shard.velocity.y = -shard.velocity.y * k_FloorRestitution;
                        shard.velocity.x *= k_FloorFriction;
                        shard.velocity.z *= k_FloorFriction;
                    }
                }

                shard.transform.position = pos;
                shard.transform.Rotate(shard.angularAxis, shard.angularSpeedDegrees * dt, Space.World);
                m_Shards[i] = shard;
            }

            // 最初の 20% はしっかり見せてから、残りの時間で滑らかに透明にする。
            var normalizedTime = Mathf.Clamp01(m_Elapsed / m_Duration);
            var fadeT = normalizedTime <= k_FadeStartRatio
                ? 0f
                : (normalizedTime - k_FadeStartRatio) / (1f - k_FadeStartRatio);
            var alphaMultiplier = 1f - fadeT * fadeT;

            for (var i = 0; i < m_Materials.Length; i++)
            {
                var color = m_InitialColors[i];
                color.a *= alphaMultiplier;
                m_Materials[i].SetColor(k_BaseColorId, color);
            }
        }

        void OnDestroy()
        {
            for (var i = 0; i < m_Meshes.Count; i++)
            {
                if (m_Meshes[i] != null)
                    Destroy(m_Meshes[i]);
            }
            m_Meshes.Clear();

            if (m_Materials != null)
            {
                for (var i = 0; i < m_Materials.Length; i++)
                {
                    if (m_Materials[i] != null)
                        Destroy(m_Materials[i]);
                }
                m_Materials = null;
            }
        }

        Material PickMaterial(int row, int rows, int col, int cols)
        {
            if (row == rows - 1)
                return m_Materials[1]; // 上段はタイトルバー色
            if (row == 0 || col == 0 || col == cols - 1)
                return ((row + col) % 2 == 0) ? m_Materials[2] : m_Materials[0];
            return m_Materials[0];
        }

        static Vector3[] BuildJitteredGrid(int columns, int rows, float width, float height)
        {
            var points = new Vector3[(rows + 1) * (columns + 1)];
            var cellW = width / columns;
            var cellH = height / rows;
            var halfW = width * 0.5f;
            var halfH = height * 0.5f;

            for (var r = 0; r <= rows; r++)
            {
                for (var c = 0; c <= columns; c++)
                {
                    var x = -halfW + c * cellW;
                    var y = -halfH + r * cellH;
                    if (c > 0 && c < columns)
                        x += Random.Range(-cellW * 0.25f, cellW * 0.25f);
                    if (r > 0 && r < rows)
                        y += Random.Range(-cellH * 0.25f, cellH * 0.25f);
                    points[r * (columns + 1) + c] = new Vector3(x, y, 0f);
                }
            }

            return points;
        }

        static Mesh CreateShardMesh(Vector3 v0, Vector3 v1, Vector3 v2, Vector3 v3)
        {
            var mesh = new Mesh { name = "WindowShardMesh" };
            mesh.vertices = new[] { v0, v1, v2, v3 };
            mesh.triangles = new[] { 0, 2, 1, 0, 3, 2 };
            mesh.normals = new[] { -Vector3.forward, -Vector3.forward, -Vector3.forward, -Vector3.forward };
            mesh.RecalculateBounds();
            return mesh;
        }

        static Color EnsureVisibleShardColor(Color source, float defaultAlpha)
        {
            var alpha = source.a > 0.05f ? source.a : defaultAlpha;
            // 暗い背景やパススルー上でも破片が視認できるよう最低限の明るさを確保する。
            return new Color(
                Mathf.Clamp01(source.r + 0.06f),
                Mathf.Clamp01(source.g + 0.07f),
                Mathf.Clamp01(source.b + 0.09f),
                alpha);
        }
    }
}
