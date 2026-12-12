using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Inspire.Consult;
using Inspire.Consult.Core;
using TMPro;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.XR.Hands;
using NQuaternion = System.Numerics.Quaternion;
using NVector3 = System.Numerics.Vector3;

namespace KomariAR
{
    /// <summary>
    /// 頬杖・首かしげ・天を仰ぐを判定して、丸いメニューの「相談」と同じ相談開始（ConsultWindowBridge.ShowAndOpenConsult）を呼ぶ。
    /// 1 秒に 10 回、頭（カメラ）と両手（XR Hands）の位置を集めて CheekRestDetector と HeadGestureDetector に渡す。
    /// デバッグをオンにすると、デバッグ用の窓に途中経過を出し、姿勢を CSV に残し、「印」と試験モードを使える。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class CheekRestTrigger : MonoBehaviour
    {
        [Tooltip("相談の窓。ここから ConsultController を取る")]
        [SerializeField] ConsultWindowBridge m_ConsultWindow;

        [Tooltip("頭（メインカメラ）。空なら Camera.main")]
        [SerializeField] Transform m_Head;

        [Tooltip("手の関節の基準。空なら XR Origin の Camera Offset")]
        [SerializeField] Transform m_TrackingSpace;

        [Tooltip("音声入力（ブラウザのマイク）。聞き取りの途中は相談を開かない。空なら探す")]
        [SerializeField] VoiceInput m_VoiceInput;

        [Tooltip("判定に使う値。実行中に変えるとすぐ効く。シーンを作り直すとコードの初期値（CheekRestSettings）に戻るので、決まった値はコードに書く")]
        [SerializeField] CheekRestSettings m_Settings = new CheekRestSettings();

        [Tooltip("首かしげ・天を仰ぐの判定に使う値。シーンを作り直すとコードの初期値（HeadGestureSettings）に戻るので、決まった値はコードに書く")]
        [SerializeField] HeadGestureSettings m_HeadGestureSettings = new HeadGestureSettings();

        [Header("使う動作（発表中に誤反応が多い動作だけ切れる）")]
        [SerializeField] bool m_UseCheekRest = true;
        [SerializeField] bool m_UseTilt = true;
        [SerializeField] bool m_UseLookUp = true;

        [Tooltip("判定の間隔（秒）。CSV の再生と結果をそろえるため、0.1（1 秒に 10 回）のままにする")]
        [SerializeField] float m_IntervalSeconds = 0.1f;

        [Header("デバッグ（発表用ビルドではオフにする）")]
        [Tooltip("オン: デバッグ用の窓・CSV・印・試験モードを使う。オフ: 窓を隠し、試験モードも切る。シーンを作り直すと WindowPrototypeBuilder の k_CheekRestDebug の値になる")]
        [SerializeField] bool m_Debug = true;

        [Tooltip("起動したときに試験モード（反応しても相談を開かない）にする。デバッグがオフなら使わない")]
        [SerializeField] bool m_TestModeOnStart = true;

        [SerializeField] GameObject m_DebugWindow;
        [SerializeField] TextMeshProUGUI m_StatusLabel;
        [SerializeField] TextMeshProUGUI m_ReactionLabel;
        [SerializeField] TextMeshProUGUI m_MarkerLabel;
        [SerializeField] TextMeshProUGUI m_TestModeLabel;

        /// <summary>デバッグ用の窓を置く位置（頭から見た向き・距離・高さ）。目の高さなので、相談の窓（右・少し下）と MacLink のパネル（左下）に重ならない。</summary>
        public const float DebugWindowYawDegrees = -16f;
        public const float DebugWindowDistanceMeters = 0.62f;
        public const float DebugWindowHeightOffsetMeters = 0f;

        /// <summary>頬杖で相談を開くとき、相談の窓が視線からこの角度より外れていたら目の前に持ってくる。</summary>
        const float k_ConsultOutOfViewDegrees = 35f;
        const float k_TrackingWaitSeconds = 3f;
        const float k_ReactionShowSeconds = 2f;
        const int k_JointCount = 26;
        const int k_CsvFlushRows = 10;

        static readonly List<XRHandSubsystem> s_Subsystems = new List<XRHandSubsystem>();

        /// <summary>相談を開くきっかけになった動作。</summary>
        enum StuckCue
        {
            None,
            CheekLeft,
            CheekRight,
            Tilt,
            LookUp,
        }

        readonly StringBuilder m_Status = new StringBuilder(1024);
        CheekRestDetector m_Detector;
        HeadGestureDetector m_HeadGestures;
        CheekRestGate m_Gate;
        XRHandSubsystem m_Hands;
        StreamWriter m_Csv;
        bool m_CsvFailed;
        int m_CsvRows;
        double m_NextTick;
        double m_ReactionUntil;
        int m_TickCount;
        int m_Marker;
        int m_ReactionCount;
        bool m_TestMode;
        float m_LeftLostSeconds;
        float m_RightLostSeconds;
        StuckCue m_LastCue;
        string m_LastOutcome = string.Empty;

        /// <summary>試験モード：反応しても相談を開かず、デバッグ用の窓に「反応」と出すだけ。</summary>
        public bool testMode => m_Debug && m_TestMode;

        /// <summary>
        /// デバッグ用の窓・CSV・印・試験モードを使うか。設定の「開発者」タブから実行中に切り替える。
        /// 入れたときは試験モードを切って始める（相談は開くまま、途中経過だけを見せる）。
        /// </summary>
        public bool debugEnabled
        {
            get => m_Debug;
            set
            {
                if (m_Debug == value)
                    return;

                m_Debug = value;
                m_TestMode = false;
                m_ReactionUntil = 0;
                if (m_ReactionLabel != null)
                    m_ReactionLabel.text = string.Empty;
                if (!value)
                    CloseCsv();
                RefreshButtonLabels();

                if (m_DebugWindow == null)
                    return;
                m_DebugWindow.SetActive(value);
                if (value)
                    PlaceDebugWindowInFrontOfHead();
            }
        }

        /// <summary>頬杖で相談を開くか。</summary>
        public bool useCheekRest
        {
            get => m_UseCheekRest;
            set => m_UseCheekRest = value;
        }

        /// <summary>首かしげで相談を開くか。</summary>
        public bool useTilt
        {
            get => m_UseTilt;
            set => m_UseTilt = value;
        }

        /// <summary>天を仰ぐで相談を開くか。</summary>
        public bool useLookUp
        {
            get => m_UseLookUp;
            set => m_UseLookUp = value;
        }

        void Awake()
        {
            m_Detector = new CheekRestDetector(m_Settings);
            m_HeadGestures = new HeadGestureDetector(m_HeadGestureSettings);
            m_Gate = new CheekRestGate(m_Settings);
            m_TestMode = m_TestModeOnStart;
        }

        IEnumerator Start()
        {
            if (m_DebugWindow != null)
                m_DebugWindow.SetActive(m_Debug);
            if (m_ReactionLabel != null)
                m_ReactionLabel.text = string.Empty;
            RefreshButtonLabels();

            if (!m_Debug || m_DebugWindow == null)
                yield break;

            // シーンでは部屋の原点から置いてあるので、頭の位置が入るのを待ってから頭の前に置き直す（相談の窓と同じ）。
            var deadline = Time.realtimeSinceStartup + k_TrackingWaitSeconds;
            while (Time.realtimeSinceStartup < deadline)
            {
                var head = ResolveHead();
                if (head != null && head.localPosition.sqrMagnitude > 1e-6f)
                    break;
                yield return null;
            }

            yield return null;
            PlaceDebugWindowInFrontOfHead();
        }

        void OnDisable() => CloseCsv();

        void OnApplicationPause(bool paused)
        {
            if (paused && m_Csv != null)
                m_Csv.Flush();
        }

        void Update()
        {
            double now = Time.realtimeSinceStartupAsDouble;
            if (m_ReactionUntil > 0 && now >= m_ReactionUntil)
            {
                m_ReactionUntil = 0;
                if (m_ReactionLabel != null)
                    m_ReactionLabel.text = string.Empty;
            }

            WatchTracking();
            if (now < m_NextTick)
                return;
            m_NextTick += m_IntervalSeconds;
            if (m_NextTick <= now)
                m_NextTick = now + m_IntervalSeconds;
            Tick(now);
        }

        /// <summary>「印」ボタン。押すたびに番号を 1 増やし、CSV の marker 列に入れる。</summary>
        public void AddMarker()
        {
            m_Marker++;
            RefreshButtonLabels();
        }

        /// <summary>試験モードのボタン。</summary>
        public void ToggleTestMode()
        {
            if (!m_Debug)
                return;
            m_TestMode = !m_TestMode;
            RefreshButtonLabels();
            Debug.Log($"[CheekRest] test_mode={(m_TestMode ? "on" : "off")}");
        }

        void Tick(double now)
        {
            var frame = new CheekRestFrame
            {
                Time = now,
                Marker = m_Marker,
                TestMode = testMode,
                Head = ReadHead(),
                Left = ReadHand(Handedness.Left),
                Right = ReadHand(Handedness.Right),
            };

            // 前回の判定から、手首か手のひらが取れなかった時間。今回取れていなければ判定のほうで見失いとして扱う。
            frame.Left.Sample.LostSeconds = frame.Left.Sample.IsTracked ? m_LeftLostSeconds : 0f;
            frame.Right.Sample.LostSeconds = frame.Right.Sample.IsTracked ? m_RightLostSeconds : 0f;
            m_LeftLostSeconds = 0f;
            m_RightLostSeconds = 0f;

            var fired = m_Detector.Update(now, frame.Head, frame.Left.Sample, frame.Right.Sample);
            frame.Left.Status = m_Detector.Left;
            frame.Right.Status = m_Detector.Right;
            frame.HeadGestures = new HeadGestureFrame
            {
                Fired = m_HeadGestures.Update(now, frame.Head),
                TiltDegrees = m_HeadGestures.TiltDegrees,
                LookUpDegrees = m_HeadGestures.LookUpDegrees,
                HeadSpread = m_HeadGestures.HeadSpread,
                Tilt = m_HeadGestures.Tilt,
                LookUp = m_HeadGestures.LookUp,
            };

            var controller = m_ConsultWindow != null ? m_ConsultWindow.controller : null;
            bool isIdle = controller == null || controller.CurrentState == ConsultState.Idle;
            bool consent = controller != null && controller.HasFullConsent && m_ConsultWindow.hasConsent;
            // 反応で相談を開くと状態が変わるので、判定したときの状態を先に残す。
            frame.ConsultState = controller != null ? controller.CurrentState.ToString() : "None";
            m_Gate.Observe(now, isIdle);

            frame.Fired = fired;
            var cue = ChooseCue(fired, frame.HeadGestures.Fired);
            frame.Outcome = cue != StuckCue.None ? React(now, cue, controller, isIdle, consent) : string.Empty;
            frame.Consent = consent;
            frame.CooldownRemaining = m_Gate.CooldownRemaining(now);

            if (!m_Debug)
                return;
            WriteCsv(frame);
            if (m_TickCount++ % 2 == 0)
                RefreshStatus(frame);
        }

        /// <summary>同じ回に重なったら頬杖を先にする。どれで開いても 1 回だけ。オフにした動作は記録だけ残して使わない。</summary>
        StuckCue ChooseCue(CheekRestHand cheek, HeadGesture head)
        {
            if (m_UseCheekRest && cheek == CheekRestHand.Left) return StuckCue.CheekLeft;
            if (m_UseCheekRest && cheek == CheekRestHand.Right) return StuckCue.CheekRight;
            if (m_UseTilt && head == HeadGesture.Tilt) return StuckCue.Tilt;
            if (m_UseLookUp && head == HeadGesture.LookUp) return StuckCue.LookUp;
            return StuckCue.None;
        }

        string React(double now, StuckCue cue, ConsultController controller, bool isIdle, bool consent)
        {
            string outcome;
            if (testMode)
                outcome = "test";
            else if (controller == null)
                outcome = "no_controller";
            else if (!m_Gate.CanOpen(now, isIdle, consent))
                outcome = !isIdle ? "not_idle" : !consent ? "no_consent" : "cooldown";
            else if (IsVoiceInputListening())
                outcome = "voice_busy";
            else
            {
                BringConsultWindowIntoView();
                // 割れて隠れた窓は正面へ出し直してから開く。
                m_ConsultWindow.ShowAndOpenConsult();
                outcome = "opened";
            }

            m_ReactionCount++;
            m_LastCue = cue;
            m_LastOutcome = outcome;
            Debug.Log($"[CheekRest] reaction cue={cue} outcome={outcome}");

            if (m_Debug && m_ReactionLabel != null)
            {
                m_ReactionLabel.text = $"反応：{CueText(cue)}\n<size=55%>{OutcomeText(outcome)}</size>";
                m_ReactionUntil = now + k_ReactionShowSeconds;
            }
            return outcome;
        }

        HeadPose ReadHead()
        {
            var head = ResolveHead();
            if (head == null)
                return new HeadPose(NVector3.Zero, NQuaternion.Identity);
            return new HeadPose(ToN(head.position), ToN(head.rotation));
        }

        Transform ResolveHead()
        {
            if (m_Head == null && Camera.main != null)
                m_Head = Camera.main.transform;
            return m_Head;
        }

        /// <summary>
        /// ブラウザの音声入力が聞き取りの途中か。相談を開くとマイクを取り上げるので、話している途中の言葉が消え、
        /// 続きが相談の質問になってしまう。そのあいだは開かない。
        /// </summary>
        bool IsVoiceInputListening()
        {
            if (m_VoiceInput == null)
                m_VoiceInput = FindAnyObjectByType<VoiceInput>();
            return m_VoiceInput != null && m_VoiceInput.state == VoiceInput.State.Listening;
        }

        /// <summary>
        /// ボタンと違い、頬杖では本人が相談の窓を見ているとは限らない。
        /// 視線から大きく外れていたら、開く前に目の前（起動時と同じ位置）へ持ってくる。
        /// </summary>
        void BringConsultWindowIntoView()
        {
            var head = ResolveHead();
            if (head == null || m_ConsultWindow == null)
                return;

            var toWindow = m_ConsultWindow.transform.position - head.position;
            if (Vector3.Angle(head.forward, toWindow) <= k_ConsultOutOfViewDegrees)
                return;

            m_ConsultWindow.PlaceInFrontOfHead();
            Debug.Log("[CheekRest] consult window moved into view");
        }

        void PlaceDebugWindowInFrontOfHead()
        {
            var head = ResolveHead();
            if (head == null)
                return;

            var flatForward = Vector3.ProjectOnPlane(head.forward, Vector3.up);
            if (flatForward.sqrMagnitude < 1e-6f)
                flatForward = Vector3.forward;
            flatForward.Normalize();

            var direction = Quaternion.AngleAxis(DebugWindowYawDegrees, Vector3.up) * flatForward;
            var position = head.position + direction * DebugWindowDistanceMeters + Vector3.up * DebugWindowHeightOffsetMeters;
            m_DebugWindow.transform.SetPositionAndRotation(position, Quaternion.LookRotation(position - head.position, Vector3.up));
        }

        CheekRestHandFrame ReadHand(Handedness handedness)
        {
            var nan = new NVector3(float.NaN);
            var frame = new CheekRestHandFrame
            {
                Sample = new HandSample { Wrist = nan, Palm = nan },
                PalmRotation = NQuaternion.Identity,
                IndexBase = nan,
                MiddleBase = nan,
                RingBase = nan,
                LittleBase = nan,
            };

            if (m_Hands == null || !m_Hands.running)
                FindSubsystem();
            if (m_Hands == null)
                return frame;

            var hand = handedness == Handedness.Left ? m_Hands.leftHand : m_Hands.rightHand;
            frame.HandTracked = hand.isTracked;
            if (!hand.isTracked)
                return frame;

            for (int i = 0; i < k_JointCount; i++)
            {
                if (hand.GetJoint(XRHandJointIDUtility.FromIndex(i)).TryGetPose(out _))
                    frame.ValidJoints++;
            }

            var space = ResolveTrackingSpace();
            bool hasWrist = TryGetWorldPose(hand, XRHandJointID.Wrist, space, out var wrist);
            bool hasPalm = TryGetWorldPose(hand, XRHandJointID.Palm, space, out var palm);
            frame.Sample = new HandSample
            {
                IsTracked = hasWrist && hasPalm,
                Wrist = hasWrist ? ToN(wrist.position) : nan,
                Palm = hasPalm ? ToN(palm.position) : nan,
            };
            if (hasPalm)
                frame.PalmRotation = ToN(palm.rotation);
            frame.IndexBase = WorldPositionOrNaN(hand, XRHandJointID.IndexProximal, space);
            frame.MiddleBase = WorldPositionOrNaN(hand, XRHandJointID.MiddleProximal, space);
            frame.RingBase = WorldPositionOrNaN(hand, XRHandJointID.RingProximal, space);
            frame.LittleBase = WorldPositionOrNaN(hand, XRHandJointID.LittleProximal, space);
            return frame;
        }

        /// <summary>
        /// 判定は 0.1 秒ごとなので、そのあいだに手が一瞬消えて戻ると判定からは見えない。
        /// 毎フレーム見て、手首か手のひらが取れなかったフレームの時間を足しておく（CSV に残す記録用）。
        /// </summary>
        void WatchTracking()
        {
            if (m_Hands == null || !m_Hands.running)
                FindSubsystem();
            if (m_Hands == null)
                return;
            float frameSeconds = Time.unscaledDeltaTime;
            if (!HasWristAndPalm(m_Hands.leftHand))
                m_LeftLostSeconds += frameSeconds;
            if (!HasWristAndPalm(m_Hands.rightHand))
                m_RightLostSeconds += frameSeconds;
        }

        static bool HasWristAndPalm(XRHand hand)
        {
            return hand.isTracked
                && hand.GetJoint(XRHandJointID.Wrist).TryGetPose(out _)
                && hand.GetJoint(XRHandJointID.Palm).TryGetPose(out _);
        }

        void FindSubsystem()
        {
            m_Hands = null;
            SubsystemManager.GetSubsystems(s_Subsystems);
            foreach (var s in s_Subsystems)
            {
                if (s.running)
                {
                    m_Hands = s;
                    return;
                }
            }
        }

        Transform ResolveTrackingSpace()
        {
            if (m_TrackingSpace != null)
                return m_TrackingSpace;
            var origin = FindAnyObjectByType<XROrigin>();
            if (origin != null)
                m_TrackingSpace = origin.CameraFloorOffsetObject != null ? origin.CameraFloorOffsetObject.transform : origin.transform;
            return m_TrackingSpace;
        }

        static bool TryGetWorldPose(XRHand hand, XRHandJointID id, Transform space, out Pose pose)
        {
            if (!hand.GetJoint(id).TryGetPose(out var local))
            {
                pose = Pose.identity;
                return false;
            }
            pose = space != null
                ? new Pose(space.TransformPoint(local.position), space.rotation * local.rotation)
                : local;
            return true;
        }

        static NVector3 WorldPositionOrNaN(XRHand hand, XRHandJointID id, Transform space)
        {
            return TryGetWorldPose(hand, id, space, out var pose) ? ToN(pose.position) : new NVector3(float.NaN);
        }

        void WriteCsv(in CheekRestFrame frame)
        {
            if (m_CsvFailed)
                return;
            if (m_Csv == null)
            {
                var path = Path.Combine(Application.persistentDataPath, $"cheekrest-{DateTime.Now:yyyyMMdd-HHmmss}.csv");
                try
                {
                    m_Csv = new StreamWriter(path, false, new UTF8Encoding(false));
                    m_Csv.WriteLine(CheekRestCsv.Header);
                    Debug.Log($"[CheekRest] csv={path}");
                }
                catch (Exception e)
                {
                    m_CsvFailed = true;
                    Debug.LogWarning($"[CheekRest] CSV を開けませんでした: {e.Message}");
                    return;
                }
            }

            m_Csv.WriteLine(CheekRestCsv.FormatRow(frame));
            if (++m_CsvRows % k_CsvFlushRows == 0)
                m_Csv.Flush();
        }

        void CloseCsv()
        {
            if (m_Csv == null)
                return;
            m_Csv.Flush();
            m_Csv.Dispose();
            m_Csv = null;
        }

        void RefreshButtonLabels()
        {
            if (m_MarkerLabel != null)
                m_MarkerLabel.text = $"印（{m_Marker}）";
            if (m_TestModeLabel != null)
                m_TestModeLabel.text = testMode ? "試験モード: オン" : "試験モード: オフ";
        }

        void RefreshStatus(in CheekRestFrame f)
        {
            if (m_StatusLabel == null)
                return;

            var sb = m_Status;
            sb.Clear();
            sb.Append("相談 ").Append(f.ConsultState)
              .Append("　同意 ").Append(f.Consent ? "あり" : "なし")
              .Append("　閉じた後の待ち ").Append(Math.Ceiling(f.CooldownRemaining).ToString("F0")).Append(" 秒\n");
            sb.Append("反応 ").Append(m_ReactionCount).Append(" 回");
            if (m_LastCue != StuckCue.None)
                sb.Append("（最後: ").Append(CueText(m_LastCue)).Append("・").Append(OutcomeText(m_LastOutcome)).Append("）");
            sb.Append('\n');
            AppendHand(sb, "左", f.Left);
            AppendHand(sb, "右", f.Right);
            AppendHeadGestures(sb, f.HeadGestures);
            m_StatusLabel.text = sb.ToString();
        }

        static void AppendHeadGestures(StringBuilder sb, in HeadGestureFrame g)
        {
            sb.Append("首　傾き ").Append(g.TiltDegrees.ToString("+0;-0;0")).Append(" 度")
              .Append("　上向き ").Append(g.LookUpDegrees.ToString("+0;-0;0")).Append(" 度")
              .Append("　ばらつき ").Append(SpreadCm(g.HeadSpread)).Append(" cm\n");
            sb.Append("　　かしげ 続き ").Append(g.Tilt.HoldSeconds.ToString("F1")).Append(" 秒")
              .Append(g.Tilt.Latched ? "（戻り待ち）" : string.Empty)
              .Append("　仰ぐ 続き ").Append(g.LookUp.HoldSeconds.ToString("F1")).Append(" 秒")
              .Append(g.LookUp.Latched ? "（戻り待ち）" : string.Empty).Append('\n');
        }

        static void AppendHand(StringBuilder sb, string side, in CheekRestHandFrame h)
        {
            var s = h.Status;
            sb.Append(side).Append("　追跡 ").Append(h.Sample.IsTracked ? "あり" : "なし")
              .Append("（関節 ").Append(h.ValidJoints).Append("）");
            if (h.Sample.IsTracked)
            {
                sb.Append("　範囲 ").Append(ZoneText(s.Zone))
                  .Append("　手首が下 ").Append(s.WristBelowPalm ? "はい" : "いいえ").Append('\n');
                sb.Append("　　頭から 右 ").Append(Cm(s.PalmFromHead.X))
                  .Append(" 上 ").Append(Cm(s.PalmFromHead.Y))
                  .Append(" 前 ").Append(Cm(s.PalmFromHead.Z)).Append(" cm\n");
            }
            else if (s.Zone != CheekRestZoneKind.None)
            {
                sb.Append("　範囲 ").Append(ZoneText(s.Zone)).Append("（見えないが、あるとみなす）\n");
            }
            else
            {
                sb.Append('\n').Append("　　（手の位置なし）\n");
            }
            sb.Append("　　ばらつき 手 ").Append(SpreadCm(s.HandSpread)).Append(" / 頭 ").Append(SpreadCm(s.HeadSpread)).Append(" cm")
              .Append("　静止 ").Append(s.IsStill ? "はい" : "いいえ")
              .Append("　続き ").Append(s.HoldSeconds.ToString("F1")).Append(" 秒")
              .Append("　離れ待ち ").Append(s.Latched ? "はい" : "いいえ").Append('\n');
        }

        static string Cm(float meters) => float.IsNaN(meters) ? "—" : (meters * 100f).ToString("+0.0;-0.0;0.0");

        static string SpreadCm(float meters) => float.IsNaN(meters) ? "—" : (meters * 100f).ToString("0.0");

        static string CueText(StuckCue cue)
        {
            switch (cue)
            {
                case StuckCue.CheekLeft: return "頬杖（左）";
                case StuckCue.CheekRight: return "頬杖（右）";
                case StuckCue.Tilt: return "首かしげ";
                case StuckCue.LookUp: return "天を仰ぐ";
                default: return "—";
            }
        }

        static string ZoneText(CheekRestZoneKind zone) => zone == CheekRestZoneKind.Cheek ? "頬" : zone == CheekRestZoneKind.Chin ? "顎" : "外";

        static string OutcomeText(string outcome)
        {
            switch (outcome)
            {
                case "test": return "試験モードなので開かない";
                case "opened": return "相談を開いた";
                case "not_idle": return "相談中なので開かない";
                case "no_consent": return "同意がないので開かない";
                case "cooldown": return "閉じた直後なので開かない";
                case "voice_busy": return "音声入力中なので開かない";
                case "no_controller": return "相談の窓が見つからない";
                default: return outcome;
            }
        }

        static NVector3 ToN(Vector3 v) => new NVector3(v.x, v.y, v.z);
        static NQuaternion ToN(Quaternion q) => new NQuaternion(q.x, q.y, q.z, q.w);
    }
}
