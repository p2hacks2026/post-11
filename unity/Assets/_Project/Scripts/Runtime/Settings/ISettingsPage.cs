using UnityEngine;

namespace KomariAR.Settings
{
    /// <summary>
    /// 設定画面のタブ 1 つ分。シーンにあるこの型の MonoBehaviour を SettingsMenu が集め、Order の順にタブとして並べる。
    /// </summary>
    public interface ISettingsPage
    {
        /// <summary>タブに出す名前。</summary>
        string Title { get; }

        /// <summary>並び順。小さいほど先に並ぶ。</summary>
        int Order { get; }

        /// <summary>中身を作る。parent はタブの中身の領域。最初に表示する前に 1 回だけ呼ばれる。</summary>
        void Build(RectTransform parent);

        /// <summary>タブが表示されたとき。</summary>
        void OnShown();

        /// <summary>タブが隠れたとき、または設定画面が閉じたとき。</summary>
        void OnHidden();
    }
}
