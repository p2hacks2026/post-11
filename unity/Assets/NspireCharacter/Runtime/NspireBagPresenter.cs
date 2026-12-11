using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;

namespace Nspire.Character
{
    /// <summary>
    /// カバンを開けてゴソゴソ探す (読み込み・分析中) → 見つけたらウィンドウを 1 つずつニュルンと出す → しまう。
    ///   StartSearch()            探し始める (ロード中の演出)
    ///   ShowWindow(texture)      1 枚取り出す (探している最中に呼ぶと、見つけた動き → 取り出し → また探す)
    ///   EndSearch()              探すのをやめる (フタを閉じる)
    ///   HideAll()                出したウィンドウをカバンにしまう
    /// </summary>
    [DefaultExecutionOrder(100)]
    public class NspireBagPresenter : MonoBehaviour
    {
        public NspireCharacter character;
        [Tooltip("ウィンドウ用のマテリアル (テクスチャは _BaseMap に入れる)")] public Material windowMaterial;
        public Vector2 defaultWindowSize = new Vector2(0.22f, 0.15f);
        [Tooltip("ウィンドウを置く位置 (キャラから見た位置: x 右 / y 上 / z ユーザー側, m)。足りないぶんは最後の位置から少しずつずらす")]
        public Vector3[] slots =
        {
            new Vector3(0.22f, 0.20f, 0.06f),     // カバンのある側 (キャラの右 = ユーザーから見て左)
            new Vector3(-0.22f, 0.20f, 0.06f),
            new Vector3(0f, 0.37f, 0.03f),        // 頭の上
        };

        [Header("カバン")]
        [Tooltip("フタを開く角度 (度)。約 118 度をこえると服に当たる")] public float flapOpenAngle = 108f;
        public float flapOpenTime = 0.35f;
        [Tooltip("カバンの上まで手を持っていく秒数")] public float reachTime = 0.45f;
        [Tooltip("カバンの上から口へ手を下ろす秒数")] public float dipTime = 0.35f;
        [Tooltip("カバンの上で待つ位置 (カバンの口から 上 / 前, m)")] public Vector2 hoverOffset = new Vector2(0.07f, 0.035f);
        public enum SearchStyle { TouchFront, AboveMouth }
        [Tooltip("探し方。TouchFront = 閉じたカバンに手を当ててゴソゴソ (取り出すときだけフタを開ける) / AboveMouth = フタを開けて口の上でゴソゴソ (手は当てない)")]
        public SearchStyle searchStyle = SearchStyle.TouchFront;
        [Tooltip("TouchFront: ひじを張る向き (右 / 上 / 前)")] public Vector3 touchPole = new Vector3(1f, 1f, 0f);
        [Tooltip("TouchFront: 手を当てる場所の目安 (カバンの中心から 外側 / 上 / 前, m)。ここにいちばん近い表面に手の玉が触れる")] public Vector3 touchPoint = new Vector3(0.012f, 0.05f, 0.01f);
        [Tooltip("TouchFront: 手と面のすき間 (m)。0 でぴったり")] public float touchGap = 0.0002f;
        [Tooltip("AboveMouth でゴソゴソする位置。TouchFront ではフタを開けるときに手を離しておく位置 (カバンの口から 上 / 前, m)")] public Vector2 inBagOffset = new Vector2(0.035f, 0.006f);
        [Tooltip("ゴソゴソするときの手の位置の横ずれ (m, + でキャラの外側)。外側に寄せると腕が横を向き、袖口が正面を向かない")] public float inBagSideOffset = 0.03f;

        [Header("ゴソゴソ (手だけ動かす)")]
        public NspireExpression expressionWhileSearching = NspireExpression.Gyu;
        public NspireExpression expressionOnFound = NspireExpression.Nikkori;
        public float rummageSpeed = 1f;
        [Tooltip("手を上下に動かす幅 (m)。下げすぎると袖がカバンに当たり、その分は手が引かれる")] public float rummageDepth = 0.008f;
        [Tooltip("手を左右に動かす幅 (m)")] public float rummageSide = 0.005f;
        [Tooltip("ゴソゴソ中にフタがゆれる角度 (度)")] public float flapShakeAngle = 2f;

        [Header("取り出し")]
        public float emergeTime = 1.1f;
        [Tooltip("まとめて出すとき、1 枚ずつずらす秒数 (0 で完全に同時)")] public float emergeStagger = 0.12f;
        public float retractTime = 0.7f;
        [Tooltip("引っぱり出すときに手を上げる高さ (m)")] public float pullHeight = 0.03f;

