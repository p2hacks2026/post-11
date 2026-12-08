using System;
using Inspire.Consult.Core;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Inspire.Consult.UI
{
    public sealed class ConsultPanelView : MonoBehaviour
    {
        [SerializeField] private Canvas _canvas;
        [SerializeField] private GameObject _panelRoot;
        [SerializeField] private TMP_Text _mainText;
        [SerializeField] private TMP_Text _statusText;
        [SerializeField] private Button _closeButton;
        [SerializeField] private TMP_Text _closeButtonLabel;
        [SerializeField] private Button _consentButton;
        [SerializeField] private TMP_Text _consentButtonLabel;

        public event Action OnCloseClicked;
        public event Action OnConsentClicked;

        public Canvas Canvas => _canvas;
        public string CurrentMainText => _mainText != null ? _mainText.text : string.Empty;
        public string CurrentStatusText => _statusText != null ? _statusText.text : string.Empty;
        public bool IsVisible => ResolveVisibilityTarget().activeSelf;

        private void Awake()
        {
            if (_canvas == null)
            {
                _canvas = GetComponent<Canvas>();
            }

            if (_closeButton != null)
            {
                _closeButton.onClick.AddListener(HandleCloseClicked);
            }

            if (_consentButton != null)
            {
                _consentButton.onClick.AddListener(HandleConsentClicked);
            }
        }

        private void OnDestroy()
        {
            if (_closeButton != null)
            {
                _closeButton.onClick.RemoveListener(HandleCloseClicked);
            }

            if (_consentButton != null)
            {
                _consentButton.onClick.RemoveListener(HandleConsentClicked);
            }
        }

        public void ApplyViewModel(ConsultViewModel viewModel)
        {
            ResolveVisibilityTarget().SetActive(viewModel.IsPanelVisible);

            if (_mainText != null)
            {
                _mainText.text = viewModel.MainText;
            }

            if (_statusText != null)
            {
                _statusText.text = viewModel.StatusText;
                _statusText.gameObject.SetActive(!string.IsNullOrEmpty(viewModel.StatusText));
            }

            if (_consentButton != null)
            {
                _consentButton.gameObject.SetActive(viewModel.IsConsentPromptVisible);
            }
        }

        public void SetFontAsset(TMP_FontAsset font)
        {
            if (font == null)
            {
                return;
            }

            ApplyFont(_mainText, font);
            ApplyFont(_statusText, font);
            ApplyFont(_closeButtonLabel, font);
            ApplyFont(_consentButtonLabel, font);
        }

        public void SetWorldCamera(Camera worldCamera)
        {
            if (_canvas != null && _canvas.renderMode == RenderMode.WorldSpace)
            {
                _canvas.worldCamera = worldCamera;
            }
        }

        public void BindReferences(
            Canvas canvas,
            GameObject panelRoot,
            TMP_Text mainText,
            TMP_Text statusText,
            Button closeButton,
            TMP_Text closeButtonLabel,
            Button consentButton,
            TMP_Text consentButtonLabel)
        {
            _canvas = canvas;
            _panelRoot = panelRoot;
            _mainText = mainText;
            _statusText = statusText;
            _closeButton = closeButton;
            _closeButtonLabel = closeButtonLabel;
            _consentButton = consentButton;
            _consentButtonLabel = consentButtonLabel;
        }

        private GameObject ResolveVisibilityTarget()
        {
            return _panelRoot != null ? _panelRoot : gameObject;
        }

        private static void ApplyFont(TMP_Text target, TMP_FontAsset font)
        {
            if (target != null)
            {
                target.font = font;
            }
        }

        private void HandleCloseClicked()
        {
            OnCloseClicked?.Invoke();
        }

        private void HandleConsentClicked()
        {
            OnConsentClicked?.Invoke();
        }
    }
}
