using System.Collections.Generic;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.XR.Hands;

namespace Nspire.Character
{
    /// <summary>
    /// XR Hands (com.unity.xr.hands) の手の位置を NspireTouch に渡す。シーンのどこかに 1 つ置くだけでよい。
    /// XR Hands が入っていないプロジェクトでは、このフォルダはコンパイルされない (エラーにもならない)。
    /// その場合は、アプリ側の手の位置を NspireTouch.SetHand() で渡す。
    /// </summary>
    public class NspireXRHandsTouch : MonoBehaviour
    {
        [Tooltip("空ならシーンから探す")] public NspireTouch touch;
        [Tooltip("手の座標の基準 (XR Origin の Camera Offset)。空なら自動")] public Transform trackingSpace;

        static readonly List<XRHandSubsystem> s_Subsystems = new List<XRHandSubsystem>();
        XRHandSubsystem _hands;

        void Update()
        {
            if (!touch) touch = FindAnyObjectByType<NspireTouch>();
            if (!touch) return;
            if (_hands == null || !_hands.running)
            {
                _hands = null;
                SubsystemManager.GetSubsystems(s_Subsystems);
                foreach (var s in s_Subsystems) if (s.running) { _hands = s; break; }
                if (_hands == null) return;
            }
            if (!trackingSpace)
            {
                var origin = FindAnyObjectByType<XROrigin>();
                if (origin) trackingSpace = origin.CameraFloorOffsetObject ? origin.CameraFloorOffsetObject.transform : origin.transform;
            }
            Feed(NspireHandSide.Left, _hands.leftHand);
            Feed(NspireHandSide.Right, _hands.rightHand);
        }

        void Feed(NspireHandSide side, XRHand hand)
        {
            if (hand.isTracked && Get(hand, XRHandJointID.Palm, out var palm) && Get(hand, XRHandJointID.IndexTip, out var index)
                && Get(hand, XRHandJointID.MiddleTip, out var middle) && Get(hand, XRHandJointID.ThumbTip, out var thumb))
                touch.SetHand(side, palm, index, middle, thumb);
            // 見えない間は何も渡さない → 0.2 秒で離したことになる (一瞬見失っただけなら、つまんだまま)
        }

        bool Get(XRHand hand, XRHandJointID id, out Vector3 world)
        {
            world = default;
            if (!hand.GetJoint(id).TryGetPose(out var pose)) return false;
            world = trackingSpace ? trackingSpace.TransformPoint(pose.position) : pose.position;
            return true;
        }
    }
}
