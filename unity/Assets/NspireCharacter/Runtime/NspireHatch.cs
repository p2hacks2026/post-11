using UnityEngine;
using UnityEngine.Events;

namespace Nspire.Character
{
    /// <summary>
    /// 平面 (床・机・壁) に置く「穴とフタ」。
    /// Open() でフタがパカっと開いてキャラが浮かび上がり、Close() でキャラが沈んでフタが閉じる。
    /// ・この GameObject の up = 平面の法線、forward = ユーザー側 (フタのヒンジは奥 = -forward 側)
    /// ・穴のまわりは「見えないけれど奥を隠す」マスクで覆うので、平面の下にいるキャラは穴からしか見えない
    ///   (パススルーの現実の床や机に穴があいているように見える)
    /// 平面の検出そのものはアプリ側で行い、PlaceOnPlane() で置く。
    /// </summary>
    [DisallowMultipleComponent]
    public class NspireHatch : MonoBehaviour
    {
        enum State { Closed, Opening, Opened, Closing, Peeking, Peeked, Emerging, Calling, Returning }

        [Header("参照 (ビルダーが自動で設定)")]
        public NspireCharacter character;
        [Tooltip("フタの回転軸 (奥の上辺)。ローカル X 軸まわりに開く")] public Transform lidHinge;

        [Header("寸法 (m)")]
        [Tooltip("穴の一辺")] public float holeSize = 0.266f;
        [Tooltip("穴のまわりを隠すマスクの一辺")] public float maskSize = 1.4f;
        [Tooltip("穴の深さ (内側の暗い箱)")] public float pitDepth = 0.6f;
        [Tooltip("キャラの高さ (しっぽの先〜耳の先)")] public float characterHeight = 0.25f;

        [Header("出てくる位置 (m)")]
        [Tooltip("床・机: 平面からしっぽの先までの高さ")] public float hoverHeight = 0.295f;
        [Tooltip("壁: 壁から前に出る距離")] public float wallHoverDistance = 0.17f;
        [Tooltip("床・机: 隠れているときの深さ")] public float hiddenDepthFloor = 0.31f;
        [Tooltip("壁: 隠れているときの深さ")] public float hiddenDepthWall = 0.22f;

        [Tooltip("帰るとき、隠れる深さからさらに奥へ沈む距離 (m)。頭まで穴の底の奥に入って見えなくなる")] public float vanishDepth = 0.56f;

        [Header("フタ")]
        [Tooltip("開いたときの角度 (度)")] public float lidOpenAngle = 100f;

        [Header("タイミング (秒)")]
        [Tooltip("フタがパカっと開く時間")] public float lidOpenTime = 0.3f;
        [Tooltip("開き始めからキャラが出始めるまで (フタが開ききってから 0.7 秒待つ)")] public float riseDelay = 1.0f;
        [Tooltip("キャラが出てくる時間")] public float riseTime = 1.3f;
        [Tooltip("キャラが沈む時間")] public float sinkTime = 1.3f;
        [Tooltip("帰り始めからフタが閉じ始めるまで (見えなくなってから 0.5 秒待つ)")] public float lidCloseDelay = 1.8f;
        [Tooltip("フタが閉じる時間")] public float lidCloseTime = 0.28f;
        [Tooltip("出てくるときの行きすぎ (0 = なし)")] public float riseOvershoot = 1.1f;

        [Header("表情")]
        public bool setExpressionOnOpen = true;
        public NspireExpression expressionOnOpen = NspireExpression.Maru;

        [Header("帰る前のバイバイ")]
        public bool waveBeforeClose = true;
        public NspireExpression expressionOnClose = NspireExpression.Nikkori;
        [Tooltip("バイバイしている秒数 (腕を上げ下げする時間を含む)")] public float waveDuration = 2.2f;
        [Tooltip("腕を下ろしてから沈み始めるまで (秒)")] public float waveAfterPause = 0.35f;

        [Header("動かされていたとき (MoveCharacter)")]
        [Tooltip("穴の上から動かされていたら、帰る前にこの速さで穴の上へ戻る (m/秒)")] public float returnSpeed = 0.6f;
        [Tooltip("穴の上へ戻るときに、ふわっと浮く高さ (m)")] public float returnHop = 0.03f;

