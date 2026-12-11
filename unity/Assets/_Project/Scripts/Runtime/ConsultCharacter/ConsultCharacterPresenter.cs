using Inspire.Consult;
using Inspire.Consult.Core;
using KomariAR.FistGrab;
using Nspire.Character;
using Nspire.Chat;
using UnityEngine;

namespace KomariAR.ConsultCharacter
{
    /// <summary>
    /// 相談の見た目を、穴から出てくるキャラクターとキャラのチャット窓に替える。
    /// 相談の中身（PC との通信・同意・マイクの取り合い）は ConsultWindowBridge と ConsultController のまま使い、
    /// 相談している間だけ元の相談窓を隠す。同意がまだのときは、元の窓で同意を取る。
    /// </summary>
    public sealed class ConsultCharacterPresenter : MonoBehaviour
    {
        const string k_ConnectionFailedReply = "ごめん、PC につながらないみたい。";
        const string k_MicrophoneUnavailableReply = "ごめん、マイクが使えないみたい。";
        const string k_InterruptedReply = "ごめん、続きを聞くね。";

        [Header("相談の中身")]
        [SerializeField] ConsultWindowBridge m_Bridge = null;

        [Header("見た目")]
        [SerializeField] NspireHatch m_Hatch = null;
        [SerializeField] NspireChatWindow m_Window = null;
        [Tooltip("チャット窓の根（つかんで動かす所）。空なら窓そのものを置く")]
        [SerializeField] Transform m_WindowRoot = null;
        [SerializeField] NspireChatSession m_Session = null;
        [SerializeField] ConsultChatBackend m_Backend = null;

        [Header("置く位置")]
        [Tooltip("配置の基準になる頭（カメラ）。空なら Camera.main を使う")]
        [SerializeField] Transform m_Head = null;
        [Tooltip("頭から穴までの水平距離 [m]")]
        [SerializeField, Min(0.2f)] float m_HatchDistance = 0.6f;
        [Tooltip("目線から穴の面までの高さ [m]（座ったときの机くらい）")]
        [SerializeField, Min(0f)] float m_HatchDrop = 0.55f;
        [Tooltip("穴から見たチャット窓の位置 [m]（x: ユーザーから見て右、y: 上）")]
        [SerializeField] Vector2 m_WindowOffset = new Vector2(0.36f, 0.36f);

        ConsultController m_Controller;
        RecallableWindow m_OldWindow;
        bool m_Presenting;
        bool m_RestoreOldWindow;
        ConsultState m_LastState = ConsultState.Idle;

        void Start()
        {
            m_Controller = m_Bridge != null ? m_Bridge.controller : null;
            if (m_Controller == null || m_Hatch == null || m_Window == null || m_Session == null || m_Backend == null)
            {
                Debug.LogWarning("[KomariAR] ConsultCharacter 参照が足りないため、相談は元の窓のまま出します。", this);
                enabled = false;
                return;
            }

            m_OldWindow = m_Bridge.GetComponentInParent<RecallableWindow>();
            m_Controller.OnViewModelChanged += HandleViewModelChanged;
            m_Controller.OnUtteranceAccepted += HandleUtteranceAccepted;
            m_Controller.OnReplyReceived += HandleReplyReceived;
            m_Controller.OnGenerateInterrupted += HandleGenerateInterrupted;
            m_Window.closePressed += HandleClosePressed;
            m_Hatch.onClosed.AddListener(HandleHatchClosed);
            // 閉じていてもフタは見えるので、相談していない間は穴ごと隠す。
            m_Hatch.gameObject.SetActive(false);
        }

        void OnDestroy()
        {
            if (m_Controller != null)
            {
                m_Controller.OnViewModelChanged -= HandleViewModelChanged;
                m_Controller.OnUtteranceAccepted -= HandleUtteranceAccepted;
                m_Controller.OnReplyReceived -= HandleReplyReceived;
                m_Controller.OnGenerateInterrupted -= HandleGenerateInterrupted;
            }
            if (m_Window != null)
                m_Window.closePressed -= HandleClosePressed;
            if (m_Hatch != null)
                m_Hatch.onClosed.RemoveListener(HandleHatchClosed);
        }

        void Update()
        {
            // 相談の作り直し（推論の切り替えなど）では Idle の通知が来ない。キャラを出したまま残さない。
            if (m_Presenting && m_Controller.CurrentState == ConsultState.Idle)
            {
                m_LastState = ConsultState.Idle;
                EndPresenting();
            }
        }

        /// <summary>ラジアルメニューの「キャラクター」: 「！」を出してキャラを呼び、相談を始める。</summary>
        public void CallCharacter()
        {
            if (!enabled || m_Controller == null || m_Controller.CurrentState != ConsultState.Idle)
                return;

            // 同意がまだなら元の窓で同意を取る。同意したあとはキャラで続く。
            if (!m_Controller.HasFullConsent)
            {
                m_Bridge.ShowAndOpenConsult();
                return;
            }

            ShowHatch();
            m_Hatch.Call();
            m_Controller.OpenConsult();
        }

