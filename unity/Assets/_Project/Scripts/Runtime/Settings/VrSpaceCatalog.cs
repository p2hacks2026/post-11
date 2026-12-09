using System;
using System.Collections.Generic;
using UnityEngine;

namespace KomariAR.Settings
{
    /// <summary>
    /// VR モードで選べる空間（名前とスカイボックス用マテリアルの組）の一覧。
    /// </summary>
    [CreateAssetMenu(menuName = "KomariAR/Settings/VR Space Catalog", fileName = "VrSpaceCatalog")]
    public class VrSpaceCatalog : ScriptableObject
    {
        [Serializable]
        public struct VrSpaceEntry
        {
            [Tooltip("設定画面に表示する空間の名前")]
            public string displayName;

            [Tooltip("VR モードの背景に使うスカイボックスのマテリアル")]
            public Material skyboxMaterial;
        }

        [SerializeField] VrSpaceEntry[] m_Entries = Array.Empty<VrSpaceEntry>();

        /// <summary>登録されている VR 空間の一覧。</summary>
        public IReadOnlyList<VrSpaceEntry> Entries => m_Entries ?? Array.Empty<VrSpaceEntry>();
    }
}