        [Header("みんなにバイバイ (SayByeToEveryone)")]
        [Tooltip("見ている人たちのいる所。空なら、ユーザーの反対側を向く")] public Transform audience;
        [Tooltip("振り向くのにかける秒数。このあと手を振り始める")] public float byeTurnTime = 1.4f;
        [Tooltip("みんなに手を振っている秒数 (「みんな、バイバイ！」の声が終わる長さに)")] public float byeWaveDuration = 2.8f;
        [Tooltip("振り向いて、手を振り始めたとき。ここで「バイバイ」の声や文字を出す")] public UnityEvent onSayBye = new UnityEvent();
        bool _bye, _byeSaid;

        [Header("穴の見た目 (ビルダーが自動で設定)")]
        public Material depthMaskMaterial;
        public Material pitMaterial;
        [Tooltip("デモ用: マスクの代わりに見える床として描く材質 (本番では空のまま)")] public Material surfaceMaterialOverride;

        [Header("のぞく (Peek)")]
        [Tooltip("のぞくときのフタの角度 (度)")] public float peekLidAngle = 28f;
        [Tooltip("のぞくときにフタを持ち上げる高さ (m)。頭 (耳) でフタを持ち上げているように")] public float peekLidLift = 0.05f;
        [Tooltip("のぞくときの出る量 (0 = 隠れている, 1 = 出きった)。目から上が穴のふちから出るくらい")] public float peekAmount = 0.3f;
        [Tooltip("のぞくとき、穴の手前 (ユーザー側) へ寄る距離 (m)。手前のふちの外の床に両手をつけるように")] public float peekForward = 0.1f;
        [Tooltip("フタが開いてから顔を出し始めるまで")] public float peekRiseDelay = 0.8f;
        [Tooltip("顔を出す時間")] public float peekRiseTime = 1.2f;
        [Tooltip("のぞいている所から出きるまでの時間")] public float emergeTime = 1.5f;
        public UnityEvent onPeeked = new UnityEvent();

        [Header("呼ばれたとき (Call)")]
        [Tooltip("床から出てくる「！」(ビルダーが自動で設定)")] public NspireCallMark callMark;
        [Tooltip("のぞききってから「！」が消えるまで (秒)")] public float callMarkStay = 0.5f;
        float _markPop = -1f;
        bool _openAfterPeek;      // のぞききる前に Open() が呼ばれた → のぞききってから全部出る

        [Header("その他")]
        [Tooltip("帰るとき、カバンから出した資料をしまわずに空間に残す。残した資料は onWindowsLeft で受け取る")] public bool leaveWindowsOnClose = true;
        /// <summary>資料を残して帰るとき、残した GameObject を渡す (つかむ・投げるなどの操作を付ける所)。</summary>
        public event System.Action<System.Collections.Generic.List<GameObject>> onWindowsLeft;
        public bool openOnStart;
        public UnityEvent onOpened = new UnityEvent();
        public UnityEvent onClosed = new UnityEvent();

        State _state = State.Closed;
        float _timer;
        float _deep;      // 穴の奥へさらに沈んでいる量 (0..1)
        float _fromLid, _fromAmount = 1f, _lidNow, _amountNow, _offNow, _fromOff;
        bool _pendingClose;
        Quaternion _lidRest;
        Vector3 _lidRestPos;
        float _liftNow, _fromLift;
        Vector3 _charBaseScale = Vector3.one;
        Vector3 _away, _returnFrom;   // 出きったキャラが穴の上から動かされている量 (world, m) / 戻り始めたときの量
        float _returnTime;
        bool _inited;
        Renderer _maskRenderer;

