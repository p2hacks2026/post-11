using System;
using Inspire.Consult.Core;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Inspire.Consult.UI
{
    public sealed class ConsultPanelView : MonoBehaviour
    {
        private static readonly Color DebugToggleOnNormal = new Color(0.18f, 0.48f, 0.72f, 1f);
        private static readonly Color DebugToggleOnHighlighted = new Color(0.28f, 0.58f, 0.84f, 1f);
        private static readonly Color DebugToggleOnPressed = new Color(0.12f, 0.36f, 0.56f, 1f);
        private static readonly Color DebugToggleOffNormal = new Color(0.28f, 0.32f, 0.40f, 1f);
        private static readonly Color DebugToggleOffHighlighted = new Color(0.40f, 0.48f, 0.60f, 1f);
        private static readonly Color DebugToggleOffPressed = new Color(0.18f, 0.22f, 0.28f, 1f);

        private const float MainTextAnchorMinYWithDebug = 0.68f;
        private const float MainTextAnchorMaxYWithDebug = 0.99f;

        [SerializeField] private Canvas _canvas;
        [SerializeField] private GameObject _panelRoot;
        [SerializeField] private TMP_Text _mainText;
        [SerializeField] private TMP_Text _statusText;
        [SerializeField] private Button _closeButton;
        [SerializeField] private TMP_Text _closeButtonLabel;
        [SerializeField] private Button _consentButton;
        [SerializeField] private TMP_Text _consentButtonLabel;
        [SerializeField] private GameObject _debugArea;
        [SerializeField] private TMP_Text _debugText;
        [SerializeField] private Button _debugToggleButton;
        [SerializeField] private TMP_Text _debugToggleButtonLabel;

        private bool _isPanelVisible;
        private bool _isConsentPromptVisible;
        private bool _isDebugFeatureEnabled;
        private bool _isDebugUserVisible = true;
        private ConsultDebugSnapshot _latestDebugSnapshot = ConsultDebugSnapshot.Empty;
        private TMP_FontAsset _appliedFont;
        private bool _hasSavedMainAnchors;
        private Vector2 _defaultMainAnchorMin;
        private Vector2 _defaultMainAnchorMax;
        private Button _subscribedDebugToggleButton;

        public event Action OnCloseClicked;
        public event Action OnConsentClicked;

        public Canvas Canvas => _canvas;
        public TMP_Text MainTextComponent => _mainText;
        public GameObject PanelRootObject => ResolveVisibilityTarget();
        public string CurrentMainText => _mainText != null ? _mainText.text : string.Empty;
        public string CurrentStatusText => _statusText != null ? _statusText.text : string.Empty;
        public string CurrentDebugText => _debugText != null ? _debugText.text : string.Empty;
        public bool IsVisible => ResolveVisibilityTarget().activeSelf;
        public bool IsDebugFeatureEnabled => _isDebugFeatureEnabled;
        public bool IsDebugUserVisible => _isDebugUserVisible;
        public bool IsDebugAreaVisible => _debugArea != null && _debugArea.activeSelf;
        public bool IsDebugToggleButtonVisible => _debugToggleButton != null && _debugToggleButton.gameObject.activeSelf;

        private void Awake()
        {
            if (_canvas == null)
            {
                _canvas = GetComponent<Canvas>();
            }

            CaptureDefaultMainTextAnchors();

            if (_closeButton != null)
            {
                _closeButton.onClick.AddListener(HandleCloseClicked);
            }

            if (_consentButton != null)
            {
                _consentButton.onClick.AddListener(HandleConsentClicked);
            }

            SubscribeDebugToggleButton();
            ConfigureDebugTextComponent();
            RefreshDebugPresentation();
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

            UnsubscribeDebugToggleButton();
        }

        public void ApplyViewModel(ConsultViewModel viewModel)
        {
            _isPanelVisible = viewModel.IsPanelVisible;
            _isConsentPromptVisible = viewModel.IsConsentPromptVisible;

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

            if (!viewModel.IsPanelVisible)
            {
                _latestDebugSnapshot = ConsultDebugSnapshot.Empty;
            }

            RefreshDebugPresentation();
        }

        public void SetDebugFeatureEnabled(bool enabled)
        {
            _isDebugFeatureEnabled = enabled;
            RefreshDebugPresentation();
        }

        public void SetDebugVisible(bool visible)
        {
            _isDebugUserVisible = visible;
            RefreshDebugPresentation();
        }

        public void ToggleDebugVisible()
        {
            _isDebugUserVisible = !_isDebugUserVisible;
            RefreshDebugPresentation();
        }

        public void ApplyDebugSnapshot(ConsultDebugSnapshot snapshot)
        {
            _latestDebugSnapshot = snapshot ?? ConsultDebugSnapshot.Empty;
            RefreshDebugText(ShouldShowDebugArea());
        }

        public void SetFontAsset(TMP_FontAsset font)
        {
            if (font == null)
            {
                return;
            }

            _appliedFont = font;
            ApplyFont(_mainText, font);
            ApplyFont(_statusText, font);
            ApplyFont(_closeButtonLabel, font);
            ApplyFont(_consentButtonLabel, font);
            ApplyFont(_debugText, font);
            ApplyFont(_debugToggleButtonLabel, font);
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
            _hasSavedMainAnchors = false;
            CaptureDefaultMainTextAnchors();
        }

        public void BindDebugReferences(
            GameObject debugArea,
            TMP_Text debugText,
            Button debugToggleButton,
            TMP_Text debugToggleButtonLabel)
        {
            UnsubscribeDebugToggleButton();
            _debugArea = debugArea;
            _debugText = debugText;
            _debugToggleButton = debugToggleButton;
            _debugToggleButtonLabel = debugToggleButtonLabel;

            ConfigureDebugTextComponent();
            if (_appliedFont != null)
            {
                ApplyFont(_debugText, _appliedFont);
                ApplyFont(_debugToggleButtonLabel, _appliedFont);
            }

            SubscribeDebugToggleButton();
            ApplyDebugSnapshot(_latestDebugSnapshot);
            RefreshDebugPresentation();
        }

        private void CaptureDefaultMainTextAnchors()
        {
            if (_hasSavedMainAnchors || _mainText == null)
            {
                return;
            }

            var mainRect = _mainText.rectTransform;
            if (mainRect != null)
            {
                _defaultMainAnchorMin = mainRect.anchorMin;
                _defaultMainAnchorMax = mainRect.anchorMax;
                _hasSavedMainAnchors = true;
            }
        }

        private void ConfigureDebugTextComponent()
        {
            if (_debugText != null)
            {
                _debugText.richText = false;
            }
        }

        private void SubscribeDebugToggleButton()
        {
            if (_debugToggleButton == null || ReferenceEquals(_subscribedDebugToggleButton, _debugToggleButton))
            {
                return;
            }

            UnsubscribeDebugToggleButton();
            _debugToggleButton.onClick.AddListener(HandleDebugToggleClicked);
            _subscribedDebugToggleButton = _debugToggleButton;
        }

        private void UnsubscribeDebugToggleButton()
        {
            if (_subscribedDebugToggleButton != null)
            {
                _subscribedDebugToggleButton.onClick.RemoveListener(HandleDebugToggleClicked);
                _subscribedDebugToggleButton = null;
            }
        }

        private void RefreshDebugPresentation()
        {
            var canShowDebugControls = CanShowDebugControls();
            var showDebugArea = canShowDebugControls && _isDebugUserVisible;

            if (_debugToggleButton != null)
            {
                _debugToggleButton.gameObject.SetActive(canShowDebugControls);
                UpdateDebugToggleColors(_isDebugUserVisible);
            }

            if (_debugArea != null)
            {
                _debugArea.SetActive(showDebugArea);
            }

            RefreshDebugText(showDebugArea);
            UpdateMainTextLayout(showDebugArea);
        }

        private bool CanShowDebugControls()
        {
            return _debugArea != null &&
                   _isDebugFeatureEnabled &&
                   _isPanelVisible &&
                   !_isConsentPromptVisible;
        }

        private bool ShouldShowDebugArea()
        {
            return CanShowDebugControls() && _isDebugUserVisible;
        }

        private void RefreshDebugText(bool showDebugArea)
        {
            if (_debugText == null)
            {
                return;
            }

            _debugText.text = showDebugArea
                ? _latestDebugSnapshot.FormatDisplayText()
                : string.Empty;
        }

        private void UpdateMainTextLayout(bool compactForDebug)
        {
            CaptureDefaultMainTextAnchors();
            if (!_hasSavedMainAnchors || _mainText == null)
            {
                return;
            }

            var mainRect = _mainText.rectTransform;
            if (mainRect == null)
            {
                return;
            }

            if (compactForDebug)
            {
                mainRect.anchorMin = new Vector2(_defaultMainAnchorMin.x, MainTextAnchorMinYWithDebug);
                mainRect.anchorMax = new Vector2(_defaultMainAnchorMax.x, MainTextAnchorMaxYWithDebug);
            }
            else
            {
                mainRect.anchorMin = _defaultMainAnchorMin;
                mainRect.anchorMax = _defaultMainAnchorMax;
            }
        }

        private void UpdateDebugToggleColors(bool isOn)
        {
            if (_debugToggleButton == null)
            {
                return;
            }

            var colors = _debugToggleButton.colors;
            colors.normalColor = isOn ? DebugToggleOnNormal : DebugToggleOffNormal;
            colors.highlightedColor = isOn ? DebugToggleOnHighlighted : DebugToggleOffHighlighted;
            colors.pressedColor = isOn ? DebugToggleOnPressed : DebugToggleOffPressed;
            colors.selectedColor = colors.normalColor;
            _debugToggleButton.colors = colors;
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

        private void HandleDebugToggleClicked()
        {
            ToggleDebugVisible();
        }
    }
}
