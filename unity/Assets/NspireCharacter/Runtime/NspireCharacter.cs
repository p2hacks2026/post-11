using UnityEngine;

namespace Nspire.Character
{
    /// <summary>表情 (目のパーツ) の種類。</summary>
    public enum NspireExpression
    {
        Maru = 0,     // まる目 (標準)
        Nikkori = 1,  // にっこり
        Gyu = 2,      // ぎゅっ ( > < )
    }

    /// <summary>
    /// !nspire のキャラクター本体。
    /// ・表情の切り替え (SetExpression)
    /// ・ふわふわ浮遊 (Visual を上下＋かたむき)
    /// ・しっぽのふよふよ (Tail_1..3 の骨を手続き的に揺らす。移動すると遅れてなびく)
    /// ・ユーザーの方を向く (world の上方向を軸にゆっくり回る)
    /// 位置そのもの (出てくる / 帰る) は NspireHatch が動かす。
    /// </summary>
    [DisallowMultipleComponent]
    public class NspireCharacter : MonoBehaviour
    {
        [Header("パーツ (ビルダーが自動で設定)")]
        [Tooltip("上下にゆれるモデルの親")] public Transform visual;
        public GameObject eyesMaru;
        public GameObject eyesNikkori;
        public GameObject eyesGyu;
        [Tooltip("付け根 → 先の順")] public Transform[] tailBones = new Transform[0];

        [Header("表情")]
        [SerializeField] NspireExpression expression = NspireExpression.Maru;

        [Header("浮遊")]
        public bool floating = true;
        [Tooltip("上下にゆれる幅 (m)")] public float floatAmplitude = 0.008f;
        [Tooltip("上下1往復の秒数")] public float floatPeriod = 2.6f;
        [Tooltip("体のゆらゆら (度)")] public float bodySwayAngle = 2.5f;

        [Header("しっぽ")]
        [Tooltip("ふよふよの振れ幅 (度、しっぽ全体)")] public float tailSwingAngle = 14f;
        [Tooltip("ふよふよ1往復の秒数")] public float tailPeriod = 1.9f;
        [Tooltip("先にいくほど遅れる量 (ラジアン/骨)")] public float tailPhaseLag = 0.75f;
        [Tooltip("移動したときに遅れて曲がる強さ (度 / (m/s))")] public float tailInertia = 160f;
        public float tailSpring = 45f;
        public float tailDamping = 7f;
        [Tooltip("曲がりの上限 (度)")] public float tailMaxBend = 40f;

        [Header("手 (袖) のぶらぶら")]
        public Transform armLeft;
        public Transform armRight;
        public Transform handLeft;
        public Transform handRight;
        public bool armDangle = true;
        [Tooltip("普段の腕を下ろして体に寄せる角度 (度)。約 6 度で袖の下側がスカートにぎりぎり触れる")] public float armRestLowerAngle = 6f;
        [Tooltip("腕をこれ以上は下ろさない (度)。大きくすると袖が体にめり込む")] public float armMaxLowerAngle = 6f;
        [Tooltip("カバン側 (右) の腕はこれ以上下ろさない (度)。大きくすると袖がベルトやフタにめり込む")] public float armMaxLowerAngleBagSide = 2f;
        [Tooltip("普段の腕を少し前に寄せる角度 (度)")] public float armRestForwardAngle = 3f;
        [Tooltip("腕の上下のゆれ (度)")] public float armSwingAngle = 7f;
        [Tooltip("腕の前後のゆれ (度)")] public float armFrontBackAngle = 4f;
        [Tooltip("腕のゆれ 1往復の秒数")] public float armPeriod = 3.6f;
        [Tooltip("左右のずれ (0 = 同時, 0.5 = 交互)")] [Range(0f, 1f)] public float armPhaseOffset = 0.2f;
        [Tooltip("手が腕から遅れてぶらんとする強さ")] public float handLag = 0.12f;
        [Tooltip("手の自分のゆれ (度)")] public float handSwingAngle = 4f;
        public float handSpring = 30f;
        public float handDamping = 5f;

        [Header("バイバイ (左手)")]
        [Tooltip("腕を上げる角度 (度)")] public float waveRaiseAngle = 100f;
        [Tooltip("腕を少し前 (ユーザー側) に出す (度)")] public float waveForwardAngle = 18f;
        [Tooltip("手をふる角度 (度)")] public float waveHandAngle = 35f;
        [Tooltip("腕も一緒に少しふる (度)")] public float waveArmAngle = 10f;
        [Tooltip("1秒にふる回数")] public float waveFrequency = 1.6f;
        [Tooltip("上げる / 下ろすのにかかる秒数")] public float waveBlendTime = 0.35f;

        [Header("カバン (NspireBagPresenter から動かす)")]
        public Transform bagFlap;
        public Transform bagMouth;
        [Tooltip("フタの軸の向きの目印 (BagFlap からこの骨への向きが軸)")] public Transform bagFlapAxis;
        [Tooltip("カバンの前の向きの目印 (BagMouth からこの骨への向きが前)")] public Transform bagFront;
        [Tooltip("右の袖の物理 (当たったところで押されて変形する)")] public NspireSleevePhysics sleevePhysics;
        [Tooltip("右手の玉 (手を入れるときカバンの口に合わせて少しつぶす)")] public Transform handBallRight;
        [Tooltip("フタの開く向き (+1 / -1)")] public float flapAngleSign = -1f;
        [Tooltip("手をカバンに近づけたときの手のつぶれ (カバンの横, 上下, 前後 の倍率)。1 = つぶさない")] public Vector3 handSquash = Vector3.one;
        [HideInInspector] public float flapAngle;            // フタの開き (度)
        [HideInInspector] public float reachWeight;          // 右手をカバンへ伸ばす (0..1)
        [HideInInspector] public Vector3 reachTarget;        // 右手の玉の中心を持っていく位置 (world)
        [HideInInspector] public Vector3 reachPole;          // ひじ (手首) を出す向き (world)
        [Tooltip("袖がカバンなどに当たって押し返されたとき、重なりの深さに足して手を引く割合 (少し余分に引くと次のフレームで当たりにくい)")] public float sleeveContactLift = 0.3f;
        [Tooltip("押し返しがなくなったとき、手が元の行き先へ戻る速さ (/秒)")] public float sleeveContactRelax = 3f;
        [Tooltip("手が届かないとき、腕を伸ばしてよい長さ (m)。袖もいっしょに伸びる")] public float reachMaxStretch = 0.03f;
        [Tooltip("右手の玉の半径 (m)。ビルダーがモデルから測って入れる")] public float handBallRadius = 0.0203f;
        [Tooltip("袖の付け根が当たったとき、腕ごと押し返される角度の上限 (度)")] public float sleeveArmPushMax = 20f;