        /// <summary>閉じていない (のぞいている間も含む)。帰るために穴の上へ戻っている間は false。</summary>
        public bool IsOpen => _state != State.Closed && _state != State.Closing && _state != State.Returning;
        public bool IsBusy => _state == State.Opening || _state == State.Closing || _state == State.Peeking || _state == State.Emerging || _state == State.Calling || _state == State.Returning;
        /// <summary>のぞいている (顔だけ出している) 途中 / 最中。「！」が出ている間も含む。</summary>
        public bool IsPeeking => _state == State.Peeking || _state == State.Peeked || _state == State.Calling;
        /// <summary>呼ばれて「！」が出ている (まだのぞき始めていない)。</summary>
        public bool IsCalling => _state == State.Calling;
        /// <summary>どれだけ出ているか (0 = 隠れている, peekAmount = のぞいている, 1 = 出きった)。</summary>
        public float OutAmount => _amountNow;
        /// <summary>のぞいている = 0 〜 出きった = 1。ウィンドウの高さを合わせるときなどに。</summary>
        public float EmergeProgress => Mathf.Clamp01(Mathf.InverseLerp(peekAmount, 1f, _amountNow));
        /// <summary>みんなにバイバイしている途中 (出てくるのを待つ間・振り向き・手振り)。沈み始めたら false。</summary>
        public bool IsSayingBye => _bye && (_pendingClose || _state == State.Returning || (_state == State.Closing && _timer < 0f));
        /// <summary>全部出きっている。</summary>
        public bool IsFullyOut => _state == State.Opened;
        /// <summary>MoveCharacter で動かせる (全部出きっていて、帰ろうとしていない)。</summary>
        public bool CanMoveCharacter => _state == State.Opened && !_pendingClose;

        float Horizontalness => Mathf.Abs(Vector3.Dot(transform.up, Vector3.up));   // 1 = 床・机, 0 = 壁
        float OpenDuration => Mathf.Max(lidOpenTime, riseDelay + riseTime);
        float CloseDuration => Mathf.Max(sinkTime, (_fromAmount < 0.99f ? sinkTime : lidCloseDelay) + lidCloseTime);

        // ------------------------------------------------------------------ 公開 API
        [ContextMenu("Open")]
        public void Open()
        {
            Init();
            if (_state == State.Calling || _state == State.Peeking) { _openAfterPeek = true; return; }
            if (_state == State.Peeked)
            {
                // のぞいている所から全部出てくる
                _state = State.Emerging;
                _timer = 0f;
                _fromLid = CurrentLid();
                _fromLift = _liftNow;
                _fromOff = _offNow;
                _fromAmount = peekAmount;
                if (character) character.peekTarget = 0f;
                return;
            }
            if (_state == State.Returning)
            {
                // 穴の上へ戻る途中に呼び戻されたら、その場に留まる
                _state = State.Opened;
                _bye = false;
                _away = KeepAbovePlane(_away);
                return;
            }
            if (IsOpen) return;
            _bye = false;   // 帰る途中に呼び戻されたら、バイバイはやめる
            _state = State.Opening;
            _timer = 0f;
            _offNow = 0f;
            if (character) character.peekTarget = 0f;
            if (character) character.ClearFacing();
            if (character)
            {
                character.gameObject.SetActive(true);
                if (setExpressionOnOpen) character.SetExpression(expressionOnOpen);
                FaceUser();
            }
            PoseOpen(0f);
        }

        /// <summary>
        /// ユーザーがキャラを呼んだとき: 床から「！」がぴょこんと出て、そのあとキャラがのぞく。
        /// のぞいたあとは Peek() と同じ (onPeeked が呼ばれ、Open() で全部出てくる)。もう出ているときは何もしない。
        /// </summary>
        [ContextMenu("Call")]
        public void Call()
        {
            Init();
            if (_state != State.Closed) return;
            if (!callMark) { Peek(); return; }
            _state = State.Calling;
            _timer = 0f;
            _openAfterPeek = false;
            _markPop = -1f;
            callMark.Play();
        }

        /// <summary>フタを少し開けて、顔だけのぞかせる。そのあと Open() で全部出てくる。</summary>
        [ContextMenu("Peek")]
        public void Peek()
        {
            Init();
            if (_state != State.Closed) return;
            _openAfterPeek = false;
            StartPeek();
        }

        void StartPeek()
        {
            _state = State.Peeking;
            _timer = 0f;
            if (character)
            {
                character.gameObject.SetActive(true);
                if (setExpressionOnOpen) character.SetExpression(expressionOnOpen);
                character.peekTarget = 1f;
                character.SnapPeek(1f);
                FaceUser();
            }
            PosePeek(0f);
        }

