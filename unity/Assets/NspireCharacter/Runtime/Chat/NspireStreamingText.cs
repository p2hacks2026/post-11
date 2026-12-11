using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace Nspire.Chat
{
    /// <summary>
    /// AI の返事の出し方: 届いた文字を少しずつ前から順に出し、出た文字はうすい灰色の透明から
    /// ふわっと濃くなる。前の文字ほど先に濃くなるので、書いている先端がグラデーションになる。
    /// TMP_Text と同じ GameObject に付ける。
    /// </summary>
    [RequireComponent(typeof(TMP_Text))]
    public class NspireStreamingText : MonoBehaviour
    {
        [Tooltip("1 秒に出す文字数 (ふだん)")] public float charsPerSecond = 38f;
        [Tooltip("まだ出していない文字がたまったときは、この秒数で出しきるくらいに速める")] public float catchUpSeconds = 1.2f;
        [Tooltip("1 文字が透明から濃くなるまでの秒数")] public float fadeSeconds = 0.5f;
        [Tooltip("出はじめの色 (ここから文字の色へ変わる)")] public Color fadeFromColor = new Color(0.72f, 0.72f, 0.72f, 0f);

        /// <summary>表示している文字が変わったとき (大きさの再計算用)。</summary>
        public event Action textChanged;

        TMP_Text _text;
        readonly System.Text.StringBuilder _target = new System.Text.StringBuilder();
        readonly List<float> _shownAt = new List<float>();
        float _cursor;
        int _shown;
        float _clock;
        bool _complete;
        bool _registered;
        bool _settledApplied;

        /// <summary>届いた文字を全部出し終えて、濃くなり終えたか。</summary>
        public bool IsFinished => _complete && _shown >= _target.Length && _clock - LastShownTime >= fadeSeconds;
        /// <summary>届いた文字を全部出したか (フェードは途中でもよい)。</summary>
        public bool IsCaughtUp => _shown >= _target.Length;
        public string FullText => _target.ToString();

        float LastShownTime => _shownAt.Count > 0 ? _shownAt[_shownAt.Count - 1] : -999f;

        void Awake()
        {
            _text = GetComponent<TMP_Text>();
        }

        void OnEnable()
        {
            if (!_registered) { Canvas.willRenderCanvases += ApplyColors; _registered = true; }
        }

        void OnDisable()
        {
            if (_registered) { Canvas.willRenderCanvases -= ApplyColors; _registered = false; }
        }

        /// <summary>最初からやり直す。</summary>
        public void Clear()
        {
            if (!_text) _text = GetComponent<TMP_Text>();
            _target.Clear();
            _shownAt.Clear();
            _cursor = 0f;
            _shown = 0;
            _complete = false;
            _settledApplied = false;
            _text.text = string.Empty;
            textChanged?.Invoke();
        }

        /// <summary>届いた文字を足す (少しずつ出ていく)。</summary>
        public void Append(string delta)
        {
            if (string.IsNullOrEmpty(delta)) return;
            _target.Append(delta);
            _complete = false;
            _settledApplied = false;
        }

        /// <summary>もう文字は届かない (残りを出しきったら終わり)。</summary>
        public void Complete() => _complete = true;

        /// <summary>すぐに全部を濃い色で出す。</summary>
        public void ShowAllImmediately()
        {
            _shown = _target.Length;
            _cursor = _shown;
            while (_shownAt.Count < _shown) _shownAt.Add(-999f);
            SetText();
        }

        void Update() => Advance(Time.unscaledDeltaTime);

        /// <summary>時間を進める (ふだんは Update が呼ぶ。エディターの確認用にも使う)。</summary>
        public void Advance(float dt)
        {
            if (!_text) _text = GetComponent<TMP_Text>();
            _clock += dt;
            var backlog = _target.Length - _cursor;
            if (backlog > 0f)
            {
                var rate = Mathf.Max(charsPerSecond, backlog / Mathf.Max(0.1f, catchUpSeconds));
                _cursor = Mathf.Min(_target.Length, _cursor + rate * dt);
                var next = Mathf.FloorToInt(_cursor);
                // サロゲートペア (絵文字など) の途中で切らない
                if (next < _target.Length && next > 0 && char.IsHighSurrogate(_target[next - 1])) next++;
                if (next != _shown)
                {
                    // 同じフレームで出た文字も、前から少しずつずらして濃くする
                    var count = next - _shown;
                    for (var i = 0; i < count; i++)
                        _shownAt.Add(_clock - dt * (1f - (i + 1f) / count));
                    _shown = next;
                    SetText();
                }
            }
        }

        void SetText()
        {
            _text.text = _target.ToString(0, _shown);
            _text.ForceMeshUpdate();
            textChanged?.Invoke();
        }

        /// <summary>文字ごとの色を今の時間に合わせる (描画の直前に呼ばれる)。</summary>
        public void ApplyColors()
        {
            if (!_text) _text = GetComponent<TMP_Text>();
            if (!_text || !isActiveAndEnabled) return;
            var info = _text.textInfo;
            if (info == null || info.characterCount == 0) return;
            // 濃くなり終えたら、最後に 1 回だけ全部を文字の色にして、あとはさわらない
            var settled = _complete && _shown >= _target.Length && _clock - LastShownTime > fadeSeconds;
            if (settled && _settledApplied) return;
            _settledApplied = settled;

            var baseColor = (Color)_text.color;
            var changed = false;
            for (var i = 0; i < info.characterCount; i++)
            {
                var ci = info.characterInfo[i];
                if (!ci.isVisible) continue;
                var src = ci.index;
                var t = src < _shownAt.Count ? Mathf.Clamp01((_clock - _shownAt[src]) / Mathf.Max(0.01f, fadeSeconds)) : 0f;
                t = t * t * (3f - 2f * t);
                var c = (Color32)Color.Lerp(fadeFromColor, baseColor, t);
                var colors = info.meshInfo[ci.materialReferenceIndex].colors32;
                if (colors == null) continue;
                var v = ci.vertexIndex;
                if (v + 3 >= colors.Length) continue;
                colors[v] = c; colors[v + 1] = c; colors[v + 2] = c; colors[v + 3] = c;
                changed = true;
            }
            if (changed) _text.UpdateVertexData(TMP_VertexDataUpdateFlags.Colors32);
        }
    }
}
