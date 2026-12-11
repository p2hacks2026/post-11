using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using UnityEngine.XR.Hands;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

namespace KomariAR.RadialMenu
{
    /// <summary>
    /// 左手の親指と薬指を合わせている間だけ出る丸いメニュー。
    /// 合わせた瞬間の手元にメニューを置いて頭へ向け、手をメニューの面に沿って動かして扇を選び、指を離して決める。
    /// 扇は上から時計回りに 上・右上・右下・左下・左上（72° ずつ）。見た目はビルダーが作った World Space の uGUI。
    /// </summary>
    public sealed class RadialMenuController : MonoBehaviour
    {
        /// <summary>扇の並び（上から時計回り）。値は扇の番号。</summary>
        public enum Item
        {
            Browser = 0,
            Consult = 1,
            Empty = 2,
            Character = 3,
            Whiteboard = 4,
        }

        public const int SectorCount = 5;
        public const float SectorAngleDegrees = 360f / SectorCount;

        [Header("見た目（ビルダーが設定する）")]
        [Tooltip("出している間だけ有効にする見た目の根（Canvas）")]
        [SerializeField] GameObject m_Visual = null;
        [Tooltip("扇の画像。上から時計回りに 5 つ")]
        [SerializeField] RawImage[] m_Sectors = new RawImage[SectorCount];
        [Tooltip("扇のアイコンと文字をまとめた親。選んだ扇を少し外へ出すのに使う。上から時計回りに 5 つ")]
        [SerializeField] RectTransform[] m_SectorContents = new RectTransform[SectorCount];
        [Tooltip("扇の文字。上から時計回りに 5 つ（空きの扇は null でよい）")]
        [SerializeField] TMP_Text[] m_Labels = new TMP_Text[SectorCount];
        [Tooltip("手の位置を示す小さな点")]
        [SerializeField] RectTransform m_Cursor = null;
        [SerializeField] AudioSource m_AudioSource = null;

        [Header("実行先")]
        [SerializeField] WindowSpawner m_Spawner = null;
        [Tooltip("左手の Near-Far Interactor。出している間は無効にして、つかみや光線のクリックが動かないようにする")]
        [SerializeField] NearFarInteractor m_LeftInteractor = null;
        [Tooltip("左上の「ホワイトボード」を決めたときに呼ぶ")]
        public UnityEvent whiteboardRequested = new UnityEvent();
        [Tooltip("「キャラクター」を決めたときに呼ぶ")]
        public UnityEvent characterRequested = new UnityEvent();

        [Header("選び方")]
        [Tooltip("中心からのずれがこれ未満の間は何も選ばない [m]")]
        [SerializeField, Min(0f)] float m_DeadZoneMeters = 0.03f;
        [Tooltip("手の位置の点を動かせる最大の半径 [m]（メニューの外へ出ないように）")]
        [SerializeField, Min(0f)] float m_CursorMaxRadiusMeters = 0.13f;
        [Tooltip("出している間に左手の追跡が切れても、この秒数までは消さない（PICO の一瞬の欠け対策）")]
        [SerializeField, Min(0f)] float m_TrackingLossGraceSeconds = 0.2f;

        [Header("色")]
        [SerializeField] Color m_SectorColor = new Color(1f, 1f, 1f, 0.14f);
        [SerializeField] Color m_SelectedColor = new Color(1f, 0.74f, 0.32f, 0.88f);
        [SerializeField] Color m_DisabledSelectedColor = new Color(0.7f, 0.72f, 0.76f, 0.32f);
        [SerializeField] Color m_LabelColor = new Color(1f, 1f, 1f, 0.95f);
        [SerializeField] Color m_DisabledLabelColor = new Color(1f, 1f, 1f, 0.45f);

        // 選んだ扇の大きさの倍率と、アイコンと文字を外へ出す量 [Canvas の px]。
        const float k_SelectedScale = 1.06f;
        const float k_SelectedContentPushPx = 10f;
        // 大きさを目標へ近づける速さ [1/秒]。
        const float k_ScaleLerpSpeed = 22f;
        const int k_NoSelection = -1;

        static readonly List<XRHandSubsystem> s_Subsystems = new List<XRHandSubsystem>();

        readonly RadialMenuGesture m_Gesture = new RadialMenuGesture();
        readonly Vector2[] m_ContentBasePositions = new Vector2[SectorCount];
        XRHandSubsystem m_Subsystem;
        ConsultWindowBridge m_Consult;
        bool m_IsOpen;
        bool m_DidDisableInteractor;
        int m_SelectedIndex = k_NoSelection;
        float m_LastValidSampleTime;

        public bool isOpen => m_IsOpen;

        void Awake()
        {
            for (var i = 0; i < SectorCount; i++)
            {
                if (m_SectorContents[i] != null)
                    m_ContentBasePositions[i] = m_SectorContents[i].anchoredPosition;
            }

            if (m_AudioSource != null)
            {
                m_AudioSource.clip = RadialMenuSound.CreatePopClip();
                m_AudioSource.playOnAwake = false;
                // 3D の音にせず、手元で聞こえる音量で鳴らす。
                m_AudioSource.spatialBlend = 0f;
            }

            if (m_Visual != null)
                m_Visual.SetActive(false);
        }