        [ContextMenu("Close")]
        public void Close()
        {
            if (_state == State.Closing || _state == State.Returning) return;   // もう帰る途中 (みんなにバイバイの途中も含む)
            _bye = false;
            if (_state != State.Opened) _pendingClose = false;   // 出きるのを待っていたバイバイは取り消し
            CloseCore();
        }

        /// <summary>
        /// みんなにバイバイして帰る: ユーザーの反対側 (audience があればそちら) を向く → onSayBye → 笑顔で手を振る → そのまま沈んで帰る。
        /// のぞいているだけのときは、全部出てきてからする。壁では反対側を向けないので、ユーザーの方を向いたままする。
        /// </summary>
        /// <returns>始められたか (閉じている・もう帰る途中なら false)。</returns>
        public bool SayByeToEveryone()
        {
            Init();
            if (!IsOpen) return false;
            _bye = true;
            if (_state == State.Opened) { CloseCore(); return true; }
            if (IsPeeking) Open();
            _pendingClose = true;      // 出きったら始める
            return true;
        }

        [ContextMenu("Say Bye To Everyone")]
        void SayByeMenu() => SayByeToEveryone();

        /// <summary>
        /// 出きっているキャラを、穴の上から delta (world, m) だけ動かす (手で持って動かすときなど)。穴は動かない。
        /// 平面より下へは動かさない (穴のまわりのマスクで隠れるので)。帰るときは、まず穴の上へ戻ってから沈む。
        /// 実際に動いた量を返す (動かせないときは 0)。
        /// </summary>
        public Vector3 MoveCharacter(Vector3 delta)
        {
            if (!CanMoveCharacter || !character) return Vector3.zero;
            var before = _away;
            _away = KeepAbovePlane(_away + delta);
            var moved = _away - before;
            character.transform.position += moved;
            return moved;
        }

        // しっぽの先が平面からこの高さ (m) より下にならないようにする
        const float k_MinAbovePlane = 0.02f;

        Vector3 KeepAbovePlane(Vector3 away)
        {
            float lowest = k_MinAbovePlane - Mathf.Lerp(wallHoverDistance, hoverHeight, Horizontalness);
            float n = Vector3.Dot(away, transform.up);
            return n < lowest ? away + transform.up * (lowest - n) : away;
        }

        float ReturnTime(Vector3 away) => Mathf.Clamp(away.magnitude / Mathf.Max(0.01f, returnSpeed), 0.35f, 1.5f);

        void CloseCore()
        {
            Init();
            if (!IsOpen) return;
            _openAfterPeek = false;
            if (callMark) callMark.Pop();
            if (_state == State.Calling)
            {
                // まだ「！」だけ: そのまま消して終わり
                _state = State.Closed;
                onClosed.Invoke();
                return;
            }
            if (character) character.SetThinking(false);
            // カバンからウィンドウを出しているときは、先にしまってから帰る
            var bag = character ? character.GetComponent<NspireBagPresenter>() : null;
            if (leaveWindowsOnClose && bag && Application.isPlaying && !bag.IsBusy && bag.WindowCount > 0)
            {
                var left = bag.ReleaseWindows();
                if (left.Count > 0) onWindowsLeft?.Invoke(left);
            }
            if (bag && Application.isPlaying && (bag.WindowCount > 0 || bag.IsBusy || bag.IsSearching))
            {
                if (_pendingClose) return;
                _pendingClose = true;
                if (bag.WindowCount > 0 && !leaveWindowsOnClose) bag.HideAll(); else if (bag.IsSearching) bag.EndSearch();
                return;
            }
            _pendingClose = false;
            if (_state == State.Opened && _away.sqrMagnitude > 1e-6f)
            {
                // 穴の上から動かされていたら、まず穴の上へ戻る (戻りきったら、もう一度ここから帰り始める)
                _state = State.Returning;
                _timer = 0f;
                _returnFrom = _away;
                _returnTime = ReturnTime(_away);
                return;
            }
            var fromPeek = _state == State.Peeking || _state == State.Peeked;
            _fromLid = CurrentLid();
            _fromLift = _liftNow;
            _fromOff = _offNow;
            _fromAmount = CurrentAmount();
            _state = State.Closing;
            _timer = 0f;
            if (character) character.peekTarget = 0f;
            if (_bye && character)
            {
                _byeSaid = false;
                character.SetExpression(expressionOnClose);
                if (Horizontalness > 0.7f)
                {
                    var user = character.ResolveLookTarget();
                    Vector3 at = character.transform.position;
                    character.SetFacing(audience ? audience.position - at : user ? at - user.position : -transform.forward);
                }
                _timer = -(byeTurnTime + byeWaveDuration + character.waveBlendTime + waveAfterPause);
            }
            else if (waveBeforeClose && character && !fromPeek)
            {
                // 笑顔でこっちを向いて、左手でバイバイしてから帰る
                character.SetExpression(expressionOnClose);
                character.TurnToUser();
                character.StartWave(waveDuration);
                _timer = -(waveDuration + character.waveBlendTime + waveAfterPause);
            }
            PoseClose(_timer);
        }

