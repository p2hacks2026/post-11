using System.Collections;
using System.Collections.Generic;
using System.Text;
using Nspire.Character;
using UnityEngine;
using UnityEngine.Events;

namespace Nspire.Chat
{
    /// <summary>
    /// チャットウィンドウ・AI・キャラクターをつなぐ。
    /// - 送る → 自分の吹き出し → AI の吹き出し (考え中)。考えている間、キャラはふつうの顔で下を向いて考える
    /// - 文字が届きはじめたら、顔を上げてにっこり。返事は流れて出る
    /// - 参考になる資料やページを見せるとき (ShowMaterials) だけ、カバンをゴソゴソ探して取り出す
    /// キャラクター (character) は空でもよい (チャットだけ動く)。
    /// </summary>
    public class NspireChatSession : MonoBehaviour
    {
        public NspireChatWindow window;
        [Tooltip("返事を作るところ (今は例文の NspireOfflineChatBackend)。使えないときは fallbackBackend を使う")]
        public NspireChatBackend backend;
        [Tooltip("予備 (オフラインの決まった返事など)。空でもよい")]
        public NspireChatBackend fallbackBackend;

        [Header("キャラクター (空でもよい)")]
        public NspireCharacter character;
        [Tooltip("キャラが出ているかの判定に使う (空なら、キャラが有効なら出ているとみなす)")]
        public NspireHatch hatch;
        public NspireExpression expressionWhileThinking = NspireExpression.Maru;
        public NspireExpression expressionWhileAnswering = NspireExpression.Nikkori;

        [Header("資料を見せる")]
        [Tooltip("資料を出す前に、カバンをゴソゴソ探す最短の秒数 (手を伸ばす時間も含む)")]
        public float materialSearchSeconds = 2.4f;
        [Tooltip("資料を置く位置 (キャラから見た位置: x 右 = ユーザーから見て左 / y 上 / z ユーザー側, m)。チャットに重ならないように左と上。空なら NspireBagPresenter の slots のまま")]
        public Vector3[] materialSlots =
        {
            new Vector3(0.25f, 0.20f, 0.06f),
            new Vector3(0.25f, 0.37f, 0.03f),
            new Vector3(0.02f, 0.37f, 0.03f),
        };

        [Header("会話")]
        [Tooltip("AI に送る会話の最大数 (古いものから落とす)")]
        public int maxHistory = 20;

        public UnityEvent<string> onUserMessage = new UnityEvent<string>();
        public UnityEvent<string> onAssistantMessage = new UnityEvent<string>();

        readonly List<NspireChatMessage> _history = new List<NspireChatMessage>();
        NspireChatReply _reply;
        NspireChatBackend _active;
        readonly Queue<Texture[]> _materials = new Queue<Texture[]>();
        Coroutine _presenting;
        bool _searching, _thinking, _smilePending;
        float _searchStart;

        public bool IsBusy => _reply != null;
        /// <summary>資料をカバンから出している途中 (ゴソゴソ〜出しきるまで)。</summary>
        public bool IsPresenting => _presenting != null;
        public IReadOnlyList<NspireChatMessage> History => _history;

        void Reset()
        {
            window = GetComponentInChildren<NspireChatWindow>();
            backend = GetComponent<NspireOfflineChatBackend>();
        }

        void OnEnable()
        {
            if (window) window.submitted += Send;
        }

        void OnDisable()
        {
            if (window) window.submitted -= Send;
            CancelReply();
        }

        /// <summary>ユーザーの発言を送る (ウィンドウの入力欄から自動で呼ばれる。音声入力の結果などを直接渡してもよい)。</summary>
        public void Send(string text)
        {
            text = text?.Trim();
            if (string.IsNullOrEmpty(text) || IsBusy || !window) return;

            window.Open();
            window.AddUserMessage(text);
            _history.Add(new NspireChatMessage(NspireChatRole.User, text));
            while (_history.Count > maxHistory) _history.RemoveAt(0);
            onUserMessage.Invoke(text);

            _reply = window.BeginReply();
            window.SubmitLocked = true;
            _smilePending = false;
            ComeOut();

            _active = backend && backend.IsAvailable ? backend : fallbackBackend;
            if (!_active)
            {
                FinishReply("返事を作る AI が設定されていません。");
                return;
            }

            _active.materialsFound = ShowMaterials;
            var reply = _reply;
            var sb = new StringBuilder();
            var started = false;
            _active.Send(_history,
                delta =>
                {
                    if (reply != _reply) return;
                    if (!started) { started = true; _smilePending = true; }
                    sb.Append(delta);
                    reply.Append(delta);
                },
                error =>
                {
                    if (reply != _reply) return;
                    if (error == null && sb.Length > 0)
                    {
                        var answer = sb.ToString();
                        _history.Add(new NspireChatMessage(NspireChatRole.Assistant, answer));
                        onAssistantMessage.Invoke(answer);
                        FinishReply(null);
                    }
                    else
                    {
                        // 失敗した発言は、次に送る会話から外す (ユーザー → ユーザー と続かないように)
                        if (_history.Count > 0 && _history[_history.Count - 1].role == NspireChatRole.User) _history.RemoveAt(_history.Count - 1);
                        FinishReply(error != null && error.StartsWith("ごめん") ? error : "ごめんね、うまくつながらなかったみたい。もう一度話しかけてね。");
                    }
                });
        }

