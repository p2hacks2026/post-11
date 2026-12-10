using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

namespace KomariAR.Whiteboard
{
    /// <summary>
    /// ホワイトボード用のペン 1 本を表すコンポーネント。
    /// 掴む・投げる・割れるの対象にはしない（XRGrabInteractable を持たず、重力も使わない）。
    /// 手に持たれている間、ペン先で線を書き、後ろの消しゴムで線を消す。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class WhiteboardPen : MonoBehaviour
    {
        static readonly List<WhiteboardPen> s_ActivePens = new List<WhiteboardPen>();

        [Header("参照（WhiteboardBuilder が設定）")]
        [SerializeField] WhiteboardPenColor m_Color = WhiteboardPenColor.Black;
        [SerializeField] Transform m_TipPoint = null;
        [SerializeField] Transform m_EraserPoint = null;
        [SerializeField] MeshRenderer m_ShaftRenderer = null;
        [SerializeField] MeshRenderer m_TipRenderer = null;
        [SerializeField] Transform m_DrawIndicator = null;
        [SerializeField] MeshRenderer m_DrawIndicatorRenderer = null;
        [SerializeField] Transform m_EraseIndicator = null;

        [Header("消しゴムの設定")]
        [Tooltip("消しゴムで線を消す半径 [m]（既定 2.2 cm）")]
        [SerializeField, Range(0.01f, 0.05f)] float m_EraseRadiusMeters = 0.022f;

        InteractorHandedness m_HeldHand = InteractorHandedness.None;
        WhiteboardSurface m_ActiveStrokeBoard;
        WhiteboardSurface.StrokeHandle m_ActiveStroke;

        /// <summary>現在シーン上で有効なペン一覧。</summary>
        public static IReadOnlyList<WhiteboardPen> ActivePens => s_ActivePens;

        public WhiteboardPenColor color => m_Color;
        public bool isHeld => m_HeldHand != InteractorHandedness.None;
        public InteractorHandedness heldHand => m_HeldHand;
        public Vector3 tipWorldPosition => m_TipPoint != null ? m_TipPoint.position : transform.position + transform.up * 0.07f;
        public Vector3 eraserWorldPosition => m_EraserPoint != null ? m_EraserPoint.position : transform.position - transform.up * 0.07f;

        void OnEnable()
        {
            if (!s_ActivePens.Contains(this))
                s_ActivePens.Add(this);
            HideIndicators();
        }

        void OnDisable()
        {
            s_ActivePens.Remove(this);
            EndActiveStroke();
            HideIndicators();
            m_HeldHand = InteractorHandedness.None;
        }

        /// <summary>ペンの色と見た目のマテリアルを設定する（WhiteboardSpawner から生成時に呼ぶ）。</summary>
        public void ApplyColor(WhiteboardPenColor penColor, Material bodyMaterial, Material indicatorMaterial)
        {
            m_Color = penColor;
            if (bodyMaterial != null)
            {
                if (m_ShaftRenderer != null)
                    m_ShaftRenderer.sharedMaterial = bodyMaterial;
                if (m_TipRenderer != null)
                    m_TipRenderer.sharedMaterial = bodyMaterial;
            }

            if (indicatorMaterial != null && m_DrawIndicatorRenderer != null)
                m_DrawIndicatorRenderer.sharedMaterial = indicatorMaterial;
        }

        /// <summary>指定した点からペンの軸（消しゴム端〜ペン先）までの最短距離 [m] を返す。</summary>
        public float DistanceToAxis(Vector3 worldPoint)
        {
            return WhiteboardGeometry.DistancePointToSegment(worldPoint, eraserWorldPosition, tipWorldPosition);
        }

        /// <summary>手で持たれたことを記録する。</summary>
        internal void BeginHold(InteractorHandedness hand)
        {
            m_HeldHand = hand;
            EndActiveStroke();
            HideIndicators();
        }

        /// <summary>手から離されたことを記録し、描いていた線を終えてその場に浮かべる。</summary>
        internal void EndHold()
        {
            m_HeldHand = InteractorHandedness.None;
            EndActiveStroke();
            HideIndicators();
        }

        /// <summary>所属ボードが閉じる・割れるときにペンを安全に破棄する。</summary>
        public void ReleaseAndDestroy()
        {
            EndHold();
            Destroy(gameObject);
        }

        /// <summary>
        /// 手で持っている間、毎フレーム呼ばれ、アクティブなホワイトボードへの描画・消去を行う。
        /// </summary>
        internal void UpdateDrawingAndErasing()
        {
            var boards = WhiteboardSurface.ActiveBoards;
            if (boards.Count == 0)
            {
                EndActiveStroke();
                HideIndicators();
                return;
            }

            var tipPos = tipWorldPosition;
            var eraserPos = eraserWorldPosition;

            WhiteboardSurface bestDrawBoard = null;
            Vector2 drawLocalXY = default;
            Vector3 drawSurfacePos = default;
            var bestDrawDist = float.PositiveInfinity;

            WhiteboardSurface bestEraseBoard = null;
            Vector2 eraseLocalXY = default;
            Vector3 eraseSurfacePos = default;
            var bestEraseDist = float.PositiveInfinity;

            for (var i = 0; i < boards.Count; i++)
            {
                var board = boards[i];
                if (board == null || !board.isActiveAndEnabled)
                    continue;

                if (board.TryProjectForDraw(tipPos, out var candidateDrawXY, out var candidateDrawWorld, out var drawDist) &&
                    drawDist < bestDrawDist)
                {
                    bestDrawDist = drawDist;
                    bestDrawBoard = board;
                    drawLocalXY = candidateDrawXY;
                    drawSurfacePos = candidateDrawWorld;
                }

                if (board.TryProjectForErase(eraserPos, m_EraseRadiusMeters, out var candidateEraseXY, out var candidateEraseWorld, out var eraseDist) &&
                    eraseDist < bestEraseDist)
                {
                    bestEraseDist = eraseDist;
                    bestEraseBoard = board;
                    eraseLocalXY = candidateEraseXY;
                    eraseSurfacePos = candidateEraseWorld;
                }
            }

            // ペンを寝かせて両端が同時に板へ近づいた場合は、より板に近い端を優先する。
            var doErase = bestEraseBoard != null && (bestDrawBoard == null || bestEraseDist < bestDrawDist);
            var doDraw = bestDrawBoard != null && !doErase;

            if (doDraw)
            {
                UpdateDraw(bestDrawBoard, drawLocalXY, drawSurfacePos);
                SetIndicatorActive(m_EraseIndicator, false);
            }
            else if (doErase)
            {
                EndActiveStroke();
                SetIndicatorActive(m_DrawIndicator, false);
                bestEraseBoard.EraseAtLocalPosition(eraseLocalXY, m_EraseRadiusMeters);
                ShowIndicatorOnSurface(m_EraseIndicator, eraseSurfacePos, bestEraseBoard.surfaceRoot.rotation);
            }
            else
            {
                EndActiveStroke();
                HideIndicators();
            }
        }

        void UpdateDraw(WhiteboardSurface board, Vector2 localXY, Vector3 surfaceWorldPos)
        {
            if (m_ActiveStrokeBoard != board || !m_ActiveStroke.isValid)
            {
                EndActiveStroke();
                m_ActiveStrokeBoard = board;
                m_ActiveStroke = board.BeginStroke(m_Color, localXY);
            }
            else
            {
                board.AppendStrokePoint(m_ActiveStroke, localXY);
            }

            ShowIndicatorOnSurface(m_DrawIndicator, surfaceWorldPos, board.surfaceRoot.rotation);
        }

        void EndActiveStroke()
        {
            if (m_ActiveStrokeBoard != null && m_ActiveStroke.isValid)
                m_ActiveStrokeBoard.EndStroke(m_ActiveStroke);

            m_ActiveStrokeBoard = null;
            m_ActiveStroke = default;
        }

        void HideIndicators()
        {
            SetIndicatorActive(m_DrawIndicator, false);
            SetIndicatorActive(m_EraseIndicator, false);
        }

        static void ShowIndicatorOnSurface(Transform indicator, Vector3 worldPos, Quaternion surfaceRotation)
        {
            if (indicator == null)
                return;

            if (!indicator.gameObject.activeSelf)
                indicator.gameObject.SetActive(true);
            indicator.SetPositionAndRotation(worldPos, surfaceRotation);
        }

        static void SetIndicatorActive(Transform indicator, bool active)
        {
            if (indicator != null && indicator.gameObject.activeSelf != active)
                indicator.gameObject.SetActive(active);
        }
    }
}