        [ContextMenu("Toggle")]
        public void Toggle()
        {
            if (IsOpen) Close(); else Open();
        }

        /// <summary>
        /// 検出した平面の上に置く。point = 置く位置, normal = 平面の法線 (上向き / 部屋側向き)。
        /// viewer を渡すと、床・机ではキャラがその人の方を向いて出てくる (フタは奥に開く)。
        /// 壁ではフタが上の辺を軸に開く。
        /// </summary>
        public void PlaceOnPlane(Vector3 point, Vector3 normal, Transform viewer = null)
        {
            Init();
            normal = normal.normalized;
            Vector3 fwd;
            if (Mathf.Abs(Vector3.Dot(normal, Vector3.up)) > 0.7f)
            {
                Vector3 toViewer = viewer ? viewer.position - point : -Vector3.forward;
                fwd = Vector3.ProjectOnPlane(toViewer, normal);
                if (fwd.sqrMagnitude < 1e-6f) fwd = Vector3.ProjectOnPlane(Vector3.forward, normal);
            }
            else
            {
                fwd = Vector3.ProjectOnPlane(Vector3.down, normal);   // ヒンジ (= -forward) が上の辺に来る
            }
            var charAt = character ? character.transform.position : Vector3.zero;
            transform.SetPositionAndRotation(point, Quaternion.LookRotation(fwd.normalized, normal));
            if (_state == State.Closed) SnapClosed();
            else if (_state == State.Returning && character)
            {
                // 穴の上へ戻る途中に穴を置き直したら、今いる所から新しい穴の上へ戻り直す (瞬間移動しない)
                _away = _returnFrom = charAt - EmergedPos();
                _timer = 0f;
                _returnTime = ReturnTime(_away);
            }
        }

        /// <summary>開いた直後〜開ききりまでの見た目を t 秒の時点で表示 (エディタでの確認用)。</summary>
        public void PreviewOpen(float t)
        {
            Init();
            if (character) { character.gameObject.SetActive(true); FaceUser(); }
            PoseOpen(t);
        }

        /// <summary>閉じ始めから t 秒の時点の見た目を表示 (エディタでの確認用)。</summary>
        public void PreviewClose(float t)
        {
            Init();
            if (character) { character.gameObject.SetActive(true); FaceUser(); }
            PoseClose(t);
        }

        /// <summary>キャラを立てたまま、ユーザー (なければ穴の手前方向) に向ける。</summary>
        void FaceUser()
        {
            var tgt = character.ResolveLookTarget();
            if (tgt) character.FaceImmediately(tgt.position);
            else character.transform.rotation = UprightFacing(transform.forward);
        }

        // ------------------------------------------------------------------ 内部
        void Init()
        {
            if (_inited) return;
            _inited = true;
            if (lidHinge) { _lidRest = lidHinge.localRotation; _lidRestPos = lidHinge.localPosition; }
            if (character) _charBaseScale = character.transform.localScale;
            BuildHole();
            SnapClosed();
        }

        void Awake() => Init();

        void Start()
        {
            if (openOnStart) Open();
        }