        [Header("カバンをのぞきこむ (頭)")]
        public Transform head;

        [Header("のぞく (穴のふちに両手をかける)")]
        [Tooltip("腕を上げる角度 (度)")] public float peekArmRaise = 50f;
        [Tooltip("腕を前に出す角度 (度)")] public float peekArmForward = 80f;
        [Tooltip("腕を前に倒す角度 (度)")] public float peekArmLean = -15f;
        [Tooltip("のぞく姿勢に変わる速さ (/秒)")] public float peekBlendSpeed = 3f;
        [Tooltip("のぞいているとき、顔を上げてユーザーを見る角度の上限 (度)")] public float peekHeadMaxPitch = 40f;
        /// <summary>1 = のぞく姿勢 (両手をふちにかける)。穴 (NspireHatch) が入れる。</summary>
        [System.NonSerialized] public float peekTarget;
        float _peekW;

        /// <summary>のぞく姿勢をすぐにその重みにする。</summary>
        public void SnapPeek(float w) { _peekW = Mathf.Clamp01(w); }
        [Tooltip("下を向く角度 (度)")] public float headLookPitch = 20f;
        [Tooltip("カバンの方へ向く角度 (度)。大きくするとベルトに当たる")] public float headLookYaw = 25f;
        [HideInInspector] public float headLookWeight;       // 0..1

        [Header("考える (下を向いて うーん)")]
        [Tooltip("顔を下に向ける角度 (度)")] public float thinkHeadPitch = 17f;
        [Tooltip("首をかしげる角度 (度)。考えながらゆっくり左右にかしげ直す")] public float thinkHeadTilt = 6f;
        [Tooltip("体を少し前にかたむける角度 (度)")] public float thinkBodyLean = 6f;
        [Tooltip("ときどき小さくうなずく角度 (度)")] public float thinkNodAngle = 3f;
        [Tooltip("かしげ直す 1 往復の秒数")] public float thinkPeriod = 5f;
        [Tooltip("考える姿勢に変わる / 戻る速さ (/秒)")] public float thinkBlendSpeed = 2.2f;
        bool _thinking;
        float _thinkW, _thinkClock;

        /// <summary>考えるしぐさをしているか。</summary>
        public bool IsThinking => _thinking;

        /// <summary>考えるしぐさ (下を向いて、ゆっくり首をかしげる) を始める / やめる。表情は変えない。</summary>
        public void SetThinking(bool thinking)
        {
            if (thinking && !_thinking && _thinkW <= 0f) _thinkClock = 0f;
            _thinking = thinking;
        }

        [Header("触る (NspireTouch から動かす)")]
        [Tooltip("左手の玉")] public Transform handBallLeft;
        [Tooltip("手を引っ張られたとき、腕の向きが変わる上限 (度)")] public float touchArmMaxAngle = 60f;
        [Tooltip("手を引っ張られたとき、手が伸びる長さの上限 (m)")] public float touchArmStretch = 0.02f;
        [System.NonSerialized] public Vector3 touchOffset;                          // 体のずれ (world, m)
        [System.NonSerialized] public Quaternion touchTilt = Quaternion.identity;   // 体のかたむき (world)
        [System.NonSerialized] public float touchStretch;                           // + で縦に伸びる / - で横に伸びる (割合)
        [System.NonSerialized] public Quaternion touchHead = Quaternion.identity;   // 頭を寄せる回転 (world)
        [System.NonSerialized] public float touchArmWeightLeft, touchArmWeightRight, touchTailWeight;
        [System.NonSerialized] public Vector3 touchArmTargetLeft, touchArmTargetRight, touchTailTarget;

        /// <summary>触られた動きをすべて元に戻す。</summary>
        public void ClearTouch()
        {
            touchOffset = Vector3.zero; touchTilt = touchHead = Quaternion.identity; touchStretch = 0f;
            touchArmWeightLeft = touchArmWeightRight = touchTailWeight = 0f;
        }

        static readonly Vector3 k_HeadRadius = new Vector3(0.0455f, 0.0337f, 0.0301f);   // モデルの頭の大きさ (m)
        const float k_HeadHeight = 0.1967f;                                              // しっぽの先から頭の中心まで (m)

        /// <summary>頭の形 (だ円体)。触られたずれ (touchOffset) は含まない。</summary>
        public bool GetHeadShape(out Vector3 center, out Quaternion rotation, out Vector3 radius)
        {
            Init();
            radius = k_HeadRadius;
            center = transform.TransformPoint(0f, k_HeadHeight, 0f); rotation = transform.rotation;
            if (!head) return true;
            center = head.TransformPoint(_headCenterL) - _appliedOffset;
            rotation = head.rotation * _headFrame;
            return true;
        }

        /// <summary>体 (服) の形: 下 a (半径 ra) 〜 上 b (半径 rb) の太さの変わる筒。touchOffset は含まない。</summary>
        public void GetBodyShape(out Vector3 a, out float ra, out Vector3 b, out float rb)
        {
            var v = visual ? visual : transform;
            float s = transform.lossyScale.y;
            a = v.TransformPoint(0f, 0.085f, 0f) - _appliedOffset; ra = 0.040f * s;
            b = v.TransformPoint(0f, 0.160f, 0f) - _appliedOffset; rb = 0.020f * s;
        }