        void OnDisable()
        {
            if (m_IsOpen)
                Close("無効化");
            m_Gesture.Reset();
            m_Subsystem = null;
        }

        void Update()
        {
            var now = Time.unscaledTime;
            if (!TryReadLeftHand(out var sample))
            {
                if (m_IsOpen && now - m_LastValidSampleTime > m_TrackingLossGraceSeconds)
                    Close("追跡が切れた");
                if (!m_IsOpen)
                    m_Gesture.Reset();
                return;
            }

            m_LastValidSampleTime = now;
            var wasHeld = m_Gesture.isHeld;
            var isHeld = m_Gesture.Evaluate(in sample, now);
            var point = ToWorld(sample.pinchPoint);

            if (!wasHeld && isHeld)
                Open(point);
            else if (m_IsOpen && isHeld)
                UpdateSelection(point);
            else if (m_IsOpen && !isHeld)
                Commit();

            AnimateSectors();
        }

        void Open(Vector3 point)
        {
            var head = Camera.main != null ? Camera.main.transform : null;
            var toMenu = head != null ? point - head.position : transform.forward;
            if (toMenu.sqrMagnitude < 1e-6f)
                toMenu = Vector3.forward;
            // World Space Canvas は +Z が奥なので、「頭→メニュー」を forward にすると頭から読める向きになる。
            transform.SetPositionAndRotation(point, Quaternion.LookRotation(toMenu.normalized, Vector3.up));

            m_IsOpen = true;
            m_SelectedIndex = k_NoSelection;
            ResetSectorVisuals();
            if (m_Visual != null)
                m_Visual.SetActive(true);
            SetLeftInteractorSuppressed(true);
            UpdateSelection(point);
            Debug.Log("[KomariAR] RadialMenu 出した");
        }

        void UpdateSelection(Vector3 point)
        {
            // メニューの面へ投影した、中心からのずれ [m]（ローカルの +X が見る人の右、+Y が上）。
            var local = transform.InverseTransformPoint(point);
            var offset = new Vector2(local.x, local.y);

            if (m_Cursor != null && m_Visual != null)
            {
                // 点は Canvas 直下にあるので、メートルを Canvas の縮尺で割って px にする。
                var metersPerPixel = Mathf.Max(1e-6f, m_Visual.transform.localScale.x);
                m_Cursor.anchoredPosition = Vector2.ClampMagnitude(offset, m_CursorMaxRadiusMeters) / metersPerPixel;
            }

            var index = offset.magnitude < m_DeadZoneMeters ? k_NoSelection : SectorIndexOf(offset);
            if (index == m_SelectedIndex)
                return;

            m_SelectedIndex = index;
            UpdateSectorColors();
        }

        /// <summary>中心からのずれの向きを、上から時計回りの扇の番号にする。</summary>
        static int SectorIndexOf(Vector2 offset)
        {
            var clockwiseFromUp = Mathf.Atan2(offset.x, offset.y) * Mathf.Rad2Deg;
            var index = Mathf.RoundToInt(clockwiseFromUp / SectorAngleDegrees);
            return ((index % SectorCount) + SectorCount) % SectorCount;
        }

        void Commit()
        {
            if (m_SelectedIndex == k_NoSelection)
            {
                Close("選ばずに離した");
                return;
            }

            var item = (Item)m_SelectedIndex;
            Close(null);
            Debug.Log($"[KomariAR] RadialMenu 決定: {item}");
            switch (item)
            {
                case Item.Browser:
                    PlayPop();
                    if (m_Spawner != null)
                        m_Spawner.SpawnBrowser();
                    else
                        Debug.LogWarning("[KomariAR] RadialMenu WindowSpawner が未設定のためブラウザを出せません。", this);
                    break;
                case Item.Consult:
                    PlayPop();
                    OpenConsult();
                    break;
                case Item.Whiteboard:
                    PlayPop();
                    whiteboardRequested.Invoke();
                    break;
                case Item.Character:
                    PlayPop();
                    characterRequested.Invoke();
                    break;
                default:
                    // 空きの扇は何もしない（音も鳴らさない）。
                    break;
            }
        }

        void OpenConsult()
        {
            if (m_Consult == null)
                m_Consult = FindFirstObjectByType<ConsultWindowBridge>(FindObjectsInactive.Include);
            if (m_Consult != null)
                m_Consult.ShowAndOpenConsult();
            else
                Debug.LogWarning("[KomariAR] RadialMenu 相談の窓が見つかりません。", this);
        }

        void Close(string cancelReason)
        {
            m_IsOpen = false;
            m_SelectedIndex = k_NoSelection;
            if (m_Visual != null)
                m_Visual.SetActive(false);
            SetLeftInteractorSuppressed(false);

            if (cancelReason != null)
            {
                m_Gesture.Reset();
                Debug.Log($"[KomariAR] RadialMenu 取り消し: {cancelReason}");
            }
        }