        void Update()
        {
            if (_pendingClose && _state == State.Opened)
            {
                var bag = character ? character.GetComponent<NspireBagPresenter>() : null;
                if (!bag || !bag.IsBusy) { _pendingClose = false; CloseCore(); }
            }
            if (_markPop >= 0f)
            {
                _markPop -= Time.deltaTime;
                if (_markPop < 0f && callMark) callMark.Pop();
            }
            if (_state == State.Calling)
            {
                _timer += Time.deltaTime;
                if (_timer >= callMark.LeadTime) StartPeek();
            }
            else if (_state == State.Opening)
            {
                _timer += Time.deltaTime;
                PoseOpen(_timer);
                if (_timer >= OpenDuration)
                {
                    _state = State.Opened;
                    onOpened.Invoke();
                }
            }
            else if (_state == State.Peeking)
            {
                _timer += Time.deltaTime;
                PosePeek(_timer);
                if (_timer >= Mathf.Max(lidOpenTime, peekRiseDelay + peekRiseTime))
                {
                    _state = State.Peeked;
                    if (callMark && callMark.IsPlaying) _markPop = callMarkStay;
                    onPeeked.Invoke();
                    if (_openAfterPeek && _state == State.Peeked) { _openAfterPeek = false; Open(); }
                }
            }
            else if (_state == State.Emerging)
            {
                _timer += Time.deltaTime;
                PoseEmerge(_timer);
                if (_timer >= Mathf.Max(lidOpenTime, emergeTime))
                {
                    _state = State.Opened;
                    onOpened.Invoke();
                }
            }
            else if (_state == State.Peeked && character)
            {
                character.transform.position = CharAt(peekAmount);
            }
            else if (_state == State.Closing)
            {
                _timer += Time.deltaTime;
                if (_bye && !_byeSaid && character && _timer >= -(byeWaveDuration + character.waveBlendTime + waveAfterPause))
                {
                    _byeSaid = true;
                    character.StartWave(byeWaveDuration);
                    onSayBye.Invoke();
                }
                PoseClose(_timer);
                if (_timer >= CloseDuration)
                {
                    SnapClosed();
                    onClosed.Invoke();
                }
            }
            else if (_state == State.Returning)
            {
                _timer += Time.deltaTime;
                float u = Mathf.Clamp01(_timer / _returnTime);
                float e = u * u * (3f - 2f * u);
                float hop = returnHop * Mathf.Sin(u * Mathf.PI) * Mathf.Clamp01(_returnFrom.magnitude / 0.1f);
                _away = _returnFrom * (1f - e) + Vector3.up * hop;
                if (character) character.transform.position = EmergedPos() + _away;
                if (u >= 1f)
                {
                    _away = Vector3.zero;
                    _state = State.Opened;
                    CloseCore();
                }
            }
            else if (_state == State.Opened && character)
            {
                character.transform.position = EmergedPos() + _away;   // 平面が動いてもついていく (動かされていればその分ずらす)
            }
        }

        void SnapClosed()
        {
            _state = State.Closed;
            _bye = _pendingClose = false;
            if (character) character.ClearFacing();
            SetLid(0f);
            _amountNow = 0f;
            _offNow = 0f;
            _deep = 1f;
            _away = Vector3.zero;
            if (character)
            {
                character.transform.position = HiddenPos();
                character.transform.localScale = _charBaseScale;
                character.gameObject.SetActive(false);
            }
        }

        Vector3 HiddenPos()
        {
            float h = Horizontalness;
            float d = Mathf.Lerp(hiddenDepthWall, hiddenDepthFloor, h);
            return transform.position - transform.up * d - Vector3.up * (characterHeight * 0.5f * (1f - h));
        }

        Vector3 EmergedPos()
        {
            float h = Horizontalness;
            float d = Mathf.Lerp(wallHoverDistance, hoverHeight, h);
            return transform.position + transform.up * d - Vector3.up * (characterHeight * 0.5f * (1f - h));
        }