        public UnityEvent<int> onWindowShown;
        public UnityEvent onAllHidden;

        public bool IsSearching => _searching;
        public bool IsBusy => _job != null || _jobs.Count > 0;
        public int WindowCount => _windows.Count;

        readonly List<NspireGenieWindow> _windows = new List<NspireGenieWindow>();
        readonly Queue<IEnumerator> _jobs = new Queue<IEnumerator>();
        IEnumerator _job;
        Vector3 _pullDir = Vector3.up;
        List<NspireGenieWindow> _pendingBatch;     // まだ出し始めていない、まとめて出すウィンドウ
        bool _searching;
        float _dt, _time;
        // なめらかに追いかける値
        float _flap, _flapTgt, _reach, _reachTgt, _rummage, _rummageTgt, _pull, _pullTgt;
        float _dip, _dipTgt, _look, _lookTgt;

        // ------------------------------------------------------------ API
        [ContextMenu("Start Search")]
        public void StartSearch() => _jobs.Enqueue(DoStartSearch());

        public NspireGenieWindow ShowWindow(Texture texture) => ShowWindow(texture, defaultWindowSize);

        /// <summary>
        /// ウィンドウを出す。同じフレームに続けて呼んだ分 (と ShowWindows で渡した分) は、
        /// 1 回の「見つけた!」でまとめて全部いっしょに出てくる。
        /// </summary>
        public NspireGenieWindow ShowWindow(Texture texture, Vector2 size)
        {
            var w = CreateWindow(texture, size);
            if (_pendingBatch == null)
            {
                _pendingBatch = new List<NspireGenieWindow>();
                _jobs.Enqueue(DoShow(_pendingBatch));
            }
            _pendingBatch.Add(w);
            return w;
        }

        /// <summary>複数のウィンドウを 1 回でまとめて出す。</summary>
        public NspireGenieWindow[] ShowWindows(params Texture[] textures)
        {
            var r = new NspireGenieWindow[textures.Length];
            for (int i = 0; i < textures.Length; i++) r[i] = ShowWindow(textures[i]);
            _pendingBatch = null;
            return r;
        }

        [ContextMenu("End Search")]
        public void EndSearch() => _jobs.Enqueue(DoEndSearch());

        [ContextMenu("Hide All")]
        public void HideAll() => _jobs.Enqueue(DoHideAll());

        /// <summary>
        /// 出しきったウィンドウをキャラから切り離して、その場に残す (キャラが帰っても消えない)。
        /// 返した GameObject は、つかむ・投げるなどの操作をするアプリ側のもの。いらなくなったら Destroy する。
        /// </summary>
        public List<GameObject> ReleaseWindows()
        {
            var released = new List<GameObject>();
            for (int i = _windows.Count - 1; i >= 0; i--)
            {
                var w = _windows[i];
                if (!w || !w.gameObject.activeSelf || w.progress < 0.999f) continue;
                w.Evaluate(10f);   // プルンのゆれを終わらせて、平らな板にする
                w.transform.SetParent(null, true);
                _windows.RemoveAt(i);
                released.Insert(0, w.gameObject);
            }
            return released;
        }

        /// <summary>全部すぐに消す (アニメーションなし)。</summary>
        public void ClearImmediate()
        {
            _jobs.Clear();
            _job = null;
            _pendingBatch = null;
            foreach (var w in _windows) if (w) Destroy(w.gameObject);
            _windows.Clear();
            _searching = false;
            _flapTgt = _reachTgt = _rummageTgt = _pullTgt = _dipTgt = _lookTgt = 0f;
        }

        /// <summary>HideAll にかかるおおよその秒数。</summary>
        public float EstimateHideTime() => _windows.Count == 0 ? 0f : dipTime + reachTime + flapOpenTime + retractTime + 0.25f * (_windows.Count - 1) + flapOpenTime + 0.2f;

        // ------------------------------------------------------------ jobs
        IEnumerator Wait(float s)
        {
            for (float t = 0f; t < s; t += _dt) yield return null;
        }

        // フタを開ける → カバンの上へ手 → 口へ下ろす
        bool Touching => searchStyle == SearchStyle.TouchFront;

