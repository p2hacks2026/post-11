using UnityEngine;

namespace KomariAR.WristMenu
{
    /// <summary>
    /// 鍵の輪（ランドルト環）・進捗円弧・視線の印のメッシュをコードから生成するユーティリティ。
    /// 外部アセットに依存せず、すべてローカル XY 平面（法線 -Z 向き＝頭側向き）で生成する。
    /// </summary>
    public static class WristMenuMeshUtility
    {
        /// <summary>
        /// 切れ目が 1 か所ある C の字の輪（ランドルト環）メッシュを生成する。
        /// 角度 0°（右方向）を中心に gapAngleDeg 分の切れ目を空ける。
        /// </summary>
        public static Mesh CreateLandoltRingMesh(
            float innerRadius,
            float outerRadius,
            float gapAngleDeg,
            int segments)
        {
            var clampedGap = Mathf.Clamp(gapAngleDeg, 5f, 180f);
            var startDeg = clampedGap * 0.5f;
            var endDeg = 360f - clampedGap * 0.5f;
            var mesh = new Mesh { name = "WristLandoltRingMesh" };
            FillArcMesh(mesh, innerRadius, outerRadius, startDeg, endDeg, Mathf.Max(8, segments));
            return mesh;
        }

        /// <summary>
        /// 指定角度区間（startAngleDeg から endAngleDeg まで反時計回り、start &lt; end）の円弧メッシュを構築・更新する。
        /// バッファ再利用版として進捗円弧の毎フレーム更新にも使える。
        /// </summary>
        public static void FillArcMesh(
            Mesh mesh,
            float innerRadius,
            float outerRadius,
            float startAngleDeg,
            float endAngleDeg,
            int segments,
            Vector3[] verticesBuffer = null,
            Vector3[] normalsBuffer = null,
            int[] trianglesBuffer = null)
        {
            var segCount = Mathf.Max(1, segments);
            var sweepDeg = endAngleDeg - startAngleDeg;
            if (sweepDeg <= 1e-4f || outerRadius <= innerRadius)
            {
                mesh.Clear();
                return;
            }

            var vertexCount = (segCount + 1) * 2;
            var indexCount = segCount * 6;

            var vertices = verticesBuffer != null && verticesBuffer.Length == vertexCount
                ? verticesBuffer
                : new Vector3[vertexCount];
            var normals = normalsBuffer != null && normalsBuffer.Length == vertexCount
                ? normalsBuffer
                : new Vector3[vertexCount];
            var triangles = trianglesBuffer != null && trianglesBuffer.Length == indexCount
                ? trianglesBuffer
                : new int[indexCount];

            for (var i = 0; i <= segCount; i++)
            {
                var progress = (float)i / segCount;
                var angleRad = Mathf.Lerp(startAngleDeg, endAngleDeg, progress) * Mathf.Deg2Rad;
                var cos = Mathf.Cos(angleRad);
                var sin = Mathf.Sin(angleRad);

                var vertexIndex = i * 2;
                vertices[vertexIndex] = new Vector3(cos * innerRadius, sin * innerRadius, 0f);
                vertices[vertexIndex + 1] = new Vector3(cos * outerRadius, sin * outerRadius, 0f);
                normals[vertexIndex] = Vector3.back;
                normals[vertexIndex + 1] = Vector3.back;
            }

            for (var i = 0; i < segCount; i++)
            {
                var vertexIndex = i * 2;
                var triangleIndex = i * 6;
                // -Z 向き（頭側向き）の表面になる時計回りワインディング
                triangles[triangleIndex] = vertexIndex;
                triangles[triangleIndex + 1] = vertexIndex + 2;
                triangles[triangleIndex + 2] = vertexIndex + 3;

                triangles[triangleIndex + 3] = vertexIndex;
                triangles[triangleIndex + 4] = vertexIndex + 3;
                triangles[triangleIndex + 5] = vertexIndex + 1;
            }

            mesh.Clear();
            mesh.vertices = vertices;
            mesh.normals = normals;
            mesh.triangles = triangles;
            mesh.RecalculateBounds();
        }

        /// <summary>
        /// 視線の印として使う塗りつぶし円（ディスク）メッシュを生成する。
        /// </summary>
        public static Mesh CreateDiscMesh(float radius, int segments)
        {
            var segCount = Mathf.Max(8, segments);
            var vertices = new Vector3[segCount + 1];
            var normals = new Vector3[segCount + 1];
            var triangles = new int[segCount * 3];

            vertices[0] = Vector3.zero;
            normals[0] = Vector3.back;

            for (var i = 0; i < segCount; i++)
            {
                var rad = (float)i / segCount * Mathf.PI * 2f;
                vertices[i + 1] = new Vector3(Mathf.Cos(rad) * radius, Mathf.Sin(rad) * radius, 0f);
                normals[i + 1] = Vector3.back;
            }

            for (var i = 0; i < segCount; i++)
            {
                var curr = i + 1;
                var next = i == segCount - 1 ? 1 : i + 2;
                var tri = i * 3;
                triangles[tri] = 0;
                triangles[tri + 1] = next;
                triangles[tri + 2] = curr;
            }

            var mesh = new Mesh { name = "WristGazeDiscMesh" };
            mesh.vertices = vertices;
            mesh.normals = normals;
            mesh.triangles = triangles;
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