        Quaternion UprightFacing(Vector3 dir)
        {
            Vector3 d = Vector3.ProjectOnPlane(dir, Vector3.up);
            if (d.sqrMagnitude < 1e-6f) d = Vector3.ProjectOnPlane(-transform.up, Vector3.up);
            if (d.sqrMagnitude < 1e-6f) d = Vector3.forward;
            return Quaternion.LookRotation(d.normalized, Vector3.up);
        }

        Vector3 CharAt(float amount) => Vector3.LerpUnclamped(HiddenPos(), EmergedPos(), amount)
                                        + transform.forward * (peekForward * _offNow * Horizontalness) - transform.up * (vanishDepth * _deep);

        float CurrentLid() => _lidNow;
        float CurrentAmount() => _amountNow;

        void SetLid(float angle, float lift = 0f)
        {
            _lidNow = angle;
            _liftNow = lift;
            if (lidHinge) lidHinge.localPosition = _lidRestPos + Vector3.up * lift;
            if (lidHinge) lidHinge.localRotation = _lidRest * Quaternion.AngleAxis(-angle, Vector3.right);
        }

        void SetCharacter(Vector3 pos, float stretch)
        {
            if (!character) return;
            character.transform.position = pos;
            character.transform.localScale = Vector3.Scale(_charBaseScale,
                new Vector3(1f - 0.06f * stretch, 1f + 0.12f * stretch, 1f - 0.06f * stretch));
        }

        void PoseOpen(float t)
        {
            SetLid(lidOpenAngle * EaseOutBack(Mathf.Clamp01(t / Mathf.Max(0.01f, lidOpenTime)), 2.0f));
            float u = Mathf.Clamp01((t - riseDelay) / Mathf.Max(0.01f, riseTime));
            _deep = RiseDeep(u);
            float p = EaseOutBack(u, riseOvershoot);
            _amountNow = p;
            SetCharacter(CharAt(p), Mathf.Sin(u * Mathf.PI));
        }

        void PosePeek(float t)
        {
            // フタをそっと少しだけ持ち上げて、ゆっくり顔を出す
            float l = Mathf.Clamp01(t / Mathf.Max(0.01f, lidOpenTime * 1.6f));
            float sl = l * l * (3f - 2f * l);
            SetLid(peekLidAngle * sl, peekLidLift * sl);
            float u = Mathf.Clamp01((t - peekRiseDelay) / Mathf.Max(0.01f, peekRiseTime));
            _deep = RiseDeep(u);
            float p = peekAmount * EaseOutBack(u, 0.8f);
            _amountNow = p;
            _offNow = 1f;
            SetCharacter(CharAt(p), Mathf.Sin(u * Mathf.PI) * 0.4f);
        }

        void PoseEmerge(float t)
        {
            // フタを全部開けて、ぴょんと出てくる
            float l = Mathf.Clamp01(t / Mathf.Max(0.01f, lidOpenTime));
            SetLid(Mathf.LerpUnclamped(_fromLid, lidOpenAngle, EaseOutBack(l, 2.0f)), _fromLift * (1f - l * l * (3f - 2f * l)));
            float u = Mathf.Clamp01((t - 0.1f) / Mathf.Max(0.01f, emergeTime - 0.1f));
            float p = Mathf.LerpUnclamped(_fromAmount, 1f, EaseOutBack(u, riseOvershoot));
            _amountNow = p;
            _offNow = _fromOff * (1f - Mathf.Clamp01(u * 1.5f));
            _deep = 0f;
            SetCharacter(CharAt(p), Mathf.Sin(u * Mathf.PI));
        }

        void PoseClose(float t)
        {
            float u = Mathf.Clamp01(t / Mathf.Max(0.01f, sinkTime));
            float p = EaseInBack(u, 0.9f);
            _amountNow = Mathf.LerpUnclamped(_fromAmount, 0f, p);
            _offNow = _fromOff;
            // 止まらずにそのまま奥まで沈んで、穴の底の奥へ消える
            float dv = Mathf.Clamp01((u - 0.4f) / 0.6f);
            _deep = dv * dv;
            SetCharacter(CharAt(_amountNow), Mathf.Sin(u * Mathf.PI) * 0.7f * _fromAmount);
            // のぞいていただけのときは、沈んだらすぐフタを閉める
            float delay = _fromAmount < 0.99f ? sinkTime : lidCloseDelay;
            float v = Mathf.Clamp01((t - delay) / Mathf.Max(0.01f, lidCloseTime));
            float b = 1f - EaseOutBounce(v);
            SetLid(_fromLid * b, _fromLift * Mathf.Clamp01(b));
        }