        /// <summary>しっぽの付け根と先 (world)。</summary>
        public bool GetTail(out Vector3 from, out Vector3 tip)
        {
            from = tip = transform.position;
            if (tailBones.Length == 0 || !tailBones[tailBones.Length - 1]) return false;
            from = tailBones[0].position;
            tip = tailBones[tailBones.Length - 1].TransformPoint(_tailTipL);
            return true;
        }

        Vector3 _headCenterL, _tailTipL, _handLPos, _appliedOffset, _visualRestScale = Vector3.one, _lastTouchOffset;
        Quaternion _headFrame = Quaternion.identity;

        // 引っ張られている手の方へ腕を向けて、少し伸ばす
        void ApplyArmPull(Transform arm, Transform hand, Transform ball, Vector3 handPos, float side, float w, Vector3 target, bool right)
        {
            if (!arm || !hand || !ball || w <= 0f) return;
            Vector3 cur = ball.position - arm.position, want = target - arm.position;
            float len = cur.magnitude, dist = want.magnitude;
            if (len < 1e-5f || dist < 1e-4f) return;
            // 体やカバンにめり込む向き (今より下 / 内側) へは曲げない
            Vector3 l = Quaternion.Inverse(transform.rotation) * (want / dist), c0 = Quaternion.Inverse(transform.rotation) * (cur / len);
            l.y = Mathf.Max(l.y, c0.y - 0.02f);
            float o = l.x * side;
            l.x = side * Mathf.Max(o, 0.5f);
            l.z = Mathf.Max(l.z, right ? -0.2f : -0.45f);
            want = transform.rotation * l.normalized;
            Quaternion q = Quaternion.RotateTowards(Quaternion.identity, Quaternion.FromToRotation(cur / len, want), touchArmMaxAngle);
            arm.rotation = Quaternion.Slerp(Quaternion.identity, q, w) * arm.rotation;
            float s = Mathf.Max(1e-6f, transform.lossyScale.x);
            float st = Mathf.Clamp((dist - len) / s, 0f, touchArmStretch) * w;
            hand.localPosition = handPos + handPos.normalized * (st * s / Mathf.Max(1e-6f, arm.lossyScale.x));
            if (right && sleevePhysics) sleevePhysics.SetStretch(_handRPos, st * s / Mathf.Max(1e-6f, arm.lossyScale.x));
        }

        [Header("ユーザーの方を向く")]
        public bool lookAtUser = true;
        [Tooltip("空なら Camera.main (XR ではヘッドセット)")] public Transform lookTarget;
        [Tooltip("向きを変える速さの上限 (度/秒)")] public float turnSpeed = 160f;
        [Tooltip("これより小さいずれでは向き直らない (度)")] public float turnDeadZone = 6f;

        Quaternion[] _tailRest;
        Quaternion _armLRest, _armRRest, _handLRest, _handRRest, _flapRest, _headRest, _ballRest;
        Vector3 _wrL, _ballL, _ballScale = Vector3.one, _reachLift;
        Quaternion _armPush = Quaternion.identity;
        Vector3 _handRPos;                              // 右手首の元の位置 (腕のローカル)
        /// <summary>今、腕を伸ばしている長さ (m)。</summary>
        public float ReachStretch { get; private set; }     // 袖の付け根が当たって腕ごと押し返された分 (体の向き基準)
        Quaternion _armRIdle = Quaternion.identity, _handRIdle = Quaternion.identity;
        /// <summary>袖が当たって手を引いている量 (ワールド, m)。</summary>
        public Vector3 ReachLift => _reachLift;
        /// <summary>0..1。1 のとき手の玉はカバンの表面に触れたまま動く (めり込まず、離れない)。カバン係が入れる。</summary>
        [System.NonSerialized] public float reachTouchBag;
        /// <summary>袖が当たって手を逃がす向き (ワールド)。0 なら袖を押し出す向き。</summary>
        [System.NonSerialized] public Vector3 reachLiftAxis;
        float _armWeight = 1f, _waveW, _waveTimer, _waveClock;
        Vector2 _armPrevL, _armPrevR;
        Vector2 _handL, _handLVel, _handR, _handRVel;
        Vector3 _visualRestPos;
        Quaternion _visualRestRot;
        Vector3 _lastPos;
        Vector2 _bend, _bendVel;
        float _clock, _phase, _floatWeight = 1f, _lastDt = 1f / 60f;
        bool _inited, _turning;

        public NspireExpression Expression
        {
            get => expression;
            set => SetExpression(value);
        }

        public void SetExpression(NspireExpression e)
        {
            expression = e;
            ApplyExpression();
        }

        /// <summary>UnityEvent やボタンから呼びやすいように int 版 (0=まる目, 1=にっこり, 2=ぎゅっ)。</summary>
        public void SetExpression(int index) => SetExpression((NspireExpression)Mathf.Clamp(index, 0, 2));

        /// <summary>すぐに target の方を向く (出てくる瞬間などに)。</summary>
        public void FaceImmediately(Vector3 worldPoint)
        {
            Vector3 d = Vector3.ProjectOnPlane(worldPoint - transform.position, Vector3.up);
            if (d.sqrMagnitude > 1e-6f) transform.rotation = Quaternion.LookRotation(d.normalized, Vector3.up);
        }

        /// <summary>左手を上げてバイバイする (duration 秒)。</summary>
        public void StartWave(float duration)
        {
            _waveTimer = duration;
            _waveClock = 0f;
        }

        public bool IsWaving => _waveTimer > 0f || _waveW > 0.001f;

        bool _faceOverride;
        Vector3 _faceDir;

        /// <summary>ユーザーではなく、決まった向き (ワールド) へゆっくり体を向ける。ClearFacing() でユーザーの方へ戻る。</summary>
        public void SetFacing(Vector3 worldDirection)
        {
            worldDirection = Vector3.ProjectOnPlane(worldDirection, Vector3.up);
            if (worldDirection.sqrMagnitude < 1e-6f) return;
            _faceDir = worldDirection.normalized;
            _faceOverride = true;
        }

