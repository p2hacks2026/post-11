using UnityEngine;
using UnityEngine.UI;

namespace KomariAR.Settings
{
    /// <summary>
    /// 手首ジェスチャー導入前の仮の「設定」ボタン。
    /// 視界の左下（頭の 0.45 m 先）に浮かべ、頭の向きへゆっくり追従する。
    /// 押すときに逃げないよう、小さな首振りにはデッドゾーンを設ける。
    /// </summary>
    [DisallowMultipleComponent]
    public class TemporarySettingsButton : MonoBehaviour
    {
        [Header("参照")]
        [SerializeField] Transform m_Head = null;
        [SerializeField] SettingsMenu m_SettingsMenu = null;
        [SerializeField] Canvas m_Canvas = null;
        [SerializeField] Button m_Button = null;
        [SerializeField] Image m_AccentDot = null;

        [Header("視界左下の配置")]
        [Tooltip("頭からの 3D 距離 [m]")]
        [SerializeField, Min(0.2f)] float m_Distance = 0.45f;
        [Tooltip("正面からの水平角 [度]。マイナスで左")]
        [SerializeField] float m_YawDegrees = -22f;
        [Tooltip("目線からの高さのずれ [m]。マイナスで下")]
        [SerializeField] float m_HeightOffset = -0.14f;

        [Header("追従")]
        [Tooltip("この角度以内の首振りではボタンを動かさない [度]（指で押しやすくするため）")]
        [SerializeField, Range(0f, 45f)] float m_YawDeadzoneDegrees = 12f;
        [Tooltip("水平向きの追従スピード（小さいほどゆっくり）")]
        [SerializeField, Min(0.1f)] float m_DirectionFollowSpeed = 2.5f;
        [Tooltip("位置と向きの補間スピード")]
        [SerializeField, Min(0.1f)] float m_PoseFollowSpeed = 4.5f;

        const float k_SnapDistanceMeters = 0.8f;

        Vector3 m_CurrentFlatForward = Vector3.forward;
        bool m_HasInitializedPose;

        void Awake()
        {
            if (m_Button != null)
                m_Button.onClick.AddListener(OnButtonClicked);
        }

        void OnEnable()
        {
            m_HasInitializedPose = false;
            if (m_SettingsMenu != null)
                m_SettingsMenu.OpenChanged += OnSettingsOpenChanged;

            RefreshButtonVisual(m_SettingsMenu != null && m_SettingsMenu.IsOpen);
        }

        void OnDisable()
        {
            if (m_SettingsMenu != null)
                m_SettingsMenu.OpenChanged -= OnSettingsOpenChanged;
        }

        void OnDestroy()
        {
            if (m_Button != null)
                m_Button.onClick.RemoveListener(OnButtonClicked);
        }

        void Start()
        {
            EnsureCanvasCamera();
        }

        void LateUpdate()
        {
            var head = ResolveHead();
            if (head == null)
                return;

            var flatForward = ProjectFlatForward(head.forward);
            if (!m_HasInitializedPose)
            {
                SnapToTarget(head.position, flatForward);
                return;
            }

            var dt = Time.unscaledDeltaTime;
            var angle = Vector3.Angle(m_CurrentFlatForward, flatForward);
            if (angle > m_YawDeadzoneDegrees)
            {
                var dirFactor = 1f - Mathf.Exp(-m_DirectionFollowSpeed * dt);
                m_CurrentFlatForward = Vector3.Slerp(m_CurrentFlatForward, flatForward, dirFactor).normalized;
            }

            var target = ComputeTargetPose(head.position, m_CurrentFlatForward);
            // トラッキング開始直後やリセンターで大きく離れたときは即座に追いつかせる。
            if (Vector3.Distance(transform.position, target.position) > k_SnapDistanceMeters)
            {
                SnapToTarget(head.position, flatForward);
                return;
            }

            var poseFactor = 1f - Mathf.Exp(-m_PoseFollowSpeed * dt);
            transform.position = Vector3.Lerp(transform.position, target.position, poseFactor);
            transform.rotation = Quaternion.Slerp(transform.rotation, target.rotation, poseFactor);
        }

        void SnapToTarget(Vector3 headPosition, Vector3 flatForward)
        {
            m_CurrentFlatForward = flatForward;
            var pose = ComputeTargetPose(headPosition, m_CurrentFlatForward);
            transform.SetPositionAndRotation(pose.position, pose.rotation);
            m_HasInitializedPose = true;
        }

        void OnButtonClicked()
        {
            if (m_SettingsMenu != null)
                m_SettingsMenu.Toggle();
        }

        void OnSettingsOpenChanged(bool isOpen)
        {
            RefreshButtonVisual(isOpen);
        }

        void RefreshButtonVisual(bool isOpen)
        {
            SettingsUiFactory.ApplyButtonStyle(m_Button, isOpen);
            if (m_AccentDot != null)
                m_AccentDot.color = isOpen ? SettingsUiFactory.TextPrimary : SettingsUiFactory.AccentNormal;
        }

        Pose ComputeTargetPose(Vector3 headPosition, Vector3 flatForward)
        {
            // 3D 距離が m_Distance (0.45 m) になるよう水平距離を算出する。
            var clampedHeight = Mathf.Clamp(m_HeightOffset, -m_Distance * 0.8f, m_Distance * 0.8f);
            var horizontalDistance = Mathf.Sqrt(Mathf.Max(0.01f, m_Distance * m_Distance - clampedHeight * clampedHeight));

            var direction = Quaternion.AngleAxis(m_YawDegrees, Vector3.up) * flatForward;
            var position = headPosition + direction * horizontalDistance + Vector3.up * clampedHeight;
            var toButton = position - headPosition;
            var rotation = toButton.sqrMagnitude > 1e-6f
                ? Quaternion.LookRotation(toButton.normalized, Vector3.up)
                : Quaternion.LookRotation(flatForward, Vector3.up);

            return new Pose(position, rotation);
        }

        void EnsureCanvasCamera()
        {
            if (m_Canvas != null && m_Canvas.worldCamera == null)
            {
                var head = ResolveHead();
                var cam = head != null ? head.GetComponent<Camera>() : null;
                m_Canvas.worldCamera = cam != null ? cam : Camera.main;
            }
        }

        Transform ResolveHead()
        {
            if (m_Head == null && Camera.main != null)
                m_Head = Camera.main.transform;
            return m_Head;
        }

        static Vector3 ProjectFlatForward(Vector3 forward)
        {
            var flat = Vector3.ProjectOnPlane(forward, Vector3.up);
            return flat.sqrMagnitude > 1e-6f ? flat.normalized : Vector3.forward;
        }
    }
}