        // 出てくるとき: 奥の暗がりから上がってくる (フタが開いても、待っている頭は見えない)
        static float RiseDeep(float u) { float k = 1f - Mathf.Clamp01(u / 0.45f); return k * k; }

        static float EaseOutBack(float x, float s)
        {
            x -= 1f;
            return 1f + (s + 1f) * x * x * x + s * x * x;
        }

        static float EaseInBack(float x, float s) => (s + 1f) * x * x * x - s * x * x;

        static float EaseOutBounce(float x)
        {
            // 閉じたあと小さく1回はねる
            if (x < 0.75f) { float a = x / 0.75f; return a * a; }
            float b = (x - 0.875f) / 0.125f;
            return 1f - 0.06f * (1f - b * b);
        }

        // ---- 穴のまわりのマスク (平面) と、穴の内側の暗い箱 ----
        void BuildHole()
        {
            float hi = holeSize * 0.5f, ho = Mathf.Max(maskSize * 0.5f, hi + 0.01f);

            var mask = new Mesh { name = "NspireHoleMask" };
            mask.vertices = new[]
            {
                new Vector3(-ho, 0, -ho), new Vector3(ho, 0, -ho), new Vector3(ho, 0, ho), new Vector3(-ho, 0, ho),
                new Vector3(-hi, 0, -hi), new Vector3(hi, 0, -hi), new Vector3(hi, 0, hi), new Vector3(-hi, 0, hi),
            };
            mask.triangles = new[]
            {
                0, 4, 1, 1, 4, 5,   1, 5, 2, 2, 5, 6,   2, 6, 3, 3, 6, 7,   3, 7, 0, 0, 7, 4,
            };
            mask.RecalculateNormals();
            mask.RecalculateBounds();
            _maskRenderer = MakeChild("HoleMask", mask, surfaceMaterialOverride ? surfaceMaterialOverride : depthMaskMaterial);

            // 内側の箱: 上が開いていて、面は内向き
            float d = pitDepth;
            var v = new System.Collections.Generic.List<Vector3>();
            var tri = new System.Collections.Generic.List<int>();
            void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 e)
            {
                int i = v.Count; v.Add(a); v.Add(b); v.Add(c); v.Add(e);
                tri.AddRange(new[] { i, i + 1, i + 2, i, i + 2, i + 3 });
            }
            Vector3 P(float x, float y, float z) => new Vector3(x, y, z);
            Quad(P(-hi, 0, -hi), P(-hi, -d, -hi), P(hi, -d, -hi), P(hi, 0, -hi));    // 手前の壁
            Quad(P(hi, 0, hi), P(hi, -d, hi), P(-hi, -d, hi), P(-hi, 0, hi));        // 奥の壁
            Quad(P(-hi, 0, hi), P(-hi, -d, hi), P(-hi, -d, -hi), P(-hi, 0, -hi));    // 左
            Quad(P(hi, 0, -hi), P(hi, -d, -hi), P(hi, -d, hi), P(hi, 0, hi));        // 右
            Quad(P(-hi, -d, -hi), P(-hi, -d, hi), P(hi, -d, hi), P(hi, -d, -hi));    // 底
            var pit = new Mesh { name = "NspireHolePit" };
            pit.SetVertices(v);
            pit.SetTriangles(tri, 0);
            pit.RecalculateNormals();
            pit.RecalculateBounds();
            MakeChild("HolePit", pit, pitMaterial);
        }

        Renderer MakeChild(string name, Mesh mesh, Material mat)
        {
            var old = transform.Find(name);
            if (old)
            {
                if (Application.isPlaying) Destroy(old.gameObject);
                else DestroyImmediate(old.gameObject);
            }
            var go = new GameObject(name);
            go.hideFlags = HideFlags.DontSave;
            go.transform.SetParent(transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = mat;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            return r;
        }
    }
}