        /// <summary>SetFacing をやめて、またユーザーの方を向く。</summary>
        public void ClearFacing() => _faceOverride = false;

        /// <summary>ずれが小さくても、すぐにユーザーの方へ向き直り始める。</summary>
        public void TurnToUser() => _turning = true;

        /// <summary>カバンの向き (bx = 横, bf = 前, bu = 上)。目印の骨がなければ false。</summary>
        public bool GetBagFrame(out Vector3 bx, out Vector3 bf, out Vector3 bu)
        {
            bx = transform.right; bf = transform.forward; bu = transform.up;
            if (!bagFlap || !bagFlapAxis || !bagMouth || !bagFront) return false;
            bx = -(bagFlapAxis.position - bagFlap.position).normalized;
            bf = bagFront.position - bagMouth.position;
            bf = (bf - bx * Vector3.Dot(bf, bx)).normalized;
            bu = Vector3.Cross(bf, bx);
            if (Vector3.Dot(bu, transform.up) < 0f) bu = -bu;
            return true;
        }

        public Transform ResolveLookTarget()
        {
            if (lookTarget) return lookTarget;
            var cam = Camera.main;
            return cam ? cam.transform : null;
        }

        // a.x = 上げ下げ (+ で上), a.y = 前後 (+ でユーザー側), lean = 上げた腕をユーザー側へ倒す
        void ApplyArm(Transform b, Quaternion rest, Vector2 a, float side, float lean = 0f)
        {
            if (!b) return;
            b.localRotation = rest;
            b.rotation = Quaternion.AngleAxis(lean, transform.right)
                       * Quaternion.AngleAxis(side * a.x, transform.forward)
                       * Quaternion.AngleAxis(-side * a.y, transform.up)
                       * b.rotation;
        }

        void Reapply()
        {
            armRight.localRotation = _armRIdle;
            if (handRight) handRight.localRotation = _handRIdle;
            ApplyReach();
            ApplyArmPush();
            sleevePhysics.Resolve();
        }

        // 箱を半径 r だけふくらませた面の上で、p にいちばん近い点 (= 玉が箱にちょうど触れる中心)
        /// <summary>箱 (中心 c, 向き q, 半分の大きさ h) に半径 r の玉がちょうど触れるときの、p にいちばん近い玉の中心。</summary>
        public static Vector3 OnBagSurface(Vector3 p, Vector3 c, Quaternion q, Vector3 h, float r)
        {
            Vector3 l = Quaternion.Inverse(q) * (p - c);
            Vector3 cl = new Vector3(Mathf.Clamp(l.x, -h.x, h.x), Mathf.Clamp(l.y, -h.y, h.y), Mathf.Clamp(l.z, -h.z, h.z));
            Vector3 d = l - cl;
            if (d.sqrMagnitude > 1e-12f) return c + q * (cl + d.normalized * r);
            // 箱の中: いちばん近い面から外へ
            Vector3 e = new Vector3(h.x - Mathf.Abs(l.x), h.y - Mathf.Abs(l.y), h.z - Mathf.Abs(l.z));
            if (e.x <= e.y && e.x <= e.z) cl.x = Mathf.Sign(l.x) * (h.x + r);
            else if (e.y <= e.z) cl.y = Mathf.Sign(l.y) * (h.y + r);
            else cl.z = Mathf.Sign(l.z) * (h.z + r);
            return c + q * cl;
        }

        void ApplyArmPush()
        {
            if (!armRight || _armPush == Quaternion.identity) return;
            Quaternion q = transform.rotation * _armPush * Quaternion.Inverse(transform.rotation);
            float rw = Smooth(reachWeight);
            if (rw > 0f && handBallRight)
            {
                // 手を伸ばしている間は、肩と手を結ぶ線のまわりの回転 (ひじの張り方) だけにする → 手の位置は動かない
                Vector3 u = (handBallRight.position - armRight.position).normalized;
                Vector3 v = new Vector3(q.x, q.y, q.z);
                Vector3 pv = u * Vector3.Dot(v, u);
                Quaternion twist = new Quaternion(pv.x, pv.y, pv.z, q.w);
                float n = Mathf.Sqrt(twist.x * twist.x + twist.y * twist.y + twist.z * twist.z + twist.w * twist.w);
                twist = n > 1e-6f ? new Quaternion(twist.x / n, twist.y / n, twist.z / n, twist.w / n) : Quaternion.identity;
                q = Quaternion.Slerp(q, twist, rw);
            }
            armRight.rotation = q * armRight.rotation;
        }

        static float Smooth(float x) { x = Mathf.Clamp01(x); return x * x * (3f - 2f * x); }

