using System.IO;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace KomariAR.EditorTools
{
    public static partial class WindowPrototypeBuilder
    {
        /// <summary>モニターメニュー(Mac のディスプレイの並びと解像度を変える窓)のプレハブを作る。</summary>
        static GameObject BuildMonitorMenuPrefab()
        {
            EnsureFolder(Path.GetDirectoryName(KomariPaths.MonitorMenuPrefabPath));

            const float width = 1000f, height = 712f;
            const float titleHeight = 100f, margin = 32f, columnWidth = 152f, columnGap = 24f;
            const float buttonHeight = 50f, applyHeight = 46f, applyMargin = 34f;
            var blue = new Color(0.30f, 0.67f, 1f, 1f);

            var rounded = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/UISprite.psd");
            var shell = CreateWindowShell("MonitorMenu", width, height, rounded);
            shell.window.title = "モニター";
            shell.body.GetComponent<Image>().color = new Color(0.215f, 0.215f, 0.31f, 1f);

            // タイトルバーは色を付けず、大きな文字だけにする。
            var titleBar = (RectTransform)FindChild(shell.root.transform, "TitleBar");
            titleBar.offsetMin = new Vector2(0f, -titleHeight);
            titleBar.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0f);
            var title = FindChild(titleBar, "Title").GetComponent<TextMeshProUGUI>();
            title.fontSize = 46f;
            Stretch(title.rectTransform, margin, 120f, 0f, 0f);
            FindChild(titleBar, "FaceUserButton").gameObject.SetActive(false);

            // 閉じるボタンは、色の付かない細い ×。
            var close = FindChild(titleBar, "CloseButton").GetComponent<Button>();
            var closeColors = close.colors;
            closeColors.normalColor = closeColors.selectedColor = new Color(1f, 1f, 1f, 0f);
            closeColors.highlightedColor = new Color(1f, 1f, 1f, 0.15f);
            closeColors.pressedColor = new Color(1f, 1f, 1f, 0.30f);
            close.colors = closeColors;
            AnchorRight(close.GetComponent<RectTransform>(), 14f, new Vector2(72f, 72f));
            var closeLabel = close.GetComponentInChildren<TextMeshProUGUI>();
            closeLabel.text = "×";
            closeLabel.fontSize = 72f;
            closeLabel.fontStyle = FontStyles.Normal;

            // 図の領域
            var bottom = applyMargin * 2f + applyHeight;
            var area = CreateImage("Area", shell.body, null, new Color(0.04f, 0.05f, 0.18f, 1f));
            Stretch(area.rectTransform, margin, margin + columnWidth + columnGap, titleHeight + 8f, bottom);

            var boxTemplate = CreateButton("BoxTemplate", area.transform, null, "1", 44f, Color.white, Color.white, Color.white);
            UseBrightenTint(boxTemplate);
            boxTemplate.targetGraphic.color = new Color(0.84f, 0.84f, 0.84f, 1f);
            boxTemplate.GetComponentInChildren<TextMeshProUGUI>().fontStyle = FontStyles.Normal;
            var boxRect = boxTemplate.GetComponent<RectTransform>();
            boxRect.anchorMin = boxRect.anchorMax = boxRect.pivot = new Vector2(0.5f, 0.5f);
            boxRect.sizeDelta = new Vector2(180f, 100f);
            var outline = boxTemplate.gameObject.AddComponent<Outline>();
            outline.effectColor = Color.white;
            outline.effectDistance = new Vector2(4f, -4f);
            outline.useGraphicAlpha = false;
            outline.enabled = false;
            boxTemplate.gameObject.AddComponent<PointerHover>();
            boxTemplate.gameObject.AddComponent<PointerDrag>(); // つまんで動かすと並べ替え
            boxTemplate.gameObject.SetActive(false);
            // 並べ替えの間、箱から外れてもレイの位置が取れるように、領域もレイを受ける。
            area.raycastTarget = true;

            // 空いている側に出す「+」
            // 白い丸に黒い「+」。指すと青くなる。
            var knob = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/Knob.psd");
            var plusTemplate = CreateButton("PlusTemplate", area.transform, knob, "+", 40f, Color.white, blue, blue * 0.8f);
            ((Image)plusTemplate.targetGraphic).type = Image.Type.Simple;
            var plusLabel = plusTemplate.GetComponentInChildren<TextMeshProUGUI>();
            plusLabel.color = new Color(0.05f, 0.05f, 0.08f, 1f);
            plusLabel.rectTransform.anchoredPosition = new Vector2(0f, 2f);
            var plusRect = plusTemplate.GetComponent<RectTransform>();
            plusRect.anchorMin = plusRect.anchorMax = plusRect.pivot = new Vector2(0.5f, 0.5f);
            plusRect.sizeDelta = new Vector2(46f, 46f);
            plusTemplate.gameObject.AddComponent<PointerHover>();
            plusTemplate.gameObject.SetActive(false);

            // 選んでいる仮想ディスプレイを消す(図の左下)
            var delete = CreateButton("DeleteButton", shell.body, rounded, "× Delete", 22f, Color.white, Color.white, Color.white);
            UseBrightenTint(delete);
            delete.targetGraphic.color = new Color(0.16f, 0.16f, 0.25f, 1f);
            delete.GetComponentInChildren<TextMeshProUGUI>().fontStyle = FontStyles.Normal;
            var deleteRect = delete.GetComponent<RectTransform>();
            deleteRect.anchorMin = deleteRect.anchorMax = deleteRect.pivot = new Vector2(0f, 1f);
            deleteRect.sizeDelta = new Vector2(150f, 42f);
            deleteRect.anchoredPosition = new Vector2(margin, -(height - k_Border * 2f - bottom + 10f));

            // 解像度の一覧(右の列いっぱいに等間隔)
            var resolutions = MonitorMenu.resolutions;
            var areaHeight = height - k_Border * 2f - (titleHeight + 8f) - bottom;
            var step = resolutions.Count > 1 ? (areaHeight - buttonHeight) / (resolutions.Count - 1) : 0f;
            var buttons = new Button[resolutions.Count];
            for (var i = 0; i < resolutions.Count; i++)
            {
                var button = CreateButton("Resolution" + resolutions[i].x + "x" + resolutions[i].y, shell.body, rounded,
                    MonitorMenu.Label(resolutions[i]), 20f, Color.white, Color.white, Color.white);
                UseBrightenTint(button);
                button.targetGraphic.color = new Color(0.16f, 0.16f, 0.25f, 1f);
                var rect = button.GetComponent<RectTransform>();
                rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(1f, 1f);
                rect.sizeDelta = new Vector2(columnWidth, buttonHeight);
                rect.anchoredPosition = new Vector2(-margin, -(titleHeight + 8f + step * i));
                buttons[i] = button;
            }

            var apply = CreateButton("ApplyButton", shell.body, rounded, "適用", 24f, Color.white, Color.white, Color.white);
            UseBrightenTint(apply);
            apply.targetGraphic.color = blue;
            var applyRect = apply.GetComponent<RectTransform>();
            applyRect.anchorMin = applyRect.anchorMax = applyRect.pivot = new Vector2(1f, 0f);
            applyRect.sizeDelta = new Vector2(columnWidth, applyHeight);
            applyRect.anchoredPosition = new Vector2(-margin, applyMargin);

            var menu = shell.root.AddComponent<MonitorMenu>();
            var so = new SerializedObject(menu);
            so.FindProperty("m_Area").objectReferenceValue = area.rectTransform;
            so.FindProperty("m_BoxTemplate").objectReferenceValue = boxTemplate;
            so.FindProperty("m_ApplyButton").objectReferenceValue = apply;
            so.FindProperty("m_PlusTemplate").objectReferenceValue = plusTemplate;
            so.FindProperty("m_DeleteButton").objectReferenceValue = delete;
            var list = so.FindProperty("m_ResolutionButtons");
            list.arraySize = buttons.Length;
            for (var i = 0; i < buttons.Length; i++)
                list.GetArrayElementAtIndex(i).objectReferenceValue = buttons[i];
            so.ApplyModifiedPropertiesWithoutUndo();

            // 既定のフォントには日本語が無い。
            var font = ConsultFontUtility.EnsureNotoSansJpFontAsset();
            if (font != null)
            {
                foreach (var label in shell.root.GetComponentsInChildren<TextMeshProUGUI>(true))
                    label.font = font;
            }

            var prefab = PrefabUtility.SaveAsPrefabAsset(shell.root, KomariPaths.MonitorMenuPrefabPath);
            Object.DestroyImmediate(shell.root);
            return prefab;
        }

        /// <summary>ふだんは少し暗く描き、指したときに元の明るさにする。</summary>
        static void UseBrightenTint(Button button)
        {
            var colors = button.colors;
            colors.normalColor = new Color(0.8f, 0.8f, 0.8f, 1f);
            colors.highlightedColor = Color.white;
            colors.pressedColor = new Color(0.6f, 0.6f, 0.6f, 1f);
            colors.selectedColor = colors.normalColor;
            colors.disabledColor = new Color(0.8f, 0.8f, 0.8f, 0.35f);
            button.colors = colors;
        }
    }
}
