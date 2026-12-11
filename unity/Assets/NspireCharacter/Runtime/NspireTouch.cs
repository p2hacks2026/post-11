using UnityEngine;
using UnityEngine.Events;

namespace Nspire.Character
{
    public enum NspireHandSide { Left = 0, Right = 1 }

    /// <summary>キャラのどこをつまんでいるか。</summary>
    public enum NspireTouchPart { None, Head, Body, HandLeft, HandRight, Tail }

    /// <summary>
    /// キャラを手で触る: 撫でる / 押す / 引っ張る。
    /// ・撫でる: 頭の近くで手を動かす → にっこりして、手の方へ頭を寄せる
    /// ・押す  : 指や手のひらで押す → 押された分だけ動いてかたむき、離すとぷるんと戻る
    /// ・引っ張る: 親指と人さし指でつまんで動かす (頭・体・左右の手・しっぽ) → もちっと伸びてついてきて、離すとその場に留まる
    ///   (片手で遠くへ引っ張ると、伸びたままキャラごとついてくる。allowDrag が false なら、離すとぼよんと戻る)
    /// 強く押す / 引っ張ると「ぎゅっ」の顔になる。
    ///
    /// 手の位置は毎フレーム SetHand() で渡す (ワールド座標)。XR の SDK には依存しない。
    /// XR Hands (com.unity.xr.hands) を使うアプリなら NspireXRHandsTouch を置くだけでよい。
    /// </summary>
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(50)]
    public class NspireTouch : MonoBehaviour
    {
        public NspireCharacter character;
        [Tooltip("空なら親から探す。全部出きっているときだけ触れる (のぞいているときは撫でるだけ)")] public NspireHatch hatch;

        public bool allowStroke = true;
        public bool allowPush = true;
        public bool allowPull = true;

        [Header("撫でる")]
        [Tooltip("頭の表面からこの距離まで近づけば撫でられる (m)")] public float strokeRange = 0.02f;
        [Tooltip("これより速く手を動かすと撫でたことになる (m/s)")] public float strokeSpeed = 0.04f;
        [Tooltip("撫でられたとき、頭を手の方へ寄せる角度 (度)")] public float strokeHeadAngle = 9f;

        [Header("押す")]
        [Tooltip("指先の半径 (m)")] public float fingerRadius = 0.008f;
        [Tooltip("手のひらの半径 (m)")] public float palmRadius = 0.022f;
        [Tooltip("押されて動く上限 (m)")] public float maxPush = 0.10f;

        [Header("引っ張る")]
        [Tooltip("親指と人さし指がこの距離まで近づくとつまむ / これより離れると離す (m)")] public Vector2 pinchDistance = new Vector2(0.022f, 0.040f);
        [Tooltip("つまんだ所から表面までがこの距離以内ならつかめる (m)")] public float grabRange = 0.025f;
        [Tooltip("引っ張られて動く上限 (m)。半分まではそのままついてきて、そこから重くなる")] public float maxPull = 0.16f;
        [Tooltip("これ以上引っ張ると、手からすぽっと抜ける (m)。持って動かしているときは、手が速すぎたり位置が飛んだりしたときだけ抜ける")] public float slipDistance = 0.26f;

        [Header("持って動かす")]
        [Tooltip("つまんで引っ張ったら、離しても戻らずにその場に留まる (全部出きっているときだけ。穴から出ているときは、帰るときに穴の上へ戻る)")] public bool allowDrag = true;
        [Tooltip("片手でこれより遠くへ引っ張ると、伸びたままキャラごとついてくる (m)。そこまでは伸びるだけ")] public float dragStart = 0.05f;
        [Tooltip("持って動かすときの速さの上限 (m/秒)。手の位置が飛んでも、キャラが瞬間移動しないように")] public float dragMaxSpeed = 2f;

        [Header("ハンドトラッキングのゆれ対策")]
        [Tooltip("手の位置のふるえをならす強さ (秒)。大きいほどなめらかだが遅れる")] public float handSmoothing = 0.025f;
        [Tooltip("手を見失っても、つまんだまま待つ時間 (秒)")] public float lostGrace = 0.4f;
        [Tooltip("つまもうとしている手 (親指と人さし指がこれより近い) の指では押さない (m)。つまむ前に逃げないように")] public float noPushPinch = 0.05f;
        [Tooltip("キャラからこの距離以内の手は「キャラを触る手」とみなす (m, IsHandNear)")] public float nearDistance = 0.12f;

        [Header("戻り方")]
        [Tooltip("離したあとのゆれの速さ (回/秒)")] public float wobbleFrequency = 2.4f;
        [Tooltip("ゆれのおさまりやすさ (0 = ずっとゆれる, 1 = ゆれない)")] [Range(0.05f, 1f)] public float wobbleDamping = 0.2f;
        [Tooltip("かたむく上限 (度)")] public float maxTilt = 20f;
        [Tooltip("伸び縮みの上限 (割合)")] public float maxStretch = 0.14f;
        [Tooltip("これ以上動かされると「ぎゅっ」の顔になる (m)")] public float strongDistance = 0.04f;

        [Header("知らせ (音や振動を付けるときに)")]
        public UnityEvent onStrokeStarted = new UnityEvent();
        public UnityEvent onPushed = new UnityEvent();
        public UnityEvent onGrabbed = new UnityEvent();
        public UnityEvent onReleased = new UnityEvent();

        class Hand
        {
            public bool valid, pinching, hadPalm;
            public float age = 99f, sincePinch = 99f;
            public Vector3 palm, index, middle, thumb, lastStroke, vel;
            public Vector3 rawPalm, rawIndex, rawMiddle, rawThumb;
            public NspireTouchPart part;
            public Vector3 grabLocal;       // つまんだ所 (キャラの root から見た、動いていないときの位置)
            public Vector3 Pinch => (index + thumb) * 0.5f;
        }
        readonly Hand[] _hands = { new Hand(), new Hand() };

        Vector3 _x, _v;             // 体のずれ (world, m) と速さ
        Vector3 _tilt, _tiltV;      // かたむき (world の回転ベクトル, 度)
        Vector3 _headRot;           // 頭を寄せる回転 (world の回転ベクトル, 度)
        float _stroke, _faceHold, _stretch, _stretchV, _armL, _armR, _tail;
        bool _pushing, _stroking, _held;
        NspireExpression _face;

        /// <summary>撫でられている。</summary>
        public bool IsStroked => _stroking;
        public bool IsPushed => _pushing;
        float _sincePush = 99f;
        /// <summary>つままれている所 (なければ None)。</summary>
        public NspireTouchPart GrabbedPart => _hands[0].part != NspireTouchPart.None ? _hands[0].part : _hands[1].part;
        /// <summary>どれかの手で触られている。</summary>
        public bool IsTouched => _stroking || _pushing || GrabbedPart != NspireTouchPart.None;

        // ------------------------------------------------------------ 手の入力
        /// <summary>手の位置を渡す (ワールド座標, 毎フレーム)。届かない間は、つまんでいれば lostGrace 秒、そうでなければ 0.2 秒で、見えなくなったことにする。</summary>
        public void SetHand(NspireHandSide side, Vector3 palm, Vector3 indexTip, Vector3 middleTip, Vector3 thumbTip)
        {
            var h = _hands[(int)side];
            h.rawPalm = palm; h.rawIndex = indexTip; h.rawMiddle = middleTip; h.rawThumb = thumbTip;
            if (!h.valid) { h.palm = palm; h.index = indexTip; h.middle = middleTip; h.thumb = thumbTip; h.vel = Vector3.zero; h.hadPalm = false; }
            h.age = 0f;
            h.valid = true;
        }

        /// <summary>手が見えなくなった。</summary>
        public void ClearHand(NspireHandSide side) => Lose(_hands[(int)side]);

        /// <summary>その手がキャラのすぐ近くにあるか、つまんでいるか。true の間は、その手でのウィンドウ操作やレイを止めるとぶつからない。</summary>
        public bool IsHandNear(NspireHandSide side)
        {
            var h = _hands[(int)side];
            if (!h.valid || !isActiveAndEnabled || !character.isActiveAndEnabled) return false;
            if (h.part != NspireTouchPart.None) return true;
            float s = character.transform.lossyScale.y, d = 99f;
            character.GetHeadShape(out var hc, out var hq, out var hr);
            character.GetBodyShape(out var a, out var ra, out var b, out var rb);
            for (int k = 0; k < 2; k++)
            {
                Vector3 p = k == 0 ? h.Pinch : h.palm;
                d = Mathf.Min(d, EllipsoidDistance(p, hc + _x, hq, hr * s, out _), ConeDistance(p, a + _x, ra, b + _x, rb, out _));
            }
            return d < nearDistance * s;
        }

        void Lose(Hand h)
        {
            if (h.part != NspireTouchPart.None) onReleased.Invoke();
            h.part = NspireTouchPart.None;
            h.valid = h.pinching = h.hadPalm = false;
        }

        // ------------------------------------------------------------ 動き
        void Awake()
        {
            if (!character) character = GetComponent<NspireCharacter>();
            if (!hatch) hatch = GetComponentInParent<NspireHatch>();
        }

        void OnDisable()
        {
            foreach (var h in _hands) Lose(h);
            _x = _v = _tilt = _tiltV = _headRot = Vector3.zero;
            _stroke = _stretch = _stretchV = _armL = _armR = _tail = _faceHold = 0f;
            _pushing = _stroking = _held = false;
            if (character) { character.ClearTouch(); character.SetExpressionOverride(null); }
        }

        void Update() => Tick(Time.deltaTime);

        /// <summary>1 フレーム進める (キャラの Tick より前)。</summary>
        public void Tick(float dt)
        {
            if (!character || dt <= 0f) return;
            dt = Mathf.Min(dt, 0.05f);
            bool full = !hatch || hatch.IsFullyOut;
            bool peek = hatch && hatch.IsPeeking && !hatch.IsBusy;
            float s = character.transform.lossyScale.y;
            foreach (var h in _hands)
            {
                h.age += dt;
                if (h.valid && h.age > (h.part != NspireTouchPart.None ? lostGrace : 0.2f)) Lose(h);
                if (h.valid)
                {
                    // ふるえをならす (速く動いているときは遅れないように弱める)
                    float speed = (h.rawPalm - h.palm).magnitude / dt;
                    float k = 1f - Mathf.Exp(-dt / Mathf.Max(0.001f, handSmoothing / (1f + speed * 1.5f)));
                    h.palm = Vector3.Lerp(h.palm, h.rawPalm, k); h.index = Vector3.Lerp(h.index, h.rawIndex, k);
                    h.middle = Vector3.Lerp(h.middle, h.rawMiddle, k); h.thumb = Vector3.Lerp(h.thumb, h.rawThumb, k);
                }
                if (!full && h.part != NspireTouchPart.None) { h.part = NspireTouchPart.None; onReleased.Invoke(); }
            }

            // ---- つまむ / 離す ----
            foreach (var h in _hands)
            {
                if (!h.valid) continue;
                float d = Vector3.Distance(h.index, h.thumb);
                if (!h.pinching && d < pinchDistance.x)
                {
                    h.pinching = true;
                    h.sincePinch = 0f;
                }
                else if (h.pinching && d > pinchDistance.y)
                {
                    h.pinching = false;
                    if (h.part != NspireTouchPart.None) { h.part = NspireTouchPart.None; onReleased.Invoke(); }
                }
                // つまんだ瞬間に少しずれていても、すぐ後に届けばつかめる
                if (h.pinching && h.part == NspireTouchPart.None && h.sincePinch < 0.15f && full && allowPull) TryGrab(h);
                h.sincePinch += dt;
            }

            // ---- 持って動かす: 片手で遠くへ引っ張ると、伸びたままキャラごとついてくる ----
            if (allowDrag && full) DragAlong(s, dt);

            // ---- 引っ張る ----
            Vector3 targetX = Vector3.zero, targetTilt = Vector3.zero;
            float targetStretch = 0f, pull = 0f, wantL = 0f, wantR = 0f, wantTail = 0f;
            int grabs = 0;
            Vector3 up = Vector3.up;
            foreach (var h in _hands)
            {
                if (h.part == NspireTouchPart.None) continue;
                Vector3 d = h.Pinch - character.transform.TransformPoint(h.grabLocal);
                float len = d.magnitude;
                if (len > slipDistance * s)
                {
                    h.part = NspireTouchPart.None;
                    onReleased.Invoke();
                    continue;
                }
                grabs++;
                bool limb = h.part == NspireTouchPart.HandLeft || h.part == NspireTouchPart.HandRight || h.part == NspireTouchPart.Tail;
                // 手やしっぽは、まずそこが伸びてから体がついてくる
                float slack = limb ? Mathf.Max(0f, len - 0.02f * s) : len;
                float max = maxPull * s;
                Vector3 eff = len > 1e-5f ? d / len * Follow(slack, max) : Vector3.zero;
                pull = Mathf.Max(pull, eff.magnitude);
                targetX += eff;
                // 上の方をつまむと引いた方へ、しっぽをつまむと反対へかたむく
                float lever = h.part == NspireTouchPart.Tail ? -0.8f : h.part == NspireTouchPart.Head ? 1f : 0.6f;
                targetTilt += Vector3.Cross(up, eff / max) * (maxTilt * lever);
                float along = Mathf.Abs(Vector3.Dot(eff, up)) / max;
                targetStretch += maxStretch * (h.part == NspireTouchPart.Tail ? Mathf.Max(0f, -Vector3.Dot(eff, up)) / max : along);
                if (h.part == NspireTouchPart.HandLeft) { wantL = 1f; character.touchArmTargetLeft = h.Pinch; }
                if (h.part == NspireTouchPart.HandRight) { wantR = 1f; character.touchArmTargetRight = h.Pinch; }
                if (h.part == NspireTouchPart.Tail) { wantTail = 1f; character.touchTailTarget = h.Pinch; }
            }
            if (grabs > 1)
            {
                // 両手で引っ張り合うと、その場で横に伸びる
                targetX /= grabs; targetTilt /= grabs;
                Vector3 a = _hands[0].Pinch - character.transform.TransformPoint(_hands[0].grabLocal);
                Vector3 b = _hands[1].Pinch - character.transform.TransformPoint(_hands[1].grabLocal);
                float apart = Mathf.Max(0f, -Vector3.Dot(a.normalized, b.normalized)) * Mathf.Min(a.magnitude, b.magnitude);
                targetStretch = targetStretch / grabs - maxStretch * Mathf.Clamp01(apart / (0.06f * s));
            }

            // ---- ばね: つままれている間はしっかり、離したらゆれながら戻る ----
            bool held = grabs > 0;
            // 離したら、見えている所 (手の方へ伸びて寄っていた所) にそのまま置く。かたむきと伸びは、その場でぷるんと戻る
            if (_held && !held && allowDrag) _x -= MoveCharacter(_x);
            _held = held;
            float w = 2f * Mathf.PI * (held ? 5f : wobbleFrequency), z = held ? 0.85f : wobbleDamping;
            int n = Mathf.Max(1, Mathf.CeilToInt(dt * 180f));
            float sdt = dt / n;
            for (int i = 0; i < n; i++)
            {
                _v += (w * w * (targetX - _x) - 2f * z * w * _v) * sdt; _x += _v * sdt;
                _tiltV += (w * w * (targetTilt - _tilt) - 2f * z * w * _tiltV) * sdt; _tilt += _tiltV * sdt;
                _stretchV += (w * w * (targetStretch - _stretch) - 2f * z * w * _stretchV) * sdt; _stretch += _stretchV * sdt;
            }

            // ---- 押す: 手が体に入り込んだ分だけ、体が逃げる ----
            float pushed = 0f;
            if (full && allowPush && !held)
                foreach (var h in _hands)
                {
                    if (!h.valid) continue;
                    if (Vector3.Distance(h.index, h.thumb) > noPushPinch)
                    {
                        pushed = Mathf.Max(pushed, Push(h.index, fingerRadius * s, dt, s));
                        pushed = Mathf.Max(pushed, Push(h.middle, fingerRadius * s, dt, s));
                    }
                    pushed = Mathf.Max(pushed, Push(h.palm, palmRadius * s, dt, s));
                }
            if (!held) _x = Vector3.ClampMagnitude(_x, maxPush * s);
            _tilt = Vector3.ClampMagnitude(_tilt, maxTilt * 1.2f);
            _stretch = Mathf.Clamp(_stretch, -maxStretch, maxStretch);
            bool wasPushing = _pushing;
            _pushing = pushed > 0.0002f * s;

            // ---- 撫でる ----
            Vector3 headTarget = Vector3.zero;
            bool moving = false;
            if (allowStroke && !held && (full || peek) && character.GetHeadShape(out var hc, out var hq, out var hr))
                foreach (var h in _hands)
                {
                    if (!h.valid) continue;
                    if (Vector3.Distance(h.index, h.thumb) < pinchDistance.y * 1.25f) { h.hadPalm = false; continue; }   // つまむ手では撫でない
                    // 頭にいちばん近い所 (指・手のひら) で判定する
                    Vector3 best = h.palm; float bd = 99f; Vector3 bn = up;
                    for (int k = 0; k < 4; k++)
                    {
                        Vector3 p = k == 0 ? h.index : k == 1 ? h.middle : k == 2 ? h.palm : (h.palm + h.middle) * 0.5f;
                        float dist = EllipsoidDistance(p, hc + _x, hq, hr * s, out var nn) - (k >= 2 ? palmRadius : fingerRadius) * s;
                        if (dist < bd) { bd = dist; best = p; bn = nn; }
                    }
                    // 速さは 0.1 秒ほどならして見る (止めている手のふるえを、撫でたことにしない)
                    h.vel = Vector3.Lerp(h.vel, h.hadPalm ? (h.palm - h.lastStroke) / dt : Vector3.zero, 1f - Mathf.Exp(-dt / 0.1f));
                    Vector3 vel = h.vel;
                    h.lastStroke = h.palm; h.hadPalm = true;
                    if (bd > strokeRange * s || bn.y < -0.2f) continue;
                    vel -= bn * Vector3.Dot(vel, bn);             // 表面に沿った動きだけ
                    if (vel.magnitude > strokeSpeed * s) moving = true;
                    // 手のある方へ頭を寄せる
                    Vector3 side = Vector3.ProjectOnPlane(best - (hc + _x), up) / (0.045f * s);
                    headTarget += Vector3.Cross(up, Vector3.ClampMagnitude(side, 1f)) * strokeHeadAngle;
                }
            _stroke = Mathf.Clamp01(_stroke + (moving ? dt * 2.5f : -dt * 1.1f));
            bool wasStroking = _stroking;
            _stroking = _stroking ? _stroke > 0.05f : _stroke > 0.7f;
            _headRot = Vector3.Lerp(_headRot, _stroking ? headTarget : Vector3.zero, 1f - Mathf.Exp(-7f * dt));

            // ---- 表情 ----
            float moved = held ? pull : _pushing ? _x.magnitude : 0f;
            if (_stroking) { _face = NspireExpression.Nikkori; _faceHold = 0.5f; }
            else if (moved > strongDistance * s) { _face = NspireExpression.Gyu; _faceHold = 0.45f; }
            _faceHold -= dt;
            character.SetExpressionOverride(_faceHold > 0f ? _face : (NspireExpression?)null);

            // ---- キャラに渡す ----
            _armL = Mathf.MoveTowards(_armL, wantL, dt * (wantL > 0f ? 7f : 4f));
            _armR = Mathf.MoveTowards(_armR, wantR, dt * (wantR > 0f ? 7f : 4f));
            _tail = Mathf.MoveTowards(_tail, wantTail, dt * (wantTail > 0f ? 7f : 4f));
            character.touchOffset = _x + Vector3.down * (0.005f * s * Smooth(_stroke) * (_stroking ? 1f : 0f));
            character.touchTilt = RotVec(_tilt);
            character.touchStretch = _stretch;
            character.touchHead = RotVec(_headRot);
            character.touchArmWeightLeft = Smooth(_armL);
            character.touchArmWeightRight = Smooth(_armR);
            character.touchTailWeight = Smooth(_tail);

            if (_stroking && !wasStroking) onStrokeStarted.Invoke();
            // ふるえで一瞬離れただけなら、もう一度「押した」とは数えない (効果音が連打にならないように)
            if (_pushing && !wasPushing && !_stroking && _sincePush > 0.4f) onPushed.Invoke();
            _sincePush = _pushing ? 0f : _sincePush + dt;
        }

        /// <summary>片手でつまんで dragStart より遠くへ引っ張っていたら、はみ出した分だけキャラごと動かす (両手なら引っ張り合いなので動かさない)。</summary>
        void DragAlong(float s, float dt)
        {
            Hand grab = null;
            foreach (var h in _hands)
            {
                if (h.part == NspireTouchPart.None) continue;
                if (grab != null) return;
                grab = h;
            }
            if (grab == null) return;
            Vector3 d = grab.Pinch - character.transform.TransformPoint(grab.grabLocal);
            float len = d.magnitude, keep = dragStart * s;
            if (len <= keep) return;
            // 手の位置が飛んでも瞬間移動しないように、1 フレームに動く量を抑える (追いつけなければ伸びて、遠すぎれば抜ける)
            Vector3 step = Vector3.ClampMagnitude(d * ((len - keep) / len), dragMaxSpeed * s * dt);
            // 立つ所を動かした分だけ見た目のずれを戻して、見えている位置は続けたまま、ばねで手の方へ追いつかせる
            _x -= MoveCharacter(step);
        }

        /// <summary>キャラの立つ所を動かす。穴があれば穴に頼む (出きっているときだけ動く)。実際に動いた量を返す。</summary>
        Vector3 MoveCharacter(Vector3 delta)
        {
            if (hatch) return hatch.MoveCharacter(delta);
            character.transform.position += delta;
            return delta;
        }

        // 半分まではそのまま、そこから先はだんだん重くなって max に近づく
        static float Follow(float d, float max)
        {
            float h = max * 0.5f;
            return d <= h ? d : h + h * (1f - Mathf.Exp(-(d - h) / h));
        }

        static float Smooth(float x) { x = Mathf.Clamp01(x); return x * x * (3f - 2f * x); }

        static Quaternion RotVec(Vector3 deg)
        {
            float a = deg.magnitude;
            return a > 1e-4f ? Quaternion.AngleAxis(a, deg / a) : Quaternion.identity;
        }

        /// <summary>玉 (p, 半径 r) が頭か体に入り込んでいたら、その分だけ体をずらす。入り込んでいた深さを返す。</summary>
        float Push(Vector3 p, float r, float dt, float s)
        {
            Vector3 push = Vector3.zero;
            if (character.GetHeadShape(out var hc, out var hq, out var hr))
            {
                float d = EllipsoidDistance(p, hc + _x, hq, hr * s, out var n) - r;
                if (d < 0f) push = n * d;
            }
            character.GetBodyShape(out var a, out var ra, out var b, out var rb);
            {
                float d = ConeDistance(p, a + _x, ra, b + _x, rb, out var n) - r;
                if (d < 0f && -d > push.magnitude) push = n * d;
            }
            float depth = push.magnitude;
            if (depth < 1e-6f) return 0f;
            // 手が急に中へ現れても飛ばないように、1 フレームに動く量を抑える
            push = Vector3.ClampMagnitude(push, 0.9f * s * dt);
            _x += push;
            Vector3 nrm = push.normalized;
            _v -= nrm * Mathf.Min(0f, Vector3.Dot(_v, nrm));
            // 押された高さに応じてかたむく (上を押すと倒れ、下を押すと足がすくわれる)
            Vector3 arm = p - (character.transform.position + _x + Vector3.up * (0.12f * s));
            _tilt += Vector3.Cross(arm, push) / (s * s) * 2600f;
            return depth;
        }

        void TryGrab(Hand h)
        {
            Vector3 p = h.Pinch;
            float s = character.transform.lossyScale.y, range = grabRange * s;
            var best = NspireTouchPart.None; float bd = range;
            void Try(NspireTouchPart part, float d) { if (d < bd) { bd = d; best = part; } }
            if (character.GetHeadShape(out var hc, out var hq, out var hr)) Try(NspireTouchPart.Head, Mathf.Max(0f, EllipsoidDistance(p, hc + _x, hq, hr * s, out _)));
            character.GetBodyShape(out var a, out var ra, out var b, out var rb);
            Try(NspireTouchPart.Body, Mathf.Max(0f, ConeDistance(p, a + _x, ra, b + _x, rb, out _)) + 0.001f * s);
            // 耳: 頭の上の 2 本
            for (int k = -1; k <= 1; k += 2)
            {
                Vector3 e0 = hc + hq * (new Vector3(0.0245f * k, 0.02f, 0.028f) * s), e1 = hc + hq * (new Vector3(0.0245f * k, 0.053f, 0.028f) * s);
                Try(NspireTouchPart.Head, Mathf.Max(0f, ConeDistance(p, e0, 0.005f * s, e1, 0.004f * s, out _)));
            }
            // 手・しっぽは小さいので、重なっていたら優先する
            float limb = -0.004f * s;
            if (character.handBallLeft && !character.IsWaving) Try(NspireTouchPart.HandLeft, Mathf.Max(0f, Vector3.Distance(p, character.handBallLeft.position) - character.handBallRadius * s) + limb);
            if (character.handBallRight && character.reachWeight < 0.01f) Try(NspireTouchPart.HandRight, Mathf.Max(0f, Vector3.Distance(p, character.handBallRight.position) - character.handBallRadius * s) + limb);
            if (character.GetTail(out var t0, out var t1)) Try(NspireTouchPart.Tail, Mathf.Max(0f, ConeDistance(p, t0, 0.012f * s, t1, 0.009f * s, out _)) + limb);
            if (best == NspireTouchPart.None) return;
            h.part = best;
            h.grabLocal = character.transform.InverseTransformPoint(p - _x);
            onGrabbed.Invoke();
        }

        // ------------------------------------------------------------ 形
        /// <summary>だ円体の表面までの距離 (中なら負, 近似) と外向き。</summary>
        static float EllipsoidDistance(Vector3 p, Vector3 c, Quaternion q, Vector3 r, out Vector3 n)
        {
            Vector3 l = Quaternion.Inverse(q) * (p - c);
            Vector3 u = new Vector3(l.x / r.x, l.y / r.y, l.z / r.z);
            float k0 = u.magnitude;
            Vector3 g = new Vector3(u.x / r.x, u.y / r.y, u.z / r.z);
            float k1 = g.magnitude;
            if (k1 < 1e-5f) { n = Vector3.up; return -Mathf.Min(r.x, Mathf.Min(r.y, r.z)); }
            n = q * (g / k1);
            return k0 * (k0 - 1f) / k1;
        }

        /// <summary>太さの変わるカプセル (a 半径 ra 〜 b 半径 rb) までの距離と外向き。</summary>
        static float ConeDistance(Vector3 p, Vector3 a, float ra, Vector3 b, float rb, out Vector3 n)
        {
            Vector3 ab = b - a;
            float t = Mathf.Clamp01(Vector3.Dot(p - a, ab) / Mathf.Max(1e-10f, ab.sqrMagnitude));
            Vector3 d = p - (a + ab * t);
            float m = d.magnitude;
            n = m > 1e-6f ? d / m : Vector3.forward;
            return m - Mathf.Lerp(ra, rb, t);
        }
    }
}
