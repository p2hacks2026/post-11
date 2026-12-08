using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Transformers;

namespace KomariAR
{
    /// <summary>
    /// 空中に浮かぶウィンドウ(資料カードの土台)。
    /// 掴んで動かすのは XRGrabInteractable + XRGeneralGrabTransformer に任せ、
    /// このクラスは「調整値の集約」「枠のハイライト」「ユーザーの方を向くモード」「閉じる」を担当する。
    /// 拡大縮小は TwoHandScaler が scaleRatio を通して行う(両手でどこをつまんでも効くようにするため)。
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(XRGrabInteractable))]
    [RequireComponent(typeof(XRGeneralGrabTransformer))]
    public class FloatingWindow : MonoBehaviour
    {
        [Header("参照(プレハブ内で設定済み)")]
        [SerializeField] XRGrabInteractable m_Grab;
        [SerializeField] XRGeneralGrabTransformer m_Transformer;
        [SerializeField] Canvas m_Canvas;
        [SerializeField] Graphic m_Frame;
        [SerializeField] TMP_Text m_TitleLabel;
        [SerializeField] TMP_Text m_FaceUserLabel;

        [Header("拡大縮小(生成時の大きさに対する倍率)")]
        [SerializeField, Min(0.01f)] float m_MinScale = 0.5f;
        [SerializeField, Min(0.01f)] float m_MaxScale = 3f;

        [Header("向き")]
        [Tooltip("オン: 掴んでいる間つねにユーザーの方を向く / オフ: 手の回転に追従する")]
        [SerializeField] bool m_FaceUser;
        [Tooltip("ユーザーの方を向くとき、上下の傾きを付けず水平回転だけにする")]
        [SerializeField] bool m_FaceUserYawOnly;
        [Tooltip("向きの基準になる頭(カメラ)。空なら Camera.main を使う")]
        [SerializeField] Transform m_Head;

        [Header("枠のハイライト")]
        [SerializeField] Color m_FrameNormalColor = new Color(1f, 1f, 1f, 0.25f);
        [SerializeField] Color m_FrameHoverColor = new Color(0.55f, 0.8f, 1f, 0.7f);
        [SerializeField] Color m_FrameGrabColor = new Color(0.2f, 0.75f, 1f, 1f);

        [Header("イベント")]
        [SerializeField] UnityEvent m_Closed = new UnityEvent();

        static readonly List<FloatingWindow> s_All = new List<FloatingWindow>();
        Vector3 m_BaseScale = Vector3.one;

        /// <summary>いまシーンにある(有効な)ウィンドウの一覧。</summary>
        public static IReadOnlyList<FloatingWindow> all => s_All;

        /// <summary>生成時の大きさに対する倍率。設定すると下限〜上限に収められる。</summary>
        public float scaleRatio
        {
            get => transform.localScale.x / m_BaseScale.x;
            set => transform.localScale = m_BaseScale * Mathf.Clamp(value, m_MinScale, m_MaxScale);
        }

        /// <summary>ウィンドウが閉じられる直前に呼ばれる。</summary>
        public UnityEvent closed => m_Closed;

        /// <summary>掴んでいる間ユーザーの方を向くかどうか。</summary>
        public bool faceUser
        {
            get => m_FaceUser;
            set
            {
                m_FaceUser = value;
                ApplyFaceUserMode();
            }
        }

        public string title
        {
            get => m_TitleLabel != null ? m_TitleLabel.text : string.Empty;
            set
            {
                if (m_TitleLabel != null)
                    m_TitleLabel.text = value;
            }
        }

        void Reset()
        {
            m_Grab = GetComponent<XRGrabInteractable>();
            m_Transformer = GetComponent<XRGeneralGrabTransformer>();
            m_Canvas = GetComponentInChildren<Canvas>();
        }

        void Awake()
        {
            if (m_Grab == null)
                m_Grab = GetComponent<XRGrabInteractable>();
            if (m_Transformer == null)
                m_Transformer = GetComponent<XRGeneralGrabTransformer>();

            m_BaseScale = transform.localScale;
            ApplyScaleLimits();
            ApplyFaceUserMode();
            UpdateFrameColor();
        }

        void OnEnable()
        {
            s_All.Add(this);
            m_Grab.hoverEntered.AddListener(OnHoverChanged);
            m_Grab.hoverExited.AddListener(OnHoverChanged);
            m_Grab.selectEntered.AddListener(OnSelectChanged);
            m_Grab.selectExited.AddListener(OnSelectChanged);
        }

        void OnDisable()
        {
            s_All.Remove(this);
            m_Grab.hoverEntered.RemoveListener(OnHoverChanged);
            m_Grab.hoverExited.RemoveListener(OnHoverChanged);
            m_Grab.selectEntered.RemoveListener(OnSelectChanged);
            m_Grab.selectExited.RemoveListener(OnSelectChanged);
        }

        void Start()
        {
            // World Space Canvas のイベントカメラ。プレハブ単体で置いても動くよう実行時に解決する。
            if (m_Canvas != null && m_Canvas.worldCamera == null)
                m_Canvas.worldCamera = Camera.main;
        }

        void OnValidate()
        {
            if (m_MaxScale < m_MinScale)
                m_MaxScale = m_MinScale;

            if (Application.isPlaying && m_Grab != null && m_Transformer != null)
            {
                ApplyScaleLimits();
                ApplyFaceUserMode();
            }
        }

        void LateUpdate()
        {
            // 手の回転追従を切っている間は、こちらで向きを決める。
            if (m_FaceUser && m_Grab.isSelected)
                FaceUserNow();
        }

        /// <summary>ウィンドウを閉じる(閉じるボタンの onClick から呼ばれる)。</summary>
        public void Close()
        {
            m_Closed.Invoke();
            Destroy(gameObject);
        }

        /// <summary>「ユーザーの方を向く」モードを切り替える(タイトルバーのボタンから呼ばれる)。</summary>
        public void ToggleFaceUser()
        {
            faceUser = !m_FaceUser;
        }

        /// <summary>今すぐユーザーの方を向かせる。</summary>
        public void FaceUserNow()
        {
            var head = ResolveHead();
            if (head == null)
                return;

            // World Space Canvas は +Z が奥。読める向きにするには「頭→ウィンドウ」方向を forward にする。
            var forward = transform.position - head.position;
            if (m_FaceUserYawOnly)
                forward.y = 0f;
            if (forward.sqrMagnitude < 1e-6f)
                return;

            transform.rotation = Quaternion.LookRotation(forward.normalized, Vector3.up);
        }

        void ApplyScaleLimits()
        {
            // 拡大縮小は TwoHandScaler が受け持つ。XRI 側でも行うと、タイトルバーを両手で掴んだときに二重に効く。
            m_Transformer.allowTwoHandedScaling = false;
            m_Grab.trackScale = false;
        }

        void ApplyFaceUserMode()
        {
            if (m_Grab != null)
                m_Grab.trackRotation = !m_FaceUser;

            if (m_FaceUserLabel != null)
                m_FaceUserLabel.text = m_FaceUser ? "Face me: ON" : "Face me: OFF";

            if (m_FaceUser && Application.isPlaying)
                FaceUserNow();
        }

        Transform ResolveHead()
        {
            if (m_Head == null && Camera.main != null)
                m_Head = Camera.main.transform;
            return m_Head;
        }

        void OnHoverChanged(BaseInteractionEventArgs args) => UpdateFrameColor();

        void OnSelectChanged(BaseInteractionEventArgs args) => UpdateFrameColor();

        void UpdateFrameColor()
        {
            if (m_Frame == null)
                return;

            if (m_Grab != null && m_Grab.isSelected)
                m_Frame.color = m_FrameGrabColor;
            else if (m_Grab != null && m_Grab.isHovered)
                m_Frame.color = m_FrameHoverColor;
            else
                m_Frame.color = m_FrameNormalColor;
        }
    }
}