        void PlayPop()
        {
            if (m_AudioSource != null && m_AudioSource.clip != null)
                m_AudioSource.PlayOneShot(m_AudioSource.clip);
        }

        void SetLeftInteractorSuppressed(bool suppressed)
        {
            if (m_LeftInteractor == null)
                return;

            if (suppressed)
            {
                // ほかの仕組みが無効にしているときは触らず、戻すときも触らない。
                m_DidDisableInteractor = m_LeftInteractor.enabled;
                if (m_DidDisableInteractor)
                    m_LeftInteractor.enabled = false;
            }
            else if (m_DidDisableInteractor)
            {
                m_LeftInteractor.enabled = true;
                m_DidDisableInteractor = false;
            }
        }

        static bool IsEnabledItem(int index)
        {
            var item = (Item)index;
            return item == Item.Browser || item == Item.Consult || item == Item.Character || item == Item.Whiteboard;
        }

        void ResetSectorVisuals()
        {
            for (var i = 0; i < SectorCount; i++)
            {
                if (m_Sectors[i] != null)
                    m_Sectors[i].rectTransform.localScale = Vector3.one;
                if (m_SectorContents[i] != null)
                    m_SectorContents[i].anchoredPosition = m_ContentBasePositions[i];
            }
            UpdateSectorColors();
        }

        void UpdateSectorColors()
        {
            for (var i = 0; i < SectorCount; i++)
            {
                var isSelected = i == m_SelectedIndex;
                var isEnabled = IsEnabledItem(i);
                if (m_Sectors[i] != null)
                {
                    var selectedColor = isEnabled ? m_SelectedColor : m_DisabledSelectedColor;
                    m_Sectors[i].color = isSelected ? selectedColor : m_SectorColor;
                }
                if (m_Labels[i] != null)
                    m_Labels[i].color = isEnabled ? m_LabelColor : m_DisabledLabelColor;
            }
        }

        /// <summary>選んだ扇を少し大きく、アイコンと文字を少し外へ。なめらかに近づける。</summary>
        void AnimateSectors()
        {
            if (!m_IsOpen)
                return;

            var t = 1f - Mathf.Exp(-k_ScaleLerpSpeed * Time.unscaledDeltaTime);
            for (var i = 0; i < SectorCount; i++)
            {
                var isSelected = i == m_SelectedIndex;
                if (m_Sectors[i] != null)
                {
                    var targetScale = Vector3.one * (isSelected ? k_SelectedScale : 1f);
                    var rect = m_Sectors[i].rectTransform;
                    rect.localScale = Vector3.Lerp(rect.localScale, targetScale, t);
                }
                if (m_SectorContents[i] != null)
                {
                    var basePosition = m_ContentBasePositions[i];
                    var target = isSelected ? basePosition + basePosition.normalized * k_SelectedContentPushPx : basePosition;
                    m_SectorContents[i].anchoredPosition = Vector2.Lerp(m_SectorContents[i].anchoredPosition, target, t);
                }
            }
        }

        /// <summary>
        /// XR Hands の関節は追跡空間の値なので、カメラの親（Camera Offset）でワールドへ変換する
        /// （FistGrabInput.TryGetPalmWorldPosition と同じ）。
        /// </summary>
        static Vector3 ToWorld(Vector3 trackingPoint)
        {
            var cam = Camera.main;
            var trackingSpace = cam != null ? cam.transform.parent : null;
            return trackingSpace != null ? trackingSpace.TransformPoint(trackingPoint) : trackingPoint;
        }

        bool TryReadLeftHand(out RadialMenuHandSample sample)
        {
            sample = default;
            if (m_Subsystem == null || !m_Subsystem.running)
                FindRunningSubsystem();
            if (m_Subsystem == null || !m_Subsystem.running)
                return false;

            var hand = m_Subsystem.leftHand;
            if (!hand.isTracked)
                return false;

            if (hand.GetJoint(XRHandJointID.Wrist).TryGetPose(out var wrist) &&
                hand.GetJoint(XRHandJointID.Palm).TryGetPose(out var palm) &&
                hand.GetJoint(XRHandJointID.MiddleProximal).TryGetPose(out var middleProximal) &&
                hand.GetJoint(XRHandJointID.ThumbTip).TryGetPose(out var thumbTip) &&
                hand.GetJoint(XRHandJointID.IndexTip).TryGetPose(out var indexTip) &&
                hand.GetJoint(XRHandJointID.RingTip).TryGetPose(out var ringTip))
            {
                sample = new RadialMenuHandSample(
                    wrist.position,
                    palm.position,
                    middleProximal.position,
                    thumbTip.position,
                    indexTip.position,
                    ringTip.position);
                return true;
            }

            return false;
        }

        void FindRunningSubsystem()
        {
            m_Subsystem = null;
            SubsystemManager.GetSubsystems(s_Subsystems);
            foreach (var candidate in s_Subsystems)
            {
                if (candidate != null && candidate.running)
                {
                    m_Subsystem = candidate;
                    return;
                }
            }
        }
    }
}
