using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Nspire.Chat
{
    /// <summary>
    /// 吹き出し 1 つ。文字の量に合わせて幅 (最大 maxWidth まで) と高さを決める。
    /// 縦に並べるレイアウト (VerticalLayoutGroup) の子として使う。
    /// </summary>
    [RequireComponent(typeof(RectTransform))]
    public class NspireChatBubble : MonoBehaviour, ILayoutElement
    {
        public TMP_Text text;
        public Image background;
        public float maxWidth = 520f;
        public Vector2 padding = new Vector2(10f, 5f);
        public float minBubbleHeight = 26f;
        [Tooltip("文字が短くても幅を maxWidth まで広げる (AI の返事を左に寄せて見せるため)")]
        public bool fillWidth;

        float _w, _h;

        public void MarkDirty()
        {
            if (isActiveAndEnabled) LayoutRebuilder.MarkLayoutForRebuild((RectTransform)transform);
        }

        void Measure()
        {
            if (!text) { _w = _h = 0f; return; }
            var s = string.IsNullOrEmpty(text.text) ? " " : text.text;
            var inner = maxWidth - padding.x * 2f;
            var single = text.GetPreferredValues(s, 99999f, 99999f);
            var w = Mathf.Min(inner, single.x + 1f);
            var h = text.GetPreferredValues(s, w, 99999f).y;
            _w = (fillWidth ? inner : w) + padding.x * 2f;
            _h = Mathf.Max(minBubbleHeight, h + padding.y * 2f);
        }

        public void CalculateLayoutInputHorizontal() => Measure();
        public void CalculateLayoutInputVertical() { }
        public float minWidth => -1f;
        public float preferredWidth => _w;
        public float flexibleWidth => -1f;
        public float minHeight => -1f;
        public float preferredHeight => _h;
        public float flexibleHeight => -1f;
        public int layoutPriority => 1;
    }
}