        IEnumerator HandIn()
        {
            _lookTgt = 1f;
            if (Touching)
            {
                // カバンに手を当てて探す: フタは閉じたまま (取り出すときだけ開ける)
                _reachTgt = 1f;
                yield return Wait(reachTime);
                _dipTgt = 1f;
                yield return Wait(dipTime);
                yield break;
            }
            _flapTgt = 1f;
            yield return Wait(flapOpenTime * 0.6f);
            _reachTgt = 1f;
            yield return Wait(reachTime);
            while (_flap < 0.98f) yield return null;
            _dipTgt = 1f;
            yield return Wait(dipTime);
        }

        // 逆の順で手を戻す
        IEnumerator HandOut()
        {
            _rummageTgt = 0f;
            _pullTgt = 0f;
            _dipTgt = 0f;
            yield return Wait(dipTime);
            _reachTgt = 0f;
            yield return Wait(reachTime);
        }

        IEnumerator DoStartSearch()
        {
            _searching = true;
            character.SetExpression(expressionWhileSearching);
            if (_dipTgt < 1f) yield return HandIn();
            _rummageTgt = 1f;
        }

        IEnumerator DoShow(List<NspireGenieWindow> batch)
        {
            if (_pendingBatch == batch) _pendingBatch = null;   // これより後の ShowWindow は次のまとまりへ
            bool wasSearching = _searching;
            if (_dipTgt < 1f) yield return HandIn();
            // 見つけた! → 手を引き上げながら、まとめて全部ニュルンと出す
            _rummageTgt = 0f;
            yield return Wait(0.15f);
            character.SetExpression(expressionOnFound);
            if (Touching)
            {
                // 手を少し離してからフタを開ける
                _dipTgt = 0f;
                yield return Wait(dipTime);
                _flapTgt = 1f;
                yield return Wait(flapOpenTime * 0.8f);
            }
            _pullTgt = 1f;
            Vector3 mouthNow = character.bagMouth ? character.bagMouth.position : character.transform.position;
            Vector3 avg = Vector3.zero;
            foreach (var w in batch) avg += w.transform.position / batch.Count;
            _pullDir = Vector3.ProjectOnPlane(avg - mouthNow, Vector3.up).normalized;
            foreach (var w in batch) w.gameObject.SetActive(true);
            float total = emergeTime + emergeStagger * (batch.Count - 1);
            var shown = new bool[batch.Count];
            for (float t = 0f; t < total; t += _dt)
            {
                for (int i = 0; i < batch.Count; i++)
                {
                    float u = Mathf.Clamp01((t - i * emergeStagger) / emergeTime);
                    batch[i].progress = 0.5f - 0.5f * Mathf.Cos(u * Mathf.PI);
                    if (u >= 1f && !shown[i]) { shown[i] = true; onWindowShown?.Invoke(_windows.IndexOf(batch[i])); }
                }
                yield return null;
            }
            for (int i = 0; i < batch.Count; i++)
            {
                batch[i].progress = 1f;
                if (!shown[i]) onWindowShown?.Invoke(_windows.IndexOf(batch[i]));
            }
            _pullTgt = 0f;
            yield return Wait(0.35f);
            if (Touching)
            {
                _flapTgt = 0f;
                yield return Wait(flapOpenTime);
            }
            if (wasSearching && _searching && _jobs.Count == 0)
            {
                // まだ探している → またゴソゴソ
                character.SetExpression(expressionWhileSearching);
                if (Touching) { _dipTgt = 1f; yield return Wait(dipTime); }
                _rummageTgt = 1f;
            }
            else if (!_searching && _jobs.Count == 0)
            {
                yield return CloseBag();
            }
        }

        IEnumerator DoEndSearch()
        {
            _searching = false;
            yield return CloseBag();
        }

        IEnumerator CloseBag()
        {
            yield return HandOut();
            _lookTgt = 0f;
            _flapTgt = 0f;
            yield return Wait(flapOpenTime);
        }