        /// <summary>
        /// 右手をカバンへ: 肩→手首→手の玉 の 2 本の骨で、玉の中心を reachTarget に合わせる (2-bone IK)。
        /// 手を入れている間は、玉をカバンの口に合わせて少しつぶす (袖は NspireSleevePhysics が当たった分だけ押されて変形する)。
        /// </summary>
        void ApplyReach()
        {
            if (handBallRight) { handBallRight.localRotation = _ballRest; handBallRight.localScale = _ballScale; }
            if (handRight) handRight.localPosition = _handRPos;
            ReachStretch = 0f;
            if (sleevePhysics) sleevePhysics.SetStretch(_handRPos, 0f);
            float rw = Smooth(reachWeight);
            if (rw <= 0f || !armRight || !handRight || !armRight.parent) { _reachLift = Vector3.zero; ApplyArmPull(armRight, handRight, handBallRight, _handRPos, 1f, touchArmWeightRight, touchArmTargetRight, true); return; }

            var P = armRight.parent;
            Vector3 sh = armRight.position, wr = P.TransformPoint(_wrL), bl = P.TransformPoint(_ballL);
            Quaternion armRestW = P.rotation * _armRRest, handRestW = armRestW * _handRRest;
            float a = (wr - sh).magnitude, b = (bl - wr).magnitude;
            Vector3 goal = reachTarget + _reachLift;
            if (reachTouchBag > 0f && sleevePhysics && sleevePhysics.TouchSurface(goal, (handBallRadius + 0.0002f) * transform.lossyScale.x, out var onBag, out _))
                goal = Vector3.Lerp(goal, onBag, Mathf.Clamp01(reachTouchBag));
            Vector3 dv = goal - sh;
            if (a < 1e-5f || b < 1e-5f || dv.sqrMagnitude < 1e-10f) return;
            // 届かないときは腕 (と袖) を少し伸ばす
            float st = Mathf.Clamp(dv.magnitude - (a + b) + 0.0005f * transform.lossyScale.x, 0f, reachMaxStretch * transform.lossyScale.x) * rw;
            if (st > 0f)
            {
                Vector3 off = (wr - sh) * (st / a);
                wr += off; bl += off; a += st;
                float sl = st / Mathf.Max(1e-6f, armRight.lossyScale.x);
                handRight.localPosition = _handRPos + _handRPos.normalized * sl;
                if (sleevePhysics) sleevePhysics.SetStretch(_handRPos, sl);
                ReachStretch = st;
            }
            float c = Mathf.Clamp(dv.magnitude, Mathf.Abs(a - b) + 1e-4f, a + b - 1e-4f);
            Vector3 u = dv.normalized;
            Vector3 pole = reachPole.sqrMagnitude > 1e-8f ? reachPole : transform.right + transform.forward * 2.5f;
            Vector3 v = pole - u * Vector3.Dot(pole, u);
            if (v.sqrMagnitude < 1e-10f) v = Vector3.Cross(u, transform.up);
            v.Normalize();
            float cA = (a * a + c * c - b * b) / (2f * a * c), sA = Mathf.Sqrt(Mathf.Max(0f, 1f - cA * cA));
            Vector3 w2 = sh + a * (cA * u + sA * v);
            Quaternion q1 = Quaternion.FromToRotation(wr - sh, w2 - sh);
            Vector3 b1 = sh + q1 * (bl - sh);
            Quaternion q2 = Quaternion.FromToRotation(b1 - w2, sh + u * c - w2);
            armRight.rotation = Quaternion.Slerp(armRight.rotation, q1 * armRestW, rw);
            handRight.rotation = Quaternion.Slerp(handRight.rotation, q2 * q1 * handRestW, rw);

            if (handBallRight && GetBagFrame(out _, out var bf, out var bu))
            {
                handBallRight.rotation = Quaternion.Slerp(handBallRight.rotation, Quaternion.LookRotation(bf, bu), rw);
                handBallRight.localScale = Vector3.Scale(_ballScale, Vector3.Lerp(Vector3.one, handSquash, rw));
            }
        }

        void Spring(ref Vector2 x, ref Vector2 v, Vector2 target, float dt)
        {
            target = Vector2.ClampMagnitude(target, 50f);
            v += (target - x) * (handSpring * dt);
            v *= Mathf.Exp(-handDamping * dt);
            x += v * dt;
        }

        NspireExpression? _expressionOverride;

        /// <summary>触られている間だけ別の表情にする (null で元の表情に戻る)。SetExpression の内容は変えない。</summary>
        public void SetExpressionOverride(NspireExpression? e)
        {
            if (_expressionOverride == e) return;
            _expressionOverride = e;
            ApplyExpression();
        }

        void ApplyExpression()
        {
            var e = _expressionOverride ?? expression;
            if (eyesMaru) eyesMaru.SetActive(e == NspireExpression.Maru);
            if (eyesNikkori) eyesNikkori.SetActive(e == NspireExpression.Nikkori);
            if (eyesGyu) eyesGyu.SetActive(e == NspireExpression.Gyu);
        }

        void OnValidate() => ApplyExpression();

        void Init()
        {
            if (_inited) return;
            _inited = true;
            _tailRest = new Quaternion[tailBones.Length];
            for (int i = 0; i < tailBones.Length; i++)
                if (tailBones[i]) _tailRest[i] = tailBones[i].localRotation;
            if (armLeft) _armLRest = armLeft.localRotation;
            if (bagFlap) _flapRest = bagFlap.localRotation;
            if (handLeft) _handLRest = handLeft.localRotation;
            if (handRight) { _handRRest = handRight.localRotation; _handRPos = handRight.localPosition; }
            if (armRight) _armRRest = armRight.localRotation;
            if (head)
            {
                _headRest = head.localRotation;
                _headCenterL = head.InverseTransformPoint(transform.TransformPoint(0f, k_HeadHeight, 0f));
                _headFrame = Quaternion.Inverse(head.rotation) * transform.rotation;
            }
            if (handLeft) _handLPos = handLeft.localPosition;
            if (tailBones.Length > 0 && tailBones[tailBones.Length - 1]) _tailTipL = tailBones[tailBones.Length - 1].InverseTransformPoint(transform.position);
            if (armRight && handRight && armRight.parent)
            {
                var P = armRight.parent;
                _wrL = P.InverseTransformPoint(handRight.position);
                _ballL = P.InverseTransformPoint(handBallRight ? handBallRight.position : handRight.position);
            }
            if (handBallRight) { _ballRest = handBallRight.localRotation; _ballScale = handBallRight.localScale; }
            if (visual)
            {
                _visualRestPos = visual.localPosition;
                _visualRestRot = visual.localRotation;
                _visualRestScale = visual.localScale;
            }
            _phase = Random.value * 10f;
            ApplyExpression();
        }

        void Awake() => Init();

        void OnEnable()
        {
            Init();
            _lastPos = transform.position;
            _bend = _bendVel = Vector2.zero;
        }

        void LateUpdate() => Tick(Time.deltaTime);