        /// <summary>会話を最初からにする。</summary>
        public void ResetConversation()
        {
            CancelReply();
            _history.Clear();
            if (window) window.ClearMessages();
        }

        void FinishReply(string failMessage)
        {
            _smilePending = true;
            if (_reply != null)
            {
                if (failMessage != null) _reply.Fail(failMessage);
                else _reply.Complete();
            }
            _reply = null;
            _active = null;
            if (window) window.SubmitLocked = false;
        }

        void CancelReply()
        {
            if (_active) _active.Cancel();
            if (backend) backend.materialsFound = null;
            if (fallbackBackend) fallbackBackend.materialsFound = null;
            if (_reply != null) _reply.Complete();
            _reply = null;
            _active = null;
            StopPresenting();
            _smilePending = false;
            if (_thinking && character) character.SetThinking(false);
            _thinking = false;
            if (window) window.SubmitLocked = false;
        }

        bool CharacterIsOut()
        {
            if (!character || !character.isActiveAndEnabled) return false;
            if (hatch) return hatch.IsFullyOut;
            return true;
        }

        NspireBagPresenter Bag => character ? character.GetComponent<NspireBagPresenter>() : null;

        // ───────────── 考えるしぐさ ─────────────

        void Update()
        {
            if (!character) return;
            var isOut = CharacterIsOut();
            var bag = Bag;
            var bagActive = _presenting != null || _searching || (bag && (bag.IsSearching || bag.IsBusy));

            // 返事を待っている間は考えるしぐさ (のぞいていたときは出きってから、カバンを使っているときは終わってから)
            var think = isOut && !bagActive && _reply != null && _reply.IsThinking;
            if (think != _thinking)
            {
                _thinking = think;
                character.SetThinking(think);
                if (think) character.SetExpression(expressionWhileThinking);
            }
            if (_smilePending && isOut && !bagActive && !think)
            {
                _smilePending = false;
                character.SetExpression(expressionWhileAnswering);
            }
        }

        void ComeOut()
        {
            // のぞいている (顔だけ出している) ときは、全部出てきてもらう
            if (hatch && hatch.IsPeeking) hatch.Open();
        }

        // ───────────── 資料を見せる (カバンをゴソゴソ → 取り出す) ─────────────

        /// <summary>資料を探しはじめる (Web 検索の間など)。カバンをゴソゴソし続ける。終わりは ShowMaterials か CancelMaterialSearch。</summary>
        public void BeginMaterialSearch()
        {
            var bag = Bag;
            if (_searching || _presenting != null || !bag || !CharacterIsOut()) return;
            _searching = true;
            _searchStart = Time.time;
            bag.StartSearch();
        }

        /// <summary>資料が見つからなかったとき: 探すのをやめる。</summary>
        public void CancelMaterialSearch()
        {
            if (!_searching) return;
            _searching = false;
            var bag = Bag;
            if (bag) bag.EndSearch();
            _smilePending = true;
        }

        /// <summary>参考になる資料やページを見せる。カバンをゴソゴソ探してから、まとめて取り出す。</summary>
        public void ShowMaterials(params Texture[] textures)
        {
            if (textures == null || textures.Length == 0 || !Bag || !isActiveAndEnabled) return;
            _materials.Enqueue(textures);
            if (_presenting == null) _presenting = StartCoroutine(Present());
        }

        /// <summary>見せた資料をカバンにしまう。</summary>
        public void HideMaterials()
        {
            var bag = Bag;
            if (bag) bag.HideAll();
        }

        IEnumerator Present()
        {
            var bag = Bag;
            yield return null;
            while (_materials.Count > 0)
            {
                while (!CharacterIsOut())
                {
                    // キャラが帰ってしまったら、次に出てきたときに古い資料を出さないように捨てる
                    if (!character || (hatch && !hatch.IsOpen)) { DropMaterials(); yield break; }
                    yield return null;
                }
                if (materialSlots != null && materialSlots.Length > 0) bag.slots = materialSlots;
                if (!_searching)
                {
                    _searching = true;
                    _searchStart = Time.time;
                    bag.StartSearch();
                }
                while (Time.time - _searchStart < materialSearchSeconds) yield return null;
                if (!CharacterIsOut()) { DropMaterials(); yield break; }   // 探している間に帰り始めた
                bag.ShowWindows(_materials.Dequeue());
                bag.EndSearch();
                _searching = false;
                yield return null;
                while (bag.IsBusy) yield return null;
            }
            _presenting = null;
        }

        void DropMaterials()
        {
            _materials.Clear();
            _searching = false;
            _presenting = null;
        }

        void StopPresenting()
        {
            if (_presenting != null) StopCoroutine(_presenting);
            _presenting = null;
            _materials.Clear();
            CancelMaterialSearch();
        }
    }
}