        IEnumerator DoHideAll()
        {
            // しまうのは出ているものだけ (このあとに出す順番待ちのウィンドウはまだ隠れている)
            if (!_windows.Exists(IsShown)) yield break;
            if (_reachTgt > 0f) yield return HandOut();
            _lookTgt = 0f;
            _flapTgt = 1f;
            yield return Wait(flapOpenTime);
            // 後に出したものから順にしまう (少しずつ重ねて)
            var list = _windows.FindAll(IsShown);
            list.Reverse();
            float stagger = 0.25f, total = retractTime + stagger * (list.Count - 1);
            for (float t = 0f; t < total; t += _dt)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    float u = Mathf.Clamp01((t - i * stagger) / retractTime);
                    list[i].progress = 0.5f + 0.5f * Mathf.Cos(u * Mathf.PI);
                }
                yield return null;
            }
            foreach (var w in list)
            {
                _windows.Remove(w);
                if (Application.isPlaying) Destroy(w.gameObject); else DestroyImmediate(w.gameObject);
            }
            yield return Wait(0.15f);
            _flapTgt = 0f;
            _searching = false;
            character.SetExpression(NspireExpression.Maru);
            yield return Wait(flapOpenTime);
            onAllHidden?.Invoke();
        }

        // ------------------------------------------------------------ windows
        static bool IsShown(NspireGenieWindow w) => w && w.gameObject.activeSelf;

        NspireGenieWindow CreateWindow(Texture tex, Vector2 size)
        {
            var go = new GameObject($"NspireWindow_{_windows.Count + 1}", typeof(MeshFilter), typeof(MeshRenderer));
            go.transform.SetParent(transform, false);
            var w = go.AddComponent<NspireGenieWindow>();
            w.source = character.bagMouth ? character.bagMouth : character.transform;
            w.size = size;
            w.progress = 0f;
            var mat = windowMaterial ? new Material(windowMaterial) : new Material(Shader.Find("Universal Render Pipeline/Unlit"));
            mat.name = go.name;
            if (tex)
            {
                if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", tex);
                mat.mainTexture = tex;
            }
            w.Init(mat);
            go.SetActive(false);
            _windows.Add(w);
            PlaceWindow(w, _windows.Count - 1);
            return w;
        }

        Vector3 SlotLocal(int i)
        {
            if (slots == null || slots.Length == 0) return new Vector3(0f, 0.3f, 0.05f);
            if (i < slots.Length) return slots[i];
            int extra = i - slots.Length + 1;
            return slots[slots.Length - 1] + new Vector3(0.03f * extra, 0.03f * extra, 0.01f * extra);
        }

        void PlaceWindow(NspireGenieWindow w, int i)
        {
            var root = character.transform;
            w.transform.position = root.TransformPoint(SlotLocal(i));
            var eye = character.ResolveLookTarget();
            Vector3 away = eye ? w.transform.position - eye.position : -root.forward;
            away = Vector3.ProjectOnPlane(away, Vector3.up);
            if (away.sqrMagnitude < 1e-6f) away = -root.forward;
            w.transform.rotation = Quaternion.LookRotation(away.normalized, Vector3.up);   // 表 (-Z 側) がユーザーを向く
        }

        // ------------------------------------------------------------ update
        void Awake()
        {
            if (!character) character = GetComponent<NspireCharacter>();
        }

        void Update() => Tick(Time.deltaTime);

        void LateUpdate() => LateTick(Time.deltaTime);

        /// <summary>動きを進める (キャラの Tick より前)。エディタでの確認用に public。</summary>
        public void Tick(float dt)
        {
            if (!character || dt <= 0f) return;
            _dt = dt;
            _time += dt * rummageSpeed;

            if (_job == null && _jobs.Count > 0) _job = _jobs.Dequeue();
            if (_job != null && !Step(_job)) _job = null;

            _flap = Mathf.MoveTowards(_flap, _flapTgt, dt / Mathf.Max(0.05f, flapOpenTime));
            _reach = Mathf.MoveTowards(_reach, _reachTgt, dt / Mathf.Max(0.05f, reachTime));
            _dip = Mathf.MoveTowards(_dip, _dipTgt, dt / Mathf.Max(0.05f, dipTime));
            _rummage = Mathf.MoveTowards(_rummage, _rummageTgt, dt * 4f);
            _pull = Mathf.MoveTowards(_pull, _pullTgt, dt * 3f);
            _look = Mathf.MoveTowards(_look, _lookTgt, dt * 2.5f);

            // フタ: パカっと開いて少しだけ行きすぎる / ゴソゴソ中は小さくゆれる
            float fe = _flapTgt > 0.5f ? EaseOutBack(_flap) : _flap * _flap * (3f - 2f * _flap);
            float shake = Mathf.Sin(_time * 23f) * flapShakeAngle * _rummage;
            if (Touching) shake = Mathf.Abs(shake);          // 閉じたフタは下へは動けない (こすられて少しカタカタ浮くだけ)
            character.flapAngle = flapOpenAngle * fe + shake;

            // 手 (玉の中心) の行き先: カバンの上 → 口の中。ゴソゴソは手だけを出し入れ＋左右に小さく
            var root = character.transform;
            Vector3 mouth = character.bagMouth ? character.bagMouth.position : root.position;
            character.GetBagFrame(out var bx, out var bf, out var bu);
            float de = _dip * _dip * (3f - 2f * _dip);
            float pe = _pull * _pull * (3f - 2f * _pull);
            float bob = Mathf.Abs(Mathf.Sin(_time * 6.1f)) * 0.7f + 0.3f * (0.5f + 0.5f * Mathf.Sin(_time * 9.3f + 1f));
            float side = Mathf.Sin(_time * 7.3f) * 0.7f + Mathf.Sin(_time * 11.9f + 2f) * 0.3f;
            Vector3 outward = Vector3.Dot(bx, root.right) >= 0f ? bx : -bx;
            Vector3 hover = mouth + bu * hoverOffset.x + bf * hoverOffset.y + outward * inBagSideOffset;
            Vector3 inBag = mouth + bu * (inBagOffset.x + rummageDepth * bob * _rummage) + bf * inBagOffset.y + outward * inBagSideOffset
                          + bx * (rummageSide * side * _rummage)
                          + bu * (pullHeight * pe) + _pullDir * (0.01f * pe);
            character.reachTarget = Vector3.Lerp(hover, inBag, de);
            if (searchStyle == SearchStyle.TouchFront && character.sleevePhysics
                && character.sleevePhysics.GetTouchBox(out var bc, out var bq, out var bh))
            {
                // 手の玉をカバンの表面にちょうど触れさせ、表面に沿ってこする (離れない・めり込まない)
                float sc = root.lossyScale.x;
                Vector3 ax = bq * Vector3.right, ay = bq * Vector3.up, az = bq * Vector3.forward;
                if (Vector3.Dot(az, bf) < 0f) az = -az;
                if (Vector3.Dot(ay, bu) < 0f) ay = -ay;
                Vector3 outX = Vector3.Dot(ax, outward) >= 0f ? ax : -ax;
                float rr = character.handBallRadius * sc + touchGap;
                Vector3 want = bc + outX * ((touchPoint.x + rummageSide * side * _rummage) * sc)
                                  + ay * ((touchPoint.y + rummageDepth * (bob - 0.5f) * _rummage) * sc)
                                  + az * (touchPoint.z * sc);
                character.sleevePhysics.TouchSurface(want, rr, out var touch, out var nrm);
                // 離すときは「口の上」(フタを開けても当たらない所) へ
                Vector3 ready = mouth + bu * inBagOffset.x + bf * inBagOffset.y + outward * inBagSideOffset;
                character.reachTarget = Vector3.Lerp(ready, touch, de) + bu * (pullHeight * pe) + _pullDir * (0.01f * pe);
                character.reachTouchBag = de * (1f - pe);
                character.reachLiftAxis = Vector3.zero;
            }
            else
            {
                character.reachTouchBag = 0f; character.reachLiftAxis = Vector3.zero;
            }
            character.reachPole = searchStyle == SearchStyle.TouchFront ? touchPole.x * root.right + touchPole.y * Vector3.up + touchPole.z * root.forward
                                                                        : root.right + Vector3.up;   // ひじは外・上へ (袖口が正面を向かず、カバンやフタに当たりにくい)
            character.reachWeight = _reach;
            character.headLookWeight = _look;
        }

        /// <summary>ウィンドウの形を更新 (キャラの Tick より後)。</summary>
        public void LateTick(float dt)
        {
            for (int i = 0; i < _windows.Count; i++)
            {
                var w = _windows[i];
                if (!w || !w.gameObject.activeSelf) continue;
                PlaceWindow(w, i);
                w.Evaluate(dt);
            }
        }

        static bool Step(IEnumerator e)
        {
            // 入れ子の IEnumerator も 1 フレームずつ進める
            if (e.Current is IEnumerator inner && Step(inner)) return true;
            return e.MoveNext();
        }

        static float EaseOutBack(float x)
        {
            const float s = 0.8f;   // 行きすぎは 2% ほど (フタが服に当たらない)
            x -= 1f;
            return 1f + (s + 1f) * x * x * x + s * x * x;
        }
    }
}