        void HandleViewModelChanged(ConsultViewModel viewModel)
        {
            var state = viewModel.State;
            var previous = m_LastState;
            m_LastState = state;

            if (state == ConsultState.Idle)
            {
                EndPresenting();
                return;
            }
            if (state == ConsultState.WaitingConsent)
                return;

            if (!m_Presenting)
                BeginPresenting();

            m_Window.SetMicState(ToMicState(state));
            if (state == previous)
                return;

            switch (state)
            {
                case ConsultState.Listening:
                    // 返事が届く前に「聞いています」へ戻った = 時間切れ・エラーでやり直し（本文はやり直しの文）。
                    // 返事が届いたあとや、話し始めて取りやめたあとは待っていないので何もしない。
                    m_Backend.Fail(viewModel.MainText);
                    break;
                case ConsultState.ConnectionFailed:
                    ShowProblem(k_ConnectionFailedReply);
                    break;
                case ConsultState.MicrophoneUnavailable:
                    ShowProblem(k_MicrophoneUnavailableReply);
                    break;
            }
        }

        void HandleUtteranceAccepted(int turnId, string utterance)
        {
            if (m_Presenting)
                m_Backend.SendUtterance(m_Session, utterance);
        }

        void HandleReplyReceived(int turnId, string reply)
        {
            if (!m_Presenting)
                return;

            if (m_Backend.IsWaiting)
                m_Backend.Deliver(reply);
            else if (!string.IsNullOrWhiteSpace(reply))
                m_Window.AddAssistantMessage(reply);   // 発話が空で吹き出しを作れなかったターンの返事
        }

        void HandleGenerateInterrupted(int turnId) => m_Backend.Fail(k_InterruptedReply);

        void HandleClosePressed()
        {
            if (m_Controller.CurrentState != ConsultState.Idle)
                m_Controller.CloseConsult();
        }

        void HandleHatchClosed()
        {
            if (!m_Presenting)
                m_Hatch.gameObject.SetActive(false);
        }

        void BeginPresenting()
        {
            m_Presenting = true;
            m_RestoreOldWindow = m_OldWindow != null && m_OldWindow.IsVisible;
            if (m_RestoreOldWindow)
                m_OldWindow.SetVisibleKeepingConsult(false);

            if (!m_Hatch.IsOpen)
            {
                if (m_Hatch.gameObject.activeSelf && m_Hatch.IsBusy)
                {
                    m_Hatch.Open();   // 帰る途中なら、その場から呼び戻す
                }
                else
                {
                    ShowHatch();
                    m_Hatch.Peek();
                }
            }

            m_Session.ResetConversation();
            PlaceWindow();
            m_Window.Open();
        }

        void EndPresenting()
        {
            if (!m_Presenting)
                return;

            m_Presenting = false;
            if (m_Session.IsBusy)
                m_Session.ResetConversation();   // 「考え中」のまま残さない
            m_Window.Close();
            if (m_Hatch.IsOpen)
                m_Hatch.Close();   // 沈みきったら HandleHatchClosed で隠す
            else if (!m_Hatch.IsBusy)
                m_Hatch.gameObject.SetActive(false);   // もう閉じている（Close では onClosed が来ない）
            if (m_RestoreOldWindow && m_OldWindow != null)
                m_OldWindow.SetVisibleKeepingConsult(true);
            m_RestoreOldWindow = false;
        }

        void ShowProblem(string message)
        {
            if (m_Backend.IsWaiting)
                m_Backend.Fail(message);
            else
                m_Window.AddAssistantMessage(message);
        }

        void ShowHatch()
        {
            m_Hatch.gameObject.SetActive(true);
            var head = ResolveHead();
            if (head == null)
                return;

            var forward = Vector3.ProjectOnPlane(head.forward, Vector3.up);
            if (forward.sqrMagnitude < 1e-4f)
                forward = Vector3.ProjectOnPlane(head.up, Vector3.up);   // 真下を見ているとき
            var point = head.position + forward.normalized * m_HatchDistance + Vector3.down * m_HatchDrop;
            m_Hatch.PlaceOnPlane(point, Vector3.up, head);
        }

        void PlaceWindow()
        {
            var head = ResolveHead();
            if (head == null)
                return;

            var hatchPosition = m_Hatch.transform.position;
            var toHatch = Vector3.ProjectOnPlane(hatchPosition - head.position, Vector3.up);
            if (toHatch.sqrMagnitude < 1e-4f)
                toHatch = Vector3.ProjectOnPlane(head.forward, Vector3.up);
            toHatch.Normalize();

            var right = Vector3.Cross(Vector3.up, toHatch);
            var position = hatchPosition + right * m_WindowOffset.x + Vector3.up * m_WindowOffset.y;
            // 表は -Z 側なので、+Z を頭と反対へ向ける。
            var away = Vector3.ProjectOnPlane(position - head.position, Vector3.up);
            var rotation = Quaternion.LookRotation(away.sqrMagnitude > 1e-4f ? away.normalized : toHatch, Vector3.up);
            var windowRoot = m_WindowRoot != null ? m_WindowRoot : m_Window.transform;
            windowRoot.SetPositionAndRotation(position, rotation);
        }

        Transform ResolveHead()
        {
            if (m_Head != null)
                return m_Head;
            var cam = Camera.main;
            return cam != null ? cam.transform : null;
        }

        static NspireMicState ToMicState(ConsultState state)
        {
            switch (state)
            {
                case ConsultState.Listening:
                    return NspireMicState.Listening;
                case ConsultState.Transcribing:
                    return NspireMicState.Recognizing;
                default:
                    return NspireMicState.Idle;
            }
        }
    }
}
