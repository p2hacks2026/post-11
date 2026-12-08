using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace KomariAR
{
    /// <summary>
    /// Mac との接続の操作パネル。状態の表示と、ディスプレイの追加・手元の窓・手でのクリックの切り替えを行う。
    /// 既定のフォントに日本語が入っていないので、表示は英語。
    /// </summary>
    [DisallowMultipleComponent]
    public class MacLinkPanel : MonoBehaviour
    {
        [Header("参照(プレハブ内で設定済み)")]
        [SerializeField] TMP_Text m_StatusLabel;
        [SerializeField] Button m_AddDisplayButton;
        [SerializeField] Button m_DeskButton;
        [SerializeField] TMP_Text m_DeskLabel;
        [SerializeField] Button m_HandClickButton;
        [SerializeField] TMP_Text m_HandClickLabel;

        MacLink m_Link;
        DeskPassthrough m_Desk;

        void Start()
        {
            m_Link = MacLink.instance != null ? MacLink.instance : FindFirstObjectByType<MacLink>();
            // 窓はオフ(非アクティブ)のこともあるので、非アクティブも含めて探す。
            m_Desk = FindFirstObjectByType<DeskPassthrough>(FindObjectsInactive.Include);

            m_AddDisplayButton.onClick.AddListener(OnAddDisplay);
            m_DeskButton.onClick.AddListener(OnToggleDesk);
            m_HandClickButton.onClick.AddListener(OnToggleHandClicks);
            if (m_Link != null)
                m_Link.stateChanged += Refresh;
            Refresh();
        }

        void OnDestroy()
        {
            if (m_Link != null)
                m_Link.stateChanged -= Refresh;
        }

        void OnAddDisplay()
        {
            if (m_Link != null)
                m_Link.AddDisplay();
        }

        void OnToggleDesk()
        {
            if (m_Desk != null)
                m_Desk.Toggle();
            Refresh();
        }

        void OnToggleHandClicks()
        {
            if (m_Link != null)
                m_Link.ToggleHandClicks();
        }

        void Refresh()
        {
            m_StatusLabel.text = m_Link != null ? m_Link.statusText : "Mac link is not in the scene";
            m_AddDisplayButton.interactable = m_Link != null && m_Link.canAddDisplay;
            m_DeskButton.interactable = m_Desk != null;
            m_DeskLabel.text = m_Desk != null && m_Desk.gameObject.activeSelf ? "Desk view: ON" : "Desk view: OFF";
            m_HandClickLabel.text = m_Link != null && m_Link.handClicks ? "Hand clicks: ON" : "Hand clicks: OFF";
        }
    }
}
