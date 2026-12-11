using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace Nspire.Chat
{
    /// <summary>
    /// AI につながずに動く、デモ用の例文の返事。
    /// 言葉の中にキーワードがあれば対応する返事、なければ順番に返す。少し考えてから、少しずつ届くようにする。
    /// </summary>
    public class NspireOfflineChatBackend : NspireChatBackend
    {
        [Serializable]
        public struct Rule
        {
            [Tooltip("どれか 1 つでも含めばこの返事 (、 区切り)")] public string keywords;
            [TextArea] public string reply;
            [Tooltip("この返事のあとに見せる資料の絵 (なくてもよい)")] public Texture[] materials;
        }

        [Tooltip("考えている秒数")] public Vector2 thinkSeconds = new Vector2(3.0f, 3.8f);
        public List<Rule> rules = new List<Rule>
        {
            new Rule { keywords = "見出し、タイトル", reply = "こんな感じのレイアウトがいいよ！見出しは「何が変わるのか」を一言で書いて、下に小さく理由を添えると伝わりやすいよ。" },
            new Rule { keywords = "スライド、発表、プレゼン", reply = "1枚に言いたいことは 1 つにしぼろう。最初に結論、そのあとに理由を 3つまで並べると、聞いている人が迷わないよ。" },
            new Rule { keywords = "色、デザイン、配色", reply = "色はベースの1色と、強調したいところの1色だけにすると、すっきり見えるよ。" },
            new Rule { keywords = "こんにちは、はじめまして、やあ", reply = "こんにちは！なにか作っているところ？困っていることがあったら、なんでも聞いてね。" },
            new Rule { keywords = "ありがとう", reply = "どういたしまして！また迷ったら呼んでね。" },
        };
        [TextArea] public List<string> fallbackReplies = new List<string>
        {
            "うんうん、なるほど。もう少しくわしく教えてくれる？いっしょに考えるよ。",
            "いいね！まずは小さく試してみて、うまくいったところを広げていこう。",
        };

        int _next;
        Coroutine _job;

        public override void Send(IReadOnlyList<NspireChatMessage> history, Action<string> onDelta, Action<string> onDone)
        {
            Cancel();
            var last = history.Count > 0 ? history[history.Count - 1].text : string.Empty;
            _job = StartCoroutine(Run(Pick(last, out var materials), materials, onDelta, onDone));
        }

        public override void Cancel()
        {
            if (_job != null) StopCoroutine(_job);
            _job = null;
        }

        string Pick(string text, out Texture[] materials)
        {
            materials = null;
            foreach (var r in rules)
            foreach (var k in r.keywords.Split('、', ','))
                if (k.Trim().Length > 0 && text.Contains(k.Trim()))
                {
                    materials = r.materials;
                    return r.reply;
                }
            if (fallbackReplies.Count == 0) return "うん！";
            return fallbackReplies[_next++ % fallbackReplies.Count];
        }

        IEnumerator Run(string reply, Texture[] materials, Action<string> onDelta, Action<string> onDone)
        {
            yield return new WaitForSecondsRealtime(UnityEngine.Random.Range(thinkSeconds.x, thinkSeconds.y));
            // 本物の AI のように、何文字かずつまとめて届く
            var i = 0;
            while (i < reply.Length)
            {
                var n = Mathf.Min(reply.Length - i, UnityEngine.Random.Range(3, 9));
                onDelta?.Invoke(reply.Substring(i, n));
                i += n;
                yield return new WaitForSecondsRealtime(UnityEngine.Random.Range(0.06f, 0.16f));
            }
            _job = null;
            if (materials != null && materials.Length > 0) SendMaterials(materials);
            onDone?.Invoke(null);
        }
    }
}
