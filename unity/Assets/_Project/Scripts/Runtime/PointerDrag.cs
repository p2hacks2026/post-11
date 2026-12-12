using System;
using UnityEngine;
using UnityEngine.EventSystems;

namespace KomariAR
{
    /// <summary>手のレイ(つまんだまま動かす)やマウスでのドラッグを、ほかの部品へ知らせるだけの部品。</summary>
    [DisallowMultipleComponent]
    public class PointerDrag : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler
    {
        public event Action<PointerEventData> began;
        public event Action<PointerEventData> dragged;
        public event Action<PointerEventData> ended;

        public void OnBeginDrag(PointerEventData eventData) => began?.Invoke(eventData);

        public void OnDrag(PointerEventData eventData) => dragged?.Invoke(eventData);

        public void OnEndDrag(PointerEventData eventData) => ended?.Invoke(eventData);
    }
}