        /// <summary>1フレーム進める (通常は LateUpdate から。テスト用に公開)。</summary>
        public void Tick(float dt)
        {
            Init();
            if (dt <= 0f) return;
            _clock += dt;
            _lastDt = dt;
            float t = _clock + _phase;

            // ---- ユーザーの方を向く (上方向は常に world の上 = 立ったまま) ----
            if (_faceOverride)
            {
                // 真後ろを向くときも立ったまま回るように、角度 (縦軸まわり) だけで回す
                float yaw = Vector3.SignedAngle(Vector3.ProjectOnPlane(transform.forward, Vector3.up), _faceDir, Vector3.up), left = Mathf.Abs(yaw);
                float step = Mathf.Min(turnSpeed * dt, Mathf.Max(left * (1f - Mathf.Exp(-5f * dt)), 10f * dt));
                transform.rotation = Quaternion.AngleAxis(Mathf.Sign(yaw) * Mathf.Min(step, left), Vector3.up) * transform.rotation;
                _turning = false;
            }
            else if (lookAtUser)
            {
                var tgt = ResolveLookTarget();
                if (tgt)
                {
                    Vector3 d = Vector3.ProjectOnPlane(tgt.position - transform.position, Vector3.up);
                    if (d.sqrMagnitude > 1e-6f)
                    {
                        Quaternion want = Quaternion.LookRotation(d.normalized, Vector3.up);
                        float ang = Quaternion.Angle(transform.rotation, want);
                        if (ang > turnDeadZone) _turning = true;
                        if (_turning)
                        {
                            float step = Mathf.Min(turnSpeed * dt, Mathf.Max(ang * (1f - Mathf.Exp(-5f * dt)), 10f * dt));
                            transform.rotation = Quaternion.RotateTowards(transform.rotation, want, step);
                            if (ang < 0.5f) _turning = false;
                        }
                    }
                }
            }

            // ---- 考えるしぐさの重み (カバンを見ている / のぞいている間は、そちらを優先) ----
            _thinkW = Mathf.MoveTowards(_thinkW, _thinking ? 1f : 0f, dt * thinkBlendSpeed);
            _thinkClock += dt;
            float tw = Smooth(_thinkW) * (1f - Smooth(headLookWeight)) * (1f - Smooth(_peekW));

            // ---- 浮遊 ----
            _floatWeight = Mathf.MoveTowards(_floatWeight, floating ? 1f : 0f, dt * 2f);
            if (visual)
            {
                float a = 2f * Mathf.PI * t / Mathf.Max(0.1f, floatPeriod);
                // カバンに手を入れている間は体のゆらゆらを小さく (手だけでゴソゴソ)
                // のぞいている間は手を床についているので、ふわふわしない
                float still = 1f - Mathf.Clamp01(_peekW);
                float sway = bodySwayAngle * _floatWeight * still * (1f - 0.7f * Mathf.Clamp01(reachWeight));
                visual.localPosition = _visualRestPos + Vector3.up * (floatAmplitude * Mathf.Sin(a) * _floatWeight * still);
                visual.localRotation = _visualRestRot * Quaternion.Euler(
                    sway * Mathf.Sin(a * 0.5f + 1f), 0f, sway * 0.7f * Mathf.Sin(a * 0.37f));
                if (tw > 0f) visual.rotation = Quaternion.AngleAxis(thinkBodyLean * tw, transform.right) * visual.rotation;
                // 触られた分: 体の真ん中を中心にかたむけ、ずらし、縦横に伸び縮みさせる (体積は同じくらいに保つ)
                float ts = 1f + touchStretch, tn = 1f / Mathf.Sqrt(Mathf.Max(0.5f, ts));
                visual.localScale = Vector3.Scale(_visualRestScale, new Vector3(tn, ts, tn));
                Vector3 mid = Vector3.up * (0.12f * transform.lossyScale.y);
                visual.position += touchOffset + mid - touchTilt * mid;
                visual.rotation = touchTilt * visual.rotation;
                _appliedOffset = touchOffset;
            }

            // ---- 頭: カバンをのぞきこむ (首の付け根で回す) ----
            if (head)
            {
                float hw = Mathf.Clamp01(headLookWeight); hw = hw * hw * (3f - 2f * hw);
                head.localRotation = _headRest;
                if (hw > 0f)
                    head.rotation = Quaternion.AngleAxis(headLookYaw * hw, transform.up)
                                  * Quaternion.AngleAxis(headLookPitch * hw, transform.right) * head.rotation;
                if (tw > 0f)
                {
                    // 下を向いたまま、ゆっくり首をかしげ直す。半往復に 1 回、小さく「うん」とうなずく
                    float c = 2f * Mathf.PI * _thinkClock / Mathf.Max(0.5f, thinkPeriod);
                    float tilt = Mathf.Clamp(1.6f * Mathf.Cos(c), -1f, 1f) * thinkHeadTilt;
                    float nod = Mathf.Pow(Mathf.Max(0f, Mathf.Sin(2f * c - 1.2f)), 6f) * thinkNodAngle;
                    head.rotation = Quaternion.AngleAxis(tilt * tw, transform.forward)
                                  * Quaternion.AngleAxis((thinkHeadPitch + nod) * tw, transform.right) * head.rotation;
                }
                head.rotation = touchHead * head.rotation;
                // のぞいているときは、顔を上げてユーザー (上の方にいる) を見る
                float pwh = Mathf.Clamp01(_peekW); pwh = pwh * pwh * (3f - 2f * pwh);
                var lookTgt = pwh > 0f ? ResolveLookTarget() : null;
                if (lookTgt)
                {
                    Vector3 to = lookTgt.position - head.position;
                    float elev = Mathf.Atan2(to.y, Vector3.ProjectOnPlane(to, Vector3.up).magnitude) * Mathf.Rad2Deg;
                    elev = Mathf.Clamp(elev, 0f, peekHeadMaxPitch);
                    head.rotation = Quaternion.AngleAxis(-elev * pwh, transform.right) * head.rotation;
                }
            }

            // ---- カバンのフタ (奥の辺を軸に開く。手をカバンに当てるので、腕より先に決める) ----
            if (bagFlap)
            {
                bagFlap.localRotation = _flapRest;
                Vector3 axis = bagFlapAxis ? (bagFlapAxis.position - bagFlap.position).normalized : transform.right;
                bagFlap.rotation = Quaternion.AngleAxis(flapAngleSign * flapAngle, axis) * bagFlap.rotation;
            }

            // ---- 腕と手のぶらぶら (浮遊に合わせて、腕は上下＋前後、手は腕から遅れてゆれる) ----
            _armWeight = Mathf.MoveTowards(_armWeight, armDangle ? 1f : 0f, dt * 1.5f);
            _waveTimer -= dt;
            _waveClock += dt;
            _waveW = Mathf.MoveTowards(_waveW, _waveTimer > 0f ? 1f : 0f, dt / Mathf.Max(0.05f, waveBlendTime));
            float ww = _waveW * _waveW * (3f - 2f * _waveW);
            if (armLeft || armRight)
            {
                float wa = 2f * Mathf.PI * t / Mathf.Max(0.1f, armPeriod);
                float wb = 2f * Mathf.PI * t / Mathf.Max(0.1f, floatPeriod);
                Vector2 Idle(float ph, float maxLower)
                {
                    // x = 上げ下げ (度, + で上), y = 前後 (度, + で前)
                    // 体に触れている位置から上側 (体から離れる向き) にだけゆれる
                    float osc = 0.65f * Mathf.Sin(wb - 1.3f + ph * 0.3f) + 0.35f * Mathf.Sin(wa * 1.7f + ph);
                    float up = armSwingAngle * (0.5f + 0.5f * osc);
                    float fb = armFrontBackAngle * Mathf.Sin(wa + ph);
                    float x = Mathf.Max(up - armRestLowerAngle, -maxLower);
                    return new Vector2(x, fb + armRestForwardAngle) * _armWeight;
                }
                bool hasBag = bagMouth != null;
                Vector2 aR = Idle(0f, hasBag ? Mathf.Min(armMaxLowerAngle, armMaxLowerAngleBagSide) : armMaxLowerAngle);
                Vector2 aL = Idle(armPhaseOffset * 2f * Mathf.PI, armMaxLowerAngle);

                // のぞく: 両手を前に出して、穴のふちにかける
                _peekW = Mathf.MoveTowards(_peekW, Mathf.Clamp01(peekTarget), dt * peekBlendSpeed);
                float pw = _peekW * _peekW * (3f - 2f * _peekW);
                Vector2 peekArm = new Vector2(peekArmRaise, peekArmForward);
                aR = Vector2.Lerp(aR, peekArm, pw);
                aL = Vector2.Lerp(aL, peekArm, pw);

                // バイバイ: 左手を上げて、手を左右にふる (右手はおとなしめに)
                float waveOsc = Mathf.Sin(2f * Mathf.PI * waveFrequency * _waveClock);
                Vector2 waveArm = new Vector2(waveRaiseAngle + waveArmAngle * waveOsc, 0f);
                aL = Vector2.Lerp(aL, waveArm, ww);
                aR = Vector2.Lerp(aR, aR * 0.5f, ww);

                // 右手 = +X 側: 前軸まわり + で上がる / 左手 (キャラの左, -X 側): 前軸まわり - で上がる
                ApplyArm(armRight, _armRRest, aR, +1f, peekArmLean * pw);
                ApplyArm(armLeft, _armLRest, aL, -1f, waveForwardAngle * ww + peekArmLean * pw);

                // 手: 腕の動きから遅れてぶらんとする (ばね) + 自分のゆれ
                float dtInv = 1f / dt;
                Vector2 velR = (aR - _armPrevR) * dtInv, velL = (aL - _armPrevL) * dtInv;
                _armPrevR = aR; _armPrevL = aL;
                Vector2 ownR = new Vector2(Mathf.Sin(wa * 1.3f + 0.7f), Mathf.Sin(wa * 0.9f + 2f)) * handSwingAngle * _armWeight;
                Vector2 ownL = new Vector2(Mathf.Sin(wa * 1.3f + 2.4f), Mathf.Sin(wa * 0.9f + 0.3f)) * handSwingAngle * _armWeight;
                Spring(ref _handR, ref _handRVel, ownR - velR * handLag, dt);
                Spring(ref _handL, ref _handLVel, ownL - velL * handLag, dt);
                Vector2 hR = _handR * (1f - Mathf.Clamp01(reachWeight));
                Vector2 hL = Vector2.Lerp(_handL, new Vector2(waveHandAngle * Mathf.Sin(2f * Mathf.PI * waveFrequency * _waveClock - 0.9f), 0f), ww);
                ApplyArm(handRight, _handRRest, hR, +1f);
                ApplyArm(handLeft, _handLRest, hL, -1f);
                if (handLeft) handLeft.localPosition = _handLPos;
                ApplyArmPull(armLeft, handLeft, handBallLeft, _handLPos, -1f, touchArmWeightLeft * (1f - ww), touchArmTargetLeft, false);

                _armRIdle = armRight ? armRight.localRotation : Quaternion.identity;
                _handRIdle = handRight ? handRight.localRotation : Quaternion.identity;
                // 押し返しがなければ、手は少しずつ元の行き先へ戻る
                _reachLift *= Mathf.Exp(-sleeveContactRelax * dt);
                ApplyReach();
            }

            // ---- 右の袖の物理 (腕・フタが決まったあとで) ----
            // 袖が押し出しきれずに重なったときは、手を上へ引いて (カバンから離して) 解き直す。
            // 引いても重なりが減らないときは引かない。押し返しがなければ少しずつ元の行き先へ戻る
            if (sleevePhysics)
            {
                _armPush = Quaternion.Slerp(_armPush, Quaternion.identity, 1f - Mathf.Exp(-sleeveContactRelax * dt));
                ApplyArmPush();
                sleevePhysics.Step(dt);
                float s = transform.lossyScale.x;
                bool reaching = reachWeight > 0.001f && armRight && handRight;
                bool touching = reaching && reachTouchBag > 0.5f;   // 手をカバンに当てている: 手は動かさず、ひじを回して袖を逃がす
                if (reaching && !touching)
                {
                    // 手を逃がす向き: 袖を押し出す向き (カバンなら上、頭なら頭から離れる向き)
                    GetBagFrame(out _, out _, out var bu);
                    float r0 = sleevePhysics.Residual.magnitude;
                    for (int pass = 0; pass < 3 && r0 > 0.0002f * s; pass++)
                    {
                        Vector3 dir = reachLiftAxis.sqrMagnitude > 1e-8f ? reachLiftAxis.normalized : sleevePhysics.Residual / r0;
                        Vector3 before = _reachLift;
                        _reachLift = Vector3.ClampMagnitude(_reachLift + dir * (r0 * (1f + sleeveContactLift)), 0.06f * s);
                        Reapply();
                        float r1 = sleevePhysics.Residual.magnitude;
                        if (r1 > r0 * 0.7f) { _reachLift = before; Reapply(); break; }
                        r0 = r1;
                    }
                }

                // 手の玉がカバン・フタにめり込んだら (開くフタが当たったときなど)、手を押し出す
                if (reaching && !touching && handBallRight)
                {
                    for (int pass = 0; pass < 2; pass++)
                    {
                        Vector3 push = sleevePhysics.BallPush(handBallRight.position, (handBallRadius + 0.0003f) * s);
                        if (push.sqrMagnitude < 1e-8f * s * s) break;
                        _reachLift = Vector3.ClampMagnitude(_reachLift + push * 1.1f, 0.06f * s);
                        Reapply();
                    }
                }

                // 袖の付け根 (腕といっしょに動く所) がカバン・フタ・ベルトに当たったら、腕ごと押し返される
                // (手を伸ばしていないときは、袖のほかの所が押し出しきれなかった分も腕で受ける)
                if (armRight)
                {
                    Vector3 rv = default, rp = default;
                    float ArmResidual()
                    {
                        rv = sleevePhysics.RigidResidual; rp = sleevePhysics.RigidContact;
                        if ((!reaching || touching) && sleevePhysics.Residual.sqrMagnitude > rv.sqrMagnitude) { rv = sleevePhysics.Residual; rp = sleevePhysics.ResidualContact; }
                        return rv.magnitude;
                    }
                    float r0 = ArmResidual();
                    for (int pass = 0; pass < 3 && r0 > 0.0002f * s; pass++)
                    {
                        Vector3 arm = rp - armRight.position;
                        Vector3 axis = Vector3.Cross(arm, rv);
                        if (reaching && handBallRight)
                        {
                            // ひじを回して逃がす: 回す軸は肩→手
                            Vector3 u = (handBallRight.position - armRight.position).normalized;
                            Vector3 rad = arm - u * Vector3.Dot(arm, u);
                            float sgn = Mathf.Sign(Vector3.Dot(Vector3.Cross(u, rad), rv));
                            axis = u * sgn; arm = rad;
                        }
                        if (axis.sqrMagnitude < 1e-12f || arm.sqrMagnitude < 1e-8f) break;
                        float ang = Mathf.Atan2(r0 * (1f + sleeveContactLift), arm.magnitude) * Mathf.Rad2Deg;
                        Quaternion before = _armPush;
                        Quaternion qw = Quaternion.AngleAxis(ang, axis.normalized);
                        _armPush = Quaternion.Inverse(transform.rotation) * qw * transform.rotation * _armPush;
                        if (Quaternion.Angle(_armPush, Quaternion.identity) > sleeveArmPushMax) _armPush = before;
                        Reapply();
                        float r1 = ArmResidual();
                        if (r1 > r0 * 0.7f) { _armPush = before; Reapply(); break; }
                        r0 = r1;
                    }
                }
            }

            // ---- しっぽ ----
            int n = tailBones.Length;
            if (n == 0) return;
            Vector3 vel = (transform.position - _lastPos + touchOffset - _lastTouchOffset) / dt;
            _lastTouchOffset = touchOffset;
            _lastPos = transform.position;
            Vector3 lv = transform.InverseTransformDirection(vel);
            // x: 右軸まわり (前に進むと先が後ろへ), y: 前軸まわり (右に進むと先が左へ)
            Vector2 target = Vector2.ClampMagnitude(new Vector2(lv.z, -lv.x) * tailInertia, tailMaxBend);
            // 上下に速く動くと、しっぽが少し大きくふるえる
            float vy = Mathf.Abs(lv.y);
            _bendVel += (target - _bend) * (tailSpring * dt);
            _bendVel *= Mathf.Exp(-tailDamping * dt);
            _bend += _bendVel * dt;

            for (int i = 0; i < n; i++)
                if (tailBones[i]) tailBones[i].localRotation = _tailRest[i];

            Vector3 right = transform.right, fwd = transform.forward;
            float amp = tailSwingAngle * (1f + Mathf.Clamp01(vy * 3f)) * Mathf.Max(0.35f, _floatWeight);
            for (int i = 0; i < n; i++)
            {
                var b = tailBones[i];
                if (!b) continue;
                float ph = 2f * Mathf.PI * t / Mathf.Max(0.1f, tailPeriod) - i * tailPhaseLag;
                float swingSide = amp * Mathf.Sin(ph);
                float swingFwd = amp * 0.4f * Mathf.Sin(ph * 0.6f + 0.8f);
                float ax = (_bend.x + swingFwd) / n;
                float az = (_bend.y + swingSide) / n;
                b.rotation = Quaternion.AngleAxis(ax, right) * Quaternion.AngleAxis(az, fwd) * b.rotation;
            }
            // しっぽを引っ張られたら、先がそっちを向く
            if (touchTailWeight > 0f && GetTail(out var tf, out var tt))
            {
                Quaternion q = Quaternion.FromToRotation(tt - tf, touchTailTarget - tf);
                q = Quaternion.RotateTowards(Quaternion.identity, q, 75f);
                q = Quaternion.Slerp(Quaternion.identity, q, touchTailWeight / n);
                for (int i = 0; i < n; i++) if (tailBones[i]) tailBones[i].rotation = q * tailBones[i].rotation;
            }
        }
    }
}
