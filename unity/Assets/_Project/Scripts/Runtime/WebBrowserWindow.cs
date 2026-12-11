using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace KomariAR
{
    /// <summary>
    /// ブラウザウィンドウのツールバー(戻る・進む・再読み込み・ホーム・音声入力・Enter)と表示の更新を担当する。
    /// ページそのものは WebViewSurface、掴む・閉じるは FloatingWindow、音声の聞き取りは VoiceInput が受け持つ。
    /// </summary>
    [DisallowMultipleComponent]
    public class WebBrowserWindow : MonoBehaviour
    {
        [Header("参照(プレハブ内で設定済み)")]
        [SerializeField] FloatingWindow m_Window;
        [SerializeField] WebViewSurface m_Web;
        [SerializeField] TMP_Text m_UrlLabel;
        [SerializeField] Button m_BackButton;
        [SerializeField] Button m_ForwardButton;
        [SerializeField] Button m_ReloadButton;
        [SerializeField] Button m_HomeButton;
        [SerializeField] Button m_MicButton;
        [SerializeField] TMP_Text m_MicLabel;
        [SerializeField] Graphic m_MicBackground;
        [SerializeField] Button m_EnterButton;

        [Header("音声入力")]
        [Tooltip("空ならシーンから探す")]
        [SerializeField] VoiceInput m_Voice;
        [SerializeField] Color m_ListeningColor = new Color(1f, 0.35f, 0.35f, 1f);
        [SerializeField] Color m_RecognizingColor = new Color(1f, 0.8f, 0.3f, 1f);

        // このウィンドウのマイクボタンで聞き取りを始めたか(他のウィンドウの聞き取り中は表示を変えない)。
        bool m_Requested;

        public WebViewSurface web => m_Web;

        void Awake()
        {
            if (m_Voice == null)
                m_Voice = FindFirstObjectByType<VoiceInput>();
        }

        void OnEnable()
        {
            m_BackButton.onClick.AddListener(m_Web.GoBack);
            m_ForwardButton.onClick.AddListener(m_Web.GoForward);
            m_ReloadButton.onClick.AddListener(m_Web.Reload);
            m_HomeButton.onClick.AddListener(m_Web.GoHome);
            m_EnterButton.onClick.AddListener(m_Web.SendEnter);
            m_MicButton.onClick.AddListener(OnMicClicked);
            m_Web.stateChanged += Refresh;
            if (m_Voice != null)
                m_Voice.stateChanged += RefreshMic;
        }

        void OnDisable()
        {
            m_BackButton.onClick.RemoveListener(m_Web.GoBack);
            m_ForwardButton.onClick.RemoveListener(m_Web.GoForward);
            m_ReloadButton.onClick.RemoveListener(m_Web.Reload);
            m_HomeButton.onClick.RemoveListener(m_Web.GoHome);
            m_EnterButton.onClick.RemoveListener(m_Web.SendEnter);
            m_MicButton.onClick.RemoveListener(OnMicClicked);
            m_Web.stateChanged -= Refresh;
            if (m_Voice != null)
                m_Voice.stateChanged -= RefreshMic;
        }

        void Start()
        {
            Refresh();
            RefreshMic();
        }

        void OnMicClicked()
        {
            if (m_Voice == null)
                return;

            if (m_Voice.state == VoiceInput.State.Idle)
                m_Requested = true;
            else if (!m_Requested)
                return; // 他のウィンドウが使用中

            m_Voice.Toggle(m_Web.InputText);
        }

        void Refresh()
        {
            if (m_UrlLabel != null)
                m_UrlLabel.text = m_Web.url;

            m_BackButton.interactable = m_Web.canGoBack;
            m_ForwardButton.interactable = m_Web.canGoForward;

            // 既定のフォントには日本語が入っていないので、タイトルバーにはページ名ではなくサイト名を出す。
            if (m_Window != null)
            {
                var host = Uri.TryCreate(m_Web.url, UriKind.Absolute, out var uri) ? uri.Host : null;
                m_Window.title = host == WebSearch.WebSearchPresenter.ResultHost ? "Web Search" : host ?? "Browser";
            }
        }

        void RefreshMic()
        {
            if (m_Voice == null)
            {
                m_MicButton.interactable = false;
                return;
            }

            var state = m_Voice.state;
            if (state == VoiceInput.State.Idle)
                m_Requested = false;

            m_MicButton.interactable = m_Voice.isReady && !m_Voice.isBlocked;
            if (!m_Voice.isReady)
            {
                m_MicLabel.text = "Loading";
                m_MicBackground.color = Color.white;
            }
            else if (m_Voice.isBlocked)
            {
                // ブラウザの既定フォントは英数字のみのため ASCII で表示する。
                m_MicLabel.text = "In use";
                m_MicBackground.color = Color.white;
            }
            else if (m_Requested && state == VoiceInput.State.Listening)
            {
                m_MicLabel.text = "Listening";
                m_MicBackground.color = m_ListeningColor;
            }
            else if (m_Requested && state == VoiceInput.State.Recognizing)
            {
                m_MicLabel.text = "Wait...";
                m_MicBackground.color = m_RecognizingColor;
            }
            else
            {
                m_MicLabel.text = "Mic";
                m_MicBackground.color = Color.white;
            }
        }
    }
}
