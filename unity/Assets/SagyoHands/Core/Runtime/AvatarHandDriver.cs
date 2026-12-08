using System.Collections.Generic;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.XR.Hands;

namespace Sagyo.Hands
{
    /// <summary>
    /// XR Hands のトラッキング結果でアバター風の手モデルを動かす。
    /// VRChat と同じく「関節の回転だけ」をボーンに流すので、モデル側の指の長さ・太さ (プロポーション) が保たれる。
    /// 依存: com.unity.xr.hands のみ (PICO / Quest / OpenXR どれでも XRHandSubsystem が動けば使える)。
    /// </summary>
    [DefaultExecutionOrder(100)]
    public class AvatarHandDriver : MonoBehaviour
    {
        [Tooltip("どちらの手か")]
        public Handedness handedness = Handedness.Left;

        [Tooltip("手首ボーン (L_Wrist / R_Wrist)")]
        public Transform wrist;

        [Tooltip("XRHandJointID の順番 (Wrist, Palm, ThumbMetacarpal ...) に並べた 26 個のボーン。空なら名前から自動検索")]
        public Transform[] joints = new Transform[0];

        [Tooltip("トラッキング空間の基準。空なら XR Origin の Camera Offset を自動で使う")]
        public Transform trackingSpace;

        [Tooltip("オン: 実際の手の骨の長さに合わせて伸縮する (Unity標準の挙動)。オフ: モデルの体型を保つ (VRChat風)")]
        public bool matchRealBoneLengths;

        [Tooltip("手を見失ったら非表示にする")]
        public bool hideWhenUntracked = true;

        [Tooltip("見失ってから非表示にするまでの秒数 (一瞬のロストでちらつかないように)")]
        public float untrackedGraceSeconds = 0.25f;

        [Tooltip("手の大きさの倍率")]
        public float handScale = 1f;

        static readonly List<XRHandSubsystem> s_Subsystems = new List<XRHandSubsystem>();
        XRHandSubsystem _subsystem;
        Renderer[] _renderers;
        Vector3[] _bindLocalPositions;
        Vector3 _bindWristScale = Vector3.one;
        float _lastTrackedTime = float.NegativeInfinity;
        bool _visible = true;

        const int JointCount = 26;   // XRHandJointID.Wrist .. LittleTip

        public bool IsTracked { get; private set; }

        void Awake()
        {
            EnsureJoints();
            _renderers = GetComponentsInChildren<Renderer>(true);
            _bindLocalPositions = new Vector3[joints.Length];
            for (int i = 0; i < joints.Length; i++)
                if (joints[i] != null) _bindLocalPositions[i] = joints[i].localPosition;
            if (wrist != null) _bindWristScale = wrist.localScale;
        }

        void OnEnable()
        {
            if (hideWhenUntracked && Application.isPlaying) SetVisible(false);
        }

        void OnDisable() => Unsubscribe();

        void Update()
        {
            if (_subsystem == null || !_subsystem.running) FindSubsystem();
            if (hideWhenUntracked && _visible && Time.unscaledTime - _lastTrackedTime > untrackedGraceSeconds)
                SetVisible(false);
        }

        void FindSubsystem()
        {
            SubsystemManager.GetSubsystems(s_Subsystems);
            foreach (var s in s_Subsystems)
            {
                if (!s.running) continue;
                if (s == _subsystem) return;
                Unsubscribe();
                _subsystem = s;
                _subsystem.updatedHands += OnUpdatedHands;
                return;
            }
        }

        void Unsubscribe()
        {
            if (_subsystem != null) _subsystem.updatedHands -= OnUpdatedHands;
            _subsystem = null;
        }

        void OnUpdatedHands(XRHandSubsystem subsystem, XRHandSubsystem.UpdateSuccessFlags flags, XRHandSubsystem.UpdateType type)
        {
            bool left = handedness == Handedness.Left;
            var hand = left ? subsystem.leftHand : subsystem.rightHand;
            var rootFlag = left ? XRHandSubsystem.UpdateSuccessFlags.LeftHandRootPose : XRHandSubsystem.UpdateSuccessFlags.RightHandRootPose;
            var jointFlag = left ? XRHandSubsystem.UpdateSuccessFlags.LeftHandJoints : XRHandSubsystem.UpdateSuccessFlags.RightHandJoints;

            IsTracked = hand.isTracked && (flags & rootFlag) != 0;
            if (!IsTracked) return;

            _lastTrackedTime = Time.unscaledTime;
            if (!_visible) SetVisible(true);
            ApplyRoot(hand.rootPose);
            if ((flags & jointFlag) != 0) ApplyJoints(hand);
        }

        void ApplyRoot(Pose rootPose)
        {
            if (wrist == null) return;
            var space = ResolveTrackingSpace();
            if (space != null)
                wrist.SetPositionAndRotation(space.TransformPoint(rootPose.position), space.rotation * rootPose.rotation);
            else
                wrist.SetPositionAndRotation(rootPose.position, rootPose.rotation);
            wrist.localScale = _bindWristScale * handScale;
        }

        void ApplyJoints(XRHand hand)
        {
            // Wrist(index 0) はルートで処理済み。残りは「親関節から見た回転」をそのままボーンに入れる。
            for (int i = 1; i < JointCount && i < joints.Length; i++)
            {
                var bone = joints[i];
                if (bone == null) continue;
                var id = XRHandJointIDUtility.FromIndex(i);
                if (!hand.GetJoint(id).TryGetPose(out var pose)) continue;
                if (!hand.GetJoint(ParentOf(id)).TryGetPose(out var parentPose)) continue;

                var inv = Quaternion.Inverse(parentPose.rotation);
                bone.localRotation = inv * pose.rotation;
                bone.localPosition = matchRealBoneLengths ? inv * (pose.position - parentPose.position) : _bindLocalPositions[i];
            }
        }

        /// <summary>OpenXR の手の骨格での親関節。</summary>
        public static XRHandJointID ParentOf(XRHandJointID id)
        {
            switch (id)
            {
                case XRHandJointID.Palm:
                case XRHandJointID.ThumbMetacarpal:
                case XRHandJointID.IndexMetacarpal:
                case XRHandJointID.MiddleMetacarpal:
                case XRHandJointID.RingMetacarpal:
                case XRHandJointID.LittleMetacarpal:
                    return XRHandJointID.Wrist;
                default:
                    return (XRHandJointID)((int)id - 1);
            }
        }

        Transform ResolveTrackingSpace()
        {
            if (trackingSpace != null) return trackingSpace;
            var origin = FindAnyObjectByType<XROrigin>();
            if (origin != null)
                trackingSpace = origin.CameraFloorOffsetObject != null ? origin.CameraFloorOffsetObject.transform : origin.transform;
            return trackingSpace;
        }

        void SetVisible(bool visible)
        {
            _visible = visible;
            if (_renderers == null) return;
            foreach (var r in _renderers)
                if (r != null) r.enabled = visible;
        }

        /// <summary>ボーン名 (例: L_IndexProximal) から関節を自動で割り当てる。</summary>
        public void EnsureJoints()
        {
            if (wrist == null) return;
            if (joints != null && joints.Length == JointCount && joints[0] != null) return;
            joints = new Transform[JointCount];
            var all = wrist.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < JointCount; i++)
            {
                string key = XRHandJointIDUtility.FromIndex(i).ToString();
                foreach (var t in all)
                {
                    if (t.name.EndsWith(key)) { joints[i] = t; break; }
                }
            }
        }
    }
}
