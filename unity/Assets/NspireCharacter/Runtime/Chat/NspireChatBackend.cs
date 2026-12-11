using System;
using System.Collections.Generic;
using UnityEngine;

namespace Nspire.Chat
{
    public enum NspireChatRole { User, Assistant }

    [Serializable]
    public struct NspireChatMessage
    {
        public NspireChatRole role;
        public string text;
        public NspireChatMessage(NspireChatRole role, string text) { this.role = role; this.text = text; }
    }

    /// <summary>
    /// AI の返事を作るところ (差し替えられるように、ここだけ分けている)。
    /// 本番で別の AI / 自前のサーバーを使うときは、これを継承したクラスを作って NspireChatSession.backend に入れる。
    /// </summary>
    public abstract class NspireChatBackend : MonoBehaviour
    {
        /// <summary>今使えるか。</summary>
        public virtual bool IsAvailable => true;

        /// <summary>
        /// 会話 (history の最後がユーザーの発言) への返事を作る。
        /// 文字が届くたびに onDelta、終わったら onDone(null)、失敗したら onDone(エラーの説明) を呼ぶ。
        /// </summary>
        public abstract void Send(IReadOnlyList<NspireChatMessage> history, Action<string> onDelta, Action<string> onDone);

        /// <summary>参考になる資料 (Web ページ・画像・図表) が見つかったときに呼ぶ。キャラがカバンから出して見せる。</summary>
        protected void SendMaterials(params Texture[] textures) => materialsFound?.Invoke(textures);

        /// <summary>NspireChatSession がつなぐ。</summary>
        public Action<Texture[]> materialsFound;

        /// <summary>途中でやめる。</summary>
        public virtual void Cancel() { }
    }
}
