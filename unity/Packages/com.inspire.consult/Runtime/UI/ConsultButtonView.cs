using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Inspire.Consult.UI
{
    public sealed class ConsultButtonView : MonoBehaviour
    {
        [SerializeField] private Canvas _canvas;
        [SerializeField] private GameObject _buttonRoot;
        [SerializeField] private Button _consultButton;
        [SerializeField] private TMP_Text _labelText;

        public event Action OnClicked;

        public Canvas Canvas => _canvas;
        public bool IsVisible => ResolveVisibilityTarget().activeSelf;

        private void Awake()
        {
            if (_canvas == null)
            {
                _canvas = GetComponent<Canvas>();
            }

            if (_consultButton != null)
            {
                _consultButton.onClick.AddListener(HandleClicked);
            }
        }

        private void OnDestroy()
        {
            if (_consultButton != null)
            {
                _consultButton.onClick.RemoveListener(HandleClicked);
            }
        }

        public void SetVisible(bool visible)
        {
            ResolveVisibilityTarget().SetActive(visible);
        }

        public void SetFontAsset(TMP_FontAsset font)
        {
            if (font != null && _labelText != null)
            {
                _labelText.font = font;
            }
        }

        public void SetWorldCamera(Camera worldCamera)
        {
            if (_canvas != null && _canvas.renderMode == RenderMode.WorldSpace)
            {
                _canvas.worldCamera = worldCamera;
            }
        }

        public void BindReferences(Canvas canvas, GameObject buttonRoot, Button consultButton, TMP_Text labelText)
        {
            _canvas = canvas;
            _buttonRoot = buttonRoot;
            _consultButton = consultButton;
            _labelText = labelText;
        }

        private GameObject ResolveVisibilityTarget()
        {
            return _buttonRoot != null ? _buttonRoot : gameObject;
        }

        private void HandleClicked()
        {
            OnClicked?.Invoke();
        }
    }
}
