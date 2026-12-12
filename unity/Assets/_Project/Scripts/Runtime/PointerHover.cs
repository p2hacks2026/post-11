using UnityEngine;
using UnityEngine.EventSystems;

namespace KomariAR
{
    /// <summary>手のレイや指先がこの UI の上にあるかを覚えておくだけの部品。</summary>
    [DisallowMultipleComponent]
    public class PointerHover : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
    {
        /// <summary>いま上に乗っているか。</summary>
        public bool isOver { get; private set; }

        public void OnPointerEnter(PointerEventData eventData) => isOver = true;

        public void OnPointerExit(PointerEventData eventData) => isOver = false;

        void OnDisable() => isOver = false;
    }
}
