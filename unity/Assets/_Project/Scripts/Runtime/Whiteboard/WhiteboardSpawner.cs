using System.Collections.Generic;
using UnityEngine;

namespace KomariAR.Whiteboard
{
    /// <summary>
    /// 頭の正面にホワイトボードと 5 色のペンを出すコンポーネント。
    /// 丸いメニューやエディターのメニュー・Inspector ボタンから SpawnInFront() を呼んで使う。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class WhiteboardSpawner : MonoBehaviour
    {
        [Header("生成するもの（WhiteboardBuilder が設定）")]
        [SerializeField] WhiteboardSurface m_WhiteboardPrefab = null;
        [SerializeField] WhiteboardPen m_PenPrefab = null;
        [Tooltip("5 色分のペン本体マテリアル（Black, Red, Blue, Green, Orange の順）")]
        [SerializeField] Material[] m_PenBodyMaterials = null;
        [Tooltip("5 色分のペン先インジケーターマテリアル（Black, Red, Blue, Green, Orange の順）")]
        [SerializeField] Material[] m_PenIndicatorMaterials = null;
        [Tooltip("生成位置の基準になる頭（カメラ）。空なら Camera.main を使う")]
        [SerializeField] Transform m_Head = null;

        [Header("配置と上限")]
        [Tooltip("頭からホワイトボードまでの水平距離 [m]（既定 0.80 m）")]
        [SerializeField, Min(0.3f)] float m_Distance = 0.80f;
        [Tooltip("目線からの高さのずれ [m]。マイナスで目線より少し下（既定 -0.08 m）")]
        [SerializeField] float m_HeightOffset = -0.08f;
        [Tooltip("同時に出せるホワイトボードの上限枚数（既定 3 枚）")]
        [SerializeField, Range(1, 5)] int m_MaxBoards = 3;

        [Header("5 本のペンの並び（ボード中心からのローカル位置 [m]）")]
        [Tooltip("ボード中心からペンの並び中心までの Y オフセット [m]（ボード下端より下）")]
        [SerializeField] float m_PenRowLocalY = -0.375f;
        [Tooltip("ボード面から手前側（-Z）へずらす距離 [m]")]
        [SerializeField] float m_PenRowLocalZ = -0.04f;
        [Tooltip("隣り合うペンの横間隔 [m]（既定 7.5 cm）")]
        [SerializeField, Min(0.03f)] float m_PenSpacing = 0.075f;

        readonly List<WhiteboardSurface> m_SpawnedBoards = new List<WhiteboardSurface>(4);

        /// <summary>現在シーンに残っている生成済みホワイトボード枚数。</summary>
        public int activeBoardCount
        {
            get
            {
                PruneDestroyedBoards();
                return m_SpawnedBoards.Count;
            }
        }

        /// <summary>
        /// 頭の正面（0.8 m 程度、目線より少し下）にホワイトボードを 1 枚出し、
        /// その下側に 5 色のペンを並べる。上限（既定 3 枚）に達している場合は生成しない。
        /// </summary>
        [ContextMenu("正面にホワイトボードを出す (SpawnInFront)")]
        public void SpawnInFront()
        {
            if (m_WhiteboardPrefab == null || m_PenPrefab == null)
            {
                Debug.LogWarning("[KomariAR] WhiteboardSpawner: ホワイトボードまたはペンのプレハブが未設定です。", this);
                return;
            }

            PruneDestroyedBoards();
            if (m_SpawnedBoards.Count >= m_MaxBoards)
            {
                Debug.Log($"[KomariAR] WhiteboardSpawner: 上限（{m_MaxBoards}枚）に達しているため生成しません。");
                return;
            }

            var head = ResolveHead();
            var headPosition = head != null ? head.position : transform.position;
            var headForward = head != null ? head.forward : transform.forward;

            // 視線の上下に左右されないよう、水平面に投影した正面方向を使う。
            var flatForward = Vector3.ProjectOnPlane(headForward, Vector3.up);
            if (flatForward.sqrMagnitude < 1e-6f)
                flatForward = Vector3.forward;
            flatForward.Normalize();

            var right = Vector3.Cross(Vector3.up, flatForward).normalized;
            var position = headPosition + flatForward * m_Distance + Vector3.up * m_HeightOffset;
            position = OffsetIfOverlappingExisting(position, right, flatForward);

            // World Space Canvas は +Z が奥なので「頭→ボード」方向を forward にする。
            var lookDir = position - headPosition;
            if (lookDir.sqrMagnitude < 1e-6f)
                lookDir = flatForward;
            var rotation = Quaternion.LookRotation(lookDir.normalized, Vector3.up);

            var board = Instantiate(m_WhiteboardPrefab, position, rotation);
            board.name = $"WhiteboardWindow_{m_SpawnedBoards.Count + 1}";
            m_SpawnedBoards.Add(board);

            SpawnPensForBoard(board);

            Debug.Log(
                $"[KomariAR] WhiteboardSpawner 生成: boards={m_SpawnedBoards.Count}/{m_MaxBoards} pos=({position.x:F2}, {position.y:F2}, {position.z:F2}) pens={WhiteboardColorPalette.ColorCount}");
        }

        void SpawnPensForBoard(WhiteboardSurface board)
        {
            var boardTransform = board.transform;
            var halfSpan = (WhiteboardColorPalette.ColorCount - 1) * 0.5f;

            for (var i = 0; i < WhiteboardColorPalette.ColorCount; i++)
            {
                var color = (WhiteboardPenColor)i;
                var localPos = new Vector3((i - halfSpan) * m_PenSpacing, m_PenRowLocalY, m_PenRowLocalZ);
                var worldPos = boardTransform.TransformPoint(localPos);
                var worldRot = boardTransform.rotation;

                var pen = Instantiate(m_PenPrefab, worldPos, worldRot);
                pen.name = $"WhiteboardPen_{WhiteboardColorPalette.GetAssetKey(color)}";

                var bodyMat = ResolveMaterial(m_PenBodyMaterials, i);
                var indicatorMat = ResolveMaterial(m_PenIndicatorMaterials, i);
                pen.ApplyColor(color, bodyMat, indicatorMat);
                board.RegisterPen(pen);
            }
        }

        Vector3 OffsetIfOverlappingExisting(Vector3 basePosition, Vector3 right, Vector3 forward)
        {
            var candidate = basePosition;
            for (var attempt = 0; attempt < m_MaxBoards; attempt++)
            {
                var overlaps = false;
                for (var i = 0; i < m_SpawnedBoards.Count; i++)
                {
                    var existing = m_SpawnedBoards[i];
                    if (existing != null && Vector3.SqrMagnitude(existing.transform.position - candidate) < 0.01f)
                    {
                        overlaps = true;
                        break;
                    }
                }

                if (!overlaps)
                    return candidate;

                // 同じ立ち位置から続けて呼んだときも重なって見えないよう少しずらす。
                candidate += right * 0.06f - forward * 0.04f;
            }

            return candidate;
        }

        void PruneDestroyedBoards()
        {
            for (var i = m_SpawnedBoards.Count - 1; i >= 0; i--)
            {
                if (m_SpawnedBoards[i] == null)
                    m_SpawnedBoards.RemoveAt(i);
            }
        }

        Transform ResolveHead()
        {
            if (m_Head == null && Camera.main != null)
                m_Head = Camera.main.transform;
            return m_Head;
        }

        static Material ResolveMaterial(Material[] materials, int index)
        {
            if (materials == null || materials.Length == 0)
                return null;
            if (index < 0 || index >= materials.Length)
                index = 0;
            return materials[index];
        }
    }
}
